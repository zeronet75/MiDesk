// Copyright (c) 2026 Juan Ramon Martin <zerotools@hotmail.com>
// Licencia MIT. Ver el fichero LICENSE en la raiz del proyecto.

using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using Microsoft.Win32;

namespace MiDesk.Services;

/// <summary>
/// Impresora virtual real de Windows: crea una cola con el driver firmado de serie
/// «Microsoft Print To PDF» y un puerto local que deja el PDF en la carpeta vigilada
/// por <see cref="PrintBridge"/>. La instalación y el borrado piden UAC.
/// </summary>
public static class VirtualPrinterService
{
    public const string PrinterName = "MiDesk - Impresora virtual";
    public const string DriverName = "Microsoft Print To PDF";
    public const string JobFileName = "trabajo.pdf";

    private const string PrintersRegistryPath =
        @"SYSTEM\CurrentControlSet\Control\Print\Printers";

    private static readonly char[] LineSeparators = { '\r', '\n' };

    public static string DefaultFolder => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.CommonDocuments),
        "MiDesk Impresora Virtual");

    public static string ResolveFolder(string? folder)
    {
        var value = string.IsNullOrWhiteSpace(folder) ? DefaultFolder : folder.Trim();
        return Path.GetFullPath(value);
    }

    public static string ResolvePort(string? folder) =>
        Path.Combine(ResolveFolder(folder), JobFileName);

    internal static string ValidateFolder(string? folder)
    {
        var fullFolder = ResolveFolder(folder);
        if (!Path.IsPathRooted(fullFolder) ||
            fullFolder.StartsWith(@"\\", StringComparison.Ordinal) ||
            fullFolder.StartsWith("//", StringComparison.Ordinal))
        {
            throw new InvalidOperationException(
                "La carpeta de la impresora virtual debe ser una ruta local (por ejemplo C:\\...).");
        }
        return fullFolder;
    }

    /// <summary>True si existe la cola de impresión creada por MiDesk.</summary>
    public static bool IsInstalled
    {
        get
        {
            try
            {
                using var key = Registry.LocalMachine.OpenSubKey(
                    $@"{PrintersRegistryPath}\{PrinterName}");
                return key is not null;
            }
            catch
            {
                return false;
            }
        }
    }

    /// <summary>Puerto local actual de la impresora (vacío si no está instalada).</summary>
    public static string InstalledPort
    {
        get
        {
            try
            {
                using var key = Registry.LocalMachine.OpenSubKey(
                    $@"{PrintersRegistryPath}\{PrinterName}");
                return key?.GetValue("Port") as string ?? "";
            }
            catch
            {
                return "";
            }
        }
    }

    /// <summary>Instala o actualiza la impresora virtual apuntando a la carpeta indicada.</summary>
    public static void Install(string? folder)
    {
        var fullFolder = ValidateFolder(folder);
        Directory.CreateDirectory(fullFolder);
        var port = ResolvePort(fullFolder);
        RunElevated("install", port);
        Log.Write($"Impresora virtual instalada: '{PrinterName}' -> {port}");
    }

    /// <summary>Quita la impresora virtual y su puerto local.</summary>
    public static void Remove()
    {
        var port = ResolvePort(ConfigStore.Config.PrintWatchFolder);
        RunElevated("remove", port);
        Log.Write($"Impresora virtual retirada: '{PrinterName}'");
    }

    private static void RunElevated(string action, string port)
    {
        var id = Guid.NewGuid().ToString("N");
        var logPath = Path.Combine(Path.GetTempPath(), $"midesk-printer-{id}.log");
        try
        {
            // -EncodedCommand evita dejar un .ps1 en %TEMP% que pueda sustituirse
            // entre el UAC y la ejecución elevada.
            var script = BuildScript(action, PrinterName, port, logPath);
            var encoded = Convert.ToBase64String(Encoding.Unicode.GetBytes(script));
            var args = $"-NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -EncodedCommand {encoded}";
            var psi = new ProcessStartInfo("powershell.exe", args)
            {
                UseShellExecute = true,
                Verb = "runas",
                WindowStyle = ProcessWindowStyle.Hidden
            };
            try
            {
                using var process = Process.Start(psi)
                    ?? throw new InvalidOperationException("No se pudo iniciar el asistente de instalación.");
                if (!process.WaitForExit(60000))
                {
                    try { process.Kill(entireProcessTree: true); } catch { }
                    throw new TimeoutException("La instalación de la impresora no terminó a tiempo.");
                }
            }
            catch (Win32Exception ex) when (ex.NativeErrorCode == 1223)
            {
                throw new OperationCanceledException("Permiso de administrador cancelado.");
            }

            var result = File.Exists(logPath) ? File.ReadAllText(logPath).Trim() : "";
            if (result.Contains("OK", StringComparison.Ordinal)) return;

            const string errorPrefix = "ERROR=";
            var error = result
                .Split(LineSeparators, StringSplitOptions.RemoveEmptyEntries)
                .FirstOrDefault(line => line.StartsWith(errorPrefix, StringComparison.Ordinal));
            if (error is not null)
                throw new InvalidOperationException(error[errorPrefix.Length..].Trim());
            throw new InvalidOperationException(
                "Windows no confirmó la operación de la impresora" +
                (result.Length > 0 ? ": " + result : "."));
        }
        finally
        {
            try { File.Delete(logPath); } catch { }
        }
    }

    private static string EscapePowerShell(string value) =>
        value.Replace("'", "''", StringComparison.Ordinal);

    internal static string BuildScript(string action, string printerName, string portName, string logPath)
    {
        var header = new StringBuilder();
        header.Append("$Action = '").Append(EscapePowerShell(action)).Append("'\n");
        header.Append("$PrinterName = '").Append(EscapePowerShell(printerName)).Append("'\n");
        header.Append("$PortName = '").Append(EscapePowerShell(portName)).Append("'\n");
        header.Append("$LogPath = '").Append(EscapePowerShell(logPath)).Append("'\n");
        return header.ToString() + Script;
    }

    private const string Script = """
        function W($s) { Add-Content -LiteralPath $LogPath -Value $s -Encoding UTF8 }
        $ErrorActionPreference = 'Stop'
        try {
            if ($Action -eq 'install') {
                if (-not (Get-PrinterDriver -Name 'Microsoft Print To PDF' -ErrorAction SilentlyContinue)) {
                    throw 'No se encuentra el driver Microsoft Print To PDF en Windows.'
                }
                $old = Get-Printer -Name $PrinterName -ErrorAction SilentlyContinue
                if ($old) {
                    $oldPort = $old.PortName
                    Remove-Printer -Name $PrinterName -ErrorAction Stop
                    if ($oldPort) {
                        $op = Get-PrinterPort -ErrorAction SilentlyContinue | Where-Object { $_.Name -eq $oldPort }
                        if ($op) { Remove-PrinterPort -Name $oldPort -ErrorAction SilentlyContinue }
                    }
                }
                $existing = Get-PrinterPort -ErrorAction SilentlyContinue | Where-Object { $_.Name -eq $PortName }
                if ($existing) { Remove-PrinterPort -Name $PortName -ErrorAction SilentlyContinue }
                $folder = Split-Path -Parent $PortName
                if (-not (Test-Path -LiteralPath $folder)) {
                    New-Item -ItemType Directory -Force -Path $folder | Out-Null
                }
                Add-PrinterPort -Name $PortName -ErrorAction Stop
                Add-Printer -Name $PrinterName -DriverName 'Microsoft Print To PDF' -PortName $PortName -ErrorAction Stop
                W 'OK'
            } elseif ($Action -eq 'remove') {
                $old = Get-Printer -Name $PrinterName -ErrorAction SilentlyContinue
                $ports = @()
                if ($old) {
                    if ($old.PortName) { $ports += $old.PortName }
                    Remove-Printer -Name $PrinterName -ErrorAction Stop
                }
                if ($PortName) { $ports += $PortName }
                foreach ($pt in ($ports | Select-Object -Unique)) {
                    $ep = Get-PrinterPort -ErrorAction SilentlyContinue | Where-Object { $_.Name -eq $pt }
                    if ($ep) { Remove-PrinterPort -Name $pt -ErrorAction SilentlyContinue }
                }
                W 'OK'
            } else {
                throw "Acción no válida: $Action"
            }
        } catch {
            W ("ERROR=" + $_.Exception.Message)
            exit 1
        }
        """;
}
