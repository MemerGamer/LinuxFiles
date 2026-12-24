#!/usr/bin/env bash
# Creates COUNT files in FOLDER one after the other, about 50 per second: create-stream.sh FOLDER COUNT
for i in $(seq 1 "$2"); do echo "$i" >"$1/$(printf 'n%04d.txt' "$i")"; sleep 0.02; done
