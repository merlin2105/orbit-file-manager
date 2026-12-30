#!/usr/bin/env bash
# Makes Orbit the default file manager for this account — with a full backup of everything it touches.
#
#   ./default-file-manager.sh status    what is the default right now, is there a backup?
#   ./default-file-manager.sh apply     back up the current settings (once), then make Orbit the default for folders
#   ./default-file-manager.sh restore   put the backed-up files back exactly as they were
#
# The backup lives in ${XDG_DATA_HOME:-~/.local/share}/orbit-default-backup and is never overwritten,
# so the original state can be restored even after several apply runs.
set -euo pipefail

desktop="orbit-file-manager.desktop"
backup="${XDG_DATA_HOME:-$HOME/.local/share}/orbit-default-backup"
files=(
  "$HOME/.config/mimeapps.list"
  "$HOME/.local/share/applications/mimeapps.list"
  "$HOME/.local/share/applications/mimeinfo.cache"
  "$HOME/.config/kdeglobals"
  "$HOME/.local/share/dbus-1/services/org.freedesktop.FileManager1.service"
)
orbit_bin="${ORBIT_BIN:-$HOME/.local/opt/orbit/orbit}"
fm1_service="$HOME/.local/share/dbus-1/services/org.freedesktop.FileManager1.service"

usage() { echo "Usage: $0 status|apply|restore" >&2; exit 1; }

refresh_caches() {
  command -v update-desktop-database >/dev/null 2>&1 && update-desktop-database "$HOME/.local/share/applications" >/dev/null 2>&1 || true
  command -v kbuildsycoca6 >/dev/null 2>&1 && kbuildsycoca6 --noincremental >/dev/null 2>&1 || true
}

status() {
  echo "Default for folders (xdg-mime): $(xdg-mime query default inode/directory 2>/dev/null || echo '(none)')"
  echo "mimeapps.list entry:"
  grep -n 'inode/directory' "$HOME/.config/mimeapps.list" 2>/dev/null || echo "  (none)"
  if [ -f "$backup/created" ]; then
    echo "Backup: $backup (created $(cat "$backup/created"))"
  else
    echo "Backup: none yet ($backup)"
  fi
}

backup_state() {
  if [ -f "$backup/created" ]; then
    echo "Backup already exists, keeping the original: $backup"
    return
  fi
  for f in "${files[@]}"; do
    mkdir -p "$backup/files$(dirname "$f")"
    if [ -f "$f" ]; then
      cp -a "$f" "$backup/files$f"
    else
      : > "$backup/files$f.absent"
    fi
  done
  {
    echo "created=$(date -Is)"
    echo "user=$USER host=$(hostname)"
    echo "xdg-mime inode/directory=$(xdg-mime query default inode/directory 2>/dev/null || true)"
    echo "xdg-mime inode/mount-point=$(xdg-mime query default inode/mount-point 2>/dev/null || true)"
    echo "xdg-mime inode/symlink=$(xdg-mime query default inode/symlink 2>/dev/null || true)"
  } > "$backup/meta.txt"
  date -Is > "$backup/created"
  echo "Backup written to $backup"
}

apply_default() {
  backup_state
  xdg-mime default "$desktop" inode/directory
  # "Show in folder" from browsers goes through org.freedesktop.FileManager1: when Orbit isn't running, let D-Bus
  # activate Orbit for it instead of Dolphin's daemon.
  mkdir -p "$(dirname "$fm1_service")"
  printf '[D-BUS Service]\nName=org.freedesktop.FileManager1\nExec=%s\n' "$orbit_bin" > "$fm1_service"
  command -v dbus-send >/dev/null 2>&1 && dbus-send --session --print-reply --dest=org.freedesktop.DBus / org.freedesktop.DBus.ReloadConfig >/dev/null 2>&1 || true
  refresh_caches
  echo "Orbit is now the default for folders."
  status
}

restore_default() {
  [ -f "$backup/created" ] || { echo "No backup found at $backup" >&2; exit 1; }
  for f in "${files[@]}"; do
    if [ -f "$backup/files$f" ]; then
      mkdir -p "$(dirname "$f")"
      cp -a "$backup/files$f" "$f"
    elif [ -f "$backup/files$f.absent" ]; then
      rm -f "$f"
    fi
  done
  command -v dbus-send >/dev/null 2>&1 && dbus-send --session --print-reply --dest=org.freedesktop.DBus / org.freedesktop.DBus.ReloadConfig >/dev/null 2>&1 || true
  refresh_caches
  echo "Original state restored (the backup stays at $backup)."
  status
}

cmd="${1:-status}"
case "$cmd" in
  status) status ;;
  apply) apply_default ;;
  restore) restore_default ;;
  *) usage ;;
esac
