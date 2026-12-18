using RouteTheSpire2.Core.Routing;

namespace RouteTheSpire2.Core.Runs;

/// <summary>
/// One party member's routing-relevant state. Co-op routes on the most conservative
/// member, so only the two values the weights actually consume are carried.
/// </summary>
/// <param name="HpPct">Current HP as a percentage of max (100 when max HP is unknown).</param>
/// <param name="Gold">Current gold.</param>
public readonly record struct PartyMember(double HpPct, double Gold);

/// <summary>
/// A source-neutral reading of the active run: the map DAG, where the party currently
/// stands, and the party itself. Deliberately UNROUTED — routing is a pure function of
/// this plus the weights (<see cref="Router.Route"/>), so every source shares identical
/// routing behaviour and only differs in how it obtains these three things.
///
/// The save file and the live game heap both produce this. Keeping the observation free
/// of weights/paths is what lets the two be compared field-for-field during the migration
/// to the memory source.
/// </summary>
public sealed record RunObservation
{
    /// <summary>Map DAG keyed by node key ("col,row"): room type + outgoing edges.</summary>
    public required IReadOnlyDictionary<string, MapNode> Points { get; init; }

    /// <summary>Where the party stands now, or null if that can't be determined.</summary>
    public string? CurrentKey { get; init; }

    /// <summary>The party. Empty is legal and routed as a safe default (see <see cref="Router.Route"/>).</summary>
    public IReadOnlyList<PartyMember> Party { get; init; } = Array.Empty<PartyMember>();
}
