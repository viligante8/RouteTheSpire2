namespace RouteTheSpire2.Core.Routing;

/// <summary>
/// Resolves the active run's save file: the most-recently-modified
/// <c>current_run.save</c> anywhere under the Steam-account root (depth ≤ 4).
/// Handles vanilla (<c>profile1\saves\</c>) vs modded (<c>modded\profile1\saves\</c>)
/// automatically. Cached; re-scans only when the cached file disappears or the scan
/// is stale. Port of <c>findSaveFiles</c>/<c>resolveSaveFile</c> in overlay.mjs.
/// </summary>
public sealed class SaveLocator(string saveRoot, TimeSpan? rescanInterval = null)
{
    private readonly string _saveRoot = saveRoot;
    private readonly TimeSpan _rescan = rescanInterval ?? TimeSpan.FromSeconds(4); // SAVE_RESCAN_MS
    private string? _resolved;
    private DateTime _lastScan = DateTime.MinValue;

    /// <summary>Fired once whenever the resolved save file changes (for logging).</summary>
    public event Action<string?>? SaveFileChanged;

    /// <summary>Resolve the freshest current_run.save, or null if not in a run.</summary>
    public string? Resolve()
    {
        var now = DateTime.UtcNow;
        if (_resolved is not null && File.Exists(_resolved) && now - _lastScan < _rescan)
            return _resolved;
        _lastScan = now;

        string? best = null;
        var bestMtime = DateTime.MinValue;
        foreach (var f in FindSaveFiles(_saveRoot, 0))
        {
            try
            {
                var m = File.GetLastWriteTimeUtc(f);
                if (m > bestMtime) { bestMtime = m; best = f; }
            }
            catch { /* ignore unreadable */ }
        }

        if (best != _resolved) SaveFileChanged?.Invoke(best);
        _resolved = best;
        return _resolved;
    }

    /// <summary>Recursively collect every <c>current_run.save</c> under <paramref name="dir"/> (depth ≤ 4).</summary>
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
            else if (Path.GetFileName(full) == "current_run.save")
            {
                yield return full;
            }
        }
    }
}
