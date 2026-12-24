#!/usr/bin/env bash
# Install the app for the current user; --install-root-helper opts into a separate system install.
# Usage: scripts/linux/install-local.sh [--from artifacts/linux-x64] [--prefix ~/.local] [--install-root-helper]
# Layout: <prefix>/lib/creel, <prefix>/bin/creel (with a files link), desktop entry, icons, metainfo.
# An install of LinuxFiles, the earlier name, in the same prefix is replaced.
set -euo pipefail

root="$(cd "$(dirname "${BASH_SOURCE[0]}")/../.." && pwd)"
from="$root/artifacts/linux-x64"
prefix="${HOME}/.local"
app_id="io.github.memergamer.Creel"
install_helper=false

while [[ $# -gt 0 ]]; do
  case "$1" in
    --from) from="$2"; shift 2 ;;
    --prefix) prefix="$2"; shift 2 ;;
    --install-root-helper) install_helper=true; shift ;;
    -h|--help) sed -n '2,5p' "$0"; exit 0 ;;
    *) echo "Unknown argument: $1" >&2; exit 2 ;;
  esac
done

[[ -f "$from/Files.dll" ]] || { echo "No published build at $from (run scripts/linux/publish.sh)" >&2; exit 1; }

prefix="$(python3 - "$prefix" <<'PYTHON'
import os, sys
prefix = os.path.abspath(sys.argv[1])
if any(c in prefix for c in '\r\n'):
    raise SystemExit("Install prefix cannot contain line breaks")
print(prefix)
PYTHON
)"
# Not <prefix>/share/creel: in ~/.local that is the data folder of the user.
libdir="$prefix/lib/creel"
share="$prefix/share"

rm -rf "$libdir"
mkdir -p "$libdir"
cp -a "$from/." "$libdir/"

install -Dm755 "$root/packaging/linux/creel" "$prefix/bin/creel"
ln -sfn creel "$prefix/bin/files"

# Remove the files of an install under the earlier name; settings and data are elsewhere and stay.
old_id="io.github.memergamer.LinuxFiles"
if [[ -f "$share/linuxfiles/Files.dll" ]]; then rm -rf "$share/linuxfiles"; fi
rm -f "$share/metainfo/$old_id.metainfo.xml" "$share"/icons/hicolor/*/apps/"$old_id.png"
rm -f "$share/dbus-1/services/org.freedesktop.impl.portal.desktop.linuxfiles.service"

# The desktop entry gets an absolute Exec so it works even when ~/.local/bin is not on PATH.
install -d "$share/applications"
install_entry() { # source destination
python3 - "$1" "$2" "$prefix/bin/creel" <<'PYTHON'
import sys
source, destination, executable = sys.argv[1:]
# Exec quoting is followed by desktop-entry string escaping.
quoted = '"' + ''.join('\\' + c if c in '\\"`$' else '%%' if c == '%' else c for c in executable) + '"'
quoted = quoted.replace('\\', '\\\\').replace('\t', '\\t')
with open(source) as entry, open(destination, 'w') as output:
    for line in entry:
        if line.startswith('Exec=creel'):
            line = 'Exec=' + quoted + line[len('Exec=creel'):]
        output.write(line)
PYTHON
}
install_entry "$root/packaging/linux/$app_id.desktop" "$share/applications/$app_id.desktop"
# Keeps file associations and pinned launchers of the earlier name working.
install_entry "$root/packaging/linux/compat/$old_id.desktop" "$share/applications/$old_id.desktop"

install -Dm644 "$root/packaging/linux/$app_id.metainfo.xml" "$share/metainfo/$app_id.metainfo.xml"

# File chooser portal backend (off by default: portals.conf has to select it, see docs/linux-port/file-chooser-portal.md)
portal_service=org.freedesktop.impl.portal.desktop.creel
install -Dm644 "$root/packaging/linux/creel.portal" "$share/xdg-desktop-portal/portals/creel.portal"
install -Dm644 "$root/packaging/linux/compat/linuxfiles.portal" "$share/xdg-desktop-portal/portals/linuxfiles.portal"
install -d "$share/dbus-1/services"
while IFS= read -r line; do
  [[ "$line" == Exec=/usr/bin/creel* ]] && line="Exec=$prefix/bin/creel${line#Exec=/usr/bin/creel}"
  printf '%s\n' "$line"
done <"$root/packaging/linux/$portal_service.service" >"$share/dbus-1/services/$portal_service.service"

for icon in "$root"/packaging/linux/icons/hicolor/*/apps/"$app_id.png"; do
  size="$(basename "$(dirname "$(dirname "$icon")")")"
  install -Dm644 "$icon" "$share/icons/hicolor/$size/apps/$app_id.png"
done

if command -v update-desktop-database >/dev/null; then update-desktop-database "$share/applications" || true; fi
if command -v gtk-update-icon-cache >/dev/null; then gtk-update-icon-cache -q -t -f "$share/icons/hicolor" || true; fi

if [[ "$install_helper" == true ]]; then
  [[ -x "$from/elevation-helper/files-elevation-helper" ]] || { echo "Missing AOT helper in publish output" >&2; exit 1; }
  # Equivalent to sudo make install: trust this installer and the published build.
  read -r helper_hash _ < <(/usr/bin/sha256sum -- "$from/elevation-helper/files-elevation-helper")
  /usr/bin/sudo /usr/bin/python3 "$root/scripts/linux/install-root-helper.py" --from "$from/elevation-helper" --sha256 "$helper_hash"
fi

echo "Installed to $libdir; launcher at $prefix/bin/creel"
