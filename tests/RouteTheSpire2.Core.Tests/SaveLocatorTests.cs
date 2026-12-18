using RouteTheSpire2.Core.Engine;
using RouteTheSpire2.Core.Routing;
using RouteTheSpire2.Core.Runs;
using Xunit;

namespace RouteTheSpire2.Core.Tests;

/// <summary>
/// Pins run-save resolution across single-player and co-op. The game writes co-op runs to
/// <c>current_run_mp.save</c> and only writes a save at all when it is the singleplayer or
/// host peer (<c>RunSaveManager.SaveRun</c>), so "freshest file wins" is not sufficient:
/// during a co-op run a leftover single-player save is a real, silently-wrong answer.
/// </summary>
public class SaveLocatorTests : IDisposable
{
    private readonly string _root = Path.Combine(
        Path.GetTempPath(), "rts2-savelocator-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch { /* best effort */ }
        GC.SuppressFinalize(this);
    }

    // Mirrors the real layout: <root>/<steamId>/profile1/saves/<file>  (and modded/ variants).
    private string Write(string fileName, DateTime mtimeUtc, string profileDir = "profile1")
    {
        var dir = Path.Combine(_root, "76561198000000000", profileDir, "saves");
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, fileName);
        File.WriteAllText(path, "{}");
        File.SetLastWriteTimeUtc(path, mtimeUtc);
        return path;
    }

    private SaveLocator NewLocator() => new(_root, TimeSpan.Zero); // never serve a stale scan

    private static readonly DateTime Older = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime Newer = new(2026, 6, 1, 0, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void KindOf_MapsBothRunSaveFileNames()
    {
        Assert.Equal(RunSaveKind.Singleplayer, SaveLocator.KindOf(@"C:\x\saves\current_run.save"));
        Assert.Equal(RunSaveKind.Multiplayer, SaveLocator.KindOf(@"C:\x\saves\current_run_mp.save"));
        Assert.Null(SaveLocator.KindOf(@"C:\x\saves\progress.save"));
    }

    [Fact]
    public void FindSaveFiles_FindsBothKinds_AndIgnoresBackupsAndOtherSaves()
    {
        Write("current_run.save", Older);
        Write("current_run_mp.save", Newer);
        Write("current_run_mp.save.backup", Newer); // the game's own previous-state copy
        Write("progress.save", Newer);

        var found = SaveLocator.FindSaveFiles(_root, 0)
            .Select(Path.GetFileName).OrderBy(f => f, StringComparer.Ordinal).ToList();
        Assert.Equal(new[] { "current_run.save", "current_run_mp.save" }, found);
    }

    [Fact]
    public void Resolve_WithNoRequirement_TakesTheFreshestOfEitherKind()
    {
        Write("current_run.save", Older);
        var mp = Write("current_run_mp.save", Newer);

        Assert.Equal(mp, NewLocator().Resolve());
    }

    // THE MULTIPLAYER BUG: hosting a co-op run only refreshes current_run_mp.save, but a
    // single-player save from an earlier session can still be newer on disk (e.g. the co-op
    // run was resumed). Routing on it draws a confident path over a completely different map.
    [Fact]
    public void Resolve_AsHost_PrefersTheCoopSave_EvenWhenTheSinglePlayerSaveIsNewer()
    {
        Write("current_run.save", Newer);
        var mp = Write("current_run_mp.save", Older);

        var locator = NewLocator();
        Assert.Equal(mp, locator.Resolve(RunSaveKind.Multiplayer));
        Assert.Equal(RunSaveKind.Multiplayer, locator.ResolvedKind);
    }

    [Fact]
    public void Resolve_AsSingleplayer_NeverReturnsTheCoopSave()
    {
        var sp = Write("current_run.save", Older);
        Write("current_run_mp.save", Newer);

        Assert.Equal(sp, NewLocator().Resolve(RunSaveKind.Singleplayer));
    }

    // A required kind that isn't on disk must yield "not in a run" rather than silently
    // falling back — this is what keeps a stale save off the screen for a joined client
    // (whose role resolves to no save kind at all) and for a host before the first co-op save.
    [Fact]
    public void Resolve_ReturnsNull_WhenTheRequiredKindIsAbsent()
    {
        Write("current_run.save", Newer);

        Assert.Null(NewLocator().Resolve(RunSaveKind.Multiplayer));
    }

    [Fact]
    public void Resolve_FindsModdedProfileSaves()
    {
        var mp = Write("current_run_mp.save", Newer, profileDir: Path.Combine("modded", "profile1"));

        Assert.Equal(mp, NewLocator().Resolve(RunSaveKind.Multiplayer));
    }

    [Fact]
    public void Resolve_ReturnsNull_WhenNoRunIsInProgress()
    {
        Directory.CreateDirectory(_root);
        Assert.Null(NewLocator().Resolve());
    }

    [Fact]
    public void SaveFileChanged_FiresOnceWhenTheResolvedFileChanges()
    {
        Write("current_run.save", Older);
        var locator = NewLocator();
        var seen = new List<string?>();
        locator.SaveFileChanged += f => seen.Add(f);

        locator.Resolve();
        locator.Resolve();                                   // same file — no second event
        locator.Resolve(RunSaveKind.Multiplayer);            // absent kind — now null

        Assert.Equal(2, seen.Count);
        Assert.EndsWith("current_run.save", seen[0]);
        Assert.Null(seen[1]);
    }

    // The role → save-kind contract the engine relies on.
    [Theory]
    [InlineData(NetRole.Singleplayer, RunSaveKind.Singleplayer, true)]
    [InlineData(NetRole.Host, RunSaveKind.Multiplayer, true)]
    [InlineData(NetRole.Unknown, null, true)]
    [InlineData(NetRole.Client, null, false)]
    [InlineData(NetRole.Replay, null, false)]
    public void NetRole_SelectsItsSaveKindAndWhetherRoutingIsPossible(
        NetRole role, RunSaveKind? expectedKind, bool canRoute)
    {
        Assert.Equal(expectedKind, role.SaveKind());
        Assert.Equal(canRoute, role.CanRouteFromSave());
    }
}
