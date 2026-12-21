using System;
using System.IO;
using Android.App;
using Android.Graphics;
using Android.Graphics.Drawables;

namespace MiDesk.Droid;

/// <summary>
/// Fondo de escritorio del dispositivo como JPEG reducido, para la miniatura de
/// «Sesiones recientes» (el mismo mensaje «wallpaper» que envían Windows y Linux).
/// </summary>
public static class AndroidWallpaper
{
    /// <summary>Fondo actual en JPEG con el ancho máximo indicado, o null si no se puede leer.</summary>
    public static byte[]? Thumbnail(int width = 480, int quality = 70)
    {
        // Solo se crea un bitmap propio cuando el drawable no trae uno: ese se libera.
        Bitmap? created = null;
        try
        {
            // Android 13+ solo deja leer el fondo del sistema con «Acceso a todos los archivos»,
            // y el ajuste ni existe antes de Android 11 (API 30).
            if (!OperatingSystem.IsAndroidVersionAtLeast(30)) return null;
            if (!Android.OS.Environment.IsExternalStorageManager) return null;
            var manager = WallpaperManager.GetInstance(Application.Context);
            var drawable = manager?.Drawable;
            if (drawable is null) return null;

            Bitmap full;
            if ((drawable as BitmapDrawable)?.Bitmap is { } source)
            {
                full = source;
            }
            else
            {
                var w = Math.Max(1, drawable.IntrinsicWidth);
                var h = Math.Max(1, drawable.IntrinsicHeight);
                created = Bitmap.CreateBitmap(w, h, Bitmap.Config.Argb8888!)!;
                full = created;
                using var canvas = new Canvas(full);
                drawable.SetBounds(0, 0, w, h);
                drawable.Draw(canvas);
            }

            var scale = Math.Min(1f, width / (float)full.Width);
            var thumbWidth = Math.Max(1, (int)(full.Width * scale));
            var thumbHeight = Math.Max(1, (int)(full.Height * scale));
            using var thumb = Bitmap.CreateScaledBitmap(full, thumbWidth, thumbHeight, true)!;
            using var ms = new MemoryStream();
            thumb.Compress(Bitmap.CompressFormat.Jpeg!, quality, ms);
            return ms.ToArray();
        }
        catch (Exception ex)
        {
            // la miniatura es opcional: nunca debe impedir la sesión
            Android.Util.Log.Warn("MiDesk", "Fondo no disponible: " + ex.Message);
            return null;
        }
        finally
        {
            created?.Dispose();
        }
    }
}
