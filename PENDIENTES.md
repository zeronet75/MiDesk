# MiDesk — estado y pendientes

Fecha: 2026-12-14. Build: 0/0. Tests: 112/112.

## Pendiente

### Proyectos grandes

1. **P2P UDP (hole punching)**
   - Bloqueado en la red actual por NAT simétrico (`AddressDependent`).
   - La ruta directa por TCP con puerto abierto (UPnP/NAT-PMP/regla estática) y el fallback
     a relay ya funcionan.
   - Para completarlo hace falta transporte fiable sobre UDP y probarlo con dos redes distintas.

2. **Impresora virtual con driver real**
   - Ya funciona la impresora por carpeta vigilada (`PrintBridge`) más la impresión remota
     de archivos.
   - Falta un driver/port monitor de Windows real; es un proyecto aparte y requiere firma de driver.

3. **Cliente para Ubuntu / Zorin**
   - La UI actual es WPF; hace falta separar el núcleo y montar interfaz con Avalonia,
     además de captura/entrada/audio con PipeWire/X11/PulseAudio/FFmpeg.
   - El relay ya es portable y el protocolo está separado de la UI.

4. **Invitaciones y Noticias reales**
   - Las tarjetas actuales son estáticas/simuladas.
   - Implementarlas de verdad requiere un backend de cuentas.

### Operación y uso

- **VPN WireGuard**:
  - abrir **51821/UDP** en cada router nuevo;
  - tener WireGuard instalado en ambos equipos (no se empaqueta).
- **Relay del VPS (Clouding)**: el servidor está **archivado**; IP `46.183.117.181` y DNS
  `vps.movileslaguna.com` se conservan, pero el relay no está activo mientras siga archivado.
  Para reactivarlo: Ajustes → Conexión → «Relay del VPS» o `deploy/relay/vps-relay.ps1 on`.
- **Reglas estáticas de la Livebox** (el SSDP del router es intermitente, no se puede depender
  del UPnP): mantener el reenvío de **7075 TCP** (y 7080 TCP, 51821 UDP) hacia `192.168.1.37`
  y **7081 TCP** hacia `192.168.1.46`.

### Verificaciones y detalles menores

- Probar **DPI mixto**: dos monitores con escalas distintas.
- Probar el caso de **WireGuard ausente** (no se hizo para no desinstalar la instalación actual).
- Probar una conexión desde otra red con el modo relay del VPS reactivado (opcional).
