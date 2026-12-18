using RouteTheSpire2.Core.Routing;
using RouteTheSpire2.Core.Runs;
using Xunit;

namespace RouteTheSpire2.Core.Tests;

/// <summary>
/// Pins the run-source seam: sources decide WHAT the run looks like, <see cref="Router.Route"/>
/// decides where to go. These tests exist so a second source (the live heap) can be added
/// without the router or the engine noticing the difference.
/// </summary>
public class RunSourceTests : IDisposable
{
    private readonly string _root = Path.Combine(
        Path.GetTempPath(), "rts2-runsource-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch { /* best effort */ }
        GC.SuppressFinalize(this);
    }

    private const string Save = """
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

    private string WriteSave(string fileName = "current_run.save", string content = Save)
    {
        var dir = Path.Combine(_root, "76561198000000000", "profile1", "saves");
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, fileName);
        File.WriteAllText(path, content);
        return path;
    }

    private SaveFileRunSource NewSource() => new(new SaveLocator(_root, TimeSpan.Zero));

    // The engine skips re-routing when it gets the same observation instance back, and a
    // heap-backed source will use the same contract to throttle its scans. A source that
    // returns a fresh-but-equal object every call silently defeats both.
    [Fact]
    public void Observe_ReturnsTheSameInstance_WhileTheRunIsUnchanged()
    {
        WriteSave();
        var source = NewSource();

        var first = source.Observe(NetRole.Singleplayer);
        var second = source.Observe(NetRole.Singleplayer);

        Assert.NotNull(first);
        Assert.Same(first, second);
    }

    [Fact]
    public void Observe_ReturnsANewInstance_AfterTheRunChanges()
    {
        var path = WriteSave();
        var source = NewSource();
        var first = source.Observe(NetRole.Singleplayer);

        // Advance the file's mtime the way the game does when it saves between rooms.
        File.WriteAllText(path, Save.Replace("\"col\": 0, \"row\": 0 } ]", "\"col\": 1, \"row\": 1 } ]"));
        File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddSeconds(5));

        var second = source.Observe(NetRole.Singleplayer);

        Assert.NotNull(second);
        Assert.NotSame(first, second);
        Assert.Equal("1,1", second!.CurrentKey);
    }

    // Roles that write no save must observe NOTHING here rather than fall back to whatever
    // leftover file exists. This is what keeps a stale route off a joined client's screen —
    // and it lives in the source, not the engine, so a heap source can serve those roles later.
    [Theory]
    [InlineData(NetRole.Client)]
    [InlineData(NetRole.Replay)]
    public void Observe_ReturnsNull_ForRolesThatWriteNoSave(NetRole role)
    {
        WriteSave(); // a perfectly good save that nonetheless belongs to a different run

        Assert.Null(NewSource().Observe(role));
    }

    [Fact]
    public void Observe_ReadsTheCoopSave_WhenHosting()
    {
        WriteSave("current_run_mp.save");

        var obs = NewSource().Observe(NetRole.Host);

        Assert.NotNull(obs);
        Assert.Equal("0,0", obs!.CurrentKey);
        Assert.Equal(6, obs.Points.Count);
    }

    // Routing must depend ONLY on the observation, never on who produced it. This is the
    // property that makes a heap-backed source a drop-in, and it is the exact assertion the
    // cross-source validation will make once that source exists.
    [Fact]
    public void Route_DependsOnlyOnTheObservation_NotOnItsSource()
    {
        WriteSave();
        var cfg = RoutingConfig.Defaults();

        var fromSaveSource = Router.Route(NewSource().Observe(NetRole.Singleplayer)!, cfg);

        // The same run, observed by something that never touched a file.
        var handBuilt = new RunObservation
        {
            Points = new Dictionary<string, MapNode>
            {
                ["0,0"] = new("monster", new[] { "0,1", "1,1" }),
                ["0,1"] = new("elite", new[] { "0,2" }),
                ["0,2"] = new("rest_site", new[] { "0,3" }),
                ["1,1"] = new("unknown", new[] { "1,2" }),
                ["1,2"] = new("unknown", new[] { "0,3" }),
                ["0,3"] = new("boss", Array.Empty<string>()),
            },
            CurrentKey = "0,0",
            Party = new[] { new PartyMember(80, 300) },
        };
        var fromMemoryLike = Router.Route(handBuilt, cfg);

        Assert.Equal(fromSaveSource.PathOrder, fromMemoryLike.PathOrder);
        Assert.Equal(fromSaveSource.Profile, fromMemoryLike.Profile);
        Assert.Equal(fromSaveSource.MinHpPct, fromMemoryLike.MinHpPct);
        Assert.Equal(fromSaveSource.Gold, fromMemoryLike.Gold);
        Assert.Equal(fromSaveSource.PartyCount, fromMemoryLike.PartyCount);
    }

    // An empty party is the safe default a save with no players array has always produced;
    // a heap source that reads a party of zero must route identically rather than crash.
    [Fact]
    public void Route_TreatsAnEmptyPartyAsHealthyAndBroke()
    {
        var obs = new RunObservation
        {
            Points = new Dictionary<string, MapNode> { ["0,0"] = new("monster", Array.Empty<string>()) },
            CurrentKey = "0,0",
            Party = Array.Empty<PartyMember>(),
        };

        var g = Router.Route(obs, RoutingConfig.Defaults());

        Assert.Equal(100, g.MinHpPct);
        Assert.Equal(0, g.Gold);
        Assert.Equal(1, g.PartyCount);
        Assert.Equal("normal", g.Profile);
    }
}
