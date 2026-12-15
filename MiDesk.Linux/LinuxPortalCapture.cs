using System.Diagnostics;
using System.Runtime.InteropServices;
using MiDesk.Services;
using SkiaSharp;

namespace MiDesk.Linux;

/// <summary>
/// Captura de pantalla Wayland mediante xdg-desktop-portal ScreenCast (PipeWire)
/// y GStreamer; un hilo lee los frames BGRA del helper y se cachea el último para
/// poder reenviarlo a la tasa configurada aunque la pantalla no cambie.
/// </summary>
public sealed class LinuxPortalCapture : ILinuxCapture
{
    private readonly Process _process;
    private readonly Stream _output;
    private readonly int _frameSize;
    private readonly object _gate = new();
    private byte[]? _latest;
    private byte[] _readBuffer;
    private string _lastError = "";
    private bool _disposed;
    private bool _started;
    private bool _ended;

    public int Width { get; }
    public int Height { get; }

    public LinuxPortalCapture(string scriptPath, int width, int height, int fps)
    {
        if (!File.Exists(scriptPath))
            throw new InvalidOperationException("No se encontró el helper portal_capture.py.");
        Width = Math.Max(1, width);
        Height = Math.Max(1, height);
        _frameSize = Width * Height * 4;
        _readBuffer = new byte[_frameSize];

        var psi = new ProcessStartInfo("python3")
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };
        psi.ArgumentList.Add(scriptPath);
        psi.ArgumentList.Add(Width.ToString());
        psi.ArgumentList.Add(Height.ToString());
        psi.ArgumentList.Add(Math.Clamp(fps, 1, 30).ToString());
        var tokenPath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "MiDesk", "portal-token");
        psi.ArgumentList.Add(tokenPath);
        _process = Process.Start(psi)
            ?? throw new InvalidOperationException("No se pudo iniciar portal_capture.py.");
        _output = _process.StandardOutput.BaseStream;
        _ = Task.Run(ReadErrorsAsync);
    }

    private void EnsureReader()
    {
        if (_started) return;
        _started = true;
        var thread = new Thread(ReadFrames)
        {
            IsBackground = true,
            Name = "MiDesk portal capture"
        };
        thread.Start();
    }

    private async Task ReadErrorsAsync()
    {
        try
        {
            while (await _process.StandardError.ReadLineAsync() is { } line)
            {
                if (line.Contains("ERROR", StringComparison.Ordinal))
                {
                    lock (_gate) _lastError = line;
                }
                Log.Write("Portal: " + line);
            }
        }
        catch { }
    }

    private void ReadFrames()
    {
        try
        {
            while (true)
            {
                var offset = 0;
                while (offset < _frameSize)
                {
                    var read = _output.Read(_readBuffer, offset, _frameSize - offset);
                    if (read <= 0)
                    {
                        lock (_gate)
                        {
                            _ended = true;
                            if (string.IsNullOrEmpty(_lastError)) _lastError = "stream de captura cerrado";
                            Monitor.PulseAll(_gate);
                        }
                        return;
                    }
                    offset += read;
                }

                lock (_gate)
                {
                    if (_disposed) return;
                    (_latest, _readBuffer) = (_readBuffer, _latest ?? new byte[_frameSize]);
                    Monitor.PulseAll(_gate);
                }
            }
        }
        catch (Exception ex)
        {
            lock (_gate)
            {
                if (!_disposed) _lastError = ex.Message;
                Monitor.PulseAll(_gate);
            }
        }
    }

    public byte[] CaptureJpeg(int quality)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        EnsureReader();
        byte[] frame;
        var deadline = Environment.TickCount64 + 120_000;
        lock (_gate)
        {
            while (_latest is null && !_ended && !_disposed && Environment.TickCount64 < deadline)
                Monitor.Wait(_gate, 250);
            if (_latest is null)
            {
                var detail = string.IsNullOrWhiteSpace(_lastError) ? "sin frames" : _lastError;
                throw new InvalidOperationException("No se recibió imagen del portal: " + detail);
            }
            frame = new byte[_frameSize];
            Buffer.BlockCopy(_latest, 0, frame, 0, _frameSize);
        }

        using var bitmap = new SKBitmap(new SKImageInfo(
            Width, Height, SKColorType.Bgra8888, SKAlphaType.Opaque));
        var dest = bitmap.GetPixels();
        var rowBytes = Width * 4;
        for (var y = 0; y < Height; y++)
        {
            Marshal.Copy(frame, y * rowBytes, IntPtr.Add(dest, y * bitmap.RowBytes), rowBytes);
        }
        using var image = SKImage.FromBitmap(bitmap);
        using var data = image.Encode(SKEncodedImageFormat.Jpeg, Math.Clamp(quality, 10, 95));
        return data.ToArray();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        lock (_gate) Monitor.PulseAll(_gate);
        try { if (!_process.HasExited) _process.Kill(true); } catch { }
        try { _process.Dispose(); } catch { }
    }
}
