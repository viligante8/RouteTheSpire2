using RouteTheSpire2.Core.Routing;

namespace RouteTheSpire2.Core.Tests;

/// <summary>
/// Pins <c>SaveGraph.BuildGraph</c> to the <c>loadGraph()</c> save-parsing + routing
/// behavior: act/map selection, party-minimum HP/gold, boss/start injection,
/// current-position resolution, and the gold-aware-in-normal-only rule.
/// </summary>
public class SaveGraphTests
{
    // Minimal save mirroring the routing.mjs DP oracle graph, as the game would serialize it.
    // cur(0,0) -> A1 elite(0,1) -> A2 rest(0,2) -> boss ; and safe lane B1/B2 unknown.
    private const string LaneSave = """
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

    [Fact]
    public void Healthy_high_gold_routes_through_elite_rest()
    {
        var g = SaveGraph.BuildGraph(LaneSave, RoutingConfig.Defaults())!;
        Assert.NotNull(g);
        Assert.Equal("normal", g.Profile);
        Assert.Equal("0,0", g.CurKey);
        Assert.Equal(new[] { "0,1", "0,2", "0,3" }, g.PathOrder); // elite+rest lane
        Assert.Equal(6, g.Points.Count); // 4 points + start + boss
    }

    [Fact]
    public void Low_hp_triggers_defensive_and_avoids_elite()
    {
        var save = LaneSave.Replace("\"current_hp\": 80", "\"current_hp\": 10");
        var g = SaveGraph.BuildGraph(save, RoutingConfig.Defaults())!;
        Assert.Equal("defensive", g.Profile);
        Assert.Equal(new[] { "1,1", "1,2", "0,3" }, g.PathOrder); // safe lane
    }

    [Fact]
    public void Party_uses_minimum_hp_and_gold()
    {
        var save = LaneSave.Replace(
            "\"players\": [ { \"current_hp\": 80, \"max_hp\": 100, \"gold\": 300 } ]",
            "\"players\": [ { \"current_hp\": 90, \"max_hp\": 100, \"gold\": 300 }, { \"current_hp\": 12, \"max_hp\": 100, \"gold\": 5 } ]");
        var g = SaveGraph.BuildGraph(save, RoutingConfig.Defaults())!;
        Assert.Equal(2, g.PartyCount);
        Assert.Equal(12, g.MinHpPct);  // lowest party HP%
        Assert.Equal(5, g.Gold);       // lowest party gold
        Assert.Equal("defensive", g.Profile);
    }

    [Fact]
    public void Current_position_is_last_visited_coord()
    {
        var save = LaneSave.Replace(
            "\"visited_map_coords\": [ { \"col\": 0, \"row\": 0 } ]",
            "\"visited_map_coords\": [ { \"col\": 0, \"row\": 0 }, { \"col\": 0, \"row\": 1 } ]");
        var g = SaveGraph.BuildGraph(save, RoutingConfig.Defaults())!;
        Assert.Equal("0,1", g.CurKey);
    }

    [Fact]
    public void Gold_aware_scales_shop_only_in_normal_profile()
    {
        // A choice between a shop lane and a monster lane; low gold makes shop worthless.
        const string shopSave = """
        {
          "current_act_index": 0,
          "players": [ { "current_hp": 100, "max_hp": 100, "gold": 0 } ],
          "visited_map_coords": [ { "col": 0, "row": 0 } ],
          "acts": [ { "saved_map": {
            "start": { "coord": { "col": 0, "row": 0 }, "children": [ {"col":0,"row":1}, {"col":1,"row":1} ] },
            "points": [
              { "coord": { "col": 0, "row": 1 }, "type": "shop",    "children": [ {"col":0,"row":2} ] },
              { "coord": { "col": 1, "row": 1 }, "type": "monster", "children": [ {"col":0,"row":2} ] }
            ],
            "boss": { "coord": { "col": 0, "row": 2 } }
          } } ]
        }
        """;
        // gold 0 => shop factor 0 => shop weight 0 < monster 1, route through monster.
        var g = SaveGraph.BuildGraph(shopSave, RoutingConfig.Defaults())!;
        Assert.Equal(new[] { "1,1", "0,2" }, g.PathOrder);

        // gold 300 => shop factor 1 => shop weight 2 > monster 1, route through shop.
        var rich = shopSave.Replace("\"gold\": 0", "\"gold\": 300");
        var g2 = SaveGraph.BuildGraph(rich, RoutingConfig.Defaults())!;
        Assert.Equal(new[] { "0,1", "0,2" }, g2.PathOrder);
    }

    [Fact]
    public void Malformed_save_returns_null()
        => Assert.Null(SaveGraph.BuildGraph("{ \"acts\": [] }", RoutingConfig.Defaults()));
}
