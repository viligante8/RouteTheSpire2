/**
 * vendored reader — same HearthSim untapped-scry engine as 'hearthsim', but
 * loaded from the in-repo vendor/ copies instead of the installed Untapped
 * Companion. This makes the overlay standalone: it runs with Untapped NOT
 * installed. Identical binaries, so output is bit-identical to 'hearthsim'
 * (gate against harness/golden at eps 0).
 *
 * win32: the current 'hearthsim' reader loads untapped-node-native's JS wrapper;
 * overlay.mjs only uses getWindowInfo, which the wrapper forwards verbatim to the
 * native addon — so here we require the .node directly and expose just that.
 */
import { createRequire } from 'module';
import { fileURLToPath } from 'url';
import path from 'path';
const require = createRequire(import.meta.url);
const vendorDir = path.join(path.dirname(fileURLToPath(import.meta.url)), '..', 'vendor');

export function create(pid, { BIND, log }) {
  const scryLib = require(path.join(vendorDir, 'untapped-scry.node'));
  const native = require(path.join(vendorDir, 'untapped-node-native.node'));
  const win32 = { getWindowInfo: (cls, title) => native.getWindowInfo(cls, title) };

  const raw = scryLib.Scry.connect(pid);
  log('Scry connected (vendored)');
  const godot = new scryLib.GodotScry(raw).getGodotEngine(BIND.godotVersion, BIND.dotnetVersion);
  const dotnet = new scryLib.DotNetCoreScry(raw).getModule(BIND.scryModule, BIND.dotnetVersion);
  log('Engines ready (vendored)');

  return { godot, dotnet, win32, raw };
}
