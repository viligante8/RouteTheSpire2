#!/usr/bin/env bash
# Back-to-back A/B gate: run readerA then readerB against the SAME live game
# state, capture each /positions, diff them. Controls for game-state drift by
# running seconds apart while the map is held still.
#   harness/gate-ab.sh <pid> [readerA] [readerB] [epsPx]
set -u
PID="${1:?usage: gate-ab.sh <pid> [readerA readerB epsPx]}"
A="${2:-hearthsim}"
B="${3:-vendored}"
EPS="${4:-0.05}"
cd "$(dirname "$0")/.."
OUT=harness
kill_engine() { powershell -NoProfile -Command "Get-CimInstance Win32_Process | Where-Object { \$_.CommandLine -like '*overlay.mjs*' } | ForEach-Object { Stop-Process -Id \$_.ProcessId -Force }" >/dev/null 2>&1; sleep 1; }

run_capture() { # reader -> outfile
  local reader="$1" out="$2"
  kill_engine
  OVERLAY_READER="$reader" node overlay.mjs "$PID" > "$TEMP/eng-$reader.log" 2>&1 &
  sleep 4
  curl -s http://127.0.0.1:19999/positions > "$out"
  kill_engine
}

echo "A=$A  B=$B  pid=$PID  eps=$EPS"
run_capture "$A" "$OUT/ab-$A.json"
run_capture "$B" "$OUT/ab-$B.json"
node -e "const s=require('./$OUT/ab-$A.json');console.log('A: mapOpen',s.mapOpen,'nodes',s.mapNodes.length,'wh',s.width,s.height)"
node -e "const s=require('./$OUT/ab-$B.json');console.log('B: mapOpen',s.mapOpen,'nodes',s.mapNodes.length,'wh',s.width,s.height)"
echo "=== diff A vs B ==="
node harness/diff.mjs "$OUT/ab-$A.json" "$OUT/ab-$B.json" "$EPS"
