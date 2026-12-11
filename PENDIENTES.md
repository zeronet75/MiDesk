# MiDesk — estado y pendientes

Fecha: 2026-12-11. Build: 0 errores/0 avisos. Tests: 47/47. Autoprueba: OK.

## Hecho y verificado

- **Bloque 1**: acciones de sistema (lock, logoff, restart, switch_user, elevate, sas) con permisos y modo simulado.
- **Bloque 2**: transferencia invitado→host, host→invitado (`file_get`), portapapeles de archivos y permiso Print.
- **Bloque 3**: bandeja con menú, minimizar a bandeja, `--tray`, autoarranque HKCU Run, notificaciones de conexión.
- **Bloque 5**: reproductor de grabaciones MP4 integrado y Wake-On-LAN desde la libreta.
- **Bloque 6 (parcial)**: impresión remota de archivos en la impresora del host (permiso `Print`).
- Audio WASAPI (loopback + micrófono), normalización 48k/16/2, selección de dispositivo y notificaciones.
- Grabación MP4 H.264+AAC (sesión y pantalla), línea de tiempo sin deriva, aviso «● Grabando», cierre al parar/cerrar/perder sesión, prefijo de nombre, espacio libre y parada abrupta probada.
- 2FA TOTP, modo privacidad, TLS con pinning, permisos aplicados, multi-sesión, ViewMode, micrófono y grabación automática entrante/saliente.

## Pendiente (no hecho)

1. **Bloque 4**: túnel TCP inverso (la **pizarra blanca** ya está hecha: protocolo, overlay host click-through, dibujo en el invitado y permiso con tests).
2. **Bloque 6**: VPN real (requiere driver TUN/WinTun; alternativa SOCKS5 no implementada) e impresora virtual (la impresión de archivos sí funciona).
3. **Tema claro e idiomas**: solo oscuro/español.
4. **Proxy aplicado**: ajustes presentes, no usados por el transporte.
5. **Cursor remoto en DXGI**: no se dibuja el puntero del host.
6. **Libreta**: una sola agenda; sin grupos/etiquetas jerárquicas ni import/export.
7. **Invitaciones y Noticias**: pestañas estáticas (requieren backend de cuentas).
8. **Grabación**: el micrófono no se mezcla y la grabación de pantalla no lleva audio.
9. **Portabilidad Linux**: WPF/Win32 impiden compilar en Ubuntu; requeriría `MiDesk.Core` + Avalonia + PipeWire/X11/PulseAudio/FFmpeg. El relay sí es portable.

## Evidencia

- `dotnet build MiDesk.slnx` → 0/0.
- `dotnet test` → 47 superados.
- `MiDesk.exe --selftest` → SELFTEST OK, 2 monitores, 23 fotogramas.
- Commits: 31c60d7, b32642c, d818a1d, 85d5064, 8c020e0, 90fd968, dedd0db, a4b37b4, 0c62337, be9601b, 6bc52de (y anteriores).
