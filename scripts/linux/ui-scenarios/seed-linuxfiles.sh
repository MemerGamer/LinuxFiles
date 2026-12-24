#!/usr/bin/env bash
# Seed for the rename scenario ($1 = sandbox home): the folders and the default file manager entry a user of LinuxFiles has.
set -euo pipefail
home="$1"
mkdir -p "$home/.config/files/settings" "$home/.local/share/files" "$home/.local/share/Files/Settings" "$home/.local/share/applications"
echo '{"AppThemeMode":"Dark","ShowHiddenItems":true}' >"$home/.config/files/settings/user_settings.json"
echo 'from LinuxFiles' >"$home/.local/share/files/seed.txt"
echo 'from LinuxFiles' >"$home/.local/share/Files/Settings/seed.txt"
printf '[Default Applications]\ninode/directory=io.github.memergamer.LinuxFiles.desktop\n' >"$home/.config/mimeapps.list"
printf '[Desktop Entry]\nType=Application\nName=Creel\nExec=creel %%U\nMimeType=inode/directory;\n' >"$home/.local/share/applications/io.github.memergamer.Creel.desktop"
(cd "$home" && find .config/files .local/share/files .local/share/Files -type f -exec sha256sum {} + | sort -k2) >"$(dirname "$home")/before.txt"
