#!/usr/bin/env bash
# Starts the GTK drag source (xdnd-source.py) in the background on the private display (headless-run.sh sets DISPLAY) and
# returns when its window exists. Usage: start-xdnd-source.sh LOGFILE X Y LISTFILE
dir="$(dirname "$0")"
log="$1"
shift
GTK_DEBUG=dnd setsid nohup python3 "$dir/xdnd-source.py" "$@" >"$log" 2>&1 &
for _ in $(seq 60); do
	xdotool search --name dragsrc >/dev/null 2>&1 && exit 0
	sleep 0.1
done
echo "xdnd-source: no window" >&2
cat "$log" >&2
exit 0
