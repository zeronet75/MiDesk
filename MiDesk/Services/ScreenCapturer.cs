using System.Runtime.InteropServices;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using WinForms = System.Windows.Forms;

namespace MiDesk.Services;

public sealed record MonitorInfo(int Index, string Name, int X, int Y, int Width, int Height);

public static class ScreenCapturer
{
    private const int SRCCOPY = 0x00CC0020;
    private const int CAPTUREBLT = 0x40000000;

    [DllImport("gdi32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr CreateDC(string driver, string device, string? port, IntPtr init);
    [DllImport("user32.dll")] private static extern IntPtr GetDC(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern int ReleaseDC(IntPtr hWnd, IntPtr hDC);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleDC(IntPtr hdc);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleBitmap(IntPtr hdc, int w, int h);
    [DllImport("gdi32.dll")] private static extern IntPtr SelectObject(IntPtr hdc, IntPtr obj);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr obj);
    [DllImport("gdi32.dll")] private static extern bool DeleteDC(IntPtr hdc);
    [DllImport("gdi32.dll")] private static extern bool BitBlt(IntPtr dst, int x, int y, int w, int h,
        IntPtr src, int sx, int sy, int rop);
    [DllImport("gdi32.dll")] private static extern int GetDIBits(IntPtr hdc, IntPtr hbmp, uint start,
        uint lines, byte[] bits, ref BITMAPINFO bmi, uint usage);

    [StructLayout(LayoutKind.Sequential)]
    private struct BITMAPINFOHEADER
    {
        public int biSize, biWidth, biHeight;
        public short biPlanes, biBitCount;
        public int biCompression, biSizeImage, biXPelsPerMeter, biYPelsPerMeter, biClrUsed, biClrImportant;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BITMAPINFO
    {
        public BITMAPINFOHEADER bmiHeader;
        public int bmiColors;
    }

    public static IReadOnlyList<MonitorInfo> Monitors
    {
        get
        {
            var list = new List<MonitorInfo>();
            var screens = WinForms.Screen.AllScreens;
            for (var i = 0; i < screens.Length; i++)
            {
                var b = screens[i].Bounds;
                list.Add(new MonitorInfo(i, screens[i].DeviceName, b.X, b.Y, b.Width, b.Height));
            }
            return list;
        }
    }

    private static readonly DxgiCapturer Dxgi = new();

    /// <summary>DXGI Desktop Duplication con GDI como respaldo.</summary>
    public static BitmapSource Capture(MonitorInfo monitor, bool drawCursor = true, int waitMs = 50)
    {
        var frame = Dxgi.TryCapture(monitor, drawCursor, waitMs);
        return frame ?? CaptureGdi(monitor, drawCursor);
    }

    private static BitmapSource CaptureGdi(MonitorInfo m, bool drawCursor)
    {
        var w = Math.Max(1, m.Width);
        var h = Math.Max(1, m.Height);

        // DC específico del monitor (funciona con coordenadas negativas y varios monitores)
        var screenDc = CreateDC("DISPLAY", m.Name, null, IntPtr.Zero);
        var ownDc = screenDc != IntPtr.Zero;
        if (!ownDc) screenDc = GetDC(IntPtr.Zero);
        var srcX = ownDc ? 0 : m.X;
        var srcY = ownDc ? 0 : m.Y;

        var memDc = CreateCompatibleDC(screenDc);
        var hBitmap = CreateCompatibleBitmap(screenDc, w, h);
        var old = SelectObject(memDc, hBitmap);
        try
        {
            BitBlt(memDc, 0, 0, w, h, screenDc, srcX, srcY, SRCCOPY | CAPTUREBLT);
            SelectObject(memDc, old);

            var bmi = new BITMAPINFO();
            bmi.bmiHeader.biSize = Marshal.SizeOf<BITMAPINFOHEADER>();
            bmi.bmiHeader.biWidth = w;
            bmi.bmiHeader.biHeight = -h;
            bmi.bmiHeader.biPlanes = 1;
            bmi.bmiHeader.biBitCount = 32;
            bmi.bmiHeader.biCompression = 0;

            var data = new byte[w * h * 4];
            _ = GetDIBits(memDc, hBitmap, 0, (uint)h, data, ref bmi, 0);

            if (drawCursor) CursorRenderer.Draw(data, w, h, m.X, m.Y);

            var src = BitmapSource.Create(w, h, 96, 96, PixelFormats.Bgr32, null, data, w * 4);
            src.Freeze();
            return src;
        }
        finally
        {
            DeleteObject(hBitmap);
            DeleteDC(memDc);
            if (ownDc) DeleteDC(screenDc);
            else _ = ReleaseDC(IntPtr.Zero, screenDc);
        }
    }

    public static byte[] EncodeJpeg(BitmapSource src, int quality)
    {
        var enc = new JpegBitmapEncoder { QualityLevel = Math.Clamp(quality, 10, 95) };
        enc.Frames.Add(BitmapFrame.Create(src));
        using var ms = new MemoryStream();
        enc.Save(ms);
        return ms.ToArray();
    }

    public static BitmapImage DecodeJpeg(byte[] data)
    {
        var img = new BitmapImage();
        img.BeginInit();
        img.CacheOption = BitmapCacheOption.OnLoad;
        img.StreamSource = new MemoryStream(data);
        img.EndInit();
        img.Freeze();
        return img;
    }
}
