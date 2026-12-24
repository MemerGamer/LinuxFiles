# LinuxFiles is called Creel now

From 0.1.0-alpha18 on the app is called **Creel**. It is the same app by the same people, and still an unofficial Linux port of [Files](https://github.com/files-community/Files). The icon has not changed.

## What you have to do

1. Quit LinuxFiles before the first start of Creel. A LinuxFiles window that stays open keeps saving to the old folders, and Creel does not look there again.
2. Install Creel:
   - **Arch (AUR):** `yay -S creel-bin` and agree to remove `linuxfiles-bin`. A normal update also gets you there: the last `linuxfiles-bin` is empty and depends on `creel-bin`.
   - **Flatpak:** install the new bundle and start Creel once, then run `flatpak uninstall io.github.memergamer.LinuxFiles`. Do not add `--delete-data` before that first start.
   - **NixOS:** the options are `programs.creel` now. `programs.linuxfiles` still works and prints a warning.
   - **Local install from the tarball:** run `install-local.sh` again. It replaces LinuxFiles in the same prefix. If you installed the root helper by hand, also remove the old one: `sudo rm -r /usr/lib/linuxfiles /usr/share/polkit-1/actions/io.github.memergamer.LinuxFiles.root-actions.policy`.
   - **AppImage, tarball:** use the new download.

## What Creel takes over

| What | How |
|---|---|
| Settings, layouts, tags, pinned folders, open tabs, history | Copied from the old folders at the first start. |
| Saved FTP and GitHub passwords | They stay where they are in your keyring. Creel reads the same entries. |
| Being the default file manager | Creel puts itself in front of LinuxFiles in your `mimeapps.list` files. |
| Pinned launchers | Packages install a hidden desktop entry under the old name that starts Creel. |
| The `files` command | Still works and starts Creel. The new command is `creel`. |
| `linuxfiles` in `portals.conf` (file chooser) | Still works after you log out and in once. The new name is `creel`. |

| Old folder | New folder |
|---|---|
| `~/.config/files` | `~/.config/creel` |
| `~/.local/share/files` and `~/.local/share/Files` | `~/.local/share/creel` |
| `~/.local/state/files` | `~/.local/state/creel` |
| `~/Library/Application Support/Files` (macOS) | `~/Library/Application Support/Creel` |

The old folders are never changed or deleted. They are your backup, and LinuxFiles still works with them. Delete them when you no longer need them.

- If both folders exist, files that Creel already has are kept and only missing ones are added.
- If the copy is interrupted or fails, for example because the disk is full, Creel keeps using the old folder and tries again at the next start.
- The file `.creel-migrated` marks a folder as done. To copy again, quit Creel, move the new folder away and start Creel.
- The cache and log files are not copied. Thumbnails of the desktop are shared and not affected.

## Limits

- Settings files that are symbolic links (dotfile managers) are copied as normal files. Link the new paths yourself. A linked folder stays a link to the same place, so Creel and LinuxFiles share what is in it.
- macOS treats Creel as a new app: grant Full Disk Access again if you use it.
- Bookmarks to the old nightly downloads (`LinuxFiles-nightly-*`) stop working. The files are called `Creel-nightly-*` now.
