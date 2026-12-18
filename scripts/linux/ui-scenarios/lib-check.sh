# Sourced by the <scenario>.check files of the foreign drop scenarios ($home is the sandbox home). Prints the file system state and a line
# "FAIL: ..." for each wrong result. Files that another program offers live in Music; they are dropped into Downloads/folderB.
d="$home/Downloads"; m="$home/Music"; n="$home/mnt/disk2"; docs="$home/Documents"; b="$d/folderB"
echo "--- listing"
(cd "$home" && find Downloads Documents Music mnt/disk2 \( -name lost+found -prune \) -o -printf '%y %p\n' | sort)

ok() { [[ -e "$1" || -L "$1" ]] || echo "FAIL: missing $1"; }
no() { [[ -e "$1" || -L "$1" ]] && echo "FAIL: should not exist $1"; }
# dropped NAME CONTENT: the file arrived in folderB with the content of its source, and the source is still where it was
dropped() {
	if [[ -f "$b/$1" ]]; then
		[[ "$(cat "$b/$1")" == "$2" ]] || echo "FAIL: content of $b/$1"
	else
		echo "FAIL: $1 was not dropped into folderB"
	fi
	[[ -f "$m/$1" && "$(cat "$m/$1")" == "$2" ]] || echo "FAIL: the source $m/$1 is gone or changed"
}
# only COUNT regular files in folderB
only_in_b() { local c; c="$(find "$b" -type f | wc -l)"; [[ "$c" == "$1" ]] || echo "FAIL: folderB holds $c files, expected $1"; }
# no file of the window drags may be lost: every fixture file exists somewhere, with its content
no_loss() {
	local f p found
	for f in f1 f2 f3 g1 g2 g3 m1 m2 m3; do
		found=0
		for p in "$d/folderA/$f.txt" "$docs/$f.txt" "$n/$f.txt" "$d/$f.txt" "$b/$f.txt"; do
			if [[ -e "$p" ]]; then found=1; [[ "$(cat "$p")" == "$f content" ]] || echo "FAIL: content of $p"; fi
		done
		[[ $found = 1 ]] || echo "FAIL: lost $f.txt"
	done
	for f in ext1 ext2 ext3; do [[ "$(cat "$m/$f.txt" 2>/dev/null)" == "$f content" ]] || echo "FAIL: lost or changed $m/$f.txt"; done
}
