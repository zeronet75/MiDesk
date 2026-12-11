# MiDesk

Clon funcional de escritorio remoto inspirado en la estructura de AnyDesk.
C# + WPF (.NET 11). **Sin licencia, sin límites de tiempo ni de funciones.**

## Qué incluye

- **Pantalla, teclado y ratón** en tiempo real (JPEG + SendInput).
- **Captura DXGI Desktop Duplication** con multi-monitor y DPI (`PerMonitorV2`), **GDI como respaldo**
  si el monitor no se puede duplicar (RDP, acceso perdido, sin GPU).
- **LAN**: conexión por ID con descubrimiento UDP automático, o por `IP:puerto`.
- **Internet**: mediante un **servidor relay** propio que empareja dos equipos por ID
  (equivalente funcional a la red de relays de AnyDesk).
- **Cifrado TLS** de la sesión con **fijado de certificado** (huella SHA-256).
- **Contraseña** con PBKDF2 y **aceptación manual** o **acceso desatendido**.
- **Autenticación de dos factores (TOTP)** además de la contraseña.
- **Modo privacidad**: oculta la pantalla local durante la sesión.
- **Túneles TCP**: reenvía un puerto local (loopback) a un destino accesible desde el host.
- **Remote Shell**: CMD o PowerShell con salida en vivo.
- **Audio bidireccional**: sonido del sistema (WASAPI loopback) y micrófono, normalizado a
  48 kHz/16 bits/estéreo, con selección de dispositivo y marcas de tiempo por bloque.
- **Grabación MP4** (Media Foundation, H.264 + AAC) de la sesión o de la pantalla local,
  con línea de tiempo sin deriva, aviso «● Grabando» y cierre correcto al parar o perder la sesión.
  La pista de audio se incluye si el sonido remoto está activo al empezar a grabar (el micrófono no se mezcla).
- **Permisos por sesión** (pantalla, control, portapapeles, archivos, etc.).
- **Multimonitor**, calidad/FPS ajustables, pantalla completa.
- **Chat**, **portapapeles** de texto, **transferencia de archivos** por trozos.
- **Libreta de direcciones** con favoritos, etiquetas y MAC para **Wake-On-LAN**.
- **Configuración** con la misma estructura de secciones que AnyDesk.
- **Menú ☰**, pestañas (Noticias, Favoritos, Sesiones Recientes, Descubierto, Invitaciones)
  y estética oscura similar.

## Requisitos

- Windows 10/11.
- .NET 11 (SDK para compilar; runtime de escritorio para ejecutar).

## Compilar y ejecutar

```powershell
cd "D:\Proyecto test"
dotnet build
dotnet test
dotnet run --project MiDesk
```

El ejecutable queda en `MiDesk\bin\Debug\net11.0-windows\MiDesk.exe`.

## Seguridad de la conexión

- El host publica la **huella SHA-256** de su certificado junto al ID: en la respuesta de
  descubrimiento (LAN) y en el registro del relay (internet).
- El invitado **exige** esa huella; si no coincide, aborta con
  «el certificado del equipo no coincide».
- En conexiones manuales por `IP:puerto` la huella debe introducirse la primera vez
  (aparece en el host en *Configuración → Cuenta*) y queda guardada en
  `%APPDATA%\MiDesk\knownhosts.json`.
- El relay solo empareja y reenvía bytes; no puede descifrar pantalla, entrada ni archivos.

## Uso en la misma red

1. Ejecute MiDesk en ambos equipos.
2. Introduzca el **ID** del otro equipo (o `IP:7070`) y pulse **→**.
3. El otro equipo verá la solicitud y podrá aceptar con los permisos que quiera.

Para acceso sin confirmación: Configuración → Acceso → contraseña + «Permitir acceso no vigilado».

## Uso por internet (relay)

AnyDesk usa su red global de relays; MiDesk usa **su propio relay**.

1. Copie `MiDesk.Relay` a un servidor con IP pública (VPS) o a un equipo con el puerto abierto.
2. Compílelo y ejecútelo:

```powershell
cd "D:\Proyecto test\MiDesk.Relay"
dotnet build
dotnet run -- 7080
```

3. Abra el puerto **7080/TCP** en el cortafuegos del servidor.
4. En **ambos** equipos: Configuración → Conexión → *Servidor relay* = IP o dominio del VPS,
   *Puerto* = 7080, *Usar relay* activado. Reinicie MiDesk.
5. Conecte por el **ID** del otro equipo: si no está en la LAN, se usará el relay.

El relay solo reenvía bytes; la sesión va cifrada con TLS de extremo a extremo entre los
dos equipos. El relay no descifra el contenido, pero sí conoce los IDs y los emparejamientos.

> Si no quiere montar un relay, también puede usar una VPN (Tailscale, WireGuard, ZeroTier)
> y conectar por `IP:7070` como si estuvieran en la misma red.

## Estructura del proyecto

| Archivo | Contenido |
|---|---|
| `MainWindow.xaml` | Ventana principal, pestañas, menú ☰ |
| `SessionWindow.xaml` | Visión remota, menús de sesión, chat |
| `IncomingWindow.xaml` | Solicitud de conexión y permisos |
| `SettingsWindow.xaml` | Configuración con barra lateral |
| `AddressBookWindow.xaml` | Libreta de direcciones |
| `PasswordWindow.xaml` | Contraseña (preguntar/cambiar) |
| `Services/RemoteHost.cs` | Servidor: handshake, captura, entrada, archivos |
| `Services/RemoteGuest.cs` | Cliente: handshake, recepción, envío |
| `Services/RelayClient.cs` | Registro y emparejamiento vía relay |
| `Services/SecureTransport.cs` | TLS con certificado autofirmado |
| `Services/ScreenCapturer.cs` | Captura GDI + JPEG |
| `Services/InputInjector.cs` | SendInput (ratón/teclado) |
| `Services/DiscoveryService.cs` | Descubrimiento UDP por ID en LAN |

## Autoprueba

```powershell
.\MiDesk.exe --selftest
```

Arranca un host y un invitado en el mismo proceso, comprueba el handshake, los monitores
y la recepción de fotogramas, y escribe el resultado en
`%APPDATA%\MiDesk\selftest.log`.

## Pendiente / no implementado

- VPN (requiere driver TUN).
- Impresora remota (requiere driver).
- Inicio automático con Windows.
- El canal de control del relay (IDs/tokens) no va cifrado; el contenido de la sesión sí.
- El certificado es autofirmado y se autentica por **pinning** (huella), no por una CA.

## Riesgos residuales (documentados)

- **Primer contacto por ID**: la huella llega por descubrimiento UDP sin autenticar. Es TOFU:
  un atacante en la LAN podría suplantar el primer contacto; a partir de ahí, el pin por ID
  detecta el cambio y bloquea.
- **Relay comprometido**: el relay es el rendezvous. Un relay hostil puede anunciar su propia
  huella y hacer MITM. El pin protege frente a terceros, no frente al propio relay.
- **Clave del certificado**: el PFX se guarda sin contraseña en `%APPDATA%\MiDesk`. Quien lea
  ese perfil puede suplantar la identidad TLS del equipo; proteja la cuenta de Windows.
- **Canal de control**: `REG`/`CONNECT`/`PAIRED` no van cifrados; no transportan pantalla,
  entrada ni archivos.

## Nota legal

Proyecto propio para uso personal/educativo. La estructura de menús está inspirada en
AnyDesk, pero no se copian binarios, iconos, logotipos ni recursos propietarios.
