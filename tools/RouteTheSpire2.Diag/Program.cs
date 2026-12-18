using System.Diagnostics;
using RouteTheSpire2.Core.Engine;
using RouteTheSpire2.Core.Reader;
using RouteTheSpire2.Core.Routing;
using RouteTheSpire2.Core.Runs;

// RouteTheSpire2.Diag — offline/live diagnostic. Resolves the active run's optimal path
// from the save file (works with the game closed) and reports reader attach status.
// This is the harness entry point for the Stage-1 differential gate against harness/golden.

var bind = Bind.Load();
Console.WriteLine($"BIND: godot={bind.GodotVersion} dotnet={bind.DotnetVersion} " +
                  $"offsetsCalibrated={bind.OffsetsForCurrentVersion()?.IsCalibrated ?? false}");

// Resolve save root: arg[0], or the default Steam userdata location.
var saveRoot = args.Length > 0
    ? args[0]
    : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "SlayTheSpire2", "steam");

Console.WriteLine($"SAVE ROOT: {saveRoot}");

var locator = new SaveLocator(saveRoot);
foreach (var f in SaveLocator.FindSaveFiles(saveRoot, 0))
{
    var mtime = File.Exists(f) ? File.GetLastWriteTimeUtc(f).ToString("u") : "?";
    Console.WriteLine($"  found [{SaveLocator.KindOf(f)}] {f}  ({mtime})");
}
// Role is unknown until the reader attaches, so this is the freshest-of-either-kind answer.
var save = locator.Resolve();
Console.WriteLine($"SAVE FILE: {save ?? "(none — not in a run)"} [{locator.ResolvedKind?.ToString() ?? "-"}]");

if (save is not null)
{
    var cfg = RoutingConfig.Defaults();
    var text = File.ReadAllText(save);
    var graph = SaveGraph.BuildGraph(text, cfg);
    if (graph is null)
        Console.WriteLine("GRAPH: parse failed");
    else
        Console.WriteLine($"GRAPH: {graph.Points.Count} pts, cur={graph.CurKey}, party={graph.PartyCount}, " +
                          $"gold(min)={graph.Gold}, hp(min)={graph.MinHpPct:0}%, profile={graph.Profile}\n" +
                          $"PATH: {string.Join(" > ", graph.PathOrder)}");
}

// Reader attach (live only).
var proc = Process.GetProcessesByName("SlayTheSpire2").FirstOrDefault();
if (proc is null)
{
    Console.WriteLine("READER: game not running (managed reads skipped)");
    return;
}

var reader = new GameReader(bind);
var connected = reader.Connect(proc.Id);
Console.WriteLine($"READER: pid={proc.Id} attached={connected}");
if (!connected) return;

// MULTIPLAYER: which peer are we? RunManager.Instance.NetService's concrete class decides
// which run save is valid — and whether one exists at all (a joined client writes none).
var netSvc = reader.GetClass(bind.Classes.RunManager)
                   ?.GetObject(bind.Fields["runManagerInstance"])
                   ?.GetObject(bind.Fields["netService"]);
var roleName = netSvc is not null && bind.NetRoles.TryGetValue(netSvc.ClassName, out var rn) ? rn : null;
Console.WriteLine($"NET ROLE: {roleName ?? "unknown"}  (NetService={netSvc?.ClassName ?? "null"})");
if (roleName is not null && Enum.TryParse<NetRole>(roleName, ignoreCase: true, out var netRole))
{
    if (netRole.CanRouteFromSave())
    {
        var roleSave = new SaveLocator(saveRoot).Resolve(netRole.SaveKind());
        Console.WriteLine($"  save for this role: {roleSave ?? "(none — no route will be drawn)"}");
    }
    else
    {
        Console.WriteLine("  this peer writes NO run save — it is routed from the live RunState in memory");
    }
}
else if (netSvc is not null)
{
    Console.WriteLine("  UNMAPPED NetService class — add it to bind.manifest.json netRoles");
}

// ---- RUN SOURCE VALIDATION -----------------------------------------------------------
// The heap source is what serves a joined co-op client, whose route can NEVER be checked
// against a save file because none exists. Wherever a save DOES exist, both sources see the
// same run, so any disagreement here is a heap-reader defect that would otherwise only show
// up as a silently wrong route on someone else's screen. Run this in singleplayer and while
// hosting, on the map screen, before switching the engine to MemoryOnly.
{
    var roleForSources = roleName is not null && Enum.TryParse<NetRole>(roleName, ignoreCase: true, out var r)
        ? r : NetRole.Unknown;

    var saveSource = new SaveFileRunSource(new SaveLocator(saveRoot), Console.WriteLine);
    var memorySource = new MemoryRunSource(reader, bind, Console.WriteLine);

    var fromSave = saveSource.Observe(roleForSources);
    var fromMemory = memorySource.Observe(roleForSources);

    Console.WriteLine("RUN SOURCES:");
    Console.WriteLine($"  save   : {Describe(fromSave)}");
    Console.WriteLine($"  memory : {Describe(fromMemory)}");

    if (fromSave is null && fromMemory is null)
    {
        Console.WriteLine("  -> neither source sees a run (open the map during a run)");
    }
    else if (fromSave is null)
    {
        Console.WriteLine("  -> no save for this role; the heap is the only possible source (expected for a client)");
    }
    else if (fromMemory is null)
    {
        Console.WriteLine("  -> HEAP READ FAILED while a save exists — the memory source is not ready");
    }
    else if (RunObservations.Explain(fromSave, fromMemory) is { } difference)
    {
        Console.WriteLine($"  -> DIVERGENCE: {difference}");
    }
    else
    {
        var cfg = RoutingConfig.Defaults();
        var same = Router.Route(fromSave, cfg).PathOrder
            .SequenceEqual(Router.Route(fromMemory, cfg).PathOrder);
        Console.WriteLine(same
            ? "  -> AGREE (same graph, position, party and route) — safe to switch to MemoryOnly"
            : "  -> observations agree but routes differ — investigate before switching");
    }
}
Console.WriteLine();

var game = reader.GetClass(bind.Classes.Game);
Console.WriteLine(game is null
    ? $"CLASS {bind.Classes.Game}: NOT FOUND (check bind.manifest.json classes.game)"
    : $"CLASS {bind.Classes.Game}: {game.ClassName}");
if (game is null) return;

// Managed navigation the engine relies on: static Instance → nested fields → native ptr.
var inst = game.GetObject(bind.Fields["gameInstance"]);
Console.WriteLine($"  .{bind.Fields["gameInstance"]}: {(inst is null ? "null" : inst.ClassName)}");
if (inst is null) return;

var nativePtr = inst.GetPointer(bind.Fields["nativePtr"]);
Console.WriteLine($"  .{bind.Fields["nativePtr"]}: 0x{nativePtr:X}");

var root = inst.GetObject(bind.Fields["rootSceneContainer"]);
Console.WriteLine($"  .{bind.Fields["rootSceneContainer"]}: {(root is null ? "null" : root.ClassName)}");
var scene = root?.GetObject(bind.Fields["currentScene"]);
Console.WriteLine($"  .{bind.Fields["currentScene"]}: {(scene is null ? "null" : scene.ClassName)}");

// GlobalUi lives on the current scene (NRun), not NGame — NRun.Instance.GlobalUi.
var gui = scene?.GetObject(bind.Fields["globalUi"]);
Console.WriteLine($"  _currentScene.{bind.Fields["globalUi"]}: {(gui is null ? "null" : gui.ClassName)}");
var native = scene?.GetPointer(bind.Fields["nativePtr"]) ?? 0;
Console.WriteLine($"  _currentScene.{bind.Fields["nativePtr"]}: 0x{native:X}  (native Godot node — Stage 1 offset target)");

// Map-open detection is fully managed (no native offsets needed).
var mapScreen = gui?.GetObject(bind.Fields["mapScreen"]);
Console.WriteLine($"  GlobalUi.{bind.Fields["mapScreen"]}: {(mapScreen is null ? "null" : mapScreen.ClassName)}");
var isOpen = mapScreen?.GetBool(bind.Fields["mapIsOpen"]);
Console.WriteLine($"  MapScreen.{bind.Fields["mapIsOpen"]}: {(isOpen?.ToString() ?? "null")}");
var mapNative = mapScreen?.GetPointer(bind.Fields["nativePtr"]) ?? 0;
Console.WriteLine($"  MapScreen.{bind.Fields["nativePtr"]}: 0x{mapNative:X}  (native root for the map-point walk)");

// --- Stage 1b calibration spike ------------------------------------------------------
// Reach map-point wrappers via the managed heap (no native tree walk needed), read each
// one's native Control pointer, and scan its memory for the known 56x56 map-point size —
// the anchor that pins the Control size/position offsets (from golden geometry, not RE).
Console.WriteLine();
Console.WriteLine($"STAGE 1b — map-point native geometry (regex /{bind.Classes.MapPointRegex}/):");
var points = reader.EnumerateManaged(bind.Classes.MapPointRegex).ToList();
Console.WriteLine($"  heap map-point objects: {points.Count}");
var mem = reader.Memory;
var sizeOffsetHisto = new Dictionary<int, int>();
foreach (var p in points.Take(6))
{
    var np = p.GetPointer(bind.Fields["nativePtr"]);
    if (np == 0) { Console.WriteLine($"  {p.ClassName}: native=0 (skip)"); continue; }
    Console.WriteLine($"  {p.ClassName} native=0x{np:X}");
    foreach (var (off, val) in ScanFloatsNear(mem, np, 0x600, target: 56f, tol: 1.0f))
    {
        Console.WriteLine($"      +0x{off:X3}: {val:0.###}  (≈size?)");
        sizeOffsetHisto[off] = sizeOffsetHisto.GetValueOrDefault(off) + 1;
    }
}
if (sizeOffsetHisto.Count > 0)
{
    var best = sizeOffsetHisto.OrderByDescending(kv => kv.Value).First();
    Console.WriteLine($"  >> candidate size offset: +0x{best.Key:X} (seen in {best.Value} points)");

    // Dump the float window around the size cache for the first 3 points; the pair that
    // VARIES per point (while size stays 56) is the position cache (pos_cache).
    Console.WriteLine("  float window around size cache (offset: p0 / p1 / p2):");
    var sample = points.Take(3)
        .Select(p => p.GetPointer(bind.Fields["nativePtr"]))
        .Where(ptr => ptr != 0)
        .Select(ptr => { var b = new byte[0x40]; mem.ReadRaw(ptr + (ulong)(best.Key - 0x20), b); return b; })
        .ToList();
    if (sample.Count == 3)
        for (var off = 0; off + 4 <= 0x40; off += 4)
        {
            float A = BitConverter.ToSingle(sample[0], off), B = BitConverter.ToSingle(sample[1], off), C = BitConverter.ToSingle(sample[2], off);
            var abs = best.Key - 0x20 + off;
            var varies = !(A == B && B == C);
            Console.WriteLine($"    +0x{abs:X3}: {A,10:0.##} / {B,10:0.##} / {C,10:0.##}{(varies ? "  <-- varies (pos?)" : "")}");
        }
}

// Definitive node.parent offset: the offset whose upward pointer-walk from a map point
// REACHES the MapScreen native node. Scan every 8-byte slot; the parent pointer is the one
// that produces a valid ancestry chain terminating at (or passing through) MapScreen.
if (mapNative != 0 && points.Count > 0)
{
    var start = points[0].GetPointer(bind.Fields["nativePtr"]);
    Console.WriteLine($"  node.parent search (target MapScreen=0x{mapNative:X}) from 0x{start:X}:");
    for (var off = 8; off <= 0x200; off += 8)
    {
        ulong cur = start;
        var seen = new HashSet<ulong>();
        int hops = 0;
        var hit = false;
        while (cur != 0 && hops < 80 && seen.Add(cur))
        {
            var next = mem.ReadPointer(cur + (ulong)off);
            if (next == mapNative) { hit = true; break; }
            if (next < 0x10000000000UL || next > 0x2000000000000UL) break; // not a heap pointer
            cur = next;
            hops++;
        }
        if (hit) Console.WriteLine($"    +0x{off:X}: REACHES MapScreen in {hops + 1} hops   <== node.parent");
    }
}

// --- Validate: sumToRoot positions (calibrated offsets) reproduce the save-graph coords ----
if (mapNative != 0 && save is not null)
{
    const int OFF_POS = 0x4B8, OFF_SIZE = 0x4C0, OFF_PARENT = 0x128;
    var graph = SaveGraph.BuildGraph(File.ReadAllText(save), RoutingConfig.Defaults());
    if (graph is not null)
    {
        var geom = new List<RouteTheSpire2.Core.Geometry.GeomPoint>();
        foreach (var p in points)
        {
            var np = p.GetPointer(bind.Fields["nativePtr"]);
            if (np == 0) continue;
            double sx = 0, sy = 0;
            ulong cur = np;
            var seen = new HashSet<ulong>();
            var guard = 0;
            while (cur != 0 && cur != mapNative && seen.Add(cur) && guard++ < 40)
            {
                var pb = new byte[8];
                if (!mem.ReadRaw(cur + OFF_POS, pb)) break;
                sx += BitConverter.ToSingle(pb, 0);
                sy += BitConverter.ToSingle(pb, 4);
                cur = mem.ReadPointer(cur + OFF_PARENT);
            }
            geom.Add(new RouteTheSpire2.Core.Geometry.GeomPoint { X = sx, Y = sy });
        }
        Console.WriteLine();
        Console.WriteLine($"VALIDATION — summed {geom.Count} positions via sumToRoot (parent +0x{OFF_PARENT:X}):");
        var ys = geom.Select(g => g.Y).OrderBy(v => v).ToList();
        Console.WriteLine($"  Y range {ys.First():0} .. {ys.Last():0}; sample xy: " +
                          string.Join("  ", geom.Take(4).Select(g => $"({g.X:0},{g.Y:0})")));
        string? err = null;
        RouteTheSpire2.Core.Geometry.GeometryCoords.AssignByGeometry(geom, graph.Points.Keys, e => err ??= e);
        var assigned = geom.Count(g => g.Coord is not null);
        Console.WriteLine(err is null
            ? $"  geometry assignment: OK — {assigned}/{geom.Count} coords assigned, rows match the save graph  ✅ POSITIONS VERIFIED"
            : $"  geometry assignment: {err}  (Y-cluster spacing may need scaling — inspect Y range above)");
    }
}

// --- End-to-end: run the actual GameEngine and dump the snapshot it produces ---------------
reader.Dispose(); // release this attach before the engine opens its own
Console.WriteLine();
Console.WriteLine("ENGINE SNAPSHOT (full pipeline: managed nav → discovery → snapshot):");
using (var engineReader = new GameReader(bind))
{
    var weightsTmp = Path.Combine(Path.GetTempPath(), "rts2-diag-weights.json");
    var engine = new GameEngine(bind, engineReader, saveRoot, weightsTmp, null, _ => { });
    engine.TryConnect();
    engine.Tick();               // slow path: managed nav + discovery
    var snap = engine.ReadFrame(); // fast path: window + positions
    Console.WriteLine($"  mapOpen={snap.MapOpen} focused={snap.Focused} zoom={snap.Zoom:0.###} " +
                      $"clipTop={snap.ClipTop:0.#} profile={snap.Profile} nodes={snap.MapNodes.Count} path={snap.MapPath.Count}");
    Console.WriteLine($"  window x={snap.X:0} y={snap.Y:0} w={snap.W:0} h={snap.H:0} (device px={snap.Width:0}x{snap.Height:0})");
    foreach (var n in snap.MapNodes.Take(6))
        Console.WriteLine($"    {n.Coord,-6} {n.Type,-10} ({n.X,7:0.#},{n.Y,8:0.#}) {n.Width:0}x{n.Height:0}");
}

// local helper: report float offsets whose value is within tol of target
static IEnumerable<(int Off, float Val)> ScanFloatsNear(ProcessMemory mem, ulong baseAddr, int len, float target, float tol)
{
    var buf = new byte[len];
    if (!mem.ReadRaw(baseAddr, buf)) yield break;
    for (var off = 0; off + 4 <= len; off += 4)
    {
        var v = BitConverter.ToSingle(buf, off);
        if (float.IsFinite(v) && Math.Abs(v - target) <= tol) yield return (off, v);
    }
}


static string Describe(RunObservation? obs)
    => obs is null
        ? "(nothing observed)"
        : $"{obs.Points.Count} pts, cur={obs.CurrentKey ?? "(none)"}, party={obs.Party.Count}"
          + (obs.Party.Count > 0
              ? $", minHp={obs.Party.Min(p => p.HpPct):0}%, minGold={obs.Party.Min(p => p.Gold)}"
              : "");
