# STS2 Map Path Overlay

Transparent in-game overlay for **Slay the Spire 2** that draws the optimal
route through the act map (gold circles + line), computed from configurable
room-type weights. Original work; the *techniques* were learned by studying how
the Untapped.gg Companion overlay works, but no code was copied.

## Project status & picking this up

**Working and complete.** Memory-driven, scroll-accurate optimal-path overlay
with a system-tray app, settings UI, FPS-synced polling, HUD clipping, focus
gating, and two smart-routing features (gold-aware shops + low-HP defensive
reroute). New to the project? Read
[`docs/DEVELOPMENT_TRANSCRIPT.md`](docs/DEVELOPMENT_TRANSCRIPT.md) for how and
why it was built, then this README for how to run, use, and maintain it.

**Where to make changes:**
- Game broke it after a patch → the `BIND` block at the top of `overlay.mjs`
  (see [*Fixing after a game update*](#fixing-after-a-game-update) — this is 90%
  of maintenance).
- Add/remove a routing feature → each is one config block + one pure function +
  one call site in `overlay.mjs`; `grep FEATURE:` to find them.
- Change how it's drawn (colors, shapes, settings dialog) → `render.ps1`.

**Testing loop:** edit → `node --check overlay.mjs` (JS) and the PowerShell
tokenizer check for `render.ps1` (both shown throughout the transcript) → exit
the tray app → rerun `launch.vbs` → open the in-game map. Logs are in the tray
menu and under [*Logs*](#logs).

`weights.json` is your live routing config (also editable in the settings UI)
and is **gitignored** — it holds personal preferences, like `settings.json`.
The committed, canonical defaults live in `weights.defaults.json` (elite 5,
rest 3, shop 2, monster 1, unknown 2, HP threshold 40%). Tune `weights.json`
freely; **Reset to defaults** in the settings dialog repopulates every field
from `weights.defaults.json` (and appearance from its built-in defaults) without
saving, so you can review before committing to it.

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
     • floating "PATH" settings button (shown while the game is focused + map open)
     • system tray icon: settings, enable toggle, logs, exit
     • starts/kills/restarts the engine automatically
     • overlay only visible while the game (or our own settings dialog) is focused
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

- Open the in-game map → optimal path is drawn. Overlay elements show only
  while Slay the Spire 2 is the focused window; alt-tab away and they hide.
- **PATH** button (right edge, shown while the game is focused and the map is
  open) or double-click the tray icon → settings: enable, path color,
  defensive-reroute color, line width, circle size, opacity, room-type letters,
  room weights in two columns (**Normal** and **Low HP**/survival), gold-aware
  shop weighting, low-HP defensive reroute, and a **Reset to defaults** button.
- Tray right-click → Settings / Overlay enabled / Engine log / Renderer log / Exit.

`launch.cmd` does the same thing, just with a brief console confirmation.

## Files

| File | Role |
|---|---|
| `overlay.mjs` | Engine: memory reads + pathfinding + HTTP server |
| `render.ps1` | Tray app: overlay window, settings UI, engine lifecycle |
| `launch.vbs` | Silent launcher (use this) |
| `launch.cmd` | Same, with console feedback |
| `weights.json` | Live path weights (edited by the settings UI; hand-editable, hot-reloads; **gitignored** — personal prefs) |
| `weights.defaults.json` | Committed canonical defaults; source for the settings dialog's **Reset to defaults** button |
| `settings.json` | Renderer settings (created at runtime; gitignored) |

Weights note: `treasure` is intentionally weight 0 and hidden from the UI —
chests are guaranteed, on every route, always on the same floor, so a treasure
weight can never change the route choice.

## Smart weighting features

Both are toggleable in the settings UI and isolated in code for easy removal
(each is one config block + one pure function + one call site in
`loadGraph()`; grep for `FEATURE:` in `overlay.mjs`).

**Gold-aware shop weight** (`goldAware` in `weights.json`) — multiplies the
shop weight by 0..1 based on your CURRENT gold, ramping from 0 at
`minUsefulGold` ("shop worthless below") to 1 at `fullValueGold` ("shop fully
valued at"). Deliberately no income prediction of any kind: the path
recomputes after every room, so the weight simply tracks your real gold.

**Low-HP defensive reroute** (`hpAdaptive` in `weights.json`) — when
`current_hp/max_hp` drops below `thresholdPct`, the `defensive` weights fully
override the base weights and the path recomputes immediately — the "bail out"
behavior. The defaults form a survival ladder, highest → lowest:

`rest_site 99  ≫  shop 6  >  unknown 3  >  monster 1  >  elite 0`

`rest_site` is deliberately dominant (99): a reachable campfire always wins, so
you're routed to heal. When no rest is reachable, the rest of the ladder picks
the safest room available — merchant (guaranteed safe) → `?` (usually ok) →
plain fight → elite (avoided). While defensive, the shop weight is **not**
scaled by `goldAware` (a shop is valued as safe passage, not for shopping, so a
broke run still ranks it above fights). The overlay draws the path in
`defensiveColor` (settings.json, default red `#FF5555`) while active, so a color
flip = "the route is now playing it safe". The `defensive` weight set is
editable in the settings dialog (the **Low HP** column next to the normal room
weights), and hand-editable in `weights.json` (reset from `weights.defaults.json`).

*Known limitation:* the DP maximizes total weight, not *nearest* rest — two
branches each with one campfire tie on rest-score regardless of how many rows
away it is, and the ladder breaks the tie. So it reliably steers you *toward*
resting, but doesn't guarantee the closest campfire. Ask if you want
distance-aware "nearest rest" biasing added.

**Multiplayer (co-op).** The map, the party's position, and the optimal path
are shared, so routing works in co-op unchanged. The two stat-driven features
above route on the **most-conservative party member**: the defensive reroute
triggers on the *lowest* party HP% (one low teammate reroutes everyone) and the
gold-aware shop weight uses the *lowest* party gold. Single-player is just a
party of one, so behavior there is identical. The engine log shows it, e.g.
`GRAPH: 62 pts, cur=3,0, party=2, gold(min)=5, hp(min)=16%, profile=defensive`.

Deliberately NOT implemented: fork/optionality bonuses (static proxy that can
degrade suggestions; HP-adaptive rerouting covers the same need dynamically)
and relic-aware income simulation (complexity ≫ benefit).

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

> **Best reference for the game's current internals:** a full **decompiled C#
> source tree** of the installed game lives in the sibling mod project at
> `../SlayTheSpire2Gauntlet/decompiled/` (`sts2/` = the game, one file per type
> foldered by namespace; also `baselib/` and `uncappedspire/`). Class names,
> field names, node names, and save-file JSON field names in `BIND`/`loadGraph`
> can all be confirmed directly against real C# source there — no minified-JS
> grepping. Examples: class rename → `grep -rn 'class NRun' decompiled/sts2`;
> save format → the `SerializableRun`/`SerializableActMap`/`SerializableMapPoint`
> classes under `decompiled/sts2/MegaCrit.Sts2.Core.Saves*`; map-point enum →
> `decompiled/sts2/MegaCrit.Sts2.Core.Map/MapPointType.cs` (serialized
> snake_case, so `RestSite` → `"rest_site"`, matching the weight keys). The
> tree's own README explains how to regenerate it with `ilspycmd` after a patch.
>
> *Last audited against decompile of game build 23811903 (Godot 4.5.1, .NET
> 9.0.2): every `BIND` name and save-format assumption still current — no
> changes needed.*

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
Fastest lookup: `grep -rn 'class <OldOrNewName>' ../SlayTheSpire2Gauntlet/decompiled/sts2`
(the decompile above). Alternatively, Untapped's extracted `ScryIpcHandler*.js`
(same extraction as above) contains all class name strings — search for the old
name to find its replacement.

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
- Steam account folder changed? `PATHS.saveRoot` (see "Save file location").

### Symptom: map overlay shows over the deck view / other screens

Covered-screen detection reads `GlobalUi.CapstoneContainer.CurrentCapstoneScreen`
and `GlobalUi.SubmenuStack.Stack._submenus._size` — field names in
`BIND.fields`. Verify with untapped's extracted source if renamed.

### Save file location

The engine auto-detects the active run: it scans for the most-recently-modified
`current_run.save` anywhere under `PATHS.saveRoot` (the steam-account folder).
This transparently handles **modded runs**, which the game writes to
`modded\profile1\saves\` instead of the vanilla `profile1\saves\`. The chosen
file is logged as `SAVE FILE: ...`; `GRAPH: no current_run.save (not in a run)`
means no run is active. If your account folder differs, update `PATHS.saveRoot`.

### Save file format change (`GRAPH:` errors / 0 pts)

`loadGraph()` in `overlay.mjs` reads the resolved `current_run.save`:

```
acts[current_act_index].saved_map.points[] → { coord{col,row}, children[], type }
acts[current_act_index].saved_map.boss / .start
visited_map_coords[]  (last entry = current position)
```

Dry-run the parser without the game (resolves the freshest `current_run.save`
under the steam root, same as the engine — works for modded runs too):

```powershell
node --input-type=module -e "import fs from 'fs';const root=String.raw'C:\Users\vilig\AppData\Roaming\SlayTheSpire2\steam\76561198025429116';function find(d,x,o){let es;try{es=fs.readdirSync(d,{withFileTypes:true})}catch{return}for(const e of es){const f=d+'\\'+e.name;if(e.isDirectory()&&x<4)find(f,x+1,o);else if(e.name==='current_run.save')o.push(f)}}const c=[];find(root,0,c);const best=c.map(f=>[fs.statSync(f).mtimeMs,f]).sort((a,b)=>b[0]-a[0])[0]?.[1];console.log('resolved:',best);const j=JSON.parse(fs.readFileSync(best,'utf8'));console.log(Object.keys(j),'acts:',j.acts?.length)"
```

## Debug endpoints (while engine runs)

| URL | Effect |
|---|---|
| `http://127.0.0.1:19999/positions` | current state snapshot (JSON) |
| `http://127.0.0.1:19999/dump` | log full map scene tree on next map open |
