// Copyright (c) 2026 Juan Ramon Martin <zerotools@hotmail.com>
// Licencia MIT. Ver el fichero LICENSE en la raiz del proyecto.

using System.Runtime.InteropServices;
using MiDesk.Services;
using SkiaSharp;

namespace MiDesk.Linux;

public interface ILinuxCapture : IDisposable
{
    int Width { get; }
    int Height { get; }
    byte[] CaptureJpeg(int quality);
}

/// <summary>Captura de pantalla X11 (XGetImage) y codificación JPEG con Skia.</summary>
public sealed class LinuxScreenCapture : ILinuxCapture
{
    private IntPtr _display;
    private IntPtr _root;
    private readonly int _width;
    private readonly int _height;
    private readonly object _gate = new();

    public int Width => _width;
    public int Height => _height;

    public LinuxScreenCapture()
    {
        LinuxX11.InstallErrorHandler();
        _display = LinuxX11.XOpenDisplayString(null);
        if (_display == IntPtr.Zero)
            throw new InvalidOperationException(
                "No se pudo abrir X11 (DISPLAY). En Wayland el modo host necesita X11/XWayland con captura disponible.");
        _root = LinuxX11.XDefaultRootWindow(_display);
        var screen = LinuxX11.XDefaultScreen(_display);
        _width = LinuxX11.XDisplayWidth(_display, screen);
        _height = LinuxX11.XDisplayHeight(_display, screen);
        if (_width <= 0 || _height <= 0)
            throw new InvalidOperationException("La pantalla X11 informó un tamaño no válido.");
    }

    public byte[] CaptureJpeg(int quality)
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_display == IntPtr.Zero, this);
            var imagePtr = LinuxX11.XGetImage(_display, _root, 0, 0,
                (uint)_width, (uint)_height, nuint.MaxValue, 2);
            if (imagePtr == IntPtr.Zero)
                throw new InvalidOperationException("XGetImage falló (¿escritorio Wayland sin captura X11?).");

            try
            {
                var xi = Marshal.PtrToStructure<LinuxX11.XImage>(imagePtr);
                if (xi.data == IntPtr.Zero || xi.bits_per_pixel != 32)
                    throw new InvalidOperationException(
                        $"Formato X11 no soportado: {xi.bits_per_pixel} bpp.");

                var rowBytes = _width * 4;
                using var bitmap = new SKBitmap(new SKImageInfo(
                    _width, _height, SKColorType.Bgra8888, SKAlphaType.Opaque));
                var dest = bitmap.GetPixels();
                var raw = new byte[xi.bytes_per_line];
                var standardMasks = xi.red_mask == 0xFF0000 && xi.green_mask == 0xFF00 && xi.blue_mask == 0xFF;
                for (var y = 0; y < _height; y++)
                {
                    Marshal.Copy(IntPtr.Add(xi.data, y * xi.bytes_per_line), raw, 0, raw.Length);
                    if (standardMasks)
                    {
                        Marshal.Copy(raw, 0, IntPtr.Add(dest, y * bitmap.RowBytes), rowBytes);
                    }
                    else
                    {
                        // Formato poco habitual: convertir respetando las máscaras.
                        var outBytes = new byte[rowBytes];
                        for (var x = 0; x < _width; x++)
                        {
                            var pixel = BitConverter.ToUInt32(raw, x * 4);
                            var r = (byte)((pixel & xi.red_mask) >> Shift(xi.red_mask));
                            var g = (byte)((pixel & xi.green_mask) >> Shift(xi.green_mask));
                            var b = (byte)((pixel & xi.blue_mask) >> Shift(xi.blue_mask));
                            outBytes[x * 4] = b;
                            outBytes[x * 4 + 1] = g;
                            outBytes[x * 4 + 2] = r;
                            outBytes[x * 4 + 3] = 0xFF;
                        }
                        Marshal.Copy(outBytes, 0, IntPtr.Add(dest, y * bitmap.RowBytes), rowBytes);
                    }
                }

                using var image = SKImage.FromBitmap(bitmap);
                using var data = image.Encode(SKEncodedImageFormat.Jpeg, Math.Clamp(quality, 10, 95));
                return data.ToArray();
            }
            finally
            {
                _ = LinuxX11.XDestroyImage(imagePtr);
            }
        }
    }

    private static int Shift(nuint mask)
    {
        var shift = 0;
        while (mask != 0 && (mask & 1) == 0)
        {
            mask >>= 1;
            shift++;
        }
        return shift;
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_display == IntPtr.Zero) return;
            _ = LinuxX11.XCloseDisplay(_display);
            _display = IntPtr.Zero;
        }
    }
}

/// <summary>Inyección de ratón/teclado en X11 mediante XWarpPointer y XTest.</summary>
public static class LinuxInput
{
    private static readonly object Gate = new();
    private static IntPtr _display = IntPtr.Zero;
    private static IntPtr _root = IntPtr.Zero;

    /// <summary>Prepara uinput (Wayland/X11) con el tamaño del monitor remoto.</summary>
    public static bool Configure(int width, int height)
    {
        var ready = LinuxUInput.Instance.Initialize(width, height);
        if (ready)
            Log.Write("Entrada Linux: uinput activo (ratón absoluto + teclado).");
        return ready;
    }

    private static bool Ensure()
    {
        if (_display != IntPtr.Zero) return true;
        try
        {
            LinuxX11.InstallErrorHandler();
            _display = LinuxX11.XOpenDisplayString(null);
            if (_display == IntPtr.Zero) return false;
            _root = LinuxX11.XDefaultRootWindow(_display);
            return true;
        }
        catch
        {
            _display = IntPtr.Zero;
            return false;
        }
    }

    public static void MoveTo(int x, int y)
    {
        if (LinuxUInput.Instance.MoveTo(x, y)) return;
        lock (Gate)
        {
            if (!Ensure()) return;
            try
            {
                _ = LinuxX11.XWarpPointer(_display, IntPtr.Zero, _root, 0, 0, 0, 0, x, y);
                _ = LinuxX11.XFlush(_display);
            }
            catch { }
        }
    }

    public static void Button(string button, bool down)
    {
        if (LinuxUInput.Instance.Button(button, down)) return;
        lock (Gate)
        {
            if (!Ensure()) return;
            try
            {
                var number = button switch { "right" => 3u, "middle" => 2u, _ => 1u };
                _ = LinuxX11.XTestFakeButtonEvent(_display, number, down ? 1 : 0, 0);
                _ = LinuxX11.XFlush(_display);
            }
            catch { }
        }
    }

    public static void Wheel(int delta)
    {
        if (LinuxUInput.Instance.Wheel(delta)) return;
        lock (Gate)
        {
            if (!Ensure()) return;
            try
            {
                var number = delta >= 0 ? 4u : 5u;
                _ = LinuxX11.XTestFakeButtonEvent(_display, number, 1, 0);
                _ = LinuxX11.XTestFakeButtonEvent(_display, number, 0, 0);
                _ = LinuxX11.XFlush(_display);
            }
            catch { }
        }
    }

    public static void Key(int vk, bool down)
    {
        if (LinuxUInput.Instance.Key(vk, down)) return;
        var name = KeysymName(vk);
        if (name is null) return;
        lock (Gate)
        {
            if (!Ensure()) return;
            try
            {
                var keysym = LinuxX11.XStringToKeysym(name);
                if (keysym == 0) return;
                var code = LinuxX11.XKeysymToKeycode(_display, keysym);
                if (code == 0) return;
                _ = LinuxX11.XTestFakeKeyEvent(_display, code, down ? 1 : 0, 0);
                _ = LinuxX11.XFlush(_display);
            }
            catch { }
        }
    }

    private static string? KeysymName(int vk)
    {
        if (vk is >= 0x41 and <= 0x5A) return ((char)(vk + 0x20)).ToString();
        if (vk is >= 0x30 and <= 0x39) return ((char)vk).ToString();
        if (vk is >= 0x60 and <= 0x69) return "KP_" + (vk - 0x60);
        if (vk is >= 0x70 and <= 0x7B) return "F" + (vk - 0x6F);
        return vk switch
        {
            0x08 => "BackSpace",
            0x09 => "Tab",
            0x0D => "Return",
            0x1B => "Escape",
            0x20 => "space",
            0x21 => "Page_Up",
            0x22 => "Page_Down",
            0x23 => "End",
            0x24 => "Home",
            0x25 => "Left",
            0x26 => "Up",
            0x27 => "Right",
            0x28 => "Down",
            0x2D => "Insert",
            0x2E => "Delete",
            0xA0 or 0x10 => "Shift_L",
            0xA1 or 0x11 => "Shift_R",
            0xA2 or 0x12 => "Control_L",
            0xA3 => "Control_R",
            0xA4 or 0x13 => "Alt_L",
            0xA5 => "Alt_R",
            0x5B => "Super_L",
            0x5C => "Super_R",
            0xBA => "semicolon",
            0xBB => "equal",
            0xBC => "comma",
            0xBD => "minus",
            0xBE => "period",
            0xBF => "slash",
            0xC0 => "grave",
            0xDB => "bracketleft",
            0xDC => "backslash",
            0xDD => "bracketright",
            _ => null
        };
    }
}

internal static class LinuxX11
{
    private const string X11 = "libX11.so.6";
    private const string Xtst = "libXtst.so.6";

    public delegate int XErrorHandler(IntPtr display, IntPtr errorEvent);
    [DllImport(X11)] private static extern IntPtr XSetErrorHandler(XErrorHandler handler);
    private static readonly XErrorHandler ErrorHandler = (_, _) => 0;
    private static bool _errorHandlerInstalled;

    public static void InstallErrorHandler()
    {
        if (_errorHandlerInstalled) return;
        try
        {
            _ = XSetErrorHandler(ErrorHandler);
            _errorHandlerInstalled = true;
        }
        catch { }
    }

    public static (int Width, int Height) GetDisplaySize()
    {
        try
        {
            var display = XOpenDisplayString(null);
            if (display == IntPtr.Zero) return (0, 0);
            try
            {
                var screen = XDefaultScreen(display);
                return (XDisplayWidth(display, screen), XDisplayHeight(display, screen));
            }
            finally
            {
                _ = XCloseDisplay(display);
            }
        }
        catch
        {
            return (0, 0);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct XImage
    {
        public int width;
        public int height;
        public int xoffset;
        public int format;
        public IntPtr data;
        public int byte_order;
        public int bitmap_unit;
        public int bitmap_bit_order;
        public int bitmap_pad;
        public int depth;
        public int bytes_per_line;
        public int bits_per_pixel;
        public nuint red_mask;
        public nuint green_mask;
        public nuint blue_mask;
        public IntPtr obdata;
    }

    [DllImport(X11)] public static extern IntPtr XOpenDisplay(IntPtr name);
    public static IntPtr XOpenDisplayString(string? name)
    {
        if (string.IsNullOrEmpty(name)) return XOpenDisplay(IntPtr.Zero);
        var p = Marshal.StringToHGlobalAnsi(name);
        try { return XOpenDisplay(p); }
        finally { Marshal.FreeHGlobal(p); }
    }
    [DllImport(X11)] public static extern int XCloseDisplay(IntPtr display);
    [DllImport(X11)] public static extern IntPtr XDefaultRootWindow(IntPtr display);
    [DllImport(X11)] public static extern int XDefaultScreen(IntPtr display);
    [DllImport(X11)] public static extern int XDisplayWidth(IntPtr display, int screen);
    [DllImport(X11)] public static extern int XDisplayHeight(IntPtr display, int screen);
    [DllImport(X11)] public static extern IntPtr XGetImage(IntPtr display, IntPtr drawable,
        int x, int y, uint width, uint height, nuint planeMask, int format);
    [DllImport(X11)] public static extern int XDestroyImage(IntPtr image);
    [DllImport(X11)] public static extern int XWarpPointer(IntPtr display, IntPtr srcW, IntPtr destW,
        int srcX, int srcY, uint srcWidth, uint srcHeight, int destX, int destY);
    [DllImport(X11)] public static extern int XFlush(IntPtr display);
    [DllImport(X11)] private static extern nuint XStringToKeysymNative(IntPtr name);
    public static nuint XStringToKeysym(string name)
    {
        var p = Marshal.StringToHGlobalAnsi(name);
        try { return XStringToKeysymNative(p); }
        finally { Marshal.FreeHGlobal(p); }
    }
    [DllImport(X11)] public static extern byte XKeysymToKeycode(IntPtr display, nuint keysym);
    [DllImport(Xtst)] public static extern int XTestFakeKeyEvent(IntPtr display, uint keycode, int isPress, nuint delay);
    [DllImport(Xtst)] public static extern int XTestFakeButtonEvent(IntPtr display, uint button, int isPress, nuint delay);
}
