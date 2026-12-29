using System.Text.RegularExpressions;
using RouteTheSpire2.Core.Geometry;
using RouteTheSpire2.Core.Reader;

namespace RouteTheSpire2.Core.Tests;

/// <summary>
/// A synthetic managed heap standing in for the live game, so the heap-backed run source can
/// be tested without Slay the Spire 2 running. It models exactly what the source navigates:
/// object identity, reference fields, collection fields, numbers and class names.
/// </summary>
public sealed class FakeObject(string className) : IDotNetObject
{
    private static ulong _nextAddress = 0x1000;

    private readonly Dictionary<string, IDotNetObject> _objects = new();
    private readonly Dictionary<string, IReadOnlyList<IDotNetObject>> _collections = new();
    private readonly Dictionary<string, double> _numbers = new();
    private ulong _nativePtr;

    public string ClassName { get; } = className;
    public ulong Address { get; } = _nextAddress += 0x40;

    public FakeObject With(string field, IDotNetObject value) { _objects[field] = value; return this; }
    public FakeObject With(string field, IReadOnlyList<IDotNetObject> values) { _collections[field] = values; return this; }
    public FakeObject With(string field, double value) { _numbers[field] = value; return this; }
    public FakeObject WithNativePtr(ulong ptr) { _nativePtr = ptr; return this; }

    public IDotNetObject? GetObject(string field) => _objects.GetValueOrDefault(field);
    public IReadOnlyList<IDotNetObject> GetObjects(string field)
        => _collections.GetValueOrDefault(field) ?? Array.Empty<IDotNetObject>();
    public double? GetNumber(string field) => _numbers.TryGetValue(field, out var v) ? v : null;
    public string? GetString(string field) => null;
    public bool? GetBool(string field) => null;
    public ulong GetPointer(string field) => _nativePtr;
}

/// <summary>An <see cref="IGameReader"/> backed by <see cref="FakeObject"/> graphs.</summary>
public sealed class FakeReader(IDotNetObject? gameClass, IReadOnlyList<IDotNetObject> mapPoints) : IGameReader
{
    public bool IsConnected { get; set; } = true;
    public int FlushCount { get; private set; }
    public int HeapScans { get; private set; }

    public bool Connect(int pid) => IsConnected = true;
    public void Disconnect() => IsConnected = false;
    public WindowInfo GetWindowInfo(string cls, string title) => default;
    public IDotNetObject? GetClass(string name) => name.EndsWith("NGame", StringComparison.Ordinal) ? gameClass : null;
    public IGodotNode? GetNode(ulong ptr) => null;
    public IGodotControl? GetControl(ulong addr) => null;

    public IEnumerable<IDotNetObject> EnumerateManaged(string typeRegex)
    {
        HeapScans++;
        var re = new Regex(typeRegex);
        return mapPoints.Where(p => re.IsMatch(p.ClassName));
    }

    public bool TryReadMemory(ulong address, Span<byte> buffer) => false;
    public void Flush() => FlushCount++;
    public void Dispose() { }
}

/// <summary>Builds the object graph the heap source expects, from a compact description.</summary>
public static class FakeGame
{
    /// <summary>One map node: key "col,row", a MapPointType ordinal, and child keys.</summary>
    public sealed record Node(string Key, int TypeOrdinal, params string[] Children);

    public const int Unknown = 1, Shop = 2, Treasure = 3, RestSite = 4, Monster = 5, Elite = 6, Boss = 7, Ancient = 8;

    /// <summary>
    /// Wire up NGame → RootSceneContainer → NRun → RunState (players + visited coords) and the
    /// on-screen N*MapPoint wrappers, each holding the MapPoint model the graph is read from.
    /// <paramref name="leftovers"/> are wrappers on the heap but no longer on the map screen.
    /// <paramref name="notYetAdded"/> are keys the game has not put on the map screen yet.
    /// </summary>
    public static FakeReader Build(
        IEnumerable<Node> nodes,
        IEnumerable<(int CurrentHp, int MaxHp, int Gold)>? party = null,
        IEnumerable<string>? visitedKeys = null,
        string sceneClass = "MegaCrit.Sts2.Core.Nodes.NRun",
        IEnumerable<IDotNetObject>? leftovers = null,
        bool mapDictionaryReadable = true,
        IReadOnlyCollection<string>? notYetAdded = null)
    {
        // MapPoint models first, so children can reference them.
        var models = new Dictionary<string, FakeObject>();
        var nodeList = nodes.ToList();
        foreach (var n in nodeList)
        {
            var parts = n.Key.Split(',');
            var coord = new FakeObject("MegaCrit.Sts2.Core.Map.MapCoord")
                .With("col", double.Parse(parts[0]))
                .With("row", double.Parse(parts[1]));
            models[n.Key] = new FakeObject("MegaCrit.Sts2.Core.Map.MapPoint")
                .With("coord", coord)
                .With("PointType", n.TypeOrdinal);
        }
        foreach (var n in nodeList)
            models[n.Key].With("Children", n.Children.Select(c => (IDotNetObject)models[c]).ToList());

        // Each model is presented on screen by an N*MapPoint wrapper.
        var wrappers = nodeList
            .Where(n => notYetAdded?.Contains(n.Key) != true)
            .Select(n => (IDotNetObject)new FakeObject(
                    n.TypeOrdinal == Boss
                        ? "MegaCrit.Sts2.Core.Nodes.Screens.Map.NBossMapPoint"
                        : "MegaCrit.Sts2.Core.Nodes.Screens.Map.NNormalMapPoint")
                .With("Point", models[n.Key])
                .WithNativePtr(0x9000))
            .ToList();

        var runState = new FakeObject("MegaCrit.Sts2.Core.Runs.RunState");

        var players = (party ?? Array.Empty<(int, int, int)>())
            .Select(p => (IDotNetObject)new FakeObject("MegaCrit.Sts2.Core.Entities.Players.Player")
                .With("_gold", p.Gold)
                .With("Creature", new FakeObject("MegaCrit.Sts2.Core.Entities.Creatures.Creature")
                    .With("_currentHp", p.CurrentHp)
                    .With("_maxHp", p.MaxHp)))
            .ToList();
        runState.With("_players", players);

        var visited = (visitedKeys ?? Array.Empty<string>())
            .Select(k =>
            {
                var parts = k.Split(',');
                return (IDotNetObject)new FakeObject("MegaCrit.Sts2.Core.Map.MapCoord")
                    .With("col", double.Parse(parts[0]))
                    .With("row", double.Parse(parts[1]));
            })
            .ToList();
        runState.With("_visitedMapCoords", visited);

        var mapScreen = new FakeObject("MegaCrit.Sts2.Core.Nodes.Screens.Map.NMapScreen");
        if (mapDictionaryReadable) mapScreen.With("_mapPointDictionary", wrappers);
        var globalUi = new FakeObject("MegaCrit.Sts2.Core.Nodes.CommonUi.NGlobalUi").With("MapScreen", mapScreen);
        var scene = new FakeObject(sceneClass).With("_state", runState).With("GlobalUi", globalUi);
        var container = new FakeObject("RootSceneContainer").With("_currentScene", scene);
        var instance = new FakeObject("MegaCrit.Sts2.Core.Nodes.NGame").With("RootSceneContainer", container);
        var gameClass = new FakeObject("MegaCrit.Sts2.Core.Nodes.NGame").With("Instance", instance);

        return new FakeReader(gameClass, wrappers.Concat(leftovers ?? []).ToList());
    }

    /// <summary>A discovered on-screen point wrapping <paramref name="wrapper"/>, for key-join tests.</summary>
    public static Core.Runs.DiscoveredMapPoint Discovered(IDotNetObject wrapper)
        => new(wrapper, 0, new GeomPoint { X = 0, Y = 0, Width = 56, Height = 56 });
}
