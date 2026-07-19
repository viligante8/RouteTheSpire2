# Pure-.NET rewrite — progress & status

Tracks the migration of this overlay from **Node.js engine + PowerShell renderer** to a
single **self-contained .NET 9 desktop app** with its own memory reader (no HearthSim /
Untapped dependency), a modern WPF UI, resilience to game patches, and a CI pipeline that
builds an installer and cuts GitHub Releases. Full design rationale in
`the rewrite plan (untracked)`.

**SHIPPED 2026-07-18: `v0.1.0` released.** `dotnet-rewrite` was merged as **`main`** (now the
repo default branch on `github.com/viligante8/RouteTheSpire2`, history scrubbed of the
proprietary binaries), and the Release workflow's first run went green end-to-end: installer
(`RouteTheSpire2-Setup-0.1.0.exe`) + portable zip + source are on the Releases page. In-game
verification passed (path draws + tracks while scrolling, header clip, deck-screen hide,
PATH button, fly-out settings drawer). The old Node+PowerShell stack (and the proprietary
`vendor/` binaries) is gone; behavior is preserved by the ported unit tests and the retained
`harness/golden/` fixtures.

## Why

The original Node/PowerShell overlay worked, but couldn't be distributed: every memory read went
through HearthSim's proprietary, `UNLICENSED` `untapped-scry.node` (see `vendor/NOTICE.md`),
and it also requires Node on PATH and hardcodes the author's Steam ID. The rewrite makes the
build legally shippable (own ClrMD-based reader), zero-external-dependency (self-contained
single-file), maintainable (WPF/MVVM), and patch-resilient (externalized binding manifest).

## Architecture

```
RouteTheSpire2.sln  (net9.0-windows)
├─ src/RouteTheSpire2.Core   — no UI: reader seam, engine, routing, save parsing, config, BIND
├─ src/RouteTheSpire2.App    — WPF overlay + WinForms tray + settings; single-file WinExe
├─ tests/RouteTheSpire2.Core.Tests — 28 tests, the no-regression gate
└─ tools/RouteTheSpire2.Diag — offline save-graph dump + live reader probe (harness entry)
```

The old three-process HTTP design collapses into one process: `GameEngine.Poll()` produces
a `Snapshot` that the WPF `OverlayWindow`/`OverlayRenderer` draws directly.

## Status by stage

| Stage | What | State |
|---|---|---|
| 0 | Solution skeleton, VERSION, LICENSE, CI build/test | ✅ Done |
| 2 | Pure-logic port (routing, save graph, config, geometry) + unit tests | ✅ Done — 28 tests green |
| — | Reader **seam** (`IGameReader`), Snapshot, BIND manifest, GameEngine | ✅ Done — builds |
| 3 | WPF overlay window + renderer + tray + settings + bootstrap | ✅ Done — builds; **runtime not yet driven against the live game** |
| 6 | Self-contained single-file publish + Inno Setup installer + portable zip | ✅ Done — publish verified locally (~172 MB exe) |
| 7 | CI: version-file-driven release (installer + zip + source) | ✅ Done — workflows written, not yet run in Actions |
| **1a** | **Clean-room reader — managed (ClrMD) half** | ✅ **Verified live** (see below) |
| **1b** | **Clean-room reader — native Godot offsets + discovery** | ✅ **Verified live end-to-end** (see below) |
| — | `MapDiscovery` wired into `GameEngine.Poll` (two-phase, throttled) | ✅ Done — snapshot produces correct on-path nodes |
| 4 | Resilience: version auto-detect, manifest self-update, `/dump` port | 🚧 Manifest + self-diagnosis scaffolded; auto-detect/self-update pending |
| 8 | Delete Node/PowerShell/`vendor/` | ✅ Done — removed on this branch (golden fixtures kept) |

## What works today

- **All pure logic is ported and unit-tested** to behave identically to the Node engine
  (`RoutingTests` mirrors the original Node routing oracle case-for-case; plus config/save/geometry).
- The app **builds, publishes to a single self-contained exe, and runs the tray + poll loop**.
- With no game running (or an uncalibrated reader) it **degrades cleanly**: resolves the
  active run's optimal path from the save file, but draws nothing (needs on-screen positions).
- `RouteTheSpire2.Diag` prints the resolved save graph offline — useful with the game closed.

## Live-verified: the managed reader works (Stage 1a) ✅

Run against a live game on the map (`RouteTheSpire2.Diag`), the clean-room ClrMD reader attached
to the CoreCLR process and resolved the **entire managed navigation path by name** — no
HearthSim code, no hardcoded addresses:

```
CLASS NGame              → MegaCrit.Sts2.Core.Nodes.NGame
  .Instance              → NGame              (static auto-property backing field)
  .NativePtr             → 0x1AA75F709A0      (.NET → native pointer bridge works)
  .RootSceneContainer    → NSceneContainer
  ._currentScene         → NRun               (in a run)
  GlobalUi               → NGlobalUi          (read off the scene, NRun.Instance.GlobalUi)
  GlobalUi.MapScreen     → NMapScreen
  MapScreen.IsOpen       → True               ← map-open detection: 100% managed, no offsets
  MapScreen.NativePtr    → 0x1AA6B909850      ← native root for the map-point walk
```

So `GetClass`, static + instance field reads (incl. auto-property backing fields), nested
object navigation, bool/pointer reads, and the native-pointer bridge are all proven on the
real game. Map-open / covered-screen / run-state detection need **no** native offsets.

## Stage 1b — native offsets calibrated + discovery verified LIVE ✅

The clean-room reader is **done and proven end-to-end** (`RouteTheSpire2.Diag`, game on the
map). Method: reach map-point wrappers via the ClrMD **managed heap** (`EnumerateManaged` finds
all `N*MapPoint` objects), read each one's native `Control` pointer, and calibrate offsets by
anchoring on known geometry — no reverse-engineering of any third-party binary.

Calibrated offsets, in `bind.manifest.json → godotOffsets["4.5.1"]` (build 23811903 / Godot 4.5.1):
- `control.positionX = 1208 (0x4B8)`, `positionY = 1212` — per-point local position (a
  contiguous Godot `Rect2`; exactly what `sumToRoot` sums up the parent chain).
- `control.sizeX = 1216 (0x4C0)`, `sizeY = 1220` — 56×56 (constant; the calibration anchor).
- `node.parent = 296 (0x128)` — found definitively: the offset whose upward walk from a map
  point reaches the `MapScreen` native node (point → Points → TheMap → MapScreen, 3 hops).

The heap-enumeration approach **needs no native tree walk**, so `control.visible` /
`node.name` / `childrenPtr` / `childrenCount` are unused and stay null; `IsCalibrated` now
requires only what the discovery uses (Control position/size + Node.parent).

**Verified two ways, live:**
1. `sumToRoot` positions for **all** map points, fed through the geometry coord-assignment,
   reproduce the save-graph rows exactly — `61/61 coords assigned, rows match` ✅.
2. The full `GameEngine.Poll` pipeline (managed nav → `MapDiscovery` → `Snapshot`) returns
   `mapOpen=True` with the correct **on-path** nodes in path order, right coords/types/sizes
   and real screen positions.

`MapDiscovery` (in `Core/Engine`) is wired into `GameEngine.Poll` with the original two-phase
split: full heap rediscovery throttled to 500 ms, cheap raw-memory position re-reads every tick
(so no ClrMD work on the hot path).

### Feature parity restored (2026-07-18)

After a first in-game test surfaced regressions vs the original, the missing render.ps1/
overlay.mjs behaviors were ported: **covered-screen hide** (CapstoneContainer/SubmenuStack →
hide over deck/other screens), **HUD-bar clip** (NGlobalUi.TopBar rect → snapshot.ClipTop),
**smooth scroll + responsiveness** (three cadences: state nav ~100ms, heap rediscovery ~500ms,
raw position re-reads every tick, all on a **background poll thread** so the heap scan never
stutters the overlay), **DPI scaling** in the renderer + accurate zoom from the game's
SettingsSave, and the **floating PATH button** with focus-gate debounce, topmost re-assert,
and game-restart reconnect.

### Post-release polish done (2026-07-18, after the in-game re-test)

- Scroll lag: engine split into a fast render loop (raw position re-reads, no ClrMD) and a
  slow state loop (ClrMD nav + heap rediscovery) on separate threads.
- HUD clip: measured from TopBar's managed child controls (Hp/Gold/Deck/Pause/Potions
  summed to root) — NTopBar itself is a full-screen container so its own rect is useless.
- Settings: original fly-out drawer design restored (slide-in animation, cards, pill
  toggles, color swatches with picker); topmost + overlay re-assert suppressed while open.

## Pending (non-blocking)

- Version auto-detect + optional remote manifest self-update (Stage 4).
- Exclude `.pdb` files from the portable zip (harmless, ~cosmetic).

## How to work on it

```bash
dotnet build RouteTheSpire2.sln -c Release
dotnet test tests/RouteTheSpire2.Core.Tests/RouteTheSpire2.Core.Tests.csproj   # 28 green
dotnet run --project tools/RouteTheSpire2.Diag                              # save-graph dump
dotnet publish src/RouteTheSpire2.App/RouteTheSpire2.App.csproj -c Release -o publish
```

Cut a release: bump `VERSION`, merge to master → the Release workflow tags `v<version>` and
uploads the installer + portable zip. Unrelated merges don't release.
