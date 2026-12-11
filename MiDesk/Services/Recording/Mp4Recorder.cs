using System.Runtime.InteropServices;
using Vortice.MediaFoundation;

namespace MiDesk.Services.Recording;

/// <summary>
/// Grabador MP4 (H.264 + AAC) con Media Foundation SinkWriter. Entrada de vídeo BGRA
/// (convertida a NV12) y audio PCM 48 kHz/16 bits/estéreo. Línea de tiempo nominal
/// compartida para que la deriva A/V sea cero.
/// </summary>
public sealed class Mp4Recorder : IDisposable
{
    private static readonly object MfGate = new();
    private static bool _mfStarted;

    private readonly IMFSinkWriter _writer;
    private readonly Mp4Timeline _timeline;
    private readonly int _width;
    private readonly int _height;
    private readonly int _videoIndex;
    private readonly int _audioIndex;
    private readonly bool _withAudio;
    private readonly object _gate = new();
    private bool _disposed;
    private byte[]? _nv12;

    public string Path { get; }
    public double DurationSeconds => _timeline.VideoEnd100ns / 10_000_000.0;

    private Mp4Recorder(IMFSinkWriter writer, string path, int width, int height, int fps, bool withAudio,
        int videoIndex, int audioIndex)
    {
        _writer = writer;
        Path = path;
        _width = width;
        _height = height;
        _withAudio = withAudio;
        _timeline = new Mp4Timeline(fps);
        _videoIndex = videoIndex;
        _audioIndex = audioIndex;
    }

    public static Mp4Recorder? TryCreate(string path, int width, int height, int fps, bool withAudio,
        Action<string>? status = null)
    {
        try
        {
            EnsureMediaFoundation();

            if ((width & 1) != 0 || (height & 1) != 0)
                throw new ArgumentException("El ancho y el alto deben ser pares para H.264.");
            if (width < 16 || height < 16)
                throw new ArgumentException("Resolución demasiado pequeña.");

            var directory = System.IO.Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);

            var writer = MediaFactory.MFCreateSinkWriterFromURL(path, null, null);

            int videoIndex;
            using (var videoOut = MediaFactory.MFCreateMediaType())
            {
                SetVideoType(videoOut, VideoFormatGuids.H264, width, height, fps, 4_000_000);
                videoIndex = writer.AddStream(videoOut);
            }
            using (var videoIn = MediaFactory.MFCreateMediaType())
            {
                SetVideoType(videoIn, VideoFormatGuids.NV12, width, height, fps, 0);
                writer.SetInputMediaType(videoIndex, videoIn, null);
            }

            var audioIndex = -1;
            if (withAudio)
            {
                using (var audioOut = MediaFactory.MFCreateMediaType())
                {
                    SetAudioType(audioOut, AudioFormatGuids.Aac, 16000);
                    audioIndex = writer.AddStream(audioOut);
                }
                using (var audioIn = MediaFactory.MFCreateMediaType())
                {
                    SetAudioType(audioIn, AudioFormatGuids.Pcm, 192000);
                    writer.SetInputMediaType(audioIndex, audioIn, null);
                }
            }

            writer.BeginWriting();
            return new Mp4Recorder(writer, path, width, height, fps, withAudio, videoIndex, audioIndex);
        }
        catch (Exception ex)
        {
            status?.Invoke("No se pudo iniciar la grabación: " + ex.Message);
            return null;
        }
    }

    public void AddVideoFrame(byte[] bgra, int width, int height)
    {
        lock (_gate)
        {
            if (_disposed) return;
            if (width != _width || height != _height)
                throw new ArgumentException("El tamaño del fotograma no coincide con el grabador.");

            _nv12 ??= new byte[_width * _height * 3 / 2];
            BgraToNv12(bgra, _width, _height, _nv12);

            var timestamp = _timeline.NextVideoTimestamp();
            var duration = 10_000_000L / _timeline.Fps;
            WriteSample(_videoIndex, _nv12, timestamp, duration);
        }
    }

    public void AddAudio(byte[] pcm)
    {
        if (!_withAudio || pcm.Length == 0) return;
        lock (_gate)
        {
            if (_disposed) return;
            var timestamp = _timeline.NextAudioTimestamp(pcm.Length);
            var duration = pcm.Length / 4 * 10_000_000L / 48000;
            WriteSample(_audioIndex, pcm, timestamp, duration);
        }
    }

    private void WriteSample(int streamIndex, byte[] data, long timestamp, long duration)
    {
        using var sample = MediaFactory.MFCreateSample();
        using var buffer = MediaFactory.MFCreateMemoryBuffer(data.Length);

        buffer.Lock(out var pointer, out _, out _);
        try
        {
            Marshal.Copy(data, 0, pointer, data.Length);
        }
        finally
        {
            buffer.Unlock();
        }

        buffer.CurrentLength = data.Length;
        sample.AddBuffer(buffer);
        sample.SampleTime = timestamp;
        sample.SampleDuration = duration;
        _writer.WriteSample(streamIndex, sample);
    }

    private static void SetVideoType(IMFMediaType type, Guid subtype, int width, int height, int fps, uint bitrate)
    {
        type.Set(MediaTypeAttributeKeys.MajorType, MediaTypeGuids.Video);
        type.Set(MediaTypeAttributeKeys.Subtype, subtype);
        type.Set(MediaTypeAttributeKeys.InterlaceMode, 2u);
        type.Set(MediaTypeAttributeKeys.FrameSize, ((ulong)(uint)width << 32) | (uint)height);
        type.Set(MediaTypeAttributeKeys.FrameRate, ((ulong)(uint)fps << 32) | 1);
        type.Set(MediaTypeAttributeKeys.PixelAspectRatio, ((ulong)1 << 32) | 1);
        if (bitrate > 0) type.Set(MediaTypeAttributeKeys.AvgBitrate, bitrate);
    }

    private static void SetAudioType(IMFMediaType type, Guid subtype, uint averageBytesPerSecond)
    {
        type.Set(MediaTypeAttributeKeys.MajorType, MediaTypeGuids.Audio);
        type.Set(MediaTypeAttributeKeys.Subtype, subtype);
        type.Set(MediaTypeAttributeKeys.AudioNumChannels, 2u);
        type.Set(MediaTypeAttributeKeys.AudioSamplesPerSecond, 48000u);
        type.Set(MediaTypeAttributeKeys.AudioBitsPerSample, 16u);
        type.Set(MediaTypeAttributeKeys.AudioBlockAlignment, 4u);
        type.Set(MediaTypeAttributeKeys.AudioAvgBytesPerSecond, averageBytesPerSecond);
    }

    private static void BgraToNv12(byte[] bgra, int width, int height, byte[] nv12)
    {
        var ySize = width * height;
        for (var y = 0; y < height; y++)
        {
            var row = y * width;
            for (var x = 0; x < width; x++)
            {
                var i = (row + x) * 4;
                var b = bgra[i];
                var g = bgra[i + 1];
                var r = bgra[i + 2];
                var value = ((66 * r + 129 * g + 25 * b + 128) >> 8) + 16;
                nv12[row + x] = (byte)Math.Clamp(value, 16, 235);
            }
        }

        var uvOffset = ySize;
        for (var y = 0; y < height; y += 2)
        {
            for (var x = 0; x < width; x += 2)
            {
                var u = 0;
                var v = 0;
                var count = 0;

                for (var dy = 0; dy < 2; dy++)
                {
                    for (var dx = 0; dx < 2; dx++)
                    {
                        var px = x + dx;
                        var py = y + dy;
                        if (px >= width || py >= height) continue;

                        var i = (py * width + px) * 4;
                        var b = bgra[i];
                        var g = bgra[i + 1];
                        var r = bgra[i + 2];
                        u += ((-38 * r - 74 * g + 112 * b + 128) >> 8) + 128;
                        v += ((112 * r - 94 * g - 18 * b + 128) >> 8) + 128;
                        count++;
                    }
                }

                var index = uvOffset + (y / 2) * width + x;
                nv12[index] = (byte)Math.Clamp(u / Math.Max(1, count), 16, 240);
                nv12[index + 1] = (byte)Math.Clamp(v / Math.Max(1, count), 16, 240);
            }
        }
    }

    private static void EnsureMediaFoundation()
    {
        lock (MfGate)
        {
            if (_mfStarted) return;
            var result = MediaFactory.MFStartup(false);
            if (result.Failure)
                throw new InvalidOperationException($"MFStartup: {result}");
            _mfStarted = true;
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;

            try { _writer.Finalize(); }
            catch (Exception ex) { Log.Write("MP4: " + ex.Message); }
            try { _writer.Dispose(); } catch { }
        }
    }
}
