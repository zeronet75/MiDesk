#!/usr/bin/env bash
# Verificación automática del restore_token del portal ScreenCast de GNOME.
# Uso (en un escritorio GNOME Wayland de pruebas, con la sesión desbloqueada):
#   bash deploy/qa/verify-wayland-restore.sh [ruta/portal_capture.py]
# Variables opcionales: MIDESK_PORTAL_TOKEN, DISPLAY, WAYLAND_DISPLAY, XAUTHORITY.
# Requiere python3-gi, at-spi2-core y gsettings; el diálogo se acepta vía AT-SPI.
set -euo pipefail

SCRIPT="${1:-$HOME/.local/share/midesk-linux/portal_capture.py}"
HERE="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
TOKEN="${MIDESK_PORTAL_TOKEN:-$HOME/.config/MiDesk/portal-token}"
export XDG_RUNTIME_DIR="${XDG_RUNTIME_DIR:-/run/user/$(id -u)}"
export DBUS_SESSION_BUS_ADDRESS="${DBUS_SESSION_BUS_ADDRESS:-unix:path=$XDG_RUNTIME_DIR/bus}"
export WAYLAND_DISPLAY="${WAYLAND_DISPLAY:-wayland-0}"
export DISPLAY="${DISPLAY:-:0}"
if [[ -z "${XAUTHORITY:-}" ]]; then
  XAUTHORITY="$(ls "$XDG_RUNTIME_DIR"/.mutter-Xwaylandauth.* 2>/dev/null | head -1 || true)"
  export XAUTHORITY
fi

if [[ ! -f "$SCRIPT" ]]; then
  echo "FAIL: no existe $SCRIPT" >&2
  exit 1
fi

OLD_ACCESSIBILITY="$(gsettings get org.gnome.desktop.interface toolkit-accessibility 2>/dev/null || echo false)"
cleanup() {
  pkill -TERM -f "python3 .*portal_capture\.py" 2>/dev/null || true
  sleep 1
  pkill -TERM -x gst-launch-1.0 2>/dev/null || true
  if [[ "$OLD_ACCESSIBILITY" == "true" ]]; then
    gsettings set org.gnome.desktop.interface toolkit-accessibility true 2>/dev/null || true
  else
    gsettings set org.gnome.desktop.interface toolkit-accessibility false 2>/dev/null || true
  fi
}
trap cleanup EXIT

if gdbus call --session --dest org.gnome.ScreenSaver --object-path /org/gnome/ScreenSaver \
     --method org.gnome.ScreenSaver.GetActive 2>/dev/null | grep -q true; then
  echo "FAIL: la sesión GNOME está bloqueada; desbloquéala antes de ejecutar la prueba." >&2
  exit 2
fi
gsettings set org.gnome.desktop.interface toolkit-accessibility true

FRAME_BYTES=$((1024 * 768 * 4))
rm -f "$TOKEN" /tmp/midesk-portal-run1.log /tmp/midesk-portal-run1.raw \
      /tmp/midesk-portal-run2.log /tmp/midesk-portal-run2.raw

echo "== Arranque 1: debe mostrarse el diálogo real de GNOME y guardarse el token =="
(timeout 60 python3 "$SCRIPT" 1024 768 5 "$TOKEN" \
  > /tmp/midesk-portal-run1.raw 2> /tmp/midesk-portal-run1.log &)
sleep 2
python3 "$HERE/atspi_accept_portal.py" 20
for _ in $(seq 1 60); do
  [[ -s "$TOKEN" ]] && break
  sleep 0.25
done
for _ in $(seq 1 40); do
  [[ -s /tmp/midesk-portal-run1.raw ]] && break
  sleep 0.25
done
[[ -s "$TOKEN" ]] || { echo "FAIL: no se guardó restore_token"; cat /tmp/midesk-portal-run1.log; exit 3; }
[[ -s /tmp/midesk-portal-run1.raw ]] || { echo "FAIL: sin frames en arranque 1"; cat /tmp/midesk-portal-run1.log; exit 4; }
TOKEN1="$(sha256sum "$TOKEN" | awk '{print $1}')"
RAW1="$(stat -c %s /tmp/midesk-portal-run1.raw)"
pkill -TERM -f "python3 .*portal_capture\.py" 2>/dev/null || true
sleep 2
pkill -TERM -x gst-launch-1.0 2>/dev/null || true
sleep 1
echo "OK arranque 1: token=$(cat "$TOKEN") raw=${RAW1}B"

echo "== Arranque 2: con restore_token no debe aparecer diálogo y deben llegar frames =="
(timeout 40 python3 "$SCRIPT" 1024 768 5 "$TOKEN" \
  > /tmp/midesk-portal-run2.raw 2> /tmp/midesk-portal-run2.log &)
sleep 4
grep -q "SelectSources (con restore_token)" /tmp/midesk-portal-run2.log \
  || { echo "FAIL: no se usó restore_token"; cat /tmp/midesk-portal-run2.log; exit 5; }
DIALOG="$(python3 "$HERE/portal_check_frame.py")"
echo "AT-SPI: $DIALOG"
[[ "$DIALOG" == "NO_DIALOG_FRAME" ]] || { echo "FAIL: apareció diálogo en arranque 2"; exit 6; }
for _ in $(seq 1 40); do
  [[ -s /tmp/midesk-portal-run2.raw ]] && break
  sleep 0.25
done
[[ -s /tmp/midesk-portal-run2.raw ]] || { echo "FAIL: sin frames en arranque 2 (¿keepalive-time?)"; cat /tmp/midesk-portal-run2.log; exit 7; }
TOKEN2="$(sha256sum "$TOKEN" | awk '{print $1}')"
[[ "$TOKEN1" == "$TOKEN2" ]] || { echo "FAIL: el token cambió"; exit 8; }
RAW2="$(stat -c %s /tmp/midesk-portal-run2.raw)"
echo "OK arranque 2: sin diálogo, token reutilizado, raw=${RAW2}B"
echo "PASS"
