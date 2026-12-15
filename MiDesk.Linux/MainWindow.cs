using System.Net;
using System.Net.Sockets;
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

    private RelayPool? _relay;
    private LinuxHost? _host;
    private RemoteGuest? _guest;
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

    public MainWindow()
    {
        ConfigStore.Load();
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
            Text = "Mi ID: " + FormatId(_ownId),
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
        _soundCheck = new CheckBox { Content = "Sonido remoto", Margin = new Thickness(0, 0, 12, 0) };
        _soundCheck.IsCheckedChanged += (_, _) => UpdateAudio();
        _micCheck = new CheckBox { Content = "Micrófono", Margin = new Thickness(0, 0, 12, 0) };
        _micCheck.IsCheckedChanged += (_, _) => UpdateMicrophone();
        tools.Children.Add(_soundCheck);
        tools.Children.Add(_micCheck);
        tools.Children.Add(ToolButton("Chat", () => _chatPanel!.IsVisible = !_chatPanel.IsVisible, 0));
        tools.Children.Add(ToolButton("Archivo", () => _ = SendFileAsync(), 8));
        tools.Children.Add(ToolButton("Portapapeles", () => _ = SendClipboardAsync(), 8));
        tools.Children.Add(ToolButton("Noticias", () => _ = OpenNewsAsync(), 8));
        _invitesButton = ToolButton("Invitaciones", () => _ = OpenInvitationsAsync(), 8);
        tools.Children.Add(_invitesButton);
        tools.Children.Add(ToolButton("Invitar", () => _ = InviteAsync(), 8));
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
        _hint = new TextBlock
        {
            Text = "Introduzca el ID del equipo remoto y pulse Conectar",
            Foreground = new SolidColorBrush(Color.FromRgb(0x9A, 0x9A, 0xA8)),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            TextAlignment = TextAlignment.Center
        };
        var view = new Grid();
        view.Children.Add(_image);
        view.Children.Add(_hint);
        var frame = new Border { Background = Brushes.Black, Child = view };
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
        var sendChat = new Button { Content = "Enviar", Margin = new Thickness(6, 0, 0, 0) };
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
            Margin = new Thickness(10, 8, 10, 4)
        };
        Grid.SetRow(chatTitle, 0);
        chatGrid.Children.Add(chatTitle);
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
            if (_guest is not null) UpdateStatus();
        };
        _timer.Start();

        _clipTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(900) };
        _clipTimer.Tick += async (_, _) => await PollClipboardAsync();
        _clipTimer.Start();

        _host = new LinuxHost(cfg)
        {
            IncomingConsent = OnHostIncomingConsent
        };
        _host.ChatReceived += text => Dispatcher.UIThread.Post(() => AddChat("Remoto: " + text));
        _host.IncomingSessionChanged += () => Dispatcher.UIThread.Post(UpdateStatus);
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

        _ = StartHostAsync();
        _ = RefreshNewsAsync();
        UpdateInvitesButton();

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

        Closing += (_, _) => CleanupOnClose();
    }

    private static Button ToolButton(string text, Action action, double leftMargin)
    {
        var button = new Button { Content = text, Margin = new Thickness(leftMargin, 0, 0, 0) };
        button.Click += (_, _) => action();
        return button;
    }

    public static string FormatId(string id)
    {
        if (string.IsNullOrEmpty(id)) return "";
        var parts = new List<string>();
        for (var i = id.Length; i > 0; i -= 3)
            parts.Insert(0, id[Math.Max(0, i - 3)..Math.Min(i, id.Length)]);
        return string.Join(" ", parts);
    }

    private void SetStatus(string text) => Dispatcher.UIThread.Post(() => _statusText.Text = text);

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

    private Task<bool> OnHostIncomingConsent(string id, string alias, string address)
    {
        var message = "Solicitud de conexión entrante\n\n" +
                      (string.IsNullOrWhiteSpace(alias) ? "Equipo " + FormatId(id) : alias) +
                      " (ID " + FormatId(id) + ") quiere conectarse.\n\nDesde: " + address +
                      "\n\n¿Aceptar la conexión?";
        return RunOnUiAsync(async () =>
        {
            if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
            Activate();
            var dialog = new ConfirmDialog("Solicitud de conexión", message);
            return await dialog.ShowDialog<bool>(this);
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
            _statusText.Text = $"Conectado a {_hostLabel} · {_fps} fps{size}{route}";
            return;
        }
        var incoming = _host?.IncomingState ?? (0, "", "");
        if (incoming.Count > 0)
        {
            var who = string.IsNullOrWhiteSpace(incoming.Alias)
                ? FormatId(incoming.Id)
                : incoming.Alias + " (" + FormatId(incoming.Id) + ")";
            var extra = incoming.Count > 1 ? $" +{incoming.Count - 1}" : "";
            _statusText.Text = $"Sesión entrante activa de {who}{extra} · " +
                               $"Host Linux escuchando en {ConfigStore.Config.ListenPort} · Mi ID: {FormatId(_ownId)}";
            return;
        }
        var host = _hostStarted ? "Host Linux escuchando en " + ConfigStore.Config.ListenPort + " · " : "";
        _statusText.Text = "Desconectado · " + host + "Mi ID: " + FormatId(_ownId);
    }

    private async Task ConnectAsync()
    {
        if (_connecting) return;
        if (_guest is not null)
        {
            await DisconnectAsync();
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
        SetStatus("Conectando con " + FormatId(id) + "…");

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
            _guest.FrameData += OnFrameData;
            _guest.Disconnected += OnGuestDisconnected;
            _guest.ChatReceived += OnChatReceived;
            _guest.ClipboardReceived += OnClipboardReceived;
            _guest.FileReceived += path => SetStatus("Archivo recibido: " + path);
            _guest.AudioFormatReceived += OnAudioFormat;
            _guest.AudioBlockReceived += OnAudioBlock;
            _guest.MonitorsReceived += () => Dispatcher.UIThread.Post(UpdateStatus);
            _hostLabel = string.IsNullOrWhiteSpace(guest.HostName) ? FormatId(guest.HostId) : guest.HostName;
            _chatStack.Children.Clear();
            foreach (var item in ConfigStore.LoadChatHistory()
                         .Where(x => x.PeerId == guest.HostId)
                         .TakeLast(200))
            {
                var prefix = item.Direction == "out" ? "Yo: " : _hostLabel + ": ";
                AddChat(prefix + item.Text);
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
            _connecting = false;
            UpdateStatus();
            _image.Focus();
            UpdateAudio();
            UpdateMicrophone();
        }
        catch (Exception ex)
        {
            _connecting = false;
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
        if (ConfigStore.Config.AllowDirect && _relay is not null)
        {
            P2pCandidate? candidate = null;
            try { candidate = await _relay.GetCandidateAsync(id, ct); }
            catch (Exception ex) { Log.Write("P2P Linux candidato: " + ex.Message); }

            if (candidate is not null)
            {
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
            guest.FrameData -= OnFrameData;
            guest.Disconnected -= OnGuestDisconnected;
            guest.ChatReceived -= OnChatReceived;
            guest.ClipboardReceived -= OnClipboardReceived;
            guest.AudioFormatReceived -= OnAudioFormat;
            guest.AudioBlockReceived -= OnAudioBlock;
            try { await guest.DisposeAsync(); } catch { }
        }
        CleanupUi();
        SetStatus("Desconectado");
    }

    private void OnGuestDisconnected()
    {
        Dispatcher.UIThread.Post(() =>
        {
            if (_guest is null) return;
            _guest = null;
            StopAudio();
            StopMicrophone();
            CleanupUi();
            SetStatus("Conexión finalizada");
        });
    }

    private void CleanupUi()
    {
        _connecting = false;
        _connectButton.Content = "Conectar";
        _connectButton.IsEnabled = true;
        _hint.IsVisible = true;
        _image.Source = null;
        _chatStack.Children.Clear();
        _bitmap?.Dispose();
        _bitmap = null;
        _frameWidth = 0;
        _frameHeight = 0;
        _frames = 0;
        _fps = 0;
        _hostLabel = "";
        Title = "MiDesk Linux";
        UpdateStatus();
    }

    private void CleanupOnClose()
    {
        _timer.Stop();
        _clipTimer.Stop();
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
        _bitmap?.Dispose();
        _bitmap = null;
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

        var width = info.Width > 0 ? info.Width : bitmap.PixelSize.Width;
        var height = info.Height > 0 ? info.Height : bitmap.PixelSize.Height;
        Dispatcher.UIThread.Post(() =>
        {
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
        if (_soundCheck.IsChecked != true) return;
        Dispatcher.UIThread.Post(() =>
        {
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

    private void AddChat(string text)
    {
        _chatStack.Children.Add(new TextBlock
        {
            Text = text,
            TextWrapping = TextWrapping.Wrap
        });
        _chatScroll.ScrollToEnd();
    }

    private void OnChatReceived(string text)
    {
        var guest = _guest;
        if (guest is not null) ConfigStore.AddChatMessage(guest.HostId, "in", text);
        Dispatcher.UIThread.Post(() => AddChat("Remoto: " + text));
    }

    private async Task SendChatAsync()
    {
        if (_guest is null) return;
        var text = (_chatInput.Text ?? "").Trim();
        if (text.Length == 0) return;
        _chatInput.Text = "";
        ConfigStore.AddChatMessage(_guest.HostId, "out", text);
        AddChat("Yo: " + text);
        await _guest.SendChat(text);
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
                Title = "Enviar archivo al equipo remoto",
                AllowMultiple = false
            });
            var path = files.Count > 0 ? files[0].TryGetLocalPath() : null;
            if (string.IsNullOrWhiteSpace(path)) return;
            SetStatus("Enviando archivo: " + Path.GetFileName(path));
            await _guest.SendFile(path);
            SetStatus("Archivo enviado: " + Path.GetFileName(path));
        }
        catch (Exception ex)
        {
            SetStatus("No se pudo enviar el archivo: " + ex.Message);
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
            SetStatus("Invitación de " + invitation.Display + (string.IsNullOrWhiteSpace(invitation.Text)
                ? "" : ": " + invitation.Text));
        });
    }

    private void UpdateInvitesButton()
    {
        var count = ConfigStore.LoadInvitations().Count;
        _invitesButton.Content = count > 0 ? $"Invitaciones ({count})" : "Invitaciones";
    }

    private async Task InviteAsync()
    {
        var dialog = new InviteDialog();
        if (await dialog.ShowDialog<bool>(this) != true) return;
        if (_relay is null) return;
        var cfg = ConfigStore.Config;
        SetStatus("Enviando invitación…");
        try
        {
            var sent = await _relay.SendInvitationAsync(cfg.Id, dialog.TargetId, cfg.Alias,
                dialog.Message, CancellationToken.None);
            SetStatus(sent
                ? "Invitación enviada a " + FormatId(dialog.TargetId) + "."
                : "No se pudo enviar la invitación: el equipo no está conectado a ningún relay.");
        }
        catch (Exception ex)
        {
            SetStatus("No se pudo enviar la invitación: " + ex.Message);
        }
    }

    // ---------- Ratón / teclado ----------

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
