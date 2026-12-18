using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace RouteTheSpire2.Core.Reader;

/// <summary>Native Godot Control struct field offsets (bytes). Null = not yet calibrated.</summary>
public sealed class ControlOffsets
{
    public int? PositionX { get; set; }
    public int? PositionY { get; set; }
    public int? SizeX { get; set; }
    public int? SizeY { get; set; }
    public int? Visible { get; set; }
}

/// <summary>Native Godot Node struct field offsets (bytes). Null = not yet calibrated.</summary>
public sealed class NodeOffsets
{
    public int? Name { get; set; }
    public int? Parent { get; set; }
    public int? ChildrenPtr { get; set; }
    public int? ChildrenCount { get; set; }
}

/// <summary>Per-Godot-version native offset table.</summary>
public sealed class GodotOffsets
{
    public ControlOffsets Control { get; set; } = new();
    public NodeOffsets Node { get; set; } = new();

    /// <summary>
    /// True when the offsets the heap-based map discovery actually uses are present:
    /// Control position + size, and Node.parent (for the sumToRoot parent-chain walk).
    /// visible / name / children are only needed for a native tree walk, which the
    /// heap-enumeration discovery bypasses, so they stay optional.
    /// </summary>
    public bool IsCalibrated =>
        Control is { PositionX: not null, PositionY: not null, SizeX: not null, SizeY: not null }
        && Node.Parent is not null;
}

public sealed class WindowBind { public string Class { get; set; } = ""; public string Title { get; set; } = ""; }

public sealed class ClassesBind
{
    public string Game { get; set; } = "";
    public string RunScene { get; set; } = "";
    public string Settings { get; set; } = "";
    public string MapPointRegex { get; set; } = "";

    /// <summary>Static run singleton; its <c>NetService</c> tells us host vs. joined client.</summary>
    public string RunManager { get; set; } = "";
}

public sealed class HudBarBind
{
    public double MinHeightPx { get; set; } = 40;
    public double MaxHeightPx { get; set; } = 300;
    public double MinWidthFrac { get; set; } = 0.9;
    public double MaxTopPx { get; set; } = 10;
}

/// <summary>
/// The externalized game-binding manifest (bind.manifest.json), loaded at startup.
/// This is the resilience layer: every class/field/node name, the coord candidates,
/// the HUD heuristic, and the version-keyed native Godot offsets live in data, so a
/// post-patch fix is a JSON edit rather than a recompile. Port of the BIND block.
/// </summary>
public sealed class Bind
{
    public int SchemaVersion { get; set; } = 1;
    public string GodotVersion { get; set; } = "";
    public string DotnetVersion { get; set; } = "";
    public string ScryModule { get; set; } = "sts2";
    public bool AutoDetectVersions { get; set; } = true;

    public WindowBind Window { get; set; } = new();
    public ClassesBind Classes { get; set; } = new();
    public Dictionary<string, string> Fields { get; set; } = new();
    public Dictionary<string, string> Nodes { get; set; } = new();
    public List<string> CoordCandidates { get; set; } = new();
    public List<List<string>> ColRowPairs { get; set; } = new();
    public HudBarBind HudBar { get; set; } = new();

    /// <summary>
    /// Concrete <c>INetGameService</c> implementation class name → net role
    /// ("singleplayer" / "host" / "client" / "replay"). The role decides WHICH run-save
    /// file is valid, and whether routing is possible at all: a joined client writes no
    /// save. Kept as strings so this layer stays pure data (no Engine dependency).
    /// </summary>
    public Dictionary<string, string> NetRoles { get; set; } = new();

    /// <summary>
    /// <c>MapPointType</c> ordinal → the room-type name the weights are keyed by. Indexed by
    /// the enum's VALUE, so order matters: a patch that inserts a member shifts everything
    /// after it. These are the same snake_case spellings the save file uses.
    /// </summary>
    public List<string> MapPointTypeNames { get; set; } = new();

    public Dictionary<string, GodotOffsets> GodotOffsets { get; set; } = new();

    private static readonly JsonSerializerOptions Opts = new()
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        NumberHandling = JsonNumberHandling.AllowReadingFromString,
    };

    /// <summary>Native offsets for the currently bound Godot version (may be uncalibrated).</summary>
    public GodotOffsets? OffsetsForCurrentVersion()
        => GodotOffsets.TryGetValue(GodotVersion, out var o) ? o : null;

    /// <summary>
    /// Load the manifest shipped next to the assembly, or from an explicit path.
    /// Falls back to built-in defaults if the file is missing/unreadable so the app
    /// still starts and can self-diagnose.
    /// </summary>
    public static Bind Load(string? path = null)
    {
        path ??= Path.Combine(AppContext.BaseDirectory, "bind.manifest.json");
        try
        {
            var json = File.ReadAllText(path);
            // Strip the "$comment" string-array keys System.Text.Json can't map onto typed props.
            return JsonSerializer.Deserialize<Bind>(json, Opts) ?? BuiltInDefault();
        }
        catch
        {
            return BuiltInDefault();
        }
    }

    /// <summary>The compiled-in fallback binding (mirror of the shipped manifest, sans offsets).</summary>
    public static Bind BuiltInDefault() => new()
    {
        GodotVersion = "4.5.1",
        DotnetVersion = "9.0.7",
        ScryModule = "sts2",
        Window = new WindowBind { Class = "Engine", Title = "Slay the Spire 2" },
        Classes = new ClassesBind
        {
            Game = "MegaCrit.Sts2.Core.Nodes.NGame",
            RunScene = "MegaCrit.Sts2.Core.Nodes.NRun",
            Settings = "MegaCrit.Sts2.Core.Saves.SettingsSave",
            MapPointRegex = @"Screens\.Map\.N\w*MapPoint$",
            RunManager = "MegaCrit.Sts2.Core.Runs.RunManager",
        },
        NetRoles = new()
        {
            ["MegaCrit.Sts2.Core.Multiplayer.NetSingleplayerGameService"] = "singleplayer",
            ["MegaCrit.Sts2.Core.Multiplayer.NetHostGameService"] = "host",
            ["MegaCrit.Sts2.Core.Multiplayer.NetClientGameService"] = "client",
            ["MegaCrit.Sts2.Core.Multiplayer.NetReplayGameService"] = "replay",
        },
        Fields = new()
        {
            ["gameInstance"] = "Instance", ["nativePtr"] = "NativePtr",
            ["rootSceneContainer"] = "RootSceneContainer", ["currentScene"] = "_currentScene",
            ["globalUi"] = "GlobalUi", ["topBar"] = "TopBar", ["mapScreen"] = "MapScreen", ["mapIsOpen"] = "IsOpen",
            ["mapPointDictionary"] = "_mapPointDictionary",
            ["topBarHp"] = "Hp", ["topBarGold"] = "Gold", ["topBarDeck"] = "Deck",
            ["topBarPause"] = "Pause", ["topBarPotions"] = "PotionContainer",
            ["capstoneContainer"] = "CapstoneContainer", ["currentCapstone"] = "CurrentCapstoneScreen",
            ["submenuStack"] = "SubmenuStack", ["submenuInner"] = "Stack",
            ["submenuList"] = "_submenus", ["listSize"] = "_size",
            ["fullscreen"] = "Fullscreen", ["aspectRatio"] = "AspectRatioSetting",
            ["runManagerInstance"] = "Instance", ["netService"] = "NetService",
            // Live run state (the heap-backed run source)
            ["runState"] = "_state", ["runPlayers"] = "_players",
            ["visitedMapCoords"] = "_visitedMapCoords",
            ["playerGold"] = "_gold", ["playerCreature"] = "Creature",
            ["creatureCurrentHp"] = "_currentHp", ["creatureMaxHp"] = "_maxHp",
            ["mapPointModel"] = "Point", ["mapPointCoord"] = "coord",
            ["mapPointType"] = "PointType", ["mapPointChildren"] = "Children",
        },
        MapPointTypeNames = new()
        {
            "unassigned", "unknown", "shop", "treasure", "rest_site", "monster", "elite", "boss", "ancient",
        },
        Nodes = new() { ["theMap"] = "TheMap", ["points"] = "Points" },
        CoordCandidates = new()
        {
            "Coord", "_coord", "coord", "MapCoord", "_mapCoord", "_point", "Point",
            "_mapPoint", "MapPoint", "_model", "Model", "_data", "_saveData",
        },
        ColRowPairs = new() { new() { "col", "row" }, new() { "Col", "Row" }, new() { "_col", "_row" } },
        // Calibrated live against build 23811903 / Godot 4.5.1 — kept in sync with the shipped
        // bind.manifest.json so the single exe works with no files beside it; an external
        // manifest (if present) overrides this for post-patch hotfixes.
        GodotOffsets = new()
        {
            ["4.5.1"] = new GodotOffsets
            {
                Control = new ControlOffsets { PositionX = 1208, PositionY = 1212, SizeX = 1216, SizeY = 1220 },
                Node = new NodeOffsets { Parent = 296 },
            },
        },
    };
}
