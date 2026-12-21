# Handover de Sesión OpenCode
**Generado:** 2026-12-20 22:37 · **Actualizado:** 2026-12-21 | **Proyecto:** MiDesk (`D:\Proyecto test`) · **Stack:** .NET 11 / C# (WPF, Avalonia, Android, relay)

## 1. Estado Actual y Resumen de la Sesión
**Estado Git:** rama `main`, 8 commits sin subir (último `e59ae85`). Único archivo sin versionar: este handover.

```text
?? .opencode/CONTEXT_HANDOVER.md
```

Completado en la sesión:
- Auditoría cerrada: T15 con tests reales (`RelayServerTests`: relay como proceso, nonce, `ERROR fingerprint`, normalización de «-», protección del ID, validación del REG, pares simultáneos), respaldo legacy y `.sha256`; T13 y T14 cerrados.
- T17 (i18n): Android aplica el idioma en `Loaded` (no en `AttachedToVisualTree`), botón «Idioma: ES/EN» en Android, textos de Linux traducidos, pantallas principales verificadas en pantalla (WSLg y móvil real).
- Manual HTML actualizado con las funciones desde el 17/12.
- Túnel SSH inverso portátil → VPS **desmontado** (solo queda SSH por LAN en el portátil).
- Chrome del portátil: `...\Default\Network` tenía ACL solo para SYSTEM/Administradores y las cookies no persistían; ACL corregida con UAC y verificado cerrando/reabriendo Chrome.
- Móvil Redmi y tablet Npad X: depuración inalámbrica configurada; script `Conectar-Movil.cmd` en el escritorio; `ADB_MDNS_AUTO_CONNECT=all` en el entorno del usuario.
- Gmail: la contraseña no era recuperable de los datos guardados; el usuario la encontró.
- Tablet Npad X: APK **Release** de MiDesk Android (1.0.31) instalado y verificado en pantalla.
- Conexión probada en ambos sentidos: tablet → PC (el PC veía la pantalla de la tablet) y PC → tablet. El control del ratón desde el PC exigía activar el servicio de accesibilidad de MiDesk en la tablet; tras activarlo, la inyección de gestos se verificó (`gesto ... enviado=True` y clic real sobre un icono).
- Reservas DHCP del Livebox: verificadas tras reconectar el Wi-Fi de móvil y tablet.

**Tarea en curso (continuar aquí):** ninguna. P1 y P2 cerrados: reservas DHCP fijadas y verificadas tras reconectar el Wi-Fi de móvil y tablet.

## 2. Métricas y Estado de Compilación
- **Pruebas:** 265 tests en verde (`dotnet test MiDesk.slnx`).
- **Estado técnico:** compila sin errores. Linux Release linux-x64 publicado y ejecutado en WSLg; Android Debug/Release compilados e instalados; el móvil y la tablet tienen el APK Release final.

```text
Correctas! - Con error: 0, Superado: 265, Omitido: 0, Total: 265
```

## 3. Comandos Útiles de Terminal
- **Tests:** `dotnet test "D:\Proyecto test\MiDesk.slnx"`
- **ADB:** `C:\Users\Portatil de Julia.DESKTOP-H8SCKBL\AppData\Local\Android\Sdk\platform-tools\adb.exe`
- **Dispositivos ahora:** móvil Wi-Fi `192.168.1.43:37843`, tablet Wi-Fi `192.168.1.84:43265` (los puertos cambian al reiniciar la depuración; reconectar con el script).
- **Script escritorio:** `Conectar-Movil.cmd` (descubre por mDNS y conecta).
- **SSH portátil (LAN):** `ssh -i "$env:USERPROFILE\.ssh\id_ed25519" jose@192.168.1.50`
- **VPS:** `ssh -i "$env:USERPROFILE\.ssh\clouding_midesk_rsa" root@46.183.117.181` (sigue encendido por petición del usuario)
- **Router:** `http://192.168.1.1` (Livebox Arcadyan), abierto en Chrome de este PC.

## 4. Registro de Errores Comunes y Soluciones
- **Llamadas a herramientas escritas en el chat sin ejecutarse:** usar siempre el formato de función estándar del entorno; nunca el marcador alternativo `<|tool_call|>`.
- **Android Debug instalado a mano → `Failed to initialize CoreCLR`:** usar `-t:Install` o `-p:EmbedAssembliesIntoApk=true`.
- **`XA0134 android:debuggable`:** hay un APK Release instalado; usar `-p:EmbedAssembliesIntoApk=true`.
- **WSL: falta libicu:** `sudo apt-get install libicu-dev libfontconfig1 libx11-6 ...`.
- **Clave duplicada en el mapa de traducciones:** revienta al inicializar el `Dictionary`; comprobar duplicados antes de añadir.
- **Chrome pierde cookies:** revisar ACL de `...\Default\Network` (debe incluir el usuario).
- **Procesos colgados:** `taskkill /IM chrome.exe` (grácil) o `/F`; `Stop-Process -Id <pid> -Force`; `wsl -d Ubuntu -- pkill -f MiDesk.Linux`.
- **Clics del PC sin efecto sobre la tablet:** activar el servicio de accesibilidad de MiDesk en la tablet (botón «Permitir control» → «Control permitido ✓»). MIUI puede desactivarlo tras actualizar la app.
- **Toques por `adb shell input` que no llegan:** usar los límites reales de `uiautomator dump` (la posición visual de la captura no coincide exactamente con las coordenadas de entrada).

## 5. Decisiones de Arquitectura
- La localización vive en `MiDesk.Core`; `AvaloniaLocalization.Apply` al abrir ventanas y en Android al `Loaded`.
- Tests del relay real como proceso hijo (`ProjectReference` a `MiDesk.Relay`, puerto efímero leído de su salida).
- `UpdateService.ParseRelease` extraído para probar el respaldo `.sha256` sin red.
- El SSH al portátil es solo por LAN; el túnel inverso se retiró por ser de pruebas.
- Para trabajar con el portátil se usa una **sesión persistente** del helper `midesk-shell --daemon` (cola de ficheros) para no abrir/cerrar sesiones.

## 6. Próximos Pasos (Next Steps)
- **[P1] Hecho.** Reservas DHCP en el Livebox (Configuración avanzada → Red → DHCP), verificadas tras recargar la página del router:
  - PC MiDesk `192.168.1.37` · `00:24:01:CA:C2:48`
  - Zorin `192.168.1.46` · `B0:DC:EF:2F:EB:58`
  - Portatil Jose `192.168.1.50` · `EC:55:F9:B7:9C:27`
  - Movil Redmi `192.168.1.43` · `CA:7A:B0:58:88:18`
  - Tablet Npad X `192.168.1.84` · `00:08:22:90:2D:FC` (MAC real del dispositivo; se borró la entrada con la MAC aleatoria `22:11:DC:A7:F1:35`)
- **[P2] Hecho.** Tras cortar/reconectar el Wi-Fi: móvil conserva `.43` y tablet `.84` (confirmado por ping, ARP y `adb shell ip -f inet addr show wlan0`). Al cambiar la MAC de la tablet se cayó su Wi-Fi; al volver tomó `.84`.
- **[P3] Hecho.** `C:\Users\Jose\.ssh` del portátil solo contiene `authorized_keys` y `known_hosts` (sin archivos de prueba). Este handover queda actualizado; capturas temporales de la sesión eliminadas.
- **Nota:** el script `Conectar-Movil.cmd` solo descubre dispositivos que anuncian por mDNS; si no aparece la tablet, pedir el `IP:puerto` de su pantalla de depuración inalámbrica.

## 7. Limitaciones y Exclusiones
- La UI del router solo se puede manejar a través del navegador del usuario (pestaña prestada); no hay API directa sin credenciales.
- Las MAC de Android pueden ser aleatorias por red; se reservan las que ve el router.
- El VPS no se archivó: el usuario lo deja encendido unos días.
- La UI de Linux/Android se verificó en WSLg y en el móvil, no en todos los flujos.
