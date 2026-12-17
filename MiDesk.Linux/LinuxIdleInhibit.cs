// Copyright (c) 2026 Juan Ramon Martin <zerotools@hotmail.com>
// Licencia MIT. Ver el fichero LICENSE en la raiz del proyecto.

using System.Diagnostics;
using MiDesk.Services;

namespace MiDesk.Linux;

/// <summary>
/// Mantiene inhibido el blanqueo/suspensión por inactividad de GNOME mientras haya
/// una sesión remota activa. Si no hay GNOME o falla D-Bus, no afecta a la sesión.
/// </summary>
public sealed class LinuxIdleInhibit : IDisposable
{
    private Process? _process;

    public static LinuxIdleInhibit TryStart(string scriptPath)
    {
        var inhibit = new LinuxIdleInhibit();
        try
        {
            if (!File.Exists(scriptPath)) return inhibit;
            var psi = new ProcessStartInfo("python3")
            {
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            };
            psi.ArgumentList.Add(scriptPath);
            var process = Process.Start(psi);
            if (process is null) return inhibit;
            inhibit._process = process;
            _ = Task.Run(async () =>
            {
                try
                {
                    var line = await process.StandardOutput.ReadLineAsync();
                    if (!string.IsNullOrWhiteSpace(line) && line.StartsWith("COOKIE=", StringComparison.Ordinal))
                        Log.Write("Inhibición de inactividad GNOME activa (" + line + ").");
                    else if (!string.IsNullOrWhiteSpace(line))
                        Log.Write("Inhibición de inactividad no disponible: " + line);
                }
                catch
                {
                    // el proceso terminó o el escritorio no es GNOME
                }
            });
        }
        catch (Exception ex)
        {
            Log.Write("Inhibición de inactividad: " + ex.Message);
        }
        return inhibit;
    }

    public void Dispose()
    {
        var process = _process;
        _process = null;
        if (process is null) return;
        try { process.Kill(true); } catch { }
        try { process.Dispose(); } catch { }
    }
}
