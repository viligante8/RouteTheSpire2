using RouteTheSpire2.Core.Reader;
using RouteTheSpire2.Core.Routing;
using RouteTheSpire2.Core.Runs;
using Xunit;
using static RouteTheSpire2.Core.Tests.FakeGame;

namespace RouteTheSpire2.Core.Tests;

/// <summary>
/// Pins the heap-backed run source against a synthetic heap. This is what makes the client
/// path testable at all: a joined co-op client has no save file to check a route against, so
/// the source's assembly of the graph has to be provable on its own.
/// </summary>
public class MemoryRunSourceTests
{
    private static readonly Bind Bind = Bind.BuiltInDefault();

    // The same run the save-parsing tests use, expressed as heap objects.
    private static IEnumerable<Node> LaneNodes() =>
    [
        new Node("0,0", Monster, "0,1", "1,1"),
        new Node("0,1", Elite, "0,2"),
        new Node("0,2", RestSite, "0,3"),
        new Node("1,1", Unknown, "1,2"),
        new Node("1,2", Unknown, "0,3"),
        new Node("0,3", Boss),
    ];

    private static MemoryRunSource SourceOver(FakeReader reader) => new(reader, Bind);

    [Fact]
    public void Observe_ReadsTheMapGraphWithTypesAndEdges()
    {
        var reader = Build(LaneNodes(), party: [(80, 100, 300)], visitedKeys: ["0,0"]);

        var obs = SourceOver(reader).Observe(NetRole.Client);

        Assert.NotNull(obs);
        Assert.Equal(6, obs!.Points.Count);
        Assert.Equal("elite", obs.Points["0,1"].Type);
        Assert.Equal("rest_site", obs.Points["0,2"].Type);
        Assert.Equal("boss", obs.Points["0,3"].Type);
        Assert.Equal(new[] { "0,1", "1,1" }, obs.Points["0,0"].Children);
        Assert.Equal("0,0", obs.CurrentKey);
    }

    // THE architectural assertion: a run observed from the heap must be indistinguishable from
    // the same run observed from the save, because the router and the renderer cannot tell
    // them apart. This is the offline form of the live cross-source validation.
    [Fact]
    public void Observe_ProducesAnObservationEquivalentToTheSaveFilesForTheSameRun()
    {
        const string save = """
        {
          "current_act_index": 0,
          "players": [ { "current_hp": 80, "max_hp": 100, "gold": 300 } ],
          "visited_map_coords": [ { "col": 0, "row": 0 } ],
          "acts": [ { "saved_map": {
            "start": { "coord": { "col": 0, "row": 0 }, "type": "monster", "children": [ {"col":0,"row":1}, {"col":1,"row":1} ] },
            "points": [
              { "coord": { "col": 0, "row": 1 }, "type": "elite",     "children": [ {"col":0,"row":2} ] },
              { "coord": { "col": 0, "row": 2 }, "type": "rest_site", "children": [ {"col":0,"row":3} ] },
              { "coord": { "col": 1, "row": 1 }, "type": "unknown",   "children": [ {"col":1,"row":2} ] },
              { "coord": { "col": 1, "row": 2 }, "type": "unknown",   "children": [ {"col":0,"row":3} ] }
            ],
            "boss": { "coord": { "col": 0, "row": 3 } }
          } } ]
        }
        """;

        var fromSave = SaveGraph.Parse(save)!;
        var fromMemory = SourceOver(Build(LaneNodes(), party: [(80, 100, 300)], visitedKeys: ["0,0"]))
            .Observe(NetRole.Client)!;

        Assert.Null(RunObservations.Explain(fromSave, fromMemory));

        // ...and therefore route identically.
        var cfg = RoutingConfig.Defaults();
        Assert.Equal(Router.Route(fromSave, cfg).PathOrder, Router.Route(fromMemory, cfg).PathOrder);
    }

    // Double Boss ascension hangs a second boss off the act boss. The save parser has never
    // included it, and keeping it would change the node count the snapshots record.
    [Fact]
    public void Observe_DropsTheSecondBossPoint()
    {
        var withSecondBoss = LaneNodes().Where(n => n.Key != "0,3")
            .Append(new Node("0,3", Boss, "0,4")).Append(new Node("0,4", Boss));
        var reader = Build(withSecondBoss, party: [(80, 100, 300)], visitedKeys: ["0,0"]);

        var obs = SourceOver(reader).Observe(NetRole.Client)!;

        Assert.Equal(6, obs.Points.Count);
        Assert.False(obs.Points.ContainsKey("0,4"));
        Assert.Empty(obs.Points["0,3"].Children);
        Assert.Equal("0,3", Router.Route(obs, RoutingConfig.Defaults()).PathOrder[^1]);
    }

    // The previous act's wrappers stay on the heap until they are collected. Their coords overlap
    // the current map's, so picking them up would route over a blend of two acts.
    [Fact]
    public void Observe_IgnoresMapPointsLeftOverFromThePreviousAct()
    {
        var oldAct = Build([new Node("0,1", Shop), new Node("5,5", Elite)]);
        var leftovers = oldAct.EnumerateManaged(Bind.Classes.MapPointRegex).ToList();
        var reader = Build(LaneNodes(), party: [(80, 100, 300)], visitedKeys: ["0,0"], leftovers: leftovers);

        var obs = SourceOver(reader).Observe(NetRole.Client)!;

        Assert.Equal(6, obs.Points.Count);
        Assert.Equal("elite", obs.Points["0,1"].Type);
        Assert.Equal(0, reader.HeapScans); // the map screen's own dictionary answered
    }

    // If a patch renames the dictionary the heap scan takes over, minus freed wrappers.
    [Fact]
    public void Observe_FallsBackToAHeapScan_WhenTheMapDictionaryIsUnreadable()
    {
        var freed = new FakeObject("MegaCrit.Sts2.Core.Nodes.Screens.Map.NNormalMapPoint");
        var reader = Build(LaneNodes(), party: [(80, 100, 300)], visitedKeys: ["0,0"],
            leftovers: [freed], mapDictionaryReadable: false);

        Assert.Equal(6, SourceOver(reader).Observe(NetRole.Client)!.Points.Count);
        Assert.Equal(1, reader.HeapScans);
    }

    // A half-read map must not be routed: it would draw a confident path around missing rooms.
    [Fact]
    public void Observe_RefusesAPartiallyReadMap()
    {
        var logs = new List<string>();
        var unreadable = new FakeObject("MegaCrit.Sts2.Core.Nodes.Screens.Map.NNormalMapPoint").WithNativePtr(0x9000);
        var reader = Build(LaneNodes(), party: [(80, 100, 300)], visitedKeys: ["0,0"],
            leftovers: [unreadable], mapDictionaryReadable: false);
        var source = new MemoryRunSource(reader, Bind, logs.Add);

        Assert.Null(source.Observe(NetRole.Client));
        Assert.Null(source.Observe(NetRole.Client));
        Assert.Single(logs); // reported once, not on every tick
    }

    // On an act change the game clears the map and adds the new rooms back one at a time. Caught
    // partway, every room present is readable, but some lead to rooms that are not there yet.
    [Fact]
    public void Observe_RefusesAMapTheGameIsStillFilling()
    {
        var logs = new List<string>();
        var reader = Build(LaneNodes(), party: [(80, 100, 300)], visitedKeys: [],
            notYetAdded: ["1,1", "1,2", "0,3", "0,0"]);

        Assert.Null(new MemoryRunSource(reader, Bind, logs.Add).Observe(NetRole.Client));
        Assert.Single(logs);
    }

    // The starting point is added last, so for a moment only it is missing. No room leads to it,
    // which leaves the position unknown, and an unknown position must draw no route.
    [Fact]
    public void Observe_DrawsNoRoute_WhenOnlyTheStartingPointIsMissing()
    {
        var reader = Build(LaneNodes(), party: [(80, 100, 300)], visitedKeys: [], notYetAdded: ["0,0"]);

        var obs = SourceOver(reader).Observe(NetRole.Client)!;

        Assert.Null(obs.CurrentKey);
        Assert.Empty(Router.Route(obs, RoutingConfig.Defaults()).PathOrder);
    }

    [Fact]
    public void Observe_DoesNotScanTheHeap_OutsideARun()
    {
        var reader = Build(LaneNodes(), sceneClass: "MegaCrit.Sts2.Core.Nodes.Screens.MainMenu.NMainMenu");

        Assert.Null(SourceOver(reader).Observe(NetRole.Client));
        Assert.Equal(0, reader.HeapScans);
    }

    [Fact]
    public void Observe_TakesTheLastVisitedCoordAsThePosition()
    {
        var reader = Build(LaneNodes(), party: [(80, 100, 300)], visitedKeys: ["0,0", "1,1"]);

        Assert.Equal("1,1", SourceOver(reader).Observe(NetRole.Client)!.CurrentKey);
    }

    // At the start of an act nothing has been visited; the save falls back to the map's
    // starting point, which is the only node nothing leads to.
    [Fact]
    public void Observe_FallsBackToTheStartingPoint_WhenNothingHasBeenVisited()
    {
        var reader = Build(LaneNodes(), party: [(80, 100, 300)], visitedKeys: []);

        Assert.Equal("0,0", SourceOver(reader).Observe(NetRole.Client)!.CurrentKey);
    }

    [Fact]
    public void Observe_ReadsPartyHpAndGoldThroughTheCreature()
    {
        var reader = Build(LaneNodes(), party: [(90, 100, 300), (12, 100, 5)], visitedKeys: ["0,0"]);

        var obs = SourceOver(reader).Observe(NetRole.Client)!;

        Assert.Equal(2, obs.Party.Count);
        var routed = Router.Route(obs, RoutingConfig.Defaults());
        Assert.Equal(12, routed.MinHpPct);   // most-conservative member
        Assert.Equal(5, routed.Gold);
        Assert.Equal("defensive", routed.Profile);
    }

    [Fact]
    public void Observe_ReturnsNull_WhenNotInARun()
    {
        // Map screen never built (no map points) — e.g. sitting in the main menu.
        var reader = Build([], party: [], visitedKeys: []);

        Assert.Null(SourceOver(reader).Observe(NetRole.Client));
    }

    [Fact]
    public void Observe_ReturnsNull_WhenTheReaderIsNotAttached()
    {
        var reader = Build(LaneNodes(), party: [(80, 100, 300)], visitedKeys: ["0,0"]);
        reader.IsConnected = false;

        Assert.Null(SourceOver(reader).Observe(NetRole.Client));
    }

    // The engine skips re-routing (and re-logging) when it gets the same instance back, so an
    // unchanged run must not produce a fresh object on every scan.
    [Fact]
    public void Observe_ReturnsTheSameInstance_WhenTheRunHasNotChanged()
    {
        var reader = Build(LaneNodes(), party: [(80, 100, 300)], visitedKeys: ["0,0"]);
        var source = SourceOver(reader);

        var first = source.Observe(NetRole.Client);
        var second = source.Observe(NetRole.Client);

        Assert.NotNull(first);
        Assert.Same(first, second);
    }

    // The on-screen join is not geometric: the wrapper carries the very MapPoint the graph was
    // built from, so a point can never be assigned the wrong row.
    [Fact]
    public void AssignKeys_NamesOnScreenPointsFromTheirOwnModel()
    {
        var reader = Build(LaneNodes(), party: [(80, 100, 300)], visitedKeys: ["0,0"]);
        var source = SourceOver(reader);
        var obs = source.Observe(NetRole.Client)!;

        var discovered = reader.EnumerateManaged(Bind.Classes.MapPointRegex)
            .Select(Discovered).ToList();
        source.AssignKeys(discovered, obs);

        var assigned = discovered.Select(d => d.Geom.Coord).ToList();
        Assert.All(assigned, key => Assert.NotNull(key));
        Assert.Equal(
            new[] { "0,0", "0,1", "0,2", "0,3", "1,1", "1,2" },
            assigned.OrderBy(k => k, StringComparer.Ordinal).ToArray());
    }
}
