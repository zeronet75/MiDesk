using System.Windows.Media;
using System.Windows.Media.Imaging;
using MiDesk.Services.Recording;

namespace MiDesk.Services;

/// <summary>Graba un monitor local a MP4 (H.264) mientras esté activo.</summary>
public sealed class ScreenRecorder : IDisposable
{
    private readonly Mp4Recorder _recorder;
    private readonly MonitorInfo _monitor;
    private readonly System.Threading.Timer _timer;
    private int _busy;

    public string Path { get; }

    public ScreenRecorder(string path, MonitorInfo monitor, int fps, Action<string>? status = null)
    {
        Path = path;
        _monitor = monitor;
        _recorder = Mp4Recorder.TryCreate(path, monitor.Width, monitor.Height, fps, false, status)
                    ?? throw new InvalidOperationException("No se pudo iniciar la grabación.");

        var period = Math.Max(40, 1000 / Math.Clamp(fps, 1, 30));
        _timer = new System.Threading.Timer(_ => Capture(), null, 0, period);
    }

    private void Capture()
    {
        if (Interlocked.Exchange(ref _busy, 1) == 1) return;

        try
        {
            var frame = ScreenCapturer.Capture(_monitor);
            var width = frame.PixelWidth;
            var height = frame.PixelHeight;

            var converted = new FormatConvertedBitmap(frame, PixelFormats.Bgra32, null, 0);
            var stride = width * 4;
            var pixels = new byte[stride * height];
            converted.CopyPixels(pixels, stride, 0);

            _recorder.AddVideoFrame(pixels, width, height);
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
        _timer.Dispose();
        _recorder.Dispose();
    }
}
