/**
 * STS2 Map Path Overlay — engine process
 * =======================================
 *
 * Architecture:
 *
 *   SlayTheSpire2.exe (Godot + .NET)
 *        │  process-memory reads (untapped-scry native module)
 *        ▼
 *   overlay.mjs (this file, Node.js)          current_run.save (JSON)
 *        │  map open? point positions (live)   │  map graph: types + edges
 *        │  HUD bar rect, game focus           │  + weights.json → optimal path
 *        └────────────┬───────────────────────┘
 *                     ▼
 *        HTTP :19999/positions  (JSON snapshot, polled by renderer)
 *                     ▼
 *   render.ps1 (PowerShell tray app + transparent overlay window)
 *
 * The renderer starts/stops this process automatically; you normally never run
 * this file by hand. For debugging: `node overlay.mjs <gamePid>`.
 *
 * WHEN A GAME UPDATE BREAKS THINGS → read README.md, section
 * "Fixing after a game update". Everything version/name-dependent is in the
 * BIND block directly below — you should rarely need to touch anything else.
 */

import { createRequire } from 'module';
import { fileURLToPath } from 'url';
import http from 'http';
import fs from 'fs';
const require = createRequire(import.meta.url);

// ============================================================================
// GAME BINDINGS — the ONLY things expected to break on a game update.
// ============================================================================
const BIND = {
  // Engine/runtime versions the scry module must match. If `Engines ready`
  // never appears in the log after a game patch, these are stale.
  // How to find new values: README.md § "Finding new engine versions".
  godotVersion: '4.5.1',
  dotnetVersion: '9.0.2',
  scryModule: 'sts2',

  // Game window identity (win32 window class + title).
  window: { class: 'Engine', title: 'Slay the Spire 2' },

  // .NET class names (namespaces) read from memory.
  classes: {
    game:     'MegaCrit.Sts2.Core.Nodes.NGame',      // singleton w/ `Instance`
    runScene: 'MegaCrit.Sts2.Core.Nodes.NRun',       // scene class while in a run
    settings: 'MegaCrit.Sts2.Core.Saves.SettingsSave',
    // Travel nodes on the map. Known: NNormalMapPoint, NBossMapPoint,
    // NAncientMapPoint. Regex so future "N<Whatever>MapPoint" auto-matches.
    mapPoint: /Screens\.Map\.N\w*MapPoint$/,
  },

  // .NET field names (obj.get(<field>)).
  fields: {
    gameInstance:        'Instance',
    nativePtr:           'NativePtr',            // .NET object → Godot node ptr
    rootSceneContainer:  'RootSceneContainer',
    currentScene:        '_currentScene',
    globalUi:            'GlobalUi',
    mapScreen:           'MapScreen',
    mapIsOpen:           'IsOpen',
    // Screens that can cover the map (deck view etc.). Non-null/-empty → hide.
    capstoneContainer:   'CapstoneContainer',
    currentCapstone:     'CurrentCapstoneScreen',
    submenuStack:        'SubmenuStack',
    submenuInner:        'Stack',
    submenuList:         '_submenus',
    listSize:            '_size',                // .NET Stack<T>/List<T> count
    fullscreen:          'Fullscreen',
    aspectRatio:         'AspectRatioSetting',
  },

  // Godot node names in the map scene tree (MapScreen → TheMap → Points → …).
  // Rediscover via the /dump endpoint if these change (README § "Tree dump").
  nodes: { theMap: 'TheMap', points: 'Points' },

  // Candidate .NET field names for a map point's grid coordinate. Probed in
  // order; if none hit, geometry matching kicks in (works fine, this is just
  // nicer). Log line `COORD FIELD:` tells you which mode is active.
  coordCandidates: ['Coord','_coord','coord','MapCoord','_mapCoord','_point','Point','_mapPoint','MapPoint','_model','Model','_data','_saveData'],
  colRowPairs: [['col','row'],['Col','Row'],['_col','_row']],

  // HUD top bar heuristic (drawing is clipped below it): a visible control
  // near y=0 spanning ≥90% screen width with a height in this range.
  hudBar: { minHeightPx: 40, maxHeightPx: 300, minWidthFrac: 0.9, maxTopPx: 10 },
};

// ============================================================================
// LOCAL PATHS
// ============================================================================
const PATHS = {
  // Native modules borrowed from the installed Untapped.gg Companion.
  // If Untapped updates and these move/break, re-check these paths.
  scry:  'C:\\Users\\vilig\\AppData\\Local\\Programs\\untapped-companion\\resources\\app.asar.unpacked\\node_modules\\untapped-scry\\lib\\binding\\napi-v5\\untapped-scry.node',
  win32: 'C:\\Users\\vilig\\AppData\\Local\\Programs\\untapped-companion\\resources\\app.asar.unpacked\\node_modules\\untapped-node-native\\lib\\index.js',
  save:  'C:\\Users\\vilig\\AppData\\Roaming\\SlayTheSpire2\\steam\\76561198025429116\\profile1\\saves\\current_run.save',
  gameSettings: 'C:\\Users\\vilig\\AppData\\Roaming\\SlayTheSpire2\\steam\\76561198025429116\\settings.save',
  weights: fileURLToPath(new URL('./weights.json', import.meta.url)),
  log:   process.env.LOCALAPPDATA + '\\Temp\\sts2overlay\\clone-debug.log',
};

const PORT = 19999;

// Poll rate follows the game's own fps_limit (read from settings.save, hot-
// reloaded). The per-tick work is kept small enough for 144 Hz by splitting:
//   fast tick  (1000/fps_limit ms): re-read positions of CACHED path nodes only
//   rediscovery (every REDISCOVER_MS): full point scan, coords, graph, HUD
const REDISCOVER_MS = 500;
const FALLBACK_FPS = 60;

// Path weights: higher = the pathfinder prefers routing through that room type.
// NOTE: treasure is intentionally 0 — chests are guaranteed, on every route,
// and always on the same floor, so weighting them cannot change the choice.
const DEFAULT_WEIGHTS = { monster:1, elite:5, rest_site:3, shop:2, unknown:2, treasure:0, boss:0, ancient:0 };

// ============================================================================
// BOOTSTRAP
// ============================================================================
fs.writeFileSync(PATHS.log, '');
function log(...args) { const m = args.join(' '); console.log(m); fs.appendFileSync(PATHS.log, m + '\n'); }

// Deduplicated error reporting (memory reads fail transiently all the time).
let errCount = 0, lastErr = '', lastErrTime = 0;
function softErr(msg) {
  errCount++;
  const now = Date.now();
  if (errCount > 2 && (msg !== lastErr || now - lastErrTime > 10000)) log('ERR:', msg);
  lastErr = msg; lastErrTime = now;
}

const scryLib = require(PATHS.scry);
const win32 = require(PATHS.win32);

const gamePid = parseInt(process.argv[2] || '0');
if (!gamePid) { log('usage: node overlay.mjs <gamePid>'); process.exit(1); }
log(`PID: ${gamePid}`);

const raw = scryLib.Scry.connect(gamePid);
log('Scry connected');
const godot  = new scryLib.GodotScry(raw).getGodotEngine(BIND.godotVersion, BIND.dotnetVersion);
const dotnet = new scryLib.DotNetCoreScry(raw).getModule(BIND.scryModule, BIND.dotnetVersion);
log('Engines ready');

// ============================================================================
// SCREEN GEOMETRY — window rect → game content rect + zoom
// (game renders 1080p-logical content, letterboxed into the window)
// ============================================================================
function getAspectRatio(setting, win) {
  const wa = win.width / win.height;
  switch (setting) {
    case 1: return 4/3; case 2: return 16/10; case 3: return 16/9; case 4: return 21/9;
    default: return Math.max(1680/1260, Math.min(2580/1080, wa));
  }
}
function getContentRes(setting, isFullscreen, win) {
  const ar = getAspectRatio(setting, win);
  const r = { width: win.width, height: win.height, isFullscreen };
  if (win.width / win.height > ar) r.height = r.width / ar; else r.width = r.height * ar;
  return r;
}
function adjustBlackBars(wr, res) {
  const winAr = wr.width / wr.height, contentAr = res.width / res.height, c = { ...wr };
  if (winAr < contentAr) { c.height = Math.floor(wr.width / contentAr); c.y += Math.floor((wr.height - c.height) / 2); }
  else if (winAr > contentAr) { c.width = Math.floor(wr.height * contentAr); c.x += Math.floor((wr.width - c.width) / 2); }
  return c;
}

// ============================================================================
// SAVE-FILE MAP GRAPH + OPTIMAL PATH (no memory reads here)
// ============================================================================
const ckey = c => `${c.col},${c.row}`;

function loadWeights() {
  try { return { ...DEFAULT_WEIGHTS, ...JSON.parse(fs.readFileSync(PATHS.weights, 'utf8')) }; }
  catch (_) { return { ...DEFAULT_WEIGHTS }; }
}

let graphCache = null, saveMtime = 0, weightsMtime = 0;
function loadGraph() {
  try {
    const st = fs.statSync(PATHS.save);
    let wm = 0; try { wm = fs.statSync(PATHS.weights).mtimeMs; } catch (_) {}
    if (graphCache && st.mtimeMs === saveMtime && wm === weightsMtime) return graphCache;
    saveMtime = st.mtimeMs; weightsMtime = wm;

    const weights = loadWeights();
    const save = JSON.parse(fs.readFileSync(PATHS.save, 'utf8'));
    const map = save.acts[save.current_act_index].saved_map;

    // nodes: "col,row" → { type, children: ["col,row", ...] }
    const pts = new Map();
    for (const p of map.points) pts.set(ckey(p.coord), { type: p.type, children: (p.children || []).map(ckey) });
    if (map.boss) pts.set(ckey(map.boss.coord), { type: 'boss', children: [] });
    if (map.start && map.start.coord) pts.set(ckey(map.start.coord), { type: map.start.type || 'ancient', children: (map.start.children || []).map(ckey) });

    // DP over the DAG: best(k) = weight(k) + max(best(children))
    const memo = new Map();
    const best = k => {
      if (memo.has(k)) return memo.get(k);
      const p = pts.get(k);
      if (!p) { const r = { score: 0, next: null }; memo.set(k, r); return r; }
      let bs = -1, bn = null;
      for (const c of p.children) { const r = best(c); if (r.score > bs) { bs = r.score; bn = c; } }
      const res = { score: (bs < 0 ? 0 : bs) + (weights[p.type] ?? 1), next: bn };
      memo.set(k, res); return res;
    };

    // visited_map_coords = visited coords in order; last one = current position
    const visited = save.visited_map_coords;
    const curKey = (Array.isArray(visited) && visited.length) ? ckey(visited[visited.length - 1])
                 : (map.start && map.start.coord) ? ckey(map.start.coord) : null;

    const path = [];
    if (curKey && pts.has(curKey)) {
      let bs = -1, k = null;
      for (const c of (pts.get(curKey).children || [])) { const r = best(c); if (r.score > bs) { bs = r.score; k = c; } }
      while (k) { path.push(k); k = best(k).next; }
    }
    graphCache = { pts, path: new Set(path), pathOrder: path };
    log(`GRAPH: ${pts.size} pts, cur=${curKey}, path=${path.join(' > ')}`);
  } catch (e) { softErr('graph:' + (e.message || e)); graphCache = null; }
  return graphCache;
}

// ============================================================================
// MEMORY READERS
// ============================================================================

/**
 * Screen position by summing each Godot Control's LOCAL offset up the parent
 * chain (stopping at rootAddr). Never use Godot's cached global transform —
 * it goes stale. Local offsets are always current, which is exactly why the
 * overlay tracks map scrolling perfectly (the scroll container's offset is
 * part of the sum).
 */
function sumToRoot(node, rootAddr) {
  let x = 0, y = 0, cur = node;
  for (let depth = 0; cur && depth < 16; depth++) {
    if (cur.getBaseAddress() === rootAddr) break;
    try {
      const ctrl = godot.getControl(cur.getBaseAddress());
      const [lx, ly] = ctrl.getPosition();
      x += lx; y += ly;
      cur = cur.getParent();
    } catch (_) { break; }
  }
  return [x, y];
}

function findChildByName(node, name) {
  try {
    for (const ch of node.getChildren()) {
      try { if (ch.getName() === name) return ch; } catch (_) {}
    }
  } catch (_) {}
  return null;
}

// --- map point → grid coordinate -------------------------------------------
let coordField;            // undefined = not probed yet, null = use geometry
function findCoord(dotnetObj) {
  if (coordField === null) return null;
  if (coordField === undefined) {
    coordField = null;
    for (const fieldName of BIND.coordCandidates) {
      try {
        const v = dotnetObj.get(fieldName);
        if (!v || typeof v.get !== 'function') continue;
        for (const [colF, rowF] of BIND.colRowPairs) {
          try {
            const c = v.get(colF), r = v.get(rowF);
            if (typeof c === 'number' && typeof r === 'number') { coordField = { field: fieldName, colF, rowF }; break; }
          } catch (_) {}
        }
        if (coordField) { log(`COORD FIELD: ${coordField.field}.${coordField.colF}/${coordField.rowF}`); break; }
      } catch (_) {}
    }
    if (!coordField) log('COORD FIELD: none found — geometry matching');
  }
  if (!coordField) return null;
  try {
    const v = dotnetObj.get(coordField.field);
    if (!v) return null;
    const col = v.get(coordField.colF), row = v.get(coordField.rowF);
    return (typeof col === 'number' && typeof row === 'number') ? { col, row } : null;
  } catch (_) { return null; }
}

/**
 * Geometry fallback: ALL map points stay isVisible()=true even off-screen, so
 * the collected set is complete. Cluster by screen y → rows (bottom = row 0),
 * sort each cluster by x ↔ save-file cols sorted ascending. Bijection per row.
 */
function assignCoordsByGeometry(nodes, graph) {
  if (!graph) return;
  const saveRows = new Map(); // row → [cols]
  for (const [k] of graph.pts) {
    const [col, row] = k.split(',').map(Number);
    if (!saveRows.has(row)) saveRows.set(row, []);
    saveRows.get(row).push(col);
  }
  const rowNums = [...saveRows.keys()].sort((a, b) => a - b);
  for (const r of rowNums) saveRows.get(r).sort((a, b) => a - b);

  const sorted = [...nodes].sort((a, b) => b.y - a.y); // bottom-most first
  const clusters = [];
  for (const n of sorted) {
    const last = clusters[clusters.length - 1];
    if (last && Math.abs(last[0].y - n.y) < 60) last.push(n); // row spacing ~150px
    else clusters.push([n]);
  }
  if (clusters.length !== rowNums.length) { softErr(`geom: ${clusters.length} clusters vs ${rowNums.length} rows`); return; }
  for (let i = 0; i < clusters.length; i++) {
    const cols = saveRows.get(rowNums[i]);
    const cluster = clusters[i].sort((a, b) => a.x - b.x);
    if (cluster.length !== cols.length) { softErr(`geom: row ${rowNums[i]} ${cluster.length} vs ${cols.length}`); continue; }
    for (let c = 0; c < cluster.length; c++) cluster[c].coord = `${cols[c]},${rowNums[i]}`;
  }
}

// --- map points --------------------------------------------------------------
// Two-phase for high poll rates:
//   discoverMapPoints — expensive full scan (class names, coords, graph merge);
//                       caches Godot node handles of ON-PATH points only.
//   readMapPositions  — cheap per-tick: re-walk parent offsets of cached
//                       handles (this is what makes scrolling track at 144 Hz).
let pointCache = null; // { items:[{handle,width,height,coord,type}], order, rootAddr, at }

function discoverMapPoints(mapScreenNode) {
  const rootAddr = mapScreenNode.getBaseAddress();
  const theMap = findChildByName(mapScreenNode, BIND.nodes.theMap);
  if (!theMap) return null;
  const points = findChildByName(theMap, BIND.nodes.points);
  if (!points) return null;

  const graph = loadGraph();
  const all = [];
  let kids = [];
  try { kids = points.getChildren(); } catch (_) { return null; }
  for (const ch of kids) {
    if (all.length > 128) break;
    try {
      const d = ch.getDotNetCoreObject(dotnet);
      const cls = d ? d.getClassName() : '';
      if (!cls || !BIND.classes.mapPoint.test(cls)) continue;
      const ctrl = godot.getControl(ch.getBaseAddress());
      if (!ctrl || !ctrl.isVisible()) continue;
      const [gx, gy] = sumToRoot(ch, rootAddr);
      const sz = ctrl.getSize();
      const item = { handle: ch, x: gx, y: gy, width: sz[0], height: sz[1], coord: null, type: null };
      const coord = findCoord(d);
      if (coord) item.coord = `${coord.col},${coord.row}`;
      all.push(item);
    } catch (_) {}
  }
  if (all.some(n => !n.coord)) assignCoordsByGeometry(all, graph);
  if (!graph) return null;

  const items = [];
  for (const n of all) {
    if (!n.coord) continue;
    const p = graph.pts.get(n.coord);
    if (p && graph.path.has(n.coord)) { n.type = p.type; items.push(n); }
  }
  return { items, order: graph.pathOrder, rootAddr, at: Date.now() };
}

function readMapPositions(cache) {
  const nodes = [], byCoord = new Map();
  for (const it of cache.items) {
    const [gx, gy] = sumToRoot(it.handle, cache.rootAddr);
    const node = { x: gx, y: gy, width: it.width, height: it.height, type: it.type, onPath: true, coord: it.coord };
    nodes.push(node);
    byCoord.set(it.coord, node);
  }
  const pathLine = [];
  for (const k of cache.order) {
    const n = byCoord.get(k);
    if (n) pathLine.push({ x: n.x + n.width / 2, y: n.y + n.height / 2 });
  }
  return { nodes, pathLine };
}

// --- HUD top bar (clip rendering below it) -----------------------------------
let hudNode = null, hudLogged = false;
function findHudBarBottom(guiNode, screenW) {
  const H = BIND.hudBar;
  try {
    if (hudNode) { // cached — just re-read the rect
      try {
        const ctrl = godot.getControl(hudNode.getBaseAddress());
        if (ctrl && ctrl.isVisible()) {
          const [, y] = sumToRoot(hudNode, 0);
          const sz = ctrl.getSize();
          if (sz[0] >= screenW * H.minWidthFrac) return y + sz[1];
        }
      } catch (_) {}
      hudNode = null; // stale → rediscover below
    }
    const stack = [[guiNode, 0]];
    while (stack.length) {
      const [node, depth] = stack.pop();
      if (depth > 4) continue;
      let kids = [];
      try { kids = node.getChildren(); } catch (_) { continue; }
      for (const ch of kids) {
        try {
          const ctrl = godot.getControl(ch.getBaseAddress());
          if (ctrl && ctrl.isVisible()) {
            const [, gy] = sumToRoot(ch, 0);
            const sz = ctrl.getSize();
            if (sz[0] >= screenW * H.minWidthFrac && sz[1] >= H.minHeightPx && sz[1] <= H.maxHeightPx && Math.abs(gy) <= H.maxTopPx) {
              if (!hudLogged) { hudLogged = true; let nm = '?'; try { nm = ch.getName(); } catch (_) {} log(`HUD BAR: ${nm} y=${gy} h=${sz[1]}`); }
              hudNode = ch;
              return gy + sz[1];
            }
          }
        } catch (_) {}
        stack.push([ch, depth + 1]);
      }
    }
  } catch (_) {}
  return 0; // no clip
}

// --- map visibility -----------------------------------------------------------
/**
 * The map counts as visible only if MapScreen.IsOpen AND nothing covers it:
 *  - a capstone screen (deck view opened from the map, etc.)
 *  - a submenu (settings etc.)
 */
function isMapCovered(gui) {
  const F = BIND.fields;
  try {
    const cap = gui.get(F.capstoneContainer);
    if (cap && cap.get(F.currentCapstone)) return true;
  } catch (_) {}
  try {
    const stack = gui.get(F.submenuStack);
    if (stack) {
      const inner = stack.get(F.submenuInner);
      if (inner) {
        const list = inner.get(F.submenuList);
        if (list && (list.get(F.listSize) || 0) > 0) return true;
      }
    }
  } catch (_) {}
  return false;
}

// --- one-shot scene tree dump (debug/rediscovery tool, see /dump endpoint) ----
let dumpRequested = false;
function dumpTree(node, depth, maxDepth) {
  if (depth > maxDepth) return;
  let kids = [];
  try { kids = node.getChildren(); } catch (_) { return; }
  for (const ch of kids.slice(0, 64)) {
    let name = '?', cls = '', geo = '';
    try { name = ch.getName(); } catch (_) {}
    try { const d = ch.getDotNetCoreObject(dotnet); if (d) cls = d.getClassName(); } catch (_) {}
    try {
      const c = godot.getControl(ch.getBaseAddress());
      const p = c.getPosition(), s = c.getSize();
      geo = ` pos=(${p[0]},${p[1]}) size=${s[0]}x${s[1]} vis=${c.isVisible()}`;
    } catch (_) {}
    log(`MAPTREE${'  '.repeat(depth)} ${name} [${cls}]${geo}`);
    dumpTree(ch, depth + 1, maxDepth);
  }
}

function getMapState(gui, screenW) {
  const F = BIND.fields;
  const r = { open: false, nodes: [], pathLine: [], clipTop: 0 };
  try {
    const ms = gui.get(F.mapScreen);
    if (!ms) return r;
    r.open = ms.get(F.mapIsOpen) === true && !isMapCovered(gui);
    if (!r.open) { pointCache = null; return r; }
    const ptr = ms.get(F.nativePtr);
    if (!ptr) return r;
    const msNode = godot.getNode(ptr);
    if (!msNode) return r;
    if (dumpRequested) { dumpRequested = false; log('=== MAP TREE DUMP ==='); dumpTree(msNode, 0, 6); log('=== END DUMP ==='); }
    if (!pointCache || Date.now() - pointCache.at > REDISCOVER_MS) pointCache = discoverMapPoints(msNode);
    if (pointCache) {
      const p = readMapPositions(pointCache);
      r.nodes = p.nodes; r.pathLine = p.pathLine;
    }
    try { // HUD bar lives outside MapScreen → search from GlobalUi's node
      const guiPtr = gui.get(F.nativePtr);
      if (guiPtr) {
        const guiNode = godot.getNode(guiPtr);
        if (guiNode) r.clipTop = findHudBarBottom(guiNode, screenW);
      }
    } catch (_) {}
  } catch (e) { softErr('map:' + (e.message || e)); }
  return r;
}

// ============================================================================
// POLL LOOP — snapshot game state into `snapshot` for the HTTP server
// ============================================================================
let snapshot = { x:0, y:0, w:0, h:0, zoom:1, width:0, height:0, mapOpen:false, mapNodes:[], mapPath:[], clipTop:0, focused:false };
let gameSettings = { isFullscreen: false, aspectRatioSetting: 0 };
let lastScene = '';

function poll() {
  const F = BIND.fields;
  try {
    const wi = win32.getWindowInfo(BIND.window.class, BIND.window.title);
    if (!wi || !wi.exists) { snapshot.focused = false; return; }
    const winRect = { x: wi.rect.x, y: wi.rect.y, width: wi.rect.width, height: wi.rect.height };
    const focused = wi.active === true;

    const gameClass = dotnet.getClass(BIND.classes.game);
    if (!gameClass) { softErr('game class null'); return; }
    const game = gameClass.get(F.gameInstance);
    if (!game) { softErr('game instance null'); return; }
    const rootCtrl = godot.getControl(game.get(F.nativePtr));
    const [screenW, screenH] = rootCtrl.getSize();

    const scene = game.get(F.rootSceneContainer).get(F.currentScene);
    const sceneName = scene.getClassName();
    if (sceneName !== lastScene) { log(`SCENE: ${sceneName}`); lastScene = sceneName; }

    try {
      const s = dotnet.getClass(BIND.classes.settings);
      gameSettings.isFullscreen = s.get(F.fullscreen) ?? false;
      gameSettings.aspectRatioSetting = s.get(F.aspectRatio) ?? 0;
    } catch (_) {}
    const contentRes = getContentRes(gameSettings.aspectRatioSetting, gameSettings.isFullscreen, winRect);
    const adj = adjustBlackBars(winRect, contentRes);
    const zoom = (adj.width * contentRes.height / contentRes.width) / 1080;

    let map = { open: false, nodes: [], pathLine: [], clipTop: 0 };
    if (sceneName === BIND.classes.runScene) {
      map = getMapState(scene.get(F.globalUi), screenW);
    }
    snapshot = {
      x: adj.x, y: adj.y, w: adj.width, h: adj.height, zoom,
      mapOpen: map.open, mapNodes: map.nodes, mapPath: map.pathLine, clipTop: map.clipTop,
      focused, width: screenW, height: screenH, pollMs: currentPollMs,
    };
  } catch (e) { softErr('poll:' + (e.message || e)); }
}

// Poll interval follows the game's fps_limit (settings.save, hot-reloaded).
let fpsLimit = FALLBACK_FPS, fpsMtime = 0, currentPollMs = Math.round(1000 / FALLBACK_FPS);
function refreshPollInterval() {
  try {
    const st = fs.statSync(PATHS.gameSettings);
    if (st.mtimeMs !== fpsMtime) {
      fpsMtime = st.mtimeMs;
      const s = JSON.parse(fs.readFileSync(PATHS.gameSettings, 'utf8'));
      fpsLimit = Math.min(240, Math.max(30, s.fps_limit || FALLBACK_FPS));
      currentPollMs = Math.max(4, Math.round(1000 / fpsLimit));
      log(`FPS LIMIT: ${fpsLimit} → poll every ${currentPollMs}ms`);
    }
  } catch (_) {}
  return currentPollMs;
}

// ============================================================================
// HTTP SERVER
//   GET /positions — full state snapshot (renderer polls this)
//   GET /dump     — log the map scene tree on next map poll (debug tool)
// ============================================================================
const server = http.createServer((req, res) => {
  const headers = { 'Content-Type': 'application/json', 'Access-Control-Allow-Origin': '*', 'Access-Control-Allow-Methods': 'GET,OPTIONS', 'Access-Control-Allow-Headers': '*' };
  if (req.method === 'OPTIONS') { res.writeHead(204, headers); res.end(); return; }
  if (req.url === '/positions') { res.writeHead(200, headers); res.end(JSON.stringify(snapshot)); return; }
  if (req.url === '/dump') { dumpRequested = true; res.writeHead(200, headers); res.end('{"ok":true,"note":"open the map; tree goes to the engine log"}'); return; }
  res.writeHead(404, headers); res.end('{}');
});
server.listen(PORT, '127.0.0.1', () => log(`Server :${PORT}  Log: ${PATHS.log}`));

process.on('uncaughtException', e => log('CRASH:', e));
function loop() { poll(); setTimeout(loop, refreshPollInterval()); }
refreshPollInterval();
loop();
