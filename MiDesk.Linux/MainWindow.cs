using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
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

    private RelayPool? _relay;
    private RemoteGuest? _guest;
    private Bitmap? _bitmap;
    private bool _connecting;
    private (double X, double Y)? _lastPoint;
    private string _hostLabel = "";
    private int _frames;
    private int _fps;
    private long _lastTick;
    private int _frameWidth;
    private int _frameHeight;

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
            changed = true;
        }
        if (changed) ConfigStore.Save();
        _ownId = cfg.Id;

        Title = "MiDesk Linux";
        Width = 1100;
        Height = 720;
        MinWidth = 720;
        MinHeight = 480;
        Background = new SolidColorBrush(Color.FromRgb(0x18, 0x18, 0x1E));

        var root = new Grid
        {
            RowDefinitions = new RowDefinitions
            {
                new RowDefinition(GridLength.Auto),
                new RowDefinition(new GridLength(1, GridUnitType.Star)),
                new RowDefinition(GridLength.Auto)
            }
        };

        var top = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions
            {
                new ColumnDefinition(GridLength.Auto),
                new ColumnDefinition(new GridLength(1, GridUnitType.Star)),
                new ColumnDefinition(GridLength.Auto)
            },
            Margin = new Thickness(12, 10, 12, 10)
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
        var frame = new Border
        {
            Background = Brushes.Black,
            Margin = new Thickness(12, 0, 12, 0),
            Child = view
        };
        Grid.SetRow(frame, 1);
        root.Children.Add(frame);

        _statusText = new TextBlock
        {
            Text = "Desconectado",
            Foreground = new SolidColorBrush(Color.FromRgb(0xB8, 0xB8, 0xC0)),
            Margin = new Thickness(12, 8, 12, 8)
        };
        Grid.SetRow(_statusText, 2);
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

        _relay = new RelayPool(cfg, (stream, _) =>
        {
            stream.Dispose();
            return Task.CompletedTask;
        })
        {
            AdvertiseCandidate = false
        };
        _relay.Start();

        Closing += (_, _) => CleanupOnClose();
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

    private void UpdateStatus()
    {
        var size = _frameWidth > 0 ? $" · {_frameWidth}x{_frameHeight}" : "";
        _statusText.Text = $"Conectado a {_hostLabel} · {_fps} fps{size}";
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
            var (stream, fingerprint) = await _relay.ConnectAsync(id, cts.Token);
            KnownHosts.RequireUnchanged(id, fingerprint);

            RemoteGuest guest;
            try
            {
                guest = await RemoteGuest.ConnectStreamAsync(stream, fingerprint,
                    () => AskPromptAsync("Contraseña", "Contraseña del equipo remoto:", true),
                    () => AskPromptAsync("Código 2FA", "Introduzca el código de 6 dígitos:", false),
                    cts.Token);
            }
            catch
            {
                stream.Dispose();
                throw;
            }

            KnownHosts.Set("id:" + id, fingerprint);
            _guest = guest;
            _guest.FrameData += OnFrameData;
            _guest.Disconnected += OnGuestDisconnected;
            _guest.MonitorsReceived += () => Dispatcher.UIThread.Post(UpdateStatus);
            _hostLabel = string.IsNullOrWhiteSpace(guest.HostName) ? FormatId(guest.HostId) : guest.HostName;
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
        }
        catch (Exception ex)
        {
            _connecting = false;
            _connectButton.Content = "Conectar";
            _connectButton.IsEnabled = true;
            SetStatus("No se pudo conectar: " + ex.Message);
        }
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
        if (guest is not null)
        {
            guest.FrameData -= OnFrameData;
            guest.Disconnected -= OnGuestDisconnected;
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
        _bitmap?.Dispose();
        _bitmap = null;
        _frameWidth = 0;
        _frameHeight = 0;
        _frames = 0;
        _fps = 0;
        _hostLabel = "";
        Title = "MiDesk Linux";
    }

    private void CleanupOnClose()
    {
        _timer.Stop();
        var guest = _guest;
        _guest = null;
        if (guest is not null)
        {
            try { guest.DisposeAsync().AsTask().Wait(700); } catch { }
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
        if (_guest is null || _remoteIdBox.IsFocused) return;
        var vk = VirtualKey(e.Key);
        if (vk == 0) return;
        _ = _guest.SendKey(vk, true);
        e.Handled = true;
    }

    private void OnKeyUp(object? sender, KeyEventArgs e)
    {
        if (_guest is null || _remoteIdBox.IsFocused) return;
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
