using RouteTheSpire2.Core.Routing;

namespace RouteTheSpire2.Core.Runs;

/// <summary>
/// Which network peer the local game is, mirroring the game's <c>NetGameType</c>.
/// Read from the CONCRETE class of <c>RunManager.Instance.NetService</c> (see
/// <c>Bind.NetRoles</c>) rather than the enum, because <c>INetGameService.Type</c>
/// is an interface property with no guaranteed backing field.
/// </summary>
public enum NetRole
{
    /// <summary>Not in a run, or the service class isn't in the bind map (e.g. after a patch).</summary>
    Unknown,
    Singleplayer,
    Host,
    Client,
    Replay,
}

/// <summary>Consequences of the net role for save selection and routing.</summary>
public static class NetRoleExtensions
{
    /// <summary>
    /// The ONLY run save valid for this role, or null when unknown (then the freshest of
    /// either kind wins, preserving the pre-multiplayer behavior). Host writes the co-op
    /// save; singleplayer writes the single-player one.
    /// </summary>
    public static RunSaveKind? SaveKind(this NetRole role) => role switch
    {
        NetRole.Singleplayer => RunSaveKind.Singleplayer,
        NetRole.Host => RunSaveKind.Multiplayer,
        _ => null,
    };

    /// <summary>
    /// False when no save-derived route can be trusted. A joined co-op CLIENT never writes a
    /// run save (<c>RunSaveManager.SaveRun</c> returns early unless singleplayer or host), and
    /// neither does a replay, so anything found on disk belongs to a DIFFERENT run — drawing it
    /// would confidently circle the wrong rooms. Clients are
    /// routed from the live <c>RunState</c> instead (<see cref="MemoryRunSource"/>).
    /// </summary>
    public static bool CanRouteFromSave(this NetRole role)
        => role is NetRole.Unknown or NetRole.Singleplayer or NetRole.Host;
}
