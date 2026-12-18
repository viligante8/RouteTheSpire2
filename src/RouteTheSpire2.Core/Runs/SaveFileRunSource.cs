using RouteTheSpire2.Core.Geometry;
using RouteTheSpire2.Core.Routing;

namespace RouteTheSpire2.Core.Runs;

/// <summary>
/// Observes the run from the game's own run save on disk.
///
/// Only the singleplayer and host peers write a save (<c>RunSaveManager.SaveRun</c>), and
/// they write to different files, so the net role selects which file is acceptable — see
/// <see cref="SaveLocator"/>. Roles that write no save observe nothing here.
///
/// On-screen points are matched to save nodes by GEOMETRY: the save knows grid coords but
/// nothing about the screen, so rows are clustered by y and bijected against the save's rows
/// bottom-up. That join is why this source, unlike a heap-backed one, needs the map to have
/// the same shape on screen as in the file.
/// </summary>
public sealed class SaveFileRunSource(SaveLocator locator, Action<string>? log = null) : IRunSource
{
    private readonly Action<string> _log = log ?? (_ => { });

    private RunObservation? _observation;
    private string? _savePath;
    private DateTime _saveMtime;

    public string Name => "save";

    /// <summary>The save file the last observation came from (for diagnostics).</summary>
    public string? SavePath => _savePath;

    public RunObservation? Observe(NetRole role)
    {
        if (!role.CanRouteFromSave())
        {
            // A joined client (or a replay) writes no save, so anything on disk belongs to a
            // DIFFERENT run. Observing nothing is the honest answer.
            Forget();
            return null;
        }

        // Demand the file matching the role: the host's co-op run lives in current_run_mp.save,
        // and "whichever save is freshest" would let a leftover single-player save win whenever
        // the co-op one hasn't been written yet.
        var saveFile = locator.Resolve(role.SaveKind());
        if (saveFile is null) { Forget(); return null; }

        DateTime mtime;
        try { mtime = File.GetLastWriteTimeUtc(saveFile); }
        catch { return _observation; } // transient IO — keep what we had

        // Unchanged file → same instance, so the engine skips re-routing.
        if (_observation is not null && saveFile == _savePath && mtime == _saveMtime) return _observation;

        _savePath = saveFile;
        _saveMtime = mtime;
        var json = SafeRead(saveFile);
        _observation = json is null ? null : SaveGraph.Parse(json);
        return _observation;
    }

    /// <summary>
    /// Geometry bijection: cluster on-screen points into rows and match them, bottom-up,
    /// against the save's rows. Delegates to the behaviour pinned by the golden fixtures.
    /// </summary>
    public void AssignKeys(IReadOnlyList<DiscoveredMapPoint> points, RunObservation observation)
        => GeometryCoords.AssignByGeometry(
            points.Select(p => p.Geom).ToList(), observation.Points.Keys, _log);

    private void Forget()
    {
        _observation = null;
        _savePath = null;
        _saveMtime = default;
    }

    private static string? SafeRead(string path)
    {
        try { return File.ReadAllText(path); } catch { return null; }
    }
}
