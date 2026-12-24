#!/usr/bin/env bash
# Seed for the listing scenarios ($1 = sandbox home): a folder "Homework" (the name starts with "Home") with two files, next to one other file, in Downloads.
set -euo pipefail
home="$1"
mkdir -p "$home/Downloads/Homework"
echo outside >"$home/Downloads/outside.txt"
echo one >"$home/Downloads/Homework/one.txt"
echo two >"$home/Downloads/Homework/two.txt"
