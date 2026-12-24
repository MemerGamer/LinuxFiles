# Sourced by the checks of the s11* scenarios: compares a part of two screenshots of the scenario ($out).
# same A B WHAT LEFT TOP WIDTH HEIGHT: the part must be the same in both; differs: it must not be.
same() { local r; r="$(python3 -I "$dir/same-picture.py" "$out/$1.png" "$out/$2.png" "${@:4}")"; echo "--- $3: $1 and $2: $r"; [[ "$r" == same ]] || echo "FAIL: $3 is out of date ($1.png, compare with $2.png)"; }
differs() { local r; r="$(python3 -I "$dir/same-picture.py" "$out/$1.png" "$out/$2.png" "${@:4}")"; echo "--- $3: $1 and $2: $r"; [[ "$r" == different* ]] || echo "FAIL: $3 did not change, so this scenario shows nothing ($1.png, $2.png)"; }
# The item count and size in the status bar of the first and of the second pane, and the names in the 4th row
first=(262 762 240 28); second=(764 762 240 28)
row_first=(310 300 120 26); row_second=(812 300 120 26)
