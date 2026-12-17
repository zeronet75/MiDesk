# MiDesk

Escritorio remoto para Windows y Linux: captura de pantalla, teclado y ratón por LAN o relay, transferencia de archivos, chat, túneles TCP, VPN WireGuard y Remote Shell.

## Estructura

- `MiDesk/` — aplicación de escritorio (WPF) y servicios del núcleo.
- `MiDesk.Core/` — código compartido entre las aplicaciones de Windows y Linux.
- `MiDesk.Linux/` — aplicación de escritorio para Linux (Avalonia).
- `MiDesk.Relay/` — servidor relay de emparejamiento y reenvío.
- `MiDesk.Tests/` — pruebas (xUnit).
- `deploy/` y `docs/` — despliegue y documentación.

## Licencia

MIT. Ver [`LICENSE`](LICENSE).

Copyright (c) 2026 Juan Ramon Martin <zerotools@hotmail.com>
