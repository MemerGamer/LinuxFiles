#!/usr/bin/env bash
# Drives the real file chooser through its portal backend interface inside headless-run.sh (set FILES_EXEC to this script).
# It starts `files --file-chooser-service` on the private session bus and calls OpenFile/SaveFile/SaveFiles one after the
# other with gdbus, as xdg-desktop-portal would. Each call returns when the window is closed (the harness sends Escape or
# clicks), and its reply is appended to $FILES_HEADLESS_ROOT/portal-results.txt. Never touches the real session bus or portals.
set -u

bin="${FILES_BIN:?FILES_BIN must point at the build output}"
results="${FILES_HEADLESS_ROOT:?run through headless-run.sh}/portal-results.txt"
: >"$results"
cd "$bin" || exit 1

dotnet Files.dll --file-chooser-service >"$FILES_HEADLESS_ROOT/service.log" 2>&1 &
service_pid=$!
trap 'kill "$service_pid" 2>/dev/null || true' EXIT

dest=org.freedesktop.impl.portal.desktop.linuxfiles
path=/org/freedesktop/portal/desktop
for _ in $(seq 1 60); do
	gdbus introspect --session --dest "$dest" --object-path "$path" >/dev/null 2>&1 && break
	sleep 0.5
done

n=0
call() {
	local method="$1" title="$2" options="$3"
	n=$((n + 1))
	echo "== $method $title" >>"$results"
	gdbus call --session --timeout 900 --dest "$dest" --object-path "$path" \
		--method "org.freedesktop.impl.portal.FileChooser.$method" \
		"/org/freedesktop/portal/desktop/request/test/t$n" "org.example.Demo" "" "$title" "$options" >>"$results" 2>&1
	echo >>"$results"
}

text_filters="'filters': <[('Text files', [(uint32 0, '*.txt'), (uint32 0, '*.md')]), ('All files', [(uint32 0, '*')])]>"
choices="'choices': <[('encoding', 'Encoding', [('utf8', 'UTF-8'), ('latin1', 'Latin-1')], 'utf8'), ('bom', 'Add byte order mark', @a(ss) [], 'false')]>"

call OpenFile "Open a document" "{'accept_label': <'_Attach'>, $text_filters, $choices}"
call OpenFile "Attach several files" "{'multiple': <true>, 'accept_label': <'_Attach'>}"
call OpenFile "Choose a folder" "{'directory': <true>, 'accept_label': <'Select'>}"
call SaveFile "Save as" "{'current_name': <'report.txt'>, $text_filters, $choices}"
call SaveFiles "Save these files" "{'files': <[b\"a.txt\", b\"b.txt\"]>}"
call OpenFile "Cancel with Escape" "{}"
call SaveFile "Overwrite prompt" "{'current_name': <'readme.txt'>, 'current_folder': <b\"$HOME/Documents\">}"
