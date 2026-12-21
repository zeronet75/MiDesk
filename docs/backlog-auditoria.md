# Backlog de la auditoría (19/12/2026)

## Estado (actualizado 20/12/2026)
- **Cerrados y publicados** (MiDesk 1.0.21): T1, T2, T3, T4, T5, T6, T7, T8, T9 (ambas partes), T10, T11, T12 y el resto de menores de T16 (proxy, CTS, FormatId de Android).
- **Cerrados el 20/12/2026**:
  - **T13**: permisos por equipo en las tres plataformas; Android ya elige los permisos al aceptar (checkboxes con los recordados del equipo, `SavePermissionsFor` y `request.Granted` aplicado en `AndroidHost`).
  - **T14**: el idioma es global (`ConfigStore.Config.Language`) y Linux y Android ya usan `LocalizationService` (Linux con `AvaloniaLocalization`, Android inicializándolo). Quedan literales sin envolver en Linux/Android: pasan a T17.
  - **T15**: tests del relay real (nonce, `ERROR fingerprint`, normalización de «-», protección del ID, validación de campos del REG), del respaldo legacy del registro y del respaldo `.sha256` de actualizaciones; el relay falso ya verifica la firma en vez de aceptar cualquier `PROOF`.
- **Seguimiento**: T17 cerrado en código el 20/12/2026; queda sin verificar visualmente el flujo secundario de Linux/Android.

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
- **Cerrado (20/12/2026)**: las tres plataformas usan el mismo modelo `Permissions`, cargan los permisos recordados del equipo al pedir consentimiento, los guardan al aceptar y los aplican a la sesión. Cada plataforma mantiene su propia ventana (WPF/Avalonia/Android), pero el modelo y el comportamiento son comunes.

## Baja prioridad

### T14 · Textos dinámicos sin clave de traducción
- `MiDesk/Services/LocalizationService.cs:549-552,588-610` (+ llamadas en MainWindow/SessionWindow)
- Linux y Android no usan LocalizationService: el idioma solo afecta a la UI WPF.
- Corrección: añadir claves o traducir por segmentos; decidir si el idioma es global.
- **Cerrado (20/12/2026)**: el idioma es global (`ConfigStore.Config.Language`) y Linux y Android ya usan `LocalizationService`. Los literales que aún no pasan por `T()` quedan en T17.

### T15 · Huecos de tests
- Relay falso acepta cualquier PROOF; no hay tests del relay (prueba nonce, ERROR fingerprint,
  normalización «-», protección de ID); no se valida el número/campos del REG; sin test del
  respaldo legacy ni del respaldo `.sha256`; falta el tope `MaxChatMessagesPerPeer` y el
  rechazo de `elevate` con `Elevate=false`; falta saliente+entrante simultáneos.
- Corrección: añadir esos tests (varios exigen referenciar MiDesk.Relay desde el proyecto de tests).
- **Cerrado (20/12/2026)**: `RelayServerTests` arranca el relay real en un puerto efímero y cubre
  la prueba por nonce, `ERROR fingerprint`, la renovación sin prueba, la normalización de «-»
  (incluido `UDPINFO`), la validación de campos del REG y dos emparejamientos simultáneos;
  `RelayTests` cubre el respaldo legacy y que un ERROR explícito no degrada; `UpdateServiceTests`
  cubre la elección del respaldo `.sha256` y su verificación al descargar. El tope
  `MaxChatMessagesPerPeer` y el rechazo de `elevate` con `Elevate=false` ya tenían tests.

### T16 · Menores
- `DiscoveryService.cs:164` (un ResolveAsync pisa a otro), `ProxyService.cs:158-170` (línea
  larga de proxy sin consumir), `RemoteGuest.cs:839-843` (CTS sin Dispose), `FormatId`
  triplicado y divergente en Android.

## Seguimiento (nuevo, 20/12/2026)

### T17 · Literales de Linux/Android sin pasar por LocalizationService
- `MiDesk.Linux/MainWindow.cs`, `MiDesk.Linux/SessionDialogs.cs`, `MiDesk.Android/MainView.axaml.cs`
  (decenas de textos visibles: estados, diálogos, avisos y títulos).
- `LocalizationService` ya se inicializa en Linux y Android, pero muchos textos se asignan como
  literales en español y no pasan por `T()`: con el idioma en inglés se muestran sin traducir.
- Corrección: envolver cada literal visible con `LocalizationService.T(...)`/`Format(...)` y añadir
  su clave al mapa.
- Verificación: este equipo puede compilar Linux (Avalonia net8.0) y Android (workload instalada),
  pero el aspecto final exige probarlo en un dispositivo real de cada plataforma.
- **Cerrado en código (20/12/2026)**, verificado en pantalla (Linux en WSLg y móvil Redmi real):
  - **Arreglo real**: en Android la localización se aplicaba en `AttachedToVisualTree`, demasiado
    pronto, y no traducía nada; ahora se aplica en `Loaded`.
  - La **pantalla principal de Android** y la **ventana principal de Linux** se ven completamente
    en inglés (incluida la barra de estado, que se traduce al actualizarse).
  - Los **diálogos de Linux** aplican `AvaloniaLocalization` al abrirse y sus textos tienen clave.
  - El resto de textos secundarios de Linux (chat, transferencias, acciones, XDND/SOCKS,
    actualización e invitaciones) ya pasan por `T()`/`Format()` y tienen clave en el mapa.
  - **Sin verificar visualmente**: los flujos secundarios (diálogos de consentimiento, chat,
    transferencias, acciones, XDND/SOCKS y actualización) porque exigen una sesión remota real en
    cada plataforma; están compilados y cubiertos por los tests, pero no vistos en pantalla.

### T18 · El punto de presencia de «Sesiones recientes» se queda en verde (21/12/2026)
- `MiDesk/MainWindow.xaml.cs:27,31,410-452,512-594,611-679`
- **Síntoma (visto en la build instalada 1.0.31):** tras cerrar la sesión y la app en la tablet,
  la tarjeta «Npad X» seguía con el punto verde en el PC durante minutos; reiniciar MiDesk lo
  dejó gris. Otras tarjetas sí conservaban colores coherentes.
- **Evidencia:** consultando el protocolo del relay directamente (`ONLINE 498539348`) los tres
  relays configurados respondían `ONLINE 0` (10 consultas seguidas a `midesk.movileslaguna.com:7080`,
  más `:7081` y `vps.movileslaguna.com:443`), mientras la UI seguía en verde. El relay no
  conservaba ningún registro del equipo; tras reiniciar la app, gris.
- **Análisis del código:**
  - El sondeo vive en un `DispatcherTimer` de 30 s y solo corre mientras `CanRefreshPresence()`:
    ventana visible, sin sesión remota activa (`HasActiveRemoteSession`) y con tarjetas. Si en un
    momento dado hay sesión, se para; solo lo reanudan `Activated`, cambios de pestaña,
    `SessionWindow.Closed`, `IncomingWindow.Closed` y `Host.SessionClosed`.
  - `_presenceDots` es `Dictionary<string, Ellipse>` y `LoadRecents` crea **dos tarjetas por
    equipo** (la tira inferior y las de la pestaña «Sesiones Recientes»): la segunda escritura
    pisa a la primera, así que una de las dos nunca se actualiza.
  - Si `App.Relay.IsOnlineAsync` no termina (conexión de relay/proxy que ignora el token de
    cancelación), `_presenceRefreshing` queda en `true` y los refrescos siguientes solo marcan
    `_presenceRefreshPending`: no hay watchdog que lo recupere. `PerRelayTimeout` es de 4 s.
  - No hay traza de los resultados de presencia, así que no se distingue entre «sondeo parado»,
    «sondeo colgado» y «punto equivocado».
- **Causa no confirmada:** no se reprodujo de forma determinista. Hipótesis, por orden:
  1. el sondeo quedó parado por una transición de sesión que no disparó la reanudación;
  2. el sondeo quedó colgado en `_presenceRefreshing`;
  3. el punto visible no era el actualizado por el diccionario duplicado.
- **Corrección propuesta:** (1) guardar una lista de puntos por ID en vez de uno solo;
  (2) timeout duro por consulta y reinicio de seguridad de `_presenceRefreshing`;
  (3) log de presencia por ID cuando cambie (o al fallar);
  (4) revisar que toda transición de sesión reanuda el sondeo.
- **Criterios de aceptación:** con la tablet desconectada del relay, el punto pasa a gris en
  ≤ 2 ciclos (60 s) sin reiniciar la app, y vuelve a verde al reconectarse. Si es viable, test
  unitario del mapeo ID → varios puntos.
- **Verificación necesaria:** prueba real con tablet y PC (conectar, cerrar la app de la tablet,
  esperar ≤ 60 s), además de `dotnet build` y `dotnet test`.

## Auditoría completa del 21/12/2026 (3 revisores en paralelo)

63 hallazgos: 2 altas, 23 medias, 38 bajas. Ya corregidos: las 2 altas
(`ReliableUdpStream` fuera de orden sin tope de bytes; lectura de
`IsExternalStorageManager` sin guarda de API 30) y 34 más (entre otros
escritura atómica de `knownhosts`, validación del endpoint de WireGuard,
limitador de fuerza bruta compartido, cuota de transferencias, FIN UDP
incompleto, notificación de Android, owner de diálogos y varias fugas).
Quedan abiertos los que necesitan diseño o decisión:

### T19 · El relay reenvía `INVITE` sin autenticar al remitente
- `MiDesk.Relay/Program.cs` (case `INVITE`)
- Cualquiera puede mandar una invitación que aparece en el destino como si
  viniera de un equipo de confianza (suplantación de ID y phishing).
- **Hecho (21/12/2026):** el relay exige que el `fromId` tenga su conexión de
  control registrada y que el `INVITE` venga desde la misma IP que ella; si no,
  responde `DENIED`. Cubierto por `RelayServerTests` (entrega y rechazo).
- Queda: la prueba criptográfica del emisor (nonce/firma) cambiaría el protocolo
  del cliente y no se ha hecho.

### T20 · Un ID libre se registra sin prueba de identidad
- `MiDesk.Relay/Program.cs:211-241`
- `if (parts.Length < 7 && hosts.ContainsKey(id))` solo protege IDs ya
  registrados: un ID libre se ocupa sin certificado y el dueño legítimo recibe
  `ERROR fingerprint` mientras el ocupante esté conectado.
- **Pendiente de decidir (21/12/2026):** se aplaza para más adelante; mientras tanto se mantiene el comportamiento actual. La «recuperación con prueba» no
  aportaría seguridad: la prueba solo demuestra posesión del certificado
  *nuevo*, no del dueño original; para eso el relay tendría que guardar la clave
  pública del dueño (cambio de protocolo). Ocupar un ID libre es inherente al
  modelo TOFU (igual que fijar una huella la primera vez), y `ERROR fingerprint`
  protege al dueño mientras está conectado.
- Verificar algún día: ocupar un ID desde un cliente sin prueba y comprobar el
  resultado del dueño legítimo.

### T21 · La confianza sigue decidida por el ID autodeclarado (sigue abierto el T1)
- `MiDesk/Services/RemoteHost.cs` (hello → `IsTrustedId`)
- El invitado declara su ID sin autenticarse; con un ID de confianza y la
  contraseña entra sin mostrar la solicitud.
- **Pendiente de decidir (21/12/2026):** se aplaza para más adelante; mientras tanto se mantiene el auto-acceso, que exige la contraseña
  correcta. Quitarlo del todo (consentimiento siempre) rompería una función
  pedida y la verificación criptográfica real exige un certificado de cliente,
  que es un cambio de protocolo mayor. Mitigación actual: contraseña obligatoria.
- Corrección definitiva: ligar la confianza a un certificado de cliente
  verificado (huella en KnownHosts inverso).

### T22 · Secretos en claro en disco (PFX exportable, hash de contraseña, 2FA)
- `MiDesk/Services/ConfigStore.cs:146-159`, `SecureTransport.cs:26-29,79`
- Cualquier proceso o cuenta con acceso a `%APPDATA%\MiDesk` puede suplantar
  el equipo o generar códigos 2FA.
- **Hecho (21/12/2026, `addba83`):** el hash, la sal y el secreto 2FA de
  `config.json` se cifran con DPAPI en Windows (`SecretProtection` +
  `ProtectedStringConverter`), con migración transparente del formato en claro.
- **Pendiente de decidir (21/12/2026):** se aplaza; el `midesk.pfx` sigue
  exportable sin contraseña (`SecureTransport.cs:79`). No se cifra con DPAPI
  porque ataría la identidad a un usuario de Windows y rompería moverla entre
  equipos y plataformas (y la restauración de copias); una protección real
  exigiría una contraseña maestra, que es un cambio de producto.
- Verificar: tras migrar, la app arranca con los datos existentes y un fichero
  copiado a otra máquina no sirve para descifrar.

### T23 · `MANAGE_EXTERNAL_STORAGE` es un permiso restringido de Play
- `MiDesk.Android/AndroidManifest.xml`
- Se declara para leer el fondo de pantalla de la miniatura; Google Play exige
  justificación y ese uso no está entre los admitidos.
- **Pendiente de decidir (21/12/2026):** se aplaza; mientras tanto se mantiene. MiDesk Android se distribuye por APK
  (se instala con adb), no por Play. Si algún día se publica en Play, habría que
  justificar el uso, quitarlo (volviendo a la captura como miniatura) o pedir el
  permiso solo en una variante fuera de Play.

### T24 · `file_get` sin confinamiento con FileManager
- `MiDesk/Services/RemoteHost.cs` (case `file_get`)
- El invitado con ese permiso lee cualquier archivo del usuario del host; el
  texto del permiso no reflejaba ese alcance.
- **Hecho (21/12/2026):** se mantiene el gestor completo y el consentimiento
  ahora dice el alcance real: «Autorizado para leer y guardar cualquier archivo
  de este equipo con el gestor de archivos remoto» (`Models.cs`).

### T25 · El proyecto Android no hereda las políticas de avisos del resto
- `MiDesk.Android/MiDesk.Android.csproj`
- Sin `TreatWarningsAsErrors` ni `AnalysisLevel`; con ellas activadas hay 23
  avisos preexistentes que habría que limpiar primero.
- **Hecho (21/12/2026, `8d734bd`):** políticas activadas. Avisos limpiados:
  guardas de API por versión, nulabilidad, APIs obsoletas justificadas con
  pragma local y XA0141 (SkiaSharp, terceros) suprimido en el csproj.

### T26 · Restos de deuda de la auditoría del 21/12
- **Sesión UDP sin timeout total**: `MiDesk/Services/ReliableUdpStream.cs`. Si el FIN
  se pierde por completo, la sesión puede quedar abierta (el caso «FIN con hueco» ya
  se cierra a los 10 s). **Pendiente de decidir:** un timeout total cortaría sesiones
  ociosas legítimas; primero hay que decidir un keepalive.
- **Intro en Android**: `MiDesk.Android/MiDeskAccessibilityService.cs`. La binding
  de .NET no expone `ACTION_IME_ENTER` (el enum `Action` no lo tiene y la acción
  existe solo como objeto `AccessibilityAction`, cuyo id interno sale de un `R.id`
  del framework: no es un número documentado). Comprobado con `javap` sobre
  `android.jar`. No se inventa el valor: queda bloqueado hasta que la binding lo exponga.
- **JPEG en hilo de captura**: **hecho** (HandlerThread propio en `ScreenShareService`).
