#!/usr/bin/env bash
# Seed for emptying the trash ($1 = sandbox home): a file that can be deleted, and a folder whose content cannot (no write permission).
set -euo pipefail
trash="$1/.local/share/Trash"
mkdir -p "$trash/files/locked-folder" "$trash/info"
echo inside >"$trash/files/locked-folder/inside.txt"
echo free >"$trash/files/free.txt"
for name in locked-folder free.txt; do
	printf '[Trash Info]\nPath=%s\nDeletionDate=2026-01-02T03:04:05\n' "$1/Documents/$name" >"$trash/info/$name.trashinfo"
done
chmod 555 "$trash/files/locked-folder"
