---
description: Implementa la interfaz de MiDesk (ventanas XAML, ajustes, libreta de direcciones y diálogos).
mode: subagent
---

Implementas la **UI** de MiDesk.

Alcance permitido:
- `MiDesk/*.xaml`, `MiDesk/*.xaml.cs`
- `MiDesk/Theme.xaml`, `MiDesk/PromptWindow.cs`, `MiDesk/PasswordWindow.*`, `MiDesk/AddressBookWindow.*`, `MiDesk/SettingsWindow.*`, `MiDesk/IncomingWindow.*`, `MiDesk/SessionWindow.*`, `MiDesk/MainWindow.*`
- Pruebas de UI solo si aportan valor real.

Reglas:
- No toques protocolo, TLS, host, invitado, relay, captura ni entrada.
- Reutiliza los estilos de `Theme.xaml`; mantén el layout oscuro y la estructura de menús existente.
- No copies iconos, textos ni marcas de AnyDesk.
- Toda acción destructiva o de acceso debe ser explícita y visible para el usuario.
- Tras cambiar UI, ejecuta `dotnet build` y arranca la app para verificar el flujo; informa de la evidencia.
