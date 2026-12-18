using System.Globalization;
using System.Text.Json;
using RouteTheSpire2.Core.Runs;

namespace RouteTheSpire2.Core.Routing;

/// <summary>
/// A routed run: the map graph plus the chosen path and the inputs that chose it.
/// Produced by <see cref="Router.Route"/> from a <see cref="RunObservation"/>, whatever
/// observed it.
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
/// Parses <c>current_run.save</c> / <c>current_run_mp.save</c> JSON into a
/// <see cref="RunObservation"/>. Parsing ONLY — routing belongs to <see cref="Router.Route"/>,
/// which is shared with every other run source.
/// </summary>
public static class SaveGraph
{
    /// <summary>Grid-coordinate key "col,row". Port of <c>ckey</c>.</summary>
    public static string CKey(JsonElement coord)
        => $"{JsNum(GetNum(coord, "col"))},{JsNum(GetNum(coord, "row"))}";

    /// <summary>
    /// Parse a raw save into an observation, or null on any structural error
    /// (matches the JS try/catch → null path).
    /// </summary>
    public static RunObservation? Parse(string saveJson)
    {
        try
        {
            using var doc = JsonDocument.Parse(saveJson);
            var save = doc.RootElement;

            var actIndex = (int)GetNum(save, "current_act_index");
            var acts = save.GetProperty("acts");
            var map = acts[actIndex].GetProperty("saved_map");

            // MULTIPLAYER: every player is carried; Router.Route routes on the most
            // conservative member. Single-player is simply a party of one.
            var party = new List<PartyMember>();
            if (save.TryGetProperty("players", out var players) && players.ValueKind == JsonValueKind.Array)
                foreach (var p in players.EnumerateArray())
                    party.Add(new PartyMember(HpPctOf(p), TryNum(p, "gold") ?? 0));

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

            return new RunObservation { Points = pts, CurrentKey = curKey, Party = party };
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// Parse + route in one step. Retained as the pinned entry point for the save-parsing
    /// regression tests and the offline diagnostic.
    /// </summary>
    public static RunGraph? BuildGraph(string saveJson, RoutingConfig cfg)
        => Parse(saveJson) is { } obs ? Router.Route(obs, cfg) : null;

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
