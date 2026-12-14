#!/usr/bin/env bash
# Instalador local del cliente MiDesk para Linux (sin root).
# Uso: bash install.sh <carpeta-publish> [--autostart]
set -euo pipefail

SOURCE="${1:-}"
if [[ -z "$SOURCE" || ! -x "$SOURCE/MiDesk.Linux" ]]; then
  echo "Uso: bash install.sh <carpeta-con-MiDesk.Linux> [--autostart]" >&2
  exit 1
fi
AUTOSTART=0
for arg in "$@"; do
  [[ "$arg" == "--autostart" ]] && AUTOSTART=1
done

DEST="$HOME/.local/share/midesk-linux"
APPS="$HOME/.local/share/applications"
AUTO="$HOME/.config/autostart"
mkdir -p "$DEST" "$APPS" "$AUTO"
rm -rf "$DEST"/*
cp -a "$SOURCE/." "$DEST/"
chmod +x "$DEST/MiDesk.Linux"

cat > "$APPS/midesk-linux.desktop" <<DESKTOP
[Desktop Entry]
Type=Application
Name=MiDesk
Comment=Control remoto MiDesk (cliente Linux)
Exec=$DEST/MiDesk.Linux
Icon=computer
Terminal=false
Categories=Network;RemoteAccess;
DESKTOP
chmod +x "$APPS/midesk-linux.desktop"

if [[ "$AUTOSTART" -eq 1 ]]; then
  cp "$APPS/midesk-linux.desktop" "$AUTO/midesk-linux.desktop"
  echo "Autoarranque activado en $AUTO/midesk-linux.desktop"
fi

echo "MiDesk Linux instalado en $DEST"
echo "Lanzador creado en $APPS/midesk-linux.desktop"
