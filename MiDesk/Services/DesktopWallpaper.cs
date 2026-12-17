// Copyright (c) 2026 Juan Ramon Martin <zerotools@hotmail.com>
// Licencia MIT. Ver el fichero LICENSE en la raiz del proyecto.

using System;
using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;

namespace MiDesk.Services;

/// <summary>
/// Lee el fondo de escritorio del usuario actual y lo reduce a un JPEG pequeño,
/// para que las sesiones recientes puedan mostrar el escritorio del equipo remoto.
/// </summary>
public static class DesktopWallpaper
{
    /// <summary>Ruta del fichero de fondo actual, o null si no hay imagen (color sólido, etc.).</summary>
    public static string? FindPath()
    {
        if (!OperatingSystem.IsWindows()) return null;
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Control Panel\Desktop");
            if (key?.GetValue("Wallpaper") is string path && path.Length > 0 && File.Exists(path))
                return path;
        }
        catch
        {
            // sin acceso al registro: se prueba la copia procesada por Windows
        }
        try
        {
            var transcoded = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "Microsoft", "Windows", "Themes", "TranscodedWallpaper");
            if (File.Exists(transcoded)) return transcoded;
        }
        catch
        {
            // sin fondo disponible
        }
        return null;
    }

    /// <summary>Fondo reducido a <paramref name="width"/> píxeles de ancho como JPEG, o null.</summary>
    public static byte[]? Thumbnail(int width = 480, int quality = 70)
    {
        var path = FindPath();
        if (path is null) return null;
        try
        {
            using var file = File.OpenRead(path);
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.StreamSource = file;
            image.EndInit();
            image.Freeze();
            if (image.PixelWidth <= 0 || image.PixelHeight <= 0) return null;

            var scale = Math.Min(1.0, (double)width / image.PixelWidth);
            BitmapSource resized = scale < 1.0
                ? new TransformedBitmap(image, new ScaleTransform(scale, scale))
                : image;

            var encoder = new JpegBitmapEncoder { QualityLevel = quality };
            encoder.Frames.Add(BitmapFrame.Create(resized));
            using var ms = new MemoryStream();
            encoder.Save(ms);
            return ms.ToArray();
        }
        catch
        {
            return null;
        }
    }
}
