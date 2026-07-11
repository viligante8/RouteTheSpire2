/**
 * hearthsim reader — passthrough over HearthSim's untapped-scry (the current,
 * default engine). Objects returned by the scry lib already expose the exact
 * method surface overlay.mjs uses (see interface.md), so this is a thin wrapper:
 * connect + acquire the Godot/.NET engines, and load the win32 helper. Zero
 * behavior change vs the inline code it replaced.
 */
import { createRequire } from 'module';
const require = createRequire(import.meta.url);

export function create(pid, { BIND, PATHS, log }) {
  const scryLib = require(PATHS.scry);
  const win32 = require(PATHS.win32);

  const raw = scryLib.Scry.connect(pid);
  log('Scry connected');
  const godot = new scryLib.GodotScry(raw).getGodotEngine(BIND.godotVersion, BIND.dotnetVersion);
  const dotnet = new scryLib.DotNetCoreScry(raw).getModule(BIND.scryModule, BIND.dotnetVersion);
  log('Engines ready');

  return { godot, dotnet, win32, raw };
}
