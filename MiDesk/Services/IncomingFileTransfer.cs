// Copyright (c) 2026 Juan Ramon Martin <zerotools@hotmail.com>
// Licencia MIT. Ver el fichero LICENSE en la raiz del proyecto.

namespace MiDesk.Services;

/// <summary>
/// Recepción de un archivo con reanudación. Cuando el emisor envía una
/// <see cref="FileStartDto.ResumeKey"/> se escribe en un fichero parcial estable
/// («.midesk-part») y solo se renombra al nombre final al completarse; si la
/// conexión se corta, la parte se conserva para continuar en el siguiente intento.
/// Sin clave se mantiene el comportamiento clásico (nombre único, sin reanudar).
/// </summary>
public sealed class IncomingFileTransfer : IDisposable
{
    private readonly string _directory;
    private readonly string _finalName;
    private readonly bool _partial;
    private bool _completed;

    public FileStream Stream { get; }
    public string Path { get; }
    public long Total { get; }
    /// <summary>Desplazamiento desde el que continúa esta transferencia.</summary>
    public long Offset { get; }

    private IncomingFileTransfer(FileStream stream, string path, string directory,
        string finalName, long total, long offset, bool partial)
    {
        Stream = stream;
        Path = path;
        _directory = directory;
        _finalName = finalName;
        Total = total;
        Offset = offset;
        _partial = partial;
    }

    /// <summary>
    /// Abre el destino. Con clave de reanudación reutiliza la parte previa (mismo nombre,
    /// tamaño y clave) y devuelve su longitud como <paramref name="offset"/>; si no hay
    /// parte, empieza de cero. Sin clave, crea un nombre único como siempre.
    /// </summary>
    public static IncomingFileTransfer Begin(string directory, FileStartDto start, out long offset)
    {
        if (string.IsNullOrWhiteSpace(directory))
            throw new ArgumentException("La carpeta de destino está vacía.", nameof(directory));
        Directory.CreateDirectory(directory);
        var name = string.IsNullOrWhiteSpace(start.Name)
            ? "archivo"
            : FileNames.ValidateName(System.IO.Path.GetFileName(start.Name));

        if (!string.IsNullOrWhiteSpace(start.ResumeKey) && start.Size > 0)
        {
            CleanupParts(directory);
            var part = FileNames.PartPath(directory, name, start.Size, start.ResumeKey);
            if (File.Exists(part))
            {
                var stream = new FileStream(part, FileMode.Open, FileAccess.Write, FileShare.None);
                offset = stream.Length;
                if (offset > start.Size)
                {
                    // Parte incoherente (archivo cambiado): se descarta y se empieza de cero.
                    stream.SetLength(0);
                    offset = 0;
                }
                return new IncomingFileTransfer(stream, part, directory, name, start.Size, offset, true);
            }

            var fresh = new FileStream(part, FileMode.Create, FileAccess.Write, FileShare.None);
            offset = 0;
            return new IncomingFileTransfer(fresh, part, directory, name, start.Size, 0, true);
        }

        var unique = FileNames.OpenUnique(directory, name, out var path);
        offset = 0;
        return new IncomingFileTransfer(unique, path, directory, name, start.Size, 0, false);
    }

    /// <summary>Escribe un fragmento en su desplazamiento exacto.</summary>
    public async Task WriteAsync(byte[] data, long chunkOffset, CancellationToken ct)
    {
        Stream.Position = chunkOffset;
        await Stream.WriteAsync(data, ct);
    }

    /// <summary>
    /// Cierra la transferencia. Si era parcial, la renombra a un nombre final único y
    /// devuelve esa ruta; si no, devuelve la ruta ya usada.
    /// </summary>
    public async Task<string> CompleteAsync(CancellationToken ct)
    {
        await Stream.FlushAsync(ct);
        Stream.Dispose();
        _completed = true;
        if (!_partial) return Path;
        var final = FileNames.UniquePath(_directory, _finalName);
        File.Move(Path, final, overwrite: false);
        return final;
    }

    /// <summary>
    /// Cancela la recepción. Con <paramref name="keepPartial"/> se conserva la parte para
    /// reanudar después; un archivo no parcial se borra siempre.
    /// </summary>
    public void Abort(bool keepPartial)
    {
        try { Stream.Dispose(); } catch { }
        if (_partial && keepPartial) return;
        try { if (File.Exists(Path)) File.Delete(Path); } catch { }
    }

    public void Dispose()
    {
        try { Stream.Dispose(); } catch { }
        // Las partes incompletas se conservan a propósito salvo que se llame a Abort.
        _ = _completed;
    }

    /// <summary>Borra partes abandonadas (por defecto, con más de 7 días).</summary>
    public static void CleanupParts(string directory, TimeSpan? maxAge = null)
    {
        try
        {
            if (!Directory.Exists(directory)) return;
            var limit = DateTime.UtcNow - (maxAge ?? TimeSpan.FromDays(7));
            foreach (var file in Directory.EnumerateFiles(directory, "*.midesk-part"))
            {
                try
                {
                    if (File.GetLastWriteTimeUtc(file) < limit) File.Delete(file);
                }
                catch
                {
                    // una parte en uso no debe impedir la transferencia
                }
            }
        }
        catch
        {
            // la limpieza es opcional
        }
    }
}
