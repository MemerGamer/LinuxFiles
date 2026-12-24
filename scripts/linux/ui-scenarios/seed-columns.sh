#!/usr/bin/env bash
# Seed for the Columns scenarios ($1 = sandbox home): Downloads opens in Columns and holds a folder "A" with two files, next to three other files.
set -euo pipefail
home="$1"
mkdir -p "$home/Downloads/A" "$home/.local/share/files"
for f in A/in1 A/in2 out1 out2 out3; do echo "$f" >"$home/Downloads/$f.txt"; done
printf '[{"FilePath":"%s","Preferences":{"LayoutMode":3,"IsAdaptiveLayoutOverridden":true}}]' "$home/Downloads" >"$home/.local/share/files/layoutpreferences.json"
