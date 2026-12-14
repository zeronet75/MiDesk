# Cliente MiDesk para Linux (Ubuntu / Zorin)

Cliente Avalonia (.NET 8) basado en el núcleo portable `MiDesk.Core`. Funciona como
**invitado** y como **host** (captura/entrada X11).

## Qué incluye

### Invitado
- Conexión por ID a través de los relays (`midesk.movileslaguna.com:7080` y `:7081`
  por defecto; se guarda en `~/.config/MiDesk/config.json`).
- TLS obligatorio con fijado de huella SHA-256 y `knownhosts.json`.
- Diálogos de contraseña y código 2FA.
- Visualización de la pantalla remota (JPEG).
- Ratón (mover, botones izquierdo/derecho/medio, rueda) y teclado.
- **Sonido remoto** y **micrófono** mediante `pw-cat` (PipeWire/PulseAudio) a 48 kHz,
  16 bits, estéreo.
- **Chat**, **envío de archivos**, **portapapeles bidireccional**, **noticias** e
  **invitaciones** (recibir/aceptar/eliminar e invitar por ID).

### Host
- Escucha TCP en `ListenPort` (7070) y se registra en los relays.
- Handshake TLS, contraseña/2FA, diálogo de consentimiento en la UI.
- Captura de pantalla X11 (`XGetImage`) con codificación JPEG (SkiaSharp).
- Inyección de ratón/teclado X11 (`XWarpPointer` + XTest).
- Recepción de archivos, chat y portapapeles.

Limitación conocida: en una sesión **Wayland nativa de GNOME**, la captura X11 del root
(`XGetImage`) no está permitida por el compositor; el host funciona en sesiones X11/Xorg
(o Xvfb). Para Wayland nativo habría que usar el portal ScreenCast/PipeWire.

## Compilar y publicar

```powershell
dotnet publish MiDesk.Linux -c Release -r linux-x64 --self-contained true -o publish\linux-client
```

## Instalar en Linux

Instalación local (sin root) y autoarranque opcional:

```bash
bash deploy/linux/install.sh /ruta/a/publish/linux-client --autostart
```

Crea el lanzador en `~/.local/share/applications/midesk-linux.desktop` y copia la app
en `~/.local/share/midesk-linux`.

También se puede construir un `.deb` (en Ubuntu/Zorin, con `dpkg-deb`):

```bash
bash deploy/linux/build-deb.sh /ruta/a/publish/linux-client midesk-linux_0.1_amd64.deb
sudo apt install ./midesk-linux_0.1_amd64.deb
```

Dependencias típicas de Avalonia y audio: `libx11-6 libxtst6 libice6 libsm6
libfontconfig1 pipewire-bin` (PipeWire/PulseAudio ya viene en Zorin/Ubuntu).
