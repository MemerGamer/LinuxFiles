# Sourced by the checks of the scenarios that close the app during a copy ($home is the sandbox home).
out="$(dirname "$home")"
state() { local s; s="$(cat "$out/$1" 2>/dev/null)"; echo "--- $1: $s"; [[ "$s" == "$2" ]] || echo "FAIL: the app is '$s' ($1), expected '$2'"; }
sum() { sha256sum <"$1" 2>/dev/null; }
echo "--- listing"; find "$home/Documents" "$home/Downloads" -printf '%y %s %p\n' | sort -k3
[[ "$(sum "$home/Downloads/slow/big.bin")" == "$(cat "$home/.big.sha256")" ]] || echo "FAIL: the source is gone or changed"
# nothing_left: a stopped copy leaves no part of the file behind, whatever its name
nothing_left() {
	local f; f="$(find "$home/Documents" -type f -size +1k)"
	[[ -z "$f" ]] || echo "FAIL: a part of the copy was left behind: $f"
}
