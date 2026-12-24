#!/usr/bin/env bash
# freeze-share.sh stop|go: every access to the share of seed-frozen.sh waits from now on, as with a server that is gone, or goes on again.
set -u
signal=STOP; [[ "$1" == go ]] && signal=CONT
pkill "-$signal" -f '^bindfs .*/Downloads/share$'
echo "share: $1 ($?)"
