# STS2 Map Path Overlay

Transparent in-game overlay for **Slay the Spire 2** that draws the optimal
route through the act map (gold circles + line), computed from configurable
room-type weights. Original work; the *techniques* were learned by studying how
the Untapped.gg Companion overlay works, but no code was copied.

![architecture](#architecture)

## How it works

```
SlayTheSpire2.exe (Godot 4 + .NET)
     │ process-memory reads (untapped-scry native module, borrowed from
     │ the installed Untapped.gg Companion)
     ▼
overlay.mjs  (Node.js "engine")            current_run.save (plain JSON)
     │ • is the map open/visible?           │ • map graph: room types + edges
     │ • map point screen positions         │ • visited coords = your position
     │   (live, scroll-accurate)            │ • + weights.json
     │ • HUD bar rect (for clipping)        │   → optimal path (DAG max-sum DP)
     │ • game window focus                  │
     └───────────────┬─────────────────────┘
                     ▼
        HTTP 127.0.0.1:19999/positions   (JSON, rate = game's fps_limit)
                     ▼
render.ps1  (PowerShell tray app)
     • transparent, click-through, never-focused overlay window (GDI+)
     • floating "PATH" settings button (right edge, only while map open)
     • system tray icon: settings, enable toggle, logs, exit
     • starts/kills/restarts the engine automatically
```

Key technique: a node's screen position is computed by **summing local Godot
Control offsets up the parent chain** every frame — never Godot's cached global
transform (it goes stale). The map's scroll container offset is part of that
sum, which is why drawings stay glued to the map while scrolling.

Performance: the poll/frame rate follows the game's `fps_limit` from
`settings.save` (hot-reloaded). To afford 144 Hz, the expensive full map scan
(class names, coordinates, graph merge) runs only every 500 ms; the per-tick
work is just re-reading parent-chain offsets of the ~16 cached path nodes.
The renderer calls `timeBeginPeriod(1)` — without it, Windows' 15.6 ms sleep
granularity would cap the frame rate at ~64 fps.

## Requirements

- Windows, Node.js on PATH
- **Untapped.gg Companion installed** (we load two native modules from its
  install directory — see `PATHS` in `overlay.mjs`). It does not need to be
  running.
- Slay the Spire 2 (Steam)

## Running

Double-click **`launch.vbs`**. No windows appear; a gold-circle icon shows up
in the system tray. Start it once — it survives game restarts (the engine is
reattached automatically when the game reappears).

- Open the in-game map → optimal path is drawn.
- **PATH** button (right edge, only while map is open) or double-click the
  tray icon → settings: enable, path color, line width, circle size, opacity,
  room-type letters, and path weights.
- Tray right-click → Settings / Overlay enabled / Engine log / Renderer log / Exit.

`launch.cmd` does the same thing, just with a brief console confirmation.

## Files

| File | Role |
|---|---|
| `overlay.mjs` | Engine: memory reads + pathfinding + HTTP server |
| `render.ps1` | Tray app: overlay window, settings UI, engine lifecycle |
| `launch.vbs` | Silent launcher (use this) |
| `launch.cmd` | Same, with console feedback |
| `weights.json` | Path weights (edited by the settings UI; hand-editable, hot-reloads) |
| `settings.json` | Renderer settings (created at runtime; gitignored) |

Weights note: `treasure` is intentionally weight 0 and hidden from the UI —
chests are guaranteed, on every route, always on the same floor, so a treasure
weight can never change the route choice.

## Logs

| Log | Path |
|---|---|
| Engine | `%LOCALAPPDATA%\Temp\sts2overlay\clone-debug.log` |
| Renderer | `%LOCALAPPDATA%\Temp\sts2overlay\render-debug.log` |

Both are reachable from the tray menu.

---

# Fixing after a game update

Everything expected to break lives in **one block**: `BIND` at the top of
`overlay.mjs`. Work through the symptoms below; after each fix, exit the tray
app and rerun `launch.vbs`.

### Symptom: engine log stops after `Scry connected` (no `Engines ready`)

The game's Godot/.NET versions changed. Update `BIND.godotVersion` /
`BIND.dotnetVersion`.

**Finding new engine versions:** the Untapped Companion updates fast after
game patches; steal the numbers from their app:

```powershell
npx @electron/asar extract "$env:LOCALAPPDATA\Programs\untapped-companion\resources\app.asar" $env:TEMP\ut-asar
Select-String -Path $env:TEMP\ut-asar\dist\renderer\assets\ScryIpcHandler*.js -Pattern 'getGodotEngine\("([^"]+)","([^"]+)"'
```

### Symptom: `SCENE:` never shows `...NRun`, or `game class null` errors

A class was renamed. Check `BIND.classes` (`NGame`, `NRun`, `SettingsSave`).
Untapped's extracted `ScryIpcHandler*.js` (same extraction as above) contains
all class name strings — search for the old name to find its replacement.

### Symptom: map opens but nothing is drawn

1. **Rediscover the map tree.** With the game on the map screen:
   ```powershell
   Invoke-WebRequest http://127.0.0.1:19999/dump
   ```
   then open the map and read the `MAPTREE ...` lines in the engine log.
   Each line: `name [dotnet class] pos size visible`.
2. Compare against `BIND`:
   - `BIND.nodes.theMap` / `BIND.nodes.points` — container node names
     (`TheMap`, `Points` today).
   - `BIND.classes.mapPoint` — regex matching travel-point class names
     (`...Screens.Map.NNormalMapPoint` etc.).
3. `GRAPH: 0 pts` in the log instead? The save file format changed — see below.

### Symptom: wrong rooms circled / path misaligned

Coordinate mapping broke. Check the log:
- `COORD FIELD: <field>` — field probing works; if the field was renamed,
  extend `BIND.coordCandidates`.
- `COORD FIELD: none found — geometry matching` + `geom: N clusters vs M rows`
  errors — the y-clustering failed (row spacing changed?). Tune the `60` px
  tolerance in `assignCoordsByGeometry`, or better, find the real coord field
  from a `/dump` and add it to `BIND.coordCandidates`.

### Symptom: drawings overlap the top HUD bar (or clip too much)

Tune `BIND.hudBar` (heuristic: full-width visible control near y=0, height
40–300 px). The chosen control is logged once as `HUD BAR: <name> ...`.

### Symptom: overlay never appears at all

- Game window renamed? `BIND.window` (`class: "Engine"`, `title: "Slay the
  Spire 2"`).
- Untapped Companion updated its layout? Re-check `PATHS.scry` / `PATHS.win32`
  still exist on disk.
- Steam profile/save path changed? `PATHS.save`.

### Symptom: map overlay shows over the deck view / other screens

Covered-screen detection reads `GlobalUi.CapstoneContainer.CurrentCapstoneScreen`
and `GlobalUi.SubmenuStack.Stack._submenus._size` — field names in
`BIND.fields`. Verify with untapped's extracted source if renamed.

### Save file format change (`GRAPH:` errors / 0 pts)

`loadGraph()` in `overlay.mjs` reads
`%APPDATA%\SlayTheSpire2\steam\<steamid>\profile1\saves\current_run.save`:

```
acts[current_act_index].saved_map.points[] → { coord{col,row}, children[], type }
acts[current_act_index].saved_map.boss / .start
visited_map_coords[]  (last entry = current position)
```

Dry-run the parser without the game:

```powershell
node -e "import('./overlay.mjs')" # will exit at PID check — instead:
node --input-type=module -e "const fs=await import('fs');const j=JSON.parse(fs.readFileSync(String.raw`C:\Users\vilig\AppData\Roaming\SlayTheSpire2\steam\76561198025429116\profile1\saves\current_run.save`,'utf8'));console.log(Object.keys(j), j.acts?.length)"
```

## Debug endpoints (while engine runs)

| URL | Effect |
|---|---|
| `http://127.0.0.1:19999/positions` | current state snapshot (JSON) |
| `http://127.0.0.1:19999/dump` | log full map scene tree on next map open |
