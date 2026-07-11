/**
 * Reader factory. Selects the memory reader by env OVERLAY_READER (default
 * 'hearthsim'). All readers return { godot, dotnet, win32 } exposing the method
 * surface in interface.md; overlay.mjs is reader-agnostic downstream.
 */
import * as hearthsim from './hearthsim.mjs';

const READERS = { hearthsim };

export function createReader(pid, ctx) {
  const name = process.env.OVERLAY_READER || 'hearthsim';
  const reader = READERS[name];
  if (!reader) throw new Error(`unknown OVERLAY_READER '${name}' (have: ${Object.keys(READERS).join(', ')})`);
  ctx.log(`READER: ${name}`);
  return reader.create(pid, ctx);
}
