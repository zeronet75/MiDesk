# MiDesk — estado y pendientes

Fecha: 2026-12-14. Build: 0/0. Tests: 119/119.

## Pendiente

### Proyectos grandes

1. **P2P UDP (hole punching)**
   - Bloqueado en la red actual por NAT simétrico (`AddressDependent`).
   - La ruta directa por TCP con puerto abierto (UPnP/NAT-PMP/regla estática) y el fallback
     a relay ya funcionan.
   - Para completarlo hace falta transporte fiable sobre UDP y probarlo con dos redes distintas.

2. **Cliente para Ubuntu / Zorin**
   - **Hecho**: núcleo portable `MiDesk.Core` (net8.0) y cliente **invitado** `MiDesk.Linux`
     con Avalonia: conexión por ID vía relay, TLS con huella fijada, contraseña/2FA,
     pantalla remota JPEG, ratón (mover/botones/rueda) y teclado; probado en Zorin 18.2
     contra el PC (1920x1080, conexión por relay, movimiento de cursor y desconexión).
   - **Pendiente**: modo **host** en Linux (captura X11/PipeWire, entrada X11/Wayland),
     audio PipeWire/PulseAudio, portapapeles/archivos/chat/noticias, empaquetado `.deb`/
     `.desktop` y autoarranque.


### Operación y uso

- **VPN WireGuard**:
  - abrir **51821/UDP** en cada router nuevo;
  - tener WireGuard instalado en ambos equipos (no se empaqueta).
- **Relay del VPS (Clouding)**: el servidor está **archivado**; IP `46.183.117.181` y DNS
  `vps.movileslaguna.com` se conservan, pero el relay no está activo mientras siga archivado.
  Para reactivarlo: Ajustes → Conexión → «Relay del VPS» o `deploy/relay/vps-relay.ps1 on`.
  Ya tiene instalado el binario actualizado (`NEWS` e `INVITE`) y `news.json` en
  `/opt/midesk-relay`; si se publican noticias nuevas, copiar `deploy/relay/news.json` allí.
- **Reglas estáticas de la Livebox** (el SSDP del router es intermitente, no se puede depender
  del UPnP): mantener el reenvío de **7075 TCP** (y 7080 TCP, 51821 UDP) hacia `192.168.1.37`
  y **7081 TCP** hacia `192.168.1.46`.
