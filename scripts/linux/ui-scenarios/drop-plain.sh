#!/usr/bin/env bash
# Runs the plain XDND source (xdnd-src, built by run-all.sh) on the private display: it drops the files listed in LISTFILE at X,Y and
# logs every XDND message and selection request. Usage: drop-plain.sh LOGFILE LISTFILE X Y [xdnd-src options...]
log="$1" list="$2" x="$3" y="$4"
shift 4
mapfile -t paths <"$list"
"${LF_XDND_SRC:?}" "$@" "$x" "$y" "${paths[@]}" >>"$log" 2>&1
echo "xdnd-src exit=$?" >>"$log"
exit 0
