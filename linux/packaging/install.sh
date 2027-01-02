#!/usr/bin/env bash
# Installs Orbit for your account only (no root needed): ~/.local/opt/orbit, a launcher in your app menu and `orbit` on your PATH.
#   ./install.sh            install or update
#   ./install.sh --default  also make Orbit the default app for folders
set -euo pipefail
here=$(cd "$(dirname "$0")" && pwd)
dest=$(realpath -m "$HOME/.local/opt/orbit")
apps="${XDG_DATA_HOME:-$HOME/.local/share}/applications"
icons="${XDG_DATA_HOME:-$HOME/.local/share}/icons/hicolor/256x256/apps"
bin="$HOME/.local/bin"

pkill -x orbit 2>/dev/null && sleep 1 || true
mkdir -p "$dest" "$apps" "$icons" "$bin"
cp -r "$here"/. "$dest"/
chmod 755 "$dest/orbit"
cp "$here/orbit.png" "$icons/orbit-file-manager.png"
ln -sf "$dest/orbit" "$bin/orbit"
sed "s|@BIN@|$dest/orbit|g" "$here/orbit.desktop" > "$apps/orbit-file-manager.desktop"
command -v update-desktop-database >/dev/null && update-desktop-database "$apps" 2>/dev/null || true
command -v gtk-update-icon-cache >/dev/null && gtk-update-icon-cache -q "${icons%/256x256/apps}" 2>/dev/null || true
if [ "${1:-}" != "--default" ]; then
  "$dest/orbit" --portal-conf update || true # replaces the portal configuration of earlier versions, if it is there
else
  mkdir -p "${XDG_CONFIG_HOME:-$HOME/.config}" # xdg-mime can't create it on a new account
  xdg-mime default orbit-file-manager.desktop inode/directory && echo "Orbit is now the default app for folders."
  # File dialogs of portal-using apps (browsers etc.) are answered by Orbit instead of the desktop's dialog.
  data="${XDG_DATA_HOME:-$HOME/.local/share}"
  pdir="$data/xdg-desktop-portal/portals"; sdir="$data/dbus-1/services"
  mkdir -p "$pdir" "$sdir"
  printf '[portal]\nDBusName=org.freedesktop.impl.portal.desktop.orbit\nInterfaces=org.freedesktop.impl.portal.FileChooser;\nUseIn=KDE;GNOME;\n' > "$pdir/orbit.portal"
  # keeps the desktop's own choice for everything but the file dialog
  "$dest/orbit" --portal-conf on || echo "The portal configuration couldn't be written, so file dialogs stay as they are."
  printf '[D-BUS Service]\nName=org.freedesktop.impl.portal.desktop.orbit\nExec=%s --portal\n' "$dest/orbit" > "$sdir/org.freedesktop.impl.portal.desktop.orbit.service"
  # "Show in folder" from other apps starts Orbit when it isn't running (same as the switch in Settings).
  printf '[D-BUS Service]\nName=org.freedesktop.FileManager1\nExec=%s\n' "$dest/orbit" > "$sdir/org.freedesktop.FileManager1.service"
  # a session bus that started before this folder existed only sees the new services after a reload
  dbus-send --session --print-reply --dest=org.freedesktop.DBus /org/freedesktop/DBus org.freedesktop.DBus.ReloadConfig >/dev/null 2>&1 || true
  systemctl --user restart xdg-desktop-portal 2>/dev/null || true
  echo "Orbit also answers file dialogs from portal apps (open/save)."
fi
echo "Installed Orbit to $dest — find it in your app menu, or run: orbit"
case ":$PATH:" in *":$bin:"*) ;; *) echo "(Add $bin to your PATH to start it with the orbit command.)";; esac
