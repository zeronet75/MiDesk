// Copyright (c) 2026 Juan Ramon Martin <zerotools@hotmail.com>
// Licencia MIT. Ver el fichero LICENSE en la raiz del proyecto.

namespace MiDesk.Services.Recording;

/// <summary>Construye rutas de grabación con prefijo configurable y nombre seguro.</summary>
public static class RecordingPaths
{
    public static string Build(string directory, string prefix, string kind)
    {
        Directory.CreateDirectory(directory);

        var safe = new string((prefix ?? "").Where(c => !Path.GetInvalidFileNameChars().Contains(c)).ToArray()).Trim();
        if (string.IsNullOrEmpty(safe)) safe = "midesk";

        // Milisegundos + sufijo aleatorio: dos llamadas seguidas (o concurrentes)
        // nunca comparten nombre aunque ocurran en el mismo segundo.
        var path = "";
        do
        {
            var suffix = Guid.NewGuid().ToString("N")[..8];
            path = Path.Combine(directory, $"{safe}_{kind}_{DateTime.Now:yyyyMMdd_HHmmss_fff}_{suffix}.mp4");
        }
        while (File.Exists(path));
        return path;
    }
}
