// Copyright (c) 2026 Juan Ramon Martin <zerotools@hotmail.com>
// Licencia MIT. Ver el fichero LICENSE en la raiz del proyecto.

using System.IO;
using System.Windows.Media.Imaging;

namespace MiDesk.Services;

/// <summary>
/// Miniatura del último fotograma recibido de cada equipo, usada como fondo de las
/// tarjetas de sesiones recientes (igual que AnyDesk muestra el escritorio del cliente).
/// </summary>
public static class SessionThumbnails
{
    private const int MaxBytes = 4 * 1024 * 1024;

    public static string Dir => Path.Combine(ConfigStore.DataDir, "thumbs");

    public static string? PathFor(string id)
    {
        var safe = SafeName(id);
        return safe.Length == 0 ? null : Path.Combine(Dir, safe + ".jpg");
    }

    private static string SafeName(string? id)
    {
        if (string.IsNullOrWhiteSpace(id)) return "";
        var sb = new System.Text.StringBuilder(id.Length);
        foreach (var c in id.Trim())
            sb.Append(char.IsLetterOrDigit(c) || c is '-' or '_' ? c : '_');
        return sb.ToString();
    }

    /// <summary>Guarda el fotograma JPEG como miniatura del equipo indicado.</summary>
    public static void Save(string id, byte[]? jpeg)
    {
        if (jpeg is null || jpeg.Length == 0 || jpeg.Length > MaxBytes) return;
        var path = PathFor(id);
        if (path is null) return;
        try
        {
            Directory.CreateDirectory(Dir);
            var temp = path + ".tmp-" + Guid.NewGuid().ToString("N");
            File.WriteAllBytes(temp, jpeg);
            File.Move(temp, path, overwrite: true);
        }
        catch
        {
            // la miniatura es opcional: nunca debe romper la sesión
        }
    }

    /// <summary>Carga la miniatura del equipo, congelada para poder usarla en la interfaz.</summary>
    public static BitmapImage? Load(string id)
    {
        var path = PathFor(id);
        if (path is null || !File.Exists(path)) return null;
        try
        {
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.UriSource = new Uri(path);
            image.EndInit();
            image.Freeze();
            return image;
        }
        catch
        {
            return null;
        }
    }

    public static void Delete(string id)
    {
        var path = PathFor(id);
        if (path is null) return;
        try { if (File.Exists(path)) File.Delete(path); } catch { }
    }
}
