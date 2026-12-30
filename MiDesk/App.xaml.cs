// Copyright (c) 2026 Juan Ramon Martin <zerotools@hotmail.com>
// Licencia MIT. Ver el fichero LICENSE en la raiz del proyecto.

using System.IO;
using System.IO.Pipes;
using System.Threading;
using System.Windows;
using System.Windows.Threading;
using MiDesk.Services;

namespace MiDesk;

public partial class App : Application
{
    private static Mutex? _mutex;
    public static RemoteHost Host { get; private set; } = null!;
    public static RelayPool Relay { get; private set; } = null!;
    public static DiscoveryService Discovery { get; private set; } = null!;
    public static PrivacyOverlay Privacy { get; } = new();
    public static TrayService? Tray { get; private set; }
    public static WhiteboardOverlay Whiteboard { get; } = new();
    public static IPortMapping? PortMapping { get; private set; }

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        if (e.Args.Contains("--selftest"))
        {
            ConfigStore.Load();
            // En un hilo del pool para no bloquear el Dispatcher (evita el deadlock de continuaciones).
            var code = Task.Run(() => SelfTest.RunAsync()).GetAwaiter().GetResult();
            Shutdown(code);
            return;
        }

        // Ayudante elevado del Remote Shell: sin UI, sin instancia única.
        if (ElevatedShellHelper.TryParse(e.Args, out var pipeName, out var shellKind))
        {
            ConfigStore.Load();
            var code = Task.Run(() => ElevatedShellHelper.Run(pipeName, shellKind)).GetAwaiter().GetResult();
            Shutdown(code);
            return;
        }

        _mutex = new Mutex(true, "MiDesk.SingleInstance", out var created);
        var connectAddress = ConnectAddress(e.Args);
        if (!created)
        {
            // Si otra instancia ya corre, se le pasa la dirección y se sale.
            if (connectAddress is not null && TryForwardConnect(connectAddress))
            {
                Shutdown();
                return;
            }
            Ui.Alert("MiDesk ya se está ejecutando.", "MiDesk",
                MessageBoxButton.OK, MessageBoxImage.Information);
            Shutdown();
            return;
        }

        DispatcherUnhandledException += (_, args) =>
        {
            Log.Write("Error no controlado: " + args.Exception);
            Ui.Alert(args.Exception.Message, "MiDesk", MessageBoxButton.OK, MessageBoxImage.Error);
            args.Handled = true;
        };

        ConfigStore.Load();
        LocalizationService.Initialize(ConfigStore.Config.Language);
        ThemeService.Apply(ConfigStore.Config.Theme);
        try
        {
            var removed = RecordingCleanup.Run(ConfigStore.Config.RecordingPath,
                ConfigStore.Config.KeepRecordingsDays);
            if (removed > 0) Log.Write($"Grabaciones antiguas borradas: {removed}");
        }
        catch
        {
            // la limpieza es opcional
        }

        Host = new RemoteHost(ConfigStore.Config);
        // Application.MainWindow solo se puede leer en el hilo de interfaz: el host consulta
        // HostVisible desde hilos del pool.
        Host.HostVisible = () =>
        {
            if (Dispatcher.CheckAccess()) return MainWindow is { IsVisible: true };
            return Dispatcher.Invoke(() => MainWindow is { IsVisible: true });
        };
        Host.PrivacyRequested += enabled => Dispatcher.Invoke(() =>
        {
            ScreenCapturer.ForceGdi = enabled;
            if (enabled) Privacy.Show();
            else Privacy.Hide();
        });
        Host.WhiteboardStrokeReceived += stroke => Dispatcher.Invoke(() => Whiteboard.AddStroke(stroke));
        Host.WhiteboardCleared += () => Dispatcher.Invoke(() => Whiteboard.Clear());
        Host.SessionClosed += () => Dispatcher.Invoke(() =>
        {
            ScreenCapturer.ForceGdi = false;
            Privacy.Hide();
            Whiteboard.Hide();
        });
        Host.UdpInfoChanged += () =>
        {
            var relay = Relay;
            if (relay is null) return;
            relay.UdpPublicIp = Host.UdpPublicIp;
            relay.UdpPublicPort = Host.UdpPublicPort;
            relay.UdpLocalPort = Host.UdpLocalPort;
        };
        Host.Start();

        Relay = new RelayPool(ConfigStore.Config, (s, label) => Host.HandleStreamAsync(s, label));
        Relay.AdvertiseCandidate = ConfigStore.Config.AllowDirect;
        Relay.UdpPublicIp = Host.UdpPublicIp;
        Relay.UdpPublicPort = Host.UdpPublicPort;
        Relay.UdpLocalPort = Host.UdpLocalPort;
        Relay.Start();

        if (ConfigStore.Config.AllowDirect && ConfigStore.Config.P2pUpnp)
        {
            _ = Task.Run(async () =>
            {
                try
                {
                    IPortMapping? mapping = await UpnpPortMapper.TryMapAsync(
                        ConfigStore.Config.ListenPort, NetUtil.LocalIPv4());
                    mapping ??= await NatPmpPortMapper.TryMapAsync(ConfigStore.Config.ListenPort);
                    if (mapping is not null)
                    {
                        PortMapping = mapping;
                        Relay.AdvertisedPort = mapping.ExternalPort;
                        Log.Write($"P2P: puerto {mapping.ExternalPort} mapeado ({mapping.ExternalIp}).");
                    }

                    var nat = await NatTypeDetector.DetectAsync();
                    Log.Write($"P2P: NAT {nat}.");

                    var publicIp = ConfigStore.Config.P2pPublicIp;
                    if (string.IsNullOrWhiteSpace(publicIp))
                    {
                        var stun = await StunClient.QueryAsync("stun.l.google.com", 19302);
                        publicIp = stun?.PublicIp ?? "";
                    }

                    if (!string.IsNullOrWhiteSpace(publicIp))
                    {
                        Relay.AdvertisedPublicIp = publicIp;
                        Log.Write($"P2P: IP pública {publicIp}.");
                        await Relay.RestartAsync();
                    }
                }
                catch (Exception ex)
                {
                    Log.Write("UPnP: " + ex.Message);
                }
            });
        }

        Discovery = new DiscoveryService(ConfigStore.Config);
        Discovery.Start();
        // Anuncia la presencia una vez al arrancar para que los demás equipos la vean.
        _ = Discovery.DiscoverAsync(TimeSpan.FromSeconds(1.5));

        // DDNS de Cloudflare dentro de la app (sin tareas ni ventanas).
        _ = Task.Run(() => CloudflareDdns.RunAsync(CancellationToken.None));

        var main = new MainWindow();
        MainWindow = main;

        Tray = new TrayService();
        Tray.OpenRequested += () => Dispatcher.Invoke(main.ShowFromTray);
        Tray.SettingsRequested += () => Dispatcher.Invoke(() => { main.ShowFromTray(); main.OpenSettings(); });
        Tray.ScreenRecordingRequested += () => Dispatcher.Invoke(main.ToggleScreenRecording);
        Tray.ExitRequested += () => Dispatcher.Invoke(main.ExitApplication);

        try { StartupService.SetEnabled(ConfigStore.Config.StartWithWindows); } catch { }

        if (e.Args.Contains("--tray")) main.Hide();
        else main.Show();

        StartConnectServer(main, Dispatcher);
        if (connectAddress is not null) _ = main.ConnectAsync(connectAddress);
    }

    private const string ConnectPipeName = "MiDesk.Connect";

    /// <summary>Dirección pedida con «MiDesk.exe --connect &lt;id&gt;», si la hay.</summary>
    private static string? ConnectAddress(string[] args)
    {
        for (var i = 0; i + 1 < args.Length; i++)
            if (string.Equals(args[i], "--connect", StringComparison.OrdinalIgnoreCase))
                return args[i + 1].Trim();
        return null;
    }

    /// <summary>Pasa la dirección a la instancia que ya se está ejecutando.</summary>
    private static bool TryForwardConnect(string address)
    {
        for (var attempt = 0; attempt < 10; attempt++)
        {
            try
            {
                using var client = new NamedPipeClientStream(".", ConnectPipeName, PipeDirection.Out);
                client.Connect(300);
                using var writer = new StreamWriter(client) { AutoFlush = true };
                writer.WriteLine(address);
                return true;
            }
            catch
            {
                Thread.Sleep(200);
            }
        }
        return false;
    }

    /// <summary>Escucha las direcciones que piden otras instancias (accesos directos).</summary>
    private static void StartConnectServer(MainWindow main, Dispatcher dispatcher)
    {
        var thread = new Thread(() =>
        {
            while (true)
            {
                try
                {
                    using var server = new NamedPipeServerStream(ConnectPipeName, PipeDirection.In, 1);
                    server.WaitForConnection();
                    using var reader = new StreamReader(server);
                    var address = reader.ReadLine();
                    if (!string.IsNullOrWhiteSpace(address))
                        dispatcher.BeginInvoke(new Action(() => _ = main.ConnectAsync(address)));
                }
                catch
                {
                    return;
                }
            }
        })
        { IsBackground = true, Name = "MiDesk connect pipe" };
        thread.Start();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        ScreenCapturer.ForceGdi = false;
        // Cierra cualquier MP4 abierto para que no quede a 0 bytes.
        try { RecordingRegistry.DisposeAll(); } catch { }
        try { Tray?.Dispose(); } catch { }

        // Las limpiezas asíncronas se ejecutan fuera del hilo UI: si su continuación
        // intentara volver al Dispatcher (bloqueado en Wait), se autobloquearía.
        var mapping = PortMapping;
        PortMapping = null;
        if (mapping is not null) WaitCleanup(() => mapping.DisposeAsync().AsTask(), 2500);

        try { Whiteboard.Dispose(); } catch { }
        try { Privacy.Dispose(); } catch { }

        var relay = Relay;
        if (relay is not null) WaitCleanup(() => relay.DisposeAsync().AsTask(), 800);
        var host = Host;
        if (host is not null) WaitCleanup(() => host.DisposeAsync().AsTask(), 800);

        _mutex?.Dispose();
        base.OnExit(e);
    }

    private static void WaitCleanup(Func<Task> action, int timeoutMs)
    {
        try
        {
            Task.Run(action).Wait(timeoutMs);
        }
        catch
        {
            // el cierre nunca debe bloquear ni tumbar la aplicación
        }
    }
}
