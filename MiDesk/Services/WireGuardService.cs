// Copyright (c) 2026 Juan Ramon Martin <zerotools@hotmail.com>
// Licencia MIT. Ver el fichero LICENSE en la raiz del proyecto.

using System.Diagnostics;
using System.ComponentModel;

namespace MiDesk.Services;

/// <summary>
/// Integración con WireGuard instalado en el equipo. MiDesk genera las claves y el .conf,
/// instala el túnel como servicio (pide elevación) y lo retira cuando se le pide.
/// El túnel es de nivel IP: una interfaz aparte con sus direcciones (10.9.0.x).
/// </summary>
public static class WireGuardService
{
    public const string TunnelName = "midesk-vpn";
    public const string HostAddress = "10.9.0.1";
    public const string GuestAddress = "10.9.0.2";
    public const string Network = "10.9.0.0/24";
    public const int DefaultPort = 51821;

    private static string ExeDir => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "WireGuard");

    public static string WgExe => Path.Combine(ExeDir, "wg.exe");
    public static string AssistantExe => Path.Combine(ExeDir, "wireguard.exe");

    public static bool IsInstalled => File.Exists(WgExe) && File.Exists(AssistantExe);

    public static string ConfigDir => Path.Combine(ConfigStore.DataDir, "vpn");

    public static string ConfigPath => Path.Combine(ConfigDir, TunnelName + ".conf");

    /// <summary>Estado del servicio del túnel, sin necesitar permisos de administrador.</summary>
    public static bool IsRunning
    {
        get
        {
            try
            {
                var psi = new ProcessStartInfo("sc.exe", $"query \"WireGuardTunnel${TunnelName}\"")
                {
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    UseShellExecute = false,
                    CreateNoWindow = true
                };
                using var p = Process.Start(psi)!;
                var text = p.StandardOutput.ReadToEnd();
                p.WaitForExit(5000);
                return text.Contains("RUNNING", StringComparison.OrdinalIgnoreCase);
            }
            catch { return false; }
        }
    }

    public static (string PrivateKey, string PublicKey) NewKeyPair()
    {
        var priv = Run(WgExe, "genkey", null);
        var pub = Run(WgExe, "pubkey", priv);
        return (priv.Trim(), pub.Trim());
    }

    /// <summary>Clave pública de WireGuard válida: 32 bytes en base64 (44 caracteres, acaba en «=»).</summary>
    private static bool IsValidKey(string? key) =>
        key is { Length: 44 } && key.EndsWith('=') &&
        key.All(c => char.IsAsciiLetterOrDigit(c) || c is '+' or '/' or '=');

    /// <summary>Escribe el .conf del host y lo deja como servicio. Devuelve la clave pública.</summary>
    public static string ConfigureHost(int port, string guestPublicKey)
    {
        if (!IsValidKey(guestPublicKey))
            throw new InvalidOperationException("La clave pública del invitado no es válida.");
        var (priv, pub) = NewKeyPair();
        var conf = string.Join(Environment.NewLine,
            "[Interface]",
            $"PrivateKey = {priv}",
            $"Address = {HostAddress}/24",
            $"ListenPort = {port}",
            "",
            "[Peer]",
            $"PublicKey = {guestPublicKey}",
            $"AllowedIPs = {GuestAddress}/32",
            "");
        Write(conf);
        Reinstall();
        return pub;
    }

    /// <summary>Escribe el .conf del invitado y lo deja como servicio.</summary>
    public static void ConfigureGuest(string hostPublicKey, string endpoint, int port, string privateKey)
    {
        if (!IsValidKey(hostPublicKey))
            throw new InvalidOperationException("La clave pública del host no es válida.");
        // El destino lo elige el host: se valida para que no inyecte líneas en el .conf.
        if (Uri.CheckHostName(endpoint) is UriHostNameType.Unknown or UriHostNameType.IPv6)
            throw new InvalidOperationException("El destino del host no es válido.");
        if (port is < 1 or > 65535)
            throw new InvalidOperationException("El puerto del host no es válido.");
        var conf = string.Join(Environment.NewLine,
            "[Interface]",
            $"PrivateKey = {privateKey}",
            $"Address = {GuestAddress}/24",
            "",
            "[Peer]",
            $"PublicKey = {hostPublicKey}",
            $"Endpoint = {endpoint}:{port}",
            $"AllowedIPs = {Network}",
            "PersistentKeepalive = 25",
            "");
        Write(conf);
        Reinstall();
    }

    private static void Write(string conf)
    {
        Directory.CreateDirectory(ConfigDir);
        File.WriteAllText(ConfigPath, conf);
    }

    private static void Reinstall()
    {
        // Si ya existe un túnel con ese nombre, el instalador falla: se retira primero.
        if (IsRunning || ServiceExists()) Remove();
        Elevate($"/installtunnelservice \"{ConfigPath}\"");
    }

    public static void Remove()
    {
        if (ServiceExists()) Elevate($"/uninstalltunnelservice {TunnelName}");
    }

    private static bool ServiceExists()
    {
        try
        {
            var psi = new ProcessStartInfo("sc.exe", $"query \"WireGuardTunnel${TunnelName}\"")
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };
            using var p = Process.Start(psi)!;
            p.StandardOutput.ReadToEnd();
            p.WaitForExit(5000);
            return p.ExitCode == 0;
        }
        catch { return false; }
    }

    private static string Run(string exe, string args, string? stdin)
    {
        var psi = new ProcessStartInfo(exe, args)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = stdin is not null,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        using var p = Process.Start(psi)!;
        if (stdin is not null)
        {
            p.StandardInput.Write(stdin);
            p.StandardInput.Close();
        }
        var outputTask = p.StandardOutput.ReadToEndAsync();
        var errorTask = p.StandardError.ReadToEndAsync();
        if (!p.WaitForExit(10000))
        {
            try { p.Kill(entireProcessTree: true); } catch { }
            throw new TimeoutException("wg.exe no terminó a tiempo.");
        }
        var output = outputTask.GetAwaiter().GetResult();
        var error = errorTask.GetAwaiter().GetResult();
        if (p.ExitCode != 0)
            throw new InvalidOperationException(string.IsNullOrWhiteSpace(error) ? "wg falló" : error.Trim());
        return output;
    }

    private static void Elevate(string arguments)
    {
        var psi = new ProcessStartInfo(AssistantExe, arguments)
        {
            UseShellExecute = true,
            Verb = "runas",
            WindowStyle = ProcessWindowStyle.Hidden
        };
        try
        {
            using var p = Process.Start(psi)!;
            if (!p.WaitForExit(60000))
            {
                try { p.Kill(entireProcessTree: true); } catch { }
                throw new TimeoutException("El asistente de WireGuard no terminó a tiempo.");
            }
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 1223)
        {
            throw new OperationCanceledException("Permiso de administrador cancelado.");
        }
    }
}
