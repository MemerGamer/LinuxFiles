#!/usr/bin/env bash
# record-state.sh DIR: writes the files of the sandbox home that exist now to DIR/listing.txt, without touching the share.
find "$1/home/Documents" "$1/home/.local/share/Trash" -type f >"$1/listing.txt" 2>&1
