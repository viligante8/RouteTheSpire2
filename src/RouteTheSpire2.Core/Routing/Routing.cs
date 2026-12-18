using RouteTheSpire2.Core.Runs;

namespace RouteTheSpire2.Core.Routing;

/// <summary>A map node in the routing DAG: room type + outgoing edges (child keys).</summary>
public sealed record MapNode(string Type, IReadOnlyList<string> Children);

/// <summary>Result of <see cref="Router.SelectWeightProfile"/>.</summary>
/// <param name="Weights">Base weights, lerped toward the defensive set by <paramref name="T"/>.</param>
/// <param name="Profile">"normal" or "defensive".</param>
/// <param name="T">0 at/above threshold, 1 at/below panic, linear between.</param>
public sealed record WeightProfile(Dictionary<string, double> Weights, string Profile, double T);

/// <summary>
/// Pure routing logic — faithful port of routing.mjs (no game/memory deps).
/// Behavior is pinned by <c>RouteTheSpire2.Core.Tests.RoutingTests</c>, which mirrors
/// the original <c>harness/test-routing.mjs</c> oracle case-for-case.
/// </summary>
public static class Router
{
    private static double Clamp01(double x) => Math.Max(0, Math.Min(1, x));

    /// <summary>
    /// Route an observed run. This is THE routing entry point — every run source funnels
    /// through it, so the save file and the live heap can never diverge in routing behaviour,
    /// only in how they observed the run.
    ///
    /// Co-op routes on the MOST CONSERVATIVE party member: the lowest HP% drives the
    /// defensive reroute and the lowest gold drives the shop weighting. An empty party is
    /// treated as a healthy, broke party of one — the same safe default the save parser has
    /// always used for a save with no players array.
    /// </summary>
    public static RunGraph Route(RunObservation obs, RoutingConfig cfg)
    {
        double minHpPct, gold;
        int partyCount;
        if (obs.Party.Count == 0)
        {
            minHpPct = 100; gold = 0; partyCount = 1;
        }
        else
        {
            minHpPct = obs.Party.Min(p => p.HpPct);
            gold = obs.Party.Min(p => p.Gold);
            partyCount = obs.Party.Count;
        }

        var profile = SelectWeightProfile(cfg, minHpPct);

        double NodeWeight(string type)
        {
            var w = profile.Weights.TryGetValue(type, out var v) ? v : 1;
            // Gold-aware scaling is irrelevant when routing defensively (a shop is valued as
            // safe passage there, not for buying) — skip in defensive.
            if (type == "shop" && profile.Profile != "defensive")
                w *= GoldAwareShopFactor(cfg, gold);
            return w;
        }

        var path = BestPath(obs.Points, obs.CurrentKey, NodeWeight);
        return new RunGraph
        {
            Points = obs.Points is Dictionary<string, MapNode> d ? d : new Dictionary<string, MapNode>(obs.Points),
            PathOrder = path,
            Path = new HashSet<string>(path),
            Profile = profile.Profile,
            CurKey = obs.CurrentKey,
            Gold = gold,
            MinHpPct = minHpPct,
            PartyCount = partyCount,
        };
    }

    /// <summary>
    /// Gold-aware shop multiplier 0..1 (×0 at/below minUsefulGold, ×1 at/above
    /// fullValueGold, linear between). Port of <c>goldAwareShopFactor</c>.
    /// </summary>
    public static double GoldAwareShopFactor(RoutingConfig cfg, double gold)
    {
        var g = cfg.GoldAware;
        if (g is null || !g.Enabled) return 1;
        return Clamp01((gold - g.MinUsefulGold) / Math.Max(1, g.FullValueGold - g.MinUsefulGold));
    }

    /// <summary>
    /// HP-aware weight set. <c>t=0</c> at/above thresholdPct (normal), <c>t=1</c>
    /// at/below panicPct (full panic), linear between; weights lerp from base toward
    /// the <c>defensive</c> set by t. <paramref name="hpPct"/> is the party-MINIMUM
    /// HP% (co-op: most-conservative member). Port of <c>selectWeightProfile</c>.
    /// </summary>
    public static WeightProfile SelectWeightProfile(RoutingConfig cfg, double hpPct)
    {
        var hp = cfg.HpAdaptive;
        if (hp is null || !hp.Enabled)
            return new WeightProfile(new Dictionary<string, double>(cfg.Weights), "normal", 0);

        var span = Math.Max(1, hp.ThresholdPct - hp.PanicPct);
        var t = Clamp01((hp.ThresholdPct - hpPct) / span);
        if (t <= 0)
            return new WeightProfile(new Dictionary<string, double>(cfg.Weights), "normal", 0);

        var weights = new Dictionary<string, double>(cfg.Weights);
        foreach (var (k, panicVal) in hp.Defensive)
        {
            var baseVal = cfg.Weights.TryGetValue(k, out var b) ? b : 0;
            weights[k] = baseVal + (panicVal - baseVal) * t; // lerp base -> panic
        }
        return new WeightProfile(weights, "defensive", t);
    }

    /// <summary>
    /// Max-sum best path over the DAG from <paramref name="curKey"/> to a leaf (boss).
    /// Supports NEGATIVE weights (no clamping, -∞ sentinel). Safe because every path
    /// from a node to the boss is the same length (row-structured map), so max-sum has
    /// no length bias. Returns the path as an ordered list of keys (excluding curKey),
    /// or empty if curKey has no children. Port of <c>bestPath</c>.
    /// </summary>
    public static List<string> BestPath(
        IReadOnlyDictionary<string, MapNode> pts, string? curKey, Func<string, double> nodeWeight)
    {
        var memo = new Dictionary<string, (double Score, string? Next)>();

        (double Score, string? Next) Best(string k)
        {
            if (memo.TryGetValue(k, out var cached)) return cached;
            if (!pts.TryGetValue(k, out var p))
            {
                var r0 = (0.0, (string?)null);
                memo[k] = r0;
                return r0;
            }
            double bs = double.NegativeInfinity;
            string? bn = null;
            foreach (var c in p.Children)
            {
                var r = Best(c);
                if (r.Score > bs) { bs = r.Score; bn = c; }
            }
            var childContrib = bn is null ? 0 : bs; // leaf: no downstream contribution
            var res = (childContrib + nodeWeight(p.Type), bn);
            memo[k] = res;
            return res;
        }

        var path = new List<string>();
        if (curKey is not null && pts.TryGetValue(curKey, out var cur))
        {
            double bs = double.NegativeInfinity;
            string? k = null;
            foreach (var c in cur.Children)
            {
                var r = Best(c);
                if (r.Score > bs) { bs = r.Score; k = c; }
            }
            while (k is not null)
            {
                path.Add(k);
                k = Best(k).Next;
            }
        }
        return path;
    }
}
