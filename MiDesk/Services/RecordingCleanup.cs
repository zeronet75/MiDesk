// Copyright (c) 2026 Juan Ramon Martin <zerotools@hotmail.com>
// Licencia MIT. Ver el fichero LICENSE en la raiz del proyecto.

using System.IO;
using System.Text.RegularExpressions;

namespace MiDesk.Services;

/// <summary>Borra las grabaciones antiguas para que la carpeta no crezca sin límite.</summary>
public static class RecordingCleanup
{
    // Nombres que genera RecordingPaths.Build:
    // <prefijo>_<pantalla|sesion|entrante>_<yyyyMMdd_HHmmss_fff>_<8 hex>.mp4
    private static readonly Regex RecordingName = new(
        @"^.+_(pantalla|sesion|entrante)_\d{8}_\d{6}_\d{3}_[0-9A-Fa-f]{8}\.mp4$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    /// <summary>True si el archivo tiene el patrón de nombre que genera MiDesk.</summary>
    public static bool IsRecordingFile(string path) =>
        RecordingName.IsMatch(Path.GetFileName(path));

    /// <summary>
    /// Elimina los .mp4 generados por MiDesk (según el nombre que crea RecordingPaths.Build)
    /// con más de <paramref name="days"/> días de la carpeta; nunca borra otros .mp4 ajenos.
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
                    if (!IsRecordingFile(file)) continue;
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
