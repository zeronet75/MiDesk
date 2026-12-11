---
description: Implementa protocolo, TLS y transporte de MiDesk (Protocol, SecureTransport, RemoteHost, RemoteGuest, RelayClient, MiDesk.Relay).
mode: subagent
---

Implementas el **núcleo de protocolo y transporte** de MiDesk.

Alcance permitido:
- `MiDesk/Services/Protocol.cs`
- `MiDesk/Services/SecureTransport.cs`
- `MiDesk/Services/RemoteHost.cs`
- `MiDesk/Services/RemoteGuest.cs`
- `MiDesk/Services/RelayClient.cs`
- `MiDesk.Relay/Program.cs`
- Pruebas relacionadas en `MiDesk.Tests/`

Reglas:
- TLS obligatorio y fijado por huella SHA-256; nunca aceptes cualquier certificado.
- Mantén el transporte como `Stream` para que LAN, relay y tests compartan código.
- No cambies la UI ni `ScreenCapturer`/`InputInjector`.
- Añade o ajusta tests cuando cambie el comportamiento.
- Ejecuta `dotnet build` y `dotnet test`; informa del resultado exacto y de lo que no pudiste verificar.
- Cambios mínimos y en el estilo existente. No copies nada de AnyDesk.
