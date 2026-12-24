#!/usr/bin/env bash
# The update path of a real user: runs the released LinuxFiles 0.1.0-alpha17, then Creel twice, then a first start of Creel that is killed
# while it copies, and at the end alpha17 again. Checks the files after each run. Usage: update-from-alpha17.sh <empty work directory>
# Everything happens in a throwaway home on a private Xvfb display with a private D-Bus session. FILES_BIN is the build of Creel.
set -euo pipefail

work="$1"
rm -rf "$work"
mkdir -p "$work"
bin="${FILES_BIN:?}"
# OLD_BIN: an unpacked alpha17, instead of downloading it
old_bin="${OLD_BIN:-}"
if [[ -z "$old_bin" ]]; then
	curl -fsSL --retry 3 -o "$work/old.tar.gz" https://github.com/MemerGamer/LinuxFiles/releases/download/linux-v0.1.0-alpha17/files-linux-x64.tar.gz
	curl -fsSL --retry 3 -o "$work/SHA256SUMS" https://github.com/MemerGamer/LinuxFiles/releases/download/linux-v0.1.0-alpha17/SHA256SUMS
	(cd "$work" && awk '$2 ~ /files-linux-x64.tar.gz$/ {print $1 "  old.tar.gz"}' SHA256SUMS | sha256sum -c -)
	mkdir "$work/old" && tar xzf "$work/old.tar.gz" -C "$work/old"
	old_bin="$work/old/linux-x64"
fi

home="$work/home"
mkdir -p "$home"/{Desktop,Documents,Downloads,Music,Pictures,Videos,Pinned,.runtime} \
	"$home/.config/files/settings" "$home/.local/share/files/many" "$home/.local/share/Trash"/{files,info} "$home/.local/state/files"
chmod 700 "$home/.runtime"
: >"$home/.drives.txt"
for i in 1 2 3; do echo "$i" >"$home/Downloads/file$i.txt"; done

# What a user has in alpha17, in its own formats: settings, a tag of their own on a file, a pinned folder, a folder in the Grid layout
work_tag="c84a8131-c4de-47d9-9440-26e859d14b3d"
own_tag="11111111-2222-4333-8444-555555555555"
echo '{"AppThemeMode":"Dark","ShowHiddenItems":true}' >"$home/.config/files/settings/user_settings.json"
printf '{"FileTagList":[{"TagName":"Work","ColorString":"#D95319","Uid":"%s"},{"TagName":"My own tag","ColorString":"#00AA88","Uid":"%s"}]}' "$work_tag" "$own_tag" >"$home/.config/files/settings/filetags.json"
printf '["%s","%s"]' "$home/Downloads" "$home/Pinned" >"$home/.config/files/settings/pinned_folders.json"
printf '[{"Frn":null,"FilePath":"%s","Tags":["%s"],"XattrStale":false}]' "$home/Downloads/file1.txt" "$own_tag" >"$home/.local/share/files/filetags.json"
printf '[{"FilePath":"%s","Preferences":{"LayoutMode":4,"IsAdaptiveLayoutOverridden":true}}]' "$home/Downloads" >"$home/.local/share/files/layoutpreferences.json"
echo org.gnome.Nautilus.desktop >"$home/.local/state/files/previous-file-manager"
echo trashed >"$home/.local/share/Trash/files/old.txt"
printf '[Trash Info]\nPath=%s\nDeletionDate=2026-12-01T10:00:00\n' "$home/Documents/old.txt" >"$home/.local/share/Trash/info/old.txt.trashinfo"
# Enough files that a start can be killed in the middle of the copy (each one is flushed to the disk)
for i in $(seq 1 4000); do echo "$i" >"$home/.local/share/files/many/$i"; done

display=99
while [[ -e "/tmp/.X11-unix/X$display" || -e "/tmp/.X$display-lock" ]]; do display=$((display + 1)); done
Xvfb ":$display" -screen 0 1600x1000x24 -nolisten tcp -noreset >"$work/xvfb.log" 2>&1 &
xvfb_pid=$!
app_pid=""
stop() { # signal
	[[ -n "$app_pid" ]] || return 0
	kill "-$1" -- "-$app_pid" 2>/dev/null || true
	wait "$app_pid" 2>/dev/null || true
	app_pid=""
}
trap 'stop KILL; kill "$xvfb_pid" 2>/dev/null || true' EXIT
sleep 1

start() { # name, folder of the build, command...
	local name="$1" folder="$2"
	shift 2
	# shellcheck disable=SC2016
	setsid env -i PATH="$PATH" ${DOTNET_ROOT:+DOTNET_ROOT="$DOTNET_ROOT"} LANG=C.UTF-8 DISPLAY=":$display" LIBGL_ALWAYS_SOFTWARE=1 HOME="$home" \
		XDG_CONFIG_HOME="$home/.config" XDG_DATA_HOME="$home/.local/share" XDG_STATE_HOME="$home/.local/state" XDG_CACHE_HOME="$home/.cache" XDG_RUNTIME_DIR="$home/.runtime" \
		DBUS_SYSTEM_BUS_ADDRESS="unix:path=/nonexistent" GIO_USE_VFS=local GVFS_DISABLE_FUSE=1 FILES_LAUNCH_DRYRUN=1 \
		FILES_HEADLESS=1 FILES_HEADLESS_ROOT="$work" FILES_HEADLESS_DRIVES="$home/.drives.txt" \
		bash -c 'cd "$0" && exec dbus-run-session -- "$@"' "$folder" "$@" >"$work/$name.log" 2>&1 &
	app_pid=$!
}
run() { # name, class of the window, folder of the build, command...: opens Downloads, takes a screenshot and quits
	local name="$1" class="$2" win=""
	echo "--- $name"
	start "$name" "${@:3}" "$home/Downloads"
	for _ in $(seq 60); do
		win="$(DISPLAY=":$display" xdotool search --onlyvisible --class "$class" 2>/dev/null | tail -1 || true)"
		[[ -n "$win" ]] && break
		sleep 1
	done
	[[ -n "$win" ]] || { echo "FAIL: $name shows no window"; tail -20 "$work/$name.log"; }
	sleep 12
	ffmpeg -nostdin -loglevel error -y -f x11grab -video_size 1600x1000 -i ":$display" -frames:v 1 "$work/$name.png"
	kill -0 "$app_pid" 2>/dev/null || echo "FAIL: $name ended by itself"
	stop TERM
}
alpha17() { run "$1" Files "$old_bin" ./Files; }
creel() { run "$1" Creel "$bin" dotnet Files.dll; }

old_folders=(.config/files .local/share/files .local/share/Files .local/state/files .local/share/Trash Downloads Documents Pinned)
sums() { (cd "$home" && for f in "${old_folders[@]}"; do [[ -e "$f" ]] && find "$f" -type f -exec sha256sum {} +; done | sort -k2); }
unchanged() { # name
	sums | diff "$work/before.txt" - || echo "FAIL: $1 changed the folders of LinuxFiles, the trash or the user's files"
}
# The values the user set, read from the folders of one app: creel, or files for LinuxFiles
values() {
	python3 -I - "$home" "$1" "$own_tag" <<'PY' || echo "FAIL: data in '$1' is not right"
import json, pathlib, sys
home, app, tag = pathlib.Path(sys.argv[1]), sys.argv[2], sys.argv[3]
settings, data = home / ".config" / app / "settings", home / ".local/share" / app
read = lambda path: json.loads(path.read_text(encoding="utf-8-sig"))
user = read(settings / "user_settings.json")
found = {
    "theme": user["AppThemeMode"] in ("Dark", 2),
    "hidden files": user["ShowHiddenItems"] is True,
    "own tag": any(t.get("TagName") == "My own tag" and t["Uid"] == tag for t in read(settings / "filetags.json")["FileTagList"]),
    "pinned folders": [p for p in read(settings / "pinned_folders.json") if p != "trash:///"] == [str(home / "Downloads"), str(home / "Pinned")],
    "tagged file": [(t["FilePath"], t["Tags"]) for t in read(data / "filetags.json")] == [(str(home / "Downloads/file1.txt"), [tag])],
    "layout": any(e["FilePath"] == str(home / "Downloads") and e["Preferences"]["LayoutMode"] in (4, "GridView") for e in read(data / "layoutpreferences.json")),
    "all files": len(list((data / "many").iterdir())) == 4000,
    "state": (home / ".local/state" / app / "previous-file-manager").read_text().strip() == "org.gnome.Nautilus.desktop",
}
print(f"    {app}:", ", ".join(k for k, ok in found.items() if ok))
wrong = [k for k, ok in found.items() if not ok]
if wrong:
    for path in (settings / "user_settings.json", settings / "filetags.json", settings / "pinned_folders.json", data / "filetags.json", data / "layoutpreferences.json"):
        print(f"    {path.name}: {path.read_text(encoding='utf-8-sig')[:600]}")
    sys.exit("wrong: " + ", ".join(wrong))
PY
}
settled() {
	for d in .config/creel .local/share/creel .local/state/creel; do [[ -f "$home/$d/.creel-migrated" ]] || echo "FAIL: $d is not settled"; done
	find "$home/.config" "$home/.local" -name '.creel-migrating*' | sed 's/^/FAIL: left behind: /'
}

alpha17 1-alpha17
values files
sums >"$work/before.txt"

creel 2-creel-first-start
settled; values creel; unchanged "the first start"

# A change in Creel stays, and a later change in LinuxFiles does not come over
sed -i 's/"ShowHiddenItems": *true/"ShowHiddenItems": false/' "$home/.config/creel/settings/user_settings.json"
creel 3-creel-second-start
settled; unchanged "the second start"
grep -q '"ShowHiddenItems": *false' "$home/.config/creel/settings/user_settings.json" || echo "FAIL: the second start took the settings of LinuxFiles again"

echo "--- first start, killed while it copies"
rm -rf "$home/.config/creel" "$home/.local/share/creel" "$home/.local/state/creel"
start 4-creel-killed "$bin" dotnet Files.dll
for _ in $(seq 3000); do
	# The folder changes while it is read, so find may fail
	n="$({ find "$home/.local/share" -path '*/.creel-migrating-*/many/*' 2>/dev/null || true; } | wc -l)"
	[[ "$n" -ge 50 ]] && break
	sleep 0.01
done
stop KILL
[[ -n "$(find "$home/.local/share" -maxdepth 1 -name '.creel-migrating-*')" && ! -e "$home/.local/share/creel" ]] || echo "FAIL: the start was not killed during the copy, so this proves nothing"
unchanged "the killed start"
creel 5-creel-after-the-kill
settled; values creel; unchanged "the start after the kill"

alpha17 6-alpha17-again
values files
echo "--- done"
