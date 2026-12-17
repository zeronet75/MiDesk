// Copyright (c) 2026 Juan Ramon Martin <zerotools@hotmail.com>
// Licencia MIT. Ver el fichero LICENSE en la raiz del proyecto.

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
    private static readonly object LastFrameGate = new();
    private static readonly Dictionary<string, BitmapSource> LastFrames = new(StringComparer.OrdinalIgnoreCase);

    private static volatile bool _forceGdi;

    /// <summary>
    /// Fuerza la ruta GDI (respetando SetWindowDisplayAffinity) mientras el modo
    /// privacidad está activo; DXGI Desktop Duplication ignora la exclusión de captura.
    /// </summary>
    public static bool ForceGdi { get => _forceGdi; set => _forceGdi = value; }

    /// <summary>DXGI Desktop Duplication con GDI como respaldo.</summary>
    public static BitmapSource Capture(MonitorInfo monitor, bool drawCursor = true, int waitMs = 50)
    {
        if (!ForceGdi)
        {
            var frame = Dxgi.TryCapture(monitor, drawCursor, waitMs);
            if (frame is not null)
            {
                RememberFrame(monitor.Name, frame);
                return frame;
            }
        }
        return CaptureGdi(monitor, drawCursor);
    }

    private static void RememberFrame(string monitorName, BitmapSource frame)
    {
        lock (LastFrameGate) LastFrames[monitorName] = frame;
    }

    private static BitmapSource GdiFailed(MonitorInfo monitor, string operation)
    {
        Log.Write($"Captura GDI de {monitor.Name}: {operation} falló.");
        lock (LastFrameGate)
        {
            if (LastFrames.TryGetValue(monitor.Name, out var last)) return last;
        }
        throw new InvalidOperationException(
            $"No se pudo capturar {monitor.Name} con GDI ({operation}).");
    }

    private static BitmapSource CaptureGdi(MonitorInfo m, bool drawCursor)
    {
        var w = Math.Max(1, m.Width);
        var h = Math.Max(1, m.Height);

        // DC específico del monitor (funciona con coordenadas negativas y varios monitores)
        var screenDc = CreateDC("DISPLAY", m.Name, null, IntPtr.Zero);
        var ownDc = screenDc != IntPtr.Zero;
        IntPtr memDc = IntPtr.Zero;
        IntPtr hBitmap = IntPtr.Zero;
        IntPtr old = IntPtr.Zero;
        try
        {
            if (!ownDc) screenDc = GetDC(IntPtr.Zero);
            if (screenDc == IntPtr.Zero) return GdiFailed(m, "CreateDC/GetDC");

            var srcX = ownDc ? 0 : m.X;
            var srcY = ownDc ? 0 : m.Y;

            memDc = CreateCompatibleDC(screenDc);
            hBitmap = CreateCompatibleBitmap(screenDc, w, h);
            if (memDc == IntPtr.Zero || hBitmap == IntPtr.Zero)
                return GdiFailed(m, "CreateCompatibleDC/CreateCompatibleBitmap");

            old = SelectObject(memDc, hBitmap);
            var copied = BitBlt(memDc, 0, 0, w, h, screenDc, srcX, srcY, SRCCOPY | CAPTUREBLT);
            if (old != IntPtr.Zero)
            {
                SelectObject(memDc, old);
                old = IntPtr.Zero;
            }
            if (!copied) return GdiFailed(m, "BitBlt");

            var bmi = new BITMAPINFO();
            bmi.bmiHeader.biSize = Marshal.SizeOf<BITMAPINFOHEADER>();
            bmi.bmiHeader.biWidth = w;
            bmi.bmiHeader.biHeight = -h;
            bmi.bmiHeader.biPlanes = 1;
            bmi.bmiHeader.biBitCount = 32;
            bmi.bmiHeader.biCompression = 0;

            var data = new byte[w * h * 4];
            var lines = GetDIBits(memDc, hBitmap, 0, (uint)h, data, ref bmi, 0);
            if (lines == 0) return GdiFailed(m, "GetDIBits");

            if (drawCursor) CursorRenderer.Draw(data, w, h, m.X, m.Y);

            var src = BitmapSource.Create(w, h, 96, 96, PixelFormats.Bgr32, null, data, w * 4);
            src.Freeze();
            RememberFrame(m.Name, src);
            return src;
        }
        finally
        {
            if (old != IntPtr.Zero && memDc != IntPtr.Zero) _ = SelectObject(memDc, old);
            if (hBitmap != IntPtr.Zero) DeleteObject(hBitmap);
            if (memDc != IntPtr.Zero) DeleteDC(memDc);
            if (screenDc != IntPtr.Zero)
            {
                if (ownDc) DeleteDC(screenDc);
                else _ = ReleaseDC(IntPtr.Zero, screenDc);
            }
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
