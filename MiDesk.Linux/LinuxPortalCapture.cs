// Copyright (c) 2026 Juan Ramon Martin <zerotools@hotmail.com>
// Licencia MIT. Ver el fichero LICENSE en la raiz del proyecto.

using System.Diagnostics;
using System.Runtime.InteropServices;
using MiDesk.Services;
using SkiaSharp;

namespace MiDesk.Linux;

/// <summary>
/// Captura de pantalla Wayland mediante xdg-desktop-portal ScreenCast (PipeWire)
/// y GStreamer; un hilo lee los frames BGRA del helper y se cachea el último para
/// poder reenviarlo a la tasa configurada aunque la pantalla no cambie.
/// También cachea el JPEG codificado hasta que llega un frame nuevo y permite
/// reiniciar el pipeline si el portal o la sesión se interrumpen (suspensión, etc.).
/// </summary>
public sealed class LinuxPortalCapture : ILinuxCapture
{
    private readonly string _scriptPath;
    private readonly int _helperFps;
    private readonly int _frameSize;
    private readonly string _tokenPath;
    private readonly object _gate = new();
    private readonly SKBitmap _bitmap;
    private Process? _process;
    private Stream? _output;
    private Thread? _reader;
    private byte[]? _latest;
    private byte[] _readBuffer;
    private long _frameVersion;
    private long _cachedVersion = -1;
    private int _cachedQuality = -1;
    private byte[]? _cachedJpeg;
    private string _lastError = "";
    private bool _disposed;
    private bool _ended;
    private int _generation;

    public int Width { get; }
    public int Height { get; }

    /// <summary>Tiempo máximo de espera del primer frame (el diálogo inicial puede tardar).</summary>
    public int FirstFrameTimeoutMs { get; set; } = 120_000;

    public LinuxPortalCapture(string scriptPath, int width, int height, int fps)
    {
        if (!File.Exists(scriptPath))
            throw new InvalidOperationException("No se encontró el helper portal_capture.py.");
        _scriptPath = scriptPath;
        Width = Math.Max(1, width);
        Height = Math.Max(1, height);
        _frameSize = Width * Height * 4;
        _helperFps = Math.Clamp(fps, 1, 30);
        _readBuffer = new byte[_frameSize];
        _tokenPath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "MiDesk", "portal-token");
        _bitmap = new SKBitmap(new SKImageInfo(
            Width, Height, SKColorType.Bgra8888, SKAlphaType.Opaque));

        StartProcess();
    }

    private void StartProcess()
    {
        var psi = new ProcessStartInfo("python3")
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };
        psi.ArgumentList.Add(_scriptPath);
        psi.ArgumentList.Add(Width.ToString());
        psi.ArgumentList.Add(Height.ToString());
        psi.ArgumentList.Add(_helperFps.ToString());
        psi.ArgumentList.Add(_tokenPath);

        var process = Process.Start(psi)
            ?? throw new InvalidOperationException("No se pudo iniciar portal_capture.py.");
        var output = process.StandardOutput.BaseStream;
        var stderr = process.StandardError;
        int generation;
        lock (_gate)
        {
            generation = ++_generation;
            _process = process;
            _output = output;
            _latest = null;
            _readBuffer = new byte[_frameSize];
            _frameVersion = 0;
            _cachedVersion = -1;
            _cachedQuality = -1;
            _cachedJpeg = null;
            _lastError = "";
            _ended = false;
            _reader = new Thread(() => ReadFrames(output, generation))
            {
                IsBackground = true,
                Name = "MiDesk portal capture"
            };
            _reader.Start();
        }
        _ = Task.Run(() => ReadErrorsAsync(stderr, generation));
    }

    private void StopProcess()
    {
        Process? process;
        lock (_gate)
        {
            _generation++;
            process = _process;
            _process = null;
            _output = null;
        }
        if (process is null) return;
        try { if (!process.HasExited) process.Kill(true); } catch { }
        try { process.Dispose(); } catch { }
    }

    /// <summary>Reinicia el helper y su sesión del portal (reutiliza restore_token).</summary>
    public bool Restart()
    {
        if (_disposed) return false;
        try
        {
            StopProcess();
            StartProcess();
            return true;
        }
        catch (Exception ex)
        {
            lock (_gate)
            {
                _ended = true;
                _lastError = ex.Message;
                Monitor.PulseAll(_gate);
            }
            Log.Write("Portal reinicio: " + ex.Message);
            return false;
        }
    }

    private async Task ReadErrorsAsync(StreamReader stderr, int generation)
    {
        try
        {
            while (await stderr.ReadLineAsync() is { } line)
            {
                if (line.Contains("ERROR", StringComparison.Ordinal))
                {
                    lock (_gate)
                    {
                        if (generation == _generation) _lastError = line;
                    }
                }
                Log.Write("Portal: " + line);
            }
        }
        catch
        {
            // proceso terminado
        }
    }

    private void ReadFrames(Stream output, int generation)
    {
        var readBuffer = new byte[_frameSize];
        try
        {
            while (true)
            {
                var offset = 0;
                while (offset < _frameSize)
                {
                    var read = output.Read(readBuffer, offset, _frameSize - offset);
                    if (read <= 0)
                    {
                        lock (_gate)
                        {
                            if (generation == _generation && !_disposed)
                            {
                                _ended = true;
                                if (string.IsNullOrEmpty(_lastError))
                                    _lastError = "stream de captura cerrado";
                                Monitor.PulseAll(_gate);
                            }
                        }
                        return;
                    }
                    offset += read;
                }

                lock (_gate)
                {
                    if (_disposed || generation != _generation) return;
                    // keepalive-time reenvía a menudo el mismo frame; si no cambió ningún
                    // píxel no se invalida la caché JPEG ni se vuelve a codificar.
                    if (_latest is null || !readBuffer.AsSpan().SequenceEqual(_latest))
                    {
                        (_latest, readBuffer) = (readBuffer, _latest ?? new byte[_frameSize]);
                        _frameVersion++;
                        Monitor.PulseAll(_gate);
                    }
                }
            }
        }
        catch (Exception ex)
        {
            lock (_gate)
            {
                if (!_disposed && generation == _generation)
                {
                    _ended = true;
                    if (string.IsNullOrEmpty(_lastError)) _lastError = ex.Message;
                    Monitor.PulseAll(_gate);
                }
            }
        }
    }

    public byte[] CaptureJpeg(int quality)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        byte[] frame;
        long version;
        quality = Math.Clamp(quality, 10, 95);
        lock (_gate)
        {
            if (_ended)
            {
                var detail = string.IsNullOrWhiteSpace(_lastError) ? "sin conexión" : _lastError;
                throw new InvalidOperationException("Captura del portal finalizada: " + detail);
            }
            var deadline = Environment.TickCount64 + Math.Max(1000, FirstFrameTimeoutMs);
            while (_latest is null && !_ended && !_disposed && Environment.TickCount64 < deadline)
                Monitor.Wait(_gate, 250);
            if (_ended || _disposed)
            {
                var detail = string.IsNullOrWhiteSpace(_lastError) ? "sin conexión" : _lastError;
                throw new InvalidOperationException("Captura del portal finalizada: " + detail);
            }
            if (_latest is null)
                throw new InvalidOperationException("No se recibió imagen del portal: sin frames");
            if (_cachedVersion == _frameVersion && _cachedQuality == quality &&
                _cachedJpeg is not null)
            {
                return _cachedJpeg;
            }
            version = _frameVersion;
            frame = new byte[_frameSize];
            Buffer.BlockCopy(_latest, 0, frame, 0, _frameSize);
        }

        // Solo se codifica cuando llega un frame nuevo (o cambia la calidad).
        var dest = _bitmap.GetPixels();
        var rowBytes = Width * 4;
        for (var y = 0; y < Height; y++)
            Marshal.Copy(frame, y * rowBytes, IntPtr.Add(dest, y * _bitmap.RowBytes), rowBytes);
        using var image = SKImage.FromBitmap(_bitmap);
        using var data = image.Encode(SKEncodedImageFormat.Jpeg, quality);
        var jpeg = data.ToArray();
        lock (_gate)
        {
            if (version == _frameVersion)
            {
                _cachedVersion = version;
                _cachedQuality = quality;
                _cachedJpeg = jpeg;
            }
        }
        return jpeg;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        lock (_gate) Monitor.PulseAll(_gate);
        StopProcess();
        try { _bitmap.Dispose(); } catch { }
    }
}
