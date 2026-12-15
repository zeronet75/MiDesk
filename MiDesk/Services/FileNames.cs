namespace MiDesk.Services;

/// <summary>Utilidades para no sobrescribir archivos al recibir transferencias.</summary>
public static class FileNames
{
    public static string UniquePath(string directory, string? fileName)
    {
        var safe = string.IsNullOrWhiteSpace(fileName) ? "archivo" : Path.GetFileName(fileName);
        var candidate = Path.Combine(directory, safe);
        if (!File.Exists(candidate)) return candidate;

        var stem = Path.GetFileNameWithoutExtension(safe);
        var ext = Path.GetExtension(safe);
        for (var i = 1; i < 10000; i++)
        {
            candidate = Path.Combine(directory, $"{stem} ({i}){ext}");
            if (!File.Exists(candidate)) return candidate;
        }

        return Path.Combine(directory, $"{stem} ({Guid.NewGuid():N}){ext}");
    }
}
