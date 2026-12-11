# MiDesk — estado y pendientes

Fecha: 2026-12-11. Build: 0/0. Tests: 87/87. Autoprueba: OK.

## Hecho

- Conexión directa/relay, TLS con pinning, 2FA, permisos por sesión y multi-sesión.
- Pantalla DXGI con GDI de respaldo, multi-monitor, DPI y **cursor remoto dibujado**.
- Teclado/ratón, multi-monitor, calidad/FPS, ViewMode.
- Chat, portapapeles de texto y **archivos bidireccionales + portapapeles de archivos**.
- Audio WASAPI (loopback + micrófono), selección de dispositivo y **mezcla de micrófono en la grabación**.
- Grabación MP4 H.264+AAC de sesión y pantalla, aviso «● Grabando», cierre y parada abrupta.
  La grabación de pantalla incluye **audio del sistema y micrófono mezclado** con relleno de silencio.
  **Estado: A MEDIAS** — pistas, índice y búsqueda validados en archivo corto; la deriva A/V de 10 min
  solo está demostrada sobre la línea de tiempo, no sobre un MP4 codificado de 10 min. Desactivada por defecto.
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
