# Changelog

Creel is an independent Linux-only fork of [Files](https://github.com/files-community/Files) by the Files Community. It was called LinuxFiles up to 0.1.0-alpha17. This changelog covers the fork only; older entries describe the policy and limitations at their release dates.

## Unreleased

## 0.1.0-alpha18

Eighteenth public alpha. It fixes several ways to lose or damage files, and it is the first one called Creel. Expect rough edges and keep backups. [Report issues](https://github.com/MemerGamer/Creel/issues).

### Your files are safer

We went through copy, move, rename, paste, extract, undo and the trash and looked for ways to lose or damage files. The bugs below are in alpha17 and earlier versions, so please update.

- **Moving to USB sticks and network shares:** the original is deleted only after the drive has really stored the new file, so unplugging a stick right after a move no longer loses files ([#351](https://github.com/MemerGamer/Creel/pull/351)).
- **Moving a folder onto itself through a network share** with "Replace" deleted the only copy. It now stays where it is ([#351](https://github.com/MemerGamer/Creel/pull/351)).
- **The window no longer freezes when a drive or network share does not answer.** You can delete files elsewhere and go to another folder ([#353](https://github.com/MemerGamer/Creel/pull/353)).
- **When a copy or move fails, Creel says why:** the drive is full, read-only or gone, or the file is too large for it ([#352](https://github.com/MemerGamer/Creel/pull/352), [#357](https://github.com/MemerGamer/Creel/pull/357)).
- **When you stop a copy of a folder, Creel names the folder that is incomplete** ([#352](https://github.com/MemerGamer/Creel/pull/352)).
- **A move that worked only in part** was shown as done. It is now shown as failed ([#355](https://github.com/MemerGamer/Creel/pull/355)).
- **Undo after "Replace"** undid the operation before it. Creel now says that a replace cannot be undone and changes nothing ([#357](https://github.com/MemerGamer/Creel/pull/357)).
- **Undo of a copy, a new file or a new link** deleted files for good. They now go to the trash, or Creel asks ([#349](https://github.com/MemerGamer/Creel/pull/349)).
- **Undo and redo after something failed** could act on an unrelated file with the same name and even put it into the trash. They now only touch what they changed themselves. When a folder was moved to another drive only in part, undo brings that part back ([#359](https://github.com/MemerGamer/Creel/pull/359)).
- **Deleting a folder stops at other drives:** if a drive is mounted inside it, nothing on that drive is deleted ([#355](https://github.com/MemerGamer/Creel/pull/355), [#356](https://github.com/MemerGamer/Creel/pull/356)).
- **Extracting with "Replace"** could remove the old file without putting the new one in its place. It is now replaced in one step ([#347](https://github.com/MemerGamer/Creel/pull/347)).
- **"Replace" could overwrite a file that the same copy had just written**, for example two files with the same name from different folders. Both are kept ([#347](https://github.com/MemerGamer/Creel/pull/347), [#351](https://github.com/MemerGamer/Creel/pull/351)).
- **A copy could look complete when it was not**, for example when a network share failed halfway. It is now shown as failed, and a move keeps the original ([#347](https://github.com/MemerGamer/Creel/pull/347)).
- **Closing the app during a copy, move, extraction or delete** cut it off. Creel now asks whether to keep working or to stop ([#349](https://github.com/MemerGamer/Creel/pull/349), [#352](https://github.com/MemerGamer/Creel/pull/352)).
- **"Never ask to confirm"** deleted files for good when the trash could not be used. Creel now asks first ([#348](https://github.com/MemerGamer/Creel/pull/348)).
- **Emptying the trash:** items that could not be deleted disappeared from the list. They stay, and a message names them ([#348](https://github.com/MemerGamer/Creel/pull/348), [#349](https://github.com/MemerGamer/Creel/pull/349)).
- **Restoring from the trash:** when an item cannot be restored, a message names it and says why ([#357](https://github.com/MemerGamer/Creel/pull/357)).
- **Moving a link to the trash** could replace it with a copy of the file it points to. Links stay links ([#348](https://github.com/MemerGamer/Creel/pull/348)).
- **Folders that the trash cannot take**, such as a nested Btrfs subvolume: Creel says why and offers to delete them permanently. Keeping them is the default ([#349](https://github.com/MemerGamer/Creel/pull/349)).
- **Cut files stay on the clipboard** when pasting is cancelled or fails, so you can paste them again ([#357](https://github.com/MemerGamer/Creel/pull/357)).
- **Names with a backslash** were pasted or moved to a wrong place, and changing only the letter case of a name could leave the file under a hidden name ([#347](https://github.com/MemerGamer/Creel/pull/347)).
- **Moving files to another drive** keeps tags, comments, access lists and the group when that drive can store them ([#347](https://github.com/MemerGamer/Creel/pull/347)).
- **Rotating a picture** never damages the original, and pictures with impossible sizes are refused ([#350](https://github.com/MemerGamer/Creel/pull/350), [#354](https://github.com/MemerGamer/Creel/pull/354)).
- **The open folder shows the right files and sizes:** after undoing a move or a copy it could still list the file, and after "Replace" or a rotation the status bar kept the old size ([#358](https://github.com/MemerGamer/Creel/pull/358)).
- **Smaller fixes:** cancelled deletes and restores can be undone, a full disk no longer fills the trash with empty information files, long names can be moved to the trash, and disk images with empty parts no longer grow when they are copied ([#347](https://github.com/MemerGamer/Creel/pull/347), [#348](https://github.com/MemerGamer/Creel/pull/348)).

### Highlights

- **LinuxFiles is called Creel now** ([#344](https://github.com/MemerGamer/Creel/pull/344), [#244](https://github.com/MemerGamer/Creel/issues/244)). The new app id is `io.github.memergamer.Creel` and the new command is `creel`; `files` still works. Settings, tags, pinned folders and tabs are copied at the first start, saved passwords stay in your keyring, and the default file manager stays the same. The old folders are kept as a backup. **Quit LinuxFiles before you start Creel for the first time.** See [what the new name changes for you](https://github.com/MemerGamer/Creel/blob/main/docs/linux-port/rename-to-creel.md).
- **File chooser for other apps** ([#334](https://github.com/MemerGamer/Creel/pull/334)): Creel can show the open and save windows of apps that use the desktop portal. It is **off by default**; see [how to turn it on](https://github.com/MemerGamer/Creel/blob/main/docs/linux-port/file-chooser-portal.md).

### Fixes

- "Rotate left" and "Rotate right" work for JPEG, PNG, TIFF and BMP, without loss of quality. They did nothing before. The original is replaced only when the turned image is complete ([#350](https://github.com/MemerGamer/Creel/pull/350)).
- Copying to SMB shares, and to and from FTP servers, works when they were opened through the desktop (GVfs). It always failed before ([#351](https://github.com/MemerGamer/Creel/pull/351)).
- Extracting works in a linked folder, for example when Downloads is a link to another drive ([#355](https://github.com/MemerGamer/Creel/pull/355)).
- Folders whose names differ only in letter case, such as `photos` and `Photos`, are no longer mixed up in the Columns layout, tab names and the Details pane ([#350](https://github.com/MemerGamer/Creel/pull/350)).
- A second pane opened with the keyboard is the active one. Before, typing, pasting and deleting still went to the first pane when a file was selected there ([#346](https://github.com/MemerGamer/Creel/pull/346)).
- Items no longer go missing from an open folder after many changes at once ([#345](https://github.com/MemerGamer/Creel/pull/345)).
- The Grid layout keeps its place and no longer stutters when you resize the window. Columns reads each folder once instead of twice, and icons, tags and file details load without holding up the window ([#346](https://github.com/MemerGamer/Creel/pull/346)).
- The address bar opens a subfolder by its name and accepts a path in quotes. A folder whose name starts with "Home" or "Settings" opens as a folder ([#345](https://github.com/MemerGamer/Creel/pull/345)).
- X11: a file dragged in from another program onto the window is accepted again ([#342](https://github.com/MemerGamer/Creel/pull/342)).
- X11: a drag inside the window uses its own files, and Ctrl and Shift choose copy or move ([#341](https://github.com/MemerGamer/Creel/pull/341)).
- Fixes from upstream Files up to 23 December ([#343](https://github.com/MemerGamer/Creel/pull/343), [#345](https://github.com/MemerGamer/Creel/pull/345)): a cancelled clone of a repository no longer leaves a partial folder, two tags can no longer have the same name when one ends with a space, changing only the case of a file extension shows no warning, "Extract to" shows the full folder name when file extensions are hidden, and the Details pane shows more Git repositories.

### Known limitations

- The file fixes ran in automated tests with real FAT, exFAT, NTFS, SMB, NFS, SFTP and FTP drives. Few of them were tried by hand, and no stick was physically pulled out.
- A plain copy is written in the background, as with other file managers: eject a USB stick before you unplug it.
- A replace, a permanent delete and an extraction cannot be undone.
- After undoing a move to another drive that was done only in part, an empty folder stays on that drive.
- Animated PNG, compressed BMP and very large pictures are not rotated.
- The new messages are in English until they are translated.
- The Nix flake pins alpha17 until its update for this release is merged. The limits listed under alpha15 to alpha17 still apply.

See the [full release notes](docs/linux-port/release-notes/0.1.0-alpha18.md).

## 0.1.0-alpha17 - 2026-12-17

Seventeenth public alpha, with previous versions of files, an optional file name index and a safer default when you drag files to another drive. Expect rough edges and keep backups. [Report issues](https://github.com/MemerGamer/LinuxFiles/issues).

### Highlights

- **Previous versions** ([#331](https://github.com/MemerGamer/LinuxFiles/pull/331)): Properties shows older versions of a file or folder when the storage keeps snapshots (ZFS, snapper, NetApp, Synology, QNAP). You can open, copy or restore one. Restore keeps both versions unless you choose to replace.
- **Optional file name index** ([#332](https://github.com/MemerGamer/LinuxFiles/pull/332), [#333](https://github.com/MemerGamer/LinuxFiles/pull/333), [#335](https://github.com/MemerGamer/LinuxFiles/pull/335)): name searches in folders you pick can use an index instead of reading the disk. It is **off by default**; turn it on under **Settings > Advanced**. On a generated tree of 1 million names held in memory, a search without matches takes 0.3 s instead of 3.2 s. The index then uses about 110 MiB of memory and 50 MiB on disk.

### Changed

- **Dragging files to another drive now copies them** ([#337](https://github.com/MemerGamer/LinuxFiles/pull/337)), as on Windows. Until now they were moved. Within a drive a drag still moves. Hold Ctrl to copy or Shift to move.

### Fixes

- Names that differ only in upper and lower case are treated as different items ([#337](https://github.com/MemerGamer/LinuxFiles/pull/337)): a folder `data` can be dropped into `Data`, and the path bar opens `/data` while `/Data` is open.
- Fixes from upstream Files up to 16 December ([#336](https://github.com/MemerGamer/LinuxFiles/pull/336)): a freeze after opening a very large folder, a memory leak while a folder is open, renaming from Properties changing a hidden extension, the wrong active column after switching tabs, and path suggestions inside archives with brackets in their name.
- Pasting or restoring many items selects them in one step ([#336](https://github.com/MemerGamer/LinuxFiles/pull/336)).
- If a settings file is damaged, LinuxFiles still starts with defaults but now keeps a copy of the file as `<file>.damaged` ([#336](https://github.com/MemerGamer/LinuxFiles/pull/336)).
- FTP passwords that older versions saved in settings, tabs, tags or pinned items are removed at the first start ([#325](https://github.com/MemerGamer/LinuxFiles/pull/325)).
- File names in zip archives with an old encoding are readable while browsing, not only after extracting ([#325](https://github.com/MemerGamer/LinuxFiles/pull/325)).
- A wrong password on an archive with the old zip encryption is reported as a wrong password ([#326](https://github.com/MemerGamer/LinuxFiles/pull/326)).
- Updated NuGet packages ([#327](https://github.com/MemerGamer/LinuxFiles/pull/327)).

### Known limitations

- The new features, the drag change and the upstream fixes were checked by automated tests and CI builds, not yet by hand in a running app. Screenshots from CI were checked for Previous versions.
- Previous versions does not read shadow copies of Windows shares. Snapper's snapshot folder is often readable only by root, and then nothing is shown.
- The file name index does not cover file contents, network mounts you did not pick, or hidden files it was not told to include; those searches read the disk as before.
- The Nix flake pins alpha17. The limits listed under alpha15 and alpha16 still apply.

See the [full release notes](docs/linux-port/release-notes/0.1.0-alpha17.md).

## 0.1.0-alpha16 - 2026-12-12

Sixteenth public alpha, a bug-fix release for alpha15 ([#322](https://github.com/MemerGamer/LinuxFiles/pull/322)). Expect rough edges and keep backups. [Report issues](https://github.com/MemerGamer/LinuxFiles/issues).

### Fixes

- **Phones and network shares no longer act on the system drive.** Renaming a phone or a network share in its Properties window could change the label of your system partition instead (new in alpha15; files were not touched). Eject on one tried to unmount the system drive, and Format could open the disk utility on it. These commands now only act on the drive you picked, and Eject disconnects the phone.
- **FTP addresses on the command line open as FTP.** They were treated as local paths, so `files ftp://user:password@host` failed and could save the password in the session file. The password is now kept in memory for the session only.
- **Calculate folder sizes** no longer raises an error when you leave the folder while it runs.
- Zip name detection rejects a crafted Zip64 offset that could wrap around its bounds check.

### Known limitations

- The fixes are covered by automated tests and code review, not yet tested by hand in a running app. The alpha15 limitations below still apply.
- The Nix flake pins alpha16.

See the [full release notes](docs/linux-port/release-notes/0.1.0-alpha16.md).

## 0.1.0-alpha15 - 2026-12-12

Fifteenth public alpha, restoring fast bulk selection on official Uno, closing major Linux gaps in trash restore, D-Bus Properties, media metadata, drive renaming and zip encoding detection, and bringing over the rest of upstream cherry-pick pass 9. Expect rough edges and keep backups. [Report issues](https://github.com/MemerGamer/LinuxFiles/issues).

### Highlights

- Fast bulk selection on 10,000 items: **Select all**, **Invert selection** and **Clear selection** now replace `SelectedItems` in a single collection-change notification limited to realized containers ([#313](https://github.com/MemerGamer/LinuxFiles/pull/313)). On GitHub CI Xvfb benchmarks (10,003 items, Details view, warm medians), select-all drops from 158.6 ms to 25.3 ms, invert selection from 146.0 ms to 27.7 ms, and clear selection from 131.1 ms to 48.7 ms.
- Trash restore to any folder, D-Bus Properties and direct renamed transfers ([#317](https://github.com/MemerGamer/LinuxFiles/pull/317)): items can now be dragged, cut or restored out of the trash to any destination folder (removing `.trashinfo` only after the destination write completes, with undo putting them back into the trash; file-over-file replacements stage a temp file first, while folder conflicts keep both sides). `org.freedesktop.FileManager1.ShowItemProperties` opens Properties windows (up to five existing absolute paths per call), and copies/moves to another name pass the destination name directly instead of staging under the source name.
- Image dimensions, media duration, drive renaming and zip encoding detection ([#319](https://github.com/MemerGamer/LinuxFiles/pull/319)): image dimensions (via SkiaSharp headers with EXIF orientation) and audio/video duration and dimensions (via `ffprobe` inside a Bubblewrap sandbox) appear in Cards view (Medium and larger) and the Info pane Details tab. Drives can be renamed from Properties via UDisks2 (when writable, non-optical and unlocked, prompting with polkit if needed). Non-UTF-8 filename encodings in old zip archives are detected on extraction (browsing inside a zip still shows raw names).
- Upstream cherry-picks (pass 9, part 2) and FTP credential safety ([#316](https://github.com/MemerGamer/LinuxFiles/pull/316)): eleven fixes from upstream Files plus revisited checks, adding the **Calculate folder sizes** action, Omnibar focus and chevron-menu keyboard fixes, Info pane selection in Columns layout, delayed column collapse for parent-column double-clicks, sorting by the first shown tag, a narrow drive-root breadcrumb crash fix, and RTL chevron mirroring. Passwords typed in FTP addresses are stripped before saving to history, tab titles or session restore — **old saved entries are not cleaned automatically, so clear your history if you typed an FTP password in an earlier release**.
- Security and maintenance ([#314](https://github.com/MemerGamer/LinuxFiles/pull/314), [#315](https://github.com/MemerGamer/LinuxFiles/pull/315), [#318](https://github.com/MemerGamer/LinuxFiles/pull/318), [#312](https://github.com/MemerGamer/LinuxFiles/pull/312)): bumped .NET 10.0.x NuGet pins to `10.0.16` and `global.json` SDK to `10.0.116` for CVE-2026-128145 (alpha14's CI packages were already built with runtime `10.0.16`); added the headless CI resize benchmark and official-Uno resize investigation; enabled Linux build and platform tests on pull requests; and updated `flake.nix` to alpha14 with `noextract` fixed in fallback `.SRCINFO` generation.

### Known limitations

- The new trash restore-to-folder, D-Bus `ShowItemProperties`, drive-rename, media metadata, zip encoding detection and pass 9 part 2 UI flows were verified by automated tests and CI builds, not yet tested by hand in a running app.
- X11/XWayland was not tested by hand for this release. On X11, drops from other apps arrive as copies only, and drags out use LinuxFiles' own drag source.
- Text uses Uno's default grayscale antialiasing and ignores desktop font settings; the fork's LCD text and `UNO_SKIA_TEXT_*` settings are gone.
- Audio/video duration and dimensions require `ffprobe` and `bwrap` (Bubblewrap); audio and video previews depend on `mpv`; HTML previews depend on WebKitGTK 4.1 and a working Bubblewrap sandbox.
- The Nix flake pins alpha15.
- AT-SPI accessibility and Mica/Acrylic are unavailable. Plain Nix installs, AppImage and Flatpak keep root actions disabled.

See the [full release notes](docs/linux-port/release-notes/0.1.0-alpha15.md).

## 0.1.0-alpha14 - 2026-12-11

Fourteenth public alpha, focused on faster Linux file copies, removing the retired Uno-fork build plumbing, and more upstream stability fixes. Expect rough edges and keep backups. [Report issues](https://github.com/MemerGamer/LinuxFiles/issues).

### Highlights

- Faster Linux file copies: plain copies no longer call `fsync` on every published file, matching `cp` and `gio` while keeping atomic temp-file + rename publishing ([#310](https://github.com/MemerGamer/LinuxFiles/pull/310)). On GitHub CI ext4 benchmarks (median of 3 runs), copying 2,000 small files drops from 0.396 s to 0.069 s and copying a 1 GiB file drops from 2.927 s to 0.338 s. Cross-device moves still sync each file before deleting the source.
- Cherry-picked fixes from upstream Files (pass 9): ten fixes ([#309](https://github.com/MemerGamer/LinuxFiles/pull/309)), including showing items added while a folder is still loading (held from pass 8), keeping **Ctrl+Tab** from inserting a tab character when renaming an item in Column, Details or Grid views, handing archives to the chosen app on **Open with**, showing the selected folder's own item count in the Info pane, displaying and sorting tags in the user's tag-list order, sharper `.jpe`/`.dib`/`.wdp` image previews, icons for pinned network computers in the sidebar, and executing non-open hotkeys inline.
- Packaging and build cleanup: removed the retired Uno-fork download scripts and cache steps from the Linux package workflow ([#306](https://github.com/MemerGamer/LinuxFiles/pull/306)) and the repository ([#308](https://github.com/MemerGamer/LinuxFiles/pull/308)), and updated the source AUR recipe to restore official Uno packages directly. The Nix flake was updated to the alpha13 tarballs ([#307](https://github.com/MemerGamer/LinuxFiles/pull/307)).

### Known limitations

- X11/XWayland was not tested by hand for this release. On X11, drops from other apps arrive as copies only, and drags out use LinuxFiles' own drag source.
- Text uses Uno's default grayscale antialiasing and ignores desktop font settings; the fork's LCD text and `UNO_SKIA_TEXT_*` settings are gone. Select all in very large folders is slower than on the fork.
- Audio and video previews depend on mpv. HTML previews depend on WebKitGTK 4.1 and a working sandbox. The Nix flake pins alpha14.
- AT-SPI accessibility and Mica/Acrylic are unavailable. Plain Nix installs, AppImage and Flatpak keep root actions disabled.

See the [full release notes](docs/linux-port/release-notes/0.1.0-alpha14.md).

## 0.1.0-alpha13 - 2026-12-10

Thirteenth public alpha, focused on the move to official Uno Platform with its native Wayland host, a flash-free and faster startup, a select-all fix and faster very large folders. Expect rough edges and keep backups. [Report issues](https://github.com/MemerGamer/LinuxFiles/issues).

### Highlights

- Built on the official Uno Platform 7.2.0-dev.4 packages from nuget.org with Uno's native Wayland host, replacing the MemerGamer/uno fork. Wayland was tested by hand (browsing, file operations, previews, clipboard, drag and drop both ways). X11/XWayland was not tested by hand; it is still built and runs headless in CI.
- No white or grey flash at startup: the window maps with the themed shell already painted. On GitHub CI startup benchmarks, first window paint drops from 1.42 s to 0.13 s and Home becomes visible at 0.89 s instead of 1.44 s; taking three more blockers off the UI thread then brings Home to 0.79 s (from 0.87 s) and a new tab to 48 ms (from 110 ms).
- Select all, the Details header checkbox and Invert selection work again on Linux after the Uno switch; selecting 10,003 items takes about 130 ms on CI.
- Very large folders: on GitHub CI benchmarks, reading a 100,000-item folder takes 832 ms instead of 1431 ms (−42%) and its warm listing settles in 1.51 s instead of 2.27 s, by building items without change notifications and with one time zone lookup per date.
- Cherry-picked fixes from upstream Files (pass 8): twelve fixes, including crash fixes for opening a network location from Home, Properties from the sidebar without an active pane, unknown Omnibar paths and creating a Git branch too early; sorting keeps the whole selection; Columns keeps its open column after a rename and its selection across tabs; nameless tags no longer break tag search; and PowerShell-prefixed paths open.

### Known limitations

- X11/XWayland was not tested by hand. On X11, drops from other apps arrive as copies only, and drags out use LinuxFiles' own drag source.
- Text uses Uno's default grayscale antialiasing and ignores desktop font settings; the fork's LCD text and `UNO_SKIA_TEXT_*` settings are gone. Select all in very large folders is slower than on the fork.
- Audio and video previews depend on mpv. HTML previews depend on WebKitGTK 4.1 and a working sandbox. The Nix flake pins alpha13.
- AT-SPI accessibility and Mica/Acrylic are unavailable. Plain Nix installs, AppImage and Flatpak keep root actions disabled.

See the [full release notes](docs/linux-port/release-notes/0.1.0-alpha13.md).

## 0.1.0-alpha12 - 2026-12-09

Twelfth public alpha, focused on very large folders, faster startup, freedesktop integration and more upstream stability fixes. Expect rough edges and keep backups. [Report issues](https://github.com/MemerGamer/LinuxFiles/issues).

### Highlights

- Much faster very large folders: on GitHub CI benchmarks, a 100,000-item folder shows its first correct listing in about half a second instead of about five seconds, and its listing settles in roughly one and a half seconds instead of nearly six. Folder chunks sort in parallel while the folder is still being read, date and size strings are built only when a row is shown, icons are decoded once per type and painted only for visible rows, and a slow load now republishes an ordered view instead of raw enumeration order.
- Faster startup: opening Home no longer waits on a git-repository probe that cannot match there, removing about 0.7 s of queued UI work from the Home navigation (to about 12 ms on CI; overall launch-to-Home time moves within CI noise). A new opt-in `FILES_TRACE` startup timeline shows where launch time goes.
- The **Type** column shows real file type names from the freedesktop shared-mime-info database, localized per UI language ("PNG image", "plain text document") instead of "txt File".
- Honours GNOME's **remember recent files** privacy switch: with File History off, Recent files are neither recorded into `recently-used.xbel` nor shown on Home.
- Cherry-picked fixes from upstream Files (pass 7): thirteen fixes including several crash fixes (dialogs after the window closed, picking a folder in the breadcrumb flyout without a tab, opening an item without a tab, stale Omnibar suggestions, folders whose total size overflows, saved toolbar items with unknown command codes, Home widgets changing while refreshing), folder opening no longer fails on dates outside the culture calendar, sorting by name puts CJK characters after Latin ones like File Explorer (also in the new fast comparer), **End** scrolls to the last row in Details, a rename box no longer gets stuck when the item is deleted mid-rename, flattening skips an existing item of the other kind, and folder background images with relative paths show again.

### Known limitations

- Native Wayland is preferred. Set `UNO_SKIA_HOST=x11` to use X11/XWayland. Touch-started drags are untested, and Wayland has no link drag action.
- Audio and video previews depend on mpv. HTML previews depend on WebKitGTK 4.1 and a working sandbox. The Nix flake includes both preview backends and pins alpha12.
- AT-SPI accessibility and Mica/Acrylic are unavailable. Plain Nix installs, AppImage and Flatpak keep root actions disabled.
- Only GNOME's recent-files privacy switch is honoured, read once per launch; KDE's own recent-files setting is not read.

See the [full release notes](docs/linux-port/release-notes/0.1.0-alpha12.md).

## 0.1.0-alpha11 - 2026-12-08

Eleventh public alpha, focused on folder-open, sort, filter and file-copy performance, bulk selection on Linux, upstream stability fixes and macOS port progress. Expect rough edges and keep backups. [Report issues](https://github.com/MemerGamer/LinuxFiles/issues).

### Highlights

- Faster folders: a 10,000-item folder shows its first correct listing in under a second instead of about 1.4 s, and re-sorting it takes about half as long (GitHub CI benchmarks). Icons load in parallel, loading, sorting and filtering no longer rebuild the whole list, relative dates refresh only for visible rows, and the status bar no longer relayouts the window.
- Linux file copies use reflink or `copy_file_range` when the file system supports them.
- Select all, invert selection and clear selection work in one step through the Uno fork's bulk range APIs (Uno 6.7.135-wayland.11), and **Invert selection** is enabled on Linux.
- Cherry-picked fixes from upstream Files: rename boxes no longer autocorrect, `.jfif` and `.tif` previews render at full resolution, Columns scrolls horizontally with a horizontal wheel, and double-clicking empty space in an inactive split pane navigates up in that pane.
- English strings say Trash instead of Recycle Bin.
- Lex (lextudio) advanced the macOS port: a Finder-style Locations section, iCloud Drive, connected iPhones and iPads, Time Machine progress, Bonjour SMB discovery, Finder tags, the tab strip in the title bar, notifications, and an unsigned macOS nightly build. Linux is the supported platform for this release.

### Known limitations

- Native Wayland is preferred. Set `UNO_SKIA_HOST=x11` to use X11/XWayland. Touch-started drags are untested, and Wayland has no link drag action.
- Audio and video previews depend on mpv. HTML previews depend on WebKitGTK 4.1 and a working sandbox. The Nix flake includes both preview backends and pins alpha11.
- AT-SPI accessibility and Mica/Acrylic are unavailable. Plain Nix installs, AppImage and Flatpak keep root actions disabled.

See the [full release notes](docs/linux-port/release-notes/0.1.0-alpha11.md).

## 0.1.0-alpha10 - 2026-12-06

Tenth public alpha, with dot-prefixed files hidden by default, hardier single-instance launches, and stability fixes brought over from upstream Files. Expect rough edges and keep backups. [Report issues](https://github.com/MemerGamer/LinuxFiles/issues).

### Highlights

- Dot-prefixed files are hidden by default. Turn on **Show hidden files** to list them; a saved preference is kept.
- Single-instance launches recover restrictive or unusual session runtime directories, work through the `/var/run` alias and in long paths, keep startup inside a fixed time budget, and forward to the running window instead of failing.
- Cherry-picked fixes from upstream Files prevent crashes when closing a navigating tab, when a Columns tab is loading, when switching the Omnibar to search after its tab closed, when pressing Enter with multiple files selected, and when renaming conflicting items during a copy or move.
- The Library properties Locations list shows paths in the correct column, and the Status Center computes its progress ring from the operations that are actually running.
- Lex (lextudio) advanced the macOS port: the app starts and runs on macOS, with Finder tags, a Keychain secret store and Finder sidebar icons. Linux is the supported platform for this release.

### Known limitations

- Native Wayland is preferred. Set `UNO_SKIA_HOST=x11` to use X11/XWayland. Touch-started drags are untested, and Wayland has no link drag action.
- Audio and video previews depend on mpv. HTML previews depend on WebKitGTK 4.1 and a working sandbox. The Nix flake includes both preview backends and pins alpha10.
- AT-SPI accessibility and Mica/Acrylic are unavailable. Plain Nix installs, AppImage and Flatpak keep root actions disabled.

See the [full release notes](docs/linux-port/release-notes/0.1.0-alpha10.md).

## 0.1.0-alpha9 - 2026-12-03

Ninth public alpha, with encrypted drive support, in-app release notes and improvements to file selection, drag and drop, and X11 text rendering. Expect rough edges and keep backups. [Report issues](https://github.com/MemerGamer/LinuxFiles/issues).

### Highlights

- Unlock LUKS-encrypted drives with a passphrase when mounting. LinuxFiles tries to lock drives it unlocked after unmounting or ejecting them. A locked desktop keyring prompts for unlock while the app stays responsive.
- Read the notes for your installed version on the **Release notes** page. If the notes cannot load, the page offers a link to the GitHub release.
- Drops from other apps use the source's supported copy or move request. Inverting, clearing and selecting all files respond faster in large folders.
- Toolbar and status icons look sharper at 100% scale, and keyboard focus stays readable in the light theme. Forked Uno **6.7.135-wayland.10** also improves Wayland resize pacing and fixes detection of the monitor's subpixel order on X11/XWayland.
- Includes upstream fixes for navigation, previews, tags and the Status Center, and uses a private fallback directory to coordinate launches when the session runtime directory is unavailable.
- Lex (lextudio) moved shared desktop code into a separate layer to prepare for a future macOS port ([#202](https://github.com/MemerGamer/LinuxFiles/pull/202)).

### Known limitations

- Native Wayland is preferred. Set `UNO_SKIA_HOST=x11` to use X11/XWayland. Touch-started drags are untested, and Wayland has no link drag action.
- Audio and video previews depend on mpv. HTML previews depend on WebKitGTK 4.1 and a working sandbox. The Nix flake includes both preview backends and pins alpha9.
- AT-SPI accessibility and Mica/Acrylic are unavailable. Plain Nix installs, AppImage and Flatpak keep root actions disabled.

See the [full release notes](docs/linux-port/release-notes/0.1.0-alpha9.md).

## 0.1.0-alpha8 - 2026-10-16

Eighth public alpha, focused on sharper text and real media/HTML previews on Wayland and X11. Expect rough edges and keep backups. Report issues at
https://github.com/MemerGamer/LinuxFiles/issues.

### Highlights

- Sharper text on opaque windows with subpixel (LCD) antialiasing ([Uno 6.7.135-wayland.7](https://github.com/MemerGamer/uno/releases/tag/uno-wayland-6.7.135-wayland.7)). Subpixel order comes from compositor monitor info, then fontconfig, KDE `kdeglobals` `XftSubPixel` or GNOME settings; otherwise text stays grayscale. Rotated text stays grayscale. Set `UNO_SKIA_TEXT_LCD=auto|on|off` (default `auto`) or override the order with `UNO_SKIA_TEXT_RGBA=rgb|bgr|vrgb|vbgr|none`. Works alongside the alpha6 gamma fix; set `UNO_SKIA_TEXT_GAMMA=skia` to restore the previous gamma rendering.
- Real previews on Wayland and X11 ([#198](https://github.com/MemerGamer/LinuxFiles/pull/198)): audio/video plays via libmpv (optional `mpv` dependency), with play/pause, seek and volume. Nothing is decoded until Play; no network, scripts or playlists. HTML renders as a scrollable snapshot via optional `webkit2gtk-4.1`, with JavaScript off and no network in WebKit's bubblewrap sandbox; without the sandbox it falls back to text. The release notes page still uses the fallback. NixOS packages do not include mpv/WebKitGTK yet, so previews fall back there.
- X11 drag and drop with other apps: Uno's X11 host now starts drags itself (drag icon, copy/move/link cursors, Shift/Escape), and drops from Wayland apps such as Dolphin on KDE arrive on XWayland; before, such a drop was lost and could leave KWin's drag bridge stuck. `UNO_X11_DND_LOG=<file>` traces XDND messages ([#197](https://github.com/MemerGamer/LinuxFiles/pull/197)).
- Uses the forked Uno **6.7.135-wayland.7** packages ([Uno 6.7.135-wayland.7](https://github.com/MemerGamer/uno/releases/tag/uno-wayland-6.7.135-wayland.7)), verified against committed SHA-256 pins. The Nix flake currently pins alpha7; it will be updated after the alpha8 release assets and hashes are published.

### Known limitations

- The native Wayland host is new; please report compositor, scaling, input or packaging issues. X11/XWayland remains available with `UNO_SKIA_HOST=x11`.
- Resizing is smoother but not yet perfectly fluid; layout still keeps the UI thread busy during a drag.
- LCD antialiasing needs an opaque window and a known subpixel order; other text, including rotated text, stays grayscale. Some toolbar glyphs have thin strokes that can look soft. Icons at display scales above 100 percent may still be soft.
- Preview backends are optional: audio/video needs mpv, and HTML needs WebKitGTK 4.1 with its bubblewrap sandbox. NixOS packages still use fallbacks, as does the release notes page. Touch-started drags are untested, and Wayland has no "link" drag action.
- Select-all in folders with 10,000 items is still slow due to Uno selection handling.
- AT-SPI accessibility is not implemented. Mica/Acrylic is not implemented on Linux.
- The Nix flake pins alpha7 until the alpha8 release assets and hashes are published. Plain Nix installs, AppImage and Flatpak keep root actions disabled.

## 0.1.0-alpha7 - 2026-10-15

Seventh public alpha, focused on file drag-and-drop and preview fallbacks on Wayland. Expect rough edges and keep backups. Report issues at
https://github.com/MemerGamer/LinuxFiles/issues.

### Highlights

- Drag files out of LinuxFiles into Dolphin, terminals, browsers and file upload controls on Wayland. The native Wayland drag source offers file links and text, displays a drag icon, and reports the target's copy or move action back to LinuxFiles ([Uno 6.7.135-wayland.6](https://github.com/MemerGamer/uno/releases/tag/uno-wayland-6.7.135-wayland.6), [#194](https://github.com/MemerGamer/LinuxFiles/pull/194)). File links identify the files being dragged; they do not add a link drag action to Wayland.
- Drops from other applications into LinuxFiles now receive file paths on Wayland, so a drop carries the paths of files supplied by the source Wayland application ([Uno 6.7.135-wayland.6](https://github.com/MemerGamer/uno/releases/tag/uno-wayland-6.7.135-wayland.6), [#194](https://github.com/MemerGamer/LinuxFiles/pull/194)). Both outgoing drags and incoming drops use the native Wayland host; X11/XWayland keeps its existing drag-and-drop path.
- Previews have Wayland fallbacks: HTML shows text with "Open with default app", and audio/video shows a thumbnail and details with Open. Release notes open in the browser. X11 keeps embedded web and media views ([#192](https://github.com/MemerGamer/LinuxFiles/pull/192)). Use the default application to view or play the file.
- Renaming in the Cards layout no longer shows a large dark box; the editor sits in the filename slot ([#193](https://github.com/MemerGamer/LinuxFiles/pull/193)).
- Uses the forked Uno **6.7.135-wayland.6** packages, verified against committed SHA-256 pins. The Nix flake currently pins alpha6; it will be updated after the alpha7 release assets and hashes are published.

### Known limitations

- The native Wayland host is new; please report compositor, scaling, input or packaging issues. X11/XWayland remains available with `UNO_SKIA_HOST=x11`.
- Resizing is smoother but not yet perfectly fluid; layout still keeps the UI thread busy during a drag.
- Text uses greyscale antialiasing; subpixel (LCD) text is not available on Wayland yet. Some toolbar glyphs have thin strokes that can look soft. Icons at display scales above 100 percent may still be soft.
- Embedded web/media views remain unsupported on Wayland; the preview fallbacks above apply. X11/XWayland outgoing drag keeps the existing X11 path. Touch-started drags are untested, and Wayland has no "link" drag action.
- Select-all in folders with 10,000 items is still slow due to Uno selection handling.
- AT-SPI accessibility is not implemented. Mica/Acrylic is not implemented on Linux.
- The Nix flake pins alpha6 until the alpha7 release assets and hashes are published. Plain Nix installs, AppImage and Flatpak keep root actions disabled.

## 0.1.0-alpha6 - 2026-10-14

Sixth public alpha, focused on resize smoothness, text and icon sharpness on Wayland. Expect rough edges and keep backups. Report issues at
https://github.com/MemerGamer/LinuxFiles/issues.

### Highlights

- Window resizing on Wayland is much smoother: the forked Uno host now applies a new window size only after the previous frame reaches the screen, instead of on a timer, and Uno repaints the whole frame during size changes instead of computing damage regions. In testing, presented frames during a drag rose from about 18 to about 53 per second.
- Text is crisper and darker on Linux. Skia's luminance-dependent glyph gamma made dark text on light backgrounds about 21% lighter than native Qt/FreeType rendering; glyph coverage now matches native apps within about 7%. Set `UNO_SKIA_TEXT_GAMMA=skia` to restore the previous rendering.
- File and folder icons are sharp at 100% scale. Small icons use the icon theme's native sizes (22 px with Breeze) instead of downscaling large artwork, scalable icon directories are ranked as the icon theme specification requires, and monochrome theme icons are recoloured for the app theme so they stay visible in light mode ([#189](https://github.com/MemerGamer/LinuxFiles/pull/189)). With Breeze, small icons are monochrome line icons, as in Dolphin; colourful folders appear at 32 px and above.
- Uses the forked Uno **6.7.135-wayland.5** packages, verified against committed SHA-256 pins. The Nix flake was updated to alpha5 ([#188](https://github.com/MemerGamer/LinuxFiles/pull/188)).

### Known limitations

- The native Wayland host is new; please report compositor, scaling, input or packaging issues. X11/XWayland remains available with `UNO_SKIA_HOST=x11`.
- Resizing is smoother but not yet perfectly fluid; layout still keeps the UI thread busy during a drag.
- Text uses greyscale antialiasing; subpixel (LCD) text is not available on Wayland yet. Some toolbar glyphs have thin strokes that can look soft. Icons at display scales above 100 percent may still be soft.
- WebView and MediaPlayer are unsupported on Wayland. Outgoing drag-and-drop to other applications is not implemented on Wayland.
- Select-all in folders with 10,000 items is still slow due to Uno selection handling.
- AT-SPI accessibility is not implemented. Mica/Acrylic is not implemented on Linux.
- The Nix flake pins alpha5 until the alpha6 release assets and hashes are published. Plain Nix installs, AppImage and Flatpak keep root actions disabled.

## 0.1.0-alpha5 - 2026-10-14

Fifth public alpha, with a native Wayland host and an independent Linux-only fork. Expect rough edges and keep backups. Report issues at
https://github.com/MemerGamer/LinuxFiles/issues.

### Highlights

- Linux now uses the native Wayland host by default through the forked Uno **6.7.135-wayland.4** packages, with sharp text at fractional scale, custom window chrome and X11/XWayland fallback. Force X11 with `UNO_SKIA_HOST=x11`; build with `-p:UseUnoWayland=false` or publish with `--x11` to opt out of the fork packages. The eight packages are distributed as public release assets and verified against committed SHA-256 pins ([#186](https://github.com/MemerGamer/LinuxFiles/pull/186), following the [#163](https://github.com/MemerGamer/LinuxFiles/pull/163) investigation; fixes [#113](https://github.com/MemerGamer/LinuxFiles/issues/113)).
- Security review fixes keep Open With filenames out of shell code, confine archive extraction and merge to the destination, reject unsafe trash containers and bound trash metadata reads. Cross-device moves preserve originals that changed after copying, with quarantine checks before deletion ([review #174](https://github.com/MemerGamer/LinuxFiles/pull/174), [#176](https://github.com/MemerGamer/LinuxFiles/pull/176), [#177](https://github.com/MemerGamer/LinuxFiles/pull/177), [#178](https://github.com/MemerGamer/LinuxFiles/pull/178), [#179](https://github.com/MemerGamer/LinuxFiles/pull/179), [#182](https://github.com/MemerGamer/LinuxFiles/pull/182)).
- Further hardening validates cached thumbnails, reports tar hardlinks as unsupported instead of converting them to symlinks, preserves no-replace rename safety, requires checksum-pinned AUR recipes, and escapes local-install desktop launcher paths ([#180](https://github.com/MemerGamer/LinuxFiles/pull/180)).
- LinuxFiles is now an **independent Linux-only fork**. Windows projects, build/packaging paths and remaining Windows-only code are removed; upstream-sync automation is retired. Inherited licenses, notices and contributor attribution are preserved, and individual upstream fixes may still be brought over selectively ([#159](https://github.com/MemerGamer/LinuxFiles/pull/159), [#160](https://github.com/MemerGamer/LinuxFiles/pull/160), [#172](https://github.com/MemerGamer/LinuxFiles/pull/172), [#173](https://github.com/MemerGamer/LinuxFiles/pull/173)). The final upstream sync brought translation updates and stopped hidden progress rings from animating ([#158](https://github.com/MemerGamer/LinuxFiles/pull/158)).
- Navigating up selects the folder you came from, using the platform directory separator. Thanks to [@lextm](https://github.com/lextm) ([#184](https://github.com/MemerGamer/LinuxFiles/pull/184)).
- Startup no longer leaves the window blank while waiting for an event that Uno Skia never raises. Deferred startup work and bounded D-Bus waits reduce delays; theme watching retries and reconciles portal changes ([#183](https://github.com/MemerGamer/LinuxFiles/pull/183), [#175](https://github.com/MemerGamer/LinuxFiles/pull/175)). Restored sessions no longer show a spurious Invalid item dialog for placeholders ([#165](https://github.com/MemerGamer/LinuxFiles/pull/165)).
- Tags follow files on rename, move and trash restore, including cross-device moves after the move-safety rewrite ([#164](https://github.com/MemerGamer/LinuxFiles/pull/164), [#181](https://github.com/MemerGamer/LinuxFiles/pull/181)).
- Light-theme toolbar focus and column-header contrast are corrected; context-menu acrylic smears and the Properties dialog backdrop are fixed. Long filenames use a single-line ellipsis in Details, Tiles and Columns ([#169](https://github.com/MemerGamer/LinuxFiles/pull/169), [#170](https://github.com/MemerGamer/LinuxFiles/pull/170), [#171](https://github.com/MemerGamer/LinuxFiles/pull/171)).
- Bulk selection batches checkbox updates, and compositor scale detection has more robust output selection, fallbacks and change detection ([#167](https://github.com/MemerGamer/LinuxFiles/pull/167), [#168](https://github.com/MemerGamer/LinuxFiles/pull/168)). Root-mode child environments and installer paths are hardened ([#166](https://github.com/MemerGamer/LinuxFiles/pull/166)).
- Licensing wording now correctly identifies MIT and MPL-2.0: inherited files with MPL headers and changes to those files stay under MPL-2.0; other code is MIT ([#185](https://github.com/MemerGamer/LinuxFiles/pull/185)).

### Known limitations

- The native Wayland host is new; please report compositor, scaling, input or packaging issues. X11/XWayland remains available with `UNO_SKIA_HOST=x11`.
- WebView and MediaPlayer are unsupported on Wayland. Outgoing drag-and-drop to other applications is not implemented on Wayland.
- Select-all in folders with 10,000 items is still slow due to Uno selection handling, despite the bulk-update improvements.
- X11/XWayland fallback can still soften text under fractional compositor scaling. The experimental **Detect display scale from the compositor** setting or `UNO_DISPLAY_SCALE_OVERRIDE` can help; restart required. Uno font hinting at 100 percent scale remains a limitation on that host.
- AT-SPI accessibility is not implemented. Window opacity and backdrop support depend on the host and compositor; Mica/Acrylic is not implemented on Linux.
- The Nix flake still pins alpha4 ([#157](https://github.com/MemerGamer/LinuxFiles/pull/157)); updating it to alpha5 is a follow-up after CI publishes the release assets and hashes. Plain Nix installs, AppImage and Flatpak keep root actions disabled; real NixOS authentication and packaged runtime checks remain pending.

## 0.1.0-alpha4 - 2026-10-10

Fourth public alpha. Expect rough edges and keep backups. Report issues at
https://github.com/MemerGamer/LinuxFiles/issues.

### Highlights

- Tags are preserved when extended-attribute writes fail on read-only files. The tags database stays authoritative across reloads, restarts, export and import, so successive edits no longer resurrect stale tags or drop saved tags ([#153](https://github.com/MemerGamer/LinuxFiles/pull/153), fixes [#148](https://github.com/MemerGamer/LinuxFiles/issues/148)).
- Context-menu models are built off the UI thread, with command state captured before background work. Stale menus are rejected and rebuilt menus retain their placement; selection handling avoids redundant work and reduces UI stalls ([#155](https://github.com/MemerGamer/LinuxFiles/pull/155)).
- Upstream-sync preparation adds a Windows path allowlist and a guarded conflict-only prune helper, with documented dry-run results. No Windows files have been removed yet ([#154](https://github.com/MemerGamer/LinuxFiles/pull/154)). The sync workflow now updates existing sync branches and PRs ([#152](https://github.com/MemerGamer/LinuxFiles/pull/152)).
- The Rust backend benchmark is a **no-go**: it misses the required speedup over optimized C#, and application end-to-end gains remain unproven. This is benchmark documentation only for the release; the application keeps its C# backend ([#151](https://github.com/MemerGamer/LinuxFiles/pull/151), [benchmark findings](https://github.com/MemerGamer/LinuxFiles/blob/main/docs/linux-port/investigations/rust-benchmark.md)).

### Known limitations

- Select-all in folders with 10,000 items is still slow due to Uno selection handling.
- Text and icons can remain blurry on XWayland without the experimental **Detect display scale from the compositor** setting or `UNO_DISPLAY_SCALE_OVERRIDE`. The setting is off by default and requires a restart; Uno font hinting at 100 percent scale remains a limitation. [#113](https://github.com/MemerGamer/LinuxFiles/issues/113) remains open.
- X11/XWayland only; the Windows build is not restored yet.
- The Nix flake still pins alpha3; updating release assets and hashes is a follow-up packaging step.

## 0.1.0-alpha3 - 2026-10-10

Third public alpha. Expect rough edges and keep backups. Report issues at
https://github.com/MemerGamer/LinuxFiles/issues.

### Features

- Experimental **Detect display scale from the compositor** setting (Settings > Appearance) for sharper text
  on niri/xwayland-satellite when no display or toolkit scale is configured. Off by default; restart required.
  `UNO_DISPLAY_SCALE_OVERRIDE` also works and takes precedence; some setups may double-scale
  ([#147](https://github.com/MemerGamer/LinuxFiles/pull/147)).
- [Pixelation diagnosis and workarounds](docs/linux-port/investigations/pixelation-findings.md) document
  XWayland upscaling and Uno's font hinting limits ([#144](https://github.com/MemerGamer/LinuxFiles/pull/144)).
- Backdrop modes (Solid / Transparent / Blur) with separate background opacity. Transparency requires a
  recognised compositor; blur requires KWin on X11 with blur support. Unsupported modes fall back to Solid.
- Files / Adwaita / System colour sources. System reads GTK named colours and XDG portal appearance settings;
  manual custom colours still take precedence, and high contrast forces opaque surfaces.
- Opt-in NixOS root-actions module (`programs.linuxfiles.rootActions`) with a trusted deployment manifest,
  matching polkit policy and pkexec wrapper. A runtime-capability assertion rejects incompatible packages,
  including the current alpha2 pin. Enabling it requires a follow-up flake update after alpha3 assets exist.
- Optional `FILES_TRACE=1` timing records for menus, enumeration, tag saves, D-Bus and process spawning.
  See [performance tracing](docs/linux-port/performance-tracing.md).

### Fixes

- Tags persist across folder reloads and app restarts: Linux now loads each row's saved properties, which it
  never did before. Tag edits merge correctly with saved tags, and opening a zip no longer needs two Back
  presses to return to its folder ([#146](https://github.com/MemerGamer/LinuxFiles/pull/146)).
- Layout switches are faster on Linux with a lightweight selection checkbox that avoids per-item animation
  overhead ([#145](https://github.com/MemerGamer/LinuxFiles/pull/145)).
- Double-clicking recognised zip/tar/7z archives browses inside them instead of opening another application.
  Extraction reports byte progress and opens the destination only after successful completion.
- Missing cursor theme/size settings are resolved from X resources or read-only GNOME settings, while explicit
  environment values are preserved. Window chrome uses named themed cursors when available.
- Status Center icon bounds are corrected and the unsupported Uno progress ring is hidden on Linux, removing
  its red placeholder. The operation-count badge remains available.
- Open With queries run off the UI thread and load on demand. Parsed application, MIME and service-menu files
  are cached with identity checks; tag writes use an ordered background queue and avoid unchanged saves.
- App file operations refresh polling-backed folder listings promptly; watcher degradation is logged once.
- Window opacity controls explain unsupported compositors and are disabled when support is unavailable or
  unknown, including niri/xwayland-satellite.
- Windows-only assets, package dependencies and registry source generation are excluded from Linux builds.
  Windows paths remain in place; runtime trimming and AOT are still disabled for the desktop app.

### Known limitations

- X11/XWayland only; fractional compositor scaling can soften text and icons. The experimental compositor
  scale setting or `UNO_DISPLAY_SCALE_OVERRIDE` can help; Uno font hinting at 100 percent scale remains a limitation.
- Select-all in folders with 10,000 items is still slow due to Uno selection handling.
- Successive tag edits on read-only tagged files can drop tags when extended-attribute writes fail
  ([#148](https://github.com/MemerGamer/LinuxFiles/issues/148)).
- Uno's content Arrow cursor mapping can still differ from the selected cursor theme.
- Window opacity fades the entire window. Backdrop transparency and blur are unavailable under
  niri/xwayland-satellite; Mica/Acrylic is not implemented on Linux.
- Plain Nix installs, AppImage and Flatpak keep root actions disabled. The flake still pins alpha2 until release
  assets and hashes are available; real NixOS authentication and packaged runtime checks remain pending.

## 0.1.0-alpha2 - 2026-10-08

Second alpha, driven by feedback on the first. Expect rough edges and keep backups. Report issues at
https://github.com/MemerGamer/LinuxFiles/issues.

### Features

- Optional Adwaita-style appearance (Settings > Appearance): libadwaita light and dark palettes, rounded controls
  and more spacing, applied by overriding existing resources. Off by default.
- Window opacity setting (Linux, needs a compositing window manager). The Backdrop material card is hidden on
  Linux because it did nothing.
- Nix flake (`nix run github:MemerGamer/LinuxFiles`) wrapping the release tarball. Root actions are off in the
  Nix package.
- `FILES_RENDERER=software|opengl|gles|vulkan` to override the rendering backend.

### Fixes

- The app background image setting now shows the image (the path was never decoded and the light file area
  covered it). Images are loaded with size and pixel limits, special files are rejected and animations use their
  first frame. Adwaita surfaces become translucent only while a background image is configured with nonzero opacity,
  preserving the original opaque colours when no image is set.
- The glitching icon at the top left of the tab bar: two buttons were drawn on top of each other, and the hidden
  one swallowed the clicks meant for the tab actions menu.
- Systems without GPU acceleration use the software renderer, which roughly halves startup CPU use and
  navigation cost.
- Fractional `Xft.dpi` values such as `144.0` are honoured instead of falling back to 100 percent scale.
- Holding Page Down in a large folder no longer freezes repainting (repeats are coalesced), and the Details column
  header stays visible when the list is scrolled.
- The root helper installer refuses to overwrite files owned by a distro package, and the AppImage and Flatpak
  builds only strip the root-mode desktop action instead of everything after it.

### Known limitations

- Text can look soft at 100 percent scale: Uno's font hinting settings are not configurable. With fractional
  scaling under XWayland, set `Xft.dpi` (KDE: apply scaling themselves) to avoid compositor upscaling.
- Window opacity fades the whole window, and compositors that ignore the property show no change.

## 0.1.0-alpha1 - 2026-10-06

First public alpha. Expect rough edges and do not rely on it for data you cannot afford to lose. Please report
issues at https://github.com/MemerGamer/LinuxFiles/issues. Downloads and install instructions are on the
[release page](https://github.com/MemerGamer/LinuxFiles/releases/tag/linux-v0.1.0-alpha1).

### Highlights

- Files runs natively on Linux (X11 / XWayland) on the Uno Platform Skia desktop head instead of WinUI 3.
- Grouped views are virtualized: a 10,000-file folder grouped in the Grid went from 90 s to 1.7 s, and grouping
  in Downloads works again.
- KDE service menus appear under "Show more options", filtered per action by the current shell.
- Root actions through a polkit-authenticated helper, with the prompt bound to the exact operation, plus a root
  mode (`files --root`) and "Open in terminal as root".
- Native file pickers, opening files inside archives, tabs in a client-side title bar and the Win11 icon theme.
- Packages for Arch (AUR `linuxfiles-bin`), AppImage, Flatpak and a self-contained tarball.

### Features

Platform

- Linux-specific services replace the Win32/COM layer: XDG paths and settings store, folder watching,
  freedesktop trash, XDG thumbnails and icon themes, MIME types and `.desktop` launchers, drives via UDisks2,
  GVfs network and MTP locations, Secret Service credentials, D-Bus notifications and recent files.
- The Windows-only code paths are kept but are not built or tested.

File management

- Browsing, copy/move/delete/rename and undo-friendly file operations, with fd-relative, symlink-safe recursive
  operations and special-file handling.
- Trash: move to trash, restore and empty, with containment and ownership checks.
- Archives (zip, tar, 7z, rar and more) via SharpCompress with hardened extraction. Browse inside archives, open
  files from them (read-only) and use the Extract actions.
- Search, tags (extended attributes), file previews and a Linux Properties window with POSIX permissions.
- Clipboard and drag and drop with other Linux applications (X11 file clipboard, XDND).
- Native file and folder pickers through the desktop portal.

Desktop integration

- KDE service menus under "Show more options", with per-action shell filtering.
- Context menus: Open with, New from templates, Open in terminal.
- Root mode: `files --root`, the "Open in Root Mode" desktop action, or simply running as root (the tab and title
  show "(Root mode)" or "(Running as root)").
- "Open in terminal as root" using run0, sudo or pkexec, starting root's login shell.
- Single instance, and `org.freedesktop.FileManager1` (ShowFolders, ShowItems, ShowItemProperties) so other
  applications can reveal files in LinuxFiles.
- Can be set as the default file manager for `inode/directory`; nothing changes automatically.

Look and feel

- A client-side title bar with tabs, a live window title and a Home-rooted breadcrumb.
- The Win11 icon theme is supported; folder icons always show with Win11-style themes.
- HiDPI scale detection from the desktop settings, labelled Sort and Layout toolbar buttons, accessibility names
  on controls and a translation fallback to English for missing strings.
- System theme, bundled UI font, SVG icons and window decorations.
- Settings changed in one window are merged with the other windows instead of overwriting them.

### Fixes

- Grouped file lists render and scroll quickly in the Grid, List and Cards layouts.
- A slow second click on a file no longer starts a rename by mistake.
- Column widths in Details are persisted correctly.
- Large folders with many PDFs load faster.
- Renames work on NFS/FUSE filesystems without hardlinks, and cross-device trash restores are staged safely.
- Toolbar icons and the toolbar row, Sort/Group/View buttons, status bar sizes and Recycle Bin columns.
- Keyboard shortcuts, Enter in the address bar and typed paths; layout shortcuts and Settings tab reuse.
- Light-theme grid selection, list row height, Grid labels and Details alignment.
- Flatpak: XDG user folders (Desktop, Downloads, ...) are found reliably, also without a `user-dirs.dirs` file.

### Packaging

- Self-contained tarball (`files-linux-x64.tar.gz`), AppImage (`Files-x86_64.AppImage`), Flatpak bundle
  (`Files-x86_64.flatpak`, app id `io.github.memergamer.LinuxFiles`) and the AUR binary package `linuxfiles-bin`.
  `SHA256SUMS`, `PKGBUILD` and `SRCINFO` are attached to the release.
- The launcher command is `files`.
- Tagged-release CI is idempotent (re-running replaces the assets) and the AUR recipe generation was fixed.
- A rolling `nightly` pre-release is published for every push to `main`.

### Security

- Root actions run through a root-owned, non-setuid helper behind a polkit action that requires administrator
  authentication every time; the prompt names the exact operation. The GUI stays unprivileged.
- AppImage and Flatpak never include the helper, so root actions are disabled there.
- Confirmation before running binaries or untrusted launchers; launch arguments are exact-argv, never shell
  interpolated.
- The preview pane never opens device files, even under a path-swap race.
- Archive extraction, trash and recursive file operations are hardened against symlink and path-swap tricks.

### Known issues

- In the light theme, toolbar buttons can fade when they have focus.
- The Grid context menu acrylic can show an olive smear.
- The Properties dialog has no backdrop.
- Long file names wrap in the Details layout.
- The length of the polkit prompt depends on your authentication agent.
- Wayland sessions run through XWayland; there is no native Wayland support or AT-SPI accessibility yet.
- The Windows build has not been restored (planned for phase 8).
- x86_64 only; arm64 is wired but untested.
- Windows-only features (Windows integrations, cloud drive and Store specifics) are not available.
