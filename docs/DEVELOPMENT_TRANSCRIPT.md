# STS2 Map Overlay — Development Transcript

> Cleaned-up log of the session that built and refined this overlay.
> **Date:** 08 Jul 2026 (session started 7:12 PM)
> Source: session log export, reformatted for readability.

---

## Objective

Study how the **untapped.gg** Slay the Spire 2 overlay works (concepts only — no
copied code), then build an **original** overlay that draws the **optimal path**
through the map and other quality-of-life features, staying perfectly glued to
the game as you scroll.

---

## 1. Reverse-engineering untapped.gg (concepts only)

- The Untapped companion is an **Electron app** at
  `%LOCALAPPDATA%\Programs\untapped-companion\` (72 MB `app.asar` + native
  modules in `app.asar.unpacked`).
- Key native modules: **`untapped-scry`** (reads game memory) and
  `untapped-node-native` (window tracking / overlay attach), plus `keytar`,
  `lzma-native`.
- The game-specific memory reader isn't shipped in the asar — it's downloaded at
  runtime. The reader logic was found in the extracted renderer assets
  (`ScryIpcHandler-*.js`).

### How they pin badges to cards and keep them scroll-perfect

- **Memory reading, not screen capture.** `scry` attaches to the process and
  reads Godot engine structs + .NET runtime objects **by class/field name** —
  exact coordinates, zero lag.
- **Badge positioning:** walk the Godot scene tree, find card holders by their
  .NET class (`NGridCardHolder`), read each `Control`'s position.
- **The scroll-accuracy trick** (`ScryIpcHandler` ~line 1516): do **not** use
  Godot's `getGlobalPosition()` — the cached global transform goes stale.
  Instead **sum each Control's local offset up the parent chain** to the
  fullscreen ancestor. Local offsets are always fresh, so when the scroll
  container moves, the sum changes instantly.
- **Map detection:** they only read `GlobalUi.MapScreen.IsOpen` / `IsTraveling`
  booleans (to hide the overlay during the map) — they never draw on map nodes.
  Drawing the optimal path on the map is therefore genuinely original.

**Techniques adopted (concepts, our own implementation):**

1. Memory reading beats screen capture — exact coords, zero lag.
2. Sum local offsets up the parent chain; never trust cached global transforms.
3. Gate features on game-state booleans (`IsOpen`), not visual detection.

---

## 2. The overlay stack (all original code)

- **`overlay.mjs`** — Node engine. Attaches `scry` to the STS2 process, reads
  Godot/.NET memory, serves a `/positions` JSON snapshot on `:19999`.
- **`render.ps1`** — a transparent, click-through, topmost window; double-buffered
  GDI+ drawing.
- **`launch.cmd` / `launch.vbs`** — launcher (later replaced by a tray app).

Correct project folder:
`C:\Users\vilig\AppData\Roaming\SlayTheSpire2\steam\76561198025429116\sts2-overlay`
(*not* the separate `sts2-map-overlay` experiment).

---

## 3. Drawing circles on map nodes

First pass: `getMapState()` reads `GlobalUi.MapScreen.IsOpen` and walks the
MapScreen subtree; `computeGlobalPos()` implements the parent-chain offset sum;
`collectMapNodes()` filters children by class. A one-shot `MAPTREE` dump to the
debug log revealed the real class names.

Iterations from live testing:

- Circles first landed on the draw/clear buttons and legend icons (wrong nodes)
  and didn't scroll. Tightened the filter to exactly
  `Screens\.Map\.N\w*MapPoint$` → only `NNormalMapPoint` / `NBossMapPoint` /
  `NAncientMapPoint`. Walked the direct path `MapScreen → TheMap → Points`
  instead of blind recursion.
- `sumToRoot()` adds every parent offset up to MapScreen (**including `TheMap`'s
  scroll offset**) → circles ride the scroll. Confirmed working ("AMAZING!").
- Flicker fixed with a `BufferedGraphics` offscreen buffer + single blit per
  frame. Poll/frame cadence raised 200 ms → 66 ms (~15 fps).

---

## 4. Optimal path via DP over the map graph

The map graph comes from the save file, not memory:
`profile1\saves\current_run.save` is **plain JSON** with
`points[].coord / children / type` and a `visited_map_coords` array (last entry =
where you stand).

- Build the DAG from `points` (+ boss + ancient/start), then **DP: max
  weight-sum chain to the boss**. Dry-tested against the live save:
  `ancient(3,0) → ... → boss(3,16)`, score 38.
- **Screen mapping:** the memory point's coord field is auto-discovered via
  `getFieldNames()` introspection; when the exact field can't be found, fall
  back to **geometry matching** — cluster all 62 points by screen-y into rows
  (bottom = row 0), sort by x within row, and match to the save's sorted cols.
  Off-screen points stay `isVisible() = true`, so the full set is always
  available and the bijection is valid.
- Render: **gold circles + gold polyline** for the optimal path, cyan for other
  nodes, and a type letter above each node (M/E/R/S/T/?/B/A). Confirmed working
  ("that works!").

**`weights.json`** is hot-reloaded (mtime watched); the path recomputes live.
Default weights: elite 5, treasure 4, rest_site 3, shop 2, unknown 2, monster 1.

---

## 5. QoL pass (first round)

Requested: no game interference; map-only visibility; a floating settings button;
remove the plain circle (path only); fix nodes drawing over the top status bar;
show only when STS2 is focused.

- **No interference:** canvas keeps `WS_EX_TRANSPARENT` (clicks pass through) +
  `WS_EX_NOACTIVATE` (never steals focus). The settings button is the only
  clickable element.
- **Map-only:** nothing draws unless `MapScreen.IsOpen`. All old card/tip
  rectangles and debug boxes removed; the engine no longer reads cards/tips.
- **Settings button:** right edge, vertically centered, visible only with the
  map open. Panel: overlay on/off, path color, line width, circle size, opacity,
  type-letters toggle, weights editor.
- **HUD occlusion:** the engine finds the top bar in memory by heuristic (visible
  control, ≥90% screen width, height 40–300, at y≈0) and serves `clipTop`; the
  renderer clips drawing below it. Dynamic — follows the bar's real rect.
- **Focus:** poll `isWindowInForeground(hwnd)` (uses the native module's `active`
  field); the overlay + button hide when the game is unfocused, except while the
  settings dialog is open.

### Blink-loop bug

Clicking the settings button made the path + button blink wildly and no dialog
opened. **Root cause:** `.Show()` on the button window *activated* it → game lost
focus → focus-gate hid the button → game refocused → `.Show()` again → loop; the
click never landed. **Fixes:** button window gets `WS_EX_NOACTIVATE`; visibility
toggled via raw `ShowWindow(SW_SHOWNOACTIVATE / SW_HIDE)` (never `.Show()/.Hide()`
after creation); a 5-frame (~330 ms) hide-debounce against brief focus flaps;
dialog errors logged to `render-debug.log` instead of swallowed.

### Settings-blank-overlay bug

Picking a color didn't update the preview, and Save made the path disappear.
Rewrote the dialog so all controls live in `$script:ui` (eliminating the
"handlers run after function scope dies" trap) and added a **load sanitizer** so
an invalid color / 0 opacity / 0 width can never blank the overlay again.

---

## 6. System-tray app (single, silent UX)

Replaced the multi-terminal launch with a **tray app**: `render.ps1` becomes the
owner, spawning the Node engine hidden (`CreateNoWindow`), with entry via
`launch.vbs` = zero windows.

- **Watchdog** every ~2 s: game gone → engine killed; game (re)started with a new
  PID → engine auto-respawns attached to it. No manual relaunching between runs.
- **Single-instance mutex**; engine death mid-session clears the stale frame and
  auto-recovers.
- **Tray menu:** Settings… / Overlay enabled toggle / Engine log / Renderer log /
  Exit. Double-click icon = Settings. `launch.cmd` kept as a thin wrapper.

---

## 7. Cleanup, README & maintainability refactor

Goal: readable, maintainable code and a README that makes it easy to repair after
an STS2 update breaks memory offsets/class names.

- **Bug fix — deck view over map:** the map counts as visible only when
  `MapScreen.IsOpen` **and** nothing covers it. Coverage reads
  `GlobalUi.CapstoneContainer.CurrentCapstoneScreen` (deck view is a capstone
  screen) and `SubmenuStack.Stack._submenus._size > 0`.
- **Refresh:** engine poll + renderer frame both 66 ms → 33 ms (~30 fps).
- **Treasure weight removed** — chests are guaranteed, on every route, same floor,
  so the weight can't affect the choice (hardcoded 0 with an explanatory comment).
- **Refactor of `overlay.mjs`:** a **`BIND` block** at the top centralizes
  *everything that can break on a game update* — engine versions, window
  identity, class names, field names, node names, coord candidates, HUD
  heuristic params — one place to scan and patch. A `PATHS` block for scry
  binaries / save file / logs. Named sections, real names, doc comments. Added a
  `/dump` HTTP endpoint to trigger a map-tree dump on demand for rediscovery.
- **README:** architecture diagram, requirements, run/use instructions, file
  table, logs, and a **symptom→fix maintenance guide** (version bumps — including
  extracting untapped's updated asar to lift new version numbers/class names —
  renamed classes/fields/nodes, coord-mapping failures, HUD tuning, save-format
  changes, debug endpoints).

### FPS-synced polling (144 Hz)

The engine reads `fps_limit` from the game's `settings.save` (found: 144) and
polls to match (clamped 30–240, hot-reloaded). Made 144 Hz affordable by
**splitting work**: the full scan (62 points × class names/coords/graph) runs
only every 500 ms; each tick just re-walks the parent offsets of the ~16 cached
path-node handles (cheap reads). `timeBeginPeriod(1)` is required or Windows'
15.6 ms sleep quantum silently caps the loop at ~64 fps. Result: scroll tracking
samples at the game's render cadence.

---

## 8. Smarter routing (brainstorm → shipped)

Brainstormed weighting ideas; the key realization is that **the path recomputes
after every room** (save file changes → graph reloads), so weights self-correct
as gold/HP actually change — no need to simulate the future accurately.

**Shipped** (each feature = its own config block + one pure function + one call
site, `grep FEATURE:` to find them, delete-to-remove):

- **Gold-aware shop weight** —
  `shopWeight × clamp01((gold − minUsefulGold) / (fullValueGold − minUsefulGold))`
  (defaults 75 / 250), exposed in the settings UI. During the session a
  floor-projection variant (`gold + avgGoldPerFloor × floorsAway`) was
  dry-run tested, but the **shipped** `goldAwareShopFactor()` in `overlay.mjs`
  uses current gold directly — no income prediction, because the path recomputes
  after every room and self-corrects. (If you see references to
  `avgGoldPerFloor`, they predate the simplification.)
- **Low-HP defensive reroute** — when HP% < 40 (configurable), a defensive weight
  profile overrides (elite 0, rest_site 6, unknown 1) → instant reroute toward
  rest sites; the path turns **red** while active so you know it's playing scared.
- **Fork bonus — deliberately NOT built.** HP-adaptive rerouting already delivers
  the "bail when things get dicey" behavior dynamically (on real HP), whereas a
  static fork bonus degrades suggestions when mistuned (prefers branchy mediocre
  routes over strictly better linear ones). Easy to add later if rerouting proves
  insufficient.

Config is now structured (`weights` / `goldAware` / `hpAdaptive` sections; the
legacy flat format still parses). The engine log shows all decision inputs, e.g.
`GRAPH: 62 pts, cur=3,0, gold=99, profile=normal, path=...`. Dry-run against the
live save validated the math (99 g, 100% HP → normal profile).

---

## Status at end of session

A complete, original map-path overlay: memory-driven scroll tracking synced to
the game's FPS, map-only visibility with HUD clipping and focus gating, a system
tray app with a settings panel and hot-reloading weights, gold-aware and
HP-adaptive routing, and a refactored, documented, maintainable codebase with a
game-update repair guide in the README.
