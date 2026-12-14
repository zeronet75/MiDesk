# Cliente MiDesk para Linux (Ubuntu / Zorin)

Estado actual: **cliente invitado** en Avalonia (.NET 8) que reutiliza el núcleo
portable `MiDesk.Core` (protocolo, TLS con huella fijada, relays, descubrimiento).

## Qué hace ya

- Conexión por ID a través de los relays (`midesk.movileslaguna.com:7080` y `:7081`
  por defecto; se guarda en `~/.config/MiDesk/config.json`).
- TLS obligatorio con fijado de huella SHA-256 y `knownhosts.json`.
- Diálogos de contraseña y código 2FA si el host los pide.
- Visualización de la pantalla remota (JPEG recibido por el protocolo).
- Ratón: mover, botón izquierdo/derecho/medio y rueda, con mapeo de coordenadas
  normalizadas al monitor remoto.
- Teclado: letras, números, flechas, modificadores, función y teclas especiales.
- Botón Desconectar y cierre limpio de la sesión.

## Compilar y publicar

Desde la raíz del repo:

```powershell
dotnet publish MiDesk.Linux -c Release -r linux-x64 --self-contained true -o publish\linux-client
```

Copiar `publish\linux-client/*` al equipo Linux y ejecutar:

```bash
chmod +x MiDesk.Linux
./MiDesk.Linux
```

El cliente necesita una sesión gráfica X11/XWayland (en Zorin 18.2 con GNOME Wayland
funciona a través de XWayland). Dependencias típicas de Avalonia en Ubuntu:
`libx11-6 libice6 libsm6 libfontconfig1`.

## Pendiente del cliente Linux

- **Modo host** (recibir conexiones): captura X11/PipeWire y entrada X11/Ydotool/Wayland.
- **Audio**: reproducción y micrófono con PipeWire/PulseAudio.
- **Portapapeles, archivos, chat, pestañas de noticias/invitaciones** y ajustes gráficos.
- Empaquetado `.deb`/`.desktop` y autoarranque.
