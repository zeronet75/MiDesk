# Relay de MiDesk en Oracle Cloud

Objetivo: ejecutar `MiDesk.Relay` en una VM gratuita de Oracle Cloud con IP pública
y el puerto 7080 accesible.

## 1. Crear la VM (Oracle Cloud)

1. Región recomendada: **Spain (Madrid) `eu-madrid-1`**.
2. Compute → Instances → Create instance.
3. Imagen: **Ubuntu 24.04** o 22.04.
4. Forma:
   - `VM.Standard.E2.1.Micro` (AMD, x86_64) si está disponible en Always Free.
   - `VM.Standard.A1.Flex` (ARM) si hay capacidad; en ese caso publica para `linux-arm64`.
5. Red: VCN por defecto con subred pública. Asigna **IPv4 pública**.
6. SSH: pega la clave pública `midesk_oracle.pub`.
7. Al terminar, apunta la **IP pública**.

## 2. Abrir el puerto 7080

En la VCN → Security List (o Network Security Group) añade una regla de entrada:

- Origen: `0.0.0.0/0`
- Protocolo: TCP
- Puerto: `7080`

Si el sistema tiene firewall propio:

```bash
sudo ufw allow 7080/tcp
```

## 3. Copiar el relay

Desde Windows, en la raíz del repo:

```powershell
scp -i $env:USERPROFILE\.ssh\midesk_oracle -r publish\linux-x64 ubuntu@IP_PUBLICA:/tmp/midesk-relay
scp -i $env:USERPROFILE\.ssh\midesk_oracle deploy\relay\install.sh ubuntu@IP_PUBLICA:/tmp/
```

## 4. Instalar como servicio

```bash
ssh -i C:\Users\TU_USUARIO\.ssh\midesk_oracle ubuntu@IP_PUBLICA
sudo bash /tmp/install.sh /tmp/midesk-relay
```

Comprobar:

```bash
sudo systemctl status midesk-relay
sudo journalctl -u midesk-relay -f
ss -ltnp | grep 7080
```

## 5. Configurar MiDesk

En ambos equipos:

- Ajustes → Conexión → Relay.
- Host: IP pública de Oracle.
- Puerto: `7080`.
- Usar relay: activado.

El relay solo reenvía TLS cifrado; no puede leer pantalla, entrada ni archivos.

## 6. Seguridad

- SSH solo con clave; no habilites contraseña.
- Firewall: solo 22 (idealmente restringido a tu IP) y 7080.
- Actualiza Ubuntu: `sudo apt update && sudo apt upgrade -y`.
- El relay no tiene autenticación de registro ni rate limiting; para uso público habría que añadirlo.
- No publiques el puerto 7075 del PC si no lo necesitas.

## 7. Prueba

Desde el PC y desde el portátil/hotspot:

1. Conecta ambos a la misma IP de relay.
2. Comprueba que el ID del host aparece registrado.
3. Conecta por ID desde el otro equipo.
4. Si el P2P directo falla, debe entrar el relay.

## 8. Noticias e invitaciones

- **Noticias (`NEWS`)**: el relay sirve el fichero `news.json` que esté junto al ejecutable
  (`C:\Program Files\MiDeskRelay\news.json` en Windows o `/opt/midesk/news.json` en Linux).
  Es un array JSON con `title`, `text`, `date` y `url` opcional. Para publicar una noticia
  basta con editar ese archivo; los clientes lo descargan al iniciar y guardan una caché local.
- **Invitaciones (`INVITE`)**: el relay reenvía una invitación entre dos IDs conectados
  (`INVITE <fromId> <toId> <aliasB64> <textB64>`). El cliente la guarda en
  `%APPDATA%\MiDesk\invitations.json` y la muestra en la pestaña Invitaciones; aceptar
  simplemente inicia una conexión normal por ID (con TLS y consentimiento del host).
- **P2P UDP (`UDPINFO`/`CANDIDATES` extendido)**: tras `REG`, el host puede enviar
  `UDPINFO <ipPública|-> <puertoPúblico> <puertoLocal>`. `CANDIDATES` añade esos tres
  campos al final de su respuesta; los clientes antiguos los ignoran y los nuevos intentan
  el transporte UDP fiable antes de TCP/relay.
