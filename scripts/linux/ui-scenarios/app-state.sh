#!/usr/bin/env bash
# Writes whether the app is still running to FILE: app-state.sh FILE
pgrep -f '^dotnet Files\.dll' >/dev/null && echo running >"$1" || echo ended >"$1"
