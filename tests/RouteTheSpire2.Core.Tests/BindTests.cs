using RouteTheSpire2.Core.Reader;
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
}
