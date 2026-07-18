using System.Diagnostics;
using RouteTheSpire2.Core.Engine;
using RouteTheSpire2.Core.Reader;
using RouteTheSpire2.Core.Routing;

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
var save = locator.Resolve();
Console.WriteLine($"SAVE FILE: {save ?? "(none — not in a run)"}");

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

using var reader = new GameReader(bind);
var connected = reader.Connect(proc.Id);
Console.WriteLine($"READER: pid={proc.Id} attached={connected}");
if (!connected) return;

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

// Node.parent hunt: all map points share the same parent (the "Points" container), so the
// parent pointer is a value that's IDENTICAL across points and lands in the heap (unlike the
// vtable/type pointers, which sit in module memory).
{
    var ptrs = points.Take(8).Select(p => p.GetPointer(bind.Fields["nativePtr"])).Where(x => x != 0).ToList();
    if (ptrs.Count >= 3)
    {
        var blocks = ptrs.Select(pp => { var b = new byte[0x300]; mem.ReadRaw(pp, b); return b; }).ToList();
        ulong heapLo = ptrs.Min() & 0xFFFFFF0000000000UL; // rough heap band from the sample ptrs
        Console.WriteLine("  constant heap-pointer offsets across points (Node.parent candidates):");
        for (var off = 8; off + 8 <= 0x300; off += 8)
        {
            var v0 = BitConverter.ToUInt64(blocks[0], off);
            if (v0 < 0x10000000000UL || v0 > 0x2000000000000UL) continue; // plausible user-heap pointer
            if ((v0 & 0xFFFFFF0000000000UL) != heapLo) continue;
            if (blocks.All(b => BitConverter.ToUInt64(b, off) == v0))
            {
                // Follow the pointer; read its Control pos/size (0x4B8..0x4C4). A real parent
                // Control has finite, plausible geometry — garbage rules a candidate out.
                var pb = new byte[0x10];
                var ok = mem.ReadRaw(v0 + 0x4B8, pb);
                float px = ok ? BitConverter.ToSingle(pb, 0) : float.NaN;
                float py = ok ? BitConverter.ToSingle(pb, 4) : float.NaN;
                float sx = ok ? BitConverter.ToSingle(pb, 8) : float.NaN;
                float sy = ok ? BitConverter.ToSingle(pb, 12) : float.NaN;
                var plausible = ok && float.IsFinite(px) && float.IsFinite(sx) && sx is > 1 and < 20000 && sy is > 1 and < 20000;
                Console.WriteLine($"    +0x{off:X3}: 0x{v0:X}  ->pos({px:0.#},{py:0.#}) size({sx:0.#},{sy:0.#}){(plausible ? "  <== Control-like (parent?)" : "")}");
            }
        }
    }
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
