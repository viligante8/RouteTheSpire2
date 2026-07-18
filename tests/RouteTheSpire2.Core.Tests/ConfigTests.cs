using RouteTheSpire2.Core.Routing;

namespace RouteTheSpire2.Core.Tests;

/// <summary>Pins <c>RoutingConfig.LoadFromJson</c> to the <c>loadConfig()</c> merge semantics.</summary>
public class ConfigTests
{
    [Fact]
    public void Empty_or_garbage_returns_defaults()
    {
        var d = RoutingConfig.Defaults();
        Assert.Equal(d.Weights["elite"], RoutingConfig.LoadFromJson(null).Weights["elite"]);
        Assert.Equal(d.Weights["elite"], RoutingConfig.LoadFromJson("{ not json").Weights["elite"]);
        Assert.Equal(5, RoutingConfig.LoadFromJson("").Weights["elite"]);
    }

    [Fact]
    public void Legacy_flat_format_merges_into_weights()
    {
        // No "weights" key => whole object is the weights map, merged over defaults.
        var c = RoutingConfig.LoadFromJson("""{ "elite": 9, "monster": 2 }""");
        Assert.Equal(9, c.Weights["elite"]);
        Assert.Equal(2, c.Weights["monster"]);
        Assert.Equal(3, c.Weights["rest_site"]); // untouched default preserved
    }

    [Fact]
    public void Nested_format_deep_merges_all_sections()
    {
        var c = RoutingConfig.LoadFromJson("""
        {
          "weights": { "shop": 7 },
          "goldAware": { "enabled": false, "minUsefulGold": 100 },
          "hpAdaptive": { "thresholdPct": 55, "defensive": { "elite": -50 } }
        }
        """);
        Assert.Equal(7, c.Weights["shop"]);
        Assert.Equal(1, c.Weights["monster"]);          // default preserved
        Assert.False(c.GoldAware.Enabled);
        Assert.Equal(100, c.GoldAware.MinUsefulGold);
        Assert.Equal(250, c.GoldAware.FullValueGold);   // default preserved
        Assert.Equal(55, c.HpAdaptive.ThresholdPct);
        Assert.Equal(15, c.HpAdaptive.PanicPct);        // default preserved
        Assert.Equal(-50, c.HpAdaptive.Defensive["elite"]);
        Assert.Equal(99, c.HpAdaptive.Defensive["rest_site"]); // default preserved
    }
}
