#!/usr/bin/env bash
# Seed for the scenarios about a list that is out of date ($1 = sandbox home): in Downloads, "from" holds moved.txt, "new" holds report.txt (2000 bytes),
# "to" holds a.txt, report.txt (20 bytes) and z.txt.
set -euo pipefail
home="$1"
mkdir -p "$home/Downloads/from" "$home/Downloads/to" "$home/Downloads/new"
echo "moved content" >"$home/Downloads/from/moved.txt"
echo "a content" >"$home/Downloads/to/a.txt"
echo "z content" >"$home/Downloads/to/z.txt"
head -c 20 /dev/zero | tr '\0' o >"$home/Downloads/to/report.txt"
head -c 2000 /dev/zero | tr '\0' n >"$home/Downloads/new/report.txt"
