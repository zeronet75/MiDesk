# MiDesk — estado y pendientes

Fecha: 2026-12-15. Build: 0/0. Tests: 127/127.

## Pendiente

### Mejoras implementadas y verificadas (2026-12-15)

- Ventana de sesión adaptada al área de trabajo; indicador de ruta en la barra de estado
  (`LAN`, `P2P UDP`, `P2P TCP`, `Relay <endpoint>`).
- Transferencias: progreso con porcentaje/velocidad, cancelación limpia (borra el parcial
  en origen y destino sin cortar la sesión) y sin sobrescritura (`nombre (1).ext`).
- Chat persistente por sesión (`chat-history.json`), copiar mensajes y aviso sonoro/globo
  si la ventana de chat está cerrada o la sesión no tiene foco.
- Invitaciones desde contactos/recientes y libreta, historial de invitaciones enviadas.
- Seguridad: espera progresiva y bloqueo temporal tras 5 intentos fallidos de contraseña/2FA;
  IDs de confianza (Ajustes, libreta o casilla al aceptar una solicitud) sin ventana de
  aceptación (la contraseña/2FA siguen aplicándose si están configurados).
- Portal Wayland: guarda y reutiliza `restore_token` (`~/.config/MiDesk/portal-token`).
- P2P UDP también en el cliente Linux (transporte fiable y anuncio `UDPINFO`).
- Caché del IGD UPnP (`upnp-igd.txt`) validado contra la puerta de enlace.
- Arrastrar y soltar archivos en la sesión y pegar imágenes del portapapeles.
- Reconexión automática con backoff exponencial + jitter y reintento inmediato al cambiar
  la red o reanudar el equipo.
- Calidad adaptativa automática desde el menú Calidad y Ajustes.
- Buscador en el menú Acciones.
- Verificado en sesión real portátil→PC: ruta LAN en la barra, chat persistente tras
  reconectar, transferencia de 8 MB con progreso y sin sobrescritura, cancelación de 60 MB
  sin dejar parcial ni caer la sesión. Tests nuevos: confianza automática, bloqueo tras
  5 fallos y cancelación de archivos.
- Verificado el 2026-12-15 con automatización real:
  - Wayland/Zorin: primer arranque con diálogo real de GNOME aceptado por AT-SPI,
    `restore_token` guardado (36 caracteres), segundo arranque sin diálogo con
    `SelectSources (con restore_token)` y frames PipeWire; añadido `keepalive-time=150`
    a `pipewiresrc` para que lleguen frames con pantalla estática tras restaurar sesión.
  - Windows portátil→PC: pegar imagen (PNG 320×200 recibido), buscador de Acciones
    (filtro «archivo» → 4 acciones), calidad adaptativa (log: 13 fps → 75 %, 16 fps)
    y arrastrar/soltar archivo de 2 MB (`effect=Copy`, recibido en el host).
  - Automatización guardada en `deploy/qa/` (`verify-wayland-restore.sh`,
    `atspi_accept_portal.py`, `portal_check_frame.py`, `verify-windows-session.ps1`).

### Correcciones de rendimiento y suspensión (2026-12-15)

- **P2P UDP lento**: ventana 128→512 paquetes, buffers UDP 4 MB en cliente y listener,
  bombeo por señal (sin espera fija de 25 ms), RTO 150 ms y prioridad del candidato LAN
  (se evita el hairpinning público). Verificado PC→Zorin: `P2P UDP conectado con
  192.168.1.46:7070`, 15 fps estables y archivo de 8 MB en 0,58 s (~14 MB/s).
- **Pantalla negra tras suspensión del Zorin**: la sesión del portal moría tras ~5 min de
  inactividad (`stream error: target not found`) y el host seguía enviando el último frame.
  Ahora:
  - se inhibe el blanqueo/suspensión de GNOME mientras hay sesión remota activa
    (`idle-delay=15 s` de prueba durante 26 s: pantalla sin blanquear y sesión viva);
  - `LinuxPortalCapture` detecta EOF/error, deja de servir frames cacheados y
    `LinuxHost` reinicia el portal automáticamente con `restore_token` (verificado
    matando `gst-launch`: reinicio en ~0,15 s y sesión intacta a 15 fps);
  - el helper `pipewiresrc` usa `framerate=30` para admitir el fps objetivo adaptable, y
    se omiten frames idénticos para no recodificar JPEG en pantalla estática.
- **Calidad adaptativa**: ajuste suave (baja calidad de 6 en 6 antes que fps; sube hasta
  75 % si se sostiene el objetivo); sin oscilación en sesión real (15 fps → 73 %, 15 fps).
- **Control remoto en Wayland (Zorin)**: XTest/XWarpPointer no mueve el puntero nativo.
  Ahora el host Linux inyecta ratón absoluto y teclado por `/dev/uinput`
  (`LinuxUInput.cs`), con X11/XTest como respaldo. Regla udev
  `deploy/linux/60-midesk-uinput.rules` (incluida en el `.deb`). Verificado desde el PC:
  clic derecho remoto abrió el menú contextual del escritorio del Zorin y Escape lo cerró.
- **Barra de estado del cliente Linux**: muestra `Sesión entrante activa de <ID>` cuando
  el Zorin actúa como host (antes ponía «Desconectado» porque solo miraba conexiones
  salientes).

### Paridad del cliente Linux (2026-12-15)

Portado a `MiDesk.Linux`/`MiDesk.Core`:
- Transferencias: múltiples archivos, progreso con %/velocidad, cancelación, panel de
  archivos, pegar imagen del portapapeles y archivos del portapapeles. **Arrastrar y
  soltar directo sobre la ventana principal**: se parchea `Avalonia.X11.dll` 11.3.23
  (proyecto `tools/avalonia-x11-patch`) para implementar XDND como destino
  (`XdndAware`, `XdndEnter/Position/Status/Leave/Drop/Finished`, lectura de
  `XdndSelection`/`text/uri-list`, `RawDragEvent`). `MiDesk.Linux` acepta
  `DataFormat.File` en `DragOver` y encola los archivos en `Drop`. La ventana auxiliar
  `xdnd_drop.py` se conserva como respaldo. Verificado con origen GTK3 X11/XWayland:
  varios archivos (con espacios y acentos) soltados sobre la ventana principal
  llegaron al PC sin abrir la ventana auxiliar, y cancelar el arrastre no envía nada.
- Chat: copiar mensajes con menú contextual, avisos de escritorio (`notify-send`) y sonido
  (`pw-play`) si la ventana no tiene foco; historial persistente ya compartido.
- Calidad: selector de presets y calidad adaptativa suave; se envía al host al conectar.
- Menú **Acciones** con buscador (`ActionsDialog`): descargar archivo del host, portapapeles,
  Remote Shell, túnel TCP directo/inverso, proxy SOCKS5, sonido/micrófono, bloqueo, cierre de
  sesión, reinicio, cambio de usuario, elevación, Ctrl+Alt+Del y privacidad.
- Host Linux: `file_get`, Remote Shell (`/bin/bash` o `/bin/sh`), túneles TCP directos e
  inversos, acciones de sistema (`lock`, `logoff`, `restart` si hay permiso) y diálogo de
  consentimiento con selección de permisos y «confiar siempre en este equipo».
- Verificado en real: descarga host Linux→invitado Windows (`prueba_host_linux.txt`);
  invitado Linux conectado al PC por P2P UDP a 13 fps con barra nueva y diálogo de Acciones
  con buscador; sesión principal PC→Zorin de nuevo a 15 fps.
- Sigue siendo exclusivo de Windows (no portable sin dependencias externas): captura
  DXGI/GDI, WASAPI, `InputInjector`, grabación MP4 con Media Foundation, impresora virtual
  con driver `Microsoft Print To PDF`, WireGuard automático y pizarra superpuesta WPF.
  Los túneles/shell/SOCKS/avisos nuevos están compilados y expuestos en la UI; no todos
  los flujos se probaron de extremo a extremo en esta sesión.
- **Pruebas E2E Linux invitado → Windows host (2026-12-15)**:
  - Remote Shell: `echo MIPRUEBA_SHELL` ejecutado en el PC y salida visible.
  - Túnel TCP directo: `127.0.0.1:8080` en Zorin → `127.0.0.1:80` del PC;
    servidor de prueba respondió `MIPRUEBA_TUNEL`.
  - SOCKS5: negociación `05 00`, CONNECT a `127.0.0.1:80` vía túnel y respuesta recibida.
  - Pegar imagen: `gnome-screenshot -c` + `Ctrl+V` → `portapapeles_20261215_152006.png`
    (1,9 MB) recibido en el PC.
  - Notificaciones: chat del host Windows mostró banner GNOME «Mensaje de MiDesk» y quedó
    en `chat-history.json`.
  - Arrastrar/soltar externo: **directo sobre la ventana principal mediante XDND en
    `Avalonia.X11.dll` parcheado** (`tools/avalonia-x11-patch`). Origen GTK X11/XWayland
    soltó un archivo y dos archivos con espacios/acentos; `DRAG_DATA_GET`/`DRAG_END` y
    recepción en el PC (`MIPRUEBA_XDND_DIRECT`, `MULTI_UNO`, `MULTI_ACENTOS`) sin abrir
    `xdnd_drop.py`; un arrastre cancelado antes de soltar no envió archivo. La ventana
    auxiliar `xdnd_drop.py` sigue disponible como respaldo.

### Proyectos grandes

1. **P2P UDP (hole punching) — implementado; falta validar entre dos redes no simétricas**
   - Implementado: transporte fiable sobre UDP (`ReliableUdpStream`: fragmentación, ACK
     acumulativo, ventana, retransmisión y handshake SYN/SYN-ACK), listener UDP en el host
     con STUN sobre el mismo socket (`UdpP2pListener`), anuncio `UDPINFO` y
     `CANDIDATES` extendido en los relays, e intento UDP (2 s para el saludo, ampliable a
     150 s) antes del TCP directo y del relay.
   - Verificado: tests unitarios de transporte fiable + TLS/protocolo sobre UDP; en la LAN
     real portátil → PC conectó por `P2P UDP directo a 87.219.136.210:27869, 192.168.1.37:7075`
     (sesión aceptada y captura activa).
   - Queda pendiente probarlo entre dos redes con NAT cónico/`EndpointIndependent`; en la
     red actual el NAT simétrico (`AddressDependent`) impide el hole punching por internet
     y la conexión cae a TCP directo/relay como antes.




### Operación y uso

- **Cliente Linux (Zorin)**: `~/.local/share/midesk-linux/MiDesk.Linux`, lanzador en el menú
  de aplicaciones y autoarranque en `~/.config/autostart/midesk-linux.desktop`. En Wayland
  el host pide el diálogo ScreenCast de GNOME (elegir pantalla y Compartir).

- **VPN WireGuard**:
  - abrir **51821/UDP** en cada router nuevo;
  - tener WireGuard instalado en ambos equipos (no se empaqueta).
- **Relay del VPS (Clouding)**: el servidor está **archivado**; IP `46.183.117.181` y DNS
  `vps.movileslaguna.com` se conservan, pero el relay no está activo mientras siga archivado.
  Para reactivarlo: Ajustes → Conexión → «Relay del VPS» o `deploy/relay/vps-relay.ps1 on`.
  Ya tiene instalado el binario actualizado (NEWS, INVITE, UDPINFO y CANDIDATES extendido)
  y `news.json` en `/opt/midesk-relay`; si se publican noticias nuevas, copiar
  `deploy/relay/news.json` allí.
- **Reglas estáticas de la Livebox** (el SSDP del router es intermitente, no se puede depender
  del UPnP): mantener el reenvío de **7075 TCP** (y 7080 TCP, 51821 UDP) hacia `192.168.1.37`
  y **7081 TCP** hacia `192.168.1.46`.
