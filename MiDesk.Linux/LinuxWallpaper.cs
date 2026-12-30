// Copyright (c) 2026 Juan Ramon Martin <zerotools@hotmail.com>
// Licencia MIT. Ver el fichero LICENSE en la raiz del proyecto.

using System.Diagnostics;
using SkiaSharp;

namespace MiDesk.Linux;

/// <summary>
/// Lee el fondo de escritorio del usuario (GNOME) y lo reduce a un JPEG pequeño,
/// para que el invitado pueda mostrarlo en «Sesiones recientes».
/// </summary>
public static class LinuxWallpaper
{
    /// <summary>Ruta del fichero de fondo actual, o null si no hay imagen.</summary>
    public static string? FindPath()
    {
        var dark = ReadSetting("org.gnome.desktop.interface", "color-scheme") == "prefer-dark";
        var keys = dark
            ? new[] { "picture-uri-dark", "picture-uri" }
            : new[] { "picture-uri", "picture-uri-dark" };

        foreach (var key in keys)
        {
            var value = ReadSetting("org.gnome.desktop.background", key);
            if (string.IsNullOrWhiteSpace(value) || value == "none") continue;
            try
            {
                if (value.StartsWith("file://", StringComparison.Ordinal))
                {
                    var local = new Uri(value).LocalPath;
                    if (File.Exists(local)) return local;
                }
                else if (File.Exists(value))
                {
                    return value;
                }
            }
            catch
            {
                // valor no interpretable: se prueba el siguiente
            }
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
            using var stream = File.OpenRead(path);
            using var bitmap = SKBitmap.Decode(stream);
            if (bitmap is null || bitmap.Width <= 0 || bitmap.Height <= 0) return null;

            var w = Math.Min(width, bitmap.Width);
            var h = Math.Max(1, (int)Math.Round(bitmap.Height * (w / (double)bitmap.Width)));
            using var resized = bitmap.Resize(new SKImageInfo(w, h), SKFilterQuality.Medium);
            if (resized is null) return null;
            using var image = SKImage.FromBitmap(resized);
            using var data = image.Encode(SKEncodedImageFormat.Jpeg, quality);
            return data?.ToArray();
        }
        catch
        {
            return null;
        }
    }

    private static string? ReadSetting(string schema, string key)
    {
        try
        {
            var psi = new ProcessStartInfo("gsettings", $"get {schema} {key}")
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };
            using var process = Process.Start(psi);
            if (process is null) return null;
            var output = process.StandardOutput.ReadToEndAsync();
            _ = process.StandardError.ReadToEndAsync();
            using var cts = new CancellationTokenSource(3000);
            try
            {
                process.WaitForExitAsync(cts.Token).GetAwaiter().GetResult();
            }
            catch (OperationCanceledException)
            {
                try { process.Kill(entireProcessTree: true); } catch { }
                return null;
            }
            if (process.ExitCode != 0) return null;
            return output.GetAwaiter().GetResult().Trim().Trim('\'').Trim('"');
        }
        catch
        {
            return null;
        }
    }
}
