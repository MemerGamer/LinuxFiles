#!/usr/bin/env bash
# Seed for the Grid scenarios ($1 = sandbox home): Downloads opens in Grid and holds 400 text files g000.txt..g399.txt.
set -euo pipefail
home="$1"
mkdir -p "$home/Downloads" "$home/.local/share/files"
for i in $(seq -f '%03g' 0 399); do echo "$i" >"$home/Downloads/g$i.txt"; done
printf '[{"FilePath":"%s","Preferences":{"LayoutMode":4,"IsAdaptiveLayoutOverridden":true}}]' "$home/Downloads" >"$home/.local/share/files/layoutpreferences.json"
