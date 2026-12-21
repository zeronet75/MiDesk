// Copyright (c) 2026 Juan Ramon Martin <zerotools@hotmail.com>
// Licencia MIT. Ver el fichero LICENSE en la raiz del proyecto.

using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using MiDesk.Services;

namespace MiDesk.Linux;

/// <summary>Consentimiento de conexión entrante con selección de permisos.</summary>
public sealed class ConsentDialog : Window
{
    private readonly string _remoteId;
    private readonly List<(string Key, CheckBox Box)> _checks = new();

    public ConsentDialog(string remoteId, string alias, string address)
    {
        _remoteId = remoteId;
        Title = "Solicitud de conexión";
        Width = 520;
        Height = 660;
        MinHeight = 420;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = new SolidColorBrush(Color.FromRgb(0x1E, 0x1E, 0x24));

        var root = new DockPanel { Margin = new Thickness(20) };
        var header = new StackPanel { Spacing = 4 };
        header.Children.Add(new TextBlock
        {
            Text = string.IsNullOrWhiteSpace(alias) ? "Equipo " + MainWindow.FormatId(remoteId) : alias,
            FontSize = 18,
            FontWeight = FontWeight.SemiBold
        });
        header.Children.Add(new TextBlock
        {
            Text = LocalizationService.Format("ID: {0} · Desde: {1}", MainWindow.FormatId(remoteId), address),
            Foreground = new SolidColorBrush(Color.FromRgb(0xA8, 0xA8, 0xB4))
        });
        header.Children.Add(new TextBlock
        {
            Text = "Acepte esta solicitud solo si confía en el usuario. Concederá acceso remoto a este equipo.",
            Foreground = new SolidColorBrush(Color.FromRgb(0xF0, 0xD0, 0xD2)),
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 8, 0, 8)
        });
        DockPanel.SetDock(header, Dock.Top);
        root.Children.Add(header);

        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Spacing = 8,
            Margin = new Thickness(0, 12, 0, 0)
        };
        var reject = new Button { Content = "Rechazar" };
        reject.Click += (_, _) => Close(null);
        var accept = new Button { Content = "Aceptar" };
        accept.Click += (_, _) =>
        {
            var perms = new Permissions();
            foreach (var (key, box) in _checks) perms.Set(key, box.IsChecked == true);
            // Igual que en Windows: se recuerdan los permisos concedidos a ese equipo.
            if (_remoteId.Length > 0) ConfigStore.SavePermissionsFor(_remoteId, perms);
            if (TrustBox.IsChecked == true && _remoteId.Length > 0)
                ConfigStore.SetTrusted(_remoteId, true);
            Close(perms);
        };
        buttons.Children.Add(reject);
        buttons.Children.Add(accept);
        DockPanel.SetDock(buttons, Dock.Bottom);
        root.Children.Add(buttons);

        var list = new StackPanel { Spacing = 5 };
        list.Children.Add(new TextBlock
        {
            Text = "Permisos de conexión",
            FontWeight = FontWeight.SemiBold,
            Margin = new Thickness(0, 0, 0, 4)
        });
        var defaults = ConfigStore.LoadPermissionsFor(_remoteId) ?? ConfigStore.Config.DefaultPermissions;
        foreach (var (key, label) in Permissions.All)
        {
            var box = new CheckBox { Content = label, IsChecked = defaults.Get(key) };
            _checks.Add((key, box));
            list.Children.Add(box);
        }
        list.Children.Add(TrustBox = new CheckBox
        {
            Content = "Confiar siempre en este equipo (no volver a preguntar)",
            Margin = new Thickness(0, 8, 0, 0)
        });
        root.Children.Add(new ScrollViewer { Content = list, VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto });
        Content = root;
        _expiry.Tick += (_, _) =>
        {
            _expiry.Stop();
            Close(null);
        };
        Opened += (_, _) =>
        {
            AvaloniaLocalization.Apply(this);
            // El host deja de esperar a los 120 s: el diálogo se cierra solo para no
            // aceptar (ni guardar permisos) de una conexión que ya no existe.
            _expiry.Start();
        };
        Closed += (_, _) => _expiry.Stop();
    }

    private readonly DispatcherTimer _expiry = new() { Interval = TimeSpan.FromSeconds(120) };

    private CheckBox TrustBox { get; } = new();
}

/// <summary>Menú de acciones de sesión con buscador/filtro.</summary>
public sealed class ActionsDialog : Window
{
    private readonly List<(string Title, Button Button)> _buttons = new();

    public ActionsDialog(IEnumerable<(string Title, Action Action)> actions)
    {
        Title = "Acciones de sesión";
        Width = 560;
        Height = 640;
        MinHeight = 420;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = new SolidColorBrush(Color.FromRgb(0x1E, 0x1E, 0x24));

        var root = new DockPanel { Margin = new Thickness(16) };
        var search = new TextBox
        {
            Watermark = "Buscar acción...",
            Margin = new Thickness(0, 8, 0, 10)
        };
        DockPanel.SetDock(search, Dock.Top);
        root.Children.Add(search);

        var stack = new StackPanel { Spacing = 5 };
        foreach (var (title, action) in actions)
        {
            var button = new Button
            {
                Content = title,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Left,
                Padding = new Thickness(10, 8)
            };
            button.Click += (_, _) =>
            {
                Close();
                Dispatcher.UIThread.Post(action, DispatcherPriority.Background);
            };
            _buttons.Add((title, button));
            stack.Children.Add(button);
        }
        root.Children.Add(new ScrollViewer { Content = stack });
        search.TextChanged += (_, _) =>
        {
            var query = (search.Text ?? "").Trim();
            foreach (var (title, button) in _buttons)
                button.IsVisible = query.Length == 0 ||
                    title.Contains(query, StringComparison.OrdinalIgnoreCase);
        };
        Content = root;
        Opened += (_, _) => AvaloniaLocalization.Apply(this);
        Loaded += (_, _) => search.Focus();
    }
}

/// <summary>Remote Shell para el invitado Linux (host Windows o Linux).</summary>
public sealed class LinuxShellWindow : Window
{
    private readonly RemoteGuest _guest;
    private readonly TextBox _output;
    private readonly TextBox _input;
    private readonly ComboBox _shellCombo;
    private readonly TextBlock _status;

    public LinuxShellWindow(RemoteGuest guest)
    {
        _guest = guest;
        Title = "MiDesk - Remote Shell";
        Width = 760;
        Height = 520;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = new SolidColorBrush(Color.FromRgb(0x1E, 0x1E, 0x24));

        var root = new DockPanel { Margin = new Thickness(12) };
        var top = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            Margin = new Thickness(0, 0, 0, 8)
        };
        _shellCombo = new ComboBox { Width = 140 };
        foreach (var item in new[] { "bash", "sh", "cmd", "powershell" }) _shellCombo.Items.Add(item);
        _shellCombo.SelectedIndex = 0;
        top.Children.Add(new TextBlock { Text = "Shell:", VerticalAlignment = VerticalAlignment.Center });
        top.Children.Add(_shellCombo);
        _status = new TextBlock
        {
            VerticalAlignment = VerticalAlignment.Center,
            Foreground = new SolidColorBrush(Color.FromRgb(0xA8, 0xA8, 0xB4))
        };
        var start = new Button { Content = "Iniciar / reiniciar" };
        start.Click += (_, _) => StartShell();
        top.Children.Add(start);
        var stop = new Button { Content = "Detener" };
        stop.Click += (_, _) =>
        {
            _ = _guest.SendShellStop();
            _status.Text = "Shell detenido.";
        };
        top.Children.Add(stop);
        top.Children.Add(_status);
        DockPanel.SetDock(top, Dock.Top);
        root.Children.Add(top);

        var bottom = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions
            {
                new ColumnDefinition(new GridLength(1, GridUnitType.Star)),
                new ColumnDefinition(GridLength.Auto)
            },
            Margin = new Thickness(0, 8, 0, 0)
        };
        _input = new TextBox { Watermark = "Comando..." };
        _input.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter)
            {
                Send();
                e.Handled = true;
            }
        };
        Grid.SetColumn(_input, 0);
        bottom.Children.Add(_input);
        var send = new Button { Content = "Enviar", Margin = new Thickness(8, 0, 0, 0) };
        send.Click += (_, _) => Send();
        Grid.SetColumn(send, 1);
        bottom.Children.Add(send);
        DockPanel.SetDock(bottom, Dock.Bottom);
        root.Children.Add(bottom);

        _output = new TextBox
        {
            IsReadOnly = true,
            AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap,
            FontFamily = new FontFamily("monospace")
        };
        root.Children.Add(new ScrollViewer { Content = _output });

        Content = root;

        Opened += (_, _) => AvaloniaLocalization.Apply(this);
        _guest.ShellOutput += OnOutput;
        Loaded += (_, _) =>
        {
            StartShell();
            _input.Focus();
        };
        Closed += (_, _) =>
        {
            _guest.ShellOutput -= OnOutput;
            _ = _guest.SendShellStop();
        };
    }

    private string SelectedShell => _shellCombo.SelectedItem as string ?? "bash";

    private void StartShell()
    {
        _output.Text = "";
        _status.Text = "Shell: " + SelectedShell;
        _ = _guest.SendShellStart(SelectedShell);
        _input.Focus();
    }

    private void OnOutput(string text) => Dispatcher.UIThread.Post(() =>
    {
        _output.Text = (_output.Text ?? "") + text;
        _output.CaretIndex = (_output.Text ?? "").Length;
    });

    private void Send()
    {
        var text = _input.Text ?? "";
        if (text.Length == 0) return;
        _ = _guest.SendShellInput(text + "\r\n");
        _input.Text = "";
    }
}

/// <summary>Túnel TCP directo o inverso para el invitado Linux.</summary>
public sealed class LinuxTunnelWindow : Window
{
    private readonly RemoteGuest _guest;
    private readonly TextBox _localPort;
    private readonly TextBox _targetHost;
    private readonly TextBox _targetPort;
    private readonly ComboBox _mode;
    private readonly TextBlock _status;
    private readonly Button _startButton;
    private readonly Button _stopButton;
    private TunnelSession? _direct;
    private ReverseTunnelSession? _reverse;

    public LinuxTunnelWindow(RemoteGuest guest)
    {
        _guest = guest;
        Title = "MiDesk - Túnel TCP";
        Width = 520;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = new SolidColorBrush(Color.FromRgb(0x1E, 0x1E, 0x24));

        var panel = new StackPanel { Margin = new Thickness(20), Spacing = 8 };
        panel.Children.Add(new TextBlock { Text = "Modo", Foreground = new SolidColorBrush(Color.FromRgb(0xA8, 0xA8, 0xB4)) });
        _mode = new ComboBox { Width = 460 };
        _mode.Items.Add("Directo (127.0.0.1:local → host:destino)");
        _mode.Items.Add("Inverso (host:local → destino local)");
        _mode.SelectedIndex = 0;
        panel.Children.Add(_mode);

        panel.Children.Add(new TextBlock { Text = "Puerto local", Foreground = new SolidColorBrush(Color.FromRgb(0xA8, 0xA8, 0xB4)) });
        _localPort = new TextBox { Text = "8080" };
        panel.Children.Add(_localPort);
        panel.Children.Add(new TextBlock { Text = "Host destino", Foreground = new SolidColorBrush(Color.FromRgb(0xA8, 0xA8, 0xB4)) });
        _targetHost = new TextBox { Text = "127.0.0.1" };
        panel.Children.Add(_targetHost);
        panel.Children.Add(new TextBlock { Text = "Puerto destino", Foreground = new SolidColorBrush(Color.FromRgb(0xA8, 0xA8, 0xB4)) });
        _targetPort = new TextBox { Text = "80" };
        panel.Children.Add(_targetPort);
        _status = new TextBlock
        {
            Text = "Detenido.",
            Foreground = new SolidColorBrush(Color.FromRgb(0xA8, 0xA8, 0xB4)),
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 6, 0, 0)
        };
        panel.Children.Add(_status);

        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Spacing = 8,
            Margin = new Thickness(0, 10, 0, 0)
        };
        _startButton = new Button { Content = "Iniciar" };
        _startButton.Click += (_, _) => Start();
        _stopButton = new Button { Content = "Detener", IsEnabled = false };
        _stopButton.Click += async (_, _) => await DisposeSessionAsync();
        buttons.Children.Add(_startButton);
        buttons.Children.Add(_stopButton);
        panel.Children.Add(buttons);

        Content = panel;

        Opened += (_, _) => AvaloniaLocalization.Apply(this);
        Closed += async (_, _) =>
        {
            try { await DisposeSessionAsync(); }
            catch (Exception ex) { Log.Write("túnel: error al cerrar: " + ex.Message); }
        };
    }

    private void Start()
    {
        if (_direct is not null || _reverse is not null) return;
        if (!int.TryParse(_localPort.Text, out var localPort) || localPort is < 1024 or > 65535)
        {
            _status.Text = "Puerto local no válido (1024-65535).";
            return;
        }
        if (!int.TryParse(_targetPort.Text, out var targetPort) || targetPort is < 1 or > 65535)
        {
            _status.Text = "Puerto destino no válido (1-65535).";
            return;
        }
        var host = (_targetHost.Text ?? "").Trim();
        if (host.Length == 0)
        {
            _status.Text = "Indique el host destino.";
            return;
        }

        try
        {
            if (_mode.SelectedIndex == 0)
            {
                _direct = new TunnelSession(_guest, localPort, host, targetPort);
                _direct.Status += OnStatus;
                _direct.Start();
            }
            else
            {
                _reverse = new ReverseTunnelSession(_guest, localPort, host, targetPort);
                _reverse.Status += OnStatus;
                _reverse.Start();
            }
            _startButton.IsEnabled = false;
            _stopButton.IsEnabled = true;
        }
        catch (Exception ex)
        {
            _status.Text = "Error: " + ex.Message;
            _ = DisposeSessionAsync();
        }
    }

    private void OnStatus(string message) => Dispatcher.UIThread.Post(() => _status.Text = message);

    private async Task DisposeSessionAsync()
    {
        if (_direct is not null)
        {
            _direct.Status -= OnStatus;
            await _direct.DisposeAsync();
            _direct = null;
        }
        if (_reverse is not null)
        {
            _reverse.Status -= OnStatus;
            await _reverse.DisposeAsync();
            _reverse = null;
        }
        _startButton.IsEnabled = true;
        _stopButton.IsEnabled = false;
        _status.Text = "Detenido.";
    }
}
