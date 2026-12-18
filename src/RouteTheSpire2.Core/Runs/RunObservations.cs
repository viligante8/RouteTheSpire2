namespace RouteTheSpire2.Core.Runs;

/// <summary>
/// Structural comparison of two observations.
///
/// Serves two purposes deliberately kept as one implementation: a source uses it to avoid
/// handing back a fresh-but-identical observation (which would make the engine re-route and
/// re-log on every scan), and the cross-source validation uses it to assert that the heap and
/// the save file describe the SAME run. If those two ever used different notions of "same",
/// the validation would be checking something the engine doesn't care about.
/// </summary>
public static class RunObservations
{
    /// <summary>True when both describe the same map, position and party.</summary>
    public static bool AreEquivalent(RunObservation a, RunObservation b)
        => Explain(a, b) is null;

    /// <summary>
    /// Null when equivalent, otherwise the FIRST difference in human terms — the message a
    /// validation failure or a post-patch diagnosis actually needs.
    ///
    /// <paramref name="partyStats"/> false ignores HP and gold, which differ legitimately while a
    /// room is in progress: the heap is live, the save only updates between rooms.
    /// </summary>
    public static string? Explain(RunObservation a, RunObservation b, bool partyStats = true)
    {
        if (a.CurrentKey != b.CurrentKey)
            return $"current position: {a.CurrentKey ?? "(none)"} vs {b.CurrentKey ?? "(none)"}";

        if (a.Points.Count != b.Points.Count)
            return $"node count: {a.Points.Count} vs {b.Points.Count}";

        foreach (var (key, node) in a.Points)
        {
            if (!b.Points.TryGetValue(key, out var other))
                return $"node {key} missing from the second observation";
            if (node.Type != other.Type)
                return $"node {key} type: '{node.Type}' vs '{other.Type}'";
            if (!SameEdges(node.Children, other.Children))
                return $"node {key} edges: [{string.Join(" ", node.Children)}] vs [{string.Join(" ", other.Children)}]";
        }

        if (a.Party.Count != b.Party.Count)
            return $"party size: {a.Party.Count} vs {b.Party.Count}";

        // Party ORDER is not guaranteed to agree between sources, so compare the aggregates
        // routing actually consumes: the minimum HP% and the minimum gold.
        if (partyStats && a.Party.Count > 0)
        {
            var (aHp, aGold) = (a.Party.Min(p => p.HpPct), a.Party.Min(p => p.Gold));
            var (bHp, bGold) = (b.Party.Min(p => p.HpPct), b.Party.Min(p => p.Gold));
            if (Math.Abs(aHp - bHp) > 1e-6) return $"party min HP%: {aHp:0.###} vs {bHp:0.###}";
            if (Math.Abs(aGold - bGold) > 1e-6) return $"party min gold: {aGold} vs {bGold}";
        }

        return null;
    }

    // Edge SETS must match; the order a HashSet enumerates in is not meaningful.
    private static bool SameEdges(IReadOnlyList<string> x, IReadOnlyList<string> y)
    {
        if (x.Count != y.Count) return false;
        if (x.Count == 0) return true;
        var set = new HashSet<string>(x, StringComparer.Ordinal);
        set.SymmetricExceptWith(y);
        return set.Count == 0;
    }
}
