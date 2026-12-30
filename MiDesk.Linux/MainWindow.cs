// Copyright (c) 2026 Juan Ramon Martin <zerotools@hotmail.com>
// Licencia MIT. Ver el fichero LICENSE en la raiz del proyecto.

using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Input.Platform;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using MiDesk.Services;
using Ellipse = Avalonia.Controls.Shapes.Ellipse;

namespace MiDesk.Linux;

public sealed class MainWindow : Window
{
    private readonly string _ownId;
    private readonly TextBox _remoteIdBox;
    private readonly Button _connectButton;
    private readonly TextBlock _statusText;
    private readonly TextBlock _hint;
    private readonly Image _image;
    private readonly DispatcherTimer _timer;
    private readonly DispatcherTimer _clipTimer;
    private readonly CheckBox _soundCheck;
    private readonly CheckBox _micCheck;
    private readonly Button _invitesButton;
    private readonly Border _chatPanel;
    private readonly StackPanel _chatStack;
    private readonly ScrollViewer _chatScroll;
    private readonly TextBox _chatInput;
    private readonly ComboBox _qualityBox;
    private readonly Border _filePanel;
    private readonly TextBlock _fileText;
    private readonly ProgressBar _fileProgress;
    private readonly Button _fileCancelButton;
    private readonly Queue<string> _fileQueue = new();
    private bool _fileQueueRunning;
    private long _fileLastTicks;
    private long _fileLastBytes;
    private double _fileSpeed;
    private string _fileTransferName = "";
    private bool _fileIncoming;
    private int _filePanelVersion;
    private long _adaptiveLastChange;
    private bool _loadingQuality = true;
    private SocksProxy? _socks;
    private Process? _xdndProcess;
    private LinuxShellWindow? _shellWindow;
    private LinuxTunnelWindow? _tunnelWindow;

    private RelayPool? _relay;
    private DiscoveryService? _discovery;
    private LinuxHost? _host;
    private RemoteGuest? _guest;
    // Cambia al conectar o desconectar: descarta fotogramas encolados de una sesión cerrada.
    private int _sessionGeneration;
    private Bitmap? _bitmap;
    private LinuxAudioPlayback? _audioPlayer;
    private LinuxAudioCapture? _audioCapture;
    private bool _connecting;
    private bool _hostStarted;
    private bool _clipBusy;
    private string _lastClipText = "";
    private (double X, double Y)? _lastPoint;
    private string _hostLabel = "";
    private int _frames;
    private int _fps;
    private long _lastTick;
    private int _frameWidth;
    private int _frameHeight;
    private IReadOnlyList<NewsItem> _news = Array.Empty<NewsItem>();
    private string? _startupConnectId;
    private readonly Border _recentsPanel;
    private readonly WrapPanel _recentsWrap;
    private readonly StackPanel _recentsList;
    private readonly Button _viewCardsButton;
    private readonly Button _viewListButton;
    private readonly Button _viewCompactButton;
    private readonly PresenceTracker<Ellipse> _presence = new();
    private readonly List<Bitmap> _recentBitmaps = new();
    private readonly DispatcherTimer _presenceTimer;
    private IReadOnlyList<RecentSession> _recents = Array.Empty<RecentSession>();
    private int _presenceGeneration;
    private RecentView _recentView = LoadRecentViewPreference();

    private enum RecentView
    {
        Cards,
        Detailed,
        Compact
    }

    public MainWindow()
    {
        ConfigStore.Load();
        LocalizationService.Initialize(ConfigStore.Config.Language);
        _presence.SeedLastSeen(ConfigStore.LoadLastSeen());
        Opened += (_, _) => AvaloniaLocalization.Apply(this);
        var cfg = ConfigStore.Config;
        var changed = false;
        if (string.IsNullOrWhiteSpace(cfg.RelayHost))
        {
            cfg.RelayHost = "midesk.movileslaguna.com";
            cfg.RelayPort = 7080;
            cfg.ExtraRelays = "midesk.movileslaguna.com:7081";
            cfg.DefaultPermissions.Sound = true;
            changed = true;
        }
        if (changed) ConfigStore.Save();
        _ownId = cfg.Id;

        Title = "MiDesk Linux";
        Width = 1160;
        Height = 760;
        MinWidth = 760;
        MinHeight = 500;
        Background = new SolidColorBrush(Color.FromRgb(0x18, 0x18, 0x1E));

        var root = new Grid
        {
            RowDefinitions = new RowDefinitions
            {
                new RowDefinition(GridLength.Auto),
                new RowDefinition(GridLength.Auto),
                new RowDefinition(new GridLength(1, GridUnitType.Star)),
                new RowDefinition(GridLength.Auto)
            }
        };

        // Fila 0: cabecera y conexión
        var top = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions
            {
                new ColumnDefinition(GridLength.Auto),
                new ColumnDefinition(new GridLength(1, GridUnitType.Star)),
                new ColumnDefinition(GridLength.Auto)
            },
            Margin = new Thickness(12, 10, 12, 6)
        };
        var brand = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center,
            Spacing = 12
        };
        brand.Children.Add(new TextBlock
        {
            Text = "MiDesk",
            FontSize = 20,
            FontWeight = FontWeight.SemiBold,
            Foreground = new SolidColorBrush(Color.FromRgb(0xE8, 0xE8, 0xE8)),
            VerticalAlignment = VerticalAlignment.Center
        });
        brand.Children.Add(new TextBlock
        {
            Text = LocalizationService.T("Mi ID: ") + FormatId(_ownId),
            Foreground = new SolidColorBrush(Color.FromRgb(0x9A, 0x9A, 0xA8)),
            VerticalAlignment = VerticalAlignment.Center
        });
        Grid.SetColumn(brand, 0);
        top.Children.Add(brand);

        _remoteIdBox = new TextBox
        {
            Watermark = "ID del equipo remoto",
            Margin = new Thickness(18, 0, 8, 0),
            VerticalAlignment = VerticalAlignment.Center,
            MinWidth = 220
        };
        _remoteIdBox.KeyDown += async (_, e) =>
        {
            if (e.Key == Key.Enter)
            {
                e.Handled = true;
                await ConnectAsync();
            }
        };
        // Primera sugerencia: el ID de la última sesión guardada.
        var lastRecent = ConfigStore.LoadRecents().FirstOrDefault();
        if (lastRecent is not null) _remoteIdBox.Text = lastRecent.Id;
        Grid.SetColumn(_remoteIdBox, 1);
        top.Children.Add(_remoteIdBox);

        _connectButton = new Button
        {
            Content = "Conectar",
            VerticalAlignment = VerticalAlignment.Center,
            MinWidth = 120
        };
        _connectButton.Click += async (_, _) => await ConnectAsync();
        Grid.SetColumn(_connectButton, 2);
        top.Children.Add(_connectButton);
        Grid.SetRow(top, 0);
        root.Children.Add(top);

        // Fila 1: herramientas
        var tools = new WrapPanel { Margin = new Thickness(12, 0, 12, 8) };
        _soundCheck = new CheckBox { Content = LocalizationService.T("Sonido remoto"), Margin = new Thickness(0, 0, 12, 0) };
        _soundCheck.IsCheckedChanged += (_, _) => UpdateAudio();
        _micCheck = new CheckBox { Content = LocalizationService.T("Micrófono"), Margin = new Thickness(0, 0, 12, 0) };
        _micCheck.IsCheckedChanged += (_, _) => UpdateMicrophone();
        tools.Children.Add(_soundCheck);
        tools.Children.Add(_micCheck);
        tools.Children.Add(ToolButton(LocalizationService.T("Chat"), () => _chatPanel!.IsVisible = !_chatPanel.IsVisible, 0));
        tools.Children.Add(ToolButton(LocalizationService.T("Archivo"), () => _ = SendFileAsync(), 8));
        tools.Children.Add(ToolButton(LocalizationService.T("Portapapeles"), () => _ = SendClipboardAsync(), 8));
        tools.Children.Add(ToolButton(LocalizationService.T("Noticias"), () => _ = OpenNewsAsync(), 8));
        _invitesButton = ToolButton(LocalizationService.T("Invitaciones"), () => _ = OpenInvitationsAsync(), 8);
        tools.Children.Add(_invitesButton);
        tools.Children.Add(ToolButton(LocalizationService.T("Invitar"), () => _ = InviteAsync(), 8));
        tools.Children.Add(ToolButton(LocalizationService.T("Acciones"), OpenActions, 8));
        tools.Children.Add(ToolButton(LocalizationService.T("Manual"), OpenManual, 8));
        tools.Children.Add(ToolButton("Actualizar", () => _ = CheckForUpdatesAsync(), 8));
        _qualityBox = new ComboBox { Width = 200, Margin = new Thickness(8, 0, 0, 0), IsEnabled = false };
        _qualityBox.Items.Add("Rápida (40 %, 20 fps)");
        _qualityBox.Items.Add("Equilibrado (60 %, 15 fps)");
        _qualityBox.Items.Add("Fiel (80 %, 10 fps)");
        _qualityBox.Items.Add("Detalles (90 %, 6 fps)");
        _qualityBox.Items.Add("Adaptativo (70 %, 15 fps)");
        _qualityBox.SelectedIndex = ConfigStore.Config.Quality switch
        {
            "fast" => 0,
            "best" => 2,
            "lossless" => 3,
            "adaptive" => 4,
            _ => 1
        };
        _loadingQuality = false;
        _qualityBox.SelectionChanged += (_, _) => OnQualityChanged();
        tools.Children.Add(_qualityBox);
        Grid.SetRow(tools, 1);
        root.Children.Add(tools);

        // Fila 2: pantalla remota + chat lateral
        var content = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions
            {
                new ColumnDefinition(new GridLength(1, GridUnitType.Star)),
                new ColumnDefinition(GridLength.Auto)
            },
            Margin = new Thickness(12, 0, 12, 0)
        };
        _image = new Image
        {
            Stretch = Stretch.Uniform,
            Focusable = true,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch
        };
        _image.PointerMoved += OnPointerMoved;
        _image.PointerPressed += OnPointerPressed;
        _image.PointerReleased += OnPointerReleased;
        _image.PointerWheelChanged += OnPointerWheelChanged;
        DragDrop.SetAllowDrop(_image, true);
        _image.AddHandler(DragDrop.DragOverEvent, OnDragOver);
        _image.AddHandler(DragDrop.DropEvent, OnDrop);
        _hint = new TextBlock
        {
            Text = "Introduzca el ID del equipo remoto y pulse Conectar",
            Foreground = new SolidColorBrush(Color.FromRgb(0x9A, 0x9A, 0xA8)),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            TextAlignment = TextAlignment.Center
        };
        _fileText = new TextBlock { Text = "", FontSize = 11, TextWrapping = TextWrapping.Wrap };
        _fileProgress = new ProgressBar { Minimum = 0, Maximum = 100, Height = 8, Margin = new Thickness(0, 6, 0, 0) };
        _fileCancelButton = new Button
        {
            Content = "Cancelar transferencia",
            Margin = new Thickness(0, 6, 0, 0),
            IsVisible = false
        };
        _fileCancelButton.Click += (_, _) =>
        {
            _fileQueue.Clear();
            _guest?.CancelFileTransfer();
        };
        var fileStack = new StackPanel { Spacing = 4 };
        fileStack.Children.Add(_fileText);
        fileStack.Children.Add(_fileProgress);
        fileStack.Children.Add(_fileCancelButton);
        _filePanel = new Border
        {
            IsVisible = false,
            Width = 320,
            Margin = new Thickness(12),
            Padding = new Thickness(10),
            CornerRadius = new CornerRadius(6),
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Bottom,
            Background = new SolidColorBrush(Color.FromRgb(0x22, 0x22, 0x2A)),
            BorderBrush = new SolidColorBrush(Color.FromRgb(0x38, 0x38, 0x44)),
            BorderThickness = new Thickness(1),
            Child = fileStack
        };
        // Sesiones recientes: tarjetas o lista, con miniatura, ID y presencia, visibles
        // mientras no hay una sesión abierta.
        _recentsWrap = new WrapPanel { Margin = new Thickness(16, 8, 16, 16) };
        _recentsList = new StackPanel { Margin = new Thickness(16, 8, 16, 16), Spacing = 4 };
        _viewCardsButton = ViewButton("Tarjetas", RecentView.Cards);
        _viewListButton = ViewButton("Lista", RecentView.Detailed);
        _viewCompactButton = ViewButton("Compacta", RecentView.Compact);
        var viewButtons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            VerticalAlignment = VerticalAlignment.Center
        };
        viewButtons.Children.Add(_viewCardsButton);
        viewButtons.Children.Add(_viewListButton);
        viewButtons.Children.Add(_viewCompactButton);

        var recentsHeader = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions
            {
                new ColumnDefinition(new GridLength(1, GridUnitType.Star)),
                new ColumnDefinition(GridLength.Auto)
            },
            Margin = new Thickness(16, 14, 16, 0)
        };
        var recentsTitle = new TextBlock
        {
            Text = "Sesiones recientes",
            FontSize = 16,
            FontWeight = FontWeight.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
            Foreground = new SolidColorBrush(Color.FromRgb(0xE8, 0xE8, 0xE8))
        };
        Grid.SetColumn(recentsTitle, 0);
        recentsHeader.Children.Add(recentsTitle);
        Grid.SetColumn(viewButtons, 1);
        recentsHeader.Children.Add(viewButtons);

        var recentsStack = new StackPanel();
        recentsStack.Children.Add(recentsHeader);
        recentsStack.Children.Add(_recentsWrap);
        recentsStack.Children.Add(_recentsList);
        _recentsPanel = new Border
        {
            IsVisible = false,
            Child = new ScrollViewer
            {
                Content = recentsStack,
                VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto
            }
        };

        var view = new Grid();
        view.Children.Add(_image);
        view.Children.Add(_recentsPanel);
        view.Children.Add(_hint);
        view.Children.Add(_filePanel);
        DragDrop.SetAllowDrop(view, true);
        view.AddHandler(DragDrop.DragOverEvent, OnDragOver);
        view.AddHandler(DragDrop.DropEvent, OnDrop);
        var frame = new Border { Background = Brushes.Black, Child = view };
        DragDrop.SetAllowDrop(frame, true);
        frame.AddHandler(DragDrop.DragOverEvent, OnDragOver);
        frame.AddHandler(DragDrop.DropEvent, OnDrop);
        Grid.SetColumn(frame, 0);
        content.Children.Add(frame);

        _chatStack = new StackPanel { Spacing = 4, Margin = new Thickness(8) };
        _chatScroll = new ScrollViewer { Content = _chatStack };
        _chatInput = new TextBox { Watermark = "Mensaje…" };
        _chatInput.KeyDown += async (_, e) =>
        {
            if (e.Key == Key.Enter)
            {
                e.Handled = true;
                await SendChatAsync();
            }
        };
        var sendChat = new Button { Content = LocalizationService.T("Enviar"), Margin = new Thickness(6, 0, 0, 0) };
        sendChat.Click += async (_, _) => await SendChatAsync();
        var chatBottom = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions
            {
                new ColumnDefinition(new GridLength(1, GridUnitType.Star)),
                new ColumnDefinition(GridLength.Auto)
            },
            Margin = new Thickness(8, 6, 8, 8)
        };
        Grid.SetColumn(_chatInput, 0);
        chatBottom.Children.Add(_chatInput);
        Grid.SetColumn(sendChat, 1);
        chatBottom.Children.Add(sendChat);
        var chatGrid = new Grid
        {
            RowDefinitions = new RowDefinitions
            {
                new RowDefinition(GridLength.Auto),
                new RowDefinition(new GridLength(1, GridUnitType.Star)),
                new RowDefinition(GridLength.Auto)
            }
        };
        var chatTitle = new TextBlock
        {
            Text = "Chat",
            FontWeight = FontWeight.SemiBold,
            VerticalAlignment = VerticalAlignment.Center
        };
        var clearChat = new Button
        {
            Content = LocalizationService.T("Borrar historial"),
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center
        };
        clearChat.Click += async (_, _) => await ClearChatHistoryAsync();
        var chatHeader = new DockPanel { Margin = new Thickness(10, 8, 10, 4) };
        DockPanel.SetDock(chatTitle, Dock.Left);
        chatHeader.Children.Add(chatTitle);
        chatHeader.Children.Add(clearChat);
        Grid.SetRow(chatHeader, 0);
        chatGrid.Children.Add(chatHeader);
        Grid.SetRow(_chatScroll, 1);
        chatGrid.Children.Add(_chatScroll);
        Grid.SetRow(chatBottom, 2);
        chatGrid.Children.Add(chatBottom);
        _chatPanel = new Border
        {
            Width = 280,
            IsVisible = false,
            Background = new SolidColorBrush(Color.FromRgb(0x22, 0x22, 0x2A)),
            BorderBrush = new SolidColorBrush(Color.FromRgb(0x38, 0x38, 0x44)),
            BorderThickness = new Thickness(1),
            Child = chatGrid
        };
        Grid.SetColumn(_chatPanel, 1);
        content.Children.Add(_chatPanel);
        Grid.SetRow(content, 2);
        root.Children.Add(content);

        // Fila 3: estado
        _statusText = new TextBlock
        {
            Text = "Desconectado",
            Foreground = new SolidColorBrush(Color.FromRgb(0xB8, 0xB8, 0xC0)),
            Margin = new Thickness(12, 8, 12, 8),
            TextWrapping = TextWrapping.Wrap
        };
        Grid.SetRow(_statusText, 3);
        root.Children.Add(_statusText);

        Content = root;
        KeyDown += OnKeyDown;
        KeyUp += OnKeyUp;

        _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _timer.Tick += (_, _) =>
        {
            var now = Environment.TickCount64;
            if (_lastTick != 0 && now > _lastTick)
                _fps = (int)Math.Round(_frames * 1000.0 / (now - _lastTick));
            _frames = 0;
            _lastTick = now;
            if (_guest is not null)
            {
                ApplyAdaptiveQuality(now);
                UpdateStatus();
            }
        };
        _timer.Start();

        _clipTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(900) };
        _clipTimer.Tick += async (_, _) => await PollClipboardAsync();
        _clipTimer.Start();

        // Presencia de las sesiones recientes: se repite mientras el panel está visible.
        _presenceTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(30) };
        _presenceTimer.Tick += (_, _) =>
        {
            if (_recentsPanel.IsVisible && _guest is null) _ = RefreshPresenceAsync(_recents);
        };

        _host = new LinuxHost(cfg)
        {
            IncomingConsent = OnHostIncomingConsent,
            HostVisible = () => IsVisible
        };
        _host.ChatReceived += text => Dispatcher.UIThread.Post(() =>
        {
            AddChat("Remoto: " + text);
            var st = _host?.IncomingState ?? (0, "", "");
            if (st.Id.Length > 0) ConfigStore.AddChatMessage(st.Id, "in", text);
            if (ConfigStore.Config.NotifyChat && (!IsActive || WindowState == WindowState.Minimized))
            {
                LinuxNotify.Chat();
            }
        });
        _host.IncomingSessionChanged += () => Dispatcher.UIThread.Post(UpdateStatus);
        // Estado del host (escuchando, portal de captura, sesión finalizada): se mostraba perdido.
        _host.Status += text => Dispatcher.UIThread.Post(() => SetStatus(text));
        _host.UdpInfoChanged += () =>
        {
            var relay = _relay;
            if (relay is null) return;
            relay.UdpPublicIp = _host.UdpPublicIp;
            relay.UdpPublicPort = _host.UdpPublicPort;
            relay.UdpLocalPort = _host.UdpLocalPort;
        };
        _relay = new RelayPool(cfg, (stream, label) => _host.HandleStreamAsync(stream, label))
        {
            AdvertiseCandidate = cfg.AllowDirect
        };
        _relay.InvitationReceived += OnInvitationReceived;
        _relay.Start();

        // Descubrimiento en la red local: responde a los demás equipos de la LAN.
        _discovery = new DiscoveryService(cfg);
        _discovery.Start();
        _ = _discovery.DiscoverAsync(TimeSpan.FromSeconds(1.5));
        _ = LinuxUpdateCheck.CheckAndNotifyAsync();

        _ = StartHostAsync();
        _ = RefreshNewsAsync();
        UpdateInvitesButton();
        RefreshRecentsPanel();

        var args = Environment.GetCommandLineArgs();
        for (var i = 0; i < args.Length - 1; i++)
        {
            if (args[i] == "--connect")
            {
                _startupConnectId = args[i + 1];
                break;
            }
        }
        if (!string.IsNullOrWhiteSpace(_startupConnectId))
        {
            Loaded += async (_, _) =>
            {
                _remoteIdBox.Text = _startupConnectId;
                await ConnectAsync();
            };
        }

        DragDrop.SetAllowDrop(this, true);
        AddHandler(DragDrop.DragOverEvent, OnDragOver);
        AddHandler(DragDrop.DropEvent, OnDrop);
        Closing += (_, _) => CleanupOnClose();
    }

    private static Button ToolButton(string text, Action action, double leftMargin)
    {
        var button = new Button { Content = text, Margin = new Thickness(leftMargin, 0, 0, 0) };
        button.Click += (_, _) => action();
        return button;
    }

    // ---------- Sesiones recientes ----------
    private static readonly Cursor HandCursor = new(StandardCursorType.Hand);

    /// <summary>
    /// Reconstruye las tarjetas o filas de «Sesiones recientes» desde <c>recents.json</c>.
    /// Se muestran solo sin sesión abierta; con sesión activa deja ver la pantalla remota.
    /// </summary>
    private void RefreshRecentsPanel()
    {
        var recents = ConfigStore.LoadRecents();
        _recents = recents;
        _recentsWrap.Children.Clear();
        _recentsList.Children.Clear();
        _presence.ClearDots();
        foreach (var bitmap in _recentBitmaps) bitmap.Dispose();
        _recentBitmaps.Clear();

        if (_recentView == RecentView.Cards)
        {
            foreach (var recent in recents) _recentsWrap.Children.Add(RecentCard(recent));
        }
        else
        {
            var compact = _recentView == RecentView.Compact;
            foreach (var recent in recents) _recentsList.Children.Add(RecentRow(recent, compact));
        }
        _recentsWrap.IsVisible = _recentView == RecentView.Cards;
        _recentsList.IsVisible = _recentView != RecentView.Cards;
        UpdateViewButtons();

        var show = _guest is null && recents.Count > 0;
        _recentsPanel.IsVisible = show;
        _hint.IsVisible = _guest is null && !show;
        if (show)
        {
            if (!_presenceTimer.IsEnabled) _presenceTimer.Start();
            _ = RefreshPresenceAsync(recents);
        }
        else
        {
            _presenceTimer.Stop();
        }
    }

    private static RecentView LoadRecentViewPreference()
    {
        try
        {
            var path = Path.Combine(ConfigStore.DataDir, "recents-view.txt");
            if (File.Exists(path) &&
                Enum.TryParse<RecentView>(File.ReadAllText(path).Trim(), true, out var view))
                return view;
        }
        catch
        {
            // sin preferencia guardada: vista de tarjetas
        }
        return RecentView.Cards;
    }

    private void SaveRecentViewPreference()
    {
        try
        {
            Directory.CreateDirectory(ConfigStore.DataDir);
            File.WriteAllText(Path.Combine(ConfigStore.DataDir, "recents-view.txt"), _recentView.ToString());
        }
        catch (Exception ex)
        {
            Log.Write("Guardar vista de recientes: " + ex.Message);
        }
    }

    private Button ViewButton(string text, RecentView view)
    {
        var button = new Button
        {
            Content = text,
            FontSize = 11,
            Padding = new Thickness(8, 2, 8, 2)
        };
        button.Click += (_, _) => SetRecentView(view);
        return button;
    }

    private void SetRecentView(RecentView view)
    {
        if (_recentView == view) return;
        _recentView = view;
        SaveRecentViewPreference();
        RefreshRecentsPanel();
    }

    private void UpdateViewButtons()
    {
        var active = Brushes.White;
        var muted = new SolidColorBrush(Color.FromRgb(0x9A, 0x9A, 0xA8));
        _viewCardsButton.Foreground = _recentView == RecentView.Cards ? active : muted;
        _viewListButton.Foreground = _recentView == RecentView.Detailed ? active : muted;
        _viewCompactButton.Foreground = _recentView == RecentView.Compact ? active : muted;
    }

    /// <summary>Punto de presencia de una sesión; se colorea al consultar el relay.</summary>
    private Ellipse RecentDot(RecentSession recent)
    {
        var dot = new Ellipse
        {
            Width = 10,
            Height = 10,
            Fill = new SolidColorBrush(Color.FromRgb(0xCC, 0xCC, 0xCC)),
            VerticalAlignment = VerticalAlignment.Center
        };
        ToolTip.SetTip(dot, LocalizationService.T("Comprobando si está en línea…"));
        if (recent.Id.Length > 0) _presence.AddDot(recent.Id, dot);
        return dot;
    }

    /// <summary>Clic elige el ID; doble clic conecta (igual que en la versión de Windows).</summary>
    private void WireRecentActivation(Control control, RecentSession recent)
    {
        control.PointerPressed += async (_, e) =>
        {
            if (e.GetCurrentPoint(control).Properties.PointerUpdateKind != PointerUpdateKind.LeftButtonPressed) return;
            _remoteIdBox.Text = recent.Id;
            if (e.ClickCount == 2) await ConnectAsync();
            else _remoteIdBox.Focus();
            e.Handled = true;
        };
    }

    private static Button MoreButton(bool subtle = false)
    {
        var more = new Button
        {
            Content = "⋮",
            Width = 24,
            Height = 22,
            Padding = new Thickness(0),
            Background = subtle
                ? Brushes.Transparent
                : new SolidColorBrush(Color.FromRgb(0x19, 0x76, 0xD2)),
            BorderBrush = subtle
                ? Brushes.Transparent
                : new SolidColorBrush(Color.FromRgb(0x42, 0xA5, 0xF5)),
            BorderThickness = new Thickness(subtle ? 0 : 1),
            Foreground = subtle
                ? new SolidColorBrush(Color.FromRgb(0x9A, 0x9A, 0xA8))
                : Brushes.White,
            Cursor = HandCursor
        };
        ToolTip.SetTip(more, "Más acciones");
        return more;
    }

    private Border RecentCard(RecentSession recent)
    {
        var thumb = SessionThumbnails.Load(recent.Id);
        if (thumb is not null) _recentBitmaps.Add(thumb);
        var hasThumb = thumb is not null;

        var grid = new Grid();
        if (hasThumb)
        {
            grid.Children.Add(new Image { Source = thumb, Stretch = Stretch.UniformToFill });
            // Oscurece la miniatura para que el texto siga siendo legible.
            grid.Children.Add(new Border
            {
                Background = new LinearGradientBrush
                {
                    StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
                    EndPoint = new RelativePoint(0, 1, RelativeUnit.Relative),
                    GradientStops =
                    {
                        new GradientStop(Color.FromArgb(0x00, 0, 0, 0), 0),
                        new GradientStop(Color.FromArgb(0xCC, 0, 0, 0), 1)
                    }
                }
            });
        }

        var text = new StackPanel
        {
            VerticalAlignment = VerticalAlignment.Bottom,
            Margin = new Thickness(10, 0, 28, 8),
            Spacing = 2
        };
        text.Children.Add(new TextBlock
        {
            Text = recent.Display,
            FontWeight = FontWeight.SemiBold,
            Foreground = Brushes.White,
            TextTrimming = TextTrimming.CharacterEllipsis
        });
        text.Children.Add(new TextBlock
        {
            Text = FormatId(recent.Id),
            FontSize = 11,
            Foreground = new SolidColorBrush(Color.FromRgb(0xEE, 0xEE, 0xEE))
        });
        grid.Children.Add(text);

        var dot = RecentDot(recent);
        dot.HorizontalAlignment = HorizontalAlignment.Right;
        dot.VerticalAlignment = VerticalAlignment.Top;
        dot.Margin = new Thickness(0, 8, 8, 0);
        grid.Children.Add(dot);

        var menu = RecentMenu(recent);
        var more = MoreButton();
        more.HorizontalAlignment = HorizontalAlignment.Right;
        more.VerticalAlignment = VerticalAlignment.Bottom;
        more.Margin = new Thickness(0, 0, 6, 4);
        more.ContextMenu = menu;
        more.Click += (_, _) => menu.Open(more);
        grid.Children.Add(more);

        var card = new Border
        {
            Width = 200,
            Height = 112,
            Margin = new Thickness(0, 0, 10, 10),
            CornerRadius = new CornerRadius(6),
            ClipToBounds = true,
            Cursor = HandCursor,
            Background = new SolidColorBrush(Color.FromRgb(0x2A, 0x2A, 0x34)),
            Child = grid,
            ContextMenu = RecentMenu(recent)
        };
        ToolTip.SetTip(card, "Clic para elegir · doble clic para conectar");
        WireRecentActivation(card, recent);
        return card;
    }

    private Border RecentRow(RecentSession recent, bool compact)
    {
        var grid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions
            {
                new ColumnDefinition(GridLength.Auto),
                new ColumnDefinition(new GridLength(1, GridUnitType.Star)),
                new ColumnDefinition(GridLength.Auto)
            }
        };

        var dot = RecentDot(recent);
        dot.Margin = new Thickness(12, 0, 10, 0);
        Grid.SetColumn(dot, 0);
        grid.Children.Add(dot);

        var muted = new SolidColorBrush(Color.FromRgb(0x9A, 0x9A, 0xA8));
        var info = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 10,
            VerticalAlignment = VerticalAlignment.Center
        };
        info.Children.Add(new TextBlock { Text = recent.Display, FontWeight = FontWeight.SemiBold });
        info.Children.Add(new TextBlock { Text = FormatId(recent.Id), Foreground = muted });
        if (!compact)
        {
            info.Children.Add(new TextBlock
            {
                Text = recent.When.ToString("g"),
                FontSize = 11,
                Foreground = muted
            });
        }
        Grid.SetColumn(info, 1);
        grid.Children.Add(info);

        var menu = RecentMenu(recent);
        var more = MoreButton(subtle: true);
        more.Margin = new Thickness(8, 0, 10, 0);
        more.VerticalAlignment = VerticalAlignment.Center;
        more.ContextMenu = menu;
        more.Click += (_, _) => menu.Open(more);
        Grid.SetColumn(more, 2);
        grid.Children.Add(more);

        var row = new Border
        {
            Height = compact ? 30 : 40,
            CornerRadius = new CornerRadius(5),
            Background = new SolidColorBrush(Color.FromRgb(0x20, 0x20, 0x28)),
            Child = grid,
            Cursor = HandCursor,
            ContextMenu = RecentMenu(recent)
        };
        ToolTip.SetTip(row, "Clic para elegir · doble clic para conectar");
        WireRecentActivation(row, recent);
        return row;
    }

    /// <summary>
    /// Menú de acciones de una sesión reciente (también se abre con el botón ⋮ o con
    /// clic derecho). Todas las entradas hacen la acción de verdad.
    /// </summary>
    private ContextMenu RecentMenu(RecentSession recent)
    {
        var menu = new ContextMenu();
        menu.Items.Add(RecentAction("Conectar", () =>
        {
            _remoteIdBox.Text = recent.Id;
            _ = ConnectAsync();
        }));
        menu.Items.Add(RecentAction("Invitar a este equipo", () => _ = InviteAsync(recent.Id)));
        menu.Items.Add(new Separator());
        menu.Items.Add(RecentAction("Copiar ID", () => _ = CopyRecentAsync(recent)));
        menu.Items.Add(new Separator());
        menu.Items.Add(RecentAction("Añadir a favoritos", () => AddRecentToFavorites(recent)));
        menu.Items.Add(RecentAction("Cambiar nombre…", () => _ = RenameRecentAsync(recent)));
        menu.Items.Add(RecentAction("Quitar", () => RemoveRecent(recent)));
        return menu;
    }

    private static MenuItem RecentAction(string header, Action action)
    {
        var item = new MenuItem { Header = header };
        // Se difiere al cerrarse el menú: abrir un diálogo modal desde el clic del
        // menú contextual no llega a mostrarse.
        item.Click += (_, _) => Dispatcher.UIThread.Post(action);
        return item;
    }

    private async Task CopyRecentAsync(RecentSession recent)
    {
        await SetClipboardTextAsync(recent.Id);
        SetStatus("ID copiado: " + FormatId(recent.Id));
    }

    private void AddRecentToFavorites(RecentSession recent)
    {
        var contacts = ConfigStore.LoadContacts();
        var existing = contacts.FirstOrDefault(c => c.Id == recent.Id);
        if (existing is not null)
        {
            if (existing.Favorite) return;
            existing.Favorite = true;
        }
        else
        {
            contacts.Add(new Contact
            {
                Id = recent.Id,
                Name = recent.Display,
                Favorite = true,
                LastSeen = DateTime.Now
            });
        }
        ConfigStore.SaveContacts(contacts);
        SetStatus(LocalizationService.Format("{0} añadido a favoritos.", recent.Display));
    }

    private async Task RenameRecentAsync(RecentSession recent)
    {
        try
        {
            var dialog = new PromptDialog("Cambiar nombre",
                "Nombre para esta sesión (vacío para usar el del equipo):", false, recent.CustomName);
            var name = await dialog.ShowDialog<string?>(this);
            if (name is null) return;
            ConfigStore.RenameRecent(recent.Id, name);
            RefreshRecentsPanel();
        }
        catch (Exception ex)
        {
            Log.Write("Renombrar sesión reciente: " + ex);
            SetStatus("No se pudo cambiar el nombre: " + ex.Message);
        }
    }

    private void RemoveRecent(RecentSession recent)
    {
        ConfigStore.RemoveRecent(recent.Id);
        SessionThumbnails.Delete(recent.Id);
        SetStatus("Sesión quitada: " + recent.Display);
        RefreshRecentsPanel();
    }

    /// <summary>
    /// Pregunta al relay si cada equipo reciente está conectado y colorea su punto
    /// (verde en línea, gris sin conexión, gris claro si no se sabe).
    /// </summary>
    private async Task RefreshPresenceAsync(IReadOnlyList<RecentSession> recents)
    {
        var relay = _relay;
        if (relay is null) return;
        var generation = ++_presenceGeneration;
        var ids = recents.Select(r => r.Id).Where(id => id.Length > 0).Distinct().ToList();
        var sawOnline = false;
        foreach (var id in ids)
        {
            bool? online = null;
            try { online = await relay.IsOnlineAsync(id, CancellationToken.None); }
            catch { }
            if (generation != _presenceGeneration) return;
            _presence.Update(id, online, DateTime.UtcNow);
            sawOnline |= online == true;
            var tip = online switch
            {
                true => LocalizationService.T("En línea"),
                false => _presence.LastSeenOf(id) is { } seen
                    ? LocalizationService.Format("Sin conexión desde {0}", seen.ToLocalTime().ToString("g"))
                    : LocalizationService.T("Sin conexión"),
                _ => LocalizationService.T("Estado desconocido")
            };
            var color = online switch
            {
                true => Color.FromRgb(0x2E, 0xCC, 0x71),
                false => Color.FromRgb(0x99, 0x99, 0x99),
                _ => Color.FromRgb(0xCC, 0xCC, 0xCC)
            };
            foreach (var dot in _presence.DotsFor(id))
            {
                dot.Fill = new SolidColorBrush(color);
                ToolTip.SetTip(dot, tip);
            }
        }
        // Una sola escritura por sondeo, como en Windows.
        if (sawOnline) ConfigStore.SaveLastSeen(_presence.LastSeen);
    }

    /// <summary>Fondo recibido del host: se guarda como miniatura de la sesión reciente.</summary>
    private void OnWallpaperData(byte[] jpeg)
    {
        var guest = _guest;
        if (guest is null) return;
        SessionThumbnails.Save(guest.HostId, jpeg);
    }

    public static string FormatId(string id)
    {
        if (string.IsNullOrEmpty(id)) return "";
        var parts = new List<string>();
        for (var i = id.Length; i > 0; i -= 3)
            parts.Insert(0, id[Math.Max(0, i - 3)..Math.Min(i, id.Length)]);
        return string.Join(" ", parts);
    }

    private void SetStatus(string text) =>
        Dispatcher.UIThread.Post(() => _statusText.Text = LocalizationService.T(text));

    private async Task StartHostAsync()
    {
        try
        {
            await _host!.StartAsync();
            _hostStarted = true;
            Dispatcher.UIThread.Post(() =>
            {
                if (_guest is null) UpdateStatus();
            });
        }
        catch (Exception ex)
        {
            Log.Write("Host Linux: " + ex.Message);
            SetStatus("Cliente listo (host no disponible: " + ex.Message + ")");
        }
    }

    private Task<Permissions?> OnHostIncomingConsent(string id, string alias, string address)
    {
        return RunOnUiAsync(async () =>
        {
            if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
            Activate();
            // Aviso sonoro de solicitud entrante (en Windows suena igual).
            LinuxNotify.IncomingRequest();
            if (ConfigStore.Config.NotifyInvitations && !IsActive)
            {
                LinuxNotify.Invitation("Solicitud de conexión",
                    LocalizationService.Format("Equipo {0} quiere conectarse.", string.IsNullOrWhiteSpace(alias) ? FormatId(id) : alias));
            }
            var dialog = new ConsentDialog(id, alias, address);
            return await dialog.ShowDialog<Permissions?>(this);
        });
    }

    private static Task<T> RunOnUiAsync<T>(Func<Task<T>> action)
    {
        if (Dispatcher.UIThread.CheckAccess())
            return action();
        var tcs = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        Dispatcher.UIThread.Post(async () =>
        {
            try { tcs.TrySetResult(await action()); }
            catch (Exception ex) { tcs.TrySetException(ex); }
        });
        return tcs.Task;
    }

    private void UpdateStatus()
    {
        if (_guest is not null)
        {
            var size = _frameWidth > 0 ? $" · {_frameWidth}x{_frameHeight}" : "";
            var route = string.IsNullOrWhiteSpace(_guest.Route) ? "" : $" · {_guest.Route}";
            _statusText.Text = LocalizationService.Format("Conectado a {0} · {1} fps{2}{3}", _hostLabel, _fps, size, route);
            return;
        }
        var incoming = _host?.IncomingState ?? (0, "", "");
        if (incoming.Count > 0)
        {
            var who = string.IsNullOrWhiteSpace(incoming.Alias)
                ? FormatId(incoming.Id)
                : incoming.Alias + " (" + FormatId(incoming.Id) + ")";
            var extra = incoming.Count > 1 ? $" +{incoming.Count - 1}" : "";
            _statusText.Text = LocalizationService.Format(
                "Sesión entrante activa de {0}{1} · Host Linux escuchando en {2} · Mi ID: {3}",
                who, extra, ConfigStore.Config.ListenPort, FormatId(_ownId));
            return;
        }
        var host = _hostStarted
            ? LocalizationService.Format("Host Linux escuchando en {0} · ", ConfigStore.Config.ListenPort)
            : "";
        _statusText.Text = LocalizationService.T("Desconectado · ") + host +
                           LocalizationService.T("Mi ID: ") + FormatId(_ownId);
    }

    private async Task ConnectAsync()
    {
        if (_connecting) return;
        if (_guest is not null)
        {
            await DisconnectAsync();
            return;
        }
        if (_host?.IncomingState.Id.Length > 0)
        {
            SetStatus("Ya hay una sesión remota en curso. Ciérrela antes de iniciar otra.");
            return;
        }

        var id = IdentityService.NormalizeId(_remoteIdBox.Text ?? "");
        if (!IdentityService.IsValidId(id))
        {
            SetStatus("ID no válido: introduzca el ID numérico del equipo (6-12 dígitos).");
            return;
        }

        _connecting = true;
        _connectButton.IsEnabled = false;
        _connectButton.Content = "Conectando…";
        SetStatus(LocalizationService.Format("Conectando con {0}…", FormatId(id)));

        try
        {
            if (_relay is null)
                throw new InvalidOperationException("No hay relay configurado.");

            var wait = DateTime.UtcNow.AddSeconds(8);
            while (!_relay.Connected && DateTime.UtcNow < wait)
                await Task.Delay(150);

            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(180));
            var passwordAnswered = false;
            string? cachedPassword = null;
            Func<Task<string?>> passwordProvider = async () =>
            {
                if (!passwordAnswered)
                {
                    cachedPassword = await AskPromptAsync("Contraseña", "Contraseña del equipo remoto:", true);
                    passwordAnswered = true;
                }
                return cachedPassword;
            };
            var codeAnswered = false;
            string? cachedCode = null;
            Func<Task<string?>> twoFactorProvider = async () =>
            {
                if (!codeAnswered)
                {
                    cachedCode = await AskPromptAsync("Código 2FA", "Introduzca el código de 6 dígitos:", false);
                    codeAnswered = true;
                }
                return cachedCode;
            };

            RemoteGuest guest = await ConnectGuestAsync(id, passwordProvider, twoFactorProvider, cts.Token);
            _guest = guest;
            _sessionGeneration++;
            _guest.FrameData += OnFrameData;
            _guest.Disconnected += OnGuestDisconnected;
            _guest.ChatReceived += OnChatReceived;
            _guest.WallpaperData += OnWallpaperData;
            _guest.ClipboardReceived += OnClipboardReceived;
            _guest.FileReceived += OnFileReceived;
            _guest.FileProgress += OnFileProgress;
            _guest.SystemActionResultReceived += OnSystemActionResult;
            _guest.AudioFormatReceived += OnAudioFormat;
            _guest.AudioBlockReceived += OnAudioBlock;
            _guest.MonitorsReceived += () => Dispatcher.UIThread.Post(UpdateStatus);
            _ = guest.SetQuality(ConfigStore.Config.JpegQuality, ConfigStore.Config.Fps);
            _hostLabel = string.IsNullOrWhiteSpace(guest.HostName) ? FormatId(guest.HostId) : guest.HostName;
            ConfigStore.AddRecent(guest.HostId, guest.HostName);
            _chatStack.Children.Clear();
            foreach (var item in ConfigStore.LoadChatHistory()
                         .Where(x => x.PeerId == guest.HostId)
                         .TakeLast(200))
            {
                var prefix = item.Direction == "out" ? "Yo: " : _hostLabel + ": ";
                AddChat(prefix + item.Text, item.When);
            }
            _frameWidth = 0;
            _frameHeight = 0;
            _frames = 0;
            _fps = 0;
            _lastTick = Environment.TickCount64;
            _hint.IsVisible = false;
            Title = "MiDesk Linux - " + _hostLabel;
            _connectButton.Content = "Desconectar";
            _connectButton.IsEnabled = true;
            _qualityBox.IsEnabled = true;
            _connecting = false;
            UpdateStatus();
            RefreshRecentsPanel();
            _image.Focus();
            UpdateAudio();
            UpdateMicrophone();
        }
        catch (Exception ex)
        {
            _connecting = false;
            // Si se llegó a asignar el invitado, se suelta para no dejar el estado a medias.
            if (_guest is not null)
            {
                var broken = _guest;
                _guest = null;
                _sessionGeneration++;
                try { await broken.DisposeAsync(); } catch { }
            }
            _connectButton.Content = "Conectar";
            _connectButton.IsEnabled = true;
            SetStatus("No se pudo conectar: " + ex.Message);
        }
    }

    /// <summary>
    /// Conecta al ID remoto: candidato P2P (UDP fiable, luego TCP directo) y, si falla,
    /// relay. La huella siempre se fija (TLS obligatorio).
    /// </summary>
    private async Task<RemoteGuest> ConnectGuestAsync(string id,
        Func<Task<string?>> password, Func<Task<string?>> twoFactor, CancellationToken ct)
    {
        // Red local primero: si el equipo responde al descubrimiento, se conecta directo.
        if (_discovery is not null)
        {
            PeerInfo? peer = null;
            try { peer = await _discovery.ResolveAsync(id, TimeSpan.FromSeconds(1.2)); }
            catch (Exception ex) { Log.Write("Descubrimiento Linux: " + ex.Message); }
            if (peer is not null && peer.Port > 0 && SecureTransport.IsValidFingerprint(peer.Fingerprint))
            {
                // Fuera del try: un cambio de huella debe abortar la conexión, no degradar al relay.
                KnownHosts.RequireUnchanged("id:" + id, peer.Fingerprint);
                try
                {
                    var direct = await RemoteGuest.ConnectDirectAsync(peer.Address, peer.Port,
                        peer.Fingerprint, password, twoFactor, ct);
                    KnownHosts.Set("id:" + id, peer.Fingerprint);
                    direct.Route = "LAN directo";
                    Log.Write($"Linux: conexión LAN directa a {peer.Address}:{peer.Port}");
                    return direct;
                }
                catch (Exception ex) { Log.Write("LAN directo Linux: " + ex.Message); }
            }
        }

        if (ConfigStore.Config.AllowDirect && _relay is not null)
        {
            P2pCandidate? candidate = null;
            try { candidate = await _relay.GetCandidateAsync(id, ct); }
            catch (Exception ex) { Log.Write("P2P Linux candidato: " + ex.Message); }

            if (candidate is not null)
            {
                // Igual que en Windows: la huella del candidato debe coincidir con la guardada.
                KnownHosts.RequireUnchanged("id:" + id, candidate.Fingerprint);
                var endpoints = BuildUdpEndpoints(candidate);
                if (endpoints.Count > 0)
                {
                    using var udpCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    var hostReached = 0;
                    void OnChallenge()
                    {
                        if (Interlocked.Exchange(ref hostReached, 1) == 0)
                            udpCts.CancelAfter(TimeSpan.FromSeconds(150));
                    }
                    _ = Task.Run(async () =>
                    {
                        try
                        {
                            await Task.Delay(TimeSpan.FromSeconds(2), udpCts.Token);
                            if (Volatile.Read(ref hostReached) == 0) udpCts.Cancel();
                        }
                        catch (OperationCanceledException) { }
                    }, CancellationToken.None);
                    try
                    {
                        var udp = await ReliableUdpStream.ConnectAsync(endpoints, udpCts.Token);
                        try
                        {
                            var guest = await RemoteGuest.ConnectStreamAsync(udp, candidate.Fingerprint,
                                password, twoFactor, udpCts.Token, OnChallenge);
                            KnownHosts.Set("id:" + id, candidate.Fingerprint);
                            guest.Route = "P2P UDP";
                            Log.Write($"Linux: P2P UDP directo a {string.Join(", ", endpoints)} (usado {udp.RemoteEndPoint})");
                            SetStatus("Conectado por P2P UDP.");
                            return guest;
                        }
                        catch
                        {
                            udp.Dispose();
                            throw;
                        }
                    }
                    catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
                    catch (Exception ex) { Log.Write("Linux P2P UDP falló: " + ex.Message); }
                }

                if (candidate.Port > 0)
                {
                    using var directCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    var hostReached = 0;
                    void OnChallenge()
                    {
                        if (Interlocked.Exchange(ref hostReached, 1) == 0)
                            directCts.CancelAfter(TimeSpan.FromSeconds(150));
                    }
                    _ = Task.Run(async () =>
                    {
                        try
                        {
                            await Task.Delay(TimeSpan.FromSeconds(6), directCts.Token);
                            if (Volatile.Read(ref hostReached) == 0) directCts.Cancel();
                        }
                        catch (OperationCanceledException) { }
                    }, CancellationToken.None);
                    try
                    {
                        var guest = await RemoteGuest.ConnectDirectAsync(candidate.PublicHost, candidate.Port,
                            candidate.Fingerprint, password, twoFactor, directCts.Token, OnChallenge);
                        KnownHosts.Set("id:" + id, candidate.Fingerprint);
                        guest.Route = "P2P TCP";
                        Log.Write($"Linux: P2P TCP directo a {candidate.PublicHost}:{candidate.Port}");
                        SetStatus("Conectado por P2P TCP.");
                        return guest;
                    }
                    catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
                    catch (Exception ex) { Log.Write("Linux P2P TCP falló: " + ex.Message); }
                }
            }
        }

        var (stream, fingerprint) = await _relay!.ConnectAsync(id, ct);
        KnownHosts.RequireUnchanged(id, fingerprint);
        try
        {
            var guest = await RemoteGuest.ConnectStreamAsync(stream, fingerprint,
                password, twoFactor, ct);
            KnownHosts.Set("id:" + id, fingerprint);
            guest.Route = "Relay";
            return guest;
        }
        catch
        {
            stream.Dispose();
            throw;
        }
    }

    private static List<IPEndPoint> BuildUdpEndpoints(P2pCandidate candidate)
    {
        var endpoints = new List<IPEndPoint>();
        void Add(string host, int port)
        {
            if (string.IsNullOrWhiteSpace(host) || port is <= 0 or > 65535) return;
            try
            {
                IPAddress? ip = IPAddress.TryParse(host, out var parsed)
                    ? parsed
                    : Dns.GetHostAddresses(host).FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork);
                if (ip is null) return;
                var endpoint = new IPEndPoint(ip, port);
                if (!endpoints.Any(e => e.Equals(endpoint))) endpoints.Add(endpoint);
            }
            catch
            {
                // host no resoluble
            }
        }

        // Primero LAN (directa y de menor latencia), después el candidato público.
        Add(candidate.UdpLanHost, candidate.UdpLanPort);
        Add(candidate.UdpHost, candidate.UdpPort);
        return endpoints;
    }

    private async Task<string?> AskPromptAsync(string title, string label, bool password)
    {
        if (Dispatcher.UIThread.CheckAccess())
        {
            var dialog = new PromptDialog(title, label, password);
            return await dialog.ShowDialog<string?>(this);
        }

        var tcs = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        Dispatcher.UIThread.Post(async () =>
        {
            try
            {
                var dialog = new PromptDialog(title, label, password);
                tcs.TrySetResult(await dialog.ShowDialog<string?>(this));
            }
            catch (Exception ex)
            {
                tcs.TrySetException(ex);
            }
        });
        return await tcs.Task;
    }

    private async Task DisconnectAsync()
    {
        var guest = _guest;
        _guest = null;
        StopAudio();
        StopMicrophone();
        if (guest is not null)
        {
            LinuxNotify.SessionEnded();
            await ReleaseGuestAsync(guest);
        }
        CleanupUi();
        SetStatus("Desconectado");
    }

    /// <summary>Desuscribe los eventos del invitado y lo libera (camino único de limpieza).</summary>
    private async Task ReleaseGuestAsync(RemoteGuest guest)
    {
        guest.FrameData -= OnFrameData;
        guest.Disconnected -= OnGuestDisconnected;
        guest.ChatReceived -= OnChatReceived;
        guest.WallpaperData -= OnWallpaperData;
        guest.ClipboardReceived -= OnClipboardReceived;
        guest.FileReceived -= OnFileReceived;
        guest.FileProgress -= OnFileProgress;
        guest.SystemActionResultReceived -= OnSystemActionResult;
        guest.AudioFormatReceived -= OnAudioFormat;
        guest.AudioBlockReceived -= OnAudioBlock;
        try { await guest.DisposeAsync(); } catch { }
    }

    private void OnGuestDisconnected()
    {
        Dispatcher.UIThread.Post(() =>
        {
            var guest = _guest;
            if (guest is null) return;
            _guest = null;
            // Fin pedido por el otro equipo o caída: se distingue igual que en Windows.
            if (guest.RemoteSaidBye) LinuxNotify.SessionEnded();
            else LinuxNotify.ConnectionLost();
            _ = ReleaseGuestAsync(guest);
            StopAudio();
            StopMicrophone();
            CleanupUi();
            SetStatus("Conexión finalizada");
        });
    }

    private void CleanupUi()
    {
        _sessionGeneration++;
        _connecting = false;
        _connectButton.Content = "Conectar";
        _connectButton.IsEnabled = true;
        _qualityBox.IsEnabled = false;
        _image.Source = null;
        _fileQueue.Clear();
        _filePanel.IsVisible = false;
        CloseSessionTools();
        _chatStack.Children.Clear();
        _bitmap?.Dispose();
        _bitmap = null;
        _frameWidth = 0;
        _frameHeight = 0;
        _frames = 0;
        _fps = 0;
        _hostLabel = "";
        Title = "MiDesk Linux";
        RefreshRecentsPanel();
        UpdateStatus();
    }

    private void CleanupOnClose()
    {
        _timer.Stop();
        _clipTimer.Stop();
        _presenceTimer.Stop();
        CloseSessionTools();
        StopAudio();
        StopMicrophone();
        var guest = _guest;
        _guest = null;
        if (guest is not null)
        {
            try { guest.DisposeAsync().AsTask().Wait(700); } catch { }
        }
        if (_host is not null)
        {
            try { _host.DisposeAsync().AsTask().Wait(700); } catch { }
            _host = null;
        }
        if (_relay is not null)
        {
            try { _relay.DisposeAsync().AsTask().Wait(700); } catch { }
            _relay = null;
        }
        if (_discovery is not null)
        {
            try { _discovery.DisposeAsync().AsTask().Wait(700); } catch { }
            _discovery = null;
        }
        _bitmap?.Dispose();
        _bitmap = null;
    }

    /// <summary>
    /// Busca una versión nueva y, si existe, descarga e instala el paquete .deb
    /// (el escritorio pide la contraseña del administrador).
    /// </summary>
    private async Task CheckForUpdatesAsync()
    {
        SetStatus("Buscando actualizaciones…");
        var fetched = await LinuxUpdateCheck.FetchLatestAsync();
        var release = fetched.Release;
        var current = LinuxUpdateCheck.CurrentVersion;
        if (release is null)
        {
            SetStatus(fetched.Error is not null
                ? LocalizationService.Format("No se pudo consultar si hay actualizaciones: {0}", fetched.Error)
                : LocalizationService.Format("Ya tienes la última versión de MiDesk Linux ({0}).", current?.ToString() ?? ""));
            return;
        }
        var latest = LinuxUpdateCheck.ParseVersion(release.Tag);
        if (latest is null || current is null || latest <= current)
        {
            SetStatus(LocalizationService.Format("Ya tienes la última versión de MiDesk Linux ({0}).", current?.ToString() ?? ""));
            return;
        }
        if (string.IsNullOrWhiteSpace(release.DebUrl))
        {
            SetStatus(LocalizationService.Format("Hay una versión nueva ({0}) pero el release no incluye el paquete .deb.", release.Tag));
            return;
        }

        var confirm = new ConfirmDialog("MiDesk",
            LocalizationService.Format("Hay una versión nueva ({0}). ¿Descargar e instalar ahora?", release.Tag));
        if (!await confirm.ShowDialog<bool>(this)) return;

        SetStatus(LocalizationService.Format("Descargando {0}…", release.Tag));
        var deb = await LinuxUpdateCheck.DownloadDebAsync(release);
        if (deb is null)
        {
            SetStatus("No se pudo descargar la actualización.");
            return;
        }
        SetStatus(LinuxUpdateCheck.InstallDeb(deb));
    }

    /// <summary>Abre el manual de uso (mismo HTML que la versión de Windows).</summary>
    private void OpenManual()
    {
        try
        {
            var path = Path.Combine(ConfigStore.DataDir, "manual.html");
            Directory.CreateDirectory(ConfigStore.DataDir);
            using (var stream = typeof(MainWindow).Assembly
                       .GetManifestResourceStream("MiDesk.Manual.manual.html"))
            {
                if (stream is null)
                {
                    Log.Write("Manual: recurso no encontrado.");
                    return;
                }
                using var file = File.Create(path);
                stream.CopyTo(file);
            }
            Process.Start(new ProcessStartInfo("xdg-open", path) { UseShellExecute = false });
        }
        catch (Exception ex)
        {
            Log.Write("Manual: " + ex.Message);
            LinuxNotify.Show("No se pudo abrir el manual", ex.Message);
        }
    }

    private void OnFrameData(byte[] jpeg, FrameInfo info)
    {
        Bitmap bitmap;
        try
        {
            using var ms = new MemoryStream(jpeg, writable: false);
            bitmap = new Bitmap(ms);
        }
        catch
        {
            return;
        }

        var generation = _sessionGeneration;
        var width = info.Width > 0 ? info.Width : bitmap.PixelSize.Width;
        var height = info.Height > 0 ? info.Height : bitmap.PixelSize.Height;
        Dispatcher.UIThread.Post(() =>
        {
            // Un fotograma encolado de una sesión ya cerrada no debe repintar la pantalla.
            if (generation != _sessionGeneration)
            {
                bitmap.Dispose();
                return;
            }
            var old = _bitmap;
            _bitmap = bitmap;
            _image.Source = bitmap;
            old?.Dispose();
            _frameWidth = width;
            _frameHeight = height;
            Interlocked.Increment(ref _frames);
        });
    }

    // ---------- Audio ----------

    private void UpdateAudio()
    {
        if (_guest is null) return;
        if (_soundCheck.IsChecked == true)
            _ = _guest.SendAudioStart();
        else
        {
            try { _ = _guest.SendAudioStop(); } catch { }
            _audioPlayer?.Dispose();
            _audioPlayer = null;
        }
    }

    private void OnAudioFormat(AudioFormatMsg format)
    {
        // _soundCheck es un control: solo se toca en el hilo de la interfaz.
        Dispatcher.UIThread.Post(() =>
        {
            if (_soundCheck.IsChecked != true) return;
            _audioPlayer?.Dispose();
            _audioPlayer = LinuxAudioPlayback.TryStart(format.Rate, format.Channels);
            if (_audioPlayer is null) SetStatus("No se pudo iniciar la salida de audio (pw-cat).");
        });
    }

    private void OnAudioBlock(AudioPacket packet, byte[] pcm)
    {
        var player = _audioPlayer;
        player?.Write(pcm);
    }

    private void StopAudio()
    {
        _audioPlayer?.Dispose();
        _audioPlayer = null;
    }

    private void UpdateMicrophone()
    {
        if (_guest is null) return;
        if (_micCheck.IsChecked == true)
        {
            var guest = _guest;
            _audioCapture = LinuxAudioCapture.TryStart((pcm, ts, seq) =>
            {
                try
                {
                    _ = guest.SendMicBlock(new AudioPacket { TimestampMs = ts, Sequence = seq }, pcm);
                }
                catch { }
            });
            if (_audioCapture is null)
            {
                SetStatus("No se pudo iniciar el micrófono (pw-cat).");
                return;
            }
            _ = _guest.SendMicStart();
        }
        else
        {
            StopMicrophone();
            try { _ = _guest.SendMicStop(); } catch { }
        }
    }

    private void StopMicrophone()
    {
        _audioCapture?.Dispose();
        _audioCapture = null;
    }

    // ---------- Chat, archivos, portapapeles ----------

    private void AddChat(string text, DateTime? when = null)
    {
        var stamp = when ?? DateTime.Now;
        var prefix = stamp.Year > 2000 ? $"[{stamp:HH:mm}] " : "";
        var block = new TextBlock
        {
            // Traduce los prefijos conocidos («Yo: », «Remoto: ») y deja el resto.
            Text = LocalizationService.T(prefix + text),
            TextWrapping = TextWrapping.Wrap
        };
        var menu = new ContextMenu();
        var copy = new MenuItem { Header = "Copiar mensaje" };
        copy.Click += async (_, _) => await SetClipboardTextAsync(text);
        menu.Items.Add(copy);
        block.ContextMenu = menu;
        _chatStack.Children.Add(block);
        _chatScroll.ScrollToEnd();
    }

    private async Task ClearChatHistoryAsync()
    {
        var confirm = new ConfirmDialog("MiDesk", "¿Borrar el historial de chat?");
        if (!await confirm.ShowDialog<bool>(this)) return;
        _chatStack.Children.Clear();
        string? peer = _guest?.HostId;
        if (string.IsNullOrEmpty(peer))
        {
            var incoming = _host?.IncomingState;
            if (incoming is not null) peer = incoming.Value.Id;
        }
        ConfigStore.ClearChatHistory(string.IsNullOrEmpty(peer) ? null : peer);
    }

    private void OnChatReceived(string text)
    {
        var guest = _guest;
        if (guest is not null) ConfigStore.AddChatMessage(guest.HostId, "in", text);
        Dispatcher.UIThread.Post(() =>
        {
            AddChat("Remoto: " + text);
            if (ConfigStore.Config.NotifyChat && (!IsActive || !_chatPanel.IsVisible))
            {
                SetStatus(LocalizationService.Format("Mensaje de {0}: {1}", _hostLabel, text));
                LinuxNotify.Chat();
            }
        });
    }

    private async Task SendChatAsync()
    {
        var text = (_chatInput.Text ?? "").Trim();
        if (text.Length == 0) return;

        var guest = _guest;
        if (guest is not null)
        {
            _chatInput.Text = "";
            ConfigStore.AddChatMessage(guest.HostId, "out", text);
            AddChat("Yo: " + text);
            await guest.SendChat(text);
            return;
        }

        // Sesión entrante (host): se responde por la sesión activa.
        var host = _host;
        if (host is null) return;
        var st = host.IncomingState;
        if (st.Id.Length == 0 || !await host.SendChatAsync(text)) return;
        _chatInput.Text = "";
        ConfigStore.AddChatMessage(st.Id, "out", text);
        AddChat("Yo: " + text);
    }

    private async Task SendFileAsync()
    {
        if (_guest is null)
        {
            SetStatus("Conéctese primero para enviar archivos.");
            return;
        }
        try
        {
            var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = "Enviar archivos al equipo remoto",
                AllowMultiple = true
            });
            var paths = files.Select(f => f.TryGetLocalPath())
                .Where(p => !string.IsNullOrWhiteSpace(p))
                .Select(p => p!)
                .ToList();
            QueueSendFiles(paths);
        }
        catch (Exception ex)
        {
            SetStatus("No se pudo enviar el archivo: " + ex.Message);
        }
    }

    private void QueueSendFiles(IEnumerable<string> paths)
    {
        foreach (var path in paths)
        {
            if (!string.IsNullOrWhiteSpace(path) && File.Exists(path)) _fileQueue.Enqueue(path);
        }
        if (!_fileQueueRunning && _fileQueue.Count > 0) _ = ProcessFileQueueAsync();
    }

    private async Task ProcessFileQueueAsync()
    {
        if (_fileQueueRunning) return;
        _fileQueueRunning = true;
        try
        {
            while (_fileQueue.Count > 0)
            {
                var path = _fileQueue.Dequeue();
                var guest = _guest;
                if (guest is null || !File.Exists(path)) continue;
                try
                {
                    SetStatus("Enviando archivo: " + Path.GetFileName(path));
                    await guest.SendFile(path);
                    Dispatcher.UIThread.Post(() => AddChat($"[Archivo enviado: {Path.GetFileName(path)}]"));
                }
                catch (OperationCanceledException)
                {
                    Dispatcher.UIThread.Post(() => SetStatus("Transferencia cancelada."));
                }
                catch (Exception ex)
                {
                    Dispatcher.UIThread.Post(() => SetStatus("No se pudo enviar: " + ex.Message));
                }
            }
        }
        finally
        {
            _fileQueueRunning = false;
        }
    }

    private void OnFileProgress(FileProgressInfo info) => Dispatcher.UIThread.Post(() =>
    {
        if (info.Done)
        {
            SetStatus((info.Incoming ? "Archivo recibido: " : "Archivo enviado: ") + info.Name);
            _ = HideFilePanelSoonAsync();
            return;
        }
        if (info.Cancelled)
        {
            AddChat($"[Transferencia cancelada: {info.Name}]");
            SetStatus("Transferencia cancelada.");
            _filePanel.IsVisible = false;
            return;
        }

        var now = Environment.TickCount64;
        if (_fileTransferName != info.Name || _fileIncoming != info.Incoming || now - _fileLastTicks > 2000)
        {
            _fileTransferName = info.Name;
            _fileIncoming = info.Incoming;
            _fileLastTicks = now;
            _fileLastBytes = info.Transferred;
            _fileSpeed = 0;
        }
        else if (now > _fileLastTicks)
        {
            var dt = (now - _fileLastTicks) / 1000.0;
            if (dt >= 0.4)
            {
                _fileSpeed = Math.Max(0, (info.Transferred - _fileLastBytes) / dt);
                _fileLastBytes = info.Transferred;
                _fileLastTicks = now;
            }
        }
        var pct = info.Total > 0 ? Math.Clamp(info.Transferred * 100.0 / info.Total, 0, 100) : 0;
        _fileProgress.Value = pct;
        var verb = info.Incoming ? "Recibiendo" : "Enviando";
        var speed = _fileSpeed > 0 ? $" · {FormatBytes((long)_fileSpeed)}/s" : "";
        _fileText.Text = $"{verb} {info.Name}: {pct:0}% " +
                         $"({FormatBytes(info.Transferred)} de {FormatBytes(info.Total)}){speed}";
        _fileCancelButton.IsVisible = !info.Incoming;
        _filePanelVersion++;
        _filePanel.IsVisible = true;
    });

    private async Task HideFilePanelSoonAsync()
    {
        var version = ++_filePanelVersion;
        await Task.Delay(2500);
        Dispatcher.UIThread.Post(() =>
        {
            if (version == _filePanelVersion) _filePanel.IsVisible = false;
        });
    }

    private static string FormatBytes(long bytes)
    {
        if (bytes < 1024) return bytes + " B";
        if (bytes < 1024 * 1024) return $"{bytes / 1024.0:0.#} KB";
        if (bytes < 1024L * 1024 * 1024) return $"{bytes / (1024.0 * 1024):0.#} MB";
        return $"{bytes / (1024.0 * 1024 * 1024):0.##} GB";
    }

    private void OnFileReceived(string path) => Dispatcher.UIThread.Post(() =>
    {
        SetStatus("Archivo recibido: " + path);
        AddChat("[Archivo recibido: " + Path.GetFileName(path) + "]");
    });

    private void OnSystemActionResult(SystemActionResult result) => Dispatcher.UIThread.Post(() =>
    {
        SetStatus(result.Message);
        AddChat(LocalizationService.T("[Sistema]") + " " + result.Message);
    });

    private void OnSocksStatus(string message) => Dispatcher.UIThread.Post(() => SetStatus(message));

    private void OnDragOver(object? sender, DragEventArgs e)
    {
        e.DragEffects = e.DataTransfer.Contains(DataFormat.File)
            ? DragDropEffects.Copy
            : DragDropEffects.None;
        e.Handled = true;
    }

    private void OnDrop(object? sender, DragEventArgs e)
    {
        var files = e.DataTransfer.TryGetFiles();
        if (files is not null)
        {
            QueueSendFiles(files.Select(f => f.TryGetLocalPath())
                .Where(p => !string.IsNullOrWhiteSpace(p)).Select(p => p!));
        }
        e.Handled = true;
    }

    private async Task SendClipboardFilesAsync()
    {
        if (_guest is null)
        {
            SetStatus("Conéctese primero para enviar archivos.");
            return;
        }
        var files = await GetClipboardFilesAsync();
        if (files.Count == 0)
        {
            SetStatus("No hay archivos en el portapapeles.");
            return;
        }
        QueueSendFiles(files);
    }

    private async Task PasteClipboardImageAsync()
    {
        if (_guest is null) return;
        var bitmap = await GetClipboardBitmapAsync();
        if (bitmap is null)
        {
            SetStatus("No hay imagen en el portapapeles.");
            return;
        }
        using (bitmap)
        {
            try
            {
                var dir = Path.Combine(Path.GetTempPath(), "MiDesk");
                Directory.CreateDirectory(dir);
                var path = Path.Combine(dir, $"portapapeles_{DateTime.Now:yyyyMMdd_HHmmss}.png");
                bitmap.Save(path);
                QueueSendFiles(new[] { path });
                AddChat("[Imagen del portapapeles enviada]");
            }
            catch (Exception ex)
            {
                SetStatus("No se pudo enviar la imagen: " + ex.Message);
            }
        }
    }

    private async Task<IReadOnlyList<string>> GetClipboardFilesAsync()
    {
        try
        {
            var clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
            if (clipboard is null) return Array.Empty<string>();
            var transfer = await clipboard.TryGetDataAsync();
            if (transfer is null) return Array.Empty<string>();
            try
            {
                var files = await transfer.TryGetFilesAsync();
                if (files is null) return Array.Empty<string>();
                return files.Select(f => f.TryGetLocalPath())
                    .Where(p => !string.IsNullOrWhiteSpace(p)).Select(p => p!).ToList();
            }
            finally
            {
                if (transfer is IAsyncDisposable disposable) await disposable.DisposeAsync();
            }
        }
        catch
        {
            return Array.Empty<string>();
        }
    }

    private async Task<Bitmap?> GetClipboardBitmapAsync()
    {
        try
        {
            var clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
            if (clipboard is null) return null;
            var transfer = await clipboard.TryGetDataAsync();
            if (transfer is null) return null;
            try
            {
                return await transfer.TryGetBitmapAsync();
            }
            finally
            {
                if (transfer is IAsyncDisposable disposable) await disposable.DisposeAsync();
            }
        }
        catch
        {
            return null;
        }
    }

    private async Task SendClipboardAsync()
    {
        if (_guest is null)
        {
            SetStatus("Conéctese primero para enviar el portapapeles.");
            return;
        }
        var text = await GetClipboardTextAsync();
        if (string.IsNullOrEmpty(text)) return;
        _lastClipText = text;
        await _guest.SendClipboard(text);
        SetStatus("Portapapeles enviado.");
    }

    private void OnClipboardReceived(string text)
    {
        Dispatcher.UIThread.Post(async () =>
        {
            _lastClipText = text;
            await SetClipboardTextAsync(text);
            SetStatus("Portapapeles recibido.");
        });
    }

    private async Task PollClipboardAsync()
    {
        if (_guest is null || _clipBusy || !ConfigStore.Config.ClipboardSync) return;
        _clipBusy = true;
        try
        {
            var text = await GetClipboardTextAsync();
            if (!string.IsNullOrEmpty(text) && text != _lastClipText)
            {
                _lastClipText = text;
                var guest = _guest;
                if (guest is not null) await guest.SendClipboard(text);
            }
        }
        finally
        {
            _clipBusy = false;
        }
    }

    private async Task<string?> GetClipboardTextAsync()
    {
        try
        {
            var clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
            return clipboard is null ? null : await clipboard.TryGetTextAsync();
        }
        catch { return null; }
    }

    private async Task SetClipboardTextAsync(string text)
    {
        try
        {
            var clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
            if (clipboard is not null) await clipboard.SetTextAsync(text);
        }
        catch { }
    }

    // ---------- Noticias e invitaciones ----------

    private async Task RefreshNewsAsync()
    {
        try
        {
            if (_relay is null) return;
            var fresh = await NewsService.RefreshAsync(_relay, CancellationToken.None);
            if (fresh is not null)
                Dispatcher.UIThread.Post(() => _news = fresh);
        }
        catch (Exception ex)
        {
            Log.Write("Noticias: " + ex.Message);
        }
    }

    private async Task OpenNewsAsync()
    {
        if (_news.Count == 0)
        {
            await RefreshNewsAsync();
            _news = NewsService.LoadCache();
        }
        if (_news.Count == 0)
        {
            SetStatus("No hay noticias publicadas o sin conexión con el relay.");
            return;
        }
        var window = new NewsWindow(_news);
        await window.ShowDialog(this);
    }

    private async Task OpenInvitationsAsync()
    {
        var window = new InvitationsWindow();
        var fromId = await window.ShowDialog<string?>(this);
        UpdateInvitesButton();
        if (!string.IsNullOrWhiteSpace(fromId))
        {
            _remoteIdBox.Text = fromId;
            await ConnectAsync();
        }
    }

    private void OnInvitationReceived(Invitation invitation)
    {
        Dispatcher.UIThread.Post(() =>
        {
            var list = ConfigStore.LoadInvitations();
            if (list.Any(i => i.Id == invitation.Id)) return;
            list.Insert(0, invitation);
            if (list.Count > 100) list = list.Take(100).ToList();
            ConfigStore.SaveInvitations(list);
            UpdateInvitesButton();
            var detail = string.IsNullOrWhiteSpace(invitation.Text) ? "" : ": " + invitation.Text;
            SetStatus(LocalizationService.T("Invitación de") + " " + invitation.Display + detail);
            if (ConfigStore.Config.NotifyInvitations)
                LinuxNotify.Invitation(LocalizationService.T("Invitación de") + " " + invitation.Display, string.IsNullOrWhiteSpace(detail)
                    ? "Quiere conectar con su equipo."
                    : invitation.Text);
        });
    }

    private void UpdateInvitesButton()
    {
        var count = ConfigStore.LoadInvitations().Count;
        _invitesButton.Content = count > 0 ? $"Invitaciones ({count})" : "Invitaciones";
    }

    private async Task InviteAsync(string? targetId = null)
    {
        var dialog = new InviteDialog(targetId);
        if (await dialog.ShowDialog<bool>(this) != true) return;
        if (_relay is null) return;
        var cfg = ConfigStore.Config;
        SetStatus("Enviando invitación…");
        try
        {
            var sent = await _relay.SendInvitationAsync(cfg.Id, dialog.TargetId, cfg.Alias,
                dialog.Message, CancellationToken.None);
            SetStatus(sent
                ? LocalizationService.T("Invitación enviada a") + " " + FormatId(dialog.TargetId) + "."
                : "No se pudo enviar la invitación: el equipo no está conectado a ningún relay.");
        }
        catch (Exception ex)
        {
            SetStatus("No se pudo enviar la invitación: " + ex.Message);
        }
    }

    // ---------- Ratón / teclado ----------

    private void OnQualityChanged()
    {
        if (_loadingQuality) return;
        var (quality, fps, adaptive, name) = _qualityBox.SelectedIndex switch
        {
            0 => (40, 20, false, "rápida"),
            2 => (80, 10, false, "fiel"),
            3 => (90, 6, false, "detalles"),
            4 => (70, 15, true, "adaptativa"),
            _ => (60, 15, false, "equilibrada")
        };
        ConfigStore.Config.JpegQuality = quality;
        ConfigStore.Config.Fps = fps;
        ConfigStore.Config.AdaptiveQuality = adaptive;
        ConfigStore.Config.Quality = _qualityBox.SelectedIndex switch
        {
            0 => "fast",
            2 => "best",
            3 => "lossless",
            4 => "adaptive",
            _ => "balanced"
        };
        ConfigStore.Save();
        _adaptiveLastChange = Environment.TickCount64;
        if (_guest is not null) _ = _guest.SetQuality(quality, fps);
        SetStatus($"Calidad: {name} ({quality} %, {fps} fps).");
    }

    private void ApplyAdaptiveQuality(long now)
    {
        if (!ConfigStore.Config.AdaptiveQuality || _frameWidth == 0) return;
        if (now - _adaptiveLastChange < 4000) return;
        if (_fps <= 0 || _guest is null) return;

        var quality = ConfigStore.Config.JpegQuality;
        var fps = ConfigStore.Config.Fps;
        var newQuality = quality;
        var newFps = fps;
        if (_fps < fps * 0.8)
        {
            if (quality > 35) newQuality = Math.Max(35, quality - 6);
            else if (fps > 8) newFps = Math.Max(8, fps - 2);
        }
        else if (_fps >= fps * 0.95 && quality < 75)
        {
            newQuality = Math.Min(75, quality + 3);
        }

        if (newQuality == quality && newFps == fps) return;
        _adaptiveLastChange = now;
        ConfigStore.Config.JpegQuality = newQuality;
        ConfigStore.Config.Fps = newFps;
        _ = _guest.SetQuality(newQuality, newFps);
        Log.Write($"Linux calidad adaptativa: {_fps} fps → {newQuality} %, {newFps} fps.");
    }

    private void OpenActions()
    {
        if (_guest is null)
        {
            SetStatus("Conéctese primero para usar Acciones.");
            return;
        }
        var actions = new List<(string Title, Action Action)>
        {
            ("Recibir archivos arrastrados (ventana XDND)", OpenXdndDropWindow),
            ("Descargar archivo del host…", () => _ = DownloadFromHostAsync()),
            ("Enviar archivos del portapapeles", () => _ = SendClipboardFilesAsync()),
            ("Pegar imagen del portapapeles", () => _ = PasteClipboardImageAsync()),
            ("Remote Shell", OpenShell),
            ("Configurar túnel TCP", OpenTunnel),
            (_socks is null ? "Activar proxy SOCKS5 (VPN de aplicaciones)" : "Desactivar proxy SOCKS5",
                () => _ = ToggleSocksAsync()),
            ("Activar sonido remoto", () => _soundCheck.IsChecked = true),
            ("Silenciar sonido remoto", () => _soundCheck.IsChecked = false),
            ("Activar micrófono", () => _micCheck.IsChecked = true),
            ("Desactivar micrófono", () => _micCheck.IsChecked = false),
            ("Bloquear dispositivo", () => _ = _guest.SendSystemAction("lock")),
            ("Cerrar la sesión del usuario", () => _ = ConfirmActionAsync("logoff", "¿Cerrar la sesión del usuario remoto?")),
            ("Reiniciar ordenador", () => _ = ConfirmActionAsync("restart", "¿Reiniciar el equipo remoto?")),
            ("Cambiar de usuario", () => _ = ConfirmActionAsync("switch_user", "¿Cambiar de usuario en el equipo remoto?")),
            ("Solicitar derechos ampliados", () => _ = _guest.SendSystemAction("elevate")),
            ("Ctrl + Alt + Del", () => _ = _guest.SendSystemAction("sas")),
            ("Activar modo privacidad", () => _ = _guest.SendPrivacy(true)),
            ("Desactivar modo privacidad", () => _ = _guest.SendPrivacy(false))
        };
        var dialog = new ActionsDialog(actions);
        _ = dialog.ShowDialog(this);
    }

    private async Task DownloadFromHostAsync()
    {
        if (_guest is null) return;
        var dialog = new PromptDialog("Descargar archivo", "Ruta completa del archivo en el equipo remoto:");
        var path = await dialog.ShowDialog<string?>(this);
        if (string.IsNullOrWhiteSpace(path)) return;
        await _guest.SendFileRequest(path.Trim());
        SetStatus("Solicitando archivo al host.");
    }

    private async Task ConfirmActionAsync(string action, string question)
    {
        if (_guest is null) return;
        var dialog = new ConfirmDialog("MiDesk", question);
        if (await dialog.ShowDialog<bool>(this)) await _guest.SendSystemAction(action);
    }

    private void OpenShell()
    {
        if (_guest is null) return;
        var window = new LinuxShellWindow(_guest);
        _shellWindow = window;
        window.Closed += (_, _) =>
        {
            if (ReferenceEquals(_shellWindow, window)) _shellWindow = null;
        };
        _ = window.ShowDialog(this);
    }

    private void OpenTunnel()
    {
        if (_guest is null) return;
        var window = new LinuxTunnelWindow(_guest);
        _tunnelWindow = window;
        window.Closed += (_, _) =>
        {
            if (ReferenceEquals(_tunnelWindow, window)) _tunnelWindow = null;
        };
        _ = window.ShowDialog(this);
    }

    private async Task ToggleSocksAsync()
    {
        if (_guest is null) return;
        if (_socks is not null)
        {
            _socks.Status -= OnSocksStatus;
            await _socks.DisposeAsync();
            _socks = null;
            SetStatus("Proxy SOCKS5 detenido.");
            return;
        }

        var proxy = new SocksProxy(_guest, ConfigStore.Config.SocksPort);
        proxy.Status += OnSocksStatus;
        try
        {
            proxy.Start();
        }
        catch (Exception ex)
        {
            proxy.Status -= OnSocksStatus;
            await proxy.DisposeAsync();
            SetStatus("No se pudo abrir el proxy SOCKS5: " + ex.Message);
            return;
        }
        _socks = proxy;
        AddChat($"[Proxy SOCKS5 activo en 127.0.0.1:{proxy.BoundPort}]");
    }

    private async Task HandlePasteKeyAsync()
    {
        var bitmap = await GetClipboardBitmapAsync();
        if (bitmap is not null)
        {
            using (bitmap)
            {
                try
                {
                    var dir = Path.Combine(Path.GetTempPath(), "MiDesk");
                    Directory.CreateDirectory(dir);
                    var path = Path.Combine(dir, $"portapapeles_{DateTime.Now:yyyyMMdd_HHmmss}.png");
                    bitmap.Save(path);
                    QueueSendFiles(new[] { path });
                    AddChat("[Imagen del portapapeles enviada]");
                }
                catch (Exception ex)
                {
                    SetStatus("No se pudo enviar la imagen: " + ex.Message);
                }
            }
            return;
        }

        var guest = _guest;
        if (guest is null) return;
        await guest.SendKey(0x11, true);
        await guest.SendKey(0x56, true);
        await guest.SendKey(0x56, false);
        await guest.SendKey(0x11, false);
    }

    private void OpenXdndDropWindow()
    {
        if (_guest is null)
        {
            SetStatus("Conéctese primero para recibir archivos.");
            return;
        }
        if (_xdndProcess is { HasExited: false })
        {
            SetStatus("La ventana para soltar archivos ya está abierta.");
            return;
        }
        var script = Path.Combine(AppContext.BaseDirectory, "xdnd_drop.py");
        if (!File.Exists(script))
        {
            SetStatus("No se encontró xdnd_drop.py.");
            return;
        }
        try
        {
            var psi = new ProcessStartInfo("python3")
            {
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            };
            psi.ArgumentList.Add(script);
            if (!string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("DISPLAY")))
                psi.Environment["GDK_BACKEND"] = "x11";
            var process = new Process { StartInfo = psi, EnableRaisingEvents = true };
            process.OutputDataReceived += (_, e) =>
            {
                if (string.IsNullOrWhiteSpace(e.Data)) return;
                List<string>? paths = null;
                try { paths = JsonSerializer.Deserialize<List<string>>(e.Data); }
                catch (Exception ex) { Log.Write("XDND salida: " + ex.Message); }
                if (paths is not { Count: > 0 }) return;
                Dispatcher.UIThread.Post(() =>
                {
                    if (_guest is null) return;
                    QueueSendFiles(paths);
                    SetStatus($"Recibidos {paths.Count} archivo(s) para enviar.");
                });
            };
            process.ErrorDataReceived += (_, e) =>
            {
                if (!string.IsNullOrWhiteSpace(e.Data)) Log.Write("XDND: " + e.Data);
            };
            process.Exited += (_, _) => Dispatcher.UIThread.Post(() =>
            {
                if (ReferenceEquals(_xdndProcess, process))
                {
                    _xdndProcess = null;
                    SetStatus("Ventana para soltar archivos cerrada.");
                }
            });
            process.Start();
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();
            _xdndProcess = process;
            SetStatus("Arrastre archivos a la ventana «MiDesk - Soltar archivos aquí».");
        }
        catch (Exception ex)
        {
            SetStatus("No se pudo abrir la ventana XDND: " + ex.Message);
        }
    }

    private void CloseSessionTools()
    {
        var xdnd = _xdndProcess;
        _xdndProcess = null;
        if (xdnd is not null)
        {
            try { if (!xdnd.HasExited) xdnd.Kill(true); } catch { }
            try { xdnd.Dispose(); } catch { }
        }
        var socks = _socks;
        _socks = null;
        if (socks is not null)
        {
            socks.Status -= OnSocksStatus;
            _ = socks.DisposeAsync().AsTask();
        }
        var shell = _shellWindow;
        _shellWindow = null;
        if (shell is not null) { try { shell.Close(); } catch { } }
        var tunnel = _tunnelWindow;
        _tunnelWindow = null;
        if (tunnel is not null) { try { tunnel.Close(); } catch { } }
    }

    private (double X, double Y)? MapPoint(Point p)
    {
        if (_bitmap is null) return null;
        var w = _image.Bounds.Width;
        var h = _image.Bounds.Height;
        if (w <= 0 || h <= 0) return null;
        var iw = _bitmap.PixelSize.Width;
        var ih = _bitmap.PixelSize.Height;
        if (iw <= 0 || ih <= 0) return null;

        var scale = Math.Min(w / iw, h / ih);
        var dw = iw * scale;
        var dh = ih * scale;
        var ox = (w - dw) / 2;
        var oy = (h - dh) / 2;
        var x = (p.X - ox) / dw;
        var y = (p.Y - oy) / dh;
        if (x < 0 || x > 1 || y < 0 || y > 1) return null;
        return (x, y);
    }

    private void OnPointerMoved(object? sender, PointerEventArgs e)
    {
        if (_guest is null) return;
        if (MapPoint(e.GetPosition(_image)) is not { } p) return;
        _lastPoint = p;
        _ = _guest.SendMove(p.X, p.Y);
    }

    private void OnPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        _image.Focus();
        if (_guest is null || MapPoint(e.GetPosition(_image)) is not { } p) return;
        _lastPoint = p;
        var props = e.GetCurrentPoint(_image).Properties;
        _ = _guest.SendMove(p.X, p.Y);
        if (props.IsLeftButtonPressed)
            _ = _guest.SendButton("left", true, p.X, p.Y);
        else if (props.IsRightButtonPressed)
            _ = _guest.SendButton("right", true, p.X, p.Y);
        else if (props.IsMiddleButtonPressed)
            _ = _guest.SendButton("middle", true, p.X, p.Y);
        e.Pointer.Capture(_image);
        e.Handled = true;
    }

    private void OnPointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (_guest is null) return;
        var p = MapPoint(e.GetPosition(_image)) ?? _lastPoint;
        if (p is null) return;
        var button = e.InitialPressMouseButton switch
        {
            MouseButton.Right => "right",
            MouseButton.Middle => "middle",
            _ => "left"
        };
        _ = _guest.SendButton(button, false, p.Value.X, p.Value.Y);
        e.Pointer.Capture(null);
        e.Handled = true;
    }

    private void OnPointerWheelChanged(object? sender, PointerWheelEventArgs e)
    {
        if (_guest is null) return;
        _ = _guest.SendWheel(e.Delta.Y >= 0 ? 120 : -120);
        e.Handled = true;
    }

    private void OnKeyDown(object? sender, KeyEventArgs e)
    {
        if (_guest is null || _remoteIdBox.IsFocused || _chatInput.IsFocused) return;
        if (e.KeyModifiers.HasFlag(KeyModifiers.Control) && e.Key == Key.V)
        {
            e.Handled = true;
            _ = HandlePasteKeyAsync();
            return;
        }
        var vk = VirtualKey(e.Key);
        if (vk == 0) return;
        _ = _guest.SendKey(vk, true);
        e.Handled = true;
    }

    private void OnKeyUp(object? sender, KeyEventArgs e)
    {
        if (_guest is null || _remoteIdBox.IsFocused || _chatInput.IsFocused) return;
        var vk = VirtualKey(e.Key);
        if (vk == 0) return;
        _ = _guest.SendKey(vk, false);
        e.Handled = true;
    }

    private static int VirtualKey(Key key)
    {
        if (key >= Key.A && key <= Key.Z) return 0x41 + ((int)key - (int)Key.A);
        if (key >= Key.D0 && key <= Key.D9) return 0x30 + ((int)key - (int)Key.D0);
        if (key >= Key.NumPad0 && key <= Key.NumPad9) return 0x60 + ((int)key - (int)Key.NumPad0);
        if (key >= Key.F1 && key <= Key.F12) return 0x70 + ((int)key - (int)Key.F1);
        return key switch
        {
            Key.Back => 0x08,
            Key.Tab => 0x09,
            Key.Enter => 0x0D,
            Key.Escape => 0x1B,
            Key.Space => 0x20,
            Key.PageUp => 0x21,
            Key.PageDown => 0x22,
            Key.End => 0x23,
            Key.Home => 0x24,
            Key.Left => 0x25,
            Key.Up => 0x26,
            Key.Right => 0x27,
            Key.Down => 0x28,
            Key.Insert => 0x2D,
            Key.Delete => 0x2E,
            Key.CapsLock => 0x14,
            Key.PrintScreen => 0x2C,
            Key.Apps => 0x5D,
            Key.OemSemicolon => 0xBA,
            Key.OemPlus => 0xBB,
            Key.OemComma => 0xBC,
            Key.OemMinus => 0xBD,
            Key.OemPeriod => 0xBE,
            Key.OemQuestion => 0xBF,
            Key.OemTilde => 0xC0,
            Key.OemOpenBrackets => 0xDB,
            Key.OemPipe => 0xDC,
            Key.OemCloseBrackets => 0xDD,
            Key.OemQuotes => 0xDE,
            Key.Multiply => 0x6A,
            Key.Add => 0x6B,
            Key.Subtract => 0x6D,
            Key.Decimal => 0x6E,
            Key.Divide => 0x6F,
            Key.LeftShift => 0xA0,
            Key.RightShift => 0xA1,
            Key.LeftCtrl => 0xA2,
            Key.RightCtrl => 0xA3,
            Key.LeftAlt => 0xA4,
            Key.RightAlt => 0xA5,
            Key.LWin => 0x5B,
            Key.RWin => 0x5C,
            _ => 0
        };
    }
}
