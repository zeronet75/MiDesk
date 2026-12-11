namespace MiDesk.Services.Recording;

/// <summary>Construye rutas de grabación con prefijo configurable y nombre seguro.</summary>
public static class RecordingPaths
{
    public static string Build(string directory, string prefix, string kind)
    {
        Directory.CreateDirectory(directory);

        var safe = new string((prefix ?? "").Where(c => !Path.GetInvalidFileNameChars().Contains(c)).ToArray()).Trim();
        if (string.IsNullOrEmpty(safe)) safe = "midesk";

        var basePath = Path.Combine(directory, $"{safe}_{kind}_{DateTime.Now:yyyyMMdd_HHmmss}");
        var path = basePath + ".mp4";
        var index = 1;
        while (File.Exists(path)) path = $"{basePath}_{index++}.mp4";
        return path;
    }
}
