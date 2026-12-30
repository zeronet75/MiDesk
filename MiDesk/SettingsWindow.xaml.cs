// Copyright (c) 2026 Juan Ramon Martin <zerotools@hotmail.com>
// Licencia MIT. Ver el fichero LICENSE en la raiz del proyecto.

using System.Windows;
using System.Windows.Controls;
using MiDesk.Services;
using NAudio.CoreAudioApi;
using WinForms = System.Windows.Forms;

namespace MiDesk;

public partial class SettingsWindow : Window
{
    private readonly AppConfig _cfg = ConfigStore.Config;
    private readonly CancellationTokenSource _closingCts = new();
    private bool _closed;
    private bool _rebuildingSidebar;
    private string _wolMac = "";
    private static readonly char[] RelaySeparators = { ',', ';', '\n' };

    private static readonly string[] LangItems = { "Español", "English" };
    private static readonly string[] ThemeItems = { "Oscuro", "Claro", "Usar la configuración del sistema" };
    private static readonly string[] ProxyItems = { "Reconocer automáticamente", "Desactivar proxy", "Determinar proxy" };
    private static readonly string[] AccessItems =
    {
        "Permitir siempre solicitudes de conexión",
        "Solo aceptar si la ventana de MiDesk está visible",
        "Rechazar siempre solicitudes de conexión"
    };
    private static readonly string[] QualityItems = { "De rápida reacción", "Equilibrado", "Fiel al original", "Conservar detalles", "Adaptativo" };
    private static readonly string[] ViewItems = { "Ajustar", "Estirar", "Tamaño original" };


    public SettingsWindow()
    {
        InitializeComponent();
        if (SearchPlaceholder is not null) SearchPlaceholder.Visibility = Visibility.Visible;
        BuildSidebar();
        Closing += (_, _) => ConfigStore.Save();
        Closed += (_, _) =>
        {
            _closed = true;
            try { _closingCts.Cancel(); } catch { }
        };
    }

    private bool IsAlive => !_closed && IsLoaded && IsVisible;

    private void BuildSidebar()
    {
        var selectedKey = (Sidebar.SelectedItem as ListBoxItem)?.Tag as string;
        _rebuildingSidebar = true;
        Sidebar.Items.Clear();

        AddSection("Aplicación",
            ("Interfaz de usuario", "ui"),
            ("Conexión", "conn"),
            ("Wake-On-LAN", "wol"),
            ("Grabación de pantalla", "screenrec"));

        AddSection("Seguridad",
            ("Acceso", "access"),
            ("Permisos", "perms"),
            ("Privacidad", "privacy"));

        AddSection("Sesión",
            ("Presentación", "display"),
            ("Sonido", "sound"),
            ("Grabación", "record"),
            ("Impresora", "printer"));

        AddSection("Cuenta",
            ("Cuenta y licencia", "account"));

        var pages = Sidebar.Items.OfType<ListBoxItem>().Where(i => i.Tag is string).ToList();
        var target = pages.FirstOrDefault(i => (string)i.Tag == selectedKey) ?? pages.FirstOrDefault();
        Sidebar.SelectedItem = target;
        _rebuildingSidebar = false;
        if (target?.Tag is string selected) RenderPage(selected);
        else ContentPanel.Children.Clear();
    }

    private void AddSection(string header, params (string Text, string Key)[] pages)
    {
        var filter = SearchBox?.Text?.Trim() ?? "";
        var matching = pages.Where(page =>
            filter.Length == 0 ||
            LocalizationService.T(page.Text).Contains(filter, StringComparison.OrdinalIgnoreCase) ||
            page.Text.Contains(filter, StringComparison.OrdinalIgnoreCase) ||
            page.Key.Contains(filter, StringComparison.OrdinalIgnoreCase)).ToArray();
        if (matching.Length == 0) return;

        AddHeader(header);
        foreach (var (text, key) in matching) AddPage(text, key);
    }

    private void AddHeader(string text)
    {
        Sidebar.Items.Add(new ListBoxItem
        {
            IsEnabled = false,
            IsHitTestVisible = false,
            Focusable = false,
            Content = new TextBlock
            {
                // En mayúsculas para que no se confunda con las páginas del menú.
                Text = LocalizationService.T(text).ToUpperInvariant(),
                FontSize = 10,
                FontWeight = FontWeights.SemiBold,
                // Mismo rojo que el icono de MiDesk: son etiquetas de sección, no entradas.
                Foreground = (System.Windows.Media.Brush)FindResource("Accent"),
                Margin = new Thickness(0, 12, 0, 1)
            }
        });
    }

    private void AddPage(string text, string key)
    {
        Sidebar.Items.Add(new ListBoxItem { Content = LocalizationService.T(text), Tag = key });
    }

    private void SearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (SearchBox is null) return;
        if (SearchPlaceholder is not null)
            SearchPlaceholder.Visibility = string.IsNullOrEmpty(SearchBox.Text)
                ? Visibility.Visible
                : Visibility.Collapsed;
        if (!IsInitialized) return;
        BuildSidebar();
    }

    private void Sidebar_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_rebuildingSidebar) return;
        if (Sidebar.SelectedItem is not ListBoxItem item || item.Tag is not string key) return;
        RenderPage(key);
    }

    private void RenderPage(string key)
    {
        ContentPanel.Children.Clear();
        switch (key)
        {
            case "ui": BuildUi(); break;
            case "conn": BuildConnection(); break;
            case "wol": BuildWol(); break;
            case "screenrec": BuildScreenRecording(); break;
            case "access": BuildAccess(); break;
            case "perms": BuildPermissions(); break;
            case "privacy": BuildPrivacy(); break;
            case "display": BuildDisplay(); break;
            case "sound": BuildSound(); break;
            case "record": BuildRecord(); break;
            case "printer": BuildPrinter(); break;
            case "account": BuildAccount(); break;
        }
    }

    // ---------- Constructores de página ----------

    private void BuildUi()
    {
        PageTitle("Interfaz de usuario");

        Section("General");
        Combo("Idioma", LangItems,
            () => _cfg.Language == "en" ? "English" : "Español",
            v =>
            {
                _cfg.Language = v == "English" ? "en" : "es";
                LocalizationService.SetLanguage(_cfg.Language);
                App.Tray?.RefreshMenu();
                BuildSidebar();
            });
        Combo("Tema", ThemeItems,
            () => _cfg.Theme switch
            {
                "claro" => "Claro",
                "sistema" => "Usar la configuración del sistema",
                _ => "Oscuro"
            },
            v =>
            {
                _cfg.Theme = v switch
                {
                    "Claro" => "claro",
                    "Usar la configuración del sistema" => "sistema",
                    _ => "oscuro"
                };
                ThemeService.Apply(_cfg.Theme);
            });

        Section("Diversos");
        Check("Mostrar notificaciones sobre invitaciones a sesiones entrantes",
            () => _cfg.NotifyInvitations, v => _cfg.NotifyInvitations = v);
        Check("Buscar actualizaciones al iniciar el programa",
            () => _cfg.CheckUpdates, v => _cfg.CheckUpdates = v);
        Check("Incluir versiones beta al buscar actualizaciones",
            () => _cfg.BetaChannel, v => _cfg.BetaChannel = v);
        Check("Avisar de mensajes de chat nuevos (sonido y globo si la sesión no tiene foco)",
            () => _cfg.NotifyChat, v => _cfg.NotifyChat = v);
        Check("Cerrar automáticamente la ventana Aceptar al terminar las conexiones",
            () => _cfg.CloseIncomingOnDisconnect, v => _cfg.CloseIncomingOnDisconnect = v);

        Section("Lista de capturas de pantalla");
        Text("Ruta", () => _cfg.ScreenshotPath, v => _cfg.ScreenshotPath = v);
        Button("Seleccionar carpeta…", () =>
        {
            using var dlg = new WinForms.FolderBrowserDialog();
            if (dlg.ShowDialog() == WinForms.DialogResult.OK)
            {
                _cfg.ScreenshotPath = dlg.SelectedPath;
                if (!_closed) Rebuild();
            }
        });
    }

    private void BuildConnection()
    {
        PageTitle("Conexión");

        Section("General");
        Check("Permitir conexiones directas", () => _cfg.AllowDirect, v => _cfg.AllowDirect = v);
        Note("Si se desmarca, este equipo ni publica su candidato P2P ni intenta la conexión " +
             "directa: todas las sesiones van por relay. Reinicie MiDesk tras cambiarlo.");
        Text("Puerto local (para conexiones entrantes)", () => _cfg.ListenPort.ToString(),
            v => { if (int.TryParse(v, out var p) && p is > 0 and < 65536) _cfg.ListenPort = p; });
        Note("Si cambia el puerto, reinicie MiDesk para que el host vuelva a escuchar.");

        Section("Relay (conexiones por internet)");
        Text("Servidor relay (host o IP)", () => _cfg.RelayHost, v => _cfg.RelayHost = v.Trim());
        Text("Puerto del relay", () => _cfg.RelayPort.ToString(),
            v => { if (int.TryParse(v, out var p) && p is > 0 and < 65536) _cfg.RelayPort = p; });
        Text("Relays adicionales (host:puerto, separados por comas)", () => _cfg.ExtraRelays,
            v => _cfg.ExtraRelays = v.Trim());
        Check("Usar relay cuando el equipo no esté en la red local", () => _cfg.UseRelay, v => _cfg.UseRelay = v);
        Note("El relay permite conectar dos equipos por ID a través de internet. " +
             "El equipo se registra en el relay principal y en los adicionales; al conectar se " +
             "prueba cada uno hasta encontrar al otro equipo. La casilla del VPS se aplica al momento; " +
             "si edita la lista a mano, reinicie MiDesk.");

        Check("Compartir este equipo como relay para mis contactos", () => _cfg.ShareRelay,
            v => _cfg.ShareRelay = v);
        Text("Puerto que comparte este equipo", () => _cfg.ShareRelayPort.ToString(),
            v => { if (int.TryParse(v, out var p) && p is > 0 and < 65536) _cfg.ShareRelayPort = p; });
        Note("Compartir el equipo es opcional y explícito: hay que instalar el servicio del relay " +
             "y abrir el puerto en el router (necesita IP pública; no funciona tras CGNAT). " +
             "El resto de equipos deben añadir este relay en «Relays adicionales» con el formato " +
             "host:puerto. Si este equipo se apaga, los demás caen al siguiente relay de su lista.");

        // Endpoint público para los contactos: si el puerto compartido es el del relay
        // configurado, el nombre del relay ya es la dirección pública (DDNS o IP fija).
        var shareHost = !string.IsNullOrWhiteSpace(_cfg.P2pPublicIp)
            ? _cfg.P2pPublicIp
            : !string.IsNullOrWhiteSpace(_cfg.RelayHost) && _cfg.ShareRelayPort == _cfg.RelayPort
                ? _cfg.RelayHost
                : NetUtil.LocalIPv4();
        Note("Endpoint para sus contactos: " + $"{shareHost}:{_cfg.ShareRelayPort}");

        Section("Relay del VPS (Clouding)");
        Text("Endpoint del VPS", () => _cfg.VpsRelay, v => _cfg.VpsRelay = v.Trim());
        Text("Nombre del servidor en Clouding", () => _cfg.VpsServerName, v => _cfg.VpsServerName = v.Trim());
        Check("Usar este relay como respaldo", () => HasVpsRelay(), v => SetVpsRelay(v));
        Note("La casilla añade o quita el endpoint de «Relays adicionales» y reconecta los relays " +
             "al momento. Archivar el VPS deja de cobrar RAM y CPU (solo disco) y la IP se conserva; " +
             "el relay no responde mientras está archivado.");
        Note("Clave API de Clouding: " + (CloudingVps.HasKey
            ? "configurada en este equipo (solo lectura; se gestiona en la web de Clouding)."
            : "no configurada. Sin ella el relay se puede usar, pero no archivar ni desarchivar."));
        Button("Comprobar estado del VPS", () => _ = CheckVpsAsync());
        Button("Archivar VPS", () => _ = ArchiveVpsAsync());
        Button("Desarchivar VPS y usarlo", () => _ = UnarchiveVpsAsync());

        Section("HTTP-Proxy");
        Combo("Modo de proxy", ProxyItems,
            () => _cfg.ProxyMode switch
            {
                "off" => "Desactivar proxy",
                "manual" => "Determinar proxy",
                _ => "Reconocer automáticamente"
            },
            v => _cfg.ProxyMode = v.StartsWith("Desactivar") ? "off" : v.StartsWith("Determinar") ? "manual" : "auto");
        Text("Servidor proxy", () => _cfg.ProxyServer, v => _cfg.ProxyServer = v.Trim());
        Text("Puerto proxy", () => _cfg.ProxyPort.ToString(),
            v => { if (int.TryParse(v, out var p) && p is > 0 and < 65536) _cfg.ProxyPort = p; });
        Text("Usuario proxy", () => _cfg.ProxyUser, v => _cfg.ProxyUser = v.Trim());
        Password("Contraseña proxy", () => _cfg.ProxyPassword, v => _cfg.ProxyPassword = v);
        Note("Se usa CONNECT con negociación automática: NTLMv2 si el proxy lo ofrece y Basic en caso contrario.");

        Section("P2P directo");
        Check("Abrir el puerto directo con UPnP (si el router lo permite)",
            () => _cfg.P2pUpnp, v => _cfg.P2pUpnp = v);
        Note("Si el router no lo permite, se usará el relay. El mapeo se elimina al salir.");
        Text("IP pública para P2P (opcional)", () => _cfg.P2pPublicIp, v => _cfg.P2pPublicIp = v.Trim(),
            "Se detecta con STUN si se deja vacía");
    }

    // ---------- Relay del VPS (Clouding) ----------

    private List<string> RelayList() =>
        (_cfg.ExtraRelays ?? "").Split(RelaySeparators, StringSplitOptions.RemoveEmptyEntries)
            .Select(x => x.Trim())
            .Where(x => x.Length > 0)
            .ToList();

    private bool HasVpsRelay() =>
        RelayList().Any(x => string.Equals(x, _cfg.VpsRelay, StringComparison.OrdinalIgnoreCase));

    private void SetVpsRelay(bool enabled)
    {
        var list = RelayList();
        list.RemoveAll(x => string.Equals(x, _cfg.VpsRelay, StringComparison.OrdinalIgnoreCase));
        if (enabled) list.Add(_cfg.VpsRelay);
        _cfg.ExtraRelays = string.Join(", ", list);
        _ = ReloadRelaysAsync();
    }

    private static async Task ReloadRelaysAsync()
    {
        try { await App.Relay.ReloadAsync(); }
        catch (Exception ex) { Log.Write("Relay recarga: " + ex.Message); }
    }

    private async Task CheckVpsAsync()
    {
        if (_closed) return;
        var ct = _closingCts.Token;
        try
        {
            var state = await CloudingVps.GetAsync(_cfg.VpsServerName, ct);
            if (!IsAlive) return;
            Ui.Alert(this, state is null
                    ? $"No encuentro el servidor «{_cfg.VpsServerName}» en la cuenta de Clouding."
                    : $"{state.Name}\n\nEstado: {state}\nIP: {state.Ip}",
                "Clouding");
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            if (IsAlive) Ui.Alert(this, ex.Message, "Clouding", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private async Task ArchiveVpsAsync()
    {
        if (_closed) return;
        if (!CloudingVps.HasKey)
        {
            if (IsAlive)
                Ui.Alert(this, "No hay clave API de Clouding en este equipo.", "Clouding",
                    MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        if (MessageBox.Show(this,
                "¿Archivar el VPS?\n\nDejará de responder como relay y solo se facturará el disco. " +
                "La IP pública se conserva.",
                "MiDesk", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
            return;

        var ct = _closingCts.Token;
        try
        {
            var current = await CloudingVps.GetAsync(_cfg.VpsServerName, ct);
            if (current?.Archived == true)
            {
                if (HasVpsRelay()) SetVpsRelay(false);
                if (IsAlive) Ui.Alert(this, "El VPS ya estaba archivado.", "Clouding");
                return;
            }

            await CloudingVps.ArchiveAsync(_cfg.VpsServerName, ct);
            var state = await CloudingVps.WaitAsync(_cfg.VpsServerName, archived: true,
                TimeSpan.FromMinutes(4), null, ct);

            if (state?.Archived == true)
            {
                if (HasVpsRelay()) SetVpsRelay(false);
                if (!IsAlive) return;
                Ui.Alert(this, "VPS archivado. Solo se factura el disco y la IP se conserva.",
                    "Clouding");
                Rebuild();
            }
            else if (IsAlive)
            {
                Ui.Alert(this, "No se pudo confirmar el archivado. Revisa el panel de Clouding.",
                    "Clouding", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            if (IsAlive) Ui.Alert(this, ex.Message, "Clouding", MessageBoxButton.OK, MessageBoxImage.Warning);
            else Log.Write("Clouding (archivar): " + ex.Message);
        }
    }

    private async Task UnarchiveVpsAsync()
    {
        if (_closed) return;
        if (!CloudingVps.HasKey)
        {
            if (IsAlive)
                Ui.Alert(this, "No hay clave API de Clouding en este equipo.", "Clouding",
                    MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        var ct = _closingCts.Token;
        try
        {
            var current = await CloudingVps.GetAsync(_cfg.VpsServerName, ct);
            if (current is { Archived: true })
            {
                await CloudingVps.UnarchiveAsync(_cfg.VpsServerName, ct);
                var state = await CloudingVps.WaitAsync(_cfg.VpsServerName, archived: false,
                    TimeSpan.FromMinutes(8), null, ct);
                if (state?.Active != true)
                {
                    if (IsAlive)
                        Ui.Alert(this, "El VPS no llegó a estado activo. Revisa el panel de Clouding.",
                            "Clouding", MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }
            }

            SetVpsRelay(true);
            if (!IsAlive) return;
            Rebuild();
            Ui.Alert(this, "VPS activo y añadido como relay de respaldo.", "Clouding");
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            if (IsAlive) Ui.Alert(this, ex.Message, "Clouding", MessageBoxButton.OK, MessageBoxImage.Warning);
            else Log.Write("Clouding (desarchivar): " + ex.Message);
        }
    }

    private void BuildWol()
    {
        PageTitle("Wake-On-LAN");

        Section("Activar otro equipo");
        Text("Dirección MAC del equipo remoto", () => _wolMac, v => _wolMac = v.Trim(), "AABBCCDDEEFF");
        Note("Introduzca la MAC y pulse el botón para enviar el paquete mágico en la red local.");
        Button("Enviar Wake-On-LAN", () =>
        {
            var mac = _wolMac.Trim();
            if (mac.Length == 0)
            {
                mac = PromptWindow.Ask(this, LocalizationService.T("Dirección MAC"),
                    LocalizationService.T("Introduzca la dirección MAC del equipo remoto:"),
                    "AABBCCDDEEFF") ?? "";
                mac = mac.Trim();
            }
            if (mac.Length == 0)
            {
                Ui.Alert(this, "Introduzca una dirección MAC.", "MiDesk");
                return;
            }
            try
            {
                WakeOnLan.Send(mac);
                Ui.Alert(this, "Paquete mágico enviado.", "MiDesk");
            }
            catch (Exception ex)
            {
                Ui.Alert(this, ex.Message, "MiDesk");
            }
        });
        Note("El equipo remoto debe tener Wake-On-LAN habilitado en la BIOS y en la tarjeta de red.");
    }

    private void BuildScreenRecording()
    {
        PageTitle("Grabación de pantalla");
        Section("General");
        Check("Activar la función de grabación de pantalla", () => _cfg.RecordOutgoing, v => _cfg.RecordOutgoing = v);
        Text("Ruta de grabación", () => _cfg.RecordingPath, v => _cfg.RecordingPath = v);
        Button("Seleccionar carpeta…", () =>
        {
            using var dlg = new WinForms.FolderBrowserDialog();
            if (dlg.ShowDialog() == WinForms.DialogResult.OK)
            {
                _cfg.RecordingPath = dlg.SelectedPath;
                if (!_closed) Rebuild();
            }
        });

        Section("Audio");
        Check("Incluir el sonido del sistema (loopback)",
            () => _cfg.RecordScreenAudio, v => _cfg.RecordScreenAudio = v);
        Check("Incluir el micrófono (mezclado)",
            () => _cfg.RecordScreenMicrophone, v => _cfg.RecordScreenMicrophone = v);
        Note("Se usa el dispositivo elegido en Audio. Si no hay ninguno disponible, el vídeo se graba sin pista de audio.");
    }

    private void BuildAccess()
    {
        PageTitle("Acceso");

        Section("Acceso no vigilado");
        Button("Cambiar la contraseña…", () =>
        {
            var w = new PasswordWindow(PasswordWindow.Mode.Set) { Owner = this };
            w.ShowDialog();
            if (!_closed) Rebuild();
        });
        Check("Permitir el acceso no vigilado (sin confirmación)",
            () => _cfg.Unattended, v => _cfg.Unattended = v);
        if (string.IsNullOrEmpty(_cfg.PasswordHash))
            Note("No hay contraseña configurada: el acceso no vigilado permanecerá desactivado.");

        Section("Autenticación de dos factores (TOTP)");
        Check("Exigir un código de 6 dígitos además de la contraseña",
            () => _cfg.TwoFactorEnabled,
            value =>
            {
                _cfg.TwoFactorEnabled = value;
                if (value && string.IsNullOrEmpty(_cfg.TwoFactorSecret))
                    _cfg.TwoFactorSecret = TotpService.NewSecret();
            });
        PasswordReadOnly("Secreto (base32)", () => _cfg.TwoFactorSecret);
        Button("Regenerar secreto", () =>
        {
            _cfg.TwoFactorSecret = TotpService.NewSecret();
            _cfg.TwoFactorEnabled = true;
            Rebuild();
        });
        Button("Copiar secreto", () =>
            CopyToClipboard(_cfg.TwoFactorSecret,
                "Secreto copiado. Añádalo a su aplicación de autenticación."));
        Note("Añada el secreto a Google Authenticator, Authy u otra app TOTP. " +
             "El código se pedirá al conectar.");

        Section("Modo de acceso");
        Combo("Solicitudes de conexión",
            AccessItems,
            () => _cfg.AccessMode switch
            {
                "never" => "Rechazar siempre solicitudes de conexión",
                "visible" => "Solo aceptar si la ventana de MiDesk está visible",
                _ => "Permitir siempre solicitudes de conexión"
            },
            v => _cfg.AccessMode = v.StartsWith("Rechazar") ? "never" : v.StartsWith("Solo") ? "visible" : "always");

        Section("IDs de confianza");
        Text("IDs sin ventana de aceptación (separados por comas)", () => _cfg.TrustedIds,
            v => _cfg.TrustedIds = v.Trim());
        Note("Estos IDs pueden conectarse sin la ventana de aceptación. Si hay contraseña o 2FA, se siguen pidiendo. También puede marcar contactos como confiables en la libreta. Tras varios intentos fallidos de contraseña se aplica una espera progresiva y un bloqueo temporal.");

        Section("Sesión");
        Text("Puerto del proxy SOCKS5 de la sesión", () => _cfg.SocksPort.ToString(),
            v => { if (int.TryParse(v, out var p) && p is > 0 and < 65536) _cfg.SocksPort = p; });
        Note("Con una sesión abierta, «Acciones → Proxy SOCKS5» levanta un proxy local " +
             "(solo 127.0.0.1) que envía el tráfico del programa que lo use por el túnel " +
             "cifrado hasta la red del otro equipo. No es una VPN de nivel IP: no instala " +
             "adaptadores ni cambia rutas. Necesita el permiso «Permitir crear túneles TCP».");
        Check("Bloquear el puesto de trabajo al finalizar la sesión",
            () => _cfg.LockAtEnd, v => _cfg.LockAtEnd = v);
        Check("Iniciar MiDesk con Windows", () => _cfg.StartWithWindows, value =>
        {
            _cfg.StartWithWindows = value;
            try { StartupService.SetEnabled(value); } catch { }
        });
    }

    private void BuildPermissions()
    {
        PageTitle("Permisos");
        Section("Autorizaciones estándar");
        Note("Otros usuarios de MiDesk pueden…");
        foreach (var (key, label) in Permissions.All)
            Check(label, () => _cfg.DefaultPermissions.Get(key), v => _cfg.DefaultPermissions.Set(key, v));
    }

    private void BuildPrivacy()
    {
        PageTitle("Privacidad");
        Section("Modo privacidad");
        Check("Permitir habilitar el modo privacidad",
            () => _cfg.DefaultPermissions.Privacy, v => _cfg.DefaultPermissions.Privacy = v);
        Note("El modo privacidad cubre las pantallas locales con una capa negra que no se captura ni roba la entrada; el usuario local puede desactivarlo con el botón visible.");
    }

    private void BuildDisplay()
    {
        PageTitle("Presentación");

        Section("Calidad");
        Combo("Calidad de imagen",
            QualityItems,
            () => _cfg.Quality switch
            {
                "fast" => "De rápida reacción",
                "best" => "Fiel al original",
                "lossless" => "Conservar detalles",
                "adaptive" => "Adaptativo",
                _ => "Equilibrado"
            },
            v =>
            {
                _cfg.AdaptiveQuality = v == "Adaptativo";
                switch (v)
                {
                    case "De rápida reacción": _cfg.Quality = "fast"; _cfg.Fps = 20; _cfg.JpegQuality = 40; break;
                    case "Fiel al original": _cfg.Quality = "best"; _cfg.Fps = 10; _cfg.JpegQuality = 80; break;
                    case "Conservar detalles": _cfg.Quality = "lossless"; _cfg.Fps = 6; _cfg.JpegQuality = 90; break;
                    case "Adaptativo": _cfg.Quality = "adaptive"; _cfg.Fps = 15; _cfg.JpegQuality = 70; break;
                    default: _cfg.Quality = "balanced"; _cfg.Fps = 15; _cfg.JpegQuality = 60; break;
                }
            });

        Text("Fotogramas por segundo (1-30)", () => _cfg.Fps.ToString(),
            v => { if (int.TryParse(v, out var n)) _cfg.Fps = Math.Clamp(n, 1, 30); });
        Text("Calidad JPEG (10-95)", () => _cfg.JpegQuality.ToString(),
            v => { if (int.TryParse(v, out var n)) _cfg.JpegQuality = Math.Clamp(n, 10, 95); });

        Section("Vista");
        Combo("Modo de visualización", ViewItems,
            () => _cfg.ViewMode switch
            {
                "fill" => "Estirar",
                "original" => "Tamaño original",
                _ => "Ajustar"
            },
            v => _cfg.ViewMode = v == "Estirar" ? "fill" : v == "Tamaño original" ? "original" : "stretch");
        Check("Mostrar el cursor del ordenador remoto", () => _cfg.ShowRemoteCursor, v => _cfg.ShowRemoteCursor = v);
        Check("Compartir el portapapeles", () => _cfg.ClipboardSync, v => _cfg.ClipboardSync = v);
        Check("Transferir las teclas rápidas", () => _cfg.SuppressKeys, v => _cfg.SuppressKeys = v);
    }

    private void BuildSound()
    {
        PageTitle("Sonido");
        Section("Transmisión");
        Check("Activar la transmisión de sonido", () => _cfg.TransmitSound, v => _cfg.TransmitSound = v);
        Check("Micrófono", () => _cfg.Microphone, v => _cfg.Microphone = v);

        Section("Dispositivos");
        DeviceCombo("Salida del sistema (loopback)", DataFlow.Render,
            () => _cfg.AudioRenderDevice, value => _cfg.AudioRenderDevice = value);
        DeviceCombo("Micrófono", DataFlow.Capture,
            () => _cfg.AudioCaptureDevice, value => _cfg.AudioCaptureDevice = value);
    }

    private void BuildRecord()
    {
        PageTitle("Grabación");
        Section("Sesiones");
        Check("Grabar las sesiones entrantes", () => _cfg.RecordIncoming, v => _cfg.RecordIncoming = v);
        Check("Grabar las sesiones salientes", () => _cfg.RecordOutgoing, v => _cfg.RecordOutgoing = v);
        Text("Ruta", () => _cfg.RecordingPath, v => _cfg.RecordingPath = v);
        Text("Prefijo del nombre de archivo", () => _cfg.RecordingNamePrefix, v => _cfg.RecordingNamePrefix = v.Trim());
        Text("Borrar grabaciones con más de (días; 0 = no borrar)",
            () => _cfg.KeepRecordingsDays.ToString(),
            v =>
            {
                if (int.TryParse(v, out var days)) _cfg.KeepRecordingsDays = Math.Max(0, days);
            });
        Note("El nombre final será <prefijo>_sesion_AAAAMMDD_HHMMSS.mp4. " +
             "Los caracteres no válidos para nombres de archivo se eliminan.");
    }

    private void BuildPrinter()
    {
        PageTitle("Impresora");

        Section("Impresora virtual (carpeta vigilada)");
        Check("Enviar a imprimir lo que aparezca en la carpeta durante la sesión",
            () => _cfg.PrintWatchEnabled, v => _cfg.PrintWatchEnabled = v);
        Text("Carpeta", () => _cfg.PrintWatchFolder, v => _cfg.PrintWatchFolder = v.Trim());
        Button("Elegir carpeta…", () =>
        {
            using var dlg = new WinForms.FolderBrowserDialog();
            if (dlg.ShowDialog() == WinForms.DialogResult.OK)
            {
                _cfg.PrintWatchFolder = dlg.SelectedPath;
                _cfg.PrintWatchEnabled = true;
                ConfigStore.Save();
                if (!_closed) Rebuild();
            }
        });

        Section("Impresora de Windows");
        var installed = VirtualPrinterService.IsInstalled;
        var installedPort = VirtualPrinterService.InstalledPort;
        var expectedPort = VirtualPrinterService.ResolvePort(_cfg.PrintWatchFolder);
        if (installed)
        {
            Note($"Estado: instalada como «{VirtualPrinterService.PrinterName}» (driver " +
                 $"«{VirtualPrinterService.DriverName}»).\nPuerto actual: {installedPort}");
            if (!string.Equals(installedPort, expectedPort, StringComparison.OrdinalIgnoreCase))
            {
                Note("El puerto de la impresora no coincide con la carpeta actual. " +
                     "Pulse «Instalar / actualizar impresora virtual» para actualizarla.");
            }
        }
        else
        {
            Note("Estado: no instalada. Al instalarla aparecerá «" +
                 VirtualPrinterService.PrinterName + "» en la lista de impresoras de Windows.");
        }

        Button(installed ? "Instalar / actualizar impresora virtual" : "Instalar impresora virtual", () =>
        {
            try
            {
                var folder = VirtualPrinterService.ResolveFolder(_cfg.PrintWatchFolder);
                VirtualPrinterService.Install(folder);
                _cfg.PrintWatchFolder = folder;
                _cfg.PrintWatchEnabled = true;
                ConfigStore.Save();
                Rebuild();
                Ui.Alert(this,
                    "Impresora virtual instalada.\n\nAl imprimir en «" +
                    VirtualPrinterService.PrinterName + "» se creará un PDF en la carpeta vigilada " +
                    "y, durante una sesión, se enviará al equipo remoto para imprimirlo en su " +
                    "impresora predeterminada.\n\nEl host debe conceder el permiso «Permitir imprimir».",
                    "MiDesk", MessageBoxButton.OK, MessageBoxImage.Information);
            }
            catch (OperationCanceledException)
            {
                // UAC cancelado: no se cambia nada
            }
            catch (Exception ex)
            {
                Ui.Alert(this, "No se pudo instalar la impresora virtual:\n\n" + ex.Message,
                    "MiDesk", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        });

        if (installed)
        {
            Button("Quitar impresora virtual", () =>
            {
                if (Ui.Alert(this,
                        "Se quitará la impresora «" + VirtualPrinterService.PrinterName +
                        "» de Windows. La carpeta vigilada no se borra.",
                        "MiDesk", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
                    return;
                try
                {
                    VirtualPrinterService.Remove();
                    ConfigStore.Save();
                    Rebuild();
                    Ui.Alert(this, "Impresora virtual retirada.", "MiDesk",
                        MessageBoxButton.OK, MessageBoxImage.Information);
                }
                catch (OperationCanceledException)
                {
                    // UAC cancelado
                }
                catch (Exception ex)
                {
                    Ui.Alert(this, "No se pudo quitar la impresora virtual:\n\n" + ex.Message,
                        "MiDesk", MessageBoxButton.OK, MessageBoxImage.Warning);
                }
            });
        }

        Note("La impresora virtual usa el driver firmado de Windows «Microsoft Print To PDF» y un " +
             "puerto local que escribe el PDF en la carpeta vigilada; no requiere drivers propios. " +
             "MiDesk enviará cada documento al equipo remoto durante la sesión y allí se imprimirá " +
             "en su impresora predeterminada. Los enviados se mueven a la subcarpeta «Enviados». " +
             "Instalar o quitar la impresora pide permisos de administrador.");
    }

    private void BuildAccount()
    {
        PageTitle("Cuenta y licencia");
        Section("Identidad");
        TextReadOnly("ID de MiDesk", () => _cfg.Id);
        Text("Alias", () => _cfg.Alias, v => _cfg.Alias = v.Trim());
        Button("Copiar ID", () =>
            CopyToClipboard(_cfg.Id, "ID copiado al portapapeles."));

        TextReadOnly("Huella TLS (SHA-256)", () => SecureTransport.LocalFingerprint);
        Button("Copiar huella TLS", () =>
            CopyToClipboard(SecureTransport.LocalFingerprint, "Huella copiada al portapapeles."));
        Note("Esta huella identifica el certificado de este equipo. El invitado la exige al conectar; " +
             "si cambia, debe volver a confiar en el equipo.");

        Button("Olvidar huellas de equipos…", () =>
        {
            if (Ui.Alert(this,
                    "Se borrarán las huellas TLS guardadas. La próxima conexión volverá a pedir confirmación.",
                    "MiDesk", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
                return;
            KnownHosts.Clear();
            Ui.Alert(this, "Huellas olvidadas.", "MiDesk");
        });

        Section("Licencia");
        Note("Sin licencia: uso libre, sin límites de tiempo ni de funciones. " +
             "No incluye la red global de relays de AnyDesk; use su propio servidor relay.");
        Note($"Relay: {(App.Relay.Enabled ? App.Relay.Endpoint : "no configurado")} · " +
             $"{(App.Relay.Connected ? "conectado" : "desconectado")}");
    }

    // ---------- Helpers ----------

    private void PageTitle(string text) =>
        ContentPanel.Children.Add(new TextBlock
        {
            Text = LocalizationService.T(text),
            Style = (Style)FindResource("H1"),
            Margin = new Thickness(0, 0, 0, 10)
        });

    private void Section(string text)
    {
        ContentPanel.Children.Add(new TextBlock
        {
            Text = LocalizationService.T(text),
            Style = (Style)FindResource("H2"),
            Margin = new Thickness(0, 16, 0, 6)
        });
        ContentPanel.Children.Add(new Border { Style = (Style)FindResource("Sep"), Margin = new Thickness(0, 0, 0, 10) });
    }

    private void Note(string text) =>
        ContentPanel.Children.Add(new TextBlock
        {
            Text = LocalizationService.T(text),
            Style = (Style)FindResource("Hint"),
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 4, 0, 10)
        });

    private void Check(string label, Func<bool> get, Action<bool> set)
    {
        var cb = new CheckBox
        {
            Content = LocalizationService.T(label),
            Style = (Style)FindResource("Chk"),
            IsChecked = get(),
            Margin = new Thickness(0, 0, 0, 8)
        };
        cb.Checked += (_, _) => set(true);
        cb.Unchecked += (_, _) => set(false);
        ContentPanel.Children.Add(cb);
    }

    private void Text(string label, Func<string> get, Action<string> set, string? placeholder = null)
    {
        var panel = new StackPanel { Margin = new Thickness(0, 0, 0, 10) };
        panel.Children.Add(new TextBlock
        {
            Text = LocalizationService.T(label),
            Style = (Style)FindResource("Hint"),
            Margin = new Thickness(0, 0, 0, 4)
        });
        var tb = new TextBox { Text = get(), Style = (Style)FindResource("Tb") };
        if (placeholder is not null) tb.ToolTip = placeholder;
        tb.TextChanged += (_, _) => set(tb.Text);
        panel.Children.Add(tb);
        ContentPanel.Children.Add(panel);
    }

    private void TextReadOnly(string label, Func<string> get)
    {
        var panel = new StackPanel { Margin = new Thickness(0, 0, 0, 10) };
        panel.Children.Add(new TextBlock
        {
            Text = LocalizationService.T(label),
            Style = (Style)FindResource("Hint"),
            Margin = new Thickness(0, 0, 0, 4)
        });
        panel.Children.Add(new TextBox { Text = get(), Style = (Style)FindResource("Tb"), IsReadOnly = true });
        ContentPanel.Children.Add(panel);
    }

    private void Password(string label, Func<string> get, Action<string> set)
    {
        var panel = new StackPanel { Margin = new Thickness(0, 0, 0, 10) };
        panel.Children.Add(new TextBlock
        {
            Text = LocalizationService.T(label),
            Style = (Style)FindResource("Hint"),
            Margin = new Thickness(0, 0, 0, 4)
        });
        var box = CreatePasswordBox();
        box.Password = get();
        box.PasswordChanged += (_, _) => set(box.Password);
        panel.Children.Add(box);
        ContentPanel.Children.Add(panel);
    }

    private void PasswordReadOnly(string label, Func<string> get)
    {
        var panel = new StackPanel { Margin = new Thickness(0, 0, 0, 10) };
        panel.Children.Add(new TextBlock
        {
            Text = LocalizationService.T(label),
            Style = (Style)FindResource("Hint"),
            Margin = new Thickness(0, 0, 0, 4)
        });
        var box = CreatePasswordBox();
        box.Password = get();
        box.IsHitTestVisible = false;
        box.Focusable = false;
        panel.Children.Add(box);
        ContentPanel.Children.Add(panel);
    }

    private PasswordBox CreatePasswordBox() => new()
    {
        Background = (Brush)FindResource("Panel2"),
        Foreground = (Brush)FindResource("Text"),
        BorderBrush = (Brush)FindResource("Border"),
        BorderThickness = new Thickness(1),
        Padding = new Thickness(8, 6, 8, 6),
        Height = 30
    };

    private void CopyToClipboard(string text, string successMessage)
    {
        try
        {
            Clipboard.SetText(text);
            if (IsAlive) Ui.Alert(this, successMessage, "MiDesk");
        }
        catch (Exception ex)
        {
            Log.Write("Portapapeles: " + ex.Message);
            if (IsAlive)
                Ui.Alert(this, LocalizationService.Format("No se pudo copiar al portapapeles: {0}", ex.Message),
                    "MiDesk", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void Combo(string label, string[] items, Func<string> get, Action<string> set)
    {
        var panel = new StackPanel { Margin = new Thickness(0, 0, 0, 10) };
        panel.Children.Add(new TextBlock
        {
            Text = LocalizationService.T(label),
            Style = (Style)FindResource("Hint"),
            Margin = new Thickness(0, 0, 0, 4)
        });

        var display = items.Select(LocalizationService.T).ToArray();
        var cb = new ComboBox { Style = (Style)FindResource("Cb"), ItemsSource = display };
        var current = LocalizationService.T(get());
        cb.SelectedItem = display.FirstOrDefault(i => i == current) ?? display.FirstOrDefault();
        cb.SelectionChanged += (_, _) =>
        {
            if (cb.SelectedItem is string s) set(LocalizationService.FromDisplay(s));
        };
        panel.Children.Add(cb);
        ContentPanel.Children.Add(panel);
    }

    private void DeviceCombo(string label, DataFlow flow, Func<string> get, Action<string> set)
    {
        var devices = new List<AudioDevice>();
        try
        {
            using var engine = new AudioEngine();
            devices = (flow == DataFlow.Render ? engine.GetRenderDevices() : engine.GetCaptureDevices()).ToList();
        }
        catch (Exception ex)
        {
            Note("No se pudieron enumerar los dispositivos: " + ex.Message);
            return;
        }

        var names = new List<string> { LocalizationService.T("Predeterminado") };
        names.AddRange(devices.Select(device =>
            device.IsDefault ? device.Name + "  (" + LocalizationService.T("Predeterminado").ToLowerInvariant() + ")" : device.Name));

        var panel = new StackPanel { Margin = new Thickness(0, 0, 0, 10) };
        panel.Children.Add(new TextBlock
        {
            Text = LocalizationService.T(label),
            Style = (Style)FindResource("Hint"),
            Margin = new Thickness(0, 0, 0, 4)
        });

        var combo = new ComboBox { Style = (Style)FindResource("Cb"), ItemsSource = names };
        var current = get();
        var selected = 0;
        for (var i = 0; i < devices.Count; i++)
        {
            if (!string.Equals(devices[i].Id, current, StringComparison.OrdinalIgnoreCase)) continue;
            selected = i + 1;
            break;
        }
        combo.SelectedIndex = selected;
        combo.SelectionChanged += (_, _) =>
        {
            var index = combo.SelectedIndex;
            set(index <= 0 ? "" : devices[index - 1].Id);
        };

        panel.Children.Add(combo);
        ContentPanel.Children.Add(panel);

        if (devices.Count == 0) Note("No se encontraron dispositivos de audio.");
    }

    private void Button(string label, Action action)
    {
        var b = new Button
        {
            Content = LocalizationService.T(label),
            Style = (Style)FindResource("Btn"),
            HorizontalAlignment = HorizontalAlignment.Left,
            Margin = new Thickness(0, 0, 0, 10)
        };
        b.Click += (_, _) => action();
        ContentPanel.Children.Add(b);
    }

    private void Rebuild()
    {
        if (_closed) return;
        var key = (Sidebar.SelectedItem as ListBoxItem)?.Tag as string ?? "ui";
        ContentPanel.Children.Clear();
        RenderPage(key);
    }
}
