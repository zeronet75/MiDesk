# AGENTS.md — MiDesk

## Stack

- **.NET 11** (`net11.0-windows`), C# 14, **WPF** con interop WinForms (solo `Screen`, `FolderBrowserDialog`, `OpenFileDialog`).
- Solución `MiDesk.slnx` con tres proyectos: `MiDesk` (app), `MiDesk.Relay` (servidor), `MiDesk.Tests` (xUnit).
- **Nullable** habilitado. **`TreatWarningsAsErrors=true`**. Analizadores .NET (`latest-minimum`; tests `latest-recommended` con `CA1707` suprimido por nombres de test).
- Dependencias de producción: BCL/WPF, **Vortice.DXGI/Direct3D11/MediaFoundation 3.8.3** (MIT)
  para captura DXGI y MP4, y **NAudio 2.2.1** (MIT) para WASAPI. Cualquier otra se justifica y fija.
- DPI: manifiesto `PerMonitorV2` (`MiDesk/app.manifest`); la captura e entrada usan píxeles físicos.

## Comandos

| Comando | Uso |
|---|---|
| `dotnet build` | Compila la solución completa (raíz del repo) |
| `dotnet test` | Ejecuta `MiDesk.Tests` |
| `dotnet run --project MiDesk` | Arranca la aplicación |
| `dotnet run --project MiDesk -- --selftest` | Autoprueba host+invitado (resultado en `%APPDATA%\MiDesk\selftest.log`) |
| `dotnet run --project MiDesk.Relay -- 7080` | Servidor relay |

## Capas y límites

- `MiDesk/` — **UI**: ventanas XAML y code-behind. No contiene lógica de protocolo ni de red.
- `MiDesk/Services/` — **núcleo**: `Protocol`, `SecureTransport`, `RemoteHost`, `RemoteGuest`, `RelayClient`, `ScreenCapturer`, `InputInjector`, `DiscoveryService`, `KnownHosts`. Todo el transporte es `Stream` (LAN, relay o pruebas).
- `MiDesk.Relay/` — **servidor de emparejamiento**: registra IDs/huellas, empareja y reenvía bytes. **No parsea** el protocolo ni el contenido.
- `MiDesk.Tests/` — framing del protocolo, fijado TLS y sesión E2E sobre TLS.

## Invariantes de seguridad

1. **TLS obligatorio** en toda sesión. Nunca validar con `(_, _, _, _) => true`.
2. **Fijado de certificado** por huella SHA-256:
   - LAN: la huella viaja en la respuesta de descubrimiento junto al ID.
   - Relay: el host publica la huella en `REG`; el relay la devuelve en `PAIRED`.
   - IP manual: el usuario introduce la huella (TOFU explícito) y se guarda en `knownhosts.json`.
3. Rechazar certificados **caducados**, de **otro equipo** o con **nombre incorrecto**.
4. Sin acceso silencioso, sin persistencia ni arranque automático sin consentimiento.
5. El relay **solo coordina**: no puede leer pantalla, entrada ni archivos.

## Método de trabajo

1. **Ticket** con alcance y criterios de aceptación.
2. **Implementador** con alcance disjunto (un solo módulo por ticket).
3. **Revisor** en solo lectura: seguridad, tests, regresiones.
4. **Correcciones agrupadas** y **una sola compilación** por tanda (`dotnet build` + `dotnet test`).
5. **Verificación real**: app arrancada y flujo probado; los unit tests no bastan.
6. **Un commit por funcionalidad**.

- Máximo **3 agentes pesados** simultáneos.
- Nunca afirmar «no hay errores»: decir **qué se comprobó**, **con qué evidencia** y **qué queda sin verificar**.
- **Ejecución remota**: un comando por SSH solo cuenta como hecho cuando se ha ejecutado y se ha visto su salida real. Nunca pegar el comando en el chat como respuesta; si la llamada no se ejecuta, reintentarla en el acto y verificar su efecto (puerto, proceso, archivo).

## Agentes (`./.opencode/agents/`)

| Agente | Alcance | Escritura |
|---|---|---|
| `arquitecto` | Diseño, tickets, límites de capas, revisión de plan | No |
| `implementador-protocolo` | `Protocol`, `SecureTransport`, `RemoteHost`, `RemoteGuest`, `RelayClient`, `MiDesk.Relay` | Sí |
| `implementador-captura` | `ScreenCapturer` (GDI/DXGI), DPI y multi-monitor | Sí |
| `implementador-entrada` | `InputInjector` (ratón/teclado) | Sí |
| `implementador-ui` | Ventanas XAML, ajustes, libreta, diálogos | Sí |
| `revisor` | Revisión de diff en solo lectura | No |
| `qa` | Build, tests y verificación real; informa evidencia | No (solo comandos) |

## Reglas de producto

- Nada de copiar código, iconos, textos ni marcas de AnyDesk; el producto es **MiDesk**.
- Sin telemetría ni recopilación de datos.
- `rea-anydesk/` queda fuera de git y del binario.
- Cambios mínimos y en el estilo existente; no reescribir lo que funciona.
