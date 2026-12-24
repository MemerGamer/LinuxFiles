# Creel as the system file chooser (xdg-desktop-portal)

Creel can answer the `org.freedesktop.impl.portal.FileChooser` portal interface, so apps that use the file chooser portal (Flatpak apps, Firefox, Chromium, GTK 4 and Qt apps with portals enabled, and others) show a Creel window to open and save files.

**It is off by default.** Packages install the backend, but `xdg-desktop-portal` only uses it when you choose it.

## Turn it on and off

Create or edit `~/.config/xdg-desktop-portal/portals.conf`:

```ini
[preferred]
org.freedesktop.impl.portal.FileChooser=creel
```

Then restart the portal (`systemctl --user restart xdg-desktop-portal`) or log in again. To go back, remove the line (or the file) and restart the portal. Uninstalling the package also removes it; the portal then falls back to the next backend.

The name `linuxfiles` from before the rename still works.

If you already have a `[preferred]` section (for example `default=gnome;gtk`), add the single `FileChooser` line to it. See `man portals.conf`.

What the packages install (none of it changes which chooser is used):

| File | Purpose |
| --- | --- |
| `/usr/share/xdg-desktop-portal/portals/creel.portal` | Declares the backend. It has no `UseIn=`, so no desktop selects it on its own. |
| `/usr/share/dbus-1/services/org.freedesktop.impl.portal.desktop.creel.service` | D-Bus activation: `creel --file-chooser-service`. |

`scripts/linux/install-local.sh` installs the same two files under `~/.local/share`. Whether the portal reads backends from there depends on its version and `XDG_DATA_DIRS`; a system package is the supported way.

## How it works

* **Service** (`creel --file-chooser-service`): a small headless process started by D-Bus activation. It owns `org.freedesktop.impl.portal.desktop.creel` at `/org/freedesktop/portal/desktop`, handles `OpenFile`, `SaveFile` and `SaveFiles`, and exports `org.freedesktop.impl.portal.Request` (`Close`) for every open request. It exits after three idle minutes with no open request. It runs before any UI, font or settings work and does not touch the normal single instance or the `FileManager1` service. Code: `src/Files.Platform.Linux/FileChooser/`.
* **Picker** (`creel --file-chooser-picker`): one child process per request. The request is JSON on its standard input; it answers with exactly one `LINUXFILES-PICKER-RESULT {json}` line on standard output. Before that, it writes `LINUXFILES-PICKER-READY` once its window is there; a picker that says nothing for 90 seconds is ended and the request gets response `2`. It is the normal browsing page (sidebar, path bar, layouts) in one window with one tab, plus a bottom bar with the file name (save), the file type filter, the caller's extra choices, and Cancel and Open/Save buttons.
* **Responses**: exactly one reply per request. `0` the user chose, `1` the user cancelled (Cancel, Escape, window closed), `2` anything else (the portal called `Close`, the caller left the bus, the picker crashed, could not start or showed no window in time, bad arguments, invalid picker output).

## Supported request options

`OpenFile`: `multiple`, `directory`, `filters`, `current_filter`, `choices`, `accept_label`, `modal`, `current_folder`. `SaveFile`: `current_name`, `current_folder`, `current_file`, plus filters and choices. `SaveFiles`: the folder is chosen and the caller's `files` names are appended. The result carries `uris`, `current_filter`, `choices` and (for `OpenFile`) `writable`.

## Safety

* The caller's text (app id, title, labels, file names, filters) is untrusted. It is length-capped, stripped of control and bidirectional override characters, and shown as plain text. Suggested file names become a single name (no separators, `.`, `..`, NUL).
* List sizes, string lengths and message sizes are capped; wrongly typed values are ignored or answered with response `2`, never an unhandled exception.
* **Nothing is launched.** Enter or double-click on a file *chooses* it. The picker process replaces the launcher service with one that refuses to open, run or start anything and cannot open new windows.
* The picker only returns `file://` URIs; it never writes the file. Saving over an existing file asks first.
* The picker works on a throwaway copy of the user's settings (created and deleted by the service, in a private directory under `XDG_RUNTIME_DIR` or the app cache, never `/tmp`), so it cannot change the normal app's settings, tabs or window size.

## Limits

* Flatpak: the sandboxed Creel cannot offer a portal backend usefully (it cannot own host bus names or be activated by the host portal), so the Flatpak package does not ship it. AppImage cannot install system files either.
* Filters match file *names*: globs, and MIME rules through the shared-mime-info glob database. Files are not sniffed. Search results are not filtered.
* `parent_window` is only used as a transient-for hint when it is an `x11:` handle (X11 and XWayland). Wayland handles are ignored, so the window is not attached to its parent there.
* The window is a normal Creel window: the tab bar and tabs, rename, delete and paste are still present for the user. The calling app cannot trigger them.
* `SaveFiles` makes names unique (`name (2).ext`) instead of asking per file.
* `writable` is echoed from the caller's own option; Creel does not mount anything read-only.
* One picker window per request; at most eight requests are open at once.

## Testing

* `tests/Files.Platform.Tests` runs the service on a private `dbus-daemon` with fake picker children: request delivery, filters and choices, cancel, crashes, garbage output, `Close` racing a result (exactly one reply), a vanishing caller, duplicate handles, idle exit.
* `.github/workflows/file-chooser-picker.yml` starts the real picker window on Xvfb with a throwaway home and uploads screenshots of open, multiple, folder and save.
