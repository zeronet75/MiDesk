// Copyright (c) 2026 Juan Ramon Martin <zerotools@hotmail.com>
// Licencia MIT. Ver el fichero LICENSE en la raiz del proyecto.

namespace MiDesk.Services;

public static class Log
{
    private static readonly object Gate = new();
    private const long MaxBytes = 5 * 1024 * 1024;
    private const int KeepFiles = 3;

    public static string PathFile =>
        System.IO.Path.Combine(ConfigStore.DataDir, "midesk.log");

    public static void Write(string message)
    {
        try
        {
            lock (Gate)
            {
                Directory.CreateDirectory(ConfigStore.DataDir);
                RotateIfNeeded();
                File.AppendAllText(PathFile,
                    $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff}  {message}{Environment.NewLine}");
            }
        }
        catch
        {
            // el log nunca debe tumbar la aplicación
        }
        System.Diagnostics.Debug.WriteLine(message);
    }

    /// <summary>Si el log pasa de 5 MB, se guarda como .1 y se conservan los 3 anteriores.</summary>
    private static void RotateIfNeeded()
    {
        var info = new System.IO.FileInfo(PathFile);
        if (!info.Exists || info.Length < MaxBytes) return;

        var last = PathFile + "." + KeepFiles;
        if (File.Exists(last)) File.Delete(last);
        for (var i = KeepFiles - 1; i >= 1; i--)
        {
            var from = PathFile + "." + i;
            var to = PathFile + "." + (i + 1);
            if (File.Exists(from)) File.Move(from, to, overwrite: true);
        }
        File.Move(PathFile, PathFile + ".1", overwrite: true);
    }
}
