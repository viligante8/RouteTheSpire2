/**
 * Pure unit tests for routing.mjs — no game needed.
 *   node harness/test-routing.mjs
 * Exit 0 all pass, 1 any fail.
 */
import { selectWeightProfile, goldAwareShopFactor, bestPath } from '../routing.mjs';

let fails = 0;
const eq = (name, got, want) => {
  const ok = JSON.stringify(got) === JSON.stringify(want);
  console.log(`${ok ? 'PASS' : 'FAIL'}  ${name}${ok ? '' : `  got=${JSON.stringify(got)} want=${JSON.stringify(want)}`}`);
  if (!ok) fails++;
};
const near = (name, got, want, eps = 1e-9) => {
  const ok = Math.abs(got - want) <= eps;
  console.log(`${ok ? 'PASS' : 'FAIL'}  ${name}${ok ? '' : `  got=${got} want=${want}`}`);
  if (!ok) fails++;
};

const cfg = {
  weights: { monster:1, elite:5, rest_site:3, shop:2, unknown:2, treasure:0, boss:0, ancient:0 },
  goldAware: { enabled:true, minUsefulGold:75, fullValueGold:250 },
  hpAdaptive: { enabled:true, thresholdPct:40, panicPct:15, defensive:{ rest_site:99, shop:6, unknown:3, monster:1, elite:-100 } },
};

// --- HP gradient endpoints & midpoint -------------------------------------
eq('t=0 at/above threshold', selectWeightProfile(cfg, 40).t, 0);
eq('normal weights above threshold', selectWeightProfile(cfg, 80).weights.elite, 5);
eq('t=1 at/below panic', selectWeightProfile(cfg, 15).t, 1);
eq('panic elite fully negative', selectWeightProfile(cfg, 10).weights.elite, -100);
eq('panic rest fully high', selectWeightProfile(cfg, 15).weights.rest_site, 99);
// midpoint HP 27.5% -> t=0.5: elite lerp 5 -> -100 = -47.5
near('mid elite lerp', selectWeightProfile(cfg, 27.5).weights.elite, -47.5);
eq('disabled hpAdaptive stays normal', selectWeightProfile({ ...cfg, hpAdaptive:{ ...cfg.hpAdaptive, enabled:false } }, 5).t, 0);

// --- gold-aware factor ----------------------------------------------------
near('gold below min -> 0', goldAwareShopFactor(cfg, 50), 0);
near('gold above full -> 1', goldAwareShopFactor(cfg, 300), 1);
near('gold mid -> ~0.5', goldAwareShopFactor(cfg, 162.5), 0.5, 1e-6);

// --- DP: elite-vs-safe lanes ----------------------------------------------
// cur -> A1(elite)->A2(rest)->BOSS   OR   cur -> B1(unknown)->B2(unknown)->BOSS
const pts = new Map([
  ['cur', { type:'monster', children:['A1','B1'] }],
  ['A1',  { type:'elite',     children:['A2'] }],
  ['A2',  { type:'rest_site', children:['BOSS'] }],
  ['B1',  { type:'unknown',   children:['B2'] }],
  ['B2',  { type:'unknown',   children:['BOSS'] }],
  ['BOSS',{ type:'boss',      children:[] }],
]);
const wf = weights => t => weights[t] ?? 1;

// Normal: elite lane (5+3=8) beats safe lane (2+2=4) — elites are rewarding.
eq('normal routes through elite+rest', bestPath(pts, 'cur', wf(selectWeightProfile(cfg, 80).weights)), ['A1','A2','BOSS']);
// Panic: elite lane (-100+99=-1) loses to safe lane (3+3=6) — avoids gated elite.
eq('panic avoids gated elite', bestPath(pts, 'cur', wf(selectWeightProfile(cfg, 10).weights)), ['B1','B2','BOSS']);

// --- DP: forced elite (no alternative) still returns a path ----------------
const forced = new Map([
  ['cur', { type:'monster', children:['E'] }],
  ['E',   { type:'elite',   children:['BOSS'] }],
  ['BOSS',{ type:'boss',    children:[] }],
]);
eq('forced elite still routed (least-bad)', bestPath(forced, 'cur', wf(selectWeightProfile(cfg, 10).weights)), ['E','BOSS']);

console.log(fails ? `\n${fails} FAILED` : '\nALL PASS');
process.exit(fails ? 1 : 0);
