#!/usr/bin/env bash
# Runs the UI scenarios one after the other (CI): drops of other programs (s2*) the jump in a long Details list (s3a) and the first start over the data of LinuxFiles (s4a). Usage: run-all.sh [scenario...]
# Each scenario starts the app on a private Xvfb display with a throwaway home (headless-run.sh), drops files on the window from a second
# program, and checks the files on disk afterwards (<scenario>.check). Sources: xdnd-source.py (GTK, pointer drag with xdotool) and
# xdnd-src (plain XDND through xlib; its log shows every XDND message and selection request).
set -u
failed=0
repo="$(cd "$(dirname "${BASH_SOURCE[0]}")/../../.." && pwd)"
dir="$repo/scripts/linux/ui-scenarios"
export FILES_BIN="${FILES_BIN:-$repo/src/Files.App/bin/Debug/net10.0-desktop}"
base=/tmp/lf-ui
out=/tmp/lf-ui-out
mkdir -p "$base" "$out"

# The helper binary lives in a private directory of its own, not in the shared work directory
export LF_XDND_SRC="$(mktemp -d)/xdnd-src"
gcc -Wall -O1 -o "$LF_XDND_SRC" "$dir/xdnd-src.c" -lX11 || { echo "::error::xdnd-src does not build"; exit 1; }

declare -A about=(
	[s2a]="GTK source, one file"
	[s2b]="GTK source, three files"
	[s2c]="GTK source, names with spaces, accents, % # &"
	[s2d]="GTK source, Ctrl held"
	[s2e]="GTK source, Shift held"
	[s2f]="plain XDND source, one file"
	[s2g]="plain XDND source, three files"
	[s2h]="plain XDND source, names with spaces, accents, % # &"
	[s2i]="plain XDND source asks for a move"
	[s2j]="source that never answers, then a normal drop"
	[s2k]="plain source, drop right after an own drag"
	[s2l]="plain source that keeps the data after the drop"
	[s2m]="GTK source, drop right after an own drag"
	[s3a]="type the name of j200 of 300 grouped files in Details (16 group headers above): it must be in view"
	[s4a]="first start with the settings of LinuxFiles, the earlier name: all taken over, backup untouched"
)
# Scenarios that need another fixture than the foreign-drop one: name=seed script
declare -A seed=([s3a]="$dir/seed-jump.sh" [s4a]="$dir/seed-linuxfiles.sh")
declare -A drives=([s3a]="" [s4a]="")
summary="${GITHUB_STEP_SUMMARY:-/dev/null}"
{ echo "| Scenario | What | Result |"; echo "|---|---|---|"; } >>"$summary"

scenario() { # name
	local name="$1" secs=14
	echo "::group::scenario $name: ${about[$name]}"
	FILES_SANDBOX_DRIVES="${drives[$name]-$dir/drives.txt}" FILES_SANDBOX_SEED="${seed[$name]:-$dir/seed-foreign.sh}" \
		nice -n 19 "$repo/scripts/linux/headless-run.sh" -s "$secs" -o "$base/$name" -a "$dir/$name.actions" || echo "::warning::$name failed to run"
	bash "$dir/$name.check" "$base/$name/home" 2>&1 | tee "$base/$name/check.txt"
	local result=PASS
	grep -q '^FAIL' "$base/$name/check.txt" && { echo "::error::scenario $name (${about[$name]}): file system check failed"; failed=1; result=FAIL; }
	for log in "$base/$name"/xdnd-src*.txt "$base/$name"/xdnd-source.txt; do
		[[ -f "$log" ]] && { echo "--- $(basename "$log")"; cat "$log"; }
	done
	echo "--- app.log (drag and data lines)"
	grep -i -E "uri-list|asynchronously|xdnd|drag|drop" "$base/$name/app.log" 2>/dev/null | cut -c1-300 | head -30
	echo "| $name | ${about[$name]} | $result |" >>"$summary"
	# Unmount the loop drive and keep only what is worth uploading (the home holds lost+found, unreadable for the uploader)
	grep -q " $base/$name/home/" /proc/self/mountinfo && for m in $(awk -v p="$base/$name/home/" 'index($5,p)==1{print $5}' /proc/self/mountinfo); do sudo umount -l "$m"; done
	mkdir -p "$out/$name"
	cp "$base/$name"/*.png "$base/$name"/*.txt "$base/$name"/app.log "$out/$name/" 2>/dev/null
	echo "::endgroup::"
}

# Layouts: Columns (s6a, s6b) and Grid (s6c, s6d), and the second pane in Details (s6e). The trace counts the folder reads.
about+=(
	[s6a]="open a folder in Columns, then switch to Details: every item must be listed"
	[s6b]="open a subfolder in a second column: each folder is read only once"
	[s6c]="make the window smaller and back in Grid: the list keeps its place, its look and the focused file"
	[s6d]="open a second pane from a scrolled Grid: the new pane stays the active one"
	[s6e]="open a second pane from a scrolled Details list: the new pane stays the active one"
)
seed+=([s6a]="$dir/seed-columns.sh" [s6b]="$dir/seed-columns.sh" [s6c]="$dir/seed-grid.sh" [s6d]="$dir/seed-grid.sh" [s6e]="$dir/seed-details.sh")
drives+=([s6a]="" [s6b]="" [s6c]="" [s6d]="" [s6e]="")
export FILES_TRACE=1
for c in a b c d e; do
	if [[ $# -eq 0 || " $* " == *" s6$c "* ]]; then scenario "s6$c"; fi
done

about[s9a]="rotate a picture in a folder: the file is turned"
seed[s9a]="$dir/seed-image.sh"; drives[s9a]=""
if [[ $# -eq 0 || " $* " == *" s9a "* ]]; then scenario s9a; fi

for c in a b c d e f g h i j k l m; do
	if [[ $# -eq 0 || " $* " == *" s2$c "* ]]; then scenario "s2$c"; fi
done
# Listings and the address bar
about+=(
	[s5a]="300 files created one after the other in the open folder: all must be listed"
	[s5b]="the name of a subfolder typed in the address bar opens it"
)
for name in s5a s5b; do
	seed[$name]="$dir/seed-listing.sh"; drives[$name]=""
	if [[ $# -eq 0 || " $* " == *" $name "* ]]; then scenario "$name"; fi
done
# Closing the app while files are copied, and emptying the trash
about+=(
	[s7a]="close the last tab during a copy and keep working: the copy is completed"
	[s7b]="close the window during a copy and stop it: the incomplete folder is named, the app ends and no part of a file is left behind"
	[s7c]="the session ends during a copy: the app ends and nothing is left behind"
	[s8a]="empty the trash with an item that cannot be deleted: the others go, a message names it"
)
seed+=([s7a]="$dir/seed-slow.sh" [s7b]="$dir/seed-slow.sh" [s7c]="$dir/seed-slow.sh" [s8a]="$dir/seed-trash.sh")
for name in s7a s7b s7c s8a; do
	drives[$name]=""
	if [[ $# -eq 0 || " $* " == *" $name "* ]]; then scenario "$name"; fi
done
# A share that stops answering while the app runs
about+=(
	[s10a]="delete a file while a share on another drive hangs: it goes to the trash at once"
	[s10b]="open a share that hangs, then another folder: that folder can be used"
	[s10c]="refresh a share that hangs, then open another folder: that folder can be used"
)
for name in s10a s10b s10c; do
	seed[$name]="$dir/seed-frozen.sh"; drives[$name]=""
	if [[ $# -eq 0 || " $* " == *" $name "* ]]; then scenario "$name"; fi
done
# What the panes and tabs that show a folder say after a file operation
about+=(
	[s11a]="undo a move into the folder that two panes and a tab show: none of them lists the file any more"
	[s11b]="replace a file by a larger one: the status bar of both panes and of the other tab has the new size"
	[s11c]="rotate the selected picture: the status bar of both panes has the new size"
	[s11d]="paste into the second of two panes that show the same folder: it stays the active pane"
)
seed+=([s11a]="$dir/seed-refresh.sh" [s11b]="$dir/seed-refresh.sh" [s11c]="$dir/seed-image.sh" [s11d]="$dir/seed-refresh.sh")
for name in s11a s11b s11c s11d; do
	drives[$name]=""
	if [[ $# -eq 0 || " $* " == *" $name "* ]]; then scenario "$name"; fi
done
if [[ $# -eq 0 || " $* " == *" s3a "* ]]; then scenario s3a; fi
if [[ $# -eq 0 || " $* " == *" s4a "* ]]; then scenario s4a; fi
# The update path with the real alpha17 release; it starts the apps itself, one after the other on the same home.
if [[ $# -eq 0 || " $* " == *" s4b "* ]]; then
	echo "::group::scenario s4b: update from LinuxFiles alpha17 and back"
	mkdir -p "$out/s4b"
	result=PASS
	bash "$dir/update-from-alpha17.sh" "$base/s4b" 2>&1 | tee "$out/s4b/check.txt"
	if [[ "${PIPESTATUS[0]}" != 0 ]] || grep -q '^FAIL' "$out/s4b/check.txt"; then echo "::error::scenario s4b (update from alpha17) failed"; failed=1; result=FAIL; fi
	cp "$base/s4b"/*.png "$base/s4b"/*.log "$out/s4b/" 2>/dev/null
	echo "| s4b | LinuxFiles alpha17, two starts of Creel, a killed first start, alpha17 again | $result |" >>"$summary"
	echo "::endgroup::"
fi
exit "$failed"
