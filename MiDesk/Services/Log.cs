// Copyright (c) 2026 Juan Ramon Martin <zerotools@hotmail.com>
// Licencia MIT. Ver el fichero LICENSE en la raiz del proyecto.

namespace MiDesk.Services;

public static class Log
{
    private static readonly object Gate = new();

    public static string PathFile =>
        System.IO.Path.Combine(ConfigStore.DataDir, "midesk.log");

    public static void Write(string message)
    {
        try
        {
            lock (Gate)
            {
                Directory.CreateDirectory(ConfigStore.DataDir);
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
}
