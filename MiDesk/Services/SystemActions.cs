// Copyright (c) 2026 Juan Ramon Martin <zerotools@hotmail.com>
// Licencia MIT. Ver el fichero LICENSE en la raiz del proyecto.

using System.Diagnostics;
using System.Runtime.InteropServices;

namespace MiDesk.Services;

/// <summary>Acciones de sistema que el invitado puede solicitar si tiene permiso.</summary>
public static class SystemActions
{
    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool LockWorkStation();

    [DllImport("sas.dll")]
    private static extern void SendSAS([MarshalAs(UnmanagedType.Bool)] bool asUser);

    // SendSAS(true) es lo correcto cuando la llamada parte de un proceso de usuario
    // (no de un servicio de sistema).
    internal const bool SasAsUser = true;

    internal static bool IsKnownAction(string action) =>
        action is "lock" or "logoff" or "restart" or "switch_user" or "elevate" or "sas";

    public static (bool Ok, string Message) Execute(string action)
    {
        try
        {
            switch (action)
            {
                case "lock":
                    return LockWorkStation()
                        ? (true, "Puesto de trabajo bloqueado.")
                        : (false, "No se pudo bloquear el puesto de trabajo.");

                case "logoff":
                    return Run("shutdown.exe", "/l", "Cerrando la sesión del usuario…");

                case "restart":
                    return Run("shutdown.exe", "/r /t 0", "Reiniciando el equipo remoto…");

                case "switch_user":
                    return Run("tsdiscon.exe", "", "Cambiando de usuario…");

                case "elevate":
                    Process.Start(new ProcessStartInfo("cmd.exe", "/c")
                    {
                        Verb = "runas",
                        UseShellExecute = true,
                        WindowStyle = ProcessWindowStyle.Minimized
                    });
                    return (true, "Solicitud de elevación enviada. Acepte el aviso UAC en el equipo remoto.");

                case "sas":
                    SendSAS(SasAsUser);
                    return (true, "Ctrl+Alt+Del enviado (requiere uiAccess en el proceso).");

                default:
                    return (false, "Acción no reconocida.");
            }
        }
        catch (Exception ex)
        {
            return (false, ex.Message);
        }
    }

    public static (bool Ok, string Message) Print(string path)
    {
        try
        {
            Process.Start(new ProcessStartInfo(path)
            {
                Verb = "print",
                UseShellExecute = true
            });
            return (true, "Archivo enviado a la impresora del host.");
        }
        catch
        {
            try
            {
                Process.Start(new ProcessStartInfo("notepad.exe", $"/p \"{path}\"")
                {
                    UseShellExecute = false,
                    CreateNoWindow = true
                });
                return (true, "Archivo enviado a imprimir (notepad).");
            }
            catch (Exception ex)
            {
                return (false, ex.Message);
            }
        }
    }

    private static (bool Ok, string Message) Run(string file, string arguments, string message)
    {
        var process = Process.Start(new ProcessStartInfo(file, arguments)
        {
            UseShellExecute = false,
            CreateNoWindow = true
        });
        return process is null ? (false, "No se pudo iniciar " + file) : (true, message);
    }
}
