#!/usr/bin/env bash
# Drags the window smaller and back to its size in small steps, like a hand on the window border. Usage: resize-cycle.sh (uses $DISPLAY)
set -eu
win="$(xdotool search --class '(Files|Creel)' | tail -1)"
eval "$(xdotool getwindowgeometry --shell "$win")"
for i in $(seq 1 40) $(seq 39 -1 0); do
	xdotool windowsize "$win" $((WIDTH - 12 * i)) $((HEIGHT - 5 * i))
	sleep 0.02
done
