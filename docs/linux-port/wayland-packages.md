# Wayland host and package history

Linux desktop builds default to `UseUnoWayland=true` (effective switch: `FilesUseUnoWayland`) and use the official Uno **7.2.0-dev.4** packages (`UnoWaylandVersion` in `Directory.Packages.props`) restored from nuget.org, including `Uno.WinUI.Runtime.Wayland`, Uno's native Wayland host. A plain `dotnet restore`/`dotnet build` is all they need; there is no fetch step. `Program.cs` registers `UseWayland()` before `UseX11()`.

## Runtime host selection

| `UNO_SKIA_HOST` | Behavior |
| --- | --- |
| unset or `auto` | Prefer native Wayland when `WAYLAND_DISPLAY` is nonempty and the compositor probe succeeds; otherwise try X11 using `DISPLAY`. |
| `x11` | Skip Wayland and use X11/XWayland (requires `DISPLAY`). |
| `wayland` | Require native Wayland; missing display, required compositor globals or connection libraries cause failure instead of fallback. |

Values are lowercase; invalid values (including an empty override) fail. Auto fallback applies to host probing, not recovery after a running Wayland connection fails. With both display variables absent there is no graphical host. Override examples: `UNO_SKIA_HOST=x11 files`, `UNO_SKIA_HOST=wayland ./Files-x86_64.AppImage`, or `flatpak run --env=UNO_SKIA_HOST=x11 io.github.memergamer.LinuxFiles`. Restart the app when changing the override; a normal second launch forwards to the existing instance.

The build opt-out is `-p:UseUnoWayland=false` (pass it to a separate restore as well); `scripts/linux/publish.sh --x11` is the publishing equivalent. The effective switch selects only Uno Linux desktop targets; other TFMs, non-Linux RIDs and platform-neutral projects are unaffected by the build OS.

## History: the fork cohort (retired)

Through 0.1.0-alpha12, Linux built on forked `6.7.135-wayland.N` Uno packages published as GitHub release assets in [MemerGamer/uno](https://github.com/MemerGamer/uno). `build/fetch-uno-wayland.sh` downloaded and hash-verified them against committed pins (`build/uno-wayland-packages.sha256`), `nuget.wayland.config` exposed them as a repo-local feed, and `build/clear-uno-wayland-cache.sh` kept NuGet's global cache honest. Since alpha13 ([#247](https://github.com/MemerGamer/LinuxFiles/pull/247)) the equivalent functionality is upstream in official Uno, and all of that plumbing was removed; see git history before #247 for the release-asset contract, pin update procedure and fork package builder (then under `docs/linux-port/uno-fork-packages/`).
