namespace RouteTheSpire2.Core.Runs;

/// <summary>How the engine sources run state. The destination is <see cref="MemoryOnly"/>.</summary>
public enum RunSourceMode
{
    /// <summary>
    /// MIGRATION MODE. The save file stays authoritative wherever it exists (singleplayer and
    /// host), and the heap is read alongside it purely to be compared — every divergence is
    /// logged. Roles the save cannot serve (a joined co-op client) are served by the heap, so
    /// client support is live in this mode. Use until the heap source has been observed to
    /// agree across real runs.
    /// </summary>
    SaveWithMemoryValidation,

    /// <summary>
    /// The heap is the only source, for every role. No file IO, no staleness, one code path.
    /// Switch here once <see cref="SaveWithMemoryValidation"/> has reported no divergence,
    /// after which the save source can be deleted outright.
    /// </summary>
    MemoryOnly,
}

/// <summary>
/// Chooses which source observes the run, and — while migrating — checks the two against each
/// other.
///
/// The comparison is the point: a joined client's route can never be checked against a save,
/// because none exists. But in singleplayer and as host BOTH sources see the same run, so any
/// disagreement there is a defect in the heap reader that would otherwise only ever show up as
/// a silently wrong route on someone else's screen. Validating where verification is possible
/// is what makes the unverifiable case trustworthy.
/// </summary>
public sealed class RunSourceSelector(
    IRunSource save, IRunSource memory, RunSourceMode mode, Action<string>? log = null) : IRunSource
{
    private readonly Action<string> _log = log ?? (_ => { });
    private IRunSource? _active;
    private string? _lastDivergence;
    private bool _everAgreed;

    /// <summary>The source that produced the most recent observation.</summary>
    private IRunSource Active => _active ?? memory;

    public string Name => Active.Name;

    /// <summary>The mode in force (surfaced for the diagnostic).</summary>
    public RunSourceMode Mode => mode;

    public RunObservation? Observe(NetRole role)
    {
        if (mode == RunSourceMode.MemoryOnly)
        {
            _active = memory;
            return memory.Observe(role);
        }

        var fromSave = save.Observe(role);
        var fromMemory = memory.Observe(role);

        // Roles that write no save (a joined client, a replay) can only be served by the heap.
        if (fromSave is null)
        {
            _active = memory;
            return fromMemory;
        }

        if (fromMemory is not null) Compare(fromSave, fromMemory);

        _active = save;
        return fromSave;
    }

    public void AssignKeys(IReadOnlyList<DiscoveredMapPoint> points, RunObservation observation)
        => Active.AssignKeys(points, observation);

    // Log each distinct disagreement once — a divergence that persists across ticks is one
    // problem, not hundreds of log lines.
    private void Compare(RunObservation fromSave, RunObservation fromMemory)
    {
        var difference = RunObservations.Explain(fromSave, fromMemory, partyStats: false);

        if (difference is null)
        {
            // Agreement is only claimed once HP and gold match too; until then it is just a lag.
            if (!RunObservations.AreEquivalent(fromSave, fromMemory)) return;
            // Agreement is announced once, and only the FIRST time — "no difference" must not
            // be deduplicated against the initial no-difference-seen-yet state, or the one
            // message that says the heap reader is trustworthy would never print.
            _lastDivergence = null;
            if (_everAgreed) return;
            _everAgreed = true;
            _log("RUN SOURCE: heap and save agree — the memory reader is tracking this run");
            return;
        }

        if (difference == _lastDivergence) return;
        _lastDivergence = difference;
        _log($"RUN SOURCE DIVERGENCE (save vs memory): {difference}");
    }
}
