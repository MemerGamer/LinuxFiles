#!/usr/bin/env bash
# Seed for the scenarios that close the app during a copy ($1 = sandbox home): Downloads/slow holds one 45 MB file on a drive that reads
# 3 MB per second (bindfs), so copying it takes about 15 seconds.
set -euo pipefail
home="$1"
real="$(mktemp -d)"
head -c 45000000 /dev/urandom >"$real/big.bin"
sha256sum <"$real/big.bin" >"$home/.big.sha256"
mkdir -p "$home/Downloads/slow"
bindfs --no-allow-other --read-rate=3M "$real" "$home/Downloads/slow"
