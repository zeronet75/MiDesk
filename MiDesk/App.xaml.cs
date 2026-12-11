using System.Threading;
using System.Windows;
using MiDesk.Services;

namespace MiDesk;

public partial class App : Application
{
    private static Mutex? _mutex;
    public static RemoteHost Host { get; private set; } = null!;
    public static RelayClient Relay { get; private set; } = null!;
    public static DiscoveryService Discovery { get; private set; } = null!;
    public static PrivacyOverlay Privacy { get; } = new();
    public static TrayService? Tray { get; private set; }
    public static WhiteboardOverlay Whiteboard { get; } = new();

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

        _mutex = new Mutex(true, "MiDesk.SingleInstance", out var created);
        if (!created)
        {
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

        Host = new RemoteHost(ConfigStore.Config);
        Host.HostVisible = () => MainWindow is { IsVisible: true };
        Host.PrivacyRequested += enabled => Dispatcher.Invoke(() =>
        {
            if (enabled) Privacy.Show();
            else Privacy.Hide();
        });
        Host.WhiteboardStrokeReceived += stroke => Dispatcher.Invoke(() => Whiteboard.AddStroke(stroke));
        Host.WhiteboardCleared += () => Dispatcher.Invoke(() => Whiteboard.Clear());
        Host.SessionClosed += () => Dispatcher.Invoke(() =>
        {
            Privacy.Hide();
            Whiteboard.Hide();
        });
        Host.Start();

        Relay = new RelayClient(ConfigStore.Config, (s, label) => Host.HandleStreamAsync(s, label));
        Relay.Start();

        Discovery = new DiscoveryService(ConfigStore.Config);
        Discovery.Start();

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
    }

    protected override void OnExit(ExitEventArgs e)
    {
        try { Tray?.Dispose(); } catch { }
        try { Whiteboard.Dispose(); } catch { }
        try { Privacy.Dispose(); } catch { }
        try { Relay?.DisposeAsync().AsTask().Wait(800); } catch { }
        try { Host?.DisposeAsync().AsTask().Wait(800); } catch { }
        _mutex?.Dispose();
        base.OnExit(e);
    }
}
