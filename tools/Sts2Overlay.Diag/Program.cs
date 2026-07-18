using System.Diagnostics;
using Sts2Overlay.Core.Engine;
using Sts2Overlay.Core.Reader;
using Sts2Overlay.Core.Routing;

// Sts2Overlay.Diag — offline/live diagnostic. Resolves the active run's optimal path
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
