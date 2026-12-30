// Copyright (c) 2026 Juan Ramon Martin <zerotools@hotmail.com>
// Licencia MIT. Ver el fichero LICENSE en la raiz del proyecto.

using System.Diagnostics;
using System.ServiceProcess;

namespace MiDesk.Relay;

/// <summary>
/// Servicio de Windows que mantiene el relay en marcha: arranca el propio ejecutable
/// como proceso hijo (sin ventana), registra su salida y lo reinicia si se cae.
/// </summary>
[System.Runtime.Versioning.SupportedOSPlatform("windows")]
internal sealed class RelayService : ServiceBase
{
    private static readonly string LogPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "MiDeskRelay", "relay.log");

    private readonly int _port;
    private readonly object _gate = new();
    private static readonly object LogGate = new();
    private Process? _child;
    private Timer? _watchdog;
    private bool _stopping;

    public RelayService(int port)
    {
        _port = port;
        ServiceName = "MiDeskRelay";
        CanStop = true;
        CanShutdown = true;
    }

    protected override void OnStart(string[] args)
    {
        Log($"servicio iniciado (puerto {_port})");
        _watchdog = new Timer(_ => EnsureChild(), null, TimeSpan.Zero, TimeSpan.FromSeconds(5));
    }

    protected override void OnStop()
    {
        lock (_gate) { _stopping = true; }
        _watchdog?.Dispose();
        _watchdog = null;
        lock (_gate)
        {
            try { _child?.Kill(entireProcessTree: true); } catch { }
            _child = null;
        }
        Log("servicio detenido");
    }

    protected override void OnShutdown() => OnStop();

    private void EnsureChild()
    {
        lock (_gate)
        {
            if (_stopping) return;
            if (_child is { HasExited: false }) return;

            try
            {
                var exe = Environment.ProcessPath;
                if (string.IsNullOrEmpty(exe)) return;

                var start = new ProcessStartInfo(exe)
                {
                    Arguments = _port.ToString(),
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true
                };

                _child = Process.Start(start);
                if (_child is null) return;

                _child.OutputDataReceived += (_, e) => Log(e.Data);
                _child.ErrorDataReceived += (_, e) => Log(e.Data);
                _child.BeginOutputReadLine();
                _child.BeginErrorReadLine();
                Log($"relay arrancado (pid {_child.Id})");
            }
            catch (Exception ex)
            {
                Log("no se pudo arrancar el relay: " + ex.Message);
            }
        }
    }

    private static void Log(string? line)
    {
        if (string.IsNullOrWhiteSpace(line)) return;
        try
        {
            lock (LogGate)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(LogPath)!);
                File.AppendAllText(LogPath, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss}  {line}{Environment.NewLine}");
            }
        }
        catch
        {
            // el log nunca debe tumbar el servicio
        }
    }
}
