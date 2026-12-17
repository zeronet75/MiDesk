// Copyright (c) 2026 Juan Ramon Martin <zerotools@hotmail.com>
// Licencia MIT. Ver el fichero LICENSE en la raiz del proyecto.

using System.IO;

namespace MiDesk.Services;

/// <summary>Borra las grabaciones antiguas para que la carpeta no crezca sin límite.</summary>
public static class RecordingCleanup
{
    /// <summary>
    /// Elimina los .mp4 con más de <paramref name="days"/> días de la carpeta.
    /// Con 0 (o menos) no se borra nada. Devuelve cuántos ficheros se borraron.
    /// </summary>
    public static int Run(string? directory, int days)
    {
        if (days <= 0 || string.IsNullOrWhiteSpace(directory)) return 0;
        var cutoff = DateTime.Now.AddDays(-days);
        var removed = 0;
        try
        {
            if (!Directory.Exists(directory)) return 0;
            foreach (var file in Directory.GetFiles(directory, "*.mp4"))
            {
                try
                {
                    if (File.GetLastWriteTime(file) >= cutoff) continue;
                    File.Delete(file);
                    removed++;
                }
                catch
                {
                    // fichero en uso o sin permisos: se deja para la próxima
                }
            }
        }
        catch
        {
            // carpeta ilegible: no se toca nada
        }
        return removed;
    }
}
