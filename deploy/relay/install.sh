#!/usr/bin/env bash
set -euo pipefail

# Uso: sudo bash install.sh <carpeta-del-relay> [puerto]
# Ejemplo: sudo bash install.sh /tmp/midesk-relay 7081
SOURCE="${1:-/tmp/midesk-relay}"
PORT="${2:-7080}"
DEST="/opt/midesk"

if [[ $EUID -ne 0 ]]; then
  echo "Ejecuta con sudo: sudo bash install.sh /ruta/al/relay [puerto]" >&2
  exit 1
fi

if [[ ! "$PORT" =~ ^[0-9]+$ ]] || (( PORT < 1 || PORT > 65535 )); then
  echo "Puerto no válido: $PORT" >&2
  exit 1
fi

if [[ ! -x "$SOURCE/MiDesk.Relay" ]]; then
  echo "No encuentro $SOURCE/MiDesk.Relay" >&2
  exit 1
fi

id -u midesk >/dev/null 2>&1 || useradd --system --no-create-home --shell /usr/sbin/nologin midesk

# Si ya estaba instalado, se detiene para poder reemplazar el binario.
systemctl stop midesk-relay 2>/dev/null || true

mkdir -p "$DEST"
cp -a "$SOURCE/." "$DEST/"
chmod 755 "$DEST/MiDesk.Relay"
chown -R midesk:midesk "$DEST"

# El servicio se genera con el puerto pedido (no se copia un fichero fijo).
cat > /etc/systemd/system/midesk-relay.service <<UNIT
[Unit]
Description=MiDesk Relay
After=network-online.target
Wants=network-online.target

[Service]
Type=simple
User=midesk
Group=midesk
ExecStart=/opt/midesk/MiDesk.Relay $PORT
Restart=always
RestartSec=3
NoNewPrivileges=true
PrivateTmp=true
ProtectSystem=strict
ProtectHome=true
ReadWritePaths=/opt/midesk
LimitNOFILE=65536

[Install]
WantedBy=multi-user.target
UNIT

systemctl daemon-reload
systemctl enable midesk-relay
systemctl restart midesk-relay

if command -v ufw >/dev/null 2>&1; then
  ufw allow "$PORT"/tcp || true
fi

sleep 2
echo "--- estado ---"
systemctl --no-pager --full status midesk-relay || true
echo "--- puerto $PORT ---"
ss -ltnp | grep ":$PORT" || echo "no escucha en $PORT"
echo "Relay instalado en el puerto $PORT. Logs: sudo journalctl -u midesk-relay -f"
