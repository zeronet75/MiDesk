// Copyright (c) 2026 Juan Ramon Martin <zerotools@hotmail.com>
// Licencia MIT. Ver el fichero LICENSE en la raiz del proyecto.

using System.Collections.Concurrent;

namespace MiDesk.Services;

/// <summary>
/// «Impresora virtual» sin driver: vigila una carpeta (por ejemplo la salida de
/// «Microsoft Print to PDF») y envía al equipo remoto cada documento que aparezca,
/// para que se imprima en su impresora. Los enviados se mueven a la subcarpeta
/// <see cref="SentFolderName"/> para no repetirlos.
/// </summary>
public sealed class PrintBridge : IDisposable
{
    public const string SentFolderName = "Enviados";

    private static readonly string[] Extensions =
    {
        ".pdf", ".txt", ".rtf", ".doc", ".docx", ".odt",
        ".xls", ".xlsx", ".ods", ".ppt", ".pptx",
        ".jpg", ".jpeg", ".png", ".tif", ".tiff"
    };

    private readonly string _folder;
    private readonly Func<string, Task> _send;
    private readonly ConcurrentDictionary<string, (long Size, DateTime Modified, int Stable)> _pending = new();

    private FileSystemWatcher? _watcher;
    private CancellationTokenSource? _cts;

    public event Action<string>? Status;

    public PrintBridge(string folder, Func<string, Task> send)
    {
        _folder = folder;
        _send = send;
    }

    /// <summary>Ficheros que tiene sentido imprimir (y que no están ya en «Enviados»).</summary>
    public static bool IsPrintable(string path)
    {
        var extension = Path.GetExtension(path);
        if (!Extensions.Contains(extension, StringComparer.OrdinalIgnoreCase)) return false;

        // Solo la carpeta contenedora inmediata cuenta: que un ancestro se llame
        // «Enviados» (p. ej. C:\Enviados\tiradas\doc.pdf) no excluye el archivo.
        var directory = Path.GetDirectoryName(path);
        if (string.IsNullOrEmpty(directory)) return true;
        var parent = Path.GetFileName(directory.TrimEnd(
            Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        return !string.Equals(parent, SentFolderName, StringComparison.OrdinalIgnoreCase);
    }

    public void Start()
    {
        Directory.CreateDirectory(_folder);
        Directory.CreateDirectory(Path.Combine(_folder, SentFolderName));

        _watcher = new FileSystemWatcher(_folder)
        {
            IncludeSubdirectories = false,
            NotifyFilter = NotifyFilters.FileName | NotifyFilters.Size |
                           NotifyFilters.LastWrite | NotifyFilters.CreationTime
        };
        _watcher.Created += (_, e) => Queue(e.FullPath);
        _watcher.Renamed += (_, e) => Queue(e.FullPath);
        _watcher.Changed += (_, e) => Queue(e.FullPath);
        _watcher.EnableRaisingEvents = true;

        // Por si quedaron documentos de una sesión anterior.
        foreach (var file in Directory.EnumerateFiles(_folder)) Queue(file);

        _cts = new CancellationTokenSource();
        _ = Task.Run(() => ProcessLoopAsync(_cts.Token));
        Status?.Invoke($"Impresora: vigilando {_folder}");
    }

    private void Queue(string path)
    {
        if (!IsPrintable(path)) return;
        _pending[path] = (0, DateTime.MinValue, 0);
    }

    private async Task ProcessLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            foreach (var (path, state) in _pending.ToArray())
            {
                try
                {
                    var info = new FileInfo(path);
                    if (!info.Exists)
                    {
                        _pending.TryRemove(path, out _);
                        continue;
                    }
                    if (info.Length == 0) continue; // todavía escribiendo

                    if (info.Length == state.Size && info.LastWriteTimeUtc == state.Modified)
                    {
                        var stable = state.Stable + 1;
                        if (stable >= 2 && CanRead(path))
                        {
                            try
                            {
                                await _send(path);
                            }
                            catch (Exception ex) when (ex is not OperationCanceledException)
                            {
                                // Falla visible y reintento con respaldo (vuelve a contar estabilidad).
                                Log.Write($"Impresora virtual: no se pudo enviar {Path.GetFileName(path)}: {ex.Message}");
                                _pending[path] = (state.Size, state.Modified, 0);
                                continue;
                            }
                            if (MoveToSent(path))
                                _pending.TryRemove(path, out _);
                            else
                                _pending[path] = (info.Length, info.LastWriteTimeUtc, 0);
                        }
                        else
                        {
                            _pending[path] = (state.Size, state.Modified, stable);
                        }
                    }
                    else
                    {
                        _pending[path] = (info.Length, info.LastWriteTimeUtc, 0);
                    }
                }
                catch
                {
                    // archivo bloqueado o borrado a mitad: se reintenta en la siguiente vuelta
                }
            }

            try { await Task.Delay(TimeSpan.FromMilliseconds(750), ct); }
            catch (OperationCanceledException) { break; }
        }
    }

    private static bool CanRead(string path)
    {
        try
        {
            using var _ = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            return true;
        }
        catch
        {
            return false;
        }
    }

    internal bool MoveToSent(string path)
    {
        try
        {
            var sentFolder = Path.Combine(_folder, SentFolderName);
            Directory.CreateDirectory(sentFolder);

            var name = Path.GetFileName(path);
            var target = Path.Combine(sentFolder, name);
            while (File.Exists(target))
            {
                var suffix = Guid.NewGuid().ToString("N")[..8];
                target = Path.Combine(sentFolder,
                    $"{Path.GetFileNameWithoutExtension(path)}_" +
                    $"{DateTime.Now:yyyyMMdd_HHmmss_fff}_{suffix}{Path.GetExtension(path)}");
            }

            File.Move(path, target);
            return true;
        }
        catch
        {
            // si no se puede mover, se deja donde está; el usuario lo verá
            return false;
        }
    }

    public void Dispose()
    {
        try { _cts?.Cancel(); } catch { }
        if (_watcher is not null)
        {
            try { _watcher.EnableRaisingEvents = false; } catch { }
            _watcher.Dispose();
            _watcher = null;
        }
        _cts?.Dispose();
        _cts = null;
    }
}
