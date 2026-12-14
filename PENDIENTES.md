# MiDesk — estado y pendientes

Fecha: 2026-12-11. Build: 0/0. Tests: 105/105. Autoprueba: OK.

## Hecho

- Conexión directa/relay, TLS con pinning, 2FA, permisos por sesión y multi-sesión.
- Pantalla DXGI con GDI de respaldo, multi-monitor y PerMonitorV2. Captura física por monitor probada
  (`CaptureTests`); **DPI mixto A MEDIAS**: falta probar dos monitores con escalas distintas.
- Consentimiento interactivo y permisos por sesión probados: aceptar con permisos concretos y rechazar (`ConsentTests`).
- Teclado/ratón, multi-monitor, calidad/FPS, ViewMode.
- Chat, portapapeles de texto y **archivos bidireccionales + portapapeles de archivos**.
- Audio WASAPI (loopback + micrófono), selección de dispositivo y **mezcla de micrófono en la grabación**.
- Grabación MP4 H.264+AAC de sesión y pantalla, aviso «● Grabando», cierre y parada abrupta.
  La grabación de pantalla incluye **audio del sistema y micrófono mezclado** con relleno de silencio.
  **HECHO y validado**: 10 min reales a 1920×1080/15 fps con audio, 606,4 s, 9096 fotogramas de vídeo,
  28425 tramas AAC, deriva **0,046 ms**; ffprobe confirma pistas, fps y duración, ffmpeg busca a 300 s y
  VLC reproduce el tramo. Parada a mitad: archivo finalizado y reproducible. Desactivada por defecto por privacidad.
- Acciones de sistema (lock/logoff/restart/switch/elevate/sas) e **impresión remota de archivos**.
- **Túnel TCP directo e inverso**, **proxy HTTP CONNECT (Basic y NTLMv2)** aplicado al relay.
- **Pizarra blanca** con overlay host y dibujo en el invitado.
- Bandeja, minimizar a bandeja, autoarranque, notificaciones, reproductor de grabaciones y WOL.
- Libreta con favoritos, WOL, **import/export JSON**, **multi-agenda** y **etiquetas jerárquicas** con filtros.
- **Tema claro/oscuro** con cambio en caliente y opción de seguir la configuración del sistema.
- **Cursor remoto real**: forma y transparencia del puntero del host, con su punto activo, en DXGI y GDI; se puede ocultar desde el invitado.
- **Proxy NTLMv2**: negociación automática Basic/NTLM según el reto 407, con MD4/HMAC-MD5 y prueba de integración.
- **Idiomas español/inglés** con cambio en caliente y traducción de ventanas, ajustes, menús y diálogos.

## Pendiente

1. **VPN** real (driver TUN/WinTun) e **impresora virtual** (driver/port monitor). La impresión de archivos ya funciona.
2. **Invitaciones y Noticias** reales (requieren backend de cuentas).
3. **Portabilidad a Ubuntu**: núcleo separado + Avalonia + PipeWire/X11/PulseAudio/FFmpeg. El relay ya es portable.
4. **P2P propio — FASES 1 Y 2a HECHAS; FASE 2b PENDIENTE** (aprobado):
   - Fase 1: `REG` publica puerto directo e IP LAN; el relay responde `CANDIDATES` con huella y endpoint;
     el invitado intenta TLS directo con fijado de huella y cae al relay si falla.
   - Fase 2a: mapeo automático con **UPnP IGD** y **NAT-PMP**, opción `P2pUpnp` (desactivada por defecto),
     y borrado del mapeo al salir. Probado en una red con doble NAT: puerto 7075 accesible desde internet.
   - Relay de pruebas: `MiDesk.Relay` en el PC, 7080 abierto en ambos routers; el host anuncia IP pública
     por STUN y el relay devuelve `87.219.136.210:7075` como candidato (hairpin corregido).
   - Fase 2b (parcial): **cliente STUN**, detección de NAT (`OpenInternet`, `EndpointIndependent`,
     `AddressDependent`, `Cgnat`), **keepalive TCP** y **renovación NAT-PMP**. Con pruebas.
   - Hole punching: **BLOQUEADO en esta red** por NAT simétrico (`AddressDependent`); requiere transporte
     fiable sobre UDP y pruebas con dos redes. La ruta directa actual usa UPnP/NAT-PMP + puerto abierto.
   - Implementación propia; no copiar código ni usar la red de AnyDesk/RustDesk.

---

## Sesión 2026-12-12 (pruebas PC <-> portátil)

Equipos: PC 273610213 y portátil DESKTOP-5TF3FR7 (536213629, usuario jose,
SSH 192.168.31.237). Paquete: D:\MiDesk-win-x64.zip.

### Hecho y verificado

- Clic con coordenadas reales (antes pulsaba en 0,0).
- Portapapeles bidireccional (por Win32; el host corre en MTA).
- Menús del tema, campo de ID sin recorte, minimizar/cerrar en la sesión.
- Icono multi-tamaño embebido en el ejecutable.
- 120 s de margen para aceptar una conexión (antes 10).
- Grabaciones MP4 finalizadas al cerrar la aplicación.
- Varios relays con failover (ExtraRelays) y reconexión automática de la sesión.
- Verificado en LAN, por internet (relay) y desde la red móvil.

### Pendiente

1. **Audio**: verificado que llega y se graba (H.264 + AAC 48 kHz estéreo, ffprobe OK).
   Falta: comprobación auditiva en el PC, sentido inverso (PC a portátil), micrófono y
   selección de dispositivo concreto (AudioRenderDevice / AudioCaptureDevice).
2. **Acceso desatendido con contraseña** en el portátil: descartado por ahora. Sin él,
   la reconexión automática vuelve a pedir consentimiento en cada conexión.
3. **P2P UDP**: hole punching sin implementar; la red del usuario es NAT simétrico.

### Nota sobre git

El "ruido" de dos commits era solo del mensaje de git commit: los diffs reales son
limpios (5/2, 147/53, 207/12). Los archivos del working tree están en CRLF con
core.autocrlf=true. No hay nada que reescribir.

---

## Sesión 2026-12-12/13 (relays, DDNS y acceso desatendido)

### Hecho y verificado

- **Relay como servicio de Windows** en el PC: MiDeskRelay, automático, con watchdog,
  log en `C:\ProgramData\MiDeskRelay\relay.log` y regla de firewall para el .exe nuevo.
- **Relay como servicio de Linux** en el portátil Zorin: `midesk-relay.service`
  (systemd, `enabled`, `Restart=always`) en el puerto **7081**;
  `install.sh` acepta el puerto y detiene el servicio antes de copiar.
- **Dos relays con el mismo nombre**: `midesk.movileslaguna.com:7080` (PC) y `:7081` (Zorin).
  Mapeos: Livebox 7081 → 192.168.1.11:7081; Xiaomi 7081 → 192.168.31.9:7081.
- **Failover rápido**: el pool prueba primero los relays ya conectados y usa 4 s por relay;
  medido de ~19 s a ~6 s. Probado con el relay del PC realmente parado.
- **DDNS propio con Cloudflare**: `midesk.movileslaguna.com` → A, sin proxy, TTL 120.
  Token `midesk-ddns` con permiso solo DNS:Edit sobre movileslaguna.com, guardado con DPAPI.
  La actualización va **dentro de MiDesk** (cada 8 h), sin tareas ni ventanas.
  Probado: puso el registro a 1.2.3.4 y la app lo corrigió sola.
- **Acceso desatendido con contraseña** en el portátil Windows (usuario `midesk`,
  `Unattended=true`, `AccessMode=always`): pide contraseña, no pide aceptar.
  El usuario decidió después **quitar la contraseña** del portátil: queda sin contraseña,
  solo con 2FA.
- **Audio comprobado en los dos sentidos**: portátil → PC (se oye en el PC y el MP4 lleva
  AAC 48 kHz estéreo, 24,96 s, ffmpeg decodifica sin errores); PC → portátil (micrófono,
  se oye al hablar).
- **2FA (TOTP) probado de extremo a extremo**: código correcto abre la sesión; código
  erróneo devuelve «código 2FA incorrecto».
  Corregidos dos fallos que lo impedían:
  - el host cerraba el handshake a los **15 s** y los diálogos de contraseña/2FA tardan más;
    ahora la ventana es de 150 s (`RemoteHost.HandleStreamAsync`);
  - el sondeo P2P y el relay pedían contraseña y 2FA **dos veces**; ahora se memorizan
    por intento de conexión (`MainWindow.ConnectAsync`).
- **«Compartir este equipo como relay» (opt-in) probado**: la casilla persiste tras reiniciar
  y el endpoint que muestra es `midesk.movileslaguna.com:7080` (antes enseñaba la IP local).
  El relay del PC ya empareja sesiones reales (la del 2FA se enrutó por `MiDeskRelay`).
  La casilla no arranca nada: el servicio del relay va aparte (`MiDeskRelay`).
- **Acceso desatendido en el PC probado**: contraseña `midesk`, `Unattended=true`,
  `AccessMode=always`. Conexión real desde el portátil: entra sin diálogo de aceptación
  (el PC no mostró ninguna ventana) y el PC pasa a capturar (`DXGI activo en DISPLAY2`).
- **2FA activado también en el PC** (secreto `6ZXI5P72AJB4AMWSKPVKUEZ6ZSIHYFJ2`).
  Verificado desde el portátil con capturas: código correcto → sesión con escritorio remoto;
  código `000000` → «No se pudo conectar: código 2FA incorrecto».
- **Fallo corregido**: cerrar una sesión con Alt+F4 o la X no marcaba el cierre como
  voluntario, no se enviaba `bye` y la reconexión automática volvía a abrir sesión
  (de ahí las ventanas duplicadas). Ahora `Closing` marca el cierre del usuario;
  verificado: tras Alt+F4 no reaparece ninguna ventana.
- **VPN de aplicaciones (proxy SOCKS5) implementada y verificada**: en una sesión,
  «Acciones → Proxy SOCKS5» levanta un proxy en `127.0.0.1:1080` (configurable) que envía
  cada conexión por el túnel cifrado al host. Requiere el permiso «Permitir crear túneles TCP».
  Prueba real: el portátil pidió `http://127.0.0.1:5056/` por SOCKS5; el servidor HTTP que
  solo escuchaba en el PC registró `GET / HTTP/1.1 de 127.0.0.1` y curl recibió
  `hola-midesk`. Sin proxy, curl falla (`Could not connect`) → el tráfico va por el túnel.
  No es una VPN de nivel IP: no instala adaptadores ni cambia rutas.
- **VPN de nivel IP integrada en MiDesk (WireGuard)**: en una sesión, «Acciones →
  VPN WireGuard (red del host)» intercambia las claves por el canal cifrado, escribe los
  `.conf` y deja dos túneles de servicio (pide UAC en cada extremo):
  host `10.9.0.1/24` UDP 51821 y invitado `10.9.0.2/24`. El invitado queda dentro de la red
  del host como si estuviera conectado. «Quitar VPN WireGuard» los retira.
  Requiere el permiso nuevo «Permitir crear túneles VPN» (activado en el PC) y WireGuard
  instalado (1.1.1, MSI firmado por WireGuard LLC).
  Verificado en real: túnel arriba en 24 s, `ping 10.9.0.1` 4/4 (2-4 ms) y handshake activo.
  Los túneles manuales de prueba (`midesk-pc`/`midesk-lap`, 10.8.0.x) se retiraron.
- **Menú de «Acciones» con desplazamiento**: con ~30 entradas no cabía en pantallas de 768 px
  y las últimas (incluidas las de WireGuard) quedaban inalcanzables. El `ContextMenu` del
  tema ahora envuelve los elementos en un `ScrollViewer` con barra y alto máximo
  (alto de pantalla − 120).
  - *Sesión fuera de la LAN*: el PC conectó al portátil por el relay (`CONNECT 536213629`)
    y abrió sesión. Ojo: el portátil seguía registrándose desde `87.219.136.210` (IP de casa),
    así que su WiFi seguía teniendo prioridad sobre el hotspot; **no fue una prueba externa real**.
  - *Permiso de VPN denegado*: desde esa sesión, «VPN WireGuard» devuelve
    «No se pudo activar la VPN WireGuard: permiso de VPN no concedido».
  - *VPN por internet*: **verificada**. Con la Livebox y el Xiaomi abriendo UDP 51821
    (probado con un eco UDP enviado a `87.219.136.210:51821`: volvió desde `192.168.1.1`),
    el portátil en datos móviles (`90.166.193.33`) conectó al DDNS y el host registró
    `endpoint: 90.166.193.33:35058`, `latest handshake` y `ping 10.9.0.2` 4/4 (84-277 ms).
    El host anuncia `midesk.movileslaguna.com` como endpoint cuando el relay es un nombre.
  - *WireGuard ausente*: no probado (habría que desinstalarlo y romper la instalación actual).
- **Reconexión automática con la contraseña recordada en memoria** (por dirección, no en disco).
- **Aviso "Conexión remota finalizada"** de 4 s al cerrar, en los dos extremos.
  Cierre voluntario por `bye` para no reconectar.
- **Un solo aviso de conexión**: margen P2P de 6 s y el host cierra la solicitud anterior
  del mismo equipo en vez de duplicarla.
- Oracle Always Free **descartado**: solo Madrid, sin capacidad para A1.Flex, la imagen de
  Oracle Linux no es válida para E2.1.Micro y la consola no aplica cambios de imagen/shape.

- **Tercer relay en un VPS (Clouding.io)**: `46.183.117.181:443`, Debian 12 (1 GB / 0,5 vCPU /
  5 GB, ~3 €/mes), relay self-contained en `/opt/midesk-relay` con systemd (`midesk-relay`,
  usuario `midesk`, `Restart=always`, arranque automático). El firewall por defecto de
  Clouding bloquea 7080, así que escucha en **443**. El PC ya se registra ahí
  (`[REG] 273610213`). Clave SSH: `%USERPROFILE%\.ssh\clouding_midesk_rsa` (root).
  **Falta añadirlo en el portátil**: Ajustes → Conexión → Relays adicionales →
  `midesk.movileslaguna.com:7081, 46.183.117.181:443`.
- **Relay del VPS: activar/desactivar sin tocar los demás**. `deploy/relay/vps-relay.ps1`
  (también va en el paquete, raíz): `status` muestra los relays; `off` quita solo
  `46.183.117.181:443`; `on` lo vuelve a poner. Para MiDesk, escribe `config.json`
  (parando y reiniciando la app) y **no toca** el relay del PC (7080) ni el del Zorin (7081).
  Probado en el PC: `off` → solo 7081; `on` → 7081 + VPS, y los tres relays conectados.
  Uso previsto: `off` al archivar el VPS (evita perder 4 s por relay muerto) y `on` al
  desarchivarlo. Hay que ejecutarlo en cada equipo.
- **Puerto del host con reintento**: si el 7075 sigue ocupado por la instancia anterior,
  MiDesk reintenta 5 veces (1 s entre intentos) en segundo plano en vez de quedarse sin
  escuchar. Verificado en el PC ocupando el puerto a propósito: intentos 1-4 fallidos,
  al 5.º `Host escuchando en 7075`. El túnel WireGuard huérfano del PC se retiró.
- **VPS: archivar y desarchivar desde el script**: `vps-relay.ps1 on|off` ahora usa la API
  de Clouding (`api.clouding.io/v1`, grupo «Operador») con una clave guardada cifrada con
  DPAPI en `%APPDATA%\MiDesk\clouding.key`. `off` quita el relay, archiva el servidor y
  espera a que quede archivado; `on` desarchiva, espera a estado activo y a que el 443
  responda, y vuelve a añadir el relay. `status` muestra también el estado del servidor.
  Verificado en real: `off` → `Archived/Shutdown`; `on` → `Unarchiving` → `Active`
  y relay conectado en el PC y en el portátil (el portátil reconecta solo).
- **Relay del VPS en la interfaz**: Ajustes → Conexión tiene ahora «Relay del VPS (Clouding)»:
  endpoint, nombre del servidor, casilla «Usar este relay como respaldo» y botones
  «Comprobar estado», «Archivar VPS» y «Desarchivar VPS y usarlo». La clave API solo se lee
  de `%APPDATA%\MiDesk\clouding.key` (DPAPI) y **no se puede cambiar desde MiDesk**.
  Al marcar la casilla o al archivar/desarchivar, el pool de relays se recarga **sin reiniciar**
  la app. Verificado en la UI: archivar → `Archived/Shutdown`, casilla apagada y relays
  7080/7081; desarchivar → `Active/Running`, casilla encendida y 443 conectado.
- **Nombre DNS para el relay del VPS**: `vps.movileslaguna.com` → A `46.183.117.181`
  (Cloudflare, sin proxy, TTL 120). Como el VPS tiene IP fija no hace falta cliente DDNS:
  basta el registro A (la IP se conserva al archivar). PC y portátil usan ya
  `vps.movileslaguna.com:443` y conectan por nombre.
- **Detalles pequeños**:
  - Los relays caídos se omiten al conectar si alguno tiene la conexión de control
    abierta (antes se esperaban hasta 4 s por cada uno). `RelayPool.ForAttempt`.
  - El registro ya no anota cada intento fallido: el primero y luego cada 10.
    Verificado con un relay muerto de prueba (`127.0.0.1:9`): 13 intentos en 45 s → 2 líneas.
  - El cierre normal de un cliente SOCKS ya no escribe «Unable to read…».
  - Nota de Ajustes corregida: la casilla del VPS se aplica al momento.
- **Impresora virtual (sin driver)**: Ajustes → Impresora permite vigilar una carpeta durante
  la sesión; cada PDF/imagen/documento que aparezca se envía al host con `SendFile(print)` y
  allí se imprime en su impresora. Los enviados se mueven a `Enviados`. Un `FileSystemWatcher`
  con espera de estabilidad evita enviar ficheros a medio escribir. Probado con tests
  (`PrintBridgeTests`: filtro por extensión, exclusión de `Enviados` y envío + movimiento real).
  Requiere el permiso «Permitir imprimir» en el host. No es un driver: se apoya en
  «Microsoft Print to PDF» (o cualquier impresora que guarde en disco).
### Pendiente

1. **P2P UDP (hole punching)**: bloqueado por NAT simétrico (`AddressDependent`) y hace falta
   una segunda red para probarlo. La ruta directa por TCP + relay ya funciona.
2. **VPN por internet**: **verificada** (UDP 51821 abierto en Livebox y Xiaomi; handshake y
   `ping 10.9.0.2` 4/4 desde datos móviles). Queda como tarea de instalación: el usuario debe
   abrir ese puerto en cada router nuevo, y WireGuard ha de estar instalado (no se empaqueta).
3. **Impresora virtual**: sin implementar. La impresión de archivos sí funciona;
   un driver de impresora virtual es un proyecto aparte (firma de driver en Windows).
4. **Cliente para Ubuntu**: la UI es WPF, así que no es un simple recompilado;
   el relay ya es portable y el protocolo está separado de la UI.
5. Documentación: esta sección sustituye a la nota de git del 12 (ya no aplica).
---

## Pendiente de infraestructura: dejar un solo NAT (Livebox)

**Objetivo**: eliminar el doble NAT (Livebox → Xiaomi). El Xiaomi pasaría a ser punto de acceso
y conmutador; solo la Livebox enrutaría. Ventajas: el P2P deja de tropezar con dos NAT, una sola
lista de puertos y un salto menos en VPN y relay.

### Pasos (los físicos los hace el usuario)

1. Cable de un puerto **LAN de la Livebox** a un puerto **LAN del Xiaomi** (nunca al WAN).
2. En el Xiaomi: **desactivar su DHCP** y asignarle una IP de la red de la Livebox fuera del rango
   DHCP (por ejemplo `192.168.1.2`). Si el modelo lo permite, modo **punto de acceso**.
3. Comprobar que los equipos reciben IP `192.168.1.x` de la Livebox.

### Reglas que hay que rehacer después

| Regla | Antes (destino) | Después (destino) |
|---|---|---|
| 7075 TCP · P2P | 192.168.1.11 (Xiaomi) | IP nueva del PC |
| 51821 UDP · VPN | 192.168.1.11 (Xiaomi) | IP nueva del PC |
| 7080 TCP · relay del PC | 192.168.1.11 (Xiaomi) | IP nueva del PC |
| 7081 TCP · relay del Zorin | 192.168.1.11 (Xiaomi) | IP nueva del Zorin |

El DDNS y la IP pública no cambian; en MiDesk no hay que tocar relays.

### Riesgos

- Corte breve de la red local durante el cambio.
- Si queda el DHCP del Xiaomi activo, aparecen dos DHCP y cortes intermitentes.
- Las IPs cambian: hay que actualizar las cuatro reglas de arriba.
- Si algo falla, hay que resolverlo delante de los equipos (no por remoto).

### Verificación tras el cambio

1. `Test-NetConnection` a 7075 y 7081 desde fuera (o el comprobador de puertos).
2. VPN: handshake y `ping 10.9.0.2` con el portátil en datos móviles.
3. Sesión por ID desde el portátil: debe salir **P2P directo** en el registro del PC.
4. Comprobar que el relay del Zorin sigue registrando y que el del PC también.

### Qué queda de mi parte cuando esté hecho

Actualizar las cuatro reglas en la Livebox, indicar la IP nueva de cada equipo y repetir las
pruebas de arriba. Documentar el resultado en esta misma sección.
### Resultado (2026-12-14)

- Xiaomi en **modo repetidor**: un solo NAT. El PC quedó en **192.168.1.37** (DHCP de la Livebox,
  reserva estática «PC MiDesk» añadida), puerta de enlace 192.168.1.1 y un solo salto a internet.
- Reglas de la Livebox reapuntadas: **7075 TCP, 7080 TCP y 51821 UDP → 192.168.1.37**.
  `MiDesk Relay 2` (7081) sigue en 192.168.1.11 hasta que encender el Zorin (su IP nueva).
- Las reglas creadas a mano no surtían efecto hasta que el router reaplicó la configuración
  (se forzó con un cambio de DMZ). Ahora:
  - `7080` abierto desde fuera (comprobado con portchecker).
  - `7075` abierto desde fuera.
  - Relay del PC registrado: `[REG] 273610213 … puerto=7075`.
- **Pendiente**: al encender el Zorin, cambiar la regla 7081 a su IP nueva; y probar 51821/UDP
  con el portátil en datos móviles.- Regla **7081 reapuntada a 192.168.1.43** (IP nueva del Zorin). Pero el Zorin **no acepta
  conexiones** en 22 ni 7081 desde la LAN nueva (ping sí): o su cortafuegos solo permite
  `192.168.31.0/24` o el relay no está arrancado. Pendiente revisar en el propio Zorin:
  `ip -4 a`, `systemctl status midesk-relay` y `sudo ufw status`.- **Zorin en la red nueva**: IP **192.168.1.46** (la .43 de antes era otro equipo), relay activo y
  `ufw` inactivo. Regla **7081 → 192.168.1.46**, abierta desde fuera (portchecker).
  Reservas DHCP añadidas en la Livebox: `PC MiDesk 192.168.1.37` y `Zorin 192.168.1.46`.
  El PC queda conectado a **7080 y 7081** a la vez.
- Pendiente: probar **51821/UDP** (VPN) con el portátil en datos móviles, y actualizar el túnel
  WireGuard con el endpoint nuevo si hiciera falta.- **Revisión del Xiaomi**: su interfaz confirma «Repetidor por cable» y su API de estado no
  reporta WAN, LAN ni clientes (`count 0`): está en puente, sin NAT ni DHCP propios. Correcto.
  Gestión en `192.168.1.11`. Se borró la reserva antigua «MiWiFi-RB01»: su MAC
  (`5C:02:14:31:DF:3F`) no era la que tiene la IP `.11`, así que no afectaba. La lista de
  reservas queda con **PC MiDesk (.37)** y **Zorin (.46)**.- **SSH del portátil recuperado** (14/12): el portátil estaba en `192.168.1.50` (había cambiado de
  IP) y la WiFi se clasificaba como **Pública**, así que el firewall bloqueaba 22 y 7075.
  Corregido vía Remote Shell + elevación (UAC en el portátil): `sshd` en **Automatic**,
  perfil de red en **Private** (red «zerotools 3») y regla de firewall 22. SSH verificado:
  `ssh jose@192.168.1.50`.
- **Fallback P2P → relay**: si el candidato directo devuelve un certificado que no coincide
  (p. ej. hairpin que devuelve la conexión al propio PC cuando dos hosts comparten el puerto
  7075), MiDesk ya no aborta: anota el fallo y sigue por relay (que revalida la huella del ID).
  Verificado: `P2P directo con certificado no válido (87.219.136.210:7075) … se intenta por relay`
  y la sesión entra por relay. Build y tests 112/112.
- Pendiente menor: reserva DHCP para el portátil (.50) en la Livebox; y la casilla
  «Permitir conexiones directas» no la usa el código (revisar si se elimina).- **Reserva DHCP del portátil añadida** en la Livebox: «Portatil Jose» → `192.168.1.50`
  (`EC:55:F9:B7:9C:27`). Las tres reservas quedan: PC (.37), Zorin (.46) y portátil (.50).- **Pruebas con el portátil en datos móviles (`90.166.98.45`)**:
  - **P2P directo**: conexión entrante `7075 ← 90.166.98.45:7762` sin emparejamiento en el relay.
    Para que entrara hubo que aceptar la solicitud en el PC en menos de 6 s (margen del
    sondeo P2P); con aceptación manual tardía se caía al relay.
  - **VPN por internet**: túnel WireGuard arriba desde el móvil; `ping 10.9.0.2` 3/3 (90-192 ms).
  - **Failover al relay del Zorin (7081)**: forzando el PC a usar solo el 7081 y conectando
    PC → portátil, el P2P falló (`90.166.98.45:7075: canceled`) y emparejó por el Zorin
    (`[CONNECT] 536213629 … [PAIR]` en el journal del Zorin). Configuración restaurada
    (7080 principal + 7081 adicional).- **Margen P2P para aceptación manual**: el intento directo mantiene **6 s** para saber si el
  candidato responde; en cuanto el host contesta al saludo (`onChallenge`) se amplía a
  **150 s** para los diálogos de contraseña/2FA y para que la persona acepte en el otro lado.
  Si el candidato no responde sigue cayendo al relay en ~6 s (probado: lanzado 17:41:18,
  P2P cancelado 17:41:25, relay emparejado). Desplegado en el PC; **falta en el portátil**
  (estaba en datos móviles, sin SSH): instalarlo cuando vuelva a la WiFi de casa.- **Verificación del margen ampliado (portátil con build nuevo → PC)**: conexión lanzada 17:47:32,
  aceptada en el PC ~26 s después (17:47:58) y la sesión entra **directa** por
  `192.168.1.37:7075 ← 192.168.1.50:64146`, sin emparejamiento en ningún relay
  (últimos CONNECT: 17:41:25 en el PC y 17:32:28 en el Zorin). Con el margen fijo de 6 s
  el intento se habría cancelado y habría ido por relay.- **«Permitir conexiones directas» ya se aplica** (antes era una casilla muerta): si se desmarca,
  el equipo registra `puerto=0` en los relays (sin candidato P2P), no hace UPnP/STUN, ni
  descubre por LAN ni intenta el directo: todo va por relay. Verificado: `REG 273610213 … puerto=0`
  con la casilla off y `puerto=7075` al restaurarla. Desplegado en PC y portátil.- **UPnP de MiDesk mejorado para la Livebox**: `HttpClient` 4 s → 10 s, ventana SSDP 2 s → 3 s,
  un reintento por IGD y `ST: urn:schemas-upnp-org:device:InternetGatewayDevice:1`
  (con `ssdp:all` la Livebox no contestaba). Además registra si no hay IGD o si el router
  rechaza el mapeo. El IGD de la Livebox sigue respondiendo si se le llama directo
  (`http://192.168.1.1:34361/…`: AddPortMapping 7075 correcto), pero su **SSDP es intermitente**:
  en las pruebas posteriores no respondió a ningún M-SEARCH. Regla estática 7075 restaurada.- **Ventana principal ajustada a la pantalla**: al arrancar se limita al área de trabajo (sin
  barra de tareas) con 8 px de margen y se centra ahí. En el PC (1920×1080) sigue abriendo a
  1240×780 centrada; en el portátil (1366×768, área útil 728) abre a 1240×712 en (63,8),
  con la barra de título completamente visible (antes 780 de alto se salía por arriba).- **Avisos sonoros propios** (`AlertSound`): tonos PCM generados en memoria y reproducidos con
  `PlaySound` (`MessageBeep` daba el mismo sonido del sistema en todos los casos).
  Solicitud de conexión = 3 notas ascendentes (784/1047/1319 Hz); fin de sesión = 2 notas
  descendentes (659/523 Hz); conexión perdida = 2 pitidos graves + nota final baja
  (440/440/294 Hz). Verificado que los tres WAV se reproducen sin error («tres tonos invocados»
  sin fallos en `midesk.log`); confirmación auditiva del usuario pendiente.
