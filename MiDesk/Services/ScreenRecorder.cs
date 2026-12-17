// Copyright (c) 2026 Juan Ramon Martin <zerotools@hotmail.com>
// Licencia MIT. Ver el fichero LICENSE en la raiz del proyecto.

using System.Windows.Media;
using System.Windows.Media.Imaging;
using MiDesk.Services.Audio;
using MiDesk.Services.Recording;

namespace MiDesk.Services;

/// <summary>
/// Graba un monitor local a MP4 (H.264) mientras esté activo, con audio opcional
/// del sistema (loopback) y del micrófono mezclado en la misma pista AAC.
/// </summary>
public sealed class ScreenRecorder : IDisposable
{
    private readonly MonitorInfo _monitor;
    private readonly System.Threading.Timer _timer;
    private readonly PcmMixer _mixer = new();
    private readonly AudioEngine? _audio;
    private readonly System.Diagnostics.Stopwatch? _audioClock;
    private readonly System.Threading.Timer? _audioTimer;
    private readonly int _fps;
    private System.Diagnostics.Stopwatch? _captureClock;
    private Mp4Recorder? _recorder;
    private int _busy;
    private int _disposed;
    private int _framesCaptured;
    private long _audioBlocksWritten;

    public string Path { get; }

    public ScreenRecorder(string path, MonitorInfo monitor, int fps,
        Action<string>? status = null, bool withSystemAudio = false, bool withMicrophone = false,
        string? renderDevice = null, string? captureDevice = null)
    {
        Path = path;
        _monitor = monitor;
        _fps = Math.Clamp(fps, 1, 30);

        AudioEngine? audio = null;
        Mp4Recorder? recorder = null;
        System.Threading.Timer? timer = null;
        System.Threading.Timer? audioTimer = null;
        try
        {
            if (withSystemAudio || withMicrophone)
            {
                audio = new AudioEngine();
                audio.Status += message => status?.Invoke(message);
                audio.LoopbackBlock += OnLoopback;
                audio.MicrophoneBlock += OnMicrophone;

                if (withSystemAudio) audio.StartLoopback(renderDevice);
                if (withMicrophone) audio.StartMicrophone(captureDevice);

                // Si no hay dispositivo disponible, no se crea una pista de audio vacía.
                if (!audio.LoopbackActive && !audio.MicrophoneActive)
                {
                    audio.Dispose();
                    audio = null;
                }
            }

            recorder = Mp4Recorder.TryCreate(path, monitor.Width, monitor.Height, _fps, audio is not null, status)
                        ?? throw new InvalidOperationException("No se pudo iniciar la grabación.");

            if (audio is not null) recorder.AddAudio(new byte[AudioBlock.BlockBytes]);

            // Los relojes se crean antes que los temporizadores y el primer tick se
            // programa cuando todos los campos ya están asignados.
            var captureClock = System.Diagnostics.Stopwatch.StartNew();
            System.Diagnostics.Stopwatch? audioClock = null;
            if (audio is not null) audioClock = System.Diagnostics.Stopwatch.StartNew();

            var period = Math.Max(40, 1000 / _fps);
            timer = new System.Threading.Timer(_ => Capture(), null, Timeout.Infinite, Timeout.Infinite);
            if (audio is not null)
            {
                audioTimer = new System.Threading.Timer(_ => PumpSilence(), null,
                    Timeout.Infinite, Timeout.Infinite);
            }

            _audio = audio;
            _audioClock = audioClock;
            _audioTimer = audioTimer;
            _recorder = recorder;
            _captureClock = captureClock;
            _timer = timer;

            timer.Change(0, period);
            audioTimer?.Change(20, 20);
        }
        catch
        {
            try { timer?.Dispose(); } catch { }
            try { audioTimer?.Dispose(); } catch { }
            try { audio?.Dispose(); } catch { }
            try { recorder?.Dispose(); } catch { }
            throw;
        }
    }

    /// <summary>
    /// Mantiene la pista AAC a ritmo nominal aunque el loopback no entregue datos
    /// (silencio del sistema). Cuando llega audio real se contabiliza y el relleno se detiene.
    /// </summary>
    private void PumpSilence()
    {
        if (Volatile.Read(ref _disposed) != 0 || _audioClock is null) return;

        var recorder = _recorder;
        if (recorder is null) return;

        var expected = _audioClock.ElapsedMilliseconds / 20;
        var written = Interlocked.Read(ref _audioBlocksWritten);
        var deficit = expected - written;
        if (deficit <= 0) return;

        var silence = new byte[AudioBlock.BlockBytes];
        for (var i = 0; i < deficit && i < 25; i++)
        {
            var mixed = _mixer.AddHost(silence);
            if (mixed is null) continue;
            recorder.AddAudio(mixed);
            Interlocked.Increment(ref _audioBlocksWritten);
        }
    }

    private void OnLoopback(AudioBlock block)
    {
        var recorder = _recorder;
        if (recorder is null) return;

        var mixed = _mixer.AddHost(block.Pcm);
        if (mixed is not null)
        {
            recorder.AddAudio(mixed);
            Interlocked.Add(ref _audioBlocksWritten, Math.Max(1, mixed.Length / AudioBlock.BlockBytes));
        }
    }

    private void OnMicrophone(AudioBlock block)
    {
        if (_recorder is null) return;
        _mixer.AddMicrophone(block.Pcm);
    }

    private void Capture()
    {
        if (Volatile.Read(ref _disposed) != 0) return;
        if (Interlocked.Exchange(ref _busy, 1) == 1) return;

        try
        {
            var recorder = _recorder;
            if (recorder is null) return;

            var started = System.Diagnostics.Stopwatch.GetTimestamp();
            var frame = ScreenCapturer.Capture(_monitor, true, 0);
            var captured = System.Diagnostics.Stopwatch.GetTimestamp();
            var width = frame.PixelWidth;
            var height = frame.PixelHeight;

            var source = frame;
            if (frame.Format != PixelFormats.Bgra32 && frame.Format != PixelFormats.Bgr32)
                source = new FormatConvertedBitmap(frame, PixelFormats.Bgra32, null, 0);

            var stride = width * 4;
            var pixels = new byte[stride * height];
            source.CopyPixels(pixels, stride, 0);
            var copied = System.Diagnostics.Stopwatch.GetTimestamp();

            recorder.AddVideoFrame(pixels, width, height);
            _framesCaptured++;

            // Si el temporizador pierde algún tick, se repite el fotograma actual
            // para que el vídeo siga el reloj y no se desalinee del audio.
            var expected = (int)((_captureClock?.Elapsed.TotalSeconds ?? 0) * _fps);
            var target = Math.Min(expected, _framesCaptured + _fps);
            while (_framesCaptured < target)
            {
                recorder.AddVideoFrame(pixels, width, height);
                _framesCaptured++;
            }

            var added = System.Diagnostics.Stopwatch.GetTimestamp();

            if (_framesCaptured % 30 == 0)
            {
                Log.Write($"ScreenRecorder {width}x{height}: captura=" +
                          $"{System.Diagnostics.Stopwatch.GetElapsedTime(started, captured).TotalMilliseconds:0} ms, " +
                          $"copia={System.Diagnostics.Stopwatch.GetElapsedTime(captured, copied).TotalMilliseconds:0} ms, " +
                          $"add={System.Diagnostics.Stopwatch.GetElapsedTime(copied, added).TotalMilliseconds:0} ms, " +
                          $"total={System.Diagnostics.Stopwatch.GetElapsedTime(started, added).TotalMilliseconds:0} ms");
            }
        }
        catch (Exception ex)
        {
            Log.Write("Grabación de pantalla: " + ex.Message);
        }
        finally
        {
            Volatile.Write(ref _busy, 0);
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;

        _timer.Dispose();
        _audioTimer?.Dispose();
        _audio?.Dispose();

        var recorder = _recorder;
        _recorder = null;
        recorder?.Dispose();
    }
}
