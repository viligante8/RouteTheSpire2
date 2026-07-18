using RouteTheSpire2.Core.Routing;

namespace RouteTheSpire2.Core.Tests;

/// <summary>
/// Port of the original <c>harness/test-routing.mjs</c> oracle, case-for-case, so the
/// C# routing behaves identically to the shipped Node engine. This is the primary
/// no-regression gate for the routing logic.
/// </summary>
public class RoutingTests
{
    private static RoutingConfig Cfg() => new()
    {
        Weights = new() { ["monster"] = 1, ["elite"] = 5, ["rest_site"] = 3, ["shop"] = 2, ["unknown"] = 2, ["treasure"] = 0, ["boss"] = 0, ["ancient"] = 0 },
        GoldAware = new() { Enabled = true, MinUsefulGold = 75, FullValueGold = 250 },
        HpAdaptive = new() { Enabled = true, ThresholdPct = 40, PanicPct = 15, Defensive = new() { ["rest_site"] = 99, ["shop"] = 6, ["unknown"] = 3, ["monster"] = 1, ["elite"] = -100 } },
    };

    // --- HP gradient endpoints & midpoint -----------------------------------
    [Fact] public void T0_at_or_above_threshold() => Assert.Equal(0, Router.SelectWeightProfile(Cfg(), 40).T);
    [Fact] public void Normal_weights_above_threshold() => Assert.Equal(5, Router.SelectWeightProfile(Cfg(), 80).Weights["elite"]);
    [Fact] public void T1_at_or_below_panic() => Assert.Equal(1, Router.SelectWeightProfile(Cfg(), 15).T);
    [Fact] public void Panic_elite_fully_negative() => Assert.Equal(-100, Router.SelectWeightProfile(Cfg(), 10).Weights["elite"]);
    [Fact] public void Panic_rest_fully_high() => Assert.Equal(99, Router.SelectWeightProfile(Cfg(), 15).Weights["rest_site"]);

    [Fact] // midpoint HP 27.5% -> t=0.5: elite lerp 5 -> -100 = -47.5
    public void Mid_elite_lerp() => Assert.Equal(-47.5, Router.SelectWeightProfile(Cfg(), 27.5).Weights["elite"], 9);

    [Fact]
    public void Disabled_hpAdaptive_stays_normal()
    {
        var c = Cfg(); c.HpAdaptive.Enabled = false;
        Assert.Equal(0, Router.SelectWeightProfile(c, 5).T);
    }

    // --- gold-aware factor ---------------------------------------------------
    [Fact] public void Gold_below_min_zero() => Assert.Equal(0, Router.GoldAwareShopFactor(Cfg(), 50), 9);
    [Fact] public void Gold_above_full_one() => Assert.Equal(1, Router.GoldAwareShopFactor(Cfg(), 300), 9);
    [Fact] public void Gold_mid_half() => Assert.Equal(0.5, Router.GoldAwareShopFactor(Cfg(), 162.5), 6);

    // --- DP: elite-vs-safe lanes --------------------------------------------
    private static Dictionary<string, MapNode> LaneGraph() => new()
    {
        ["cur"] = new("monster", new[] { "A1", "B1" }),
        ["A1"] = new("elite", new[] { "A2" }),
        ["A2"] = new("rest_site", new[] { "BOSS" }),
        ["B1"] = new("unknown", new[] { "B2" }),
        ["B2"] = new("unknown", new[] { "BOSS" }),
        ["BOSS"] = new("boss", Array.Empty<string>()),
    };

    private static Func<string, double> Wf(Dictionary<string, double> w)
        => t => w.TryGetValue(t, out var v) ? v : 1;

    [Fact] // Normal: elite lane (5+3=8) beats safe lane (2+2=4)
    public void Normal_routes_through_elite_rest()
        => Assert.Equal(new[] { "A1", "A2", "BOSS" }, Router.BestPath(LaneGraph(), "cur", Wf(Router.SelectWeightProfile(Cfg(), 80).Weights)));

    [Fact] // Panic: elite lane (-100+99=-1) loses to safe lane (3+3=6)
    public void Panic_avoids_gated_elite()
        => Assert.Equal(new[] { "B1", "B2", "BOSS" }, Router.BestPath(LaneGraph(), "cur", Wf(Router.SelectWeightProfile(Cfg(), 10).Weights)));

    [Fact] // forced elite (no alternative) still returns a path
    public void Forced_elite_still_routed()
    {
        var forced = new Dictionary<string, MapNode>
        {
            ["cur"] = new("monster", new[] { "E" }),
            ["E"] = new("elite", new[] { "BOSS" }),
            ["BOSS"] = new("boss", Array.Empty<string>()),
        };
        Assert.Equal(new[] { "E", "BOSS" }, Router.BestPath(forced, "cur", Wf(Router.SelectWeightProfile(Cfg(), 10).Weights)));
    }

    [Fact] // curKey with no children -> empty path (port of the "[]" contract)
    public void No_children_empty_path()
    {
        var g = new Dictionary<string, MapNode> { ["cur"] = new("monster", Array.Empty<string>()) };
        Assert.Empty(Router.BestPath(g, "cur", _ => 1));
    }
}
