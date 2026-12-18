#!/usr/bin/env bash
# Seed: the second drive and the fixture files of the drag scenarios (seed-drive2.sh), plus the files that another program offers
# (in Music) and the lists of them (.offer-*: one absolute path per line) that the drag sources read.
set -euo pipefail
home="$1"
"$(dirname "$0")/seed-drive2.sh" "$home"
m="$home/Music"
for n in 1 2 3; do echo "ext$n content" >"$m/ext$n.txt"; done
echo "accent1 content" >"$m/Árvíztűrő tükörfúrógép 100% #1 & co.txt"
echo "accent2 content" >"$m/naïve café (Zoë).txt"
printf '%s\n' "$m/ext1.txt" >"$home/.offer-one"
printf '%s\n' "$m/ext2.txt" >"$home/.offer-two"
printf '%s\n' "$m/ext1.txt" "$m/ext2.txt" "$m/ext3.txt" >"$home/.offer-three"
printf '%s\n' "$m/Árvíztűrő tükörfúrógép 100% #1 & co.txt" "$m/naïve café (Zoë).txt" >"$home/.offer-names"
