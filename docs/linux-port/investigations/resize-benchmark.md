# Window-resize benchmark (official Uno, headless CI)

Question: does drag-resizing keep the UI thread busy on the official Uno packages (7.2.0-dev.4,
since #247)? Issue #162 tracks the report — occasional 335-401 ms gaps between frame submissions
during a drag — but those numbers came from the old Uno fork (wayland.9 cohort, 2026-12-02) and
were stale. This note keeps the fresh baseline and what was tried; the benchmark itself is
`.github/workflows/benchmark-resize.yml` + `scripts/linux/benchmark-resize.py`.

## Method

Same harness family as the folder-open/select-all benchmarks: private Xvfb display, `nice -n 19`,
Debug build, JIT, `FILES_TRACE=1`. A seeded 1,500-item folder (`~/Documents/bench-resize`, Details
layout pinned via `layoutpreferences.json`), navigation with Ctrl+L, then a synthetic drag: shrink
1280x800 → ~800x600 and back in 40 `xdotool windowsize` steps per direction. While the steps run,
one background `ffmpeg -f x11grab -f framemd5` captures the display at 30 fps; every frame is
hashed, so a run of identical frames is a period without submitted frames.

Reported per phase (Details, Grid, and a "burst" phase with no sleep between steps so configure
events stream as fast as xdotool can send them):

- **Frame-submission gaps** (p50/p95/max): intervals between distinct frames. Resolution is one
  capture tick, ~33 ms — healthy resize reads as 33.3 everywhere.
- **UI-thread stalls**: `[files-ui] stall-ms=` probe records (UiResponsivenessProbe) whose
  timestamp falls inside the phase window.
- **`resize.configure` / `resize.relayout` traces** (added in `WindowEx.AppWindow_Changed`):
  how many size changes reach the app and what the defensive forced root relayout costs.

## Baseline (2026-12-11, official Uno 7.2.0-dev.4, main @ af8ea56f8 + benchmark commits)

Runs 48822726771 (first working full pass, Details only), 48824775718 and the same-commit noise-floor
run 48826756370 (details + grid + burst), 3 runs each; medians/spans across runs:

| Phase | steps | gaps p50/p95/max (ms) | stalls during phase | distinct frames |
| --- | --- | --- | --- | --- |
| Details (paced ~12 ms) | 320 | 33.3 / 33.3 / 33.3 | 0-1 of 3 runs, max ~150 ms (first step) | ~155 |
| Grid (paced ~12 ms) | 160 | 33.3 / 33.3 / 33.3 (one 66.7) | 1-3 per run, max 58-110 ms | ~76 |
| Burst (no sleep) | 160 | 33.3 / 33.3 / 33.3 | 0 | ~18 (coalesced) |
| Idle control | — | — | 0 | ~3 |

`resize.configure` ≈ steps sent (326/321/651 across runs) — every size change reaches the app.
`resize.relayout` p50 0.01 ms, p95 0.02-0.03 ms, max 0.11-3.04 ms: the forced synchronous
`root.UpdateLayout()` finds nothing to do — Uno's own layout pass has already consumed the resize
before the low-priority callback runs, so the defensive hack added in 3496dc0b6 is a no-op on
official Uno.

## Findings

1. **The 335-401 ms gaps did not reproduce.** On official Uno 7.2.0-dev.4 (headless X11) every
   resize phase submits a distinct frame at every capture tick; the frame-gap max never leaves
   33.3 ms and the stall probe reports nothing during Details resize. "Layout keeps the UI thread
   busy during a drag" no longer describes the app on the official packages — at least not on this
   path. The remaining thing the benchmark cannot see is Wayland-compositor interplay (below).
2. **Details resize dominates at ~0 UI-thread cost.** The only app-side resize handler,
   `WindowEx.AppWindow_Changed`'s forced relayout, is free (finding above). StatusBar's
   `Content_SizeChanged` → `UpdateResponsiveState` is a few reads plus one `GoToState`.
3. **Grid mode stalls the UI thread a few times per resize, 58-110 ms each.** On Linux the grid
   page uses Uno's `WrapPanel` (`GridLayoutPage.xaml` "ItemsWrapGrid does not realize
   containers there"), not `AdaptiveGridView`, and `ItemWidthGridView` is a static setting — so
   the cost is Uno's own GridView/WrapPanel re-arrange, with no app-side handler to trim. At
   33 ms frame-gap resolution it almost never showed as a visible gap (one 66.7 ms in six runs).
4. **Burst pacing coalesces safely**: ~18 distinct frames for 160 steps, still zero stalls.

## What was tried

- Tracing the forced root relayout (`resize.relayout`) to attribute per-resize layout time —
  proven a no-op (numbers above); no fix warranted there.
- Grid-mode phase to catch `AdaptiveGridView`-style per-width recalcs — the Linux grid page
  doesn't use that control (see finding 3); the stalls that remain are inside Uno.
- Burst pacing to approximate a real drag's configure stream — no stalls appear.

No app-side change produced a measurable win, so none was made; the benchmark and the
`resize.*` traces stay as the tripwire for regressions and for future Uno upgrades.

## Limits

- Xvfb without a window manager: `xdotool windowsize` drives resizes directly; there is no
  compositor-side pacing, no interactive drag physics and no Wayland frame callbacks. The
  production host is Uno's native Wayland host — a drag there interacts with the compositor in
  ways this benchmark does not cover. If #162's symptom ever re-appears on Wayland, measuring it
  needs a Wayland compositor in CI (e.g. `kwin_wayland --virtual`) and compositor-driven resizes;
  xdotool cannot drive Wayland windows.
- Software rendering (LIBGL_ALWAYS_SOFTWARE), Debug/JIT: absolute numbers are runner-class, not
  desktop-class; comparisons are only valid within the same workflow.
- Gap resolution is 33 ms; stalls shorter than one tick are invisible in the gaps metric (the
  stall probe and traces cover them).

## Reproducing

```bash
gh workflow run benchmark-resize.yml -R MemerGamer/LinuxFiles --ref <ref with the workflow>
# or locally, after dotnet build src/Files.App/Files.App.csproj -f net10.0-desktop:
python3 scripts/linux/benchmark-resize.py --output /tmp/lf-bench/out
```

The workflow prints the summary table into the job summary and uploads per-run `app.log`,
`timing.jsonl`, `frames.md5` and screenshots as the `resize-benchmark` artifact.
