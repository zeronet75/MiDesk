// Copyright (c) 2026 Juan Ramon Martin <zerotools@hotmail.com>
// Licencia MIT. Ver el fichero LICENSE en la raiz del proyecto.

using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.Authentication;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Ellipse = System.Windows.Shapes.Ellipse;
using MiDesk.Services;
using MiDesk.Services.Recording;

namespace MiDesk;

public partial class MainWindow : Window
{
    public static MainWindow? Instance { get; private set; }
    private readonly ObservableCollection<Contact> _contacts = new();
    private List<RecentSession> _recents = new();
    // Un mismo equipo puede tener varias tarjetas (tira inferior y pestaña): se guardan todos sus puntos.
    private readonly PresenceTracker<Ellipse> _presence = new();
    private int _presenceGeneration;
    private bool _presenceRefreshing;
    private bool _presenceRefreshPending;
    private readonly DispatcherTimer _presenceTimer = new() { Interval = TimeSpan.FromSeconds(30) };
    private ScreenRecorder? _screenRecorder;
    private bool _exiting;
    private readonly SemaphoreSlim _connectGate = new(1, 1);
    private readonly Dictionary<string, TaskCompletionSource<bool>> _reconnectWakes =
        new(StringComparer.OrdinalIgnoreCase);
    private readonly object _reconnectWakeLock = new();

    public MainWindow()
    {
        InitializeComponent();
        Instance = this;
        FitToWorkArea();
        _presence.SeedLastSeen(ConfigStore.LoadLastSeen());

        var cfg = ConfigStore.Config;
        IdText.Text = FormatId(cfg.Id);
        AddressPlaceholder.Visibility = Visibility.Visible;
        LoadNews();
        LoadFavorites();
        LoadRecents();
        LoadDiscovered();
        LoadInvitations();
        UpdateStatus();

        App.Host.Incoming += Host_Incoming;
        App.Host.SessionClosed += OnHostSessionClosed;
        App.Relay.StatusChanged += OnRelayStatusChanged;
        App.Relay.InvitationReceived += OnInvitationReceived;
        App.Discovery.PeerSeen += OnPeerSeen;

        // Presencia de «Sesiones recientes»: se sondea cada 30 s mientras la pestaña
        // está a la vista y no hay sesión remota, y al volver a la ventana.
        _presenceTimer.Tick += (_, _) => RefreshPresenceIfIdle();
        Activated += (_, _) => OnPresenceContextChanged(refresh: true);

        System.Net.NetworkInformation.NetworkChange.NetworkAvailabilityChanged += OnNetworkChanged;
        System.Net.NetworkInformation.NetworkChange.NetworkAddressChanged += OnNetworkChanged;
        Microsoft.Win32.SystemEvents.PowerModeChanged += OnPowerModeChanged;

        VersionText.Text = $"MiDesk {UpdateService.CurrentVersion} · © 2026 Juan Ramon Martin";
        Loaded += (_, _) =>
        {
            if (ConfigStore.Config.CheckUpdates) _ = CheckUpdatesAsync(false);
        };
    }

    private void OnHostSessionClosed() =>
        Dispatcher.BeginInvoke(new Action(() => OnPresenceContextChanged(refresh: true)));

    private void OnRelayStatusChanged() =>
        Dispatcher.BeginInvoke(new Action(() =>
        {
            if (_exiting) return;
            UpdateStatus();
            // Al cambiar el estado del relay puede haber presencia nueva que pintar.
            OnPresenceContextChanged(refresh: true);
        }));

    private void OnPeerSeen(PeerInfo _)
    {
        try
        {
            Dispatcher.BeginInvoke(new Action(() =>
            {
                if (!_exiting) LoadDiscovered();
            }));
        }
        catch { }
    }

    private void WakeReconnects()
    {
        List<TaskCompletionSource<bool>> wakes;
        lock (_reconnectWakeLock)
        {
            wakes = _reconnectWakes.Values.ToList();
            _reconnectWakes.Clear();
        }
        foreach (var wake in wakes) wake.TrySetResult(true);
    }

    private TaskCompletionSource<bool> ArmReconnectWake(string key)
    {
        var wake = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (_reconnectWakeLock) _reconnectWakes[key] = wake;
        return wake;
    }

    private void DisarmReconnectWake(string key, TaskCompletionSource<bool> wake)
    {
        lock (_reconnectWakeLock)
        {
            if (_reconnectWakes.TryGetValue(key, out var current) && ReferenceEquals(current, wake))
                _reconnectWakes.Remove(key);
        }
    }

    private void OnNetworkChanged(object? sender, EventArgs e) => WakeReconnects();

    private void OnPowerModeChanged(object sender, Microsoft.Win32.PowerModeChangedEventArgs e)
    {
        if (e.Mode == Microsoft.Win32.PowerModes.Resume) WakeReconnects();
    }

    /// <summary>
    /// Ajusta tamaño y posición al área de trabajo (sin barra de tareas) de la pantalla
    /// primaria: en portátiles 1366×768 con escalado, 1240×780 se salía por arriba.
    /// </summary>
    private void FitToWorkArea()
    {
        var area = SystemParameters.WorkArea;
        if (area.Width < 200 || area.Height < 200) return;

        const double margin = 8;
        var maxWidth = Math.Max(320, area.Width - margin * 2);
        var maxHeight = Math.Max(300, area.Height - margin * 2);

        MinWidth = Math.Min(MinWidth, maxWidth);
        MinHeight = Math.Min(MinHeight, maxHeight);
        if (Width > maxWidth) Width = maxWidth;
        if (Height > maxHeight) Height = maxHeight;

        WindowStartupLocation = WindowStartupLocation.Manual;
        Left = area.Left + Math.Max(0, (area.Width - Width) / 2);
        Top = area.Top + Math.Max(0, (area.Height - Height) / 2);
    }

    public static string FormatId(string id)
    {
        if (string.IsNullOrEmpty(id)) return "";
        var parts = new List<string>();
        for (var i = id.Length; i > 0; i -= 3)
            parts.Insert(0, id.Substring(Math.Max(0, i - 3), Math.Min(3, i)));
        return string.Join(" ", parts);
    }

    // ---------- Interfaz ----------

    private static readonly string[] NewsColors =
    {
        "#1565C0", "#AD1457", "#00695C", "#E65100", "#6A1B9A", "#2E7D32"
    };

    private void LoadNews()
    {
        var cached = NewsService.LoadCache();
        if (cached.Count > 0)
        {
            RenderNews(cached);
        }
        else
        {
            NewsWrap.Children.Clear();
            NewsStatus.Text = LocalizationService.T("Cargando noticias…");
        }
        _ = RefreshNewsAsync();
    }

    private async Task RefreshNewsAsync()
    {
        IReadOnlyList<NewsItem>? fresh = null;
        try
        {
            fresh = await NewsService.RefreshAsync(App.Relay, CancellationToken.None);
        }
        catch (Exception ex)
        {
            Log.Write("Noticias: " + ex.Message);
        }

        if (fresh is null)
        {
            if (NewsWrap.Children.Count == 0)
                NewsStatus.Text = LocalizationService.T("No hay noticias disponibles (sin conexión con el relay).");
            return;
        }
        if (fresh.Count == 0)
        {
            NewsWrap.Children.Clear();
            NewsStatus.Text = LocalizationService.T("No hay noticias publicadas.");
            return;
        }
        RenderNews(fresh);
    }

    private void RenderNews(IReadOnlyList<NewsItem> items)
    {
        NewsWrap.Children.Clear();
        NewsStatus.Text = "";
        for (var i = 0; i < items.Count; i++)
            NewsWrap.Children.Add(NewsCard(items[i], NewsColors[i % NewsColors.Length]));
    }

    private static Border NewsCard(NewsItem item, string color)
    {
        var title = LocalizationService.T(item.Title);
        var text = LocalizationService.T(item.Text);
        var baseColor = (Color)ColorConverter.ConvertFromString(color);
        var dark = Color.FromRgb(
            (byte)(baseColor.R * 0.70), (byte)(baseColor.G * 0.70), (byte)(baseColor.B * 0.70));
        var border = new Border
        {
            Width = 240,
            Height = 172,
            Margin = new Thickness(0, 0, 12, 12),
            CornerRadius = new CornerRadius(8),
            Background = new LinearGradientBrush(baseColor, dark, 45),
            ClipToBounds = true
        };

        var grid = new Grid();

        // Ilustración grande de fondo, al estilo de las tarjetas de AnyDesk.
        grid.Children.Add(new TextBlock
        {
            Text = NewsGlyph(title + " " + text),
            FontFamily = new FontFamily("Segoe MDL2 Assets"),
            FontSize = 104,
            Foreground = new SolidColorBrush(Color.FromArgb(0x33, 0xFF, 0xFF, 0xFF)),
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, -14, -4, 0),
            IsHitTestVisible = false
        });

        if (!string.IsNullOrWhiteSpace(item.Date))
        {
            grid.Children.Add(new TextBlock
            {
                Text = item.Date,
                FontSize = 10.5,
                Foreground = new SolidColorBrush(Color.FromArgb(0xB0, 0xFF, 0xFF, 0xFF)),
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(16, 12, 0, 0),
                IsHitTestVisible = false
            });
        }

        var panel = new StackPanel
        {
            Margin = new Thickness(16, 0, 16, 14),
            VerticalAlignment = VerticalAlignment.Bottom
        };
        panel.Children.Add(new TextBlock
        {
            Text = title,
            FontWeight = FontWeights.Bold,
            FontSize = 15,
            Foreground = Brushes.White,
            TextWrapping = TextWrapping.Wrap,
            MaxHeight = 42
        });
        panel.Children.Add(new TextBlock
        {
            Text = text,
            FontSize = 11.5,
            Foreground = new SolidColorBrush(Color.FromArgb(0xE6, 0xFF, 0xFF, 0xFF)),
            TextWrapping = TextWrapping.Wrap,
            MaxHeight = 62,
            Margin = new Thickness(0, 6, 0, 0)
        });
        if (!string.IsNullOrWhiteSpace(item.Url))
        {
            panel.Children.Add(new TextBlock
            {
                Text = LocalizationService.T("Más información") + "  →",
                FontSize = 12,
                FontWeight = FontWeights.SemiBold,
                Foreground = Brushes.White,
                Margin = new Thickness(0, 10, 0, 0)
            });
        }
        grid.Children.Add(panel);

        border.Child = grid;

        if (!string.IsNullOrWhiteSpace(item.Url))
        {
            border.Cursor = Cursors.Hand;
            border.ToolTip = LocalizationService.T("Abrir enlace");
            var url = item.Url;
            border.MouseLeftButtonUp += (_, _) =>
            {
                var section = ManualService.SectionFromUrl(url);
                if (section is not null)
                {
                    try { ManualService.Open(section); }
                    catch (Exception ex) { Log.Write("Manual: " + ex.Message); }
                    return;
                }
                if (!IsAllowedNewsUrl(url))
                {
                    Log.Write("Noticias: enlace no permitido: " + url);
                    return;
                }
                try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); }
                catch (Exception ex) { Log.Write("Noticias (enlace): " + ex.Message); }
            };
        }
        return border;
    }

    /// <summary>Icono (Segoe MDL2) acorde con el tema de la noticia.</summary>
    private static string NewsGlyph(string text)
    {
        var t = text.ToLowerInvariant();
        if (t.Contains("impresor")) return "\uE749";
        if (t.Contains("invitacion") || t.Contains("correo")) return "\uE715";
        if (t.Contains("sonor") || t.Contains("audio") || t.Contains("tono")) return "\uE767";
        if (t.Contains("dpi") || t.Contains("monitor") || t.Contains("pantalla")) return "\uE7F4";
        if (t.Contains("relay") || t.Contains("conex") || t.Contains("p2p") || t.Contains("red")) return "\uE774";
        if (t.Contains("ventana")) return "\uE737";
        return "\uE946";
    }

    internal static bool IsAllowedNewsUrl(string? url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri) &&
        (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps);

    private void AddRow(ListBox box, string title, string subtitle, object tag, bool favorite = false,
        bool compact = false)
    {
        var panel = new StackPanel { Orientation = Orientation.Horizontal };
        panel.Children.Add(new TextBlock
        {
            Text = favorite ? "★" : "▣",
            Margin = new Thickness(0, 0, 10, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Foreground = favorite ? new SolidColorBrush(Color.FromRgb(0xE5, 0x48, 0x4D)) : (Brush)FindResource("Muted")
        });
        var texts = new StackPanel();
        texts.Children.Add(new TextBlock
        {
            // Los textos llegan construidos en código: se traducen aquí, al mostrarse.
            Text = LocalizationService.T(title),
            FontWeight = FontWeights.SemiBold,
            FontSize = compact ? 12 : 13
        });
        if (!compact)
            texts.Children.Add(new TextBlock { Text = LocalizationService.T(subtitle), FontSize = 11, Foreground = (Brush)FindResource("Muted") });
        panel.Children.Add(texts);
        box.Items.Add(new ListBoxItem { Content = panel, Tag = tag });
    }

    private void LoadFavorites()
    {
        _contacts.Clear();
        foreach (var c in ConfigStore.LoadContacts())
            _contacts.Add(c);

        var filter = FavoritesSearch?.Text?.Trim() ?? "";
        FavoritesList.Items.Clear();
        foreach (var c in _contacts.Where(c => c.Favorite && Matches(filter, c.Display, c.Id, c.Alias, c.Tags)))
        {
            AddRow(FavoritesList, c.Display, $"{FormatId(c.Id)}   {c.Alias}", c, true);
            if (FavoritesList.Items[^1] is ListBoxItem favoriteItem)
                favoriteItem.ContextMenu = FavoriteMenu(c);
        }
        if (FavoritesList.Items.Count == 0)
            AddRow(FavoritesList,
                LocalizationService.T(filter.Length > 0 ? "Sin resultados" : "Sin favoritos"),
                filter.Length > 0
                    ? "Ningún favorito coincide con la búsqueda."
                    : "Añada contactos desde la libreta de direcciones.",
                new object());
    }

    /// <summary>Filtro de búsqueda común para Recientes y Favoritos.</summary>
    internal static bool Matches(string? filter, params string[] values)
    {
        if (string.IsNullOrWhiteSpace(filter)) return true;
        var text = filter.Trim();
        foreach (var value in values)
            if (!string.IsNullOrEmpty(value) && value.Contains(text, StringComparison.OrdinalIgnoreCase))
                return true;
        return false;
    }

    private void FavoritesSearch_TextChanged(object sender, TextChangedEventArgs e) => LoadFavorites();

    private void RecentsSearch_TextChanged(object sender, TextChangedEventArgs e) => LoadRecents();

    private void LoadRecents()
    {
        _recents = ConfigStore.LoadRecents();
        var filter = RecentsSearch?.Text?.Trim() ?? "";
        RecentsList.Items.Clear();
        RecentCards.Children.Clear();
        RecentsCardWrap.Children.Clear();
        _presence.ClearDots();

        foreach (var r in _recents.Where(r => Matches(filter, r.Display, r.Id)))
        {
            if (_recentView == RecentView.Cards)
            {
                RecentsCardWrap.Children.Add(RecentCard(r));
            }
            else
            {
                var compact = _recentView == RecentView.Compact;
                AddRow(RecentsList, r.Display,
                    compact ? FormatId(r.Id) : $"{FormatId(r.Id)}   {r.When:g}", r, compact: compact);
                if (RecentsList.Items[^1] is ListBoxItem item) item.ContextMenu = RecentMenu(r);
            }
            RecentCards.Children.Add(RecentCard(r));
        }
        if (RecentsList.Items.Count == 0 && (RecentsCardWrap.Children.Count == 0))
        {
            var empty = filter.Length > 0;
            if (_recentView == RecentView.Cards)
                RecentsCardWrap.Children.Add(new TextBlock
                {
                    Text = LocalizationService.T(empty ? "Ninguna sesión coincide con la búsqueda." : "Las conexiones recientes aparecerán aquí."),
                    Foreground = (Brush)FindResource("Muted")
                });
            else
                AddRow(RecentsList,
                    empty ? "Sin resultados" : "Sin sesiones",
                    LocalizationService.T(empty ? "Ninguna sesión coincide con la búsqueda." : "Las conexiones recientes aparecerán aquí."),
                    new object());
        }

        UpdateRecentViewButtons();
        _ = RefreshPresenceAsync();
    }

    private enum RecentView
    {
        Cards,
        Detailed,
        Compact
    }

    private RecentView _recentView = RecentView.Detailed;

    private void ViewCards_Click(object sender, RoutedEventArgs e) => SetRecentView(RecentView.Cards);

    private void ViewDetailed_Click(object sender, RoutedEventArgs e) => SetRecentView(RecentView.Detailed);

    private void ViewCompact_Click(object sender, RoutedEventArgs e) => SetRecentView(RecentView.Compact);

    /// <summary>Cambia entre tarjetas, lista detallada y lista compacta.</summary>
    private void SetRecentView(RecentView view)
    {
        _recentView = view;
        // Los símbolos están siempre visibles: al pulsarlos se muestra la pestaña afectada.
        if (TabRecent is not null) TabRecent.IsChecked = true;
        RecentsList.Visibility = view == RecentView.Cards ? Visibility.Collapsed : Visibility.Visible;
        RecentsCardsScroll.Visibility = view == RecentView.Cards ? Visibility.Visible : Visibility.Collapsed;
        _recentItemStyleDefault ??= RecentsList.ItemContainerStyle;
        RecentsList.ItemContainerStyle = view == RecentView.Compact
            ? CompactRecentStyle()
            : _recentItemStyleDefault;
        LoadRecents();
    }

    private Style? _recentItemStyleDefault;
    private Style? _compactRecentStyle;

    /// <summary>Filas más bajas y juntas para el modo compacto.</summary>
    private Style CompactRecentStyle()
    {
        if (_compactRecentStyle is not null) return _compactRecentStyle;
        _compactRecentStyle = new Style(typeof(ListBoxItem), _recentItemStyleDefault);
        _compactRecentStyle.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(6, 1, 6, 1)));
        _compactRecentStyle.Setters.Add(new Setter(FrameworkElement.MarginProperty, new Thickness(0)));
        return _compactRecentStyle;
    }

    private void UpdateRecentViewButtons()
    {
        if (ViewCardsBtn is null) return;
        var muted = (Brush)FindResource("Muted");
        var active = (Brush)FindResource("Text");
        ViewCardsBtn.Foreground = _recentView == RecentView.Cards ? active : muted;
        ViewDetailedBtn.Foreground = _recentView == RecentView.Detailed ? active : muted;
        ViewCompactBtn.Foreground = _recentView == RecentView.Compact ? active : muted;
    }

    /// <summary>
    /// Única puerta del sondeo de presencia: ventana visible, sin salir, sin sesión
    /// remota en curso y con tarjetas recientes que colorear. La tira de recientes
    /// está a la vista en todas las pestañas, no solo en la de «Sesiones Recientes».
    /// </summary>
    private bool CanRefreshPresence() =>
        !_exiting && IsVisible && !HasActiveRemoteSession() && RecentCards?.Children.Count > 0;

    /// <summary>
    /// Pregunta al relay si cada equipo de «Sesiones recientes» está conectado y
    /// colorea el indicador de su tarjeta (verde en línea, gris si no).
    /// </summary>
    private async Task RefreshPresenceAsync()
    {
        if (!CanRefreshPresence()) return;
        if (_presenceRefreshing)
        {
            // Ya hay un sondeo en vuelo: se encola uno nuevo en vez de acumular consultas.
            _presenceRefreshPending = true;
            return;
        }

        _presenceRefreshing = true;
        try
        {
            do
            {
                _presenceRefreshPending = false;
                var generation = ++_presenceGeneration;
                var ids = _recents.Select(r => r.Id).Where(id => id.Length > 0).Distinct().ToList();
                var sawOnline = false;
                foreach (var id in ids)
                {
                    bool? online = null;
                    try
                    {
                        // Tope duro: si la consulta al relay se cuelga, el sondeo no queda bloqueado.
                        online = await App.Relay.IsOnlineAsync(id, CancellationToken.None)
                            .WaitAsync(TimeSpan.FromSeconds(15));
                    }
                    catch
                    {
                        // sin relay disponible o consulta colgada: queda como desconocido
                    }
                    // Si empezó una sesión remota (o se cerró la app) no se sigue consultando.
                    if (generation != _presenceGeneration || _exiting || !CanRefreshPresence()) return;
                    if (_presence.Update(id, online, DateTime.UtcNow))
                    {
                        Log.Write("Presencia " + id + ": " +
                            (online is null ? "desconocido" : online == true ? "en línea" : "sin conexión"));
                    }
                    sawOnline |= online == true;
                    var dots = _presence.DotsFor(id);
                    if (dots.Count == 0) continue;
                    var color = online switch
                    {
                        true => Color.FromRgb(0x2E, 0xCC, 0x71),
                        false => Color.FromRgb(0x99, 0x99, 0x99),
                        _ => Color.FromRgb(0xCC, 0xCC, 0xCC)
                    };
                    var tip = online switch
                    {
                        true => LocalizationService.T("En línea"),
                        false => _presence.LastSeenOf(id) is { } seen
                            ? LocalizationService.Format("Sin conexión desde {0}", seen.ToLocalTime().ToString("g"))
                            : LocalizationService.T("Sin conexión"),
                        _ => LocalizationService.T("Estado desconocido")
                    };
                    foreach (var dot in dots)
                    {
                        // Desconocido se dibuja como anillo hueco para no confundirlo con «sin conexión».
                        dot.Fill = online is null ? System.Windows.Media.Brushes.Transparent : new SolidColorBrush(color);
                        dot.Stroke = online is null ? new SolidColorBrush(color) : null;
                        dot.StrokeThickness = online is null ? 1.5 : 0;
                        dot.ToolTip = tip;
                    }
                }
                // Una sola escritura por sondeo en vez de una por transición.
                if (_presence.Prune(ids) || sawOnline) ConfigStore.SaveLastSeen(_presence.LastSeen);
            }
            while (_presenceRefreshPending && CanRefreshPresence());
        }
        finally
        {
            _presenceRefreshing = false;
        }
    }

    /// <summary>
    /// Reevalúa si el sondeo de presencia debe estar activo y, si procede, arranca
    /// el temporizador y (opcionalmente) refresca al momento.
    /// </summary>
    private void OnPresenceContextChanged(bool refresh)
    {
        if (!CanRefreshPresence())
        {
            _presenceTimer.Stop();
            return;
        }
        _presenceTimer.Start();
        if (refresh) _ = RefreshPresenceAsync();
    }

    private void RefreshPresenceIfIdle()
    {
        if (!CanRefreshPresence())
        {
            _presenceTimer.Stop();
            return;
        }
        _ = RefreshPresenceAsync();
    }

    /// <summary>
    /// Sesión remota abierta. La entrante se detecta con <c>App.Host.ActiveSession</c>
    /// (se fija al aceptar y se limpia al cerrar); la saliente, con su SessionWindow,
    /// que solo existe mientras la sesión está abierta. No se usa
    /// <c>IncomingWindow.IsAccepted</c> porque no vuelve a false al terminar.
    /// </summary>
    internal static bool HasActiveRemoteSession()
    {
        if (App.Host.ActiveSession is not null) return true;
        if (Application.Current is null) return false;
        foreach (Window window in Application.Current.Windows)
            if (window is SessionWindow) return true;
        return false;
    }

    private Border RecentCard(RecentSession r)
    {
        var thumb = SessionThumbnails.Load(r.Id);
        var hasThumb = thumb is not null;
        var border = new Border
        {
            Width = 150,
            Height = 96,
            Margin = new Thickness(0, 0, 10, 0),
            CornerRadius = new CornerRadius(6),
            Background = hasThumb
                ? new ImageBrush(thumb) { Stretch = Stretch.UniformToFill }
                : new SolidColorBrush(Color.FromRgb(0xF0, 0xF0, 0xF0)),
            ClipToBounds = true,
            Cursor = Cursors.Hand,
            Tag = r
        };

        var grid = new Grid();
        if (hasThumb)
        {
            // Oscurece la miniatura para que el texto siga siendo legible.
            grid.Children.Add(new Border
            {
                Background = new LinearGradientBrush(
                    Color.FromArgb(0x11, 0, 0, 0), Color.FromArgb(0xCC, 0, 0, 0), 90)
            });
        }

        var textColor = hasThumb ? Colors.White : Color.FromRgb(0x22, 0x22, 0x22);
        var idColor = hasThumb ? Color.FromRgb(0xEE, 0xEE, 0xEE) : Color.FromRgb(0x55, 0x55, 0x55);
        var panel = new StackPanel
        {
            VerticalAlignment = VerticalAlignment.Bottom,
            Margin = new Thickness(10, 0, 28, 10)
        };
        panel.Children.Add(new TextBlock
        {
            Text = "▣",
            FontSize = 20,
            Foreground = new SolidColorBrush(textColor)
        });
        panel.Children.Add(new TextBlock
        {
            Text = r.Display,
            FontWeight = FontWeights.SemiBold,
            Foreground = new SolidColorBrush(textColor),
            TextTrimming = TextTrimming.CharacterEllipsis
        });
        panel.Children.Add(new TextBlock
        {
            Text = FormatId(r.Id),
            FontSize = 11,
            Foreground = new SolidColorBrush(idColor)
        });
        grid.Children.Add(panel);

        var dot = new Ellipse
        {
            Width = 10,
            Height = 10,
            Fill = new SolidColorBrush(Color.FromRgb(0xCC, 0xCC, 0xCC)),
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, 8, 8, 0),
            ToolTip = LocalizationService.T("Comprobando si está en línea…")
        };
        grid.Children.Add(dot);
        if (r.Id.Length > 0) _presence.AddDot(r.Id, dot);

        var menu = RecentMenu(r);
        var dots = new StackPanel
        {
            Orientation = Orientation.Vertical,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        for (var i = 0; i < 3; i++)
        {
            dots.Children.Add(new Ellipse
            {
                Width = 3.5,
                Height = 3.5,
                Fill = Brushes.White,
                Margin = new Thickness(0, 1, 0, 1)
            });
        }

        var more = new Button
        {
            Content = dots,
            Width = 24,
            Height = 22,
            Padding = new Thickness(0),
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Bottom,
            Margin = new Thickness(0, 0, 6, 4),
            Background = new SolidColorBrush(Color.FromRgb(0x19, 0x76, 0xD2)),
            BorderBrush = new SolidColorBrush(Color.FromRgb(0x42, 0xA5, 0xF5)),
            BorderThickness = new Thickness(1),
            Foreground = Brushes.White,
            Cursor = Cursors.Hand,
            ToolTip = LocalizationService.T("Más acciones")
        };
        System.Windows.Automation.AutomationProperties.SetName(more, LocalizationService.T("Más acciones"));
        more.Click += (_, _) =>
        {
            menu.PlacementTarget = more;
            menu.IsOpen = true;
        };
        grid.Children.Add(more);

        // Conectar directamente, sin abrir el menú de tres puntos.
        var connect = new Button
        {
            Content = "▶",
            Width = 24,
            Height = 22,
            Padding = new Thickness(0),
            FontSize = 10,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Bottom,
            Margin = new Thickness(0, 0, 34, 4),
            Background = new SolidColorBrush(Color.FromRgb(0x2E, 0x7D, 0x32)),
            BorderBrush = new SolidColorBrush(Color.FromRgb(0x66, 0xBB, 0x6A)),
            BorderThickness = new Thickness(1),
            Foreground = Brushes.White,
            Cursor = Cursors.Hand,
            ToolTip = LocalizationService.T("Conectar")
        };
        System.Windows.Automation.AutomationProperties.SetName(connect, LocalizationService.T("Conectar"));
        connect.Click += (_, _) => _ = ConnectAsync(r.Id);
        grid.Children.Add(connect);

        border.Child = grid;
        border.MouseLeftButtonDown += (_, e) =>
        {
            if (e.ClickCount == 2) _ = ConnectAsync(r.Id);
        };
        border.ContextMenu = menu;
        return border;
    }

    /// <summary>
    /// Menú de acciones de una sesión reciente (también se abre con los tres puntos
    /// de la tarjeta). Todas las entradas hacen la acción de verdad.
    /// </summary>
    private ContextMenu RecentMenu(RecentSession r)
    {
        var menu = new ContextMenu();
        menu.Items.Add(RecentAction("Conectar", () => _ = ConnectAsync(r.Id)));
        menu.Items.Add(RecentAction("Invitar a este equipo", () => _ = InviteAsync(r.Id)));
        menu.Items.Add(RecentAction("Iniciar transferencia de archivo",
            () => _ = ConnectAsync(r.Id, onConnected: w => w.StartFileTransfer())));
        menu.Items.Add(new Separator());
        menu.Items.Add(RecentAction("Configurar el túnel TCP",
            () => _ = ConnectAsync(r.Id, onConnected: w => w.OpenTunnelWindow())));
        menu.Items.Add(RecentAction("Despertar (Wake-on-LAN)", () => WakeRecent(r)));
        menu.Items.Add(new Separator());
        menu.Items.Add(RecentAction("Copiar", () => CopyRecent(r)));
        menu.Items.Add(new Separator());
        menu.Items.Add(RecentAction("Añadir a favoritos", () => AddRecentToFavorites(r)));
        menu.Items.Add(RecentAction("Olvidar permisos guardados", () =>
        {
            ConfigStore.ForgetPermissionsFor(r.Id);
            Ui.Status(StatusBar, LocalizationService.Format("Permisos olvidados para {0}", r.Display));
        }));
        menu.Items.Add(RecentAction("Poner en el escritorio", () => CreateDesktopShortcut(r)));
        menu.Items.Add(RecentAction("Cambiar nombre…", () => RenameRecent(r)));
        menu.Items.Add(RecentAction("Quitar", () => RemoveRecent(r)));
        return menu;
    }

    private static MenuItem RecentAction(string header, Action action)
    {
        var item = new MenuItem { Header = LocalizationService.T(header) };
        item.Click += (_, _) => action();
        return item;
    }

    /// <summary>Despierta el equipo con Wake-on-LAN; pide la MAC la primera vez y la recuerda.</summary>
    private void WakeRecent(RecentSession r)
    {
        var mac = r.Mac;
        if (string.IsNullOrWhiteSpace(mac))
        {
            mac = PromptWindow.Ask(this, LocalizationService.T("Despertar equipo"),
                LocalizationService.T("Dirección MAC del equipo (se recuerda para la próxima vez):"), "");
            if (string.IsNullOrWhiteSpace(mac)) return;
            mac = mac.Trim();
        }
        try
        {
            WakeOnLan.Send(mac);
            ConfigStore.SetRecentMac(r.Id, mac);
            Ui.Status(StatusBar, LocalizationService.Format("Wake-on-LAN enviado a {0}", r.Display));
        }
        catch (Exception ex)
        {
            Ui.Alert(this, ex.Message, "Wake-on-LAN", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void RenameRecent(RecentSession r)
    {        var name = PromptWindow.Ask(this, LocalizationService.T("Cambiar nombre"),
            LocalizationService.T("Nombre para esta sesión (vacío para usar el del equipo):"),
            r.CustomName);
        if (name is null) return;
        ConfigStore.RenameRecent(r.Id, name);
        LoadRecents();
    }

    private void RemoveRecent(RecentSession r)
    {
        ConfigStore.RemoveRecent(r.Id);
        SessionThumbnails.Delete(r.Id);
        LoadRecents();
    }

    private void CopyRecent(RecentSession r)
    {
        try
        {
            Clipboard.SetText(r.Id);
            Ui.Status(StatusBar, "ID copiado: " + FormatId(r.Id));
        }
        catch (Exception ex)
        {
            Log.Write("Copiar ID: " + ex.Message);
        }
    }

    private void AddRecentToFavorites(RecentSession r)
    {
        var contacts = ConfigStore.LoadContacts();
        var existing = contacts.FirstOrDefault(c => c.Id == r.Id);
        if (existing is not null)
        {
            if (existing.Favorite) return;
            existing.Favorite = true;
        }
        else
        {
            contacts.Add(new Contact
            {
                Id = r.Id,
                Name = r.Display,
                Favorite = true,
                LastSeen = DateTime.Now
            });
        }
        ConfigStore.SaveContacts(contacts);
        LoadFavorites();
    }

    /// <summary>Crea en el escritorio un acceso directo que conecta con este equipo.</summary>
    private void CreateDesktopShortcut(RecentSession r)
    {
        try
        {
            var exe = Environment.ProcessPath;
            if (string.IsNullOrWhiteSpace(exe))
                throw new InvalidOperationException("No se pudo determinar el ejecutable de MiDesk.");
            var desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
            var invalid = Path.GetInvalidFileNameChars();
            var safe = new string(r.Display.Where(c => !invalid.Contains(c)).ToArray()).Trim();
            if (safe.Length == 0) safe = r.Id;
            var path = Path.Combine(desktop, $"MiDesk - {safe}.lnk");

            var shellType = Type.GetTypeFromProgID("WScript.Shell")
                ?? throw new InvalidOperationException("WScript.Shell no disponible.");
            dynamic shell = Activator.CreateInstance(shellType)!;
            dynamic link = shell.CreateShortcut(path);
            link.TargetPath = exe;
            link.Arguments = $"--connect {r.Id}";
            link.WorkingDirectory = Path.GetDirectoryName(exe) ?? "";
            link.IconLocation = exe + ",0";
            link.Description = "MiDesk: conectar con " + r.Display;
            link.Save();

            Ui.Status(StatusBar, LocalizationService.Format("Acceso directo creado: {0}", Path.GetFileName(path)));
        }
        catch (Exception ex)
        {
            Log.Write("Acceso directo: " + ex.Message);
            Ui.Alert(this, ex.Message, "No se pudo crear el acceso directo",
                MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private ContextMenu FavoriteMenu(Contact c)
    {
        var menu = new ContextMenu();
        menu.Items.Add(new MenuItem { Header = LocalizationService.T("Conectar"), Command = new RelayCommand(() => _ = ConnectAsync(c.Id)) });
        menu.Items.Add(new MenuItem { Header = LocalizationService.T("Invitar a este equipo"), Command = new RelayCommand(() => _ = InviteAsync(c.Id)) });
        return menu;
    }

    private sealed class RelayCommand : ICommand
    {
        private readonly Action _run;
        public RelayCommand(Action run) => _run = run;
        public event EventHandler? CanExecuteChanged { add { } remove { } }
        public bool CanExecute(object? parameter) => true;
        public void Execute(object? parameter) => _run();
    }

    private void LoadDiscovered()
    {
        DiscoveredList.Items.Clear();
        foreach (var p in App.Discovery.Peers)
            AddRow(DiscoveredList, string.IsNullOrWhiteSpace(p.Alias) ? "Equipo sin alias" : p.Alias,
                $"{FormatId(p.Id)}   {p.Address}:{p.Port}", p);
        if (DiscoveredList.Items.Count == 0)
            AddRow(DiscoveredList, "Sin equipos", "Encienda MiDesk en otro equipo de la misma red.", new object());
    }

    private void UpdateStatus()
    {
        var cfg = ConfigStore.Config;
        var relay = App.Relay.Enabled
            ? (App.Relay.Connected
                ? LocalizationService.T("relay conectado")
                : LocalizationService.T("relay desconectado"))
            : LocalizationService.T("sin relay");
        RelayDot.Fill = App.Relay.Enabled
            ? (App.Relay.Connected ? (Brush)FindResource("Green") : (Brush)FindResource("Accent"))
            : (Brush)FindResource("Muted");

        StatusBar.Text =
            $"{LocalizationService.T("En línea")} · {NetUtil.LocalIPv4()}:{cfg.ListenPort} · {relay}";
    }

    // ---------- Eventos de ventana ----------

    private void TitleBar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount == 2)
        {
            WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
            return;
        }
        try { DragMove(); } catch { }
    }

    private void Minimize_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    private void Maximize_Click(object sender, RoutedEventArgs e) =>
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
    private void Close_Click(object sender, RoutedEventArgs e) => Close();

    private void AddressBox_TextChanged(object sender, TextChangedEventArgs e) =>
        AddressPlaceholder.Visibility = string.IsNullOrEmpty(AddressBox.Text) ? Visibility.Visible : Visibility.Collapsed;

    private void AddressBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) _ = ConnectAsync(AddressBox.Text.Trim());
    }

    private void Connect_Click(object sender, RoutedEventArgs e) => _ = ConnectAsync(AddressBox.Text.Trim());

    private void MenuButton_Click(object sender, RoutedEventArgs e) => MenuPopup.IsOpen = true;

    private void Tab_Checked(object sender, RoutedEventArgs e)
    {
        if (NewsPanel is null) return;
        var tag = (sender as FrameworkElement)?.Tag as string ?? "news";
        NewsPanel.Visibility = tag == "news" ? Visibility.Visible : Visibility.Collapsed;
        FavoritesPanel.Visibility = tag == "favorites" ? Visibility.Visible : Visibility.Collapsed;
        RecentsPanel.Visibility = tag == "recents" ? Visibility.Visible : Visibility.Collapsed;
        DiscoveredPanel.Visibility = tag == "discovered" ? Visibility.Visible : Visibility.Collapsed;
        InvitationsPanel.Visibility = tag == "invitations" ? Visibility.Visible : Visibility.Collapsed;
        if (tag == "discovered") _ = RefreshDiscoveredAsync();

        // La tira de recientes se ve en todas las pestañas: el sondeo no depende de esta.
        OnPresenceContextChanged(refresh: true);
    }

    /// <summary>Pregunta a la red quién está disponible y repinta la lista de Descubierto.</summary>
    private async Task RefreshDiscoveredAsync()
    {
        try
        {
            await App.Discovery.DiscoverAsync(TimeSpan.FromSeconds(1.2));
        }
        catch (Exception ex)
        {
            Log.Write("Descubrimiento: " + ex.Message);
        }
        if (!_exiting) LoadDiscovered();
    }

    // ---------- Conexión ----------

    private string? _lastPassword;
    private readonly Dictionary<string, string> _passwords = new(StringComparer.OrdinalIgnoreCase);

    private Task<string?> AskPasswordAsync()
    {
        var dlg = new PasswordWindow { Owner = IsVisible ? this : null };
        var ok = dlg.ShowDialog() == true;
        if (ok) _lastPassword = dlg.Password;
        return Task.FromResult(ok ? dlg.Password : null);
    }

    private Task<string?> Ask2FaAsync()
    {
        var code = PromptWindow.Ask(this, "Código 2FA",
            "Introduzca el código de 6 dígitos de su aplicación de autenticación.");
        return Task.FromResult(code);
    }

    public async Task<bool> ConnectAsync(string address, bool quiet = false, string? password = null,
        Action<SessionWindow>? onConnected = null)
    {
        if (string.IsNullOrWhiteSpace(address)) return false;
        await _connectGate.WaitAsync();
        try
        {
            // Una sola sesión remota a la vez: la entrante y la saliente comparten
            // estado (presencia, entrada, portapapeles), así que no se permite otra.
            if (HasActiveRemoteSession())
            {
                if (!quiet)
                    Ui.Alert(this, "Ya hay una sesión remota en curso. Ciérrela antes de iniciar otra.",
                        "MiDesk", MessageBoxButton.OK, MessageBoxImage.Information);
                return false;
            }

            Ui.Status(StatusBar, "Conectando…");
            _lastPassword = null;

            // Las respuestas se piden una sola vez por intento de conexión: el sondeo P2P
            // y el relay comparten contraseña y código 2FA en vez de preguntarlos dos veces.
            var passwordAnswered = password is not null;
            var cachedPassword = password;
            Func<Task<string?>> passwordProvider = async () =>
            {
                if (!passwordAnswered)
                {
                    cachedPassword = await AskPasswordAsync();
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
                    cachedCode = await Ask2FaAsync();
                    codeAnswered = true;
                }
                return cachedCode;
            };

            var guest = await ConnectTransportAsync(address.Trim(), passwordProvider, twoFactorProvider,
                CancellationToken.None);

            // Se recuerda la contraseña solo en memoria, para la reconexión automática.
            if (!string.IsNullOrEmpty(_lastPassword))
                _passwords[address.Trim()] = _lastPassword;

            ConfigStore.AddRecent(guest.HostId, guest.HostName);
            try { ConnectionLog.Add("out", guest.HostId, guest.HostName, guest.Route); } catch { }
            LoadRecents();
            var win = new SessionWindow(guest, address.Trim(), guest.HostName);
            win.ReconnectRequested += target => _ = ReconnectAsync(target);
            win.Closed += (_, _) =>
                Dispatcher.BeginInvoke(new Action(() => OnPresenceContextChanged(refresh: true)));
            win.Show();
            // Con la sesión abierta no se sondea la presencia: se para el temporizador.
            OnPresenceContextChanged(refresh: false);
            onConnected?.Invoke(win);
            return true;
        }
        catch (Exception ex)
        {
            if (quiet) throw;
            if (!_exiting)
                Ui.Alert(this, ex.Message, "No se pudo conectar", MessageBoxButton.OK, MessageBoxImage.Warning);
            return false;
        }
        finally
        {
            _connectGate.Release();
            UpdateStatus();
        }
    }

    /// <summary>Reintenta la sesión caída por el siguiente relay disponible.</summary>
    private async Task ReconnectAsync(string address)
    {
        var key = address.Trim();
        var saved = _passwords.TryGetValue(key, out var p) ? p : null;
        var delaysSeconds = new[] { 2, 4, 8, 16, 30, 30 };

        for (var attempt = 0; attempt < delaysSeconds.Length; attempt++)
        {
            var wake = ArmReconnectWake(key);
            try
            {
                var jitter = TimeSpan.FromMilliseconds(Random.Shared.Next(0, 1000));
                var delay = Task.Delay(TimeSpan.FromSeconds(delaysSeconds[attempt]) + jitter);
                await Task.WhenAny(delay, wake.Task);
            }
            finally
            {
                DisarmReconnectWake(key, wake);
            }

            if (_exiting) return;
            try
            {
                if (await ConnectAsync(key, quiet: true, password: saved)) return;
            }
            catch
            {
                // se reintenta con la siguiente espera
            }
            if (_exiting) return;
        }

        if (!_exiting)
            Ui.Alert(this, "No se pudo restablecer la sesión con " + address + ".", "MiDesk",
                MessageBoxButton.OK, MessageBoxImage.Warning);
    }

    private async Task<RemoteGuest> ConnectTransportAsync(string address,
        Func<Task<string?>> password, Func<Task<string?>> twoFactor, CancellationToken ct)
    {
        // IP:puerto — la huella debe ser conocida o introducida por el usuario.
        if (address.Contains(':'))
        {
            var i = address.LastIndexOf(':');
            var host = address[..i];
            if (!int.TryParse(address[(i + 1)..], out var port))
                throw new InvalidOperationException("Puerto no válido.");
            var destination = $"{host}:{port}";
            var fingerprint = KnownHosts.Get(destination) ?? AskFingerprint(host, port);
            var guest = await RemoteGuest.ConnectDirectAsync(host, port, fingerprint, password, twoFactor, ct);
            guest.Route = "Directo";
            KnownHosts.Set(destination, fingerprint);
            return guest;
        }

        // IP suelta — mismo tratamiento, con el puerto por defecto.
        if (address.Count(c => c == '.') == 3)
        {
            var port = ConfigStore.Config.ListenPort;
            var destination = $"{address}:{port}";
            var fingerprint = KnownHosts.Get(destination) ?? AskFingerprint(address, port);
            var guest = await RemoteGuest.ConnectDirectAsync(address, port, fingerprint, password, twoFactor, ct);
            guest.Route = "Directo";
            KnownHosts.Set(destination, fingerprint);
            return guest;
        }

        // ID: normalizar (admite «123 456 789»), primero LAN y después relay.
        var id = IdentityService.NormalizeId(address);
        if (!IdentityService.IsValidId(id))
            throw new InvalidOperationException(
                "ID no válido: introduzca el ID numérico del equipo (6-12 dígitos).");

        // «Permitir conexiones directas» desmarcado: solo relay (ni LAN ni P2P).
        var peer = ConfigStore.Config.AllowDirect
            ? await App.Discovery.ResolveAsync(id, TimeSpan.FromMilliseconds(1200))
            : null;
        if (peer is not null)
        {
            var fingerprint = SecureTransport.IsValidFingerprint(peer.Fingerprint)
                ? peer.Fingerprint
                : KnownHosts.Get($"{peer.Address}:{peer.Port}")
                  ?? throw new InvalidOperationException(
                      "El equipo respondió sin huella de certificado. Actualice MiDesk en ambos equipos.");
            KnownHosts.RequireUnchanged(id, fingerprint);
            var guest = await RemoteGuest.ConnectDirectAsync(peer.Address, peer.Port, fingerprint, password, twoFactor, ct);
            guest.Route = "LAN";
            KnownHosts.Set($"{peer.Address}:{peer.Port}", fingerprint);
            KnownHosts.Set("id:" + id, fingerprint);
            return guest;
        }

        if (App.Relay.Enabled && ConfigStore.Config.UseRelay)
        {
            // Primero se intenta la ruta directa publicada por el host; si no
            // responde, se usa el relay como hasta ahora.
            P2pCandidate? candidate = null;
            if (ConfigStore.Config.AllowDirect)
            {
                try { candidate = await App.Relay.GetCandidateAsync(id, ct); }
                catch (Exception ex) { Log.Write("P2P candidato: " + ex.Message); }
            }

            if (ConfigStore.Config.AllowDirect && candidate is not null &&
                SecureTransport.IsValidFingerprint(candidate.Fingerprint) &&
                (candidate.Port > 0 || candidate.UdpPort > 0 || candidate.UdpLanPort > 0))
            {
                // 1) Intento P2P por UDP (hole punching / LAN). 2 s para saber si el host
                // responde al saludo; si responde se amplía a 150 s para aceptación manual.
                var udpEndpoints = BuildUdpEndpoints(candidate);
                if (udpEndpoints.Count > 0)
                {
                    KnownHosts.RequireUnchanged(id, candidate.Fingerprint);
                    using var udpCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    var udpHostReached = 0;
                    void OnUdpChallenge()
                    {
                        if (Interlocked.Exchange(ref udpHostReached, 1) == 0)
                            udpCts.CancelAfter(TimeSpan.FromSeconds(150));
                    }
                    _ = Task.Run(async () =>
                    {
                        try
                        {
                            await Task.Delay(TimeSpan.FromSeconds(2), udpCts.Token);
                            if (Volatile.Read(ref udpHostReached) == 0) udpCts.Cancel();
                        }
                        catch (OperationCanceledException) { }
                    }, CancellationToken.None);
                    try
                    {
                        var direct = await ConnectUdpDirectAsync(udpEndpoints, candidate.Fingerprint,
                            password, twoFactor, OnUdpChallenge, udpCts.Token);
                        KnownHosts.Set("id:" + id, candidate.Fingerprint);
                        direct.Route = "P2P UDP";
                        Log.Write($"P2P UDP directo a {string.Join(", ", udpEndpoints)}");
                        return direct;
                    }
                    catch (AuthenticationException ex)
                    {
                        Log.Write("P2P UDP con certificado no válido: " + ex.Message + " - se intenta TCP/relay.");
                    }
                    catch (OperationCanceledException) when (ct.IsCancellationRequested)
                    {
                        throw;
                    }
                    catch (Exception ex)
                    {
                        Log.Write($"P2P UDP falló ({string.Join(", ", udpEndpoints)}): {ex.Message}");
                    }
                }

                // 2) Intento P2P por TCP directo (puerto publicado / LAN).
                if (candidate.Port > 0)
                {
                    KnownHosts.RequireUnchanged(id, candidate.Fingerprint);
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
                        var direct = await RemoteGuest.ConnectDirectAsync(candidate.PublicHost, candidate.Port,
                            candidate.Fingerprint, password, twoFactor, directCts.Token, OnChallenge);
                        KnownHosts.Set("id:" + id, candidate.Fingerprint);
                        direct.Route = "P2P TCP";
                        Log.Write($"P2P directo a {candidate.PublicHost}:{candidate.Port}");
                        return direct;
                    }
                    catch (AuthenticationException ex)
                    {
                        Log.Write($"P2P directo con certificado no válido ({candidate.PublicHost}:{candidate.Port}): " +
                                  ex.Message + " - se intenta por relay.");
                    }
                    catch (OperationCanceledException) when (ct.IsCancellationRequested)
                    {
                        throw;
                    }
                    catch (Exception ex)
                    {
                        Log.Write($"P2P directo falló ({candidate.PublicHost}:{candidate.Port}): {ex.Message}");
                    }
                }
            }
            var (stream, fingerprint) = await App.Relay.ConnectAsync(id, ct);
            KnownHosts.RequireUnchanged(id, fingerprint);
            var guest = await RemoteGuest.ConnectStreamAsync(stream, fingerprint, password, twoFactor, ct);
            guest.Route = string.IsNullOrWhiteSpace(App.Relay.LastRelayEndpoint)
                ? "Relay"
                : "Relay " + App.Relay.LastRelayEndpoint;
            KnownHosts.Set("id:" + id, fingerprint);
            return guest;
        }

        throw new InvalidOperationException(
            "No se encontró el equipo en la red local y no hay relay configurado.\n\n" +
            "Para conexiones por internet, configure un servidor relay en Configuración → Conexión.");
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

    private static async Task<RemoteGuest> ConnectUdpDirectAsync(IReadOnlyList<IPEndPoint> endpoints,
        string fingerprint, Func<Task<string?>> password, Func<Task<string?>> twoFactor,
        Action onChallenge, CancellationToken ct)
    {
        var udp = await ReliableUdpStream.ConnectAsync(endpoints, ct);
        Log.Write($"P2P UDP conectado con {udp.RemoteEndPoint}.");
        try
        {
            return await RemoteGuest.ConnectStreamAsync(udp, fingerprint, password, twoFactor, ct, onChallenge);
        }
        catch
        {
            udp.Dispose();
            throw;
        }
    }

    private string AskFingerprint(string host, int port)
    {
        var text = PromptWindow.Ask(this, "Huella del certificado",
            Ui.Format("Primera conexión con {0}:{1}.\n\n" +
                      "Introduzca la huella SHA-256 que muestra el equipo remoto en Configuración → Cuenta.\n" +
                      "Si no la tiene, conéctese por ID (LAN o relay) para obtenerla automáticamente.",
                host, port));

        if (string.IsNullOrWhiteSpace(text) || !SecureTransport.IsValidFingerprint(text))
            throw new InvalidOperationException("Conexión cancelada: falta una huella de certificado válida.");

        return SecureTransport.NormalizeFingerprint(text);
    }

    private void Host_Incoming(IncomingRequest req)
    {
        Dispatcher.Invoke(() =>
        {
            // Si ya hay una solicitud del mismo equipo, no se duplica el aviso.
            var existing = Application.Current.Windows.OfType<IncomingWindow>()
                .FirstOrDefault(w => w.RemoteId == req.RemoteId);
            if (existing is not null)
            {
                if (existing.IsAccepted)
                {
                    // Ya hay una sesión con ese equipo: esta conexión sobra.
                    req.Reject();
                    existing.Activate();
                    return;
                }

                // La anterior es un intento abandonado (P2P cancelado): se cierra.
                existing.Close();
            }

            // Una sola sesión remota a la vez: si ya hay una activa (saliente o
            // entrante aceptada), se rechaza la nueva solicitud.
            if (HasActiveRemoteSession())
            {
                req.Reject();
                App.Tray?.ShowBalloon("Conexión rechazada",
                    $"{req.RemoteAlias} ({FormatId(req.RemoteId)}) intentó conectarse, pero ya hay una sesión activa.");
                return;
            }

            AlertSound.IncomingRequest();

            if (ConfigStore.Config.NotifyInvitations)
            {
                App.Tray?.ShowBalloon("Solicitud de conexión",
                    $"{req.RemoteAlias} ({FormatId(req.RemoteId)}) quiere conectarse.");
            }

            var w = new IncomingWindow(req);
            if (IsVisible) w.Owner = this;
            // Al cerrarse (sesión terminada) se puede reanudar el sondeo de presencia.
            w.Closed += (_, _) =>
                Dispatcher.BeginInvoke(new Action(() => OnPresenceContextChanged(refresh: true)));
            w.Show();
        });
    }

    // ---------- Listas ----------

    private void FavoritesList_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (FavoritesList.SelectedItem is ListBoxItem item && item.Tag is Contact c)
            _ = ConnectAsync(c.Id);
    }

    private void RecentsList_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (RecentsList.SelectedItem is ListBoxItem item && item.Tag is RecentSession r)
            _ = ConnectAsync(r.Id);
    }

    private void DiscoveredList_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (DiscoveredList.SelectedItem is ListBoxItem item && item.Tag is PeerInfo p)
            _ = ConnectAsync(p.Id);
    }

    private async void RefreshDiscovery_Click(object sender, RoutedEventArgs e) => await RefreshDiscoveredAsync();

    private void ShowAllRecents_Click(object sender, RoutedEventArgs e) => TabRecent.IsChecked = true;

    private void AddFavorite_Click(object sender, RoutedEventArgs e) => OpenAddressBook_Click(sender, e);

    // ---------- Menú ----------

    private void OpenSettings_Click(object sender, RoutedEventArgs e)
    {
        MenuPopup.IsOpen = false;
        var w = new SettingsWindow { Owner = this };
        w.ShowDialog();
        UpdateStatus();
    }

    private void ChangePassword_Click(object sender, RoutedEventArgs e)
    {
        MenuPopup.IsOpen = false;
        var w = new PasswordWindow(PasswordWindow.Mode.Set) { Owner = this };
        w.ShowDialog();
    }

    private void OpenAddressBook_Click(object sender, RoutedEventArgs e)
    {
        MenuPopup.IsOpen = false;
        var w = new AddressBookWindow { Owner = this };
        w.ShowDialog();
        LoadFavorites();
    }

    private void RecordScreen_Click(object sender, RoutedEventArgs e)
    {
        MenuPopup.IsOpen = false;

        if (_screenRecorder is not null)
        {
            var file = _screenRecorder.Path;
            _screenRecorder.Dispose();
            _screenRecorder = null;
            RecordingBadge.Visibility = Visibility.Collapsed;
            Ui.Status(StatusBar, "Grabación guardada: " + file);
            return;
        }

        var monitors = ScreenCapturer.Monitors;
        var monitor = monitors.Count > 0 ? monitors[0] : null;
        if (monitor is null)
        {
            Ui.Alert(this, "No se encontró ningún monitor.", "MiDesk");
            return;
        }

        var directory = ConfigStore.Config.RecordingPath;
        Directory.CreateDirectory(directory);

        try
        {
            var root = Path.GetPathRoot(directory);
            if (!string.IsNullOrEmpty(root))
            {
                var drive = new DriveInfo(root);
                if (drive.AvailableFreeSpace < 200L * 1024 * 1024)
                {
                    Ui.Alert(this, "Espacio libre insuficiente (mínimo 200 MB).", "MiDesk");
                    return;
                }
            }
        }
        catch
        {
            // sin comprobación de espacio
        }

        var path = RecordingPaths.Build(directory, ConfigStore.Config.RecordingNamePrefix, "pantalla");

        try
        {
            _screenRecorder = new ScreenRecorder(path, monitor, ConfigStore.Config.Fps,
                message => Dispatcher.BeginInvoke(new Action(() => Ui.Status(StatusBar, message))),
                ConfigStore.Config.RecordScreenAudio, ConfigStore.Config.RecordScreenMicrophone,
                ConfigStore.Config.AudioRenderDevice, ConfigStore.Config.AudioCaptureDevice);
            RecordingBadge.Visibility = Visibility.Visible;
            Ui.Status(StatusBar, "Grabando pantalla…");
        }
        catch (Exception ex)
        {
            Ui.Alert(this, ex.Message, "MiDesk");
        }
    }

    protected override void OnClosed(EventArgs e)
    {
        _presenceTimer.Stop();
        if (ReferenceEquals(Instance, this)) Instance = null;
        App.Host.Incoming -= Host_Incoming;
        App.Host.SessionClosed -= OnHostSessionClosed;
        App.Relay.StatusChanged -= OnRelayStatusChanged;
        App.Relay.InvitationReceived -= OnInvitationReceived;
        App.Discovery.PeerSeen -= OnPeerSeen;
        System.Net.NetworkInformation.NetworkChange.NetworkAvailabilityChanged -= OnNetworkChanged;
        System.Net.NetworkInformation.NetworkChange.NetworkAddressChanged -= OnNetworkChanged;
        Microsoft.Win32.SystemEvents.PowerModeChanged -= OnPowerModeChanged;
        WakeReconnects();
        _screenRecorder?.Dispose();
        _screenRecorder = null;
        base.OnClosed(e);
    }

    private void Recordings_Click(object sender, RoutedEventArgs e)
    {
        MenuPopup.IsOpen = false;
        var window = new RecordingsWindow { Owner = this };
        window.ShowDialog();
    }

    private void ConnectionLog_Click(object sender, RoutedEventArgs e)
    {
        MenuPopup.IsOpen = false;
        var window = new ConnectionLogWindow { Owner = this };
        window.ShowDialog();
    }

    /// <summary>Conecta con un equipo y ejecuta una acción en la ventana de sesión.</summary>
    public void ConnectAsyncAndRun(string id, Action<SessionWindow> action) =>
        _ = ConnectAsync(id, onConnected: action);

    private void TransferHistory_Click(object sender, RoutedEventArgs e)
    {
        MenuPopup.IsOpen = false;
        var window = new TransferHistoryWindow(this) { Owner = this };
        window.ShowDialog();
    }

    private void ShareQr_Click(object sender, RoutedEventArgs e)
    {
        MenuPopup.IsOpen = false;
        var window = new QrWindow { Owner = this };
        window.ShowDialog();
    }

    private void Help_Click(object sender, RoutedEventArgs e)
    {
        MenuPopup.IsOpen = false;
        try { ManualService.Open(); }
        catch (Exception ex) { Ui.Alert(this, ex.Message, "Manual", MessageBoxButton.OK, MessageBoxImage.Warning); }
    }

    private void About_Click(object sender, RoutedEventArgs e)
    {
        MenuPopup.IsOpen = false;
        Ui.Alert(this,
            $"MiDesk {UpdateService.CurrentVersion}\nClon educativo inspirado en la estructura de AnyDesk.\n\n" +
            "Captura de pantalla, teclado y ratón por LAN o relay.\n" +
            "C# + WPF · .NET 11\n\n" +
            "Licencia MIT · © 2026 Juan Ramon Martin\nzerotools@hotmail.com",
            "Sobre MiDesk", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    private bool _updateChecking;

    private void CheckUpdates_Click(object sender, RoutedEventArgs e)
    {
        MenuPopup.IsOpen = false;
        _ = CheckUpdatesAsync(true);
    }

    /// <summary>
    /// Busca una versión nueva en GitHub y, si la hay, la descarga y ejecuta su
    /// instalador. En modo silencioso solo avisa cuando encuentra algo.
    /// </summary>
    private async Task CheckUpdatesAsync(bool interactive)
    {
        if (_updateChecking) return;
        _updateChecking = true;
        try
        {
            if (interactive) Ui.Status(StatusBar, "Buscando actualizaciones…");
            var info = await UpdateService.CheckAsync(CancellationToken.None);
            if (info is null)
            {
                if (interactive)
                    Ui.Alert(this, $"Tienes la última versión ({UpdateService.CurrentVersion}).",
                        "Actualizaciones", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            var notes = info.Notes.Trim();
            if (notes.Length > 600) notes = notes[..600] + "…";
            var message = $"Hay una versión nueva: {info.Version} (tienes {UpdateService.CurrentVersion})." +
                          (notes.Length > 0 ? "\n\n" + notes : "") +
                          "\n\n¿Descargarla e instalarla ahora?";
            if (Ui.Alert(this, message, "Actualización disponible",
                    MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
                return;

            Ui.Status(StatusBar, "Descargando actualización…");
            var progress = new Progress<int>(percent =>
            {
                if (!_exiting) Ui.Status(StatusBar, $"Descargando actualización… {percent} %");
            });
            var path = await UpdateService.DownloadAsync(info, progress, CancellationToken.None);
            if (UpdateService.IsPortable)
                UpdateService.RunPortableUpdate(path);
            else
                UpdateService.RunInstaller(path);
            ExitApplication();
        }
        catch (Exception ex)
        {
            Log.Write("Actualizaciones: " + ex.Message);
            if (interactive)
                Ui.Alert(this, "No se pudo comprobar o descargar la actualización:\n\n" + ex.Message,
                    "Actualizaciones", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            _updateChecking = false;
            // Si se sale sin actualizar (última versión, cancelado o error) la barra
            // vuelve a su estado normal en vez de quedarse en «Buscando…».
            if (interactive && !_exiting) UpdateStatus();
        }
    }

    private void Quit_Click(object sender, RoutedEventArgs e)
    {
        MenuPopup.IsOpen = false;
        ExitApplication();
    }

    public void ExitApplication()
    {
        _exiting = true;
        _presenceTimer.Stop();
        Application.Current.Shutdown();
    }

    public void ShowFromTray()
    {
        Show();
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
    }

    public void OpenSettings()
    {
        var window = new SettingsWindow { Owner = this };
        window.ShowDialog();
        UpdateStatus();
    }

    public void ToggleScreenRecording() => RecordScreen_Click(this, new RoutedEventArgs());

    protected override void OnClosing(CancelEventArgs e)
    {
        if (!_exiting)
        {
            e.Cancel = true;
            _presenceTimer.Stop();
            Hide();
            App.Tray?.ShowBalloon("MiDesk sigue en segundo plano",
                "Use el icono de la bandeja para volver a abrir MiDesk.");
            return;
        }

        base.OnClosing(e);
    }

    private void CopyId_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Clipboard.SetText(ConfigStore.Config.Id);
            Ui.Status(StatusBar, "ID copiado al portapapeles");
        }
        catch (Exception ex)
        {
            Log.Write("Portapapeles: " + ex.Message);
            Ui.Status(StatusBar, LocalizationService.Format("No se pudo copiar al portapapeles: {0}", ex.Message));
        }
    }

    private void LoadInvitations()
    {
        if (InvitationsList is null) return;
        InvitationsList.Items.Clear();
        var invitations = ConfigStore.LoadInvitations();
        InvitationsEmpty.Visibility = invitations.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        foreach (var invitation in invitations)
            InvitationsList.Items.Add(BuildInvitationItem(invitation));
        if (SentInvitationsList is not null)
        {
            SentInvitationsList.Items.Clear();
            foreach (var sent in ConfigStore.LoadSentInvitations())
            {
                var detail = string.IsNullOrWhiteSpace(sent.Text) ? "" : " · " + sent.Text;
                SentInvitationsList.Items.Add(
                    $"{FormatId(sent.ToId)} · {sent.SentAt:g}{detail}");
            }
        }
    }

    private ListBoxItem BuildInvitationItem(Invitation invitation)
    {
        var panel = new Grid { Margin = new Thickness(2) };
        panel.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        panel.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var texts = new StackPanel();
        texts.Children.Add(new TextBlock
        {
            Text = invitation.Display + (invitation.FromId.Length > 0 ? "  ·  ID " + FormatId(invitation.FromId) : ""),
            FontWeight = FontWeights.SemiBold
        });
        if (!string.IsNullOrWhiteSpace(invitation.Text))
        {
            texts.Children.Add(new TextBlock
            {
                Text = invitation.Text,
                TextWrapping = TextWrapping.Wrap,
                FontSize = 12,
                Margin = new Thickness(0, 4, 0, 0)
            });
        }
        texts.Children.Add(new TextBlock
        {
            Text = invitation.ReceivedAt.ToString("dd/MM/yyyy HH:mm"),
            FontSize = 11,
            Foreground = (Brush)FindResource("Muted"),
            Margin = new Thickness(0, 4, 0, 0)
        });
        Grid.SetColumn(texts, 0);
        panel.Children.Add(texts);

        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(12, 0, 0, 0)
        };
        var accept = new Button
        {
            Content = LocalizationService.T("Aceptar y conectar"),
            Style = (Style)FindResource("AccentBtn"),
            Margin = new Thickness(0, 0, 8, 0)
        };
        accept.Click += (_, _) => AcceptInvitation(invitation);
        var remove = new Button
        {
            Content = LocalizationService.T("Eliminar"),
            Style = (Style)FindResource("Btn")
        };
        remove.Click += (_, _) => RemoveInvitation(invitation);
        buttons.Children.Add(accept);
        buttons.Children.Add(remove);
        Grid.SetColumn(buttons, 1);
        panel.Children.Add(buttons);

        return new ListBoxItem { Content = panel, Tag = invitation };
    }

    private void OnInvitationReceived(Invitation invitation)
    {
        Dispatcher.BeginInvoke(() =>
        {
            var list = ConfigStore.LoadInvitations();
            if (list.Any(i => i.Id == invitation.Id)) return;
            list.Insert(0, invitation);
            if (list.Count > 100) list = list.Take(100).ToList();
            ConfigStore.SaveInvitations(list);
            LoadInvitations();
            Log.Write($"Invitación recibida de {invitation.FromId}.");

            if (ConfigStore.Config.NotifyInvitations)
            {
                App.Tray?.ShowBalloon("Invitación de " + invitation.Display,
                    string.IsNullOrWhiteSpace(invitation.Text)
                        ? "Quiere conectar con su equipo."
                        : invitation.Text);
            }
        });
    }

    private void AcceptInvitation(Invitation invitation)
    {
        RemoveInvitation(invitation);
        _ = ConnectAsync(invitation.FromId);
    }

    private void RemoveInvitation(Invitation invitation)
    {
        var list = ConfigStore.LoadInvitations();
        list.RemoveAll(i => i.Id == invitation.Id);
        ConfigStore.SaveInvitations(list);
        LoadInvitations();
    }

    private void CopyConnectionInfo()
    {
        var cfg = ConfigStore.Config;
        var relay = App.Relay.Enabled ? App.Relay.Endpoint : "(sin relay)";
        var text = $"Conéctate a mi equipo con MiDesk\n\nID: {FormatId(cfg.Id)}\n" +
                   $"{LocalizationService.T("Red local:")} {NetUtil.LocalIPv4()}:{cfg.ListenPort}\n" +
                   $"Relay: {relay}\n" +
                   $"{LocalizationService.T("Huella TLS:")} {SecureTransport.LocalFingerprint}";
        var copied = false;
        var copyError = "";
        try
        {
            Clipboard.SetText(text);
            copied = true;
        }
        catch (Exception ex)
        {
            Log.Write("Portapapeles: " + ex.Message);
            copyError = ex.Message;
        }

        var suffix = copied
            ? LocalizationService.T("(Texto copiado al portapapeles)")
            : LocalizationService.Format("No se pudo copiar al portapapeles: {0}", copyError);
        Ui.Alert(this, text + "\n\n" + suffix, "Invitar",
            MessageBoxButton.OK, MessageBoxImage.Information);
    }

    private async void Invite_Click(object sender, RoutedEventArgs e) => await InviteAsync();

    public async Task InviteAsync(string? presetId = null)
    {
        var dialog = new InviteWindow(presetId) { Owner = this };
        if (dialog.ShowDialog() != true) return;
        if (dialog.CopyConnectionInfo)
        {
            CopyConnectionInfo();
            return;
        }

        var cfg = ConfigStore.Config;
        Ui.Status(StatusBar, "Enviando invitación.");
        try
        {
            var sent = await App.Relay.SendInvitationAsync(cfg.Id, dialog.TargetId, cfg.Alias,
                dialog.Message, CancellationToken.None);
            if (sent)
            {
                var sentList = ConfigStore.LoadSentInvitations();
                sentList.Insert(0, new SentInvitation
                {
                    ToId = dialog.TargetId,
                    Text = dialog.Message,
                    SentAt = DateTime.Now
                });
                if (sentList.Count > 100) sentList = sentList.Take(100).ToList();
                ConfigStore.SaveSentInvitations(sentList);
                LoadInvitations();
                Ui.Status(StatusBar, "Invitación enviada.");
                Ui.Alert(this, $"Invitación enviada a {FormatId(dialog.TargetId)}.", "MiDesk",
                    MessageBoxButton.OK, MessageBoxImage.Information);
            }
            else
            {
                Ui.Status(StatusBar, "No se pudo enviar la invitación.");
                Ui.Alert(this,
                    "No se pudo enviar la invitación: el equipo no está conectado a ningún relay " +
                    "o no tiene una versión de MiDesk compatible.",
                    "MiDesk", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }
        catch (Exception ex)
        {
            Ui.Status(StatusBar, "No se pudo enviar la invitación.");
            Ui.Alert(this, "No se pudo enviar la invitación:\n\n" + ex.Message,
                "MiDesk", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    // ---------- Ventana sin borde: maximizar al área de trabajo ----------

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        HwndSource.FromHwnd(new WindowInteropHelper(this).Handle)?.AddHook(WindowProc);
    }

    /// <summary>
    /// Sin borde, Windows maximiza la ventana 7-8 px por fuera de la pantalla y se
    /// recorta la barra de estado. WM_GETMINMAXINFO la limita al área de trabajo.
    /// </summary>
    private IntPtr WindowProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        const int WmGetMinMaxInfo = 0x0024;
        if (msg != WmGetMinMaxInfo) return IntPtr.Zero;

        var info = Marshal.PtrToStructure<MinMaxInfo>(lParam);
        var monitor = MonitorFromWindow(hwnd, MonitorDefaultToNearest);
        if (monitor != IntPtr.Zero)
        {
            var monitorInfo = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
            if (GetMonitorInfo(monitor, ref monitorInfo))
            {
                var work = monitorInfo.Work;
                var full = monitorInfo.Monitor;
                info.MaxPosition.X = work.Left - full.Left;
                info.MaxPosition.Y = work.Top - full.Top;
                info.MaxSize.X = work.Right - work.Left;
                info.MaxSize.Y = work.Bottom - work.Top;
                handled = true;
            }
        }
        Marshal.StructureToPtr(info, lParam, true);
        return IntPtr.Zero;
    }

    private const uint MonitorDefaultToNearest = 2;

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);

    [DllImport("user32.dll")]
    private static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);

    [StructLayout(LayoutKind.Sequential)]
    private struct NativePoint
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MinMaxInfo
    {
        public NativePoint Reserved;
        public NativePoint MaxSize;
        public NativePoint MaxPosition;
        public NativePoint MinTrackSize;
        public NativePoint MaxTrackSize;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo
    {
        public int Size;
        public NativeRect Monitor;
        public NativeRect Work;
        public uint Flags;
    }
}
