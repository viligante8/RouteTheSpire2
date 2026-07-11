/**
 * Differential check for two /positions snapshots.
 *   node harness/diff.mjs <a.json> <b.json> [epsPx]
 * Treats reader-independent, environment fields (focused, pollMs) as ignored.
 * Discrete fields must match EXACTLY; geometry within epsPx (default 0.01).
 * Nodes matched by coord so path order can't cause false diffs.
 * Exit 0 = PASS, 1 = FAIL.
 */
import fs from 'fs';

const [, , aPath, bPath, epsArg] = process.argv;
if (!aPath || !bPath) { console.error('usage: diff.mjs <a.json> <b.json> [epsPx]'); process.exit(2); }
const eps = epsArg != null ? Number(epsArg) : 0.01;
const A = JSON.parse(fs.readFileSync(aPath, 'utf8'));
const B = JSON.parse(fs.readFileSync(bPath, 'utf8'));

const problems = [];
const exact = (k, a, b) => { if (a !== b) problems.push(`discrete ${k}: ${a} != ${b}`); };
const near = (k, a, b) => { if (Math.abs(a - b) > eps) problems.push(`geometry ${k}: ${a} vs ${b} (|d|=${Math.abs(a - b).toFixed(4)} > ${eps})`); };

// top-level discrete
for (const k of ['mapOpen', 'width', 'height', 'profile']) exact(k, A[k], B[k]);
// top-level geometry
for (const k of ['x', 'y', 'w', 'h', 'zoom', 'clipTop']) near(k, A[k], B[k]);

// nodes matched by coord
exact('mapNodes.length', A.mapNodes.length, B.mapNodes.length);
const bByCoord = new Map(B.mapNodes.map(n => [n.coord, n]));
for (const a of A.mapNodes) {
  const b = bByCoord.get(a.coord);
  if (!b) { problems.push(`node ${a.coord}: missing in B`); continue; }
  exact(`node ${a.coord} type`, a.type, b.type);
  near(`node ${a.coord} x`, a.x, b.x);
  near(`node ${a.coord} y`, a.y, b.y);
  near(`node ${a.coord} w`, a.width, b.width);
  near(`node ${a.coord} h`, a.height, b.height);
}

// path polyline
exact('mapPath.length', A.mapPath.length, B.mapPath.length);
for (let i = 0; i < Math.min(A.mapPath.length, B.mapPath.length); i++) {
  near(`path[${i}] x`, A.mapPath[i].x, B.mapPath[i].x);
  near(`path[${i}] y`, A.mapPath[i].y, B.mapPath[i].y);
}

if (problems.length) {
  console.log(`FAIL (${problems.length} diffs, eps=${eps}px)`);
  for (const p of problems.slice(0, 40)) console.log('  ' + p);
  if (problems.length > 40) console.log(`  ... +${problems.length - 40} more`);
  process.exit(1);
} else {
  console.log(`PASS — ${A.mapNodes.length} nodes, ${A.mapPath.length} path pts match within ${eps}px (ignored: focused, pollMs)`);
  process.exit(0);
}
