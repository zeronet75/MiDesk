# Pruebas P2P y relay entre PC y portátil

Objetivo: probar MiDesk entre el PC de casa y el portátil usando internet real,
sin un tercer PC en otra casa.

## Requisitos

1. **PC de casa**: Windows, MiDesk en el puerto 7075, puerto 7075 abierto en los routers.
2. **Portátil**: Zorin OS no ejecuta MiDesk (WPF/Win32). Opciones:
   - VM de Windows en VirtualBox con red **puente** a la Wi-Fi.
   - Arranque dual Windows.
   - Otro portátil/tablet Windows.
   Para pruebas de conexión la VM sirve; captura/entrada/DPI no son representativos.
3. **Relay público**: VPS gratuito (Oracle Always Free) o de pago, ejecutando
   `MiDesk.Relay 7080`, con el puerto 7080 abierto.
   - No ejecutarlo en el mismo PC si el host se conecta por `127.0.0.1`: el relay
     anunciaría `127.0.0.1` como IP pública y el P2P directo fallaría.
4. **Móvil**: zona Wi-Fi compartida para el portátil. Es una red distinta y suele
   tener CGNAT, ideal para probar el fallback al relay.

## Escenario A: P2P directo

- PC host en casa con 7075 abierto.
- Portátil/VM conectado al hotspot del móvil.
- Ambos configurados con el mismo relay público.
- El invitado introduce el ID del PC.

Esperado:
- El invitado pide candidatos, conecta a `IP_PUBLICA:7075` y usa TLS con huella.
- Log del invitado: `P2P directo a ...`.
- Si falla, cae al relay en ~2 s.

## Escenario B: relay obligatorio

- Mantener el relay, pero dejar el 7075 sin reenviar (o cambiar `ListenPort` a un
  puerto no abierto y reiniciar MiDesk).
- Repetir la conexión.

Esperado:
- El intento directo falla y se usa el relay.
- La sesión funciona igual: pantalla, entrada, chat, archivos, audio.

## Escenario C: portátil como host

- Portátil/VM host en el hotspot (CGNAT).
- PC de casa como invitado.

Esperado:
- El P2P directo probablemente falla por CGNAT.
- El relay debe funcionar.

## Pruebas funcionales en cada escenario

- TLS: huella correcta; probar huella incorrecta y confirmar rechazo.
- Contraseña incorrecta y 2FA incorrecto.
- Permisos: denegar control, portapapeles, archivos, audio, túnel.
- Chat, portapapeles, archivos en ambos sentidos.
- Audio, micrófono y grabación MP4.
- Cambio de red del portátil: Wi-Fi casa → hotspot → Wi-Fi casa.
- Reinicio del relay y reconexión.
- Sesión de 10 minutos: latencia, fps, estabilidad.
- Rendimiento: tiempo de conexión, velocidad de archivo, uso de CPU.

## Evidencia a guardar

- Log `%APPDATA%\MiDesk\midesk.log` de ambos equipos.
- Consola del relay.
- Capturas de pantalla de la sesión.
- `Get-NetTCPConnection`/`ss` en host y relay.
- Tiempos de conexión y resultado de transferencias.
- Archivo MP4 y `ffprobe` si se prueba grabación.

## Limpieza

- Cerrar MiDesk: se borra el mapeo UPnP/NAT-PMP.
- Parar el relay.
- Cerrar la VM o volver a Zorin.
- No dejar el 7075 abierto si no se está usando.
