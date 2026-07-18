/**
 * Pure routing logic (no game/memory deps) so it can be unit-tested with
 * synthetic graphs — see harness/test-routing.mjs.
 *
 * Two dynamic-routing features scale weights off live stats; with both disabled
 * you get the plain static "best route" over the base weights.
 *
 *   goldAware  — scales the SHOP weight 0..1 by current gold.
 *   hpAdaptive — HP-aware defensive gradient: as HP falls from thresholdPct to
 *                panicPct, each weight lerps from its base value toward the
 *                `defensive` (panic) value. panic weights may be NEGATIVE to
 *                actively avoid a room (e.g. elite:-10 steers around elite
 *                lanes, not merely declining to value them).
 */

const clamp01 = x => Math.max(0, Math.min(1, x));

// gold-aware shop multiplier 0..1 (×0 at/below minUsefulGold, ×1 at/above fullValueGold).
export function goldAwareShopFactor(cfg, gold) {
  const G = cfg.goldAware;
  if (!G || !G.enabled) return 1;
  return clamp01((gold - G.minUsefulGold) / Math.max(1, G.fullValueGold - G.minUsefulGold));
}

/**
 * HP-aware weight set. Returns { weights, profile, t }:
 *   t = 0 at/above thresholdPct (normal), 1 at/below panicPct (full panic),
 *       linear between. weights = base lerped toward `defensive` by t.
 * hpPct is the party-MINIMUM HP% (co-op: most-conservative member).
 */
export function selectWeightProfile(cfg, hpPct) {
  const hp = cfg.hpAdaptive;
  if (!hp || !hp.enabled) return { weights: { ...cfg.weights }, profile: 'normal', t: 0 };
  const span = Math.max(1, hp.thresholdPct - hp.panicPct);
  const t = clamp01((hp.thresholdPct - hpPct) / span);
  if (t <= 0) return { weights: { ...cfg.weights }, profile: 'normal', t: 0 };
  const weights = { ...cfg.weights };
  for (const [k, panicVal] of Object.entries(hp.defensive || {})) {
    const base = cfg.weights[k] ?? 0;
    weights[k] = base + (panicVal - base) * t; // lerp base -> panic
  }
  return { weights, profile: 'defensive', t };
}

/**
 * Max-sum best path over the DAG from curKey to a leaf (boss).
 *   best(k).score = nodeWeight(k) + max(best(child).score)   (leaf: just nodeWeight)
 * Supports NEGATIVE weights: no clamping, -Infinity sentinel. Safe because every
 * path from a node to the boss is the same length (row-structured map), so
 * max-sum has no length bias. Returns the path as an ordered array of keys
 * (excluding curKey), or [] if curKey has no children.
 */
export function bestPath(pts, curKey, nodeWeight) {
  const memo = new Map();
  const best = k => {
    if (memo.has(k)) return memo.get(k);
    const p = pts.get(k);
    if (!p) { const r = { score: 0, next: null }; memo.set(k, r); return r; }
    let bs = -Infinity, bn = null;
    for (const c of p.children) { const r = best(c); if (r.score > bs) { bs = r.score; bn = c; } }
    const childContrib = bn === null ? 0 : bs; // leaf: no downstream contribution
    const res = { score: childContrib + nodeWeight(p.type), next: bn };
    memo.set(k, res); return res;
  };
  const path = [];
  if (curKey && pts.has(curKey)) {
    let bs = -Infinity, k = null;
    for (const c of (pts.get(curKey).children || [])) { const r = best(c); if (r.score > bs) { bs = r.score; k = c; } }
    while (k) { path.push(k); k = best(k).next; }
  }
  return path;
}
