# Backlog de la auditoría (19/12/2026)

## Estado (actualizado)
- **Cerrados y publicados** (MiDesk 1.0.21): T1, T2, T3, T4, T5, T6, T7, T8, T9 (ambas partes), T10, T11, T12 y el resto de menores de T16 (proxy, CTS, FormatId de Android).
- **Parciales**: T13 (Linux recuerda permisos por equipo y Android los usa; falta el diálogo de permisos común en Android) y T14 (textos dinámicos de la UI de Windows traducidos; Linux y Android siguen en español porque no usan LocalizationService).
- **Pendiente**: T13 (diálogo común), T14 (idioma en Linux/Android) y T15 (tests de los huecos que sigan abiertos).

Hallazgos de la auditoría pendientes de corregir, ordenados por prioridad.
Cada ticket: archivo(s), qué falla, corrección propuesta y verificación necesaria.

## Seguridad (prioridad alta)

### T1 · Confianza basada en el ID autodeclarado
- `MiDesk/Services/RemoteHost.cs:420-427`
- El auto-acceso de confianza se decide con `hi.Id`, que el invitado declara en el `hello`
  sin autenticarse. Quien conozca un ID de confianza (y la contraseña, o si no hay) entra
  sin que el usuario vea la solicitud.
- Corrección: ligar la confianza a la huella/certificado verificado del equipo
  (KnownHosts inverso) y exigir contraseña también en la rama `trusted`.
- Verificar: conexión desde un ID de confianza con otro certificado debe pedir consentimiento.

### T2 · Bloqueo anti fuerza bruta inoperante por relay
- `MiDesk/Services/RemoteHost.cs:112-130,348,382` + `RelayClient.cs:213`
- El contador se indexa por etiqueta y por relay la etiqueta lleva el token, único por
  intento: nunca se acumulan los 5 fallos.
- Corrección: usar como clave la IP real o el ID remoto una vez recibido el `hello`.
- Verificar: 6 intentos fallidos por relay deben bloquear.

### T3 · Búfer de recepción UDP sin límite
- `MiDesk/Services/ReliableUdpStream.cs:404-423` (con 326-341)
- `_inBuf` crece sin tope y se ACKea siempre: un peer puede agotar la memoria del host
  antes de TLS.
- Corrección: tope de `_inBuf` (unos MB) y ventana de recepción (dejar de ACKear con el
  consumidor retrasado; cerrar la sesión al superar el tope).
- Verificar: test con un emisor que no es consumido.

## Corrección (prioridad media)

### T4 · Carrera en el timeout de envío
- `MiDesk/Services/RemoteGuest.cs:533-559,591-604`
- Al vencer el timeout no se cancela ni espera la escritura: dos envíos pueden escribir a
  la vez en el mismo `SslStream` y corromper la trama.
- Corrección: dar la sesión por rota ante timeout y no liberar el semáforo hasta que la
  escritura termine.

### T5 · Calidad/FPS del invitado modifican la configuración global
- `MiDesk/Services/RemoteHost.cs:672-679`
- Corrección: estado local de la sesión, no `AppConfig` compartido.

### T6 · Carrera de arranque/cierre del listener del host
- `MiDesk/Services/RemoteHost.cs:252-277` frente a `1473-1481`
- Corrección: asignar `_listener` antes de `Start()` bajo candado y revalidar la cancelación.

### T7 · Android no usa KnownHosts ni soporta 2FA
- `MiDesk.Android/MainView.axaml.cs:323-326`
- Corrección: `RequireUnchanged`/`Set` como Windows y proveedor de código 2FA.

### T8 · Ventana de solicitud entrante que sobrevive a la sesión
- `MiDesk/IncomingWindow.xaml.cs:71-82`
- Corrección: al expirar/cerrarse la sesión pendiente, rechazar y cerrar o deshabilitar «Aceptar».

### T9 · Linux: limpieza al desconectar y chat del host
- `MiDesk.Linux/MainWindow.cs:1345-1356` (no se desuscribe ni dispone el guest)
- `MiDesk.Linux/MainWindow.cs:1624-1633` (no se puede responder en sesiones entrantes)
- Corrección: un único camino de limpieza y `SendChatAsync` en `LinuxHost`.

### T10 · Linux: sin intento de conexión LAN por descubrimiento
- `MiDesk.Linux/MainWindow.cs:1166-1268`
- Corrección: intentar `_discovery` antes del relay, con huella validada, como Windows.

### T11 · Android: segunda solicitud entrante pisa la primera
- `MiDesk.Android/MainView.axaml.cs:177-189`
- Corrección: rechazar la nueva mientras haya una pendiente (o encolar) completando siempre la anterior.

### T12 · Android: panel de contraseña sin salida
- `MiDesk.Android/MainView.axaml.cs:373-384`
- Corrección: botón Cancelar y ocultar/limpiar en `catch`/`finally`.

### T13 · Modelo de permisos distinto por plataforma
- `MiDesk/IncomingWindow.xaml.cs:112-148`, `MiDesk.Linux/SessionDialogs.cs`, `MiDesk.Android/MainView.axaml.cs:78-79`
- Corrección: un diálogo común, recordar por ID y aplicarlo a la sesión.

## Baja prioridad

### T14 · Textos dinámicos sin clave de traducción
- `MiDesk/Services/LocalizationService.cs:549-552,588-610` (+ llamadas en MainWindow/SessionWindow)
- Linux y Android no usan LocalizationService: el idioma solo afecta a la UI WPF.
- Corrección: añadir claves o traducir por segmentos; decidir si el idioma es global.

### T15 · Huecos de tests
- Relay falso acepta cualquier PROOF; no hay tests del relay (prueba nonce, ERROR fingerprint,
  normalización «-», protección de ID); no se valida el número/campos del REG; sin test del
  respaldo legacy ni del respaldo `.sha256`; falta el tope `MaxChatMessagesPerPeer` y el
  rechazo de `elevate` con `Elevate=false`; falta saliente+entrante simultáneos.
- Corrección: añadir esos tests (varios exigen referenciar MiDesk.Relay desde el proyecto de tests).

### T16 · Menores
- `DiscoveryService.cs:164` (un ResolveAsync pisa a otro), `ProxyService.cs:158-170` (línea
  larga de proxy sin consumir), `RemoteGuest.cs:839-843` (CTS sin Dispose), `FormatId`
  triplicado y divergente en Android.
