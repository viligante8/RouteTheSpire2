# STS2 Path Overlay

A transparent, click-through in-game overlay for **Slay the Spire 2** that draws the
**optimal route** through each act's map — gold circles + a connecting line — computed from
configurable room-type weights, with two smart-routing features (gold-aware shops and a
low-HP defensive reroute). It reads the game's own save file and process memory locally; it
does **not** modify any game files.

> ⚠️ **Status: mid-migration.** This project is being rebuilt from a Node.js + PowerShell
> prototype into a single, self-contained **.NET 9 desktop app** with its own memory reader
> (no third-party dependency), a modern WPF UI, and a CI release pipeline. The .NET solution
> builds and its routing logic is fully unit-tested; the native memory reader still needs
> live calibration before the overlay draws in-game. See **[PROGRESS.md](PROGRESS.md)** for
> exactly what works today and what's left.

_Unofficial fan project — not affiliated with or endorsed by Mega Crit._

## Install (once released)

1. Go to the repo's **Releases** page.
2. Download **`Sts2Overlay-Setup-x.y.z.exe`** (easy installer) or the **portable zip**
   (`Sts2Overlay-portable-x.y.z.zip`, no install — just unzip and run `Sts2Overlay.exe`).
3. Run it. A gold-circle icon appears in the system tray. Nothing else to install — no Node,
   no .NET, no Untapped Companion.

Requirements: **Windows 10/11 (x64)** and Slay the Spire 2 (Steam).

## Use

- Launch the overlay once; it survives game restarts and reattaches automatically.
- Open the in-game **map** → the optimal path is drawn. Overlay elements show only while the
  game is the focused window; alt-tab away and they hide.
- **Tray menu** (right-click the gold icon): Settings, Overlay enabled, Engine log,
  Dump scene tree, Exit. Double-click the icon for Settings.
- **Settings**: path colour, defensive-reroute colour, line width, circle size, opacity,
  room-type letters, per-room weights, gold-aware shop weighting, low-HP defensive reroute,
  and Reset to defaults.

### Smart routing

- **Gold-aware shop weight** — scales the shop's value 0→1 by your current gold, so a broke
  run stops detouring to shops. No income prediction; the path recomputes every room.
- **Low-HP defensive reroute** — as party HP falls, weights lerp toward a survival set
  (campfires dominate, elites become strongly negative) and the path recomputes; the line
  turns the defensive colour so a colour flip = "now playing it safe". Co-op routes on the
  most-conservative party member (lowest HP%, lowest gold).

## How it works

```
Slay the Spire 2 (Godot 4 + .NET CoreCLR)
        │  process-memory reads (ClrMD for managed objects;
        │  raw ReadProcessMemory for native Godot Control/Node)
        ▼
Sts2Overlay.Core  ── engine ──▶ Snapshot ──▶ Sts2Overlay.App (WPF)
   • save file → optimal path (DAG max-sum DP)   • transparent, click-through overlay
   • window/focus, map-point screen positions     • system-tray app + settings
   • HUD clip rect, covered-screen detection      • draws path/circles/letters (zoom-synced)
        ▲
   current_run.save (map graph + your position + weights)
```

A map point's screen position is computed by **summing local Godot Control offsets up the
parent chain** every frame (never the stale cached global transform), which is why drawings
stay glued to the map while scrolling.

## Build from source

```bash
dotnet build Sts2Overlay.sln -c Release
dotnet test tests/Sts2Overlay.Core.Tests/Sts2Overlay.Core.Tests.csproj   # 28 tests
dotnet run  --project tools/Sts2Overlay.Diag                             # offline save-graph dump
dotnet publish src/Sts2Overlay.App/Sts2Overlay.App.csproj -c Release -o publish
```

- **[PROGRESS.md](PROGRESS.md)** — migration status, architecture, and the remaining work.
- **[docs/MAINTENANCE.md](docs/MAINTENANCE.md)** — fixing the overlay after a Slay the Spire 2
  game patch (it's almost always a one-line edit to `bind.manifest.json`).
- **[the rewrite plan (untracked)](the rewrite plan (untracked))** — the
  full design/plan for the rewrite.
- Third-party components: **[THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md)**. Licensed MIT
  (**[LICENSE](LICENSE)**).

### Releases are automated

Cutting a release is a one-line change: bump the **`VERSION`** file in a PR. On merge to
master, CI builds the installer + portable zip and publishes a tagged GitHub Release
(installer / standalone / source). Merges that don't change `VERSION` don't create a release.

## Legacy prototype

The original Node.js engine (`overlay.mjs`) + PowerShell tray (`render.ps1`) is still in the
repo during migration and remains the reference for behavior parity. It depends on the
proprietary Untapped/HearthSim native modules and is **not distributable** — it will be removed
once the .NET reader reaches parity (see PROGRESS.md, Stage 8).
