namespace RouteTheSpire2.Core.Routing;

/// <summary>Which run-save file a path is: the game writes a separate one for multiplayer.</summary>
public enum RunSaveKind
{
    /// <summary><c>current_run.save</c> — written for <c>NetGameType.Singleplayer</c>.</summary>
    Singleplayer,

    /// <summary><c>current_run_mp.save</c> — written for <c>NetGameType.Host</c>.</summary>
    Multiplayer,
}

/// <summary>
/// Resolves the active run's save file: the most-recently-modified run save anywhere
/// under the Steam-account root (depth ≤ 4). Handles vanilla (<c>profile1\saves\</c>) vs
/// modded (<c>modded\profile1\saves\</c>) automatically. Cached; re-scans only when a
/// cached file disappears or the scan is stale.
///
/// MULTIPLAYER: the game writes co-op runs to a DIFFERENT file — <c>current_run_mp.save</c>
/// (<c>RunSaveManager.multiplayerRunSaveFileName</c>) — and only ever writes a save at all
/// when it is the singleplayer or HOST peer; a joined client writes nothing. Both names are
/// therefore scanned, and <see cref="Resolve"/> takes an optional <c>require</c> so the
/// engine can demand the file matching the net role it read from memory. That matters
/// because "freshest wins" alone would happily latch onto a leftover single-player save
/// during a co-op run and draw a confident route for an entirely different map.
/// </summary>
public sealed class SaveLocator(string saveRoot, TimeSpan? rescanInterval = null)
{
    /// <summary>Single-player run save (<c>RunSaveManager.runSaveFileName</c>).</summary>
    public const string SingleplayerFileName = "current_run.save";

    /// <summary>Co-op run save (<c>RunSaveManager.multiplayerRunSaveFileName</c>).</summary>
    public const string MultiplayerFileName = "current_run_mp.save";

    private readonly string _saveRoot = saveRoot;
    private readonly TimeSpan _rescan = rescanInterval ?? TimeSpan.FromSeconds(4); // SAVE_RESCAN_MS
    private readonly Dictionary<RunSaveKind, string> _freshestByKind = new();
    private readonly Dictionary<RunSaveKind, DateTime> _mtimeByKind = new();
    private string? _resolved;
    private DateTime _lastScan = DateTime.MinValue;

    /// <summary>Fired once whenever the resolved save file changes (for logging).</summary>
    public event Action<string?>? SaveFileChanged;

    /// <summary>Which kind the last <see cref="Resolve"/> returned, or null if none.</summary>
    public RunSaveKind? ResolvedKind { get; private set; }

    /// <summary>Map a file name to its save kind, or null if it is not a run save.</summary>
    public static RunSaveKind? KindOf(string path) => Path.GetFileName(path) switch
    {
        SingleplayerFileName => RunSaveKind.Singleplayer,
        MultiplayerFileName => RunSaveKind.Multiplayer,
        _ => null,
    };

    /// <summary>
    /// Resolve the active run's save, or null if not in a run.
    /// </summary>
    /// <param name="require">
    /// When set, ONLY a save of that kind is acceptable — used once the engine knows the net
    /// role, so a co-op run can never fall back to a stale single-player save (and vice versa).
    /// When null (reader not attached / role unknown), the freshest of either kind wins.
    /// </param>
    public string? Resolve(RunSaveKind? require = null)
    {
        Rescan(require);

        string? pick;
        if (require is { } kind)
            _freshestByKind.TryGetValue(kind, out pick);
        else
            pick = FreshestOverall();

        if (pick != _resolved)
        {
            _resolved = pick;
            ResolvedKind = pick is null ? null : KindOf(pick);
            SaveFileChanged?.Invoke(pick);
        }
        return pick;
    }

    // Re-scan when the cache is stale or the file we would hand back has vanished.
    private void Rescan(RunSaveKind? require)
    {
        var now = DateTime.UtcNow;
        var wanted = require is { } k
            ? (_freshestByKind.TryGetValue(k, out var w) ? w : null)
            : FreshestOverall();
        if (wanted is not null && File.Exists(wanted) && now - _lastScan < _rescan) return;
        _lastScan = now;

        _freshestByKind.Clear();
        _mtimeByKind.Clear();
        foreach (var f in FindSaveFiles(_saveRoot, 0))
        {
            if (KindOf(f) is not { } kind) continue;
            try
            {
                var m = File.GetLastWriteTimeUtc(f);
                if (_mtimeByKind.TryGetValue(kind, out var prev) && prev >= m) continue;
                _mtimeByKind[kind] = m;
                _freshestByKind[kind] = f;
            }
            catch { /* ignore unreadable */ }
        }
    }

    private string? FreshestOverall()
    {
        string? best = null;
        var bestMtime = DateTime.MinValue;
        foreach (var (kind, path) in _freshestByKind)
            if (_mtimeByKind.TryGetValue(kind, out var m) && m > bestMtime) { bestMtime = m; best = path; }
        return best;
    }

    /// <summary>
    /// Recursively collect every run save (either kind) under <paramref name="dir"/> (depth ≤ 4).
    /// The game's own <c>.backup</c> copies are deliberately excluded — they are by definition
    /// the previous state and would route a room behind.
    /// </summary>
    public static IEnumerable<string> FindSaveFiles(string dir, int depth)
    {
        if (depth > 4) yield break;
        string[] entries;
        try { entries = Directory.GetFileSystemEntries(dir); }
        catch { yield break; }
        foreach (var full in entries)
        {
            if (Directory.Exists(full))
            {
                foreach (var f in FindSaveFiles(full, depth + 1)) yield return f;
            }
            else if (KindOf(full) is not null)
            {
                yield return full;
            }
        }
    }
}
