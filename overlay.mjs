/**
 * STS2 Overlay Clone — exact untapped.gg clone for educational purposes
 * Architectured identically to untapped.gg's overlay engine:
 *   Scry → GodotContext → GameState readers → HTTP server → Renderer
 */

import { createRequire } from 'module';
import { fileURLToPath } from 'url';
import http from 'http';
import fs from 'fs';
const require = createRequire(import.meta.url);

const SCRY  = 'C:\\Users\\vilig\\AppData\\Local\\Programs\\untapped-companion\\resources\\app.asar.unpacked\\node_modules\\untapped-scry\\lib\\binding\\napi-v5\\untapped-scry.node';
const WIN32 = 'C:\\Users\\vilig\\AppData\\Local\\Programs\\untapped-companion\\resources\\app.asar.unpacked\\node_modules\\untapped-node-native\\lib\\index.js';
const GODOT_VER = "4.5.1"; const DOTNET_VER = "9.0.2"; const MODULE = "sts2";
const LOG = process.env.LOCALAPPDATA + '\\Temp\\sts2overlay\\clone-debug.log';
fs.writeFileSync(LOG, ''); // Clear log

function log(...args) { const m = args.join(' '); console.log(m); fs.appendFileSync(LOG, m + '\n'); }

const scry = require(SCRY);
const win32 = require(WIN32);

// ---- DotNet List<T> ----
class DNList {
  constructor(raw) { if(!raw){this.s=0;this.it=null;return} this.s=raw.get("_size")||0; this.it=raw.get("_items"); }
  get l(){return this.s} at(i){return i<0||i>=this.s||!this.it?null:this.it.at(i)}
}

// ---- Black bar correction (untapped.gg exact copy) ----
function getAspectRatio(setting, win) {
  const wa=win.width/win.height;
  switch(setting){case 1:return 4/3;case 2:return 16/10;case 3:return 16/9;case 4:return 21/9;default:return Math.max(1680/1260,Math.min(2580/1080,wa))}
}
function getContentRes(setting, fs, win) {
  const ar=getAspectRatio(setting,win),r={width:win.width,height:win.height,isFullscreen:fs},wa=win.width/win.height;
  if(wa>ar)r.height=r.width/ar;else r.width=r.height*ar;return r;
}
function adjBars(wr,res,hb){if(!res.isFullscreen&&!hb)return wr;const r=wr.width/wr.height,a=res.width/res.height,c={...wr};if(r<a){c.height=Math.floor(wr.width/a);c.y+=Math.floor((wr.height-c.height)/2)}else if(r>a){c.width=Math.floor(wr.height*a);c.x+=Math.floor((wr.width-c.width)/2)}return c}

// ---- Error suppression (untapped.gg pattern) ----
let ec=0,le='',lt=0;
function se(msg){ec++;const n=Date.now();if(ec>2&&(msg!==le||n-lt>10000))log('ERR:',msg);le=msg;lt=n}

// ============================================================
// GODOT CONTEXT (untapped.gg's GodotContext class clone)
// ============================================================
// Bridges GodotScry (native Godot engine) + DotNetCoreScry (.NET runtime)
// getClass → DotNetCoreClass → .get("field") → DotNetCoreObject
// getControl(NativePtr) → GodotControl → .getPosition()/.getSize()/.isVisible()
// getNode(NativePtr) → GodotNode → .getChildren()/.getName()/.getDotNetCoreObject()

/**
 * CARD_HOLDER_CLASS: The DotNet class name used to identify card holder game objects.
 * In STS2, all clickable card objects wrap NGridCardHolder. untapped.gg filters
 * Godot node children by this class name to find individual card positions.
 */
const CARD_HOLDER_CLASS = "MegaCrit.Sts2.Core.Nodes.Cards.Holders.NGridCardHolder";

function getPid() {
  const arg=process.argv[2];if(arg)return parseInt(arg);
  return parseInt(require('child_process').execSync('powershell -c "(Get-Process SlayTheSpire2 -ErrorAction SilentlyContinue | Select -First 1).Id"',{encoding:'utf8'}).trim());
}

const pid=getPid();if(!pid){log('STS2 not running');process.exit(1)}
log(`PID: ${pid}`);

const raw=scry.Scry.connect(pid);log('Scry connected');
const godot=new scry.GodotScry(raw).getGodotEngine(GODOT_VER,DOTNET_VER);
const dotnet=new scry.DotNetCoreScry(raw).getModule(MODULE,DOTNET_VER);
log('Engines ready');

// ============================================================
// CARD DETECTION (exact untapped.gg approach)
// ============================================================
let lastOverlayCount = -1, lastOvClass = '', lastOvIdx = -1;
function getCardPositions(gui, sw, sh, zoom) {
  const cards = [];
  try {
    const overObj = gui.get('Overlays');
    if (!overObj) { log('CARD: Overlays null'); return cards; }
    const overList = overObj.get('_overlays');
    if (!overList) { log('CARD: _overlays null'); return cards; }
    const overlays = new DNList(overList);
    if (overlays.l !== lastOverlayCount) { log(`CARD: ${overlays.l} overlays`); lastOverlayCount = overlays.l; }

    for (let i = 0; i < overlays.l; i++) {
      const ov = overlays.at(i);
      if (!ov) { log(`CARD: overlay[${i}] null`); continue; }
      const cn = ov.getClassName();
      if (cn !== lastOvClass || i !== lastOvIdx) { log(`  [${i}] = ${cn}`); lastOvClass = cn; lastOvIdx = i; }

      // untapped.gg pattern: each overlay type has a _cardRow property (CardRowControl)
      // which is a Godot node. We walk its children filtering by NGridCardHolder.
      let cardHolders = [];

      if (cn.includes('CardReward') || cn.includes('ChooseACard') || cn.includes('CardGrid') || cn.includes('CardSelection')) {
        try {
          const cardRow = ov.get('_cardRow');
          if (!cardRow) { log(`  _cardRow null`); continue; }
          const nativePtr = cardRow.get('NativePtr');
          if (!nativePtr) { log(`  NativePtr null`); continue; }
          const rowNode = godot.getNode(nativePtr);
          if (!rowNode) { log(`  getNode null`); continue; }
          const children = rowNode.getChildren();
          log(`  Godot children: ${children.length}`);

          for (const child of children) {
            try {
              const dobj = child.getDotNetCoreObject(dotnet);
              if (!dobj) { log(`    child: ${child.getName()} (no DotNet)`); continue; }
              const dcn = dobj.getClassName();
              if (dcn === CARD_HOLDER_CLASS) {
                // This is a card holder. Read position via control, size via _hitbox.
                const holderPtr = dobj.get('NativePtr');
                if (!holderPtr) continue;
                const ctrl = godot.getControl(holderPtr);
                if (!ctrl || !ctrl.isVisible()) continue;

                const pos = ctrl.getGlobalPosition();
                const loc = ctrl.getPosition();
                const off = ctrl.getOffset();
                const scl = ctrl.getScale();

                let sz = [0, 0];
                try {
                  const hitbox = dobj.get('_hitbox');
                  if (hitbox) {
                    const hbPtr = hitbox.get('NativePtr');
                    if (hbPtr) {
                      const hbCtrl = godot.getControl(hbPtr);
                      if (hbCtrl) sz = hbCtrl.getSize();
                    }
                  }
                } catch (_) {}
                if (sz[0] === 0 && sz[1] === 0) sz = ctrl.getSize();

                let cardId = '?';
                try {
                  const baseCard = dobj.get('_baseCard');
                  if (baseCard) {
                    const id = baseCard.get('Id');
                    if (id) cardId = id.get('Entry');
                  }
                } catch (_) {}

                cards.push({
                  x: pos[0], y: pos[1],
                  width: sz[0], height: sz[1],
                  scaleX: scl[0], scaleY: scl[1],
                  id: cardId, label: cardId
                });
                log(`    CARD: ${cardId} global=(${pos[0]},${pos[1]}) local=(${loc[0]},${loc[1]}) offset=(${off[0]},${off[1]}) scale=(${scl[0]},${scl[1]}) hitbox=${sz[0]}x${sz[1]} content=${sw}x${sh} zoom=${zoom}`);
              }
            } catch(e){}
          }
        } catch(e) { log(`  cardRow error: ${e.message}`); }
      } else if (cn.includes('Bundle')) {
        // Bundle preview: _bundlePreviewContainer children
        try {
          const preview = ov.get('_bundlePreviewContainer');
          if (!preview) continue;
          const ptr = preview.get('NativePtr');
          if (!ptr) continue;
          const pNode = godot.getNode(ptr);
          if (!pNode) continue;
          const children = pNode.getChildren();
          for (const child of children) {
            try {
              const ctrl = godot.getControl(child.getBaseAddress());
              if (ctrl && ctrl.isVisible()) {
                const pos = ctrl.getPosition(); const sz = ctrl.getSize();
                cards.push({ x: pos[0]/sw, y: pos[1]/sh, width: sz[0]/sw, height: sz[1]/sh, id: 'bundle', name: 'BundleCard' });
              }
            } catch(_){}
          }
        } catch(_) {}
      }
    }
  } catch(e) { log('CARD error:', e.message||e); }
  return cards;
}

// ============================================================
// MAP NODES (original work — untapped.gg does NOT draw on map)
// Technique learned from studying their engine:
//  - Map open state lives at GlobalUi.MapScreen.IsOpen (bool)
//  - Positions must be computed by summing each Control's LOCAL
//    offset up the parent chain until a fullscreen ancestor,
//    because Godot's cached global transform can go stale.
//    Local offsets are always fresh → tracks scrolling perfectly.
// ============================================================

// Sum EVERY local offset from node up to (exclusive) the given root node.
// Includes scroll containers like TheMap whose offset changes as you scroll,
// so positions stay live. No fullscreen heuristic — map has full-size
// containers nested INSIDE the scrolled layer that would falsely stop the walk.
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

// One-shot tree dump for discovering map node class names.
let mapDumped = false;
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

// ---- Save-file map graph + optimal path ----
const SAVE_FILE = 'C:\\Users\\vilig\\AppData\\Roaming\\SlayTheSpire2\\steam\\76561198025429116\\profile1\\saves\\current_run.save';
const WEIGHTS_FILE = fileURLToPath(new URL('./weights.json', import.meta.url));
const DEFAULT_WEIGHTS = { monster:1, elite:5, rest_site:3, shop:2, treasure:4, unknown:2, boss:0, ancient:0 };
function loadWeights() {
  try { return { ...DEFAULT_WEIGHTS, ...JSON.parse(fs.readFileSync(WEIGHTS_FILE,'utf8')) }; }
  catch (_) { return { ...DEFAULT_WEIGHTS }; }
}
const ckey = c => `${c.col},${c.row}`;

let graphCache = null, saveMtime = 0, weightsMtime = 0;
function loadGraph() {
  try {
    const st = fs.statSync(SAVE_FILE);
    let wm = 0; try { wm = fs.statSync(WEIGHTS_FILE).mtimeMs; } catch(_) {}
    if (graphCache && st.mtimeMs === saveMtime && wm === weightsMtime) return graphCache;
    saveMtime = st.mtimeMs; weightsMtime = wm;
    const weights = loadWeights();
    const j = JSON.parse(fs.readFileSync(SAVE_FILE,'utf8'));
    const m = j.acts[j.current_act_index].saved_map;
    const pts = new Map();
    for (const p of m.points) pts.set(ckey(p.coord), { type:p.type, children:(p.children||[]).map(ckey) });
    if (m.boss) pts.set(ckey(m.boss.coord), { type:'boss', children:[] });
    if (m.start && m.start.coord) pts.set(ckey(m.start.coord), { type:m.start.type||'ancient', children:(m.start.children||[]).map(ckey) });
    // DP: best score from node to top (weights of nodes AFTER current)
    const memo = new Map();
    const best = k => {
      if (memo.has(k)) return memo.get(k);
      const p = pts.get(k);
      if (!p) { const r={score:0,next:null}; memo.set(k,r); return r; }
      let bs=-1, bn=null;
      for (const c of p.children) { const r=best(c); if (r.score>bs){bs=r.score;bn=c;} }
      const res = { score:(bs<0?0:bs)+(weights[p.type]??1), next:bn };
      memo.set(k,res); return res;
    };
    // visited_map_coords = array of visited coords in order; last = current position
    const v = j.visited_map_coords;
    const curKey = (Array.isArray(v) && v.length) ? ckey(v[v.length-1])
                 : (m.start && m.start.coord) ? ckey(m.start.coord) : null;
    const path = [];
    if (curKey && pts.has(curKey)) {
      // pick best child of current position, then follow chain
      let bs=-1, k=null;
      for (const c of (pts.get(curKey).children||[])) { const r=best(c); if (r.score>bs){bs=r.score;k=c;} }
      while (k) { path.push(k); k = best(k).next; }
    }
    graphCache = { pts, path: new Set(path), pathOrder: path, current: curKey };
    log(`GRAPH: ${pts.size} pts, cur=${curKey}, path=${path.join(' > ')}`);
  } catch (e) { se('graph:'+(e.message||e)); graphCache = null; }
  return graphCache;
}

// ---- Map point coord discovery ----
// Instance objects don't support getFieldNames() (that's Mono-class-only in this
// scry build), so: 1) probe candidate field names, 2) geometry fallback.
const COORD_CANDIDATES = ['Coord','_coord','coord','MapCoord','_mapCoord','_point','Point','_mapPoint','MapPoint','_model','Model','_data','_saveData'];
const COLROW_PAIRS = [['col','row'],['Col','Row'],['_col','_row']];
let coordField = undefined; // {field,colF,rowF} | null = use geometry
function findCoord(d) {
  if (coordField === null) return null;
  if (coordField === undefined) {
    coordField = null;
    for (const fn of COORD_CANDIDATES) {
      try {
        const v = d.get(fn);
        if (!v || typeof v.get !== 'function') continue;
        for (const [cf, rf] of COLROW_PAIRS) {
          try {
            const c = v.get(cf), r = v.get(rf);
            if (typeof c === 'number' && typeof r === 'number') { coordField = { field: fn, colF: cf, rowF: rf }; break; }
          } catch (_) {}
        }
        if (coordField) { log(`COORD FIELD: ${coordField.field}.${coordField.colF}/${coordField.rowF}`); break; }
      } catch (_) {}
    }
    if (!coordField) log('COORD FIELD: none found — geometry matching');
  }
  if (!coordField) return null;
  try {
    const v = d.get(coordField.field);
    if (!v) return null;
    const col = v.get(coordField.colF), row = v.get(coordField.rowF);
    return (typeof col === 'number' && typeof row === 'number') ? { col, row } : null;
  } catch (_) { return null; }
}

// Geometry fallback: all map points stay isVisible()=true even off-screen, so the
// visible set is the COMPLETE point set. Cluster by screen y → rows (bottom = row 0),
// sort each cluster by x → cols in ascending save order. Bijection per row.
function assignCoordsByGeometry(nodes, g) {
  if (!g) return;
  // save rows: row → sorted col list
  const saveRows = new Map();
  for (const [k, p] of g.pts) {
    const [col, row] = k.split(',').map(Number);
    if (!saveRows.has(row)) saveRows.set(row, []);
    saveRows.get(row).push(col);
  }
  const rowNums = [...saveRows.keys()].sort((a, b) => a - b);
  for (const r of rowNums) saveRows.get(r).sort((a, b) => a - b);
  // screen clusters by y (row spacing ~150px, jitter small)
  const sorted = [...nodes].sort((a, b) => b.y - a.y); // biggest y (bottom) first
  const clusters = [];
  for (const n of sorted) {
    const last = clusters[clusters.length - 1];
    if (last && Math.abs(last[0].y - n.y) < 60) last.push(n);
    else clusters.push([n]);
  }
  if (clusters.length !== rowNums.length) { se(`geom: ${clusters.length} clusters vs ${rowNums.length} rows`); return; }
  for (let i = 0; i < clusters.length; i++) {
    const row = rowNums[i]; // bottom cluster ↔ lowest row number
    const cols = saveRows.get(row);
    const cl = clusters[i].sort((a, b) => a.x - b.x);
    if (cl.length !== cols.length) { se(`geom: row ${row} ${cl.length} vs ${cols.length}`); continue; }
    for (let c = 0; c < cl.length; c++) cl[c].coord = `${cols[c]},${row}`;
  }
}

// Only actual travel points: NNormalMapPoint / NBossMapPoint / NAncientMapPoint / etc.
// Excludes NMapClearButton, NMapLegendItem, NMapMarker, NMapBg, NMapDrawings.
const MAP_POINT_RE = /Screens\.Map\.N\w*MapPoint$/;

// Known structure (from live tree dump):
//   MapScreen → TheMap (scroll container) → Points → [map point controls]
function findChildByName(node, name) {
  try { for (const ch of node.getChildren()) { try { if (ch.getName() === name) return ch; } catch (_) {} } } catch (_) {}
  return null;
}

function collectMapNodes(msNode, out) {
  const rootAddr = msNode.getBaseAddress();
  const theMap = findChildByName(msNode, 'TheMap');
  if (!theMap) return null;
  const points = findChildByName(theMap, 'Points');
  if (!points) return null;
  const g = loadGraph();
  const byCoord = new Map();
  let kids = [];
  try { kids = points.getChildren(); } catch (_) { return null; }
  for (const ch of kids) {
    if (out.length > 128) break;
    try {
      const d = ch.getDotNetCoreObject(dotnet);
      const cls = d ? d.getClassName() : '';
      if (!cls || !MAP_POINT_RE.test(cls)) continue;
      const ctrl = godot.getControl(ch.getBaseAddress());
      if (!ctrl || !ctrl.isVisible()) continue;
      const [gx, gy] = sumToRoot(ch, rootAddr);
      const sz = ctrl.getSize();
      const node = { x: gx, y: gy, width: sz[0], height: sz[1], cls: cls.split('.').pop(), type: null, onPath: false };
      const coord = findCoord(d);
      if (coord) node.coord = `${coord.col},${coord.row}`;
      out.push(node);
    } catch (_) {}
  }
  if (out.some(n => !n.coord)) assignCoordsByGeometry(out, g);
  // apply graph info + build path polyline
  for (const n of out) {
    if (!n.coord || !g) continue;
    const p = g.pts.get(n.coord);
    if (p) { n.type = p.type; n.onPath = g.path.has(n.coord); }
    byCoord.set(n.coord, n);
  }
  if (g && g.pathOrder.length) {
    const line = [];
    for (const k of g.pathOrder) { const n = byCoord.get(k); if (n) line.push({ x: n.x + n.width/2, y: n.y + n.height/2 }); }
    return line;
  }
  return null;
}

function getMapState(gui, sw, sh) {
  const r = { open: false, nodes: [], pathLine: [] };
  try {
    const ms = gui.get('MapScreen');
    if (!ms) return r;
    r.open = ms.get('IsOpen') === true;
    if (!r.open) { mapDumped = false; return r; }
    const ptr = ms.get('NativePtr');
    if (!ptr) return r;
    const msNode = godot.getNode(ptr);
    if (!msNode) return r;
    if (!mapDumped) { mapDumped = true; log('=== MAP TREE DUMP ==='); dumpTree(msNode, 0, 6); log('=== END DUMP ==='); }
    r.pathLine = collectMapNodes(msNode, r.nodes) || [];
  } catch (e) { se('map:' + (e.message || e)); }
  return r;
}

// ---- Hover tips ----
function getHoverTips(gui, sw, sh) {
  const tips=[];
  try {
    const htClass=dotnet.getClass('MegaCrit.Sts2.Core.Nodes.HoverTips.NHoverTipSet');
    const dict=htClass.get('_activeHoverTips');
    if(!dict)return tips; const count=dict.get('_count'); if(!count||count<=0)return tips;
    const entries=dict.get('_entries');if(!entries)return tips;
    for(let i=0;i<entries.length;i++){
      const e=entries.at(i);if(!e||e.get('key')===null)continue;
      const val=e.get('value');if(!val)continue;
      const tp=godot.getControl(val.get('NativePtr')).getPosition();
      const ct=val.get('_cardHoverTipContainer');
      if(ct){const cc=godot.getControl(ct.get('NativePtr'));tips.push({x:(tp[0]+cc.getPosition()[0])/sw,y:(tp[1]+cc.getPosition()[1])/sh,width:cc.getSize()[0]/sw,height:cc.getSize()[1]/sh,type:'card'});}
      const tt=val.get('_textHoverTipContainer');
      if(tt){const tc=godot.getControl(tt.get('NativePtr')),tcp=tc.getPosition(),ks=tt.get('_children');if(ks){for(let j=0;j<ks.length;j++){const ch=ks.at(j);if(!ch)continue;const ctl=godot.getControl(ch.get('NativePtr')),sz=ctl.getSize();if(sz[0]===0)continue;tips.push({x:(tp[0]+tcp[0]+ctl.getPosition()[0])/sw,y:(tp[1]+tcp[1]+ctl.getPosition()[1])/sh,width:sz[0]/sw,height:sz[1]/sh,type:'text'});}}}
    }
  } catch(_){}
  return tips;
}

// ---- State ----
let cd={x:0,y:0,w:0,h:0,zoom:1,width:0,height:0,cards:[],tips:[],mapOpen:false,mapNodes:[]};
let set={isFullscreen:false,aspectRatioSetting:0};
let lastScene='';

async function poll(){
  try {
    const wi=win32.getWindowInfo("Engine","Slay the Spire 2");
    if(!wi||!wi.exists)return;
    const wr={x:wi.rect.x,y:wi.rect.y,width:wi.rect.width,height:wi.rect.height};

    const ngClass=dotnet.getClass('MegaCrit.Sts2.Core.Nodes.NGame');
    if(!ngClass){se('NGame class null');return}
    const ng=ngClass.get('Instance');
    if(!ng){se('NGame null');return}
    const ngPtr=ng.get('NativePtr');
    const ngCtrl=godot.getControl(ngPtr);
    const sw=ngCtrl.getSize()[0],sh=ngCtrl.getSize()[1];
    const scene=ng.get('RootSceneContainer').get('_currentScene');
    const sn=scene.getClassName();
    if(sn!==lastScene){log(`SCENE: ${sn}`);lastScene=sn}

    try{const s=dotnet.getClass('MegaCrit.Sts2.Core.Saves.SettingsSave');set.isFullscreen=s.get('Fullscreen')??false;set.aspectRatioSetting=s.get('AspectRatioSetting')??0}catch(_){}
    const cr=getContentRes(set.aspectRatioSetting,set.isFullscreen,wr);
    const adj=adjBars(wr,cr,true);
    const zoom=(adj.width*cr.height/cr.width)/1080;

    let cards=[],tips=[],map={open:false,nodes:[],pathLine:[]};
    if(sn==='MegaCrit.Sts2.Core.Nodes.NRun'){
      const gui=scene.get('GlobalUi');
      map=getMapState(gui,sw,sh);
      if(!map.open){ // map covers screen; skip card/tip reads while open
        cards=getCardPositions(gui,sw,sh);
        tips=getHoverTips(gui,sw,sh);
      }
    }
    cd={x:adj.x,y:adj.y,w:adj.width,h:adj.height,zoom,cards,tips,mapOpen:map.open,mapNodes:map.nodes,mapPath:map.pathLine,width:sw,height:sh};
  } catch(e){se('poll:'+(e.message||e))}
}

// ---- HTTP server ----
const server=http.createServer((req,res)=>{
  const cors={'Content-Type':'application/json','Access-Control-Allow-Origin':'*','Access-Control-Allow-Methods':'GET,OPTIONS','Access-Control-Allow-Headers':'*'};
  if(req.method==='OPTIONS'){res.writeHead(204,cors);res.end();return}
  if(req.url==='/positions'){
    res.writeHead(200,cors);
    res.end(JSON.stringify(cd));
  } else {res.writeHead(404,cors);res.end('{}')}
});
const PORT=19999;
server.listen(PORT,'127.0.0.1',()=>log(`Server :${PORT}  Log: ${LOG}`));

process.on('uncaughtException',e=>log('CRASH:',e));
setInterval(poll,66);poll();
