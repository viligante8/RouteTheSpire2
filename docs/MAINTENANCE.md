# Fixing the overlay after a Slay the Spire 2 update

Almost everything a game patch can break lives in **one data file**:
[`src/Sts2Overlay.Core/bind.manifest.json`](../src/Sts2Overlay.Core/bind.manifest.json).
It's shipped next to the installed `Sts2Overlay.exe`, so a fix can be a JSON edit — no
rebuild required (and a hotfix can be pushed to users without a new installer).

> **Best reference for the game's current internals:** a full **decompiled C# source tree** of
> the installed game lives in the sibling mod project at
> `../SlayTheSpire2Gauntlet/decompiled/` (`sts2/` = the game, one file per type foldered by
> namespace). Class names, field names, node names, and save-file JSON field names can all be
> confirmed directly against real C# source there. Last audited: game build 23811903
> (Godot 4.5.1, .NET 9.0.2).

## First step: diagnose

Run the diagnostic (works with the game closed for the save graph; attach live for the reader):

```bash
dotnet run --project tools/Sts2Overlay.Diag
```

It prints the bound versions, whether the native offsets are calibrated, the resolved save
file + optimal path, and — when the game is running — whether the managed classes resolve.

## Symptom → fix (all edits in `bind.manifest.json`)

| Symptom | Fix |
|---|---|
| Diag can't attach / managed reads fail after a runtime bump | Update `godotVersion` / `dotnetVersion`. |
| `CLASS …NGame: NOT FOUND` (or NRun / SettingsSave) | A class was renamed → update `classes.game` / `classes.runScene` / `classes.settings`. Confirm with `grep -rn 'class <Name>' ../SlayTheSpire2Gauntlet/decompiled/sts2`. |
| Map opens but nothing drawn | Container node names changed → `nodes.theMap` / `nodes.points`, or the map-point class regex `classes.mapPointRegex`. |
| Wrong rooms circled / path misaligned | Coordinate mapping broke → extend `coordCandidates` / `colRowPairs` (the reader also has a geometry fallback that clusters points into rows). |
| Drawings overlap the top HUD bar | Tune `hudBar` (a full-width visible control near y=0, height 40–300 px). |
| Overlay never appears | Game window renamed → `window.class` / `window.title`. |
| Covered screens (deck view) show the map overlay | `fields.capstoneContainer` / `currentCapstone` / `submenuStack` / `submenuInner` / `submenuList` / `listSize`. |

## Native Godot offsets (the version-sensitive part)

`godotOffsets["<godotVersion>"]` holds the byte offsets of the native `Control` and `Node`
struct fields the reader reads. **Derive these from Godot's MIT C++ source for the matching
version** — never by reverse-engineering a third-party binary. When they're `null`
(placeholders), the overlay resolves the optimal path from the save but can't draw on-screen
positions. After filling them, **gate against the golden fixtures** (below) before shipping.

## The no-regression gate

`harness/golden/` holds snapshots captured from the known-good stack (noise floor 0). Any
reader change must reproduce them: discrete fields exact, positions within float-eps. The
pure routing/parsing logic is separately pinned by `dotnet test`
(`tests/Sts2Overlay.Core.Tests`, 28 cases mirroring `harness/test-routing.mjs`). Never delete
the legacy Node/PowerShell stack until the live reader passes this gate.

## Save file location & format

The engine auto-detects the active run: the most-recently-modified `current_run.save` anywhere
under `%APPDATA%\SlayTheSpire2\steam` (handles the active Steam account and vanilla vs modded
profiles automatically). The parser (`SaveGraph.BuildGraph`) reads:

```
acts[current_act_index].saved_map.points[] → { coord{col,row}, children[], type }
acts[current_act_index].saved_map.boss / .start
players[] → { current_hp, max_hp, gold }     (route on the party minimum)
visited_map_coords[]  (last entry = current position)
```

If that shape changes, `SaveGraphTests` will flag it and the fix is in `SaveGraph`.
