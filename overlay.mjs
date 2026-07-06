/**
 * STS2 Overlay Clone — exact untapped.gg clone for educational purposes
 * Architectured identically to untapped.gg's overlay engine:
 *   Scry → GodotContext → GameState readers → HTTP server → Renderer
 */

import { createRequire } from 'module';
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
let cd={x:0,y:0,w:0,h:0,zoom:1,width:0,height:0,cards:[],tips:[]};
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

    let cards=[],tips=[];
    if(sn==='MegaCrit.Sts2.Core.Nodes.NRun'){
      const gui=scene.get('GlobalUi');
      cards=getCardPositions(gui,sw,sh);
      tips=getHoverTips(gui,sw,sh);
    }
    cd={x:adj.x,y:adj.y,w:adj.width,h:adj.height,zoom,cards,tips,width:sw,height:sh};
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
setInterval(poll,200);poll();
