# Fixing the overlay after a Slay the Spire 2 update

Almost everything a game patch can break lives in **one data file**:
[`src/RouteTheSpire2.Core/bind.manifest.json`](../src/RouteTheSpire2.Core/bind.manifest.json).
It's shipped next to the installed `RouteTheSpire2.exe`, so a fix can be a JSON edit — no
rebuild required (and a hotfix can be pushed to users without a new installer).

> **Best reference for the game's current internals:** a full **decompiled C# source tree** of
> the installed game lives in the sibling mod project at
> `../SlayTheSpire2Gauntlet/decompiled/` (`sts2/` = the game, one file per type foldered by
> namespace). Class names, field names, node names, and save-file JSON field names can all be
> confirmed directly against real C# source there. Last audited: game v0.115.0
> (Godot 4.5.1, .NET 9.0.7).

## First step: diagnose

Run the diagnostic (works with the game closed for the save graph; attach live for the reader):

```bash
dotnet run --project tools/RouteTheSpire2.Diag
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
| Nothing drawn in co-op, log says `NET ROLE: Unknown` | The net services were renamed → update `netRoles` / `classes.runManager`. Confirm with `grep -rn 'class Net.*GameService' ../SlayTheSpire2Gauntlet/decompiled/sts2`. |
| `RUN SOURCE DIVERGENCE` in the log | The heap reader drifted. The message names the first difference (node count / a node's type / its edges / position / party). Check the `mapPoint*` and `run*` entries in `fields`, and `mapPointTypeNames` against `MapPointType.cs`. |
| Wrong room letters, memory source only | `mapPointTypeNames` is indexed by enum ORDINAL — a patch inserting a `MapPointType` member shifts every later entry. |
| Client draws nothing, `memory : (nothing observed)` in Diag | Either you are not in a run yet or `runState` / `mapPointModel` / `mapPointCoord` were renamed. |
| Overlay uses a lot of CPU during a run | `fields.mapPointDictionary` was renamed, so every refresh falls back to a full heap scan. |
| Co-op route drawn for the wrong map | The co-op save name changed → check `RunSaveManager.multiplayerRunSaveFileName` and update `SaveLocator.MultiplayerFileName`. |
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
(`tests/RouteTheSpire2.Core.Tests`, 28 cases ported from the original Node routing oracle).

## Where run state comes from

The overlay observes the run through an `IRunSource` (`src/RouteTheSpire2.Core/Runs/`). A
source does two things that must stay together: it produces a `RunObservation` (map graph,
current position, party), and it names the on-screen map points. Routing is NOT a source
concern — every source funnels through `Router.Route`, so sources differ in what they
observe, never in how a route is chosen.

```
              ┌─ SaveFileRunSource   JSON → observation; screen join by GEOMETRY bijection
IRunSource ───┤
              └─ MemoryRunSource     heap → observation; screen join by the wrapper's OWN MODEL
                     │
              RunObservation { Points, CurrentKey, Party }
                     │
              Router.Route(observation, weights) → RunGraph → MapDiscovery → Snapshot
```

`MemoryRunSource` reads the graph from the on-screen `N*MapPoint` wrappers, taken from
`NMapScreen._mapPointDictionary` (the game refills it on every map change; a heap scan would also
find the previous act's wrappers until they are collected). Each wrapper exposes the
`MapPoint` model it was built from (`coord`, `PointType`, `Children`), so the nodes *are* the
screen. Position comes from `RunState._visitedMapCoords` (last entry — the same rule the save
uses) and the party from `RunState._players` → `Player._gold` / `Player.Creature._currentHp`.
It emits the same `"col,row"` keys the save does, which is what makes the two comparable.

### Migrating to memory-only

`RunSourceSelector` runs in `SaveWithMemoryValidation`: the save stays authoritative wherever
it exists, the heap is read alongside purely to be compared, and roles the save cannot serve
(a joined co-op client) are served by the heap. **A joined client's route can never be checked
against a save, because none exists** — so it is checked where checking is possible.

To finish the migration:

1. Run `dotnet run --project tools/RouteTheSpire2.Diag` **in singleplayer and while hosting**,
   with the map open. Look for `RUN SOURCES: ... -> AGREE`.
2. Play some real runs; the engine log reports `RUN SOURCE: heap and save agree` once, and any
   `RUN SOURCE DIVERGENCE (save vs memory): <what differs>` as it happens.
3. When no divergence appears across acts 1–3, switch the mode in `GameEngine`'s constructor to
   `RunSourceMode.MemoryOnly`, then delete `SaveFileRunSource`, `SaveLocator`, `SaveGraph` and
   their tests.

Known deliberate asymmetries the comparison already accounts for: the save omits `second_boss`,
so `MemoryRunSource` drops the second boss that Double Boss ascension adds; party ORDER is not
guaranteed to match, so only the routing-relevant minima are compared; and HP/gold lag in the save
while a room is in progress, so on their own they are not logged as a divergence.

> **Note:** `GetObjects` in `ClrMdReader` is the ONE place the reader depends on .NET runtime
> internals (`List<T>._items/_size`, `HashSet<T>` and `Dictionary<K,V>` `_entries/_count`) rather than the game's own
> field names. It is the first thing to re-check after a **.NET** bump, as opposed to a game patch.

## Save file location & format

The engine auto-detects the active run under `%APPDATA%\SlayTheSpire2\steam` (handling the
active Steam account and vanilla vs modded profiles automatically). **There are two run-save
files**, and the game picks between them by net role (`RunSaveManager`):

| Net role | File written | Overlay behaviour |
|---|---|---|
| Singleplayer | `current_run.save` | routes from that file |
| **Host** (co-op) | **`current_run_mp.save`** | routes from that file |
| **Client** (joined co-op) | **none — the game writes no save** | routes from the live run state |
| Replay | none | routes from the live run state |

`RunSaveManager.SaveRun` returns early unless the peer is Singleplayer or Host, so a joined
client has nothing on disk. The engine reads the role from the concrete class of
`RunManager.Instance.NetService` (mapped in `netRoles`) and then *requires* the matching file —
"whichever save is freshest" would otherwise let a leftover single-player save win during a
co-op run and draw a confident route over an entirely different map. Roles that write no save
are served by `MemoryRunSource` and never by a file.

The parser (`SaveGraph.BuildGraph`) reads:

```
acts[current_act_index].saved_map.points[] → { coord{col,row}, children[], type }
acts[current_act_index].saved_map.boss / .start
players[] → { current_hp, max_hp, gold }     (route on the party minimum)
visited_map_coords[]  (last entry = current position)
```

If that shape changes, `SaveGraphTests` will flag it and the fix is in `SaveGraph`.
