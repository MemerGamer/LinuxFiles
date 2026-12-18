#!/usr/bin/env bash
# Seed for the jump scenario ($1 = sandbox home): 300 files j000.txt..j299.txt in Downloads, in 24 age groups (today, yesterday, a few days,
# weeks, months, then one group per year up to 18 years), so the Details list is long and grouped with many group headers.
set -euo pipefail
home="$1"
mkdir -p "$home/Downloads"
now="$(date +%s)"
ages=(0 1 3 10 40 100)
for y in $(seq 1 18); do ages+=($((365 * y + 30))); done
for i in $(seq 0 299); do
	name="$(printf 'j%03d.txt' "$i")"
	echo "$name" >"$home/Downloads/$name"
	touch -d "@$((now - ages[i * 24 / 300] * 86400))" "$home/Downloads/$name"
done
