// Copyright (c) 2026 Juan Ramon Martin <zerotools@hotmail.com>
// Licencia MIT. Ver el fichero LICENSE en la raiz del proyecto.

using System.Text.Json.Serialization;

namespace MiDesk;

public sealed class AppConfig
{
    public string Id { get; set; } = "";
    public string Alias { get; set; } = "";
    // Secretos: se cifran al guardarse en config.json (DPAPI en Windows) y se descifran al leer.
    [System.Text.Json.Serialization.JsonConverter(typeof(MiDesk.Services.ProtectedStringConverter))]
    public string PasswordHash { get; set; } = "";
    [System.Text.Json.Serialization.JsonConverter(typeof(MiDesk.Services.ProtectedStringConverter))]
    public string PasswordSalt { get; set; } = "";
    public bool Unattended { get; set; }
    public bool TwoFactorEnabled { get; set; }
    [System.Text.Json.Serialization.JsonConverter(typeof(MiDesk.Services.ProtectedStringConverter))]
    public string TwoFactorSecret { get; set; } = "";
    public int ListenPort { get; set; } = 7070;
    public int DiscoveryPort { get; set; } = 7071;
    /// <summary>Puerto local del proxy SOCKS5 de la sesión (VPN de aplicaciones).</summary>
    public int SocksPort { get; set; } = 1080;
    /// <summary>Relay de respaldo en VPS gestionado con la API de Clouding.</summary>
    public string VpsRelay { get; set; } = "46.183.117.181:443";
    public string VpsServerName { get; set; } = "midesk-relay-01";
    /// <summary>«Impresora virtual»: carpeta vigilada durante la sesión.</summary>
    public bool PrintWatchEnabled { get; set; }
    public string PrintWatchFolder { get; set; } = "";

    public string Theme { get; set; } = "oscuro";
    public string Language { get; set; } = "es";
    /// <summary>Android: true = modo trackpad, false = toque directo sobre la pantalla.</summary>
    public bool TrackpadMode { get; set; } = true;

    public bool AllowDirect { get; set; } = true;
    public string RelayHost { get; set; } = "";
    public int RelayPort { get; set; } = 7080;
    /// <summary>Relays adicionales separados por comas, formato host:puerto.</summary>
    public string ExtraRelays { get; set; } = "";
    /// <summary>Este equipo comparte su relay con los contactos (opt-in explícito).</summary>
    public bool ShareRelay { get; set; }
    public int ShareRelayPort { get; set; } = 7080;
    public bool UseRelay { get; set; } = true;
    public string ProxyMode { get; set; } = "auto";
    public string ProxyServer { get; set; } = "";
    public int ProxyPort { get; set; }
    public string ProxyUser { get; set; } = "";
    // La contraseña del proxy es un secreto: se cifra igual que el resto.
    [System.Text.Json.Serialization.JsonConverter(typeof(MiDesk.Services.ProtectedStringConverter))]
    public string ProxyPassword { get; set; } = "";
    public bool P2pUpnp { get; set; } = false;
    public string P2pPublicIp { get; set; } = "";

    public int Fps { get; set; } = 15;
    public int JpegQuality { get; set; } = 60;
    public string Quality { get; set; } = "balanced";
    public string ViewMode { get; set; } = "stretch";
    public bool ShowRemoteCursor { get; set; } = true;
    public bool FollowRemoteFocus { get; set; } = false;
    public bool SuppressKeys { get; set; } = false;
    public bool ClipboardSync { get; set; } = true;
    public bool ApplyRemoteInput { get; set; } = true;
    public bool ApplyRemoteClipboard { get; set; } = true;
    public bool ApplySystemActions { get; set; } = true;
    public bool ApplyPrint { get; set; } = true;
    public string DownloadDirectory { get; set; } = "";
    public bool TransmitSound { get; set; } = false;
    public bool Microphone { get; set; } = false;
    public string AudioRenderDevice { get; set; } = "";
    public string AudioCaptureDevice { get; set; } = "";

    public string RecordingPath { get; set; } = "";
    /// <summary>Días que se conservan las grabaciones; 0 = no borrar nunca.</summary>
    public int KeepRecordingsDays { get; set; }
    public string RecordingNamePrefix { get; set; } = "midesk";
    public bool RecordIncoming { get; set; } = false;
    public bool RecordOutgoing { get; set; } = false;
    public bool RecordScreenAudio { get; set; } = true;
    public bool RecordScreenMicrophone { get; set; } = false;
    public string ScreenshotPath { get; set; } = "";

    public bool CloseIncomingOnDisconnect { get; set; } = true;
    public bool NotifyInvitations { get; set; } = true;
    public bool NotifyChat { get; set; } = true;
    /// <summary>Busca versiones nuevas en GitHub al iniciar.</summary>
    public bool CheckUpdates { get; set; } = true;
    /// <summary>Incluye las versiones beta (pre-release) al buscar actualizaciones.</summary>
    public bool BetaChannel { get; set; }
    /// <summary>IDs numéricos autorizados a conectar sin ventana de aceptación (separados por comas).</summary>
    public string TrustedIds { get; set; } = "";
    /// <summary>Ajusta calidad/FPS automáticamente según los fps recibidos.</summary>
    public bool AdaptiveQuality { get; set; }
    public bool StartWithWindows { get; set; } = false;
    public bool LockAtEnd { get; set; } = false;
    public string AccessMode { get; set; } = "always"; // always | visible | never

    public Permissions DefaultPermissions { get; set; } = new();
}

public sealed class Permissions
{
    public bool Screen { get; set; } = true;
    public bool Sound { get; set; }
    public bool Control { get; set; } = true;
    public bool Clipboard { get; set; } = true;
    public bool ClipboardFiles { get; set; } = true;
    public bool FileManager { get; set; } = true;
    public bool BlockInput { get; set; }
    public bool Record { get; set; }
    public bool Whiteboard { get; set; } = true;
    public bool TcpTunnel { get; set; }
    public bool Vpn { get; set; }
    public bool RemoteShell { get; set; }
    public bool Privacy { get; set; }
    public bool Restart { get; set; }
    public bool SysInfo { get; set; } = true;
    public bool Sas { get; set; } = true;
    public bool LockAccount { get; set; }
    public bool Elevate { get; set; }
    public bool Print { get; set; }

    public Permissions Clone() => (Permissions)MemberwiseClone();

    public static readonly (string Key, string Label)[] All =
    {
        (nameof(Screen), "Permitir ver la pantalla"),
        (nameof(Sound), "Permitir escuchar el sonido"),
        (nameof(Control), "Permitir usar el teclado y el ratón"),
        (nameof(Clipboard), "Permitir usar el portapapeles"),
        (nameof(ClipboardFiles), "Permitir portapapeles de archivos"),
        (nameof(FileManager), "Autorizado para leer y guardar cualquier archivo de este equipo con el gestor de archivos remoto"),
        (nameof(BlockInput), "Autorizado para bloquear teclado y ratón"),
        (nameof(Record), "Autorizado para grabar la sesión"),
        (nameof(Whiteboard), "Permitir dibujar en la pantalla"),
        (nameof(TcpTunnel), "Permitir crear túneles TCP"),
        (nameof(Vpn), "Permitir crear túneles VPN"),
        (nameof(RemoteShell), "Permitir acceso a Remote Shell"),
        (nameof(Privacy), "Permitir habilitar modo privacidad"),
        (nameof(Restart), "Permitir reiniciar el equipo"),
        (nameof(SysInfo), "Permitir solicitar información del sistema"),
        (nameof(Sas), "Permitir Ctrl+Alt+Del"),
        (nameof(LockAccount), "Autorizado para bloquear el puesto al finalizar"),
        (nameof(Elevate), "Permitir solicitar derechos ampliados"),
        (nameof(Print), "Imprimir archivo desde mi computadora"),
    };

    public bool Get(string key) => key switch
    {
        nameof(Screen) => Screen,
        nameof(Sound) => Sound,
        nameof(Control) => Control,
        nameof(Clipboard) => Clipboard,
        nameof(ClipboardFiles) => ClipboardFiles,
        nameof(FileManager) => FileManager,
        nameof(BlockInput) => BlockInput,
        nameof(Record) => Record,
        nameof(Whiteboard) => Whiteboard,
        nameof(TcpTunnel) => TcpTunnel,
        nameof(Vpn) => Vpn,
        nameof(RemoteShell) => RemoteShell,
        nameof(Privacy) => Privacy,
        nameof(Restart) => Restart,
        nameof(SysInfo) => SysInfo,
        nameof(Sas) => Sas,
        nameof(LockAccount) => LockAccount,
        nameof(Elevate) => Elevate,
        nameof(Print) => Print,
        _ => false
    };

    public void Set(string key, bool value)
    {
        switch (key)
        {
            case nameof(Screen): Screen = value; break;
            case nameof(Sound): Sound = value; break;
            case nameof(Control): Control = value; break;
            case nameof(Clipboard): Clipboard = value; break;
            case nameof(ClipboardFiles): ClipboardFiles = value; break;
            case nameof(FileManager): FileManager = value; break;
            case nameof(BlockInput): BlockInput = value; break;
            case nameof(Record): Record = value; break;
            case nameof(Whiteboard): Whiteboard = value; break;
            case nameof(TcpTunnel): TcpTunnel = value; break;
            case nameof(Vpn): Vpn = value; break;
            case nameof(RemoteShell): RemoteShell = value; break;
            case nameof(Privacy): Privacy = value; break;
            case nameof(Restart): Restart = value; break;
            case nameof(SysInfo): SysInfo = value; break;
            case nameof(Sas): Sas = value; break;
            case nameof(LockAccount): LockAccount = value; break;
            case nameof(Elevate): Elevate = value; break;
            case nameof(Print): Print = value; break;
        }
    }
}

public sealed class Contact
{
    public string Name { get; set; } = "";
    public string Id { get; set; } = "";
    public string Alias { get; set; } = "";
    public string Book { get; set; } = "Personal";
    public string Mac { get; set; } = "";
    public bool Favorite { get; set; }
    public string Tags { get; set; } = "";
    public bool Trusted { get; set; }
    public DateTime LastSeen { get; set; }

    [JsonIgnore]
    public string Display => string.IsNullOrWhiteSpace(Name) ? Id : Name;
}

public sealed class RecentSession
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    /// <summary>Nombre elegido por el usuario; si está vacío se usa el del equipo.</summary>
    public string CustomName { get; set; } = "";
    public DateTime When { get; set; }
    /// <summary>MAC del equipo, para despertarlo con Wake-on-LAN.</summary>
    public string Mac { get; set; } = "";
    public string Display => !string.IsNullOrWhiteSpace(CustomName)
        ? CustomName
        : string.IsNullOrWhiteSpace(Name) ? Id : Name;
}

public sealed class PeerInfo
{
    public string Id { get; set; } = "";
    public string Alias { get; set; } = "";
    public string Address { get; set; } = "";
    public int Port { get; set; }
    public string Fingerprint { get; set; } = "";
    public DateTime Seen { get; set; } = DateTime.Now;
}

public sealed class RemoteInfo
{
    public string Id { get; set; } = "";
    public string Alias { get; set; } = "";
    public string Os { get; set; } = "";
}

public sealed class Invitation
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string FromId { get; set; } = "";
    public string FromAlias { get; set; } = "";
    public string Text { get; set; } = "";
    public DateTime ReceivedAt { get; set; } = DateTime.Now;

    [JsonIgnore]
    public string Display => string.IsNullOrWhiteSpace(FromAlias) ? FromId : FromAlias;
}

public sealed class NewsItem
{
    public string Title { get; set; } = "";
    public string Text { get; set; } = "";
    public string Date { get; set; } = "";
    public string Url { get; set; } = "";
}

public sealed class ChatMessageRecord
{
    public string PeerId { get; set; } = "";
    public string Direction { get; set; } = "";
    public string Text { get; set; } = "";
    public DateTime When { get; set; } = DateTime.Now;
}

public sealed class SentInvitation
{
    public string ToId { get; set; } = "";
    public string Text { get; set; } = "";
    public DateTime SentAt { get; set; } = DateTime.Now;
}
