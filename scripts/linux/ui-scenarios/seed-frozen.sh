#!/usr/bin/env bash
# Seed for the scenarios with a share that stops answering ($1 = sandbox home): Downloads/share is a drive of its own (bindfs), which
# freeze-share.sh stops while the app runs.
set -euo pipefail
home="$1"
real="$(mktemp -d)"
echo "on the share" >"$real/far.txt"
mkdir -p "$home/Downloads/share" "$home/Documents"
bindfs --no-allow-other "$real" "$home/Downloads/share"
echo "a content" >"$home/Documents/a.txt"
echo "b content" >"$home/Documents/b.txt"
