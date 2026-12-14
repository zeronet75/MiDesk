#!/usr/bin/env bash
# Construye un .deb sencillo a partir de la carpeta publish del cliente Linux.
# Uso: bash build-deb.sh <carpeta-publish> <salida.deb>
set -euo pipefail

SOURCE="${1:-}"
OUT="${2:-midesk-linux_0.1_amd64.deb}"
if [[ -z "$SOURCE" || ! -x "$SOURCE/MiDesk.Linux" ]]; then
  echo "Uso: bash build-deb.sh <carpeta-con-MiDesk.Linux> [salida.deb]" >&2
  exit 1
fi

WORK="$(mktemp -d)"
chmod 755 "$WORK"
trap 'rm -rf "$WORK"' EXIT

mkdir -p "$WORK/DEBIAN" "$WORK/opt/midesk-linux" "$WORK/usr/share/applications" "$WORK/usr/bin"
cp -a "$SOURCE/." "$WORK/opt/midesk-linux/"
chmod +x "$WORK/opt/midesk-linux/MiDesk.Linux"
ln -s /opt/midesk-linux/MiDesk.Linux "$WORK/usr/bin/midesk-linux"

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

cat > "$WORK/DEBIAN/control" <<'CONTROL'
Package: midesk-linux
Version: 0.1
Section: net
Priority: optional
Architecture: amd64
Maintainer: MiDesk
Description: Cliente Linux de control remoto MiDesk
CONTROL

dpkg-deb --build "$WORK" "$OUT" >/dev/null
echo "Paquete creado: $OUT"
