// Copyright (c) 2026 Juan Ramon Martin <zerotools@hotmail.com>
// Licencia MIT. Ver el fichero LICENSE en la raiz del proyecto.

using System.Runtime.CompilerServices;
#if WINDOWS
using System.Windows;
using System.Windows.Controls;
#endif

namespace MiDesk.Services;

/// <summary>
/// Traduce la interfaz entre español e inglés. Los textos XAML se traducen al
/// cargar cada ventana (guardando el original para poder volver) y los textos
/// construidos en código pasan por <see cref="T"/>.
/// </summary>
public static class LocalizationService
{
    private static readonly Dictionary<string, string> Map = new(StringComparer.Ordinal)
    {
        // Ventana principal y controles
        ["⏺  Grabar pantalla"] = "⏺  Record screen",
        ["● Grabando"] = "● Recording",
        ["⚙   Configuración"] = "⚙   Settings",
        ["✉  Invitar"] = "✉  Invite",
        ["✕  Finalizar"] = "✕  End",
        ["❓  Ayuda"] = "❓  Help",
        ["🎬  Grabaciones de sesión"] = "🎬  Session recordings",
        ["📖  Libreta de direcciones"] = "📖  Address book",
        ["🔒  Cambiar la contraseña de este puesto de trabajo…"] = "🔒  Change this workstation's password…",
        ["Abrir carpeta"] = "Open folder",
        ["Abrir libreta"] = "Open address book",
        ["Acciones ▾"] = "Actions ▾",
        ["Aceptar"] = "Accept",
        ["Acepte esta solicitud solo si confía plenamente en el usuario. Concederá acceso remoto a su equipo."] =
            "Accept this request only if you fully trust the user. They will be granted remote access to your computer.",
        ["Actualizar"] = "Refresh",
        ["Añadir"] = "Add",
        ["Añadir a favoritos"] = "Add to favorites",
        ["ID numérico"] = "Numeric ID",
        ["ID no válido (6-12 dígitos)."] = "Invalid ID (6-12 digits).",
        ["Usar el fondo"] = "Use wallpaper",
        ["Fondo activado ✓"] = "Wallpaper on ✓",
        ["El fondo del sistema ya se usa"] = "The system wallpaper is already in use",
        ["Cambiar la contraseña de este puesto de trabajo"] = "Change this workstation's password",
        ["Deje el campo vacío para quitar la contraseña de acceso no vigilado."] = "Leave the field empty to remove the unattended access password.",
        ["La contraseña debe tener al menos 4 caracteres."] = "The password must be at least 4 characters.",
        ["Las contraseñas no coinciden."] = "The passwords do not match.",
        ["No puede invitarse a sí mismo."] = "You cannot invite yourself.",
        ["Equipo sin alias"] = "Device without alias",
        ["Sin equipos"] = "No devices",
        ["Encienda MiDesk en otro equipo de la misma red."] = "Turn on MiDesk on another device on the same network.",
        ["Sin resultados"] = "No results",
        ["Sin sesiones"] = "No sessions",
        ["Ningún favorito coincide con la búsqueda."] = "No favorite matches the search.",
        ["Añada contactos desde la libreta de direcciones."] = "Add contacts from the address book.",
        ["Permisos olvidados para {0}"] = "Permissions forgotten for {0}",
        ["Wake-on-LAN enviado a {0}"] = "Wake-on-LAN sent to {0}",
        ["Acceso directo creado: {0}"] = "Shortcut created: {0}",
        ["Archivos"] = "Files",
        ["Ayuda"] = "Help",
        ["Buscar…"] = "Search…",
        ["Calidad ▾"] = "Quality ▾",
        ["Cancelar"] = "Cancel",
        ["Cerrar"] = "Close",
        ["Cerrar sesión"] = "Sign out",
        ["Conectando…"] = "Connecting…",
        ["Conectar"] = "Connect",
        ["Configuración"] = "Settings",
        ["Confirmar contraseña"] = "Confirm password",
        ["Contacto"] = "Contact",
        ["Contraseña"] = "Password",
        ["Copiar ID"] = "Copy ID",
        ["Descubierto"] = "Discovered",
        ["Destino (host)"] = "Destination (host)",
        ["Destino (puerto)"] = "Destination (port)",
        ["Detener"] = "Stop",
        ["Detenido."] = "Stopped.",
        ["Dirección MAC (para Wake-On-LAN)"] = "MAC address (for Wake-On-LAN)",
        ["Directo (puerto local → destino del host)"] = "Direct (local port → host destination)",
        ["Eliminar"] = "Delete",
        ["Encender"] = "Wake",
        ["Entrada ▾"] = "Input ▾",
        ["Enviar"] = "Send",
        ["Chat"] = "Chat",
        ["Archivo"] = "File",
        ["Portapapeles"] = "Clipboard",
        ["Acciones"] = "Actions",
        ["Manual"] = "Manual",
        ["Sonido remoto"] = "Remote sound",
        ["Equipo remoto"] = "Remote computer",
        ["Equipos descubiertos en la red local"] = "Computers discovered on the local network",
        ["Este puesto de trabajo"] = "This workstation",
        ["Etiqueta jerárquica"] = "Hierarchical tag",
        ["Etiquetas"] = "Tags",
        ["Exportar"] = "Export",
        ["Favoritos"] = "Favorites",
        ["Filtrar por nombre, ID, alias, etiqueta o libreta"] = "Filter by name, ID, alias, tag or address book",
        ["Finalizar sesión"] = "End session",
        ["Grabaciones"] = "Recordings",
        ["Guardar"] = "Save",
        ["ℹ  Sobre MiDesk"] = "ℹ  About MiDesk",
        ["ID de MiDesk"] = "MiDesk ID",
        ["Identificador de este equipo"] = "This computer's identifier",
        ["Importar"] = "Import",
        ["Iniciando…"] = "Starting…",
        ["Iniciar"] = "Start",
        ["Introduzca la contraseña de acceso del equipo remoto."] = "Enter the remote computer's access password.",
        ["Introduzca la dirección remota"] = "Enter the remote address",
        ["Inverso (el host escucha → destino local)"] = "Reverse (host listens → local destination)",
        ["Invitaciones"] = "Invitations",
        ["Invitar a este equipo"] = "Invite this device",
        ["Cambiar nombre"] = "Rename",
        ["Despertar equipo"] = "Wake up device",
        ["Dirección MAC del equipo (se recuerda para la próxima vez):"] =
            "Device MAC address (remembered for next time):",
        ["Nombre para esta sesión (vacío para usar el del equipo):"] =
            "Name for this session (empty to use the device name):",
        ["Comprobando si está en línea…"] = "Checking if online…",
        ["Estado desconocido"] = "Unknown status",
        ["Sin conexión"] = "Offline",
        ["Sin conexión desde {0}"] = "Offline since {0}",
        ["Libreta"] = "Address book",
        ["Libreta de direcciones"] = "Address book",
        ["Maximizar"] = "Maximize",
        ["Menú"] = "Menu",
        ["MiDesk — Sesión"] = "MiDesk — Session",
        ["MiDesk · sin licencia · sin límites de tiempo ni de funciones"] =
            "MiDesk · no license · no time or feature limits",
        ["Minimizar"] = "Minimize",
        ["Modo"] = "Mode",
        ["Mostrar todas"] = "Show all",
        ["No tiene invitaciones pendientes."] = "You have no pending invitations.",
        ["Nombre"] = "Name",
        ["Noticias"] = "News",
        ["Nueva conexión"] = "New connection",
        ["Nueva libreta"] = "New address book",
        ["Nuevo"] = "New",
        ["Pantalla completa"] = "Full screen",
        ["Pantallas ▾"] = "Displays ▾",
        ["Pausa"] = "Pause",
        ["Permisos de conexión"] = "Connection permissions",
        ["Puerto local (o de escucha del host en modo inverso)"] =
            "Local port (or host listening port in reverse mode)",
        ["Rechazar"] = "Reject",
        ["Reenvía un puerto local (solo 127.0.0.1) a un destino accesible desde el host. Requiere el permiso «Crear túneles TCP»."] =
            "Forwards a local port (127.0.0.1 only) to a destination reachable from the host. Requires the “Create TCP tunnels” permission.",
        ["Reiniciar"] = "Restart",
        ["Reproducir"] = "Play",
        ["Requiere contraseña"] = "Password required",
        ["Sesiones Recientes"] = "Recent sessions",
        ["Sesiones recientes"] = "Recent sessions",
        ["Solicitud de conexión"] = "Connection request",
        ["Solicitud de conexión entrante"] = "Incoming connection request",
        ["Teclado ▾"] = "Keyboard ▾",
        ["Túnel TCP"] = "TCP tunnel",
        ["Proxy SOCKS5 (VPN de aplicaciones)"] = "SOCKS5 proxy (application VPN)",
        ["VPN WireGuard (red del host)"] = "WireGuard VPN (host network)",
        ["Quitar VPN WireGuard"] = "Remove WireGuard VPN",
        ["Puerto del proxy SOCKS5 de la sesión"] = "Session SOCKS5 proxy port",
        ["Vista ▾"] = "View ▾",

        // Ajustes
        ["Abrir la libreta de direcciones al iniciar el programa"] = "Open the address book when the program starts",
        ["Acceso"] = "Access",
        ["Acceso no vigilado"] = "Unattended access",
        ["Activar la función de grabación de pantalla"] = "Enable screen recording",
        ["Activar la transmisión de sonido"] = "Enable sound transmission",
        ["Activar otro equipo"] = "Wake another computer",
        ["Añada el secreto a Google Authenticator, Authy u otra app TOTP."] =
            "Add the secret to Google Authenticator, Authy or another TOTP app.",
        ["Audio"] = "Audio",
        ["Autenticación de dos factores (TOTP)"] = "Two-factor authentication (TOTP)",
        ["Autorizaciones estándar"] = "Standard permissions",
        ["Bloquear el puesto de trabajo al finalizar la sesión"] = "Lock the workstation when the session ends",
        ["Calidad"] = "Quality",
        ["Calidad de imagen"] = "Image quality",
        ["Calidad JPEG (10-95)"] = "JPEG quality (10-95)",
        ["Cambiar la contraseña…"] = "Change password…",
        ["Cerrar automáticamente la ventana Aceptar al terminar las conexiones"] =
            "Close the Accept window automatically when connections end",
        ["Conexión"] = "Connection",
        ["Contraseña proxy"] = "Proxy password",
        ["Copiar huella TLS"] = "Copy TLS fingerprint",
        ["Copiar secreto"] = "Copy secret",
        ["Cuenta y licencia"] = "Account and license",
        ["Dirección MAC del equipo remoto"] = "Remote computer's MAC address",
        ["Dispositivos"] = "Devices",
        ["Diversos"] = "Miscellaneous",
        ["El equipo debe tener Wake-On-LAN habilitado en la BIOS y en la tarjeta de red."] =
            "The computer must have Wake-On-LAN enabled in the BIOS and network adapter.",
        ["El modo privacidad (ocultar la pantalla local) no está implementado en esta versión."] =
            "Privacy mode (hiding the local screen) is not implemented in this version.",
        ["El nombre final será <prefijo>_sesion_AAAAMMDD_HHMMSS.mp4."] =
            "The final name will be <prefix>_session_YYYYMMDD_HHMMSS.mp4.",
        ["El relay permite conectar dos equipos por ID a través de internet."] =
            "The relay connects two computers by ID over the internet.",
        ["Enviar Wake-On-LAN"] = "Send Wake-On-LAN",
        ["Esta huella identifica el certificado de este equipo. El invitado la exige al conectar;"] =
            "This fingerprint identifies this computer's certificate. The guest requires it when connecting;",
        ["Exigir un código de 6 dígitos además de la contraseña"] =
            "Require a 6-digit code in addition to the password",
        ["Fotogramas por segundo (1-30)"] = "Frames per second (1-30)",
        ["General"] = "General",
        ["Grabación"] = "Recording",
        ["Grabación de pantalla"] = "Screen recording",
        ["Grabar las sesiones entrantes"] = "Record incoming sessions",
        ["Grabar las sesiones salientes"] = "Record outgoing sessions",
        ["Huella TLS (SHA-256)"] = "TLS fingerprint (SHA-256)",
        ["Identidad"] = "Identity",
        ["Idioma"] = "Language",
        ["Aplicación"] = "Application",
        ["Seguridad"] = "Security",
        ["Impresora"] = "Printer",
        ["Incluir el micrófono (mezclado)"] = "Include microphone (mixed)",
        ["Incluir el sonido del sistema (loopback)"] = "Include system sound (loopback)",
        ["Iniciar MiDesk con Windows"] = "Start MiDesk with Windows",
        ["Interfaz de usuario"] = "User interface",
        ["Introduzca la MAC y pulse el botón para enviar el paquete mágico en la red local."] =
            "Enter the MAC address and press the button to send the magic packet on the local network.",
        ["La impresora remota (AnyDesk Printer) no está disponible en esta versión."] =
            "The remote printer is not available in this version.",
        ["Licencia"] = "License",
        ["Lista de capturas de pantalla"] = "Screenshot list",
        ["Micrófono"] = "Microphone",
        ["Modo de acceso"] = "Access mode",
        ["Modo de proxy"] = "Proxy mode",
        ["Modo de visualización"] = "View mode",
        ["Modo privacidad"] = "Privacy mode",
        ["Mostrar el cursor del ordenador remoto"] = "Show the remote computer's cursor",
        ["Mostrar notificaciones sobre invitaciones a sesiones entrantes"] =
            "Show notifications for incoming session invitations",
        ["No hay contraseña configurada: el acceso no vigilado permanecerá desactivado."] =
            "No password is configured: unattended access will remain disabled.",
        ["No se encontraron dispositivos de audio."] = "No audio devices were found.",
        ["No se pudieron enumerar los dispositivos:"] = "Could not enumerate devices:",
        ["Olvidar huellas de equipos…"] = "Forget computer fingerprints…",
        ["Otros usuarios de MiDesk pueden…"] = "Other MiDesk users can…",
        ["Permisos"] = "Permissions",
        ["Permitir conexiones directas"] = "Allow direct connections",
        ["Permitir el acceso no vigilado (sin confirmación)"] = "Allow unattended access (without confirmation)",
        ["Permitir habilitar el modo privacidad"] = "Allow enabling privacy mode",
        ["Permitir que este dispositivo active a otros equipos"] = "Allow this device to wake other computers",
        ["Permitir que este equipo active a otros"] = "Allow this computer to wake others",
        ["Prefijo del nombre de archivo"] = "File name prefix",
        ["Presentación"] = "Presentation",
        ["Privacidad"] = "Privacy",
        ["Puerto del relay"] = "Relay port",
        ["Puerto local (para conexiones entrantes)"] = "Local port (for incoming connections)",
        ["Puerto proxy"] = "Proxy port",
        ["Regenerar secreto"] = "Regenerate secret",
        ["Relay (conexiones por internet)"] = "Relay (internet connections)",
        ["Ruta"] = "Path",
        ["Ruta de grabación"] = "Recording path",
        ["Salida del sistema (loopback)"] = "System output (loopback)",
        ["Se usa CONNECT con negociación automática: NTLMv2 si el proxy lo ofrece y Basic en caso contrario."] =
            "CONNECT is used with automatic negotiation: NTLMv2 if the proxy offers it, otherwise Basic.",
        ["P2P directo"] = "Direct P2P",
        ["Abrir el puerto directo con UPnP (si el router lo permite)"] =
            "Open the direct port with UPnP (if the router allows it)",
        ["Si el router no lo permite, se usará el relay. El mapeo se elimina al salir."] =
            "If the router does not allow it, the relay will be used. The mapping is removed on exit.",
        ["IP pública para P2P (opcional)"] = "Public IP for P2P (optional)",
        ["Se detecta con STUN si se deja vacía"] = "Detected with STUN if left empty",
        ["Se usa el dispositivo elegido en Audio. Si no hay ninguno disponible, el vídeo se graba sin pista de audio."] =
            "The device selected in Audio is used. If none is available, video is recorded without an audio track.",
        ["Secreto (base32)"] = "Secret (base32)",
        ["Seleccionar carpeta…"] = "Select folder…",
        ["Servidor proxy"] = "Proxy server",
        ["Servidor relay (host o IP)"] = "Relay server (host or IP)",
        ["Sesión"] = "Session",
        ["Sesiones"] = "Sessions",
        ["Si cambia el puerto, reinicie MiDesk para que el host vuelva a escuchar."] =
            "If you change the port, restart MiDesk so the host listens again.",
        ["Sin licencia: uso libre, sin límites de tiempo ni de funciones."] =
            "No license: free use, no time or feature limits.",
        ["Sin licencia: uso libre, sin límites de tiempo ni de funciones"] =
            "No license: free use, no time or feature limits",
        ["Añada el secreto a Google Authenticator, Authy u otra app TOTP"] =
            "Add the secret to Google Authenticator, Authy or another TOTP app",
        ["El nombre final será <prefijo>_sesion_AAAAMMDD_HHMMSS.mp4"] =
            "The final name will be <prefix>_session_YYYYMMDD_HHMMSS.mp4",
        ["El relay permite conectar dos equipos por ID a través de internet"] =
            "The relay connects two computers by ID over the internet",
        ["Esta huella identifica el certificado de este equipo. El invitado la exige al conectar"] =
            "This fingerprint identifies this computer's certificate. The guest requires it when connecting",
        ["Solicitudes de conexión"] = "Connection requests",
        ["Sonido"] = "Sound",
        ["Tema"] = "Theme",
        ["Trabajos de impresión"] = "Print jobs",
        ["Transferir las teclas rápidas"] = "Forward hotkeys",
        ["Transmisión"] = "Transmission",
        ["Usar relay cuando el equipo no esté en la red local"] =
            "Use the relay when the computer is not on the local network",
        ["Usuario proxy"] = "Proxy user",
        ["Vista"] = "View",
        ["Wake-On-LAN"] = "Wake-On-LAN",
        ["Oscuro"] = "Dark",
        ["Claro"] = "Light",
        ["Usar la configuración del sistema"] = "Use system setting",
        ["Español"] = "Spanish",
        ["English"] = "English",
        ["Predeterminado"] = "Default",
        ["Reconocer automáticamente"] = "Detect automatically",
        ["Desactivar proxy"] = "Disable proxy",
        ["Determinar proxy"] = "Set proxy manually",
        ["Permitir siempre solicitudes de conexión"] = "Always allow connection requests",
        ["Solo aceptar si la ventana de MiDesk está visible"] = "Only accept when the MiDesk window is visible",
        ["Rechazar siempre solicitudes de conexión"] = "Always reject connection requests",
        ["Equilibrado"] = "Balanced",
        ["Rápida"] = "Fast",
        ["Fiel al original"] = "True to original",
        ["Conservar detalles"] = "Keep details",
        ["Adaptativo"] = "Adaptive",
        ["Estirar"] = "Stretch",
        ["Ajustar"] = "Fit",
        ["Tamaño original"] = "Original size",

        // Menús de sesión
        ["Crear captura de pantalla"] = "Take screenshot",
        ["Transferir archivos"] = "Transfer files",
        ["Descargar archivo del host…"] = "Download file from host…",
        ["Enviar archivos del portapapeles"] = "Send clipboard files",
        ["Imprimir archivo en el remoto…"] = "Print file on remote…",
        ["Insertar desde el portapapeles"] = "Paste from clipboard",
        ["Bloquear dispositivo"] = "Lock device",
        ["Cerrar la sesión del usuario"] = "Sign out the user",
        ["Reiniciar ordenador"] = "Restart computer",
        ["Cambiar de usuario"] = "Switch user",
        ["Solicitar derechos ampliados"] = "Request elevated rights",
        ["Configurar túnel TCP"] = "Configure TCP tunnel",
        ["Activar sonido remoto"] = "Enable remote sound",
        ["Silenciar sonido remoto"] = "Mute remote sound",
        ["Activar micrófono"] = "Enable microphone",
        ["Desactivar micrófono"] = "Disable microphone",
        ["Grabar / detener sesión (MP4)"] = "Record / stop session (MP4)",
        ["Pizarra: activar/desactivar"] = "Whiteboard: on/off",
        ["Limpiar pizarra"] = "Clear whiteboard",
        ["Activar modo privacidad"] = "Enable privacy mode",
        ["Desactivar modo privacidad"] = "Disable privacy mode",
        ["Ajustar (mantener proporción)"] = "Fit (keep aspect ratio)",
        ["Pantalla completa (F11)"] = "Full screen (F11)",
        ["De rápida reacción (40 %, 20 fps)"] = "Fast response (40%, 20 fps)",
        ["Equilibrado (60 %, 15 fps)"] = "Balanced (60%, 15 fps)",
        ["Fiel al original (80 %, 10 fps)"] = "True to original (80%, 10 fps)",
        ["Conservar detalles (90 %, 6 fps)"] = "Keep details (90%, 6 fps)",
        ["Adaptativo (70 %, 15 fps)"] = "Adaptive (70%, 15 fps)",
        ["Captura del ratón (CTRL+SHIFT+ALT+SPACE)"] = "Mouse capture (CTRL+SHIFT+ALT+SPACE)",
        ["Modo táctil"] = "Touch mode",
        ["Modo con panel táctil"] = "Trackpad mode",
        ["Mostrar teclado"] = "Show keyboard",
        ["Teclado del chat"] = "Chat keyboard",
        ["Cerrar la sesión del usuario remoto?"] = "Sign out the remote user?",
        ["Reiniciar el equipo remoto?"] = "Restart the remote computer?",
        ["Cambiar de usuario en el equipo remoto?"] = "Switch user on the remote computer?",

        // Bandeja y estados
        ["Abrir MiDesk"] = "Open MiDesk",
        ["Salir"] = "Exit",
        ["Conectando."] = "Connecting.",
        ["Grabación guardada:"] = "Recording saved:",
        ["Grabando pantalla."] = "Recording screen.",
        ["ID copiado al portapapeles"] = "ID copied to clipboard",
        ["Sesión finalizada"] = "Session ended",
        ["Archivo recibido:"] = "File received:",
        ["Archivo recibido y copiado al portapapeles."] = "File received and copied to clipboard.",
        ["No se pudo copiar el archivo al portapapeles:"] = "Could not copy the file to the clipboard:",
        ["Solicitando archivo al host."] = "Requesting file from host.",
        ["Enviando a imprimir:"] = "Sending to print:",
        ["Grabando sesión."] = "Recording session.",
        ["Audio remoto silenciado"] = "Remote audio muted",
        ["Sesión aceptada. Puede chatear con el usuario remoto."] =
            "Session accepted. You can chat with the remote user.",
        ["Borrar el historial de chat con este equipo"] = "Delete the chat history with this computer",
        ["¿Borrar el historial de chat con este equipo?"] = "Delete the chat history with this computer?",
        ["Ya hay una sesión remota en curso. Ciérrela antes de iniciar otra."] =
            "A remote session is already in progress. Close it before starting another.",
        ["No se pudo grabar la sesión:"] = "Could not record the session:",
        ["No se pudieron listar las grabaciones:"] = "Could not list recordings:",
        ["Reproduciendo"] = "Playing",
        ["No se pudo reproducir:"] = "Could not play:",
        ["Puerto local no válido (1024-65535)."] = "Invalid local port (1024-65535).",
        ["Puerto destino no válido."] = "Invalid destination port.",
        ["Indique el host destino."] = "Enter the destination host.",
        ["Monitor"] = "Display",
        ["Calidad:"] = "Quality:",
        ["Shell:"] = "Shell:",
        ["Error:"] = "Error:",
        ["Grabación detenida"] = "Recording stopped",
        ["No hay archivos en el portapapeles"] = "There are no files on the clipboard",
        ["Lista de monitores aún no recibida"] = "Monitor list not received yet",
        ["Insertar portapapeles"] = "Paste clipboard",
        ["VPN"] = "VPN",
        ["Discover\nMiDesk"] = "Discover\nMiDesk",
        ["Conexión remota de bajo coste para tu equipo."] = "Low-cost remote connection for your computer.",
        ["Estado de MiDesk"] = "MiDesk status",
        ["Utilice la versión más actual de MiDesk."] = "Use the latest version of MiDesk.",
        ["Descubrimiento"] = "Discovery",
        ["Encontrar otros equipos MiDesk en su red local automáticamente."] =
            "Find other MiDesk computers on your local network automatically.",
        ["Grabar pantalla"] = "Record screen",
        ["No se encontraron grabaciones de pantalla."] = "No screen recordings were found.",
        ["Ayúdenos a mejorar"] = "Help us improve",
        ["Con su permiso, recopilamos datos para mejorar la experiencia."] =
            "With your permission, we collect data to improve the experience.",
        ["¿Cómo conectar?"] = "How do I connect?",
        ["Introduzca el ID del equipo remoto y pulse →."] = "Enter the remote computer's ID and press →.",
        ["¿Cerrar la sesión del usuario remoto?"] = "Sign out the remote user?",
        ["¿Reiniciar el equipo remoto?"] = "Restart the remote computer?",
        ["¿Cambiar de usuario en el equipo remoto?"] = "Switch user on the remote computer?",
        ["«{0}» no está disponible en esta versión de MiDesk."] =
            "“{0}” is not available in this version of MiDesk.",
        ["¿Eliminar «{0}»?"] = "Delete “{0}”?",
        ["Exportados {0} contactos."] = "Exported {0} contacts.",
        ["Importados {0} contactos (fusionados por ID)."] = "Imported {0} contacts (merged by ID).",
        ["Paquete mágico enviado a "] = "Magic packet sent to ",
        ["Captura guardada en:\n"] = "Screenshot saved to:\n",
        ["MiDesk sigue en segundo plano"] = "MiDesk is still running in the background",
        ["Use el icono de la bandeja para volver a abrir MiDesk."] =
            "Use the tray icon to reopen MiDesk.",
        ["En línea"] = "Online",
        ["relay conectado"] = "relay connected",
        ["relay desconectado"] = "relay disconnected",
        ["sin relay"] = "no relay",
        ["(sin relay)"] = "(no relay)",
        ["Red local:"] = "Local network:",
        ["Huella TLS:"] = "TLS fingerprint:",
        ["Conéctate a mi equipo con MiDesk"] = "Connect to my computer with MiDesk",
        ["(Texto copiado al portapapeles)"] = "(Text copied to clipboard)",
        ["Sobre MiDesk"] = "About MiDesk",
        ["1. Instale MiDesk en ambos equipos.\n2. En la misma red: introduzca el ID del equipo remoto y pulse →.\n3. Por internet: configure un servidor relay en Configuración → Conexión\n   y asegúrese de que ambos equipos usan el mismo relay.\n\nEl equipo remoto debe aceptar la conexión (o tener acceso desatendido)."] =
            "1. Install MiDesk on both computers.\n2. On the same network: enter the remote computer's ID and press →.\n3. Over the internet: configure a relay server in Settings → Connection\n   and make sure both computers use the same relay.\n\nThe remote computer must accept the connection (or have unattended access).",
        ["MiDesk 0.1\nClon educativo inspirado en la estructura de AnyDesk.\n\nCaptura de pantalla, teclado y ratón por LAN o relay.\nC# + WPF · .NET 11"] =
            "MiDesk 0.1\nEducational clone inspired by AnyDesk's structure.\n\nScreen capture, keyboard and mouse over LAN or relay.\nC# + WPF · .NET 11",
        ["No se encontró el equipo en la red local y no hay relay configurado.\n\nPara conexiones por internet, configure un servidor relay en Configuración → Conexión."] =
            "The computer was not found on the local network and no relay is configured.\n\nFor internet connections, configure a relay server in Settings → Connection.",
        ["Primera conexión con {0}:{1}.\n\nIntroduzca la huella SHA-256 que muestra el equipo remoto en Configuración → Cuenta.\nSi no la tiene, conéctese por ID (LAN o relay) para obtenerla automáticamente."] =
            "First connection to {0}:{1}.\n\nEnter the SHA-256 fingerprint shown by the remote computer in Settings → Account.\nIf you don't have it, connect by ID (LAN or relay) to obtain it automatically.",
        ["Conexión cancelada: falta una huella de certificado válida."] =
            "Connection cancelled: a valid certificate fingerprint is required.",

        // Diálogos
        ["MiDesk ya se está ejecutando."] = "MiDesk is already running.",
        ["El contacto no tiene dirección MAC."] = "The contact has no MAC address.",
        ["El ID debe tener entre 6 y 12 dígitos."] = "The ID must have 6 to 12 digits.",
        ["Espacio libre insuficiente (mínimo 200 MB)."] = "Not enough free space (200 MB minimum).",
        ["Huella copiada al portapapeles."] = "Fingerprint copied to clipboard.",
        ["Huellas olvidadas."] = "Fingerprints forgotten.",
        ["ID copiado al portapapeles."] = "ID copied to clipboard.",
        ["Introduzca un ID válido."] = "Enter a valid ID.",
        ["La sesión remota ha finalizado."] = "The remote session has ended.",
        ["No se encontró ningún monitor."] = "No monitor was found.",
        ["Paquete mágico enviado."] = "Magic packet sent.",
        ["Secreto copiado. Añádalo a su aplicación de autenticación."] =
            "Secret copied. Add it to your authenticator app.",
        ["Se borrarán las huellas TLS guardadas. La próxima conexión volverá a pedir confirmación."] =
            "Saved TLS fingerprints will be deleted. The next connection will ask for confirmation again.",
        ["Introduzca el código de 6 dígitos de su aplicación de autenticación."] =
            "Enter the 6-digit code from your authenticator app.",
        ["Ruta completa del archivo en el equipo remoto (por ejemplo C:\\Users\\...\\documento.pdf):"] =
            "Full path of the file on the remote computer (for example C:\\Users\\...\\document.pdf):",
        ["No se pudo conectar"] = "Could not connect",
        ["Acción no realizada"] = "Action not completed",
        ["Texto copiado al portapapeles"] = "Text copied to clipboard",
        ["Nombre de la libreta:"] = "Address book name:",
        ["Código 2FA"] = "2FA code",
        ["Huella del certificado"] = "Certificate fingerprint",
        ["Descargar archivo"] = "Download file",
        ["Guardar captura"] = "Save screenshot",
        ["Seleccionar archivo para enviar"] = "Select file to send",
        ["Seleccionar archivo para imprimir"] = "Select file to print",
        ["Impresora de Windows"] = "Windows printer",
        ["Instalar impresora virtual"] = "Install virtual printer",
        ["Instalar / actualizar impresora virtual"] = "Install / update virtual printer",
        ["Quitar impresora virtual"] = "Remove virtual printer",
        ["Aceptar y conectar"] = "Accept and connect",
        ["Enviar invitación"] = "Send invitation",
        ["Copiar datos de conexión"] = "Copy connection details",
        ["ID del equipo a invitar"] = "Computer ID to invite",
        ["Mensaje (opcional)"] = "Message (optional)",
        ["Invitaciones recibidas de otros equipos. Pulse «Aceptar y conectar» para iniciar la sesión."] =
            "Invitations received from other computers. Click \"Accept and connect\" to start the session.",
        ["No hay noticias disponibles (sin conexión con el relay)."] =
            "No news available (no connection to the relay).",
        ["No hay noticias publicadas."] = "No news published.",
        ["Cargando noticias…"] = "Loading news…",
        ["Abrir enlace"] = "Open link",
        ["Más información"] = "More information",
        ["Iniciar transferencia de archivo"] = "Start file transfer",
        ["Configurar el túnel TCP"] = "Configure TCP tunnel",
        ["Copiar"] = "Copy",
        ["Poner en el escritorio"] = "Put on desktop",
        ["Quitar"] = "Remove",
        ["Más acciones"] = "More actions",
        ["Invitación enviada."] = "Invitation sent.",
        ["Enviando invitación…"] = "Sending invitation…",

        // Correcciones de UI: permisos, categorías y estados
        ["Ajustes"] = "Settings",
        ["Cuenta"] = "Account",
        ["Sesión activa"] = "Active session",
        ["Sesión activa con {0}"] = "Active session with {0}",
        ["Conexión remota finalizada"] = "Remote connection ended",
        ["Equipo {0}"] = "Computer {0}",
        ["ID: {0}"] = "ID: {0}",
        ["Desde: {0}"] = "From: {0}",
        ["Confiar siempre en este equipo (no volver a preguntar)"] =
            "Always trust this computer (do not ask again)",
        ["No se pudo copiar al portapapeles: {0}"] = "Could not copy to the clipboard: {0}",
        ["No se pudo abrir la carpeta: {0}"] = "Could not open the folder: {0}",
        ["No hay grabaciones en {0}"] = "No recordings in {0}",
        ["{0} grabación(es) en {1}"] = "{0} recording(s) in {1}",
        ["Modo privacidad activo"] = "Privacy mode active",
        ["La pantalla está oculta mientras el usuario remoto controla este equipo."] =
            "The screen is hidden while the remote user controls this computer.",
        ["El modo privacidad cubre las pantallas locales con una capa negra que no se captura ni roba la entrada; el usuario local puede desactivarlo con el botón visible."] =
            "Privacy mode covers the local screens with a black layer that is neither captured nor grabs input; the local user can disable it with the visible button.",
        ["Dirección MAC"] = "MAC address",
        ["Introduzca la dirección MAC del equipo remoto:"] =
            "Enter the remote computer's MAC address:",
        ["Introduzca una dirección MAC."] = "Enter a MAC address.",
        ["Permitir ver la pantalla"] = "Allow viewing the screen",
        ["Permitir escuchar el sonido"] = "Allow listening to sound",
        ["Permitir usar el teclado y el ratón"] = "Allow using the keyboard and mouse",
        ["Permitir usar el portapapeles"] = "Allow using the clipboard",
        ["Permitir portapapeles de archivos"] = "Allow file clipboard",
        ["Autorizado para usar el gestor de archivos"] = "Allowed to use the file manager",
        ["Autorizado para leer y guardar cualquier archivo de este equipo con el gestor de archivos remoto"] = "Allowed to read and save any file on this computer with the remote file manager",
        ["Autorizado para bloquear teclado y ratón"] = "Allowed to block keyboard and mouse",
        ["Autorizado para grabar la sesión"] = "Allowed to record the session",
        ["Permitir dibujar en la pantalla"] = "Allow drawing on the screen",
        ["Permitir crear túneles TCP"] = "Allow creating TCP tunnels",
        ["Permitir crear túneles VPN"] = "Allow creating VPN tunnels",
        ["Permitir acceso a Remote Shell"] = "Allow Remote Shell access",
        ["Permitir habilitar modo privacidad"] = "Allow enabling privacy mode",
        ["Permitir reiniciar el equipo"] = "Allow restarting the computer",
        ["Permitir solicitar información del sistema"] = "Allow requesting system information",
        ["Permitir Ctrl+Alt+Del"] = "Allow Ctrl+Alt+Del",
        ["Permitir solicitar derechos ampliados"] = "Allow requesting elevated rights",
        ["Yo: "] = "Me: ",
        ["Sin favoritos"] = "No favorites",
        ["Las conexiones recientes aparecerán aquí."] = "Recent connections will appear here.",
        ["Ninguna sesión coincide con la búsqueda."] = "No session matches the search.",
        ["Autorizado para bloquear el puesto al finalizar"] =
            "Allowed to lock the workstation at the end",
        ["Imprimir archivo desde mi computadora"] = "Print file from my computer",

        // Cadenas escritas directamente en XAML
        ["Invitar"] = "Invite",
        ["Invitar a conectar"] = "Invite to connect",
        ["Tarjetas"] = "Cards",
        ["Lista detallada"] = "Detailed list",
        ["Lista compacta"] = "Compact list",
        ["Invitaciones enviadas"] = "Sent invitations",
        ["📱  Compartir mi ID (QR)"] = "📱  Share my ID (QR)",
        ["📤  Historial de transferencias"] = "📤  Transfer history",
        ["🗒  Registro de conexiones"] = "🗒  Connection log",
        ["📘  Manual de uso"] = "📘  User manual",
        ["⇩  Buscar actualizaciones"] = "⇩  Check for updates",
        ["Buscar por nombre o ID"] = "Search by name or ID",
        ["Buscar por nombre, ID, alias o etiqueta"] = "Search by name, ID, alias or tag",
        ["Historial de transferencias"] = "Transfer history",
        ["Registro de conexiones"] = "Connection log",
        ["Abrir ubicación"] = "Open location",
        ["Borrar historial"] = "Delete history",
        ["Borrar registro"] = "Delete log",
        ["Reenviar"] = "Resend",
        ["Sin transferencias registradas."] = "No transfers recorded.",
        ["Sin conexiones registradas."] = "No connections recorded.",
        ["Cancelar transferencia"] = "Cancel transfer",
        ["Cerrar la sesión"] = "End session",
        ["Compartir mi ID"] = "Share my ID",
        ["Confiar en este contacto (sin ventana de aceptación)"] =
            "Trust this contact (no acceptance window)",
        ["Elegir de contactos o recientes (opcional)"] = "Choose from contacts or recent (optional)",
        ["Escribe este ID en MiDesk desde el otro equipo para conectarte."] =
            "Enter this ID in MiDesk on the other computer to connect.",
        ["Se enviará una invitación al equipo indicado a través del relay. El equipo debe estar en línea."] =
            "An invitation will be sent to that computer through the relay. It must be online.",
        ["¿Puedes conectarte a mi equipo?"] = "Can you connect to my computer?",
        ["ID del equipo (p. ej. 536 213 629)"] = "Computer ID (e.g. 536 213 629)",
        ["Relay host:puerto (p. ej. relay.ejemplo.com:7080)"] = "Relay host:port (e.g. relay.example.com:7080)",
        ["Introduce el ID del equipo al que quieres conectarte."] = "Enter the ID of the computer you want to connect to.",
        ["Compartir este móvil"] = "Share this phone",
        ["Compartir pantalla"] = "Share screen",
        ["Permitir control"] = "Allow control",
        ["Control permitido ✓"] = "Control allowed ✓",
        ["Este equipo no puede recibir ratón ni teclado: activa «Permitir control» (servicio de accesibilidad)."] =
            "This device can't receive mouse or keyboard input: turn on “Allow control” (accessibility service).",
        ["Aviso: este equipo no tiene activado el control remoto (servicio de accesibilidad). Solo se puede ver la pantalla."] =
            "Notice: remote control is off on this device (accessibility service). Only the screen can be viewed.",
        ["Teclado"] = "Keyboard",
        ["Pegar"] = "Paste",
        ["Mensaje…"] = "Message…",
        ["Modo: Trackpad"] = "Mode: Trackpad",
        ["Modo: Toque"] = "Mode: Touch",
        ["Contraseña del equipo remoto"] = "Remote computer password",
        ["Código 2FA del equipo remoto"] = "Remote computer 2FA code",
        ["Remoto: {0}"] = "Remote: {0}",
        ["Enviado: {0}"] = "Sent: {0}",
        ["Error al enviar: {0}"] = "Send error: {0}",
        ["Solicitud de conexión entrante de {0} (ID {1}) desde {2}. ¿Aceptar?"] = "Incoming connection request from {0} (ID {1}) from {2}. Accept?",
        ["Archivo recibido: {0} ({1})"] = "File received: {0} ({1})",
        ["Ya hay una sesión remota en curso. Ciérrala antes de iniciar otra."] = "A remote session is already in progress. Close it before starting another.",
        ["ID no válido: introduce el ID numérico del equipo (6-12 dígitos)."] = "Invalid ID: enter the computer's numeric ID (6-12 digits).",
        ["Conectando con {0}…"] = "Connecting to {0}…",
        ["Desconectar"] = "Disconnect",
        ["Conectado a {0}"] = "Connected to {0}",
        ["Se ha perdido la conexión."] = "Connection lost.",
        ["Desconectado."] = "Disconnected.",
        ["Mi ID: "] = "My ID: ",
        ["ID del equipo remoto"] = "Remote computer ID",
        ["Rápida (40 %, 20 fps)"] = "Fast (40%, 20 fps)",
        ["Fiel (80 %, 10 fps)"] = "Faithful (80%, 10 fps)",
        ["Detalles (90 %, 6 fps)"] = "Details (90%, 6 fps)",
        ["Lista"] = "List",
        ["Compacta"] = "Compact",
        ["Introduzca el ID del equipo remoto y pulse Conectar"] = "Enter the remote computer's ID and press Connect",
        ["Mensaje."] = "Message.",
        ["Desconectado"] = "Disconnected",
        ["Desconectado · "] = "Disconnected · ",
        ["Remoto: "] = "Remote: ",
        ["Conexión finalizada"] = "Connection ended",
        ["Conectado a {0} · {1} fps{2}{3}"] = "Connected to {0} · {1} fps{2}{3}",
        ["Sesión entrante activa de {0}{1} · Host Linux escuchando en {2} · Mi ID: {3}"] = "Incoming session active from {0}{1} · Linux host listening on {2} · My ID: {3}",
        ["Host Linux escuchando en {0} · "] = "Linux host listening on {0} · ",
        ["ID no válido: introduzca el ID numérico del equipo (6-12 dígitos)."] = "Invalid ID: enter the computer's numeric ID (6-12 digits).",
        ["No hay relay configurado."] = "No relay configured.",
        ["Contraseña del equipo remoto:"] = "Remote computer password:",
        ["Introduzca el código de 6 dígitos:"] = "Enter the 6-digit code:",
        ["Acciones de sesión"] = "Session actions",
        ["Buscar acción..."] = "Search action...",
        ["Iniciar / reiniciar"] = "Start / restart",
        ["Shell detenido."] = "Shell stopped.",
        ["Comando..."] = "Command...",
        ["MiDesk - Túnel TCP"] = "MiDesk - TCP tunnel",
        ["Directo (127.0.0.1:local → host:destino)"] = "Direct (127.0.0.1:local → host:target)",
        ["Inverso (host:local → destino local)"] = "Reverse (host:local → local target)",
        ["Puerto local"] = "Local port",
        ["Host destino"] = "Target host",
        ["Puerto destino"] = "Target port",
        ["Puerto destino no válido (1-65535)."] = "Invalid target port (1-65535).",
        ["Acepte esta solicitud solo si confía en el usuario. Concederá acceso remoto a este equipo."] = "Accept this request only if you trust the user. It grants remote access to this computer.",
        ["Pegar imagen del portapapeles"] = "Paste clipboard image",
        ["Recibir archivos arrastrados (ventana XDND)"] = "Receive dragged files (XDND window)",
        ["Activar proxy SOCKS5 (VPN de aplicaciones)"] = "Enable SOCKS5 proxy (app VPN)",
        ["Desactivar proxy SOCKS5"] = "Disable SOCKS5 proxy",
        ["Ruta completa del archivo en el equipo remoto:"] = "Full file path on the remote computer:",
        ["MiDesk - Soltar archivos aquí"] = "MiDesk - Drop files here",
        ["Cambiar nombre."] = "Rename.",
        ["ID copiado:"] = "ID copied:",
        ["{0} añadido a favoritos."] = "{0} added to favorites.",
        ["Renombrar sesión reciente:"] = "Rename recent session:",
        ["No se pudo cambiar el nombre:"] = "Could not rename:",
        ["Sesión quitada:"] = "Session removed:",
        ["Host Linux:"] = "Linux host:",
        ["Cliente listo (host no disponible:"] = "Client ready (host unavailable:",
        ["Equipo {0} quiere conectarse."] = "Computer {0} wants to connect.",
        ["No se pudo conectar:"] = "Could not connect:",
        ["Descubrimiento Linux:"] = "Linux discovery:",
        ["LAN directo"] = "Direct LAN",
        ["Linux: conexión LAN directa a {0}:{1}"] = "Linux: direct LAN connection to {0}:{1}",
        ["LAN directo Linux:"] = "Direct LAN Linux:",
        ["P2P Linux candidato:"] = "P2P Linux candidate:",
        ["Linux: P2P UDP directo a {0} (usado {1})"] = "Linux: direct P2P UDP to {0} (used {1})",
        ["Conectado por P2P UDP."] = "Connected over P2P UDP.",
        ["Linux P2P UDP falló:"] = "Linux P2P UDP failed:",
        ["Linux: P2P TCP directo a {0}:{1}"] = "Linux: direct P2P TCP to {0}:{1}",
        ["Conectado por P2P TCP."] = "Connected over P2P TCP.",
        ["Linux P2P TCP falló:"] = "Linux P2P TCP failed:",
        ["Buscando actualizaciones."] = "Checking for updates.",
        ["Descargando"] = "Downloading",
        ["No se pudo descargar la actualización."] = "Could not download the update.",
        ["Manual: recurso no encontrado."] = "Manual: resource not found.",
        ["Manual:"] = "Manual:",
        ["No se pudo abrir el manual"] = "Could not open the manual",
        ["No se pudo iniciar la salida de audio (pw-cat)."] = "Could not start audio output (pw-cat).",
        ["No se pudo iniciar el micrófono (pw-cat)."] = "Could not start the microphone (pw-cat).",
        ["Copiar mensaje"] = "Copy message",
        ["¿Borrar el historial de chat?"] = "Delete chat history?",
        ["Mensaje de"] = "Message from",
        ["Conéctese primero para enviar archivos."] = "Connect first to send files.",
        ["Enviar archivos al equipo remoto"] = "Send files to the remote computer",
        ["No se pudo enviar el archivo:"] = "Could not send the file:",
        ["Enviando archivo:"] = "Sending file:",
        ["[Archivo enviado: {0}]"] = "[File sent: {0}]",
        ["Transferencia cancelada."] = "Transfer cancelled.",
        ["No se pudo enviar:"] = "Could not send:",
        ["Archivo enviado:"] = "File sent:",
        ["[Transferencia cancelada: {0}]"] = "[Transfer cancelled: {0}]",
        ["Recibiendo"] = "Receiving",
        ["Enviando"] = "Sending",
        ["({0} de {1}){2}"] = "({0} of {1}){2}",
        ["[Archivo recibido:"] = "[File received:",
        ["[Sistema]"] = "[System]",
        ["No hay archivos en el portapapeles."] = "There are no files in the clipboard.",
        ["No hay imagen en el portapapeles."] = "There is no image in the clipboard.",
        ["[Imagen del portapapeles enviada]"] = "[Clipboard image sent]",
        ["No se pudo enviar la imagen:"] = "Could not send the image:",
        ["Conéctese primero para enviar el portapapeles."] = "Connect first to send the clipboard.",
        ["Portapapeles enviado."] = "Clipboard sent.",
        ["Portapapeles recibido."] = "Clipboard received.",
        ["Noticias:"] = "News:",
        ["No hay noticias publicadas o sin conexión con el relay."] = "No news published or no connection to the relay.",
        ["Invitación de"] = "Invitation from",
        ["Quiere conectar con su equipo."] = "Wants to connect to your computer.",
        ["Invitaciones ({0})"] = "Invitations ({0})",
        ["Invitación enviada a"] = "Invitation sent to",
        ["No se pudo enviar la invitación:"] = "Could not send the invitation:",
        ["rápida"] = "fast",
        ["fiel"] = "faithful",
        ["detalles"] = "details",
        ["adaptativa"] = "adaptive",
        ["equilibrada"] = "balanced",
        ["Calidad: {0} ({1} %, {2} fps)."] = "Quality: {0} ({1}%, {2} fps).",
        ["Linux calidad adaptativa: {0} fps → {1} %, {2} fps."] = "Linux adaptive quality: {0} fps → {1}%, {2} fps.",
        ["Conéctese primero para usar Acciones."] = "Connect first to use Actions.",
        ["Proxy SOCKS5 detenido."] = "SOCKS5 proxy stopped.",
        ["No se pudo abrir el proxy SOCKS5:"] = "Could not open the SOCKS5 proxy:",
        ["[Proxy SOCKS5 activo en 127.0.0.1:{0}]"] = "[SOCKS5 proxy active on 127.0.0.1:{0}]",
        ["Conéctese primero para recibir archivos."] = "Connect first to receive files.",
        ["La ventana para soltar archivos ya está abierta."] = "The drop-files window is already open.",
        ["No se encontró xdnd_drop.py."] = "xdnd_drop.py was not found.",
        ["XDND salida:"] = "XDND output:",
        ["Recibidos {0} archivo(s) para enviar."] = "Received {0} file(s) to send.",
        ["XDND:"] = "XDND:",
        ["Ventana para soltar archivos cerrada."] = "Drop-files window closed.",
        ["Arrastre archivos a la ventana «MiDesk - Soltar archivos aquí»."] = "Drag files to the «MiDesk - Drop files here» window.",
        ["No se pudo abrir la ventana XDND:"] = "Could not open the XDND window:",
        ["ID: {0} · Desde: {1}"] = "ID: {0} · From: {1}",
        ["Buscando actualizaciones…"] = "Checking for updates…",
        ["Ya tienes la última versión de MiDesk Linux ({0})."] = "You already have the latest MiDesk Linux version ({0}).",
        ["Hay una versión nueva ({0}) pero el release no incluye el paquete .deb."] = "There is a new version ({0}) but the release does not include the .deb package.",
        ["Hay una versión nueva ({0}). ¿Descargar e instalar ahora?"] = "There is a new version ({0}). Download and install now?",
        ["Descargando {0}…"] = "Downloading {0}…",
        ["Mensaje de {0}: {1}"] = "Message from {0}: {1}",
        ["No se pudo enviar la invitación: el equipo no está conectado a ningún relay."] = "Could not send the invitation: the computer is not connected to any relay.",
    };

    private static readonly KeyValuePair<string, string>[] Prefixes = Map
        .Where(pair => pair.Key.EndsWith(':') || pair.Key.EndsWith('…'))
        .OrderByDescending(pair => pair.Key.Length)
        .ToArray();

    private static readonly Dictionary<string, string> Reverse = BuildReverse();

    private static Dictionary<string, string> BuildReverse()
    {
        var reverse = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var pair in Map) reverse.TryAdd(pair.Value, pair.Key);
        return reverse;
    }

#if WINDOWS
    private static readonly ConditionalWeakTable<DependencyObject, Dictionary<DependencyProperty, string>> Originals = new();
    // Último texto que escribió este servicio en cada propiedad: si el actual no es
    // ese ni el original, lo cambió el código (estado, conexión…) y no se debe pisar.
    private static readonly ConditionalWeakTable<DependencyObject, Dictionary<DependencyProperty, string>> Written = new();
    private static readonly object Gate = new();
    private static bool _initialized;
#endif

    public static string Language { get; private set; } = "es";

    public static void Initialize(string language)
    {
        Language = language == "en" ? "en" : "es";
#if WINDOWS
        if (_initialized) return;
        _initialized = true;
        EventManager.RegisterClassHandler(typeof(Window), FrameworkElement.LoadedEvent,
            new RoutedEventHandler((sender, _) => Apply((Window)sender)));
#endif
    }

    public static void SetLanguage(string language)
    {
        Language = language == "en" ? "en" : "es";
#if WINDOWS
        if (Application.Current is null) return;
        foreach (Window window in Application.Current.Windows) Apply(window);
#endif
    }

    public static string Format(string template, params object[] args) =>
        string.Format(T(template), args);

    public static string T(string? text)
    {
        if (string.IsNullOrEmpty(text)) return "";
        if (Language == "es")
            return Reverse.TryGetValue(text, out var spanish) ? spanish : text;
        if (Map.TryGetValue(text, out var exact)) return exact;

        var start = 0;
        while (start < text.Length && !char.IsLetterOrDigit(text[start])) start++;
        var end = text.Length;
        while (end > start && !char.IsLetterOrDigit(text[end - 1])) end--;
        var core = text[start..end];
        if (core.Length > 0 && Map.TryGetValue(core, out var translated))
            return text[..start] + translated + text[end..];

        foreach (var prefix in Prefixes)
        {
            if (!text.StartsWith(prefix.Key, StringComparison.Ordinal)) continue;
            return prefix.Value + text[prefix.Key.Length..];
        }

        return text;
    }

    /// <summary>Convierte el texto mostrado (posiblemente inglés) al español interno.</summary>
    public static string FromDisplay(string? text)
    {
        if (string.IsNullOrEmpty(text) || Language == "es") return text ?? "";
        foreach (var pair in Map)
        {
            if (pair.Value == text) return pair.Key;
        }
        return text;
    }

#if WINDOWS
    public static void Apply(Window window)
    {
        Translate(window, Window.TitleProperty, window.Title);
        Walk(window);
    }

    private static void Walk(DependencyObject node)
    {
        switch (node)
        {
            case TextBlock textBlock:
                Translate(textBlock, TextBlock.TextProperty, textBlock.Text);
                break;
            case ContentControl content when content.Content is string text:
                Translate(content, ContentControl.ContentProperty, text);
                break;
            case HeaderedContentControl headered when headered.Header is string header:
                Translate(headered, HeaderedContentControl.HeaderProperty, header);
                break;
            case HeaderedItemsControl items when items.Header is string header:
                Translate(items, HeaderedItemsControl.HeaderProperty, header);
                break;
        }

        if (node is FrameworkElement element && element.ToolTip is string tooltip)
            Translate(element, FrameworkElement.ToolTipProperty, tooltip);

        foreach (var child in LogicalTreeHelper.GetChildren(node))
        {
            if (child is DependencyObject dependency) Walk(dependency);
        }
    }

    private static void Translate(DependencyObject node, DependencyProperty property, string? value)
    {
        if (string.IsNullOrEmpty(value)) return;

        string original;
        lock (Gate)
        {
            var map = Originals.GetOrCreateValue(node);
            if (!map.TryGetValue(property, out original!))
            {
                original = value;
                map[property] = original;
            }
        }

        // Texto cambiado por el código desde el último pase: no se pisa con el valor viejo.
        var current = node.GetValue(property) as string;
        string? written;
        lock (Gate) Written.GetOrCreateValue(node).TryGetValue(property, out written);
        if (written is not null && !Equals(current, written) && !Equals(current, original)) return;

        var translated = T(original);
        if (!Equals(current, translated)) node.SetValue(property, translated);
        lock (Gate) Written.GetOrCreateValue(node)[property] = translated;
    }
#endif
}
