// Copyright (c) 2026 Juan Ramon Martin <zerotools@hotmail.com>
// Licencia MIT. Ver el fichero LICENSE en la raiz del proyecto.

using System;
using System.Runtime.InteropServices;

namespace MiDesk.Services;

/// <summary>
/// Dibuja el cursor real de Windows (forma, transparencia y punto activo) sobre un
/// fotograma BGRA. Funciona con cursores con canal alfa y con los monocromos antiguos.
/// </summary>
public static class CursorRenderer
{
    private const int CursorShowing = 0x00000001;
    private const int BiRgb = 0;

    private static readonly object Gate = new();
    private static IntPtr _cachedHandle;
    private static CursorBitmap? _cached;
    private static long _cachedAt;

    [StructLayout(LayoutKind.Sequential)]
    private struct Point
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct CursorInfo
    {
        public int Size;
        public int Flags;
        public IntPtr Handle;
        public Point Position;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct IconInfo
    {
        [MarshalAs(UnmanagedType.Bool)] public bool IsIcon;
        public int HotspotX;
        public int HotspotY;
        public IntPtr Mask;
        public IntPtr Color;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Bitmap
    {
        public int Type;
        public int Width;
        public int Height;
        public int WidthBytes;
        public short Planes;
        public short BitsPerPixel;
        public IntPtr Bits;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BitmapInfoHeader
    {
        public int Size;
        public int Width;
        public int Height;
        public short Planes;
        public short BitCount;
        public int Compression;
        public int SizeImage;
        public int XPelsPerMeter;
        public int YPelsPerMeter;
        public int ClrUsed;
        public int ClrImportant;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BitmapInfo
    {
        public BitmapInfoHeader Header;
        public int Colors;
    }

    [DllImport("user32.dll")] private static extern bool GetCursorInfo(ref CursorInfo info);
    [DllImport("user32.dll")] private static extern bool GetIconInfo(IntPtr icon, out IconInfo info);
    [DllImport("user32.dll")] private static extern IntPtr GetDC(IntPtr window);
    [DllImport("user32.dll")] private static extern int ReleaseDC(IntPtr window, IntPtr dc);
    [DllImport("gdi32.dll")] private static extern int GetObject(IntPtr handle, int size, out Bitmap bitmap);
    [DllImport("gdi32.dll")] private static extern int GetDIBits(IntPtr dc, IntPtr bitmap, uint start,
        uint lines, byte[] bits, ref BitmapInfo info, uint usage);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr handle);

    /// <summary>Dibuja el cursor actual; originX/originY son las coordenadas del monitor.</summary>
    public static void Draw(byte[] frame, int width, int height, int originX, int originY)
    {
        if (frame.Length < width * height * 4) return;

        var info = new CursorInfo { Size = Marshal.SizeOf<CursorInfo>() };
        if (!GetCursorInfo(ref info)) return;
        if ((info.Flags & CursorShowing) == 0 || info.Handle == IntPtr.Zero) return;

        var cursor = GetShape(info.Handle);
        if (cursor is null) return;

        var x = info.Position.X - originX - cursor.HotspotX;
        var y = info.Position.Y - originY - cursor.HotspotY;
        Blend(frame, width, height, x, y, cursor);
    }

    internal static void Blend(byte[] frame, int frameWidth, int frameHeight, int x, int y,
        CursorBitmap cursor)
    {
        var left = Math.Max(0, x);
        var top = Math.Max(0, y);
        var right = Math.Min(frameWidth, x + cursor.Width);
        var bottom = Math.Min(frameHeight, y + cursor.Height);
        if (left >= right || top >= bottom) return;

        for (var py = top; py < bottom; py++)
        {
            var sourceRow = (py - y) * cursor.Width;
            var targetRow = py * frameWidth;
            for (var px = left; px < right; px++)
            {
                var source = (sourceRow + (px - x)) * 4;
                var alpha = cursor.Pixels[source + 3];
                if (alpha == 0) continue;

                var target = (targetRow + px) * 4;
                if (alpha == 255)
                {
                    frame[target] = cursor.Pixels[source];
                    frame[target + 1] = cursor.Pixels[source + 1];
                    frame[target + 2] = cursor.Pixels[source + 2];
                    frame[target + 3] = 255;
                    continue;
                }

                var inverse = 255 - alpha;
                frame[target] = (byte)((cursor.Pixels[source] * alpha + frame[target] * inverse + 127) / 255);
                frame[target + 1] = (byte)((cursor.Pixels[source + 1] * alpha + frame[target + 1] * inverse + 127) / 255);
                frame[target + 2] = (byte)((cursor.Pixels[source + 2] * alpha + frame[target + 2] * inverse + 127) / 255);
                frame[target + 3] = 255;
            }
        }
    }

    private static CursorBitmap? GetShape(IntPtr handle)
    {
        lock (Gate)
        {
            var now = Environment.TickCount64;
            if (handle == _cachedHandle && _cached is not null && now - _cachedAt < 250)
                return _cached;

            var shape = Load(handle);
            _cachedHandle = handle;
            _cached = shape;
            _cachedAt = now;
            return shape;
        }
    }

    private static CursorBitmap? Load(IntPtr handle)
    {
        if (!GetIconInfo(handle, out var icon)) return null;

        try
        {
            var hasColor = icon.Color != IntPtr.Zero;
            var source = hasColor ? icon.Color : icon.Mask;
            if (GetObject(source, Marshal.SizeOf<Bitmap>(), out var bitmap) == 0) return null;

            var width = bitmap.Width;
            var totalHeight = bitmap.Height;
            var height = hasColor ? totalHeight : totalHeight / 2;
            if (width is <= 0 or > 256 || height is <= 0 or > 256) return null;

            var mask = icon.Mask != IntPtr.Zero ? ReadBits(icon.Mask, width, totalHeight, 1) : null;
            var pixels = hasColor
                ? ReadBits(icon.Color, width, height, 32)
                : BuildMonochrome(mask, width, height);

            if (pixels is null) return null;
            if (hasColor) ApplyMask(pixels, mask, width, height);

            return new CursorBitmap(width, height, icon.HotspotX, icon.HotspotY, pixels);
        }
        finally
        {
            if (icon.Mask != IntPtr.Zero) _ = DeleteObject(icon.Mask);
            if (icon.Color != IntPtr.Zero) _ = DeleteObject(icon.Color);
        }
    }

    private static byte[]? ReadBits(IntPtr handle, int width, int height, short bitsPerPixel)
    {
        var info = new BitmapInfo();
        info.Header.Size = Marshal.SizeOf<BitmapInfoHeader>();
        info.Header.Width = width;
        info.Header.Height = -height;
        info.Header.Planes = 1;
        info.Header.BitCount = bitsPerPixel;
        info.Header.Compression = BiRgb;

        var stride = ((width * bitsPerPixel + 31) / 32) * 4;
        var data = new byte[stride * height];
        var dc = GetDC(IntPtr.Zero);
        try
        {
            if (GetDIBits(dc, handle, 0, (uint)height, data, ref info, 0) == 0) return null;
        }
        finally
        {
            _ = ReleaseDC(IntPtr.Zero, dc);
        }
        return data;
    }

    private static byte[] BuildMonochrome(byte[]? mask, int width, int height)
    {
        var pixels = new byte[width * height * 4];
        if (mask is null) return pixels;

        var stride = ((width + 31) / 32) * 4;
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var andBit = ReadBit(mask, stride, y, x);
                var xorBit = ReadBit(mask, stride, height + y, x);
                var index = (y * width + x) * 4;
                if (andBit) continue;

                var value = xorBit ? (byte)255 : (byte)0;
                pixels[index] = value;
                pixels[index + 1] = value;
                pixels[index + 2] = value;
                pixels[index + 3] = 255;
            }
        }
        return pixels;
    }

    /// <summary>El bit AND a 1 significa transparente; se respeta aunque haya canal alfa.</summary>
    private static void ApplyMask(byte[] pixels, byte[]? mask, int width, int height)
    {
        if (mask is null) return;

        var stride = ((width + 31) / 32) * 4;
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                if (ReadBit(mask, stride, y, x)) pixels[(y * width + x) * 4 + 3] = 0;
            }
        }
    }

    private static bool ReadBit(byte[] data, int stride, int row, int column)
    {
        var index = row * stride + (column / 8);
        if (index < 0 || index >= data.Length) return false;
        return (data[index] & (0x80 >> (column % 8))) != 0;
    }
}

internal sealed record CursorBitmap(int Width, int Height, int HotspotX, int HotspotY, byte[] Pixels);
