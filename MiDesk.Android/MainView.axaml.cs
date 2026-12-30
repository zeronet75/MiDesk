using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using MiDesk.Services;

namespace MiDesk.Droid;

public partial class MainView : UserControl
{
    private RelayPool? _relay;
    private AndroidHost? _host;
    private DiscoveryService? _discovery;
    private global::Android.Net.Wifi.WifiManager.MulticastLock? _multicastLock;
    private AndroidIncomingRequest? _incoming;
    private RemoteGuest? _guest;
    private bool _connecting;
    private DispatcherTimer? _accessTimer;
    private DispatcherTimer? _incomingTimer;
    private TaskCompletionSource<string?>? _passwordTcs;
    private readonly List<(string Key, Avalonia.Controls.CheckBox Box)> _incomingChecks = new();

    // Vista: imagen centrada con zoom y desplazamiento.
    private Size _viewSize;
    private Size _frameSize;
    private double _zoom = 1;
    private double _panX;
    private double _panY;

    // Gestos.
    private readonly Dictionary<int, Point> _pointers = new();
    private double _pinchDistance = -1;
    private Point _pinchCenter;
    private bool _pressed;
    private bool _trackpad = true;
    private bool _moved;
    private Point _pressPoint;
    private Point _lastTouch;
    private DateTime _pressTime;
    private double _cursorX = 0.5;
    private double _cursorY = 0.5;

    public MainView()
    {
        InitializeComponent();
        ConfigStore.Load();
        LocalizationService.Initialize(ConfigStore.Config.Language);
        Loaded += (_, _) => AvaloniaLocalization.Apply(this);
        var cfg = ConfigStore.Config;
        _trackpad = cfg.TrackpadMode;
        // El XAML trae «Modo: Trackpad» fijo: hay que reflejar la preferencia guardada.
        ModeBtn.Content = _trackpad ? LocalizationService.T("Modo: Trackpad") : LocalizationService.T("Modo: Toque");
        _host = new AndroidHost(cfg);
        _host.Incoming += OnIncoming;
        _host.ChatReceived += text =>
        {
            if (ConfigStore.Config.NotifyChat) AndroidAlerts.Chat();
            Dispatcher.UIThread.Post(() => AddChat(LocalizationService.Format("Remoto: {0}", text)));
        };
        _relay = new RelayPool(cfg, (stream, label) => _host.HandleStreamAsync(stream, label));
        _relay.Start();
        // Red local: escucha directa y descubrimiento, para no ir siempre por el relay.
        _host.StartLan();
        StartLanDiscovery(cfg);
        if (string.IsNullOrEmpty(cfg.DownloadDirectory))
        {
            var ext = global::Android.App.Application.Context.GetExternalFilesDir(null)?.AbsolutePath;
            if (ext is not null)
            {
                cfg.DownloadDirectory = Path.Combine(ext, "MiDesk");
                ConfigStore.Save();
            }
        }
        RelayBox.Text = cfg.RelayHost.Length > 0 ? $"{cfg.RelayHost}:{cfg.RelayPort}" : "";
        LanguageBtn.Content = LocalizationService.T("Idioma") + ": " + (cfg.Language == "en" ? "EN" : "ES");
        LanguageBtn.Click += (_, _) =>
        {
            // Se guarda el idioma y se aplica en caliente a la pantalla ya cargada.
            cfg.Language = cfg.Language == "en" ? "es" : "en";
            ConfigStore.Save();
            ApplyLanguage();
        };
        RefreshRecents();
        ShareBtn.Click += (_, _) => MainActivity.Current?.RequestScreenShare();
        StopShareBtn.Click += (_, _) => MainActivity.Current?.StopScreenShare();
        AccessibilityBtn.Click += (_, _) => MainActivity.Current?.OpenAccessibilitySettings();
        WallpaperBtn.Click += (_, _) => MainActivity.Current?.OpenWallpaperAccessSettings();
        // MIUI desengancha el servicio de accesibilidad tras actualizar la app:
        // el botón refleja su estado real y se refresca solo.
        var accessTimer = _accessTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        accessTimer.Tick += (_, _) =>
        {
            var enabled = MainActivity.Current?.IsAccessibilityServiceEnabled() ?? false;
            AccessibilityBtn.Content = enabled ? LocalizationService.T("Control permitido ✓") : LocalizationService.T("Permitir control");
            // Igual con el permiso del fondo: el botón dice si ya se puede leer.
            // IsExternalStorageManager existe desde Android 11 (API 30); en versiones
            // anteriores el botón no tiene sentido y ni se muestra.
            var canUseWallpaper = OperatingSystem.IsAndroidVersionAtLeast(30);
            var wallpaper = canUseWallpaper && global::Android.OS.Environment.IsExternalStorageManager;
            WallpaperBtn.IsVisible = canUseWallpaper;
            WallpaperBtn.Content = wallpaper ? LocalizationService.T("Fondo activado ✓") : LocalizationService.T("Usar el fondo");
        };
        accessTimer.Start();
        IncomingAccept.Click += (_, _) => ResolveIncoming(true);
        IncomingDeny.Click += (_, _) => ResolveIncoming(false);

        ConnectBtn.Click += async (_, _) => await ConnectAsync();
        FloatDisconnect.Click += async (_, _) => await DisconnectAsync();
        ModeBtn.Click += (_, _) =>
        {
            _trackpad = !_trackpad;
            // Se recuerda entre sesiones: antes volvía al modo por defecto al abrir la app.
            cfg.TrackpadMode = _trackpad;
            ConfigStore.Save();
            ModeBtn.Content = _trackpad ? LocalizationService.T("Modo: Trackpad") : LocalizationService.T("Modo: Toque");
        };
        PasswordOk.Click += (_, _) =>
        {
            PasswordPanel.IsVisible = false;
            _passwordTcs?.TrySetResult(PasswordBox.Text);
        };
        PasswordCancel.Click += (_, _) =>
        {
            PasswordPanel.IsVisible = false;
            _passwordTcs?.TrySetResult(null);
        };
        ScreenArea.SizeChanged += (_, e) =>
        {
            _viewSize = e.NewSize;
            ApplyLayout();
        };
        ScreenArea.PointerPressed += OnPointerPressed;
        ScreenArea.PointerMoved += OnPointerMoved;
        ScreenArea.PointerReleased += OnPointerReleased;
        ScreenArea.PointerCaptureLost += OnPointerCaptureLost;
        ScreenArea.PointerWheelChanged += OnWheel;
        KeyboardBtn.Click += (_, _) =>
        {
            KeySink.IsVisible = true;
            KeySink.Focus();
        };
        KeySink.TextChanged += OnSinkText;
        KeySink.KeyDown += OnSinkKey;
        ChatBtn.Click += (_, _) => ChatPanel.IsVisible = !ChatPanel.IsVisible;
        ChatBtnHost.Click += (_, _) => ChatPanel.IsVisible = !ChatPanel.IsVisible;
        ClearChatBtn.Click += (_, _) => ChatStack.Children.Clear();
        SendChatBtn.Click += async (_, _) =>
        {
            var text = ChatBox.Text?.Trim();
            if (string.IsNullOrEmpty(text)) return;
            ChatBox.Text = "";
            if (_guest is not null)
            {
                await _guest.SendChat(text);
                AddChat(LocalizationService.T("Yo: ") + text);
            }
            else if (_host?.SendChatAsync is { } sendHost)
            {
                await sendHost(text);
                AddChat(LocalizationService.T("Yo: ") + text);
            }
        };
        PasteBtn.Click += async (_, _) =>
        {
            if (_guest is null) return;
            if (TopLevel.GetTopLevel(this)?.Clipboard is not { } clipboard) return;
            var text = await Avalonia.Input.Platform.ClipboardExtensions.TryGetTextAsync(clipboard);
            if (!string.IsNullOrEmpty(text)) await _guest.SendClipboard(text);
        };
        FileBtn.Click += async (_, _) =>
        {
            if (_guest is null) return;
            if (TopLevel.GetTopLevel(this) is not { } top) return;
            var files = await top.StorageProvider.OpenFilePickerAsync(
                new Avalonia.Platform.Storage.FilePickerOpenOptions { AllowMultiple = false });
            if (files.Count == 0) return;
            // En Android el selector devuelve URIs content:// sin ruta de disco: se copia a caché.
            var path = files[0].TryGetLocalPath();
            string? temp = null;
            try
            {
                if (path is null)
                {
                    temp = Path.Combine(Path.GetTempPath(), files[0].Name);
                    await using (var source = await files[0].OpenReadAsync())
                    await using (var target = File.Create(temp))
                        await source.CopyToAsync(target);
                    path = temp;
                }
                await _guest.SendFile(path);
                AddChat(LocalizationService.Format("Enviado: {0}", Path.GetFileName(path)));
            }
            catch (Exception ex)
            {
                AddChat(LocalizationService.Format("Error al enviar: {0}", ex.Message));
            }
            finally
            {
                if (temp is not null) { try { File.Delete(temp); } catch { } }
            }
        };
    }

    /// <summary>
    /// Descubrimiento en LAN: responde a «MIDESK_WHO» para que el PC encuentre el móvil
    /// por su ID sin pasar por el relay. El candado de multidifusión es necesario en
    /// Wi-Fi para que el sistema entregue los paquetes de difusión.
    /// </summary>
    private void StartLanDiscovery(AppConfig cfg)
    {
        try
        {
            var wifi = (global::Android.Net.Wifi.WifiManager?)global::Android.App.Application.Context
                .GetSystemService(global::Android.Content.Context.WifiService);
            if (wifi is not null)
            {
                _multicastLock = wifi.CreateMulticastLock("midesk-discovery");
                _multicastLock?.SetReferenceCounted(false);
                _multicastLock?.Acquire();
            }
        }
        catch (Exception ex)
        {
            Log.Write("Descubrimiento Android: " + ex.Message);
        }
        _discovery = new DiscoveryService(cfg);
        _discovery.Start();
    }

    /// <summary>Al desprenderse la vista (se cierra la activity) no se deja nada vivo.</summary>
    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        _accessTimer?.Stop();
        _accessTimer = null;
        _host?.StopLan();
        if (_discovery is not null)
        {
            var discovery = _discovery;
            _discovery = null;
            _ = discovery.DisposeAsync().AsTask();
        }
        try { _multicastLock?.Release(); } catch { }
        _multicastLock = null;
        if (_relay is not null)
        {
            var relay = _relay;
            _relay = null;
            _ = DisposeRelayAsync(relay);
        }
        // Al cerrar la vista no queda viva ni una solicitud entrante ni la sesión saliente.
        ResolveIncoming(false);
        var guest = _guest;
        CleanupGuest();
        if (guest is not null) _ = DisposeGuestAsync(guest);
        base.OnDetachedFromVisualTree(e);
    }

    private static async Task DisposeRelayAsync(RelayPool relay)
    {
        try { await relay.DisposeAsync(); } catch { }
    }

    private static async Task DisposeGuestAsync(RemoteGuest guest)
    {
        try { await guest.DisposeAsync(); } catch { }
    }

    /// <summary>Aplica el idioma configurado a la pantalla ya cargada.</summary>
    private void ApplyLanguage()
    {
        var cfg = ConfigStore.Config;
        LocalizationService.SetLanguage(cfg.Language);
        AvaloniaLocalization.Apply(this);
        LanguageBtn.Content = LocalizationService.T("Idioma") + ": " + (cfg.Language == "en" ? "EN" : "ES");
        ModeBtn.Content = _trackpad
            ? LocalizationService.T("Modo: Trackpad")
            : LocalizationService.T("Modo: Toque");
        if (!_connecting)
            ConnectBtn.Content = LocalizationService.T(_guest is null ? "Conectar" : "Desconectar");
        if (_guest is null && _incoming is null)
            StatusText.Text = LocalizationService.T("Introduce el ID del equipo al que quieres conectarte.");
    }

    private void RefreshRecents()    {
        RecentsStack.Children.Clear();
        foreach (var recent in ConfigStore.LoadRecents().Take(8))
        {
            var button = new Avalonia.Controls.Button
            {
                Content = $"{recent.Display}   ·   {FormatId(recent.Id)}",
                FontSize = 12,
                HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Stretch,
                HorizontalContentAlignment = Avalonia.Layout.HorizontalAlignment.Left
            };
            var id = recent.Id;
            button.Click += async (_, _) =>
            {
                IdBox.Text = id;
                await ConnectAsync();
            };
            RecentsStack.Children.Add(button);
        }
    }

    private void OnIncoming(AndroidIncomingRequest request) => Dispatcher.UIThread.Post(() =>
    {
        // Una sola solicitud a la vez: si ya hay una pendiente, la nueva se rechaza
        // (antes se pisaba y la primera se quedaba esperando).
        if (_incoming is not null)
        {
            request.Decision.TrySetResult(false);
            return;
        }
        _incoming = request;
        AndroidAlerts.IncomingRequest();
        IncomingText.Text = LocalizationService.Format(
            "Solicitud de conexión entrante de {0} (ID {1}) desde {2}. ¿Aceptar?",
            request.RemoteAlias, request.RemoteId, request.Label);
        // Permisos por equipo (recordados) o los predeterminados, editables antes de aceptar.
        var initial = ConfigStore.LoadPermissionsFor(request.RemoteId) ?? ConfigStore.Config.DefaultPermissions;
        // Sin el servicio de accesibilidad no se puede inyectar ratón ni teclado:
        // se avisa y se retira ese permiso en vez de aceptar un control que no funcionará.
        var canControl = MainActivity.Current?.IsAccessibilityServiceEnabled() ?? false;
        IncomingWarning.Text = LocalizationService.T(
            "Este equipo no puede recibir ratón ni teclado: activa «Permitir control» (servicio de accesibilidad).");
        IncomingWarning.IsVisible = !canControl;
        IncomingPerms.Children.Clear();
        _incomingChecks.Clear();
        foreach (var (key, label) in Permissions.All)
        {
            var isControl = key == nameof(Permissions.Control);
            var box = new Avalonia.Controls.CheckBox
            {
                Content = LocalizationService.T(label),
                FontSize = 11,
                IsChecked = isControl && !canControl ? false : initial.Get(key),
                IsEnabled = !isControl || canControl
            };
            _incomingChecks.Add((key, box));
            IncomingPerms.Children.Add(box);
        }
        IncomingPanel.IsVisible = true;
        // El host deja de esperar a los 120 s: si nadie responde, el panel se cierra solo
        // en vez de quedarse bloqueando las siguientes solicitudes.
        _incomingTimer?.Stop();
        _incomingTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(120) };
        _incomingTimer.Tick += (_, _) =>
        {
            if (ReferenceEquals(_incoming, request)) ResolveIncoming(false);
        };
        _incomingTimer.Start();
    });

    private void ResolveIncoming(bool accept)
    {
        _incomingTimer?.Stop();
        _incomingTimer = null;
        IncomingPanel.IsVisible = false;
        var request = _incoming;
        if (accept && request is not null)
        {
            var perms = new Permissions();
            foreach (var (key, box) in _incomingChecks) perms.Set(key, box.IsChecked == true);
            request.Granted = perms;
            if (request.RemoteId.Length > 0) ConfigStore.SavePermissionsFor(request.RemoteId, perms);
        }
        IncomingPerms.Children.Clear();
        _incomingChecks.Clear();
        request?.Decision.TrySetResult(accept);
        _incoming = null;
    }

    private void AddChat(string text)
    {
        ChatStack.Children.Add(new TextBlock
        {
            Text = LocalizationService.T(text),
            FontSize = 12,
            TextWrapping = Avalonia.Media.TextWrapping.Wrap
        });
        while (ChatStack.Children.Count > 200) ChatStack.Children.RemoveAt(0);
    }

    private void OnChatReceived(string text)
    {
        if (ConfigStore.Config.NotifyChat) AndroidAlerts.Chat();
        Dispatcher.UIThread.Post(() => AddChat(LocalizationService.Format("Remoto: {0}", text)));
    }

    private void OnFileReceived(string path) =>
        Dispatcher.UIThread.Post(() => AddChat(LocalizationService.Format(
            "Archivo recibido: {0} ({1})", Path.GetFileName(path), path)));

    private void OnClipboardReceived(string text) => Dispatcher.UIThread.Post(async () =>
    {
        if (TopLevel.GetTopLevel(this)?.Clipboard is { } clipboard)
            await clipboard.SetTextAsync(text);
    });

    // ---------- Teclado ----------

    private const int VkShift = 0x10;

    private static (int Vk, bool Shift)? CharToKey(char c) => c switch
    {
        >= 'a' and <= 'z' => (0x41 + (c - 'a'), false),
        >= 'A' and <= 'Z' => (0x41 + (c - 'A'), true),
        >= '0' and <= '9' => (0x30 + (c - '0'), false),
        ' ' => (0x20, false),
        '\n' or '\r' => (0x0D, false),
        '\t' => (0x09, false),
        '.' => (0xBE, false), ',' => (0xBC, false), '-' => (0xBD, false), '=' => (0xBB, false),
        ';' => (0xBA, false), '\'' => (0xDE, false), '/' => (0xBF, false), '\\' => (0xDC, false),
        '[' => (0xDB, false), ']' => (0xDD, false), '`' => (0xC0, false),
        '!' => (0x31, true), '@' => (0x32, true), '#' => (0x33, true), '$' => (0x34, true),
        '%' => (0x35, true), '^' => (0x36, true), '&' => (0x37, true), '*' => (0x38, true),
        '(' => (0x39, true), ')' => (0x30, true), '_' => (0xBD, true), '+' => (0xBB, true),
        ':' => (0xBA, true), '"' => (0xDE, true), '?' => (0xBF, true), '<' => (0xBC, true),
        '>' => (0xBE, true), '|' => (0xDC, true), '{' => (0xDB, true), '}' => (0xDD, true),
        '~' => (0xC0, true),
        _ => null
    };

    private async void OnSinkText(object? sender, TextChangedEventArgs e)
    {
        var text = KeySink.Text ?? "";
        if (text.Length == 0 || _guest is null) return;
        KeySink.Text = "";
        foreach (var c in text)
        {
            if (CharToKey(c) is not { } mapped) continue;
            var (vk, shift) = mapped;
            if (shift) await _guest.SendKey(VkShift, true);
            await _guest.SendKey(vk, true);
            await _guest.SendKey(vk, false);
            if (shift) await _guest.SendKey(VkShift, false);
        }
    }

    private async void OnSinkKey(object? sender, KeyEventArgs e)
    {
        if (_guest is null) return;
        int vk = e.Key switch
        {
            Key.Enter => 0x0D,
            Key.Back => 0x08,
            Key.Tab => 0x09,
            Key.Escape => 0x1B,
            Key.Delete => 0x2E,
            Key.Up => 0x26,
            Key.Down => 0x28,
            Key.Left => 0x25,
            Key.Right => 0x27,
            Key.Home => 0x24,
            Key.End => 0x23,
            Key.PageUp => 0x21,
            Key.PageDown => 0x22,
            >= Key.F1 and <= Key.F12 => 0x70 + (e.Key - Key.F1),
            _ => 0
        };
        if (vk == 0) return;
        e.Handled = true;
        await _guest.SendKey(vk, true);
        await _guest.SendKey(vk, false);
    }

    private static string FormatId(string id)
    {
        if (string.IsNullOrEmpty(id)) return "";
        var parts = new List<string>();
        for (var i = id.Length; i > 0; i -= 3)
            parts.Insert(0, id.Substring(Math.Max(0, i - 3), Math.Min(3, i)));
        return string.Join(" ", parts);
    }

    // ---------- Conexión ----------

    private async Task ConnectAsync()
    {
        if (_connecting) return;
        if (_guest is not null)
        {
            await DisconnectAsync();
            return;
        }
        if (_host?.SendChatAsync is not null)
        {
            StatusText.Text = LocalizationService.T("Ya hay una sesión remota en curso. Ciérrala antes de iniciar otra.");
            return;
        }

        var id = IdentityService.NormalizeId(IdBox.Text ?? "");
        if (!IdentityService.IsValidId(id))
        {
            StatusText.Text = LocalizationService.T("ID no válido: introduce el ID numérico del equipo (6-12 dígitos).");
            return;
        }

        _connecting = true;
        ConnectBtn.IsEnabled = false;
        ConnectBtn.Content = LocalizationService.T("Conectando…");
        StatusText.Text = LocalizationService.Format("Conectando con {0}…", FormatId(id));
        try
        {
            ApplyRelaySetting();
            if (_relay is null)
            {
                _relay = new RelayPool(ConfigStore.Config, (_, _) => Task.CompletedTask);
                _relay.Start();
            }
            var wait = DateTime.UtcNow.AddSeconds(8);
            while (!_relay.Connected && DateTime.UtcNow < wait)
                await Task.Delay(150);

            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(180));
            var (stream, fingerprint) = await _relay.ConnectAsync(id, cts.Token);
            // Fijado de huella: si el ID ya se usó con otro certificado, no se conecta.
            try
            {
                KnownHosts.RequireUnchanged("id:" + id, fingerprint);
            }
            catch
            {
                // No se escapa un stream abierto: quien lo abrió, lo cierra.
                await stream.DisposeAsync();
                throw;
            }
            var guest = await RemoteGuest.ConnectStreamAsync(
                stream, fingerprint, AskPasswordAsync, AskTwoFactorAsync, cts.Token);
            KnownHosts.Set("id:" + id, fingerprint);
            _guest = guest;
            guest.FrameData += OnFrameData;
            guest.Disconnected += OnGuestDisconnected;
            guest.ChatReceived += OnChatReceived;
            guest.ClipboardReceived += OnClipboardReceived;
            guest.FileReceived += OnFileReceived;
            ConnectBtn.Content = LocalizationService.T("Desconectar");
            StatusText.Text = LocalizationService.Format("Conectado a {0}",
                string.IsNullOrWhiteSpace(guest.HostName) ? FormatId(guest.HostId) : guest.HostName);
            ConfigStore.AddRecent(guest.HostId, guest.HostName);
            _zoom = 1;
            _panX = 0;
            _panY = 0;
            SetSessionChrome(true);
            ApplyLayout();
        }
        catch (Exception ex)
        {
            StatusText.Text = LocalizationService.Format("No se pudo conectar: {0}", ex.Message);
            ConnectBtn.Content = LocalizationService.T("Conectar");
        }
        finally
        {
            _connecting = false;
            ConnectBtn.IsEnabled = true;
            // El panel de contraseña puede quedar abierto si la conexión falla o expira.
            PasswordPanel.IsVisible = false;
            _passwordTcs?.TrySetResult(null);
        }
    }

    private void ApplyRelaySetting()
    {
        var relayText = (RelayBox.Text ?? "").Trim();
        if (relayText.Length == 0) return;
        var host = relayText;
        var port = 7080;
        var idx = relayText.LastIndexOf(':');
        if (idx > 0 && int.TryParse(relayText[(idx + 1)..], out var parsed))
        {
            host = relayText[..idx];
            port = parsed;
        }
        if (host != ConfigStore.Config.RelayHost || port != ConfigStore.Config.RelayPort)
        {
            ConfigStore.Config.RelayHost = host;
            ConfigStore.Config.RelayPort = port;
            ConfigStore.Save();
        }
    }

    private Task<string?> AskPasswordAsync()
    {
        var tcs = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        Dispatcher.UIThread.Post(() =>
        {
            _passwordTcs = tcs;
            PasswordTitle.Text = LocalizationService.T("Contraseña del equipo remoto");
            PasswordBox.Text = "";
            PasswordPanel.IsVisible = true;
            PasswordBox.Focus();
        });
        return tcs.Task;
    }

    private Task<string?> AskTwoFactorAsync()
    {
        var tcs = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        Dispatcher.UIThread.Post(() =>
        {
            _passwordTcs = tcs;
            PasswordTitle.Text = LocalizationService.T("Código 2FA del equipo remoto");
            PasswordBox.Text = "";
            PasswordPanel.IsVisible = true;
            PasswordBox.Focus();
        });
        return tcs.Task;
    }

    private void OnGuestDisconnected() => Dispatcher.UIThread.Post(() =>
    {
        // Fin pedido por el otro equipo o caída: se distingue como en escritorio.
        if (_guest?.RemoteSaidBye == true) AndroidAlerts.SessionEnded();
        else AndroidAlerts.ConnectionLost();
        StatusText.Text = LocalizationService.T("Se ha perdido la conexión.");
        CleanupGuest();
        ConnectBtn.Content = LocalizationService.T("Conectar");
    });

    private async Task DisconnectAsync()
    {
        var guest = _guest;
        if (guest is not null) AndroidAlerts.SessionEnded();
        CleanupGuest();
        ConnectBtn.Content = LocalizationService.T("Conectar");
        StatusText.Text = LocalizationService.T("Desconectado.");
        if (guest is not null) await guest.DisposeAsync();
    }

    private void CleanupGuest()
    {
        if (_guest is null) return;
        _guest.FrameData -= OnFrameData;
        _guest.Disconnected -= OnGuestDisconnected;
        _guest.ChatReceived -= OnChatReceived;
        _guest.ClipboardReceived -= OnClipboardReceived;
        _guest.FileReceived -= OnFileReceived;
        _guest = null;
        ScreenImage.Source = null;
        SetSessionChrome(false);
        RefreshRecents();
    }

    private void SetSessionChrome(bool active)
    {
        TopBar.IsVisible = !active;
        StatusText.IsVisible = !active;
        FloatDisconnect.IsVisible = active;
        KeyboardBtn.IsVisible = active;
        SessionButtons.IsVisible = active;
        if (!active) { KeySink.IsVisible = false; ChatPanel.IsVisible = false; }
        try
        {
            if (MainActivity.Current is { } activity)
                activity.RequestedOrientation = active
                    ? global::Android.Content.PM.ScreenOrientation.Landscape
                    : global::Android.Content.PM.ScreenOrientation.Unspecified;
        }
        catch { /* sin sesión gráfica */ }
        MainActivity.Current?.SetImmersive(active);
        if (MainActivity.Current is { } main)
            main.BackRequested = active ? () => _ = DisconnectAsync() : null;
    }

    // ---------- Fotogramas y disposición ----------

    private void OnFrameData(byte[] data, FrameInfo info)
    {
        Dispatcher.UIThread.Post(() =>
        {
            try
            {
                var bitmap = new Bitmap(new MemoryStream(data));
                var old = ScreenImage.Source as Bitmap;
                ScreenImage.Source = bitmap;
                // El fotograma anterior ya no se usa: se libera en vez de esperar al GC.
                old?.Dispose();
                var size = new Size(bitmap.PixelSize.Width, bitmap.PixelSize.Height);
                if (size != _frameSize)
                {
                    _frameSize = size;
                    ApplyLayout();
                }
            }
            catch { /* fotograma incompleto */ }
        });
    }

    private void ApplyLayout()
    {
        if (_viewSize.Width <= 0 || _viewSize.Height <= 0 || _frameSize.Width <= 0 || _frameSize.Height <= 0) return;
        var aspect = _frameSize.Width / _frameSize.Height;
        double baseW, baseH;
        if (_viewSize.Width / _viewSize.Height > aspect)
        {
            baseH = _viewSize.Height;
            baseW = baseH * aspect;
        }
        else
        {
            baseW = _viewSize.Width;
            baseH = baseW / aspect;
        }

        var w = baseW * _zoom;
        var h = baseH * _zoom;
        var maxPanX = Math.Max(0, (w - _viewSize.Width) / 2);
        var maxPanY = Math.Max(0, (h - _viewSize.Height) / 2);
        _panX = Math.Clamp(_panX, -maxPanX, maxPanX);
        _panY = Math.Clamp(_panY, -maxPanY, maxPanY);

        ScreenImage.Width = w;
        ScreenImage.Height = h;
        ScreenImage.Margin = new Thickness(
            (_viewSize.Width - w) / 2 + _panX,
            (_viewSize.Height - h) / 2 + _panY,
            0, 0);
    }

    /// <summary>Posición normalizada (0..1) del toque sobre la imagen, o null si está fuera.</summary>
    private (double X, double Y)? Map(Point p)
    {
        if (ScreenImage.Width <= 0 || ScreenImage.Height <= 0) return null;
        if (p.X < 0 || p.Y < 0 || p.X > ScreenImage.Width || p.Y > ScreenImage.Height) return null;
        return (Math.Clamp(p.X / ScreenImage.Width, 0, 1), Math.Clamp(p.Y / ScreenImage.Height, 0, 1));
    }

    // ---------- Gestos ----------

    private async void OnPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (e.Source is not Image) return;
        var p = e.GetPosition(ScreenArea);
        _pointers[e.Pointer.Id] = p;

        if (_pointers.Count == 2)
        {
            // Dos dedos: zoom/desplazamiento de la vista; se cancela el gesto de cursor.
            if (_pressed && _guest is not null)
            {
                await _guest.SendButton("left", false, _cursorX, _cursorY);
                _pressed = false;
            }
            BeginPinch();
            return;
        }
        if (_pointers.Count > 2 || _guest is null) return;

        var local = e.GetPosition(ScreenImage);
        if (Map(local) is not { } mapped) return;
        _pressed = true;
        _moved = false;
        _pressPoint = local;
        _lastTouch = local;
        _pressTime = DateTime.Now;
        e.Pointer.Capture(ScreenArea);
        if (!_trackpad)
        {
            var (x, y) = mapped;
            _cursorX = x;
            _cursorY = y;
            await _guest.SendMove(x, y);
            await _guest.SendButton("left", true, x, y);
        }
    }

    private void BeginPinch()
    {
        var points = new List<Point>(_pointers.Values);
        _pinchDistance = Distance(points[0], points[1]);
        _pinchCenter = new Point((points[0].X + points[1].X) / 2, (points[0].Y + points[1].Y) / 2);
    }

    private static double Distance(Point a, Point b)
    {
        var dx = a.X - b.X;
        var dy = a.Y - b.Y;
        return Math.Sqrt(dx * dx + dy * dy);
    }

    private async void OnPointerMoved(object? sender, PointerEventArgs e)
    {
        if (!_pointers.ContainsKey(e.Pointer.Id)) return;
        _pointers[e.Pointer.Id] = e.GetPosition(ScreenArea);

        if (_pointers.Count >= 2)
        {
            var points = new List<Point>(_pointers.Values);
            var distance = Distance(points[0], points[1]);
            var center = new Point((points[0].X + points[1].X) / 2, (points[0].Y + points[1].Y) / 2);
            if (_pinchDistance > 0)
            {
                // Desplazar con el centroide y hacer zoom alrededor de él.
                _panX += center.X - _pinchCenter.X;
                _panY += center.Y - _pinchCenter.Y;
                var k = Math.Clamp(distance / _pinchDistance, 0.5, 2.0);
                var newZoom = Math.Clamp(_zoom * k, 1, 4);
                k = newZoom / _zoom;
                var dx = center.X - _viewSize.Width / 2;
                var dy = center.Y - _viewSize.Height / 2;
                _panX = dx - (dx - _panX) / k;
                _panY = dy - (dy - _panY) / k;
                _zoom = newZoom;
                ApplyLayout();
            }
            _pinchDistance = distance;
            _pinchCenter = center;
            return;
        }

        if (_guest is null || !_pressed) return;
        var p = e.GetPosition(ScreenImage);
        var ddx = p.X - _pressPoint.X;
        var ddy = p.Y - _pressPoint.Y;
        if (Math.Sqrt(ddx * ddx + ddy * ddy) > 12) _moved = true;

        if (_trackpad)
        {
            var delta = p - _lastTouch;
            _lastTouch = p;
            if (ScreenImage.Width <= 0 || ScreenImage.Height <= 0) return;
            _cursorX = Math.Clamp(_cursorX + delta.X / ScreenImage.Width, 0, 1);
            _cursorY = Math.Clamp(_cursorY + delta.Y / ScreenImage.Height, 0, 1);
            await _guest.SendMove(_cursorX, _cursorY);
        }
        else if (Map(p) is { } mapped)
        {
            var (x, y) = mapped;
            _cursorX = x;
            _cursorY = y;
            await _guest.SendMove(x, y);
        }
    }

    private void OnPointerCaptureLost(object? sender, PointerCaptureLostEventArgs e)
    {
        // El sistema puede retirar la captura (gesto de Android): sin limpiar, quedaría
        // un botón «pulsado» para siempre y el pinch roto.
        _pointers.Clear();
        _pinchDistance = -1;
        _pressed = false;
    }

    private async void OnPointerReleased(object? sender, PointerReleasedEventArgs e)    {
        _pointers.Remove(e.Pointer.Id);
        if (_pointers.Count < 2) _pinchDistance = -1;
        if (_guest is null) return;

        if (_pointers.Count == 0 && _pressed)
        {
            _pressed = false;
            if (_trackpad)
            {
                if (_moved) return;
                var held = DateTime.Now - _pressTime > TimeSpan.FromMilliseconds(600);
                var button = held ? "right" : "left";
                await _guest.SendButton(button, true, _cursorX, _cursorY);
                await _guest.SendButton(button, false, _cursorX, _cursorY);
                return;
            }

            var point = _moved ? e.GetPosition(ScreenImage) : _pressPoint;
            if (Map(point) is not { } released) return;
            var (rx, ry) = released;
            await _guest.SendButton("left", false, rx, ry);
        }
    }

    private async void OnWheel(object? sender, PointerWheelEventArgs e)
    {
        if (_guest is null) return;
        if (e.KeyModifiers == KeyModifiers.None)
        {
            await _guest.SendWheel(e.Delta.Y > 0 ? 120 : -120);
        }
    }
}
