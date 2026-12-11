#!/usr/bin/env bash
set -euo pipefail

SOURCE="${1:-/tmp/midesk-relay}"
DEST="/opt/midesk"

if [[ $EUID -ne 0 ]]; then
  echo "Ejecuta con sudo: sudo bash install.sh /ruta/al/relay" >&2
  exit 1
fi

if [[ ! -x "$SOURCE/MiDesk.Relay" ]]; then
  echo "No encuentro $SOURCE/MiDesk.Relay" >&2
  exit 1
fi

id -u midesk >/dev/null 2>&1 || useradd --system --no-create-home --shell /usr/sbin/nologin midesk

mkdir -p "$DEST"
cp -f "$SOURCE/MiDesk.Relay" "$DEST/MiDesk.Relay"
chmod 755 "$DEST/MiDesk.Relay"
chown -R midesk:midesk "$DEST"

cp -f "$(dirname "$0")/midesk-relay.service" /etc/systemd/system/midesk-relay.service 2>/dev/null || \
  cat > /etc/systemd/system/midesk-relay.service <<'UNIT'
[Unit]
Description=MiDesk Relay
After=network-online.target
Wants=network-online.target

[Service]
Type=simple
User=midesk
Group=midesk
ExecStart=/opt/midesk/MiDesk.Relay 7080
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
systemctl enable --now midesk-relay

if command -v ufw >/dev/null 2>&1; then
  ufw allow 7080/tcp || true
fi

sleep 1
systemctl --no-pager --full status midesk-relay || true
ss -ltnp | grep 7080 || true
echo "Relay instalado. Logs: sudo journalctl -u midesk-relay -f"
