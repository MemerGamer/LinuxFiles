#!/usr/bin/env bash
# Seed for the second pane in Details ($1 = sandbox home): the files of seed-grid.sh, in the default layout.
set -euo pipefail
"$(dirname "$0")/seed-grid.sh" "$1"
rm "$1/.local/share/files/layoutpreferences.json"
