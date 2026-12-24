#!/usr/bin/env bash
# Remove a user-local Creel install made by install-local.sh.
# Usage: scripts/linux/uninstall-local.sh [--prefix ~/.local]   (settings and data stay)
set -euo pipefail

prefix="${HOME}/.local"
app_id="io.github.memergamer.Creel"
old_id="io.github.memergamer.LinuxFiles"

while [[ $# -gt 0 ]]; do
  case "$1" in
    --prefix) prefix="$2"; shift 2 ;;
    -h|--help) sed -n '2,3p' "$0"; exit 0 ;;
    *) echo "Unknown argument: $1" >&2; exit 2 ;;
  esac
done

share="$prefix/share"

# <prefix>/share/creel is not part of the install: in ~/.local it is the data folder of the user.
rm -rf "$prefix/lib/creel"
if [[ "$(readlink "$prefix/bin/files")" == creel ]]; then rm -f "$prefix/bin/files"; fi
rm -f "$prefix/bin/creel"
rm -f "$share/applications/$app_id.desktop" "$share/applications/$old_id.desktop" "$share/metainfo/$app_id.metainfo.xml"
rm -f "$share/xdg-desktop-portal/portals/creel.portal" "$share/xdg-desktop-portal/portals/linuxfiles.portal" "$share/dbus-1/services/org.freedesktop.impl.portal.desktop.creel.service"
rm -f "$share"/icons/hicolor/*/apps/"$app_id.png"

if command -v update-desktop-database >/dev/null; then update-desktop-database "$share/applications" || true; fi
if [[ -d "$share/icons/hicolor" ]] && command -v gtk-update-icon-cache >/dev/null; then
  gtk-update-icon-cache -q -t -f "$share/icons/hicolor" || true
fi

echo "Uninstalled Creel from $prefix"
