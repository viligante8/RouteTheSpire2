/**
 * Reader factory. Selects the memory reader by env OVERLAY_READER (default
 * 'hearthsim'). All readers return { godot, dotnet, win32 } exposing the method
 * surface in interface.md; overlay.mjs is reader-agnostic downstream.
 */
import * as hearthsim from './hearthsim.mjs';
import * as vendored from './vendored.mjs';

const READERS = { hearthsim, vendored };

export function createReader(pid, ctx) {
  // Default 'vendored' = standalone: memory engine loaded from in-repo vendor/,
  // no Untapped Companion install required. 'hearthsim' loads the same binaries
  // from the installed Companion (kept for A/B gating / fallback).
  const name = process.env.OVERLAY_READER || 'vendored';
  const reader = READERS[name];
  if (!reader) throw new Error(`unknown OVERLAY_READER '${name}' (have: ${Object.keys(READERS).join(', ')})`);
  ctx.log(`READER: ${name}`);
  return reader.create(pid, ctx);
}
