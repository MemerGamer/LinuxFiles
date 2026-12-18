#!/usr/bin/env bash
# Seed for headless-run.sh ($1 = sandbox home): mounts a fresh ext4 loop image on $home/mnt/disk2 (a real second drive).
# Needs passwordless sudo (GitHub runner). Files for the scenario are created by seed-files.sh afterwards.
set -euo pipefail
home="$1"
img="$(mktemp -d)/disk2.img"
mkdir -p "$(dirname "$img")"
truncate -s 64M "$img"
mkfs.ext4 -q -F "$img"
sudo mount -o loop,nosuid,nodev "$img" "$home/mnt/disk2"
sudo chown "$(id -u):$(id -g)" "$home/mnt/disk2"
mkdir -p "$home/mnt/disk2/dest"
echo "$img" >"$home/.loop-image"
# the scenario's own fixture files
mkdir -p "$home/Downloads/folderA" "$home/Downloads/folderB"
for p in f g m; do for n in 1 2 3; do echo "$p$n content" >"$home/Downloads/$p$n.txt"; done; done
echo inner >"$home/Downloads/folderA/inner.txt"
