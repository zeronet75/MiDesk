// Copyright (c) 2026 Juan Ramon Martin <zerotools@hotmail.com>
// Licencia MIT. Ver el fichero LICENSE en la raiz del proyecto.

using Microsoft.Win32;

namespace MiDesk.Services;

/// <summary>Alta/baja de MiDesk en el arranque de Windows (HKCU\...\Run).</summary>
public static class StartupService
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "MiDesk";

    public static string BuildCommand(string exePath) => $"\"{exePath}\" --tray";

    public static void SetEnabled(bool enabled, string? exePath = null)
    {
        using var key = Registry.CurrentUser.OpenSubKey(RunKey, writable: true);
        if (key is null) return;

        if (enabled)
        {
            var command = BuildCommand(exePath ?? Environment.ProcessPath ?? "MiDesk.exe");
            if (key.GetValue(ValueName) is string current &&
                string.Equals(current, command, StringComparison.Ordinal))
                return;
            key.SetValue(ValueName, command);
        }
        else
        {
            key.DeleteValue(ValueName, throwOnMissingValue: false);
        }
    }

    public static bool IsEnabled()
    {
        using var key = Registry.CurrentUser.OpenSubKey(RunKey);
        return key?.GetValue(ValueName) is string;
    }
}
