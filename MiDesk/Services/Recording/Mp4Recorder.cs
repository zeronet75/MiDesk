using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using MiDesk.Services.Audio;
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
    private readonly BlockingCollection<QueuedSample> _videoQueue;
    private readonly BlockingCollection<QueuedSample> _audioQueue;
    private readonly Thread _writerThread;
    private bool _disposed;
    private byte[]? _nv12;
    private byte[]? _lastNv12;
    private int _dropped;
    private int _finalized;

    public string Path { get; }
    public double DurationSeconds => _timeline.VideoEnd100ns / 10_000_000.0;
    public double AudioDurationSeconds => _timeline.AudioEnd100ns / 10_000_000.0;

    private sealed record QueuedSample(int StreamIndex, byte[] Data, long Timestamp, long Duration);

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

        // Colas separadas: el vídeo puede descartarse si el codificador se atasca,
        // pero el audio nunca debe ser expulsado por presión de vídeo.
        _videoQueue = new BlockingCollection<QueuedSample>(Math.Max(30, _timeline.Fps * 5));
        _audioQueue = new BlockingCollection<QueuedSample>(3000);
        _writerThread = new Thread(WriterLoop)
        {
            IsBackground = true,
            Name = "MiDesk.MP4.Writer"
        };
        _writerThread.Start();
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

            using var attributes = MediaFactory.MFCreateAttributes(2);
            attributes.Set(SinkWriterAttributeKeys.ReadwriteEnableHardwareTransforms, 1u);
            attributes.Set(SinkWriterAttributeKeys.DisableThrottling, 1u);
            var writer = MediaFactory.MFCreateSinkWriterFromURL(path, null, attributes);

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
            var data = (byte[])_nv12.Clone();
            _lastNv12 = data;
            Enqueue(_videoQueue, new QueuedSample(_videoIndex, data, timestamp, duration));
        }
    }

    /// <summary>Alinea ambos finales al más cercano (medio fotograma o medio bloque).</summary>
    public void AlignTracks()
    {
        lock (_gate) AlignTracksCore();
    }

    private void AlignTracksCore()
    {
        if (_lastNv12 is null && !_withAudio) return;

        var frameDuration = 10_000_000L / _timeline.Fps;
        var audioDuration = 10_000_000L / 50; // 20 ms

        var guard = 0;
        while (_withAudio &&
               _timeline.VideoEnd100ns - _timeline.AudioEnd100ns > frameDuration / 2 &&
               guard++ < 500)
        {
            var timestamp = _timeline.NextAudioTimestamp(AudioBlock.BlockBytes);
            Enqueue(_audioQueue, new QueuedSample(_audioIndex, new byte[AudioBlock.BlockBytes], timestamp, audioDuration));
        }

        guard = 0;
        while (_lastNv12 is not null &&
               _timeline.AudioEnd100ns - _timeline.VideoEnd100ns > frameDuration / 2 &&
               guard++ < _timeline.Fps * 2)
        {
            var timestamp = _timeline.NextVideoTimestamp();
            Enqueue(_videoQueue, new QueuedSample(_videoIndex, (byte[])_lastNv12.Clone(), timestamp, frameDuration));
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
            Enqueue(_audioQueue, new QueuedSample(_audioIndex, (byte[])pcm.Clone(), timestamp, duration));
        }
    }

    private void Enqueue(BlockingCollection<QueuedSample> queue, QueuedSample sample)
    {
        if (queue.IsAddingCompleted) return;

        try
        {
            if (queue.TryAdd(sample)) return;

            // El codificador va por detrás: se descarta la muestra más antigua en vez
            // de bloquear el hilo de captura indefinidamente.
            queue.TryTake(out _);
            if (!queue.TryAdd(sample)) return;
        }
        catch (InvalidOperationException)
        {
            return;
        }

        var dropped = Interlocked.Increment(ref _dropped);
        if (dropped == 1 || dropped % 100 == 0)
            Log.Write($"MP4: codificador lento, {dropped} muestras descartadas.");
    }

    private void WriterLoop()
    {
        try
        {
            while (!_videoQueue.IsCompleted || !_audioQueue.IsCompleted)
            {
                var wrote = false;
                if (_audioQueue.TryTake(out var audio, 1))
                {
                    WriteSample(audio.StreamIndex, audio.Data, audio.Timestamp, audio.Duration);
                    wrote = true;
                }
                if (_videoQueue.TryTake(out var video, 1))
                {
                    WriteSample(video.StreamIndex, video.Data, video.Timestamp, video.Duration);
                    wrote = true;
                }
                if (!wrote) Thread.Sleep(1);
            }
        }
        catch (Exception ex)
        {
            Log.Write("MP4 escritor: " + ex.Message);
        }
        finally
        {
            try { _writer.Finalize(); }
            catch (Exception ex) { Log.Write("MP4: " + ex.Message); }
            try { _writer.Dispose(); } catch { }
            Interlocked.Exchange(ref _finalized, 1);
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
        Parallel.For(0, height, y =>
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
        });

        var uvOffset = ySize;
        Parallel.For(0, height / 2, row =>
        {
            var y = row * 2;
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

                var index = uvOffset + row * width + x;
                nv12[index] = (byte)Math.Clamp(u / Math.Max(1, count), 16, 240);
                nv12[index + 1] = (byte)Math.Clamp(v / Math.Max(1, count), 16, 240);
            }
        });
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
            AlignTracksCore();
        }

        try { _videoQueue.CompleteAdding(); } catch { }
        try { _audioQueue.CompleteAdding(); } catch { }

        // Margen para volcar las colas pendientes; si el codificador sigue atascado,
        // se descarta lo que quede para que el cierre no se eternice.
        var deadline = Environment.TickCount64 + 3000;
        while ((_videoQueue.Count > 0 || _audioQueue.Count > 0) &&
               Environment.TickCount64 < deadline)
            Thread.Sleep(10);
        while (_videoQueue.TryTake(out _)) { }
        while (_audioQueue.TryTake(out _)) { }

        if (!_writerThread.Join(TimeSpan.FromSeconds(5)))
        {
            Log.Write("MP4: el codificador no terminó en 5 s; el archivo puede quedar incompleto.");
            return;
        }

        if (Volatile.Read(ref _finalized) == 0)
            Log.Write("MP4: el hilo escritor terminó sin finalizar el archivo.");
    }
}
