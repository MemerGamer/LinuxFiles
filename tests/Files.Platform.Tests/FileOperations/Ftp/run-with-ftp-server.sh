#!/bin/bash
# Copyright (c) Files Community
# Licensed under the MIT License.
#
# Runs a command with an FTP server on this computer that is opened through GVfs, for FtpServerTests:
#   run-with-ftp-server.sh dotnet test ...
# Everything is private and temporary: the message bus, the home folder of GVfs, the mount and the server. Needs gvfs-fuse, gvfs-backends,
# libglib2.0-bin (gio), dbus and python3.
set -euo pipefail

here=$(cd "$(dirname "$0")" && pwd)
work=$(mktemp -d "${TMPDIR:-/tmp}/lf-ftp.XXXXXX")
export FILES_TEST_FTP_SERVER_DIR=$work/server
mkdir -p "$FILES_TEST_FTP_SERVER_DIR" "$work/home" "$work/run"
chmod 700 "$work/run"

port=$(python3 -c 'import socket; s = socket.socket(); s.bind(("127.0.0.1", 0)); print(s.getsockname()[1])')
python3 "$here/fake_ftp_server.py" "$FILES_TEST_FTP_SERVER_DIR" "$port" --log "$work/ftp.log" &
server=$!

cleanup() {
  fusermount3 -uz "$work/run/gvfs" 2>/dev/null || fusermount -uz "$work/run/gvfs" 2>/dev/null || true
  kill "$server" 2>/dev/null || true
  [ -z "${KEEP_FTP_LOG:-}" ] || cp "$work/ftp.log" "$KEEP_FTP_LOG" || true
  rm -rf "$work"
}
trap cleanup EXIT

# Only GVfs gets the private folders; the command keeps the environment of the caller
FTP_WORK=$work FILES_TEST_FTP_ADDRESS=ftp://anonymous@127.0.0.1:$port/ dbus-run-session -- bash -euo pipefail -c '
  private=(env -u DISPLAY -u WAYLAND_DISPLAY HOME="$FTP_WORK/home" XDG_RUNTIME_DIR="$FTP_WORK/run"
    XDG_CONFIG_HOME="$FTP_WORK/home" XDG_DATA_HOME="$FTP_WORK/home" XDG_CACHE_HOME="$FTP_WORK/home")
  "${private[@]}" dbus-update-activation-environment HOME XDG_RUNTIME_DIR XDG_CONFIG_HOME XDG_DATA_HOME XDG_CACHE_HOME >/dev/null
  # The first use starts GVfs, which mounts its folder by itself
  "${private[@]}" timeout 30 gio mount "$FILES_TEST_FTP_ADDRESS" </dev/null
  for _ in $(seq 100); do
    for mount in "$FTP_WORK"/run/gvfs/ftp:*; do [ ! -d "$mount" ] || export FILES_TEST_FTP_DIR=$mount; done
    [ -z "${FILES_TEST_FTP_DIR:-}" ] || break
    sleep 0.1
  done
  [ -n "${FILES_TEST_FTP_DIR:-}" ] || { echo "The FTP server could not be mounted." >&2; exit 1; }
  status=0
  "$@" || status=$?
  "${private[@]}" timeout 10 gio mount -u "$FILES_TEST_FTP_ADDRESS" 2>/dev/null || true
  exit "$status"' run "$@"
