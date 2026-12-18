using RouteTheSpire2.Core.Routing;
using RouteTheSpire2.Core.Runs;
using Xunit;

namespace RouteTheSpire2.Core.Tests;

/// <summary>
/// Pins the migration policy: which source is authoritative, which roles the heap has to
/// serve alone, and that disagreements are reported rather than silently preferred away.
/// </summary>
public class RunSourceSelectorTests
{
    private sealed class StubSource(string name, RunObservation? observation) : IRunSource
    {
        public string Name => name;
        public int AssignKeysCalls { get; private set; }
        public RunObservation? Observe(NetRole role) => observation;
        public void AssignKeys(IReadOnlyList<DiscoveredMapPoint> points, RunObservation obs) => AssignKeysCalls++;
    }

    private static RunObservation Obs(string currentKey, string type = "monster", double hp = 80, double gold = 300) =>
        new()
        {
            Points = new Dictionary<string, MapNode>
            {
                ["0,0"] = new(type, new[] { "0,1" }),
                ["0,1"] = new("boss", Array.Empty<string>()),
            },
            CurrentKey = currentKey,
            Party = new[] { new PartyMember(hp, gold) },
        };

    // Wherever a save exists it stays authoritative during migration — the heap is only being
    // watched, so a bug in it cannot change what a singleplayer or host player sees.
    [Fact]
    public void InValidationMode_TheSaveIsAuthoritative()
    {
        var save = new StubSource("save", Obs("0,0"));
        var memory = new StubSource("memory", Obs("0,1"));
        var selector = new RunSourceSelector(save, memory, RunSourceMode.SaveWithMemoryValidation);

        var result = selector.Observe(NetRole.Host);

        Assert.Equal("0,0", result!.CurrentKey);
        Assert.Equal("save", selector.Name);
    }

    // The whole point of the feature: a joined client has no save, so the heap serves it —
    // and it does so in validation mode, without waiting for the full cut-over.
    [Fact]
    public void InValidationMode_TheHeapServesRolesTheSaveCannot()
    {
        var save = new StubSource("save", null); // a client writes no save
        var memory = new StubSource("memory", Obs("1,1"));
        var selector = new RunSourceSelector(save, memory, RunSourceMode.SaveWithMemoryValidation);

        var result = selector.Observe(NetRole.Client);

        Assert.Equal("1,1", result!.CurrentKey);
        Assert.Equal("memory", selector.Name);
    }

    [Fact]
    public void Divergence_IsReported_NotSilentlyPreferredAway()
    {
        var logs = new List<string>();
        var selector = new RunSourceSelector(
            new StubSource("save", Obs("0,0")),
            new StubSource("memory", Obs("0,1")),
            RunSourceMode.SaveWithMemoryValidation,
            logs.Add);

        selector.Observe(NetRole.Singleplayer);

        Assert.Contains(logs, l => l.Contains("DIVERGENCE") && l.Contains("current position"));
    }

    // The save is only written between rooms, so HP and gold drift apart during every fight.
    // Logging that would bury the differences that mean the heap reader is broken.
    [Fact]
    public void PartyStatsLaggingTheSave_AreNeitherDivergenceNorAgreement()
    {
        var logs = new List<string>();
        var selector = new RunSourceSelector(
            new StubSource("save", Obs("0,0", hp: 80)),
            new StubSource("memory", Obs("0,0", hp: 55)),
            RunSourceMode.SaveWithMemoryValidation,
            logs.Add);

        selector.Observe(NetRole.Singleplayer);

        Assert.Empty(logs);
    }

    [Fact]
    public void Agreement_IsReportedOnce_NotEveryTick()
    {
        var logs = new List<string>();
        var selector = new RunSourceSelector(
            new StubSource("save", Obs("0,0")),
            new StubSource("memory", Obs("0,0")),
            RunSourceMode.SaveWithMemoryValidation,
            logs.Add);

        selector.Observe(NetRole.Singleplayer);
        selector.Observe(NetRole.Singleplayer);
        selector.Observe(NetRole.Singleplayer);

        Assert.Single(logs, l => l.Contains("agree"));
    }

    // The destination state: one source, every role, no file IO.
    [Fact]
    public void InMemoryOnlyMode_TheSaveIsNeverConsulted()
    {
        var save = new StubSource("save", Obs("0,0"));
        var memory = new StubSource("memory", Obs("0,1"));
        var selector = new RunSourceSelector(save, memory, RunSourceMode.MemoryOnly);

        var result = selector.Observe(NetRole.Singleplayer);

        Assert.Equal("0,1", result!.CurrentKey);
        Assert.Equal("memory", selector.Name);
    }

    // Key assignment must go to whichever source produced the observation, or the on-screen
    // join would be done by a source that never saw these nodes.
    [Fact]
    public void AssignKeys_GoesToTheSourceThatProducedTheObservation()
    {
        var save = new StubSource("save", null);
        var memory = new StubSource("memory", Obs("0,0"));
        var selector = new RunSourceSelector(save, memory, RunSourceMode.SaveWithMemoryValidation);

        var obs = selector.Observe(NetRole.Client)!;
        selector.AssignKeys(Array.Empty<DiscoveredMapPoint>(), obs);

        Assert.Equal(1, memory.AssignKeysCalls);
        Assert.Equal(0, save.AssignKeysCalls);
    }
}
