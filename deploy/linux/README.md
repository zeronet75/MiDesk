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
- Handshake TLS, contraseña/2FA y diálogo de consentimiento en la UI.
- Captura de pantalla:
  - X11 con `XGetImage` + JPEG (SkiaSharp) en sesiones X11/Xorg/Xvfb;
  - Wayland nativo con **xdg-desktop-portal ScreenCast** + GStreamer/PipeWire
    (`portal_capture.py`, incluido en el binario). GNOME pedirá elegir la pantalla y
    pulsar «Compartir» (es su diálogo de seguridad; el frame se cachea y se reenvía a
    la tasa configurada aunque la pantalla no cambie).
- Inyección de ratón/teclado X11 (`XWarpPointer` + XTest).
- Audio en ambos sentidos con `pw-cat`:
  - sonido del sistema del host hacia el invitado (loopback `@DEFAULT_MONITOR@`);
  - micrófono del invitado reproducido en el host.
- Recepción de archivos, chat y portapapeles.

### Funciones del invitado (paridad)

- Transferencias múltiples con progreso/cancelación, pegar imagen y enviar archivos del
  portapapeles. **Arrastrar y soltar directo sobre la ventana principal** funciona con el
  `Avalonia.X11.dll` parcheado que se incluye en el paquete y en `publish/linux-client`
  (XDND nativo; ver `tools/avalonia-x11-patch`). La ventana auxiliar
  Acciones → «Recibir archivos arrastrados (ventana XDND)» (`xdnd_drop.py`) se mantiene
  como respaldo. Alternativas: selector múltiple de «Archivo» o portapapeles.
- Selector de calidad y calidad adaptativa; avisos de escritorio/sonido de chat e
  invitaciones; menú **Acciones** con buscador: Remote Shell, túneles TCP directos e
  inversos, proxy SOCKS5, descarga desde el host, sonido/micrófono, privacidad y acciones
  de sistema.
- Host Linux: descarga de archivos (`file_get`), Remote Shell, túneles TCP directos e
  inversos, acciones de sistema y consentimiento con permisos seleccionables.

### Novedades

- **P2P UDP** en el cliente Linux: el host anuncia `UDPINFO` al relay y el invitado intenta
  UDP fiable, luego TCP directo y, si falla, el relay.
- **Portal Wayland**: guarda el `restore_token` del ScreenCast en
  `~/.config/MiDesk/portal-token` para reutilizar el permiso de captura en lanzamientos
  posteriores (el portal decide si vuelve a pedir confirmación). El helper usa
  `keepalive-time=150` en `pipewiresrc` para que sigan llegando frames aunque la pantalla
  esté estática al reanudar la sesión restaurada, y `framerate=30` para el fps adaptable.
- **Sesión remota estable**: mientras hay una sesión activa se inhibe el blanqueo/suspensión
  de GNOME (`idle_inhibit.py`); si el pipeline del portal muere o se suspende el equipo,
  `LinuxPortalCapture` lo detecta y `LinuxHost` reinicia el portal con `restore_token`
  automáticamente. Los frames idénticos no se recodifican.
- **Chat persistente**, **IDs de confianza**, **bloqueo tras intentos fallidos** y archivos
  recibidos sin sobrescritura (`nombre (1).ext`).

Requiere `python3-gi`, `gstreamer1.0-pipewire`, `gstreamer1.0-tools` y `gstreamer1.0-plugins-base`
para el modo host en Wayland, y `pipewire-bin` para audio (vienen en Zorin/Ubuntu estándar).

Para controlar ratón y teclado en Wayland el host usa `/dev/uinput`; instala una vez la
regla udev para dar acceso al usuario de la sesión (sin ejecutar MiDesk como root):

```bash
sudo cp deploy/linux/60-midesk-uinput.rules /etc/udev/rules.d/
sudo udevadm control --reload-rules
sudo udevadm trigger /sys/class/misc/uinput
```

Si `/dev/uinput` no es accesible, MiDesk avisa en el log y cae al método X11/XTest
(solo válido para aplicaciones X11/XWayland, no para el escritorio Wayland nativo).
El paquete `.deb` generado con `build-deb.sh` incluye la regla udev y la recarga al instalar.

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
