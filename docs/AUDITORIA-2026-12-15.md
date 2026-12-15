# Auditoría MiDesk — 15/12/2026

Alcance: núcleo/red/seguridad, UI y menús WPF, servicios Windows, cliente Linux y
flujos reales PC ↔ portátil Windows y Zorin ↔ PC.

## Resultado de compilación y pruebas

- `dotnet build -c Release`: **0 advertencias, 0 errores**.
- `dotnet test MiDesk.Tests -c Release`: **199/199 correctas** (incluye
  `AuditCoreTests`, `AuditNetworkTests`, `AuditUiTests`, `AuditRecordingTests` y
  `AuditWindowsTests`).
- `MiDesk.exe --selftest`: `SELFTEST OK` (frames y chat recibidos).
- `dotnet publish MiDesk.Linux -c Release -r linux-x64 --self-contained`:
  publicado y desplegado en Zorin con `Avalonia.X11.dll` parcheado (XDND).

## Correcciones confirmadas

### Núcleo, red y seguridad

- Escrituras de configuración atómicas y con bloqueo; historial/confianza
  consistente; nombres únicos sin TOCTOU (`FileNames`).
- TLS P2P con fijado de huella; cierre ordenado de UDP/FIN y validación de origen;
  sesiones concurrentes rechazadas; cancelación y `file_error` en transferencias.
- Túneles normales, inversos y SOCKS sin carreras; buffer pendiente para el primer
  paquete del túnel inverso.
- Descubrimiento LAN por broadcast en todas las interfaces IPv4 y filtrado del
  propio ID.
- Límites y autenticación del relay (INVITE/RelayClient); STUN/NAT/TOTP/identidad
  y streams revisados.

### Windows (UI y servicios)

- Libreta: revocación de confianza; ajustes muertos y buscador; tema; localización
  básica; URLs de noticias; ciclo de vida de ventanas hijas y diálogos.
- Sesión: cierre correcto de entrante aceptada, reconexión por dirección, mapeo de
  vista Uniform/Fill/None, pizarra, limpieza de menús y nombres únicos.
- Privacidad: `PrivacyOverlay` opaco excluido de captura y forzado temporal de GDI
  (DXGI Desktop Duplication ignora `SetWindowDisplayAffinity`). Verificado que el
  invitado ve el escritorio real y el clic remoto atraviesa el overlay.
- Grabación MP4: limpieza y finalización del writer, sincronización A/V, cola y
  pista de audio.
- Captura DXGI (formatos/dispose), audio, entrada extendida/liberación,
  NAT-PMP/UPnP, portapapeles acotado, captura Segura (SAS), impresora virtual,
  WireGuard, WakeOnLan multi-interfaz, DDNS/Clouding y arranque.

## Verificación real realizada

- PC ↔ portátil Windows: conexión directa automática con IDs de confianza
  temporales; sesión P2P UDP ~13–16 fps; monitores, vista/calidad/teclado; chat en
  ambos sentidos; envío y descarga de archivos; Remote Shell; túnel TCP; captura
  PNG; grabación de sesión MP4; grabación de pantalla con pista `soun`; privacidad
  (brillo antes/durante/después ≈68 y clic-through en Inicio); menús
  Acciones/Pantallas/Vista/Calidad/Teclado; Ajustes (16 categorías y filtro);
  Libreta CRUD/import/export.
- Zorin Linux (último build) como invitado: conexión P2P UDP al host PC, captura,
  chat (recibido en PC), portapapeles (recibido en PC), menú Acciones y filtro,
  apertura de Remote Shell. El host Linux (portal ScreenCast/PipeWire, uinput,
  XDND directo) ya había quedado verificado con el build inmediatamente anterior;
  el único cambio posterior en `MiDesk.Linux/LinuxHost.cs` fue el ajuste de firma
  de `Protocol.ReceiveAsync`.

## Configuración temporal restaurada

- PC y Zorin: `TrustedIds` vacío y permisos por defecto originales restaurados
  desde copia de seguridad. Contactos/archivos de prueba eliminados.
- Portátil Windows: pendiente de restauración cuando vuelva a estar accesible
  (quedó suspendido/desconectado al finalizar las pruebas).

## Riesgos y huecos aceptados

- P2P UDP entre dos redes con NAT no simétrico no se pudo probar en esta red
  (NAT `AddressDependent`); queda cubierto por tests y por TCP directo/relay.
- Funciones que requieren hardware/admin (impresora virtual, WireGuard real,
  apagado de monitor, actualizaciones de Windows) solo tienen cobertura unitaria
  y revisión de código; no se ejecutaron todas en real para no interrumpir el
  equipo.
- La grabación MP4 puede descartar muestras si el codificador va lento; queda
  registrado en log en lugar de bloquear la sesión.
