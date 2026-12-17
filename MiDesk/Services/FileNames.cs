// Copyright (c) 2026 Juan Ramon Martin <zerotools@hotmail.com>
// Licencia MIT. Ver el fichero LICENSE en la raiz del proyecto.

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

    private static string ValidateName(string? fileName)
    {
        if (string.IsNullOrWhiteSpace(fileName))
            throw new ArgumentException("El nombre del archivo está vacío.", nameof(fileName));
        var name = fileName.Trim();
        if (name is "." or "..")
            throw new ArgumentException("Nombre de archivo no válido.", nameof(fileName));
        if (Path.IsPathRooted(name) || name.Contains('/') || name.Contains('\\') ||
            !string.Equals(Path.GetFileName(name), name, StringComparison.Ordinal))
            throw new ArgumentException("El nombre del archivo no puede contener rutas.", nameof(fileName));
        if (name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
            name.Any(c => char.IsControl(c)))
            throw new ArgumentException("El nombre del archivo contiene caracteres no válidos.", nameof(fileName));
        return name;
    }

    /// <summary>
    /// Crea un archivo nuevo de forma atómica (FileMode.CreateNew), sin sobrescribir ni
    /// sufrir carreras TOCTOU. Rechaza nombres vacíos, «.»/«..» y rutas.
    /// </summary>
    public static FileStream OpenUnique(string directory, string? fileName, out string path)
    {
        if (string.IsNullOrWhiteSpace(directory))
            throw new ArgumentException("La carpeta de destino está vacía.", nameof(directory));
        var name = ValidateName(fileName);
        Directory.CreateDirectory(directory);

        var stem = Path.GetFileNameWithoutExtension(name);
        var ext = Path.GetExtension(name);
        for (var i = 0; i < 10000; i++)
        {
            var candidate = i == 0
                ? Path.Combine(directory, name)
                : Path.Combine(directory, $"{stem} ({i}){ext}");
            try
            {
                var stream = new FileStream(candidate, FileMode.CreateNew, FileAccess.Write,
                    FileShare.None);
                path = candidate;
                return stream;
            }
            catch (IOException) when (File.Exists(candidate))
            {
                // Nombre ocupado: se prueba el siguiente.
            }
        }

        var fallback = Path.Combine(directory, $"{stem} ({Guid.NewGuid():N}){ext}");
        try
        {
            var stream = new FileStream(fallback, FileMode.CreateNew, FileAccess.Write,
                FileShare.None);
            path = fallback;
            return stream;
        }
        catch (IOException ex)
        {
            throw new IOException("No se pudo crear un nombre de archivo único.", ex);
        }
    }

    public static (string Path, FileStream Stream) CreateUnique(string directory, string? fileName)
    {
        var stream = OpenUnique(directory, fileName, out var path);
        return (path, stream);
    }
}
