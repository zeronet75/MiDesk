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
   - La UI actual es WPF; hace falta separar el núcleo y montar interfaz con Avalonia,
     además de captura/entrada/audio con PipeWire/X11/PulseAudio/FFmpeg.
   - El relay ya es portable y el protocolo está separado de la UI.


### Operación y uso

- **VPN WireGuard**:
  - abrir **51821/UDP** en cada router nuevo;
  - tener WireGuard instalado en ambos equipos (no se empaqueta).
- **Relay del VPS (Clouding)**: el servidor está **archivado**; IP `46.183.117.181` y DNS
  `vps.movileslaguna.com` se conservan, pero el relay no está activo mientras siga archivado.
  Para reactivarlo: Ajustes → Conexión → «Relay del VPS» o `deploy/relay/vps-relay.ps1 on`.
  Al desarchivarlo hay que actualizar su binario `MiDesk.Relay` al publicado para Linux
  (`publish/relay-linux`) para que soporte `NEWS` e `INVITE` como los relays del PC y Zorin;
  y volver a copiar `deploy/relay/news.json` a su carpeta.
- **Reglas estáticas de la Livebox** (el SSDP del router es intermitente, no se puede depender
  del UPnP): mantener el reenvío de **7075 TCP** (y 7080 TCP, 51821 UDP) hacia `192.168.1.37`
  y **7081 TCP** hacia `192.168.1.46`.
