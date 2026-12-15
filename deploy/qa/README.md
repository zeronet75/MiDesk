# QA automatizado de MiDesk

Scripts usados para verificar en real las funciones de sesión y el portal Wayland.

## Linux / GNOME Wayland: `restore_token`

En un escritorio GNOME Wayland de pruebas (sesión desbloqueada, con `python3-gi`,
`at-spi2-core` y `gsettings`):

```bash
bash deploy/qa/verify-wayland-restore.sh ~/.local/share/midesk-linux/portal_capture.py
```

1. Borra el token de prueba, arranca `portal_capture.py` y acepta el diálogo real de
   GNOME vía AT-SPI (`atspi_accept_portal.py`), marcando «Recordar esta decisión».
2. Comprueba que se guarda `~/.config/MiDesk/portal-token` y llegan frames.
3. Arranca de nuevo con el mismo token: exige `SelectSources (con restore_token)`,
   ausencia de diálogo (`portal_check_frame.py`) y frames PipeWire (gracias a
   `keepalive-time=150`), con el token intacto.

Desbloquea la sesión antes de ejecutarlo; con la pantalla bloqueada GNOME responde
«Session creation inhibited». Restaura `toolkit-accessibility` al terminar.

## Windows: funciones de sesión

En el equipo **invitado** Windows, con MiDesk abierto y una sesión activa:

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File deploy\qa\verify-windows-session.ps1
```

Comprueba, por UIAutomation y eventos de entrada reales, que:

- `Ctrl+V` con una imagen en el portapapeles genera y envía el PNG temporal;
- el buscador de **Acciones** filtra por «archivo» y deja las 4 acciones esperadas;
- **Calidad adaptativa** se aplica y queda registrada en `%APPDATA%\MiDesk\midesk.log`;
- arrastrar un archivo desde el Explorador/Formulario sobre la sesión devuelve
  `effect=Copy` y el archivo llega al host.

El resultado queda en `%TEMP%\midesk-qa-windows.txt`.
