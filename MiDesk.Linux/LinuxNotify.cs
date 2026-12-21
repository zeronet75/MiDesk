// Copyright (c) 2026 Juan Ramon Martin <zerotools@hotmail.com>
// Licencia MIT. Ver el fichero LICENSE en la raiz del proyecto.

using System.Diagnostics;

namespace MiDesk.Linux;

/// <summary>Notificaciones de escritorio y avisos sonoros portables en Linux.</summary>
public static class LinuxNotify
{
    private const string ChatSound = "/usr/share/sounds/freedesktop/stereo/message-new-instant.oga";
    private const string AlertSoundFile = "/usr/share/sounds/freedesktop/stereo/bell.oga";
    private const string IncomingSound = "/usr/share/sounds/freedesktop/stereo/dialog-warning.oga";
    private const string EndedSound = "/usr/share/sounds/freedesktop/stereo/complete.oga";

    public static void Show(string title, string body)
    {
        try
        {
            var psi = new ProcessStartInfo("notify-send")
            {
                UseShellExecute = false,
                CreateNoWindow = true
            };
            psi.ArgumentList.Add("-a");
            psi.ArgumentList.Add("MiDesk");
            psi.ArgumentList.Add(title);
            psi.ArgumentList.Add(body);
            Process.Start(psi)?.Dispose();
        }
        catch
        {
            // sin notify-send o sin bus de notificaciones
        }
    }

    public static void Chat()
    {
        Show("Mensaje de MiDesk", "Ha llegado un mensaje de chat nuevo.");
        PlaySound(ChatSound);
    }

    public static void Invitation(string title, string body) => Show(title, body);

    /// <summary>Solicitud de conexión entrante (igual que AlertSound.IncomingRequest en Windows).</summary>
    public static void IncomingRequest() => PlaySound(IncomingSound);

    /// <summary>La sesión terminó (cierre voluntario o desde el otro equipo).</summary>
    public static void SessionEnded() => PlaySound(EndedSound);

    public static void ConnectionLost() => PlaySound(AlertSoundFile);

    private static void PlaySound(string path)
    {
        if (!File.Exists(path)) return;
        foreach (var player in new[] { "pw-play", "paplay" })
        {
            try
            {
                var psi = new ProcessStartInfo(player)
                {
                    UseShellExecute = false,
                    CreateNoWindow = true
                };
                psi.ArgumentList.Add(path);
                var process = Process.Start(psi);
                if (process is not null)
                {
                    _ = Task.Run(async () =>
                    {
                        try
                        {
                            await process.WaitForExitAsync();
                            process.Dispose();
                        }
                        catch { }
                    });
                    return;
                }
            }
            catch
            {
                // probar el siguiente reproductor
            }
        }
    }
}
