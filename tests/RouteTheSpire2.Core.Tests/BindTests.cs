using RouteTheSpire2.Core.Reader;
using RouteTheSpire2.Core.Routing;
using Xunit;

namespace RouteTheSpire2.Core.Tests;

public class BindTests
{
    // The single exe must work with no bind.manifest.json beside it, so the compiled-in
    // fallback has to be fully calibrated — this guards against the manifest and the
    // built-in default drifting apart.
    [Fact]
    public void BuiltInDefault_IsFullyCalibrated()
    {
        var bind = Bind.BuiltInDefault();
        var off = bind.OffsetsForCurrentVersion();
        Assert.NotNull(off);
        Assert.True(off!.IsCalibrated);
    }

    [Fact]
    public void ShippedManifest_MatchesBuiltInDefault()
    {
        var manifestPath = Path.Combine(AppContext.BaseDirectory, "bind.manifest.json");
        Assert.True(File.Exists(manifestPath), "bind.manifest.json should be copied to test output");
        var manifest = Bind.Load(manifestPath);
        var builtIn = Bind.BuiltInDefault();

        Assert.Equal(builtIn.GodotVersion, manifest.GodotVersion);
        Assert.Equal(builtIn.Fields, manifest.Fields);

        var m = manifest.OffsetsForCurrentVersion();
        var b = builtIn.OffsetsForCurrentVersion();
        Assert.NotNull(m);
        Assert.Equal(b!.Control.PositionX, m!.Control.PositionX);
        Assert.Equal(b.Control.PositionY, m.Control.PositionY);
        Assert.Equal(b.Control.SizeX, m.Control.SizeX);
        Assert.Equal(b.Control.SizeY, m.Control.SizeY);
        Assert.Equal(b.Node.Parent, m.Node.Parent);
    }

    // The net-role map decides whether the overlay draws at all in co-op (a joined client
    // writes no run save), so the shipped manifest and the compiled-in fallback must agree.
    [Fact]
    public void ShippedManifest_AndBuiltInDefault_AgreeOnNetRoles()
    {
        var manifest = Bind.Load(Path.Combine(AppContext.BaseDirectory, "bind.manifest.json"));
        var builtIn = Bind.BuiltInDefault();

        Assert.Equal(builtIn.NetRoles, manifest.NetRoles);
        Assert.Equal(builtIn.Classes.RunManager, manifest.Classes.RunManager);
        Assert.Equal(builtIn.MapPointTypeNames, manifest.MapPointTypeNames);
    }

    // MapPointType is read as an ORDINAL, so this list is positional: every enum member needs
    // an entry at its own index, spelled the way the weights (and the save file) spell it.
    // A patch that inserts a member silently shifts every later room type.
    [Fact]
    public void MapPointTypeNames_CoverTheEnumInOrder()
    {
        var names = Bind.BuiltInDefault().MapPointTypeNames;

        Assert.Equal(
            new[] { "unassigned", "unknown", "shop", "treasure", "rest_site", "monster", "elite", "boss", "ancient" },
            names);

        // Every routable type must be a weights key, or its rooms would silently score 1.
        var weights = RoutingConfig.Defaults().Weights;
        foreach (var name in names.Skip(1)) // "unassigned" never appears on a real map
            Assert.True(weights.ContainsKey(name), $"'{name}' has no default weight");
    }

    // Every role the engine can act on must be reachable from the bind map, otherwise a
    // co-op client would silently resolve to Unknown and be treated as routable.
    [Fact]
    public void NetRoles_CoverEveryNetGameType()
    {
        var roles = Bind.BuiltInDefault().NetRoles.Values.ToHashSet(StringComparer.OrdinalIgnoreCase);
        Assert.Equal(new[] { "client", "host", "replay", "singleplayer" }, roles.OrderBy(r => r).ToArray());
        Assert.NotEmpty(Bind.BuiltInDefault().Classes.RunManager);
    }
}
