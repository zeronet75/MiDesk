#!/usr/bin/env bash
# Construye un .deb sencillo a partir de la carpeta publish del cliente Linux.
# Uso: bash build-deb.sh <carpeta-publish> <salida.deb>
set -euo pipefail

SOURCE="${1:-}"
SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
# Versión del paquete: la del proyecto Linux (MiDesk.Linux.csproj), no una fija.
VERSION="$(sed -n 's:.*<Version>\(.*\)</Version>.*:\1:p' "$SCRIPT_DIR/../../MiDesk.Linux/MiDesk.Linux.csproj" | head -1)"
[[ -n "$VERSION" ]] || { echo "No se pudo leer <Version> de MiDesk.Linux.csproj" >&2; exit 1; }
OUT="${2:-midesk-linux_${VERSION}_amd64.deb}"
if [[ -z "$SOURCE" || ! -x "$SOURCE/MiDesk.Linux" ]]; then
  echo "Uso: bash build-deb.sh <carpeta-con-MiDesk.Linux> [salida.deb]" >&2
  exit 1
fi

WORK="$(mktemp -d)"
chmod 755 "$WORK"
trap 'rm -rf "$WORK"' EXIT

mkdir -p "$WORK/DEBIAN" "$WORK/opt/midesk-linux" "$WORK/usr/share/applications" "$WORK/usr/bin" "$WORK/lib/udev/rules.d"
cp -a "$SOURCE/." "$WORK/opt/midesk-linux/"
chmod +x "$WORK/opt/midesk-linux/MiDesk.Linux"
ln -s /opt/midesk-linux/MiDesk.Linux "$WORK/usr/bin/midesk-linux"
if [[ -f "$SCRIPT_DIR/60-midesk-uinput.rules" ]]; then
  cp "$SCRIPT_DIR/60-midesk-uinput.rules" "$WORK/lib/udev/rules.d/60-midesk-uinput.rules"
fi

cat > "$WORK/DEBIAN/postinst" <<'POSTINST'
#!/bin/sh
set -e
udevadm control --reload-rules >/dev/null 2>&1 || true
udevadm trigger /sys/class/misc/uinput >/dev/null 2>&1 || true
exit 0
POSTINST
chmod 755 "$WORK/DEBIAN/postinst"

cat > "$WORK/usr/share/applications/midesk-linux.desktop" <<'DESKTOP'
[Desktop Entry]
Type=Application
Name=MiDesk
Comment=Control remoto MiDesk (cliente Linux)
Exec=/opt/midesk-linux/MiDesk.Linux
Icon=computer
Terminal=false
Categories=Network;RemoteAccess;
DESKTOP

cat > "$WORK/DEBIAN/control" <<CONTROL
Package: midesk-linux
Version: $VERSION
Section: net
Priority: optional
Architecture: amd64
Maintainer: Juan Ramon Martin <zerotools@hotmail.com>
Homepage: https://github.com/zeronet75/MiDesk
Description: Cliente Linux de control remoto MiDesk
CONTROL

dpkg-deb --build "$WORK" "$OUT" >/dev/null
echo "Paquete creado: $OUT"
