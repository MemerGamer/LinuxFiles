# Select-all with 10,000 files

## Findings (static inspection, 2026-10-12)

No desktop runtime profiling was possible in the sandbox. Complexity statements below describe source paths, not measured speedups. Uno SDK is pinned to 6.7.30; the reported Uno quadratic selection cost remains a runtime hypothesis to measure separately.

- `ItemManipulationModel.SelectAllItems()` raises `SelectAllItemsInvoked`; Details header checkbox and selection commands reach `BaseGroupableLayoutPage.ItemManipulationModel_SelectAllItemsInvoked`.
- The shared path already snapshots existing selection into a reference-equality hash set, flattens grouped file items through `GetAllItems`, and adds only missing items to `ListViewBase.SelectedItems`. Group headers are excluded. It uses individual `Add` calls rather than `SelectAll`; the existing code notes that Uno does not implement SelectAll. Each Add can still incur Uno internal selection/list scans and container updates. App suppression does not batch the Uno collection itself.
- `isSelectingAll`, restored in `finally`, already makes each intermediate `FileList_SelectionChanged` return before enumerating selection, applying themes, publishing page selection, or calling layout handlers. One aggregate event follows. There is no app-side status/context/preview rebuild per Add on this path.
- The final shared refresh already themes realized panel children instead of calling `ContainerFromItem` for every added item. However, Details and Grid `OnSelectionChanged` still called `SetCheckboxSelectionState` for every added file. That helper called `ContainerFromItem`, whose item-source scan is documented in nearby code, then `SelectedItems.Contains`. Across n additions these can produce quadratic work even after event suppression. GridLayoutPage also implements List and Cards modes, so List shares this problem.
- `BaseLayoutPage.SelectedItems` invalidates the context-menu build, updates selection size/count (status bar), emits property change, and publishes toolbar selection once after suppression. Its getter can sort and rotate a selection; this is final-refresh work, not repeated for each Add. `NavigationToolbarViewModel.SelectedItems` updates action availability and overflow; `ContentPageContext.UpdateSelectedItems` publishes the final context. `InfoPaneViewModel` listens for the context SelectedItem change and delays preview refresh by 100 ms. Async preview work and rendering are outside the synchronous trace.

## Change

For multi-item events, Details and Grid/List now build one reference-equality selection hash set and walk realized panel children, passing each existing container and its selection state directly to the checkbox helper. No panel means no realized checkbox work; later container preparation retains its existing selection synchronization. Single-item events use their known added/removed state instead of scanning SelectedItems. Checkbox event detachment remains intact, preventing selection feedback. Details still updates its header checkbox once, with header event suppression.

The checkbox refresh is O(s + r), where s is final selection count and r is realized container count, plus visual checkbox work. It avoids n item-source lookups. It does not promise linear total select-all: Uno still receives individual collection mutations, and nonvirtualized layouts may realize every item. Existing shared suppression, grouping, selection ordering, and context publication are preserved.

## Timing

Run with `FILES_TRACE=1`. Existing `select-all` encloses two new child scopes:

- `select-all.control-mutation`: individual Uno SelectedItems additions, including suppressed event dispatch and synchronous control work.
- `select-all.page-refresh`: final aggregate event, selection publication, theme/checkbox updates, and synchronous subscribers.

The existing bounded background trace writer reports milliseconds, parent IDs and UI-thread state without paths or filenames. Disabled tracing uses the existing no-op scope. Fully selected repeat invocations have only the outer scope. Compare before/after on the same machine with 1k, 5k and 10k items, keeping grouping, viewport, layout and preview settings fixed; collect several warm runs and report medians. A dominant quadratic mutation phase identifies remaining Uno work; a reduced refresh phase validates this app-side fix. No timings have been collected here for the app-side change itself.

### Measured (2026-12-02, Uno fork wayland.9 cohort)

Headless LinuxFiles Details view, 10,003 items, software rendering, from [MemerGamer/uno#3](https://github.com/MemerGamer/uno/pull/3) (`ContainerFromItem` index check plus selection-copy avoidance; packages 6.7.135-wayland.9):

- Warm select-all: 670 and 677 ms before, 347 and 283 ms after — median **674 → 315 ms**. Median `select-all.control-mutation` fell 634 → 292 ms.
- First (cold) invocation: 872 → 604 ms.
- Two clear-and-reselect cycles ended with all 10,003 items selected.
- In a separate sampled baseline, `ContainerFromItem` accounted for ~246 ms inclusive, `ListViewBase.OnSelectionChanged` 176 ms and `List.AddRange` 60 ms (overlapping).

The per-add event cadence is preserved (direct item changes, as documented by Microsoft); Uno no longer pays the unguarded backing lookup per add. Native WinUI runtime parity remains unverified.

### Measured (2026-12-08, fork bulk range APIs, 6.7.135-wayland.11)

With the fork bulk selection APIs merged ([MemerGamer/uno#13](https://github.com/MemerGamer/uno/pull/13), packages 6.7.135-wayland.11), select-all calls `ListViewBase.SelectAll()` and invert selection resolves contiguous index windows through `SelectRange`/`DeselectRange` (see `BaseGroupableLayoutPage`). Headless benchmark from PR #273's workflow (`benchmark-select-all.yml`), 10,003 items, Details view, software rendering; local cohort on the Ryzen 7 5800X, CI cohort on ubuntu-24.04 runners.

- Warm select-all: **15.0 ms local / 21.9 ms CI warm median** (cold 32.2 local / 40.2 CI). The wayland.9 cohort's 292 ms median `select-all.control-mutation` shrank to 1.9 ms local / 3.1 ms CI: the per-item `SelectedItems` mutation phase is gone, confirming the single-pass `SelectAll()` prediction above.
- Warm clear-selection (Details header checkbox off): **~391 ms local / ~460 ms CI warm median** (cold 397.4 local / 498.4 CI), i.e. the "~430 ms" cost of `SelectedItems.Clear()` reported with the 10k benchmark. Clearing lagged selection by orders of magnitude and was the slowest selection operation.
- Invert selection: no records — the toolbar flyout item was permanently disabled on Linux (see below), so the operation could not be invoked.

### HasItem fix and bulk clear (2026-12-08, `fix/invert-and-clear-selection`)

Two defects found by the benchmark cohort above, both fixed on the branch this document accompanies:

1. **Invert selection always disabled on Linux.** `ToolbarViewModel.HasItem` was only set by `View_VectorChanged`, but the Linux lists bind the observable source directly (`BaseLayoutPage.LayoutItemsSource`, see the `LINUX-TODO(listing)` note), so that event never fires and `InvertSelectionAction.IsExecutable` stayed false. `BaseLayoutPage` now tracks `HasItem` from the bound source's own `CollectionChanged` (dispatched to the UI thread); `View_VectorChanged` remains as a fallback. This also un-gates every other command keyed on `IContentPageContext.HasItem` (clear selection via the toolbar is gated on selection state, select all is unaffected).
2. **Clearing a 10k selection cost ~430 ms.** `ItemManipulationModel_ClearSelectionInvoked` fell through to `SelectedItems.Clear()`. In Multiple/Extended mode it now deselects the flat item space in one pass with `DeselectRange(new ItemIndexRange(0, (uint)count))` under the same suppression guard the select-all/invert bulk paths use (PR #266); Single/None keep the per-item mutation.

Local cohort, same harness as the 2026-12-08 baseline above (before on `main`, after on the fix branch, same machine, same session layout):

- Clear-selection warm median: **391.1 → 60.7 ms** (cold 397.4 → 79.7); `clear-selection.control-mutation` warm median 3.6 ms — the one-pass `DeselectRange` cut the dominant phase ~6.4×.
- Invert selection: enabled in the flyout (screenshot proof in the PR); first invocation 61.0 ms (deselect 10,003), warm (none → all) 16.2 ms. SelectRange in the select direction matches the 15 ms select-all pass.
- Warm select-all unchanged: 15.0 → 15.2 ms median (within noise).
- CI cohort (run 47940926010 on `bench/invert-clear`): clear-selection **460.4 → 52.2 ms warm median** (cold 498.4 → 70.3), invert-selection enabled and measured — cold 46.7 ms (deselect 10,003), warm 38.4 ms (none → all) — and warm select-all 16.7 ms against the 21.9 ms before-cohort (single-runner runs, treat the delta as instance variance; `clear-selection.control-mutation` warm median 4.7 ms).
- Checks: `dotnet build src/Files.App -f net10.0-desktop` clean; `Files.Platform.Tests` 1,678 passed / 0 failed / 12 skipped (direct DLL execution; `dotnet test` handshake still blocked by the sandbox named-pipe denial).

### Official Uno 7.2: one-notification replacement (2026-12-11, `perf/select-all-official-uno`)

PR #302 made select-all correct on official Uno (7.2.0-dev.4) and removed the O(n²) items-source scans with `BeginIndexLookup`, but the CI warm median stayed at ~130 ms against the fork's ~22 ms. The remaining cost sits inside Uno's `ListViewBase.OnSelectedItemsCollectionChanged`, which runs per `SelectedItems` mutation:

- `_oldSelectedItems.Clear(); _oldSelectedItems.AddRange(SelectedItems)` re-copies the whole selection on every add — O(selection) per add, O(n²/2) reference copies in total (~5·10⁷ at 10k items);
- `TryUpdateSelectorItemIsSelected` and the internal `OnSelectionChanged` handler resolve a `ContainerFromItem`/`ContainerFromIndex` per changed item, and Uno's `ContainerFromIndexInner` scans the materialized containers linearly;
- one public `SelectionChanged` dispatch per item.

With the index lookup open the app-side `Contains`/`IndexOf` are O(1), so the per-item path has no way left to win: ~87 ms of the ~102–159 ms CI warm medians (runs 48802190815, 48811007101) were the mutation phase.

The `SelectedItemsBatch` helper replaces the whole list with one collection notification. It fills the ObservableCollection's underlying list directly (bypassing the per-item notifications) and raises the stored `CollectionChanged` delegates exactly once, with `Add`/`Remove`/`Replace` args describing only the realized containers' items — Uno's handler derives its container bookkeeping from the notification's items, not from the collection, and unrealized items have no container to update; they are picked up by container preparation when scrolled into view. Select-all and invert route through it on official Uno (`ApplyBulkSelection` in `BaseGroupableLayoutPage`), and clear on official Uno now also routes there instead of `SelectedItems.Clear()`, whose single Reset walked every removed item for container lookups. The fork's `SelectAll`/`DeselectRange`/`SelectRange` paths are untouched, `Single`/`None` modes keep the per-item mutation, and `Begin()` returns null (callers fall back per item) unless the framework internals resolve and the ListViewBase subscription is found.

Two pitfalls found and fixed while building this:

1. `Collection<T>` declares its inner list as `IList<T>` (holding `List<T>` at runtime); matching on `List<T>` rejected the field and silently disabled the fast path (fail-safe, caught by tests).
2. `IList<object>` does not implement the non-generic `IList`, so `new NotifyCollectionChangedEventArgs(Add, IList<object>)` silently binds to the single-item `(action, object?)` overload — the whole list reached the subscriber wrapped as ONE changed item, which Uno's handler then filtered out. `Complete` materializes `object[]` snapshots, which bind to the multi-item overloads.

### Measured (2026-12-11, official Uno 7.2 CI pair)

Same-window benchmark pair (`benchmark-select-all.yml`), 10,003 items, Details view, Xvfb, ubuntu-24.04; warm medians in ms (cold in parentheses). Runner instances differ between the two runs of a pair; only same-window pairs are compared.

| Metric | `main` af8ea56f8 (run 48811007101) | this branch 844d2aac5 (run 48811063105) |
|---|---|---|
| select-all | 158.6 (211.4) | **25.3 (32.5)** |
| select-all.control-mutation | 141.7 (189.3) | **4.8 (8.1)** |
| select-all.page-refresh | 13.8 (19.4) | 18.0 (21.6) |
| clear-selection | 131.1 (189.5) | **48.7 (92.7)** |
| clear-selection.control-mutation | 95.3 (117.0) | **6.0 (7.3)** |
| invert-selection (warm) | 146.0 | **27.7** |

Warm select-all drops ~6.3× to 25.3 ms — within noise of the fork's native range APIs (~21.9 ms CI, measured 2026-12-08). The mutation phase falls from 141.7 ms to 4.8 ms; what remains is the page refresh (checkbox/theme pass over realized children, status bar, toolbar publication), which is O(realized) and unchanged by design. Clear-selection lands at 48.7 ms against the fork's one-pass `DeselectRange` (~52.2 ms CI), invert at 27.7 ms against the fork's 38.4 ms.

Correctness in the same runs: screenshots after the cold Ctrl+A, nine warm header-checkbox cycles and both invert invocations show the Details header checkbox checked, every realized row selected, `10003 items selected` in the status bar, an empty selection after inverting away, and all 10,003 items selected again after inverting back. `Files.Platform.Tests` gains `SelectedItemsBatchTests` (9 tests, all passing on CI via the new `validate-platform-tests` job); the only failures in that job are 3 pre-existing sandbox tests expecting `bwrap`, which the runner does not provide and which are untouched by this change.

## Headless verification and screenshots

On a machine that can run Uno desktop:

1. Build `src/Files.App` for `net10.0-desktop` using `-m:1 /nodeReuse:false`. Create a temporary seed script for `FILES_SANDBOX_SEED` that receives the throwaway home as its first argument and creates 10,000 synthetic files in its Documents directory (repeat with 1k/5k). Never seed the real home.
2. Run `FILES_TRACE=1 FILES_SANDBOX_SEED=/tmp/select-all-seed.sh scripts/linux/headless-run.sh -s 90 -o /tmp/select-all-details -a /tmp/select-all-actions.txt`. Use a fresh output directory for each layout. Keep the default throwaway home and private Xvfb display; do not set FILES_REAL_HOME.
3. In the actions file, navigate to the seeded Documents folder using private-display xdotool input, wait until the item count reaches 10,000, choose Details/Grid/List using the layout menu, focus the file area, then `shot before`, `key ctrl+a`, wait for completion, and `shot selected`. Inspect count, checkbox state and row/icon highlighting. In Details also test the header checkbox. Enable the info pane for a repeat and confirm final multi-selection state.
4. Scroll to the end and `shot selected-end` to check newly realized checkbox state; clear selection and `shot cleared`. Repeat from a partial selection, repeat Ctrl+A when all selected, and test grouped folders (headers must remain unselected). Check individual select/deselect and rectangle selection after the bulk operation. Record trace lines from the output app log and inspect every screenshot before sharing.
5. Repeat identical steps before/after the patch; screenshots establish correctness, trace phases establish synchronous timing. The runner cleans up its app/display processes. Keep screenshots, logs and throwaway homes outside Git.

## Checks in this sandbox

- `dotnet build tests/Files.Platform.Tests -m:1 /nodeReuse:false`: passed, no warnings/errors.
- `dotnet test --project tests/Files.Platform.Tests/Files.Platform.Tests.csproj --no-build -m:1 /nodeReuse:false`: blocked by named-pipe socket permission denial.
- Direct execution of the built test DLL: 1,208 passed, 13 failed, 41 skipped (1,262 total). Output included Xvfb socket permission failures and a trusted native-directory failure; these checks do not cover the modified Uno layout code.
- Desktop build/run, screenshots and performance measurements were not performed. Reference searches and diff/line-ending checks supplement inspection, but do not replace desktop compilation and headless verification.
