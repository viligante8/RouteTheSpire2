using System.Globalization;
using System.Text.Json;

namespace RouteTheSpire2.Core.Routing;

/// <summary>
/// Result of parsing a <c>current_run.save</c> into a routing graph + optimal path.
/// Mirrors the <c>graphCache</c> object built by <c>loadGraph()</c> plus the values
/// the engine logs (curKey/gold/minHpPct).
/// </summary>
public sealed class RunGraph
{
    public required Dictionary<string, MapNode> Points { get; init; }
    public required IReadOnlyList<string> PathOrder { get; init; }
    public required HashSet<string> Path { get; init; }
    public required string Profile { get; init; }
    public string? CurKey { get; init; }
    public double Gold { get; init; }
    public double MinHpPct { get; init; }
    public int PartyCount { get; init; }
}

/// <summary>
/// Save-file map graph + optimal path. Faithful port of the "SAVE-FILE MAP GRAPH"
/// section of overlay.mjs (<c>loadGraph()</c>), factored so the parse is pure and
/// unit-testable independent of file IO and memory reads.
/// </summary>
public static class SaveGraph
{
    /// <summary>Grid-coordinate key "col,row". Port of <c>ckey</c>.</summary>
    public static string CKey(JsonElement coord)
        => $"{JsNum(GetNum(coord, "col"))},{JsNum(GetNum(coord, "row"))}";

    /// <summary>
    /// Parse a raw <c>current_run.save</c> JSON string into the graph + best path,
    /// using <paramref name="cfg"/> for weights and the gold/HP dynamic features.
    /// Returns null on any structural error (matches the JS try/catch → null path).
    /// </summary>
    public static RunGraph? BuildGraph(string saveJson, RoutingConfig cfg)
    {
        try
        {
            using var doc = JsonDocument.Parse(saveJson);
            var save = doc.RootElement;

            var actIndex = (int)GetNum(save, "current_act_index");
            var acts = save.GetProperty("acts");
            var map = acts[actIndex].GetProperty("saved_map");

            // MULTIPLAYER: route on the most-conservative party member — lowest HP%
            // (defensive reroute) and lowest gold (shop weight). Single-player = party
            // of one. Missing/empty players → one empty record (safe defaults).
            var party = new List<JsonElement>();
            if (save.TryGetProperty("players", out var players) && players.ValueKind == JsonValueKind.Array && players.GetArrayLength() > 0)
                foreach (var p in players.EnumerateArray()) party.Add(p);

            double minHpPct, gold;
            int partyCount;
            if (party.Count == 0)
            {
                minHpPct = 100; gold = 0; partyCount = 1; // fallback [{}]
            }
            else
            {
                minHpPct = party.Min(HpPctOf);
                gold = party.Min(p => TryNum(p, "gold") ?? 0);
                partyCount = party.Count;
            }

            // nodes: "col,row" → { type, children: ["col,row", ...] }
            var pts = new Dictionary<string, MapNode>();
            foreach (var p in map.GetProperty("points").EnumerateArray())
            {
                var key = CKey(p.GetProperty("coord"));
                pts[key] = new MapNode(GetStr(p, "type") ?? "", ChildKeys(p));
            }
            if (map.TryGetProperty("boss", out var boss) && boss.ValueKind == JsonValueKind.Object)
                pts[CKey(boss.GetProperty("coord"))] = new MapNode("boss", Array.Empty<string>());
            if (map.TryGetProperty("start", out var start) && start.ValueKind == JsonValueKind.Object
                && start.TryGetProperty("coord", out _))
                pts[CKey(start.GetProperty("coord"))] = new MapNode(GetStr(start, "type") ?? "ancient", ChildKeys(start));

            // visited_map_coords = visited coords in order; last one = current position
            string? curKey = null;
            if (save.TryGetProperty("visited_map_coords", out var visited)
                && visited.ValueKind == JsonValueKind.Array && visited.GetArrayLength() > 0)
                curKey = CKey(visited[visited.GetArrayLength() - 1]);
            else if (map.TryGetProperty("start", out var s2) && s2.TryGetProperty("coord", out var sc))
                curKey = CKey(sc);

            var profile = Router.SelectWeightProfile(cfg, minHpPct);

            double NodeWeight(string type)
            {
                var w = profile.Weights.TryGetValue(type, out var v) ? v : 1;
                // Gold-aware scaling is irrelevant when routing defensively (a shop is
                // valued as safe passage there, not for buying) — skip in defensive.
                if (type == "shop" && profile.Profile != "defensive")
                    w *= Router.GoldAwareShopFactor(cfg, gold);
                return w;
            }

            var path = Router.BestPath(pts, curKey, NodeWeight);
            return new RunGraph
            {
                Points = pts,
                PathOrder = path,
                Path = new HashSet<string>(path),
                Profile = profile.Profile,
                CurKey = curKey,
                Gold = gold,
                MinHpPct = minHpPct,
                PartyCount = partyCount,
            };
        }
        catch
        {
            return null;
        }
    }

    private static IReadOnlyList<string> ChildKeys(JsonElement node)
    {
        if (!node.TryGetProperty("children", out var ch) || ch.ValueKind != JsonValueKind.Array)
            return Array.Empty<string>();
        var list = new List<string>(ch.GetArrayLength());
        foreach (var c in ch.EnumerateArray()) list.Add(CKey(c));
        return list;
    }

    // hpPctOf: (p.max_hp ? 100 * (p.current_hp ?? p.max_hp) / p.max_hp : 100)
    private static double HpPctOf(JsonElement p)
    {
        var maxHp = TryNum(p, "max_hp");
        if (maxHp is null || maxHp.Value == 0) return 100;
        var cur = TryNum(p, "current_hp") ?? maxHp.Value;
        return 100 * cur / maxHp.Value;
    }

    private static double GetNum(JsonElement obj, string name) => obj.GetProperty(name).GetDouble();

    private static double? TryNum(JsonElement obj, string name)
        => obj.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : null;

    private static string? GetStr(JsonElement obj, string name)
        => obj.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    /// <summary>Render a number the way a JS template literal would (integers without ".0").</summary>
    private static string JsNum(double d)
        => d == Math.Truncate(d) && !double.IsInfinity(d)
            ? ((long)d).ToString(CultureInfo.InvariantCulture)
            : d.ToString("R", CultureInfo.InvariantCulture);
}
