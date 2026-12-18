using RouteTheSpire2.Core.Geometry;
using RouteTheSpire2.Core.Reader;

namespace RouteTheSpire2.Core.Runs;

/// <summary>
/// One map point found on screen: the managed <c>N*MapPoint</c> wrapper it came from, the
/// native Control pointer positions are re-read from, and its measured geometry.
/// <see cref="GeomPoint.Coord"/> starts null and is filled by the run source
/// (<see cref="IRunSource.AssignKeys"/>), because only the source knows how its node keys
/// were derived.
/// </summary>
public sealed record DiscoveredMapPoint(IDotNetObject Wrapper, ulong NativePtr, GeomPoint Geom);

/// <summary>
/// Where the active run is observed from. This is the seam that lets the overlay read a run
/// it has no save file for.
///
/// A source owns TWO related jobs, and they must stay together: producing the
/// <see cref="RunObservation"/>, and identifying which on-screen map point is which node.
/// Those are two halves of one decision — the save file numbers its nodes by grid coord and
/// must match them to the screen by geometry, whereas the live heap hands over the very
/// objects the screen was built from and can match them exactly. Splitting the two apart is
/// what previously made map discovery quietly depend on the save file.
///
/// Routing is deliberately NOT a source concern: every source funnels through
/// <see cref="Routing.Router.Route"/>, so sources can differ in what they observe but never
/// in how a route is chosen.
/// </summary>
public interface IRunSource
{
    /// <summary>Short name for engine logs and the diagnostic ("save", "memory").</summary>
    string Name { get; }

    /// <summary>
    /// Observe the active run, or null when there is nothing to route (not in a run, no data
    /// available to this source).
    ///
    /// Implementations MUST return the SAME instance while the underlying run is unchanged —
    /// the engine uses reference identity to skip re-routing, and sources that read the heap
    /// use it to throttle expensive scans. Returning a fresh equal instance every call is a
    /// performance bug, not a correctness one.
    /// </summary>
    RunObservation? Observe(NetRole role);

    /// <summary>
    /// Fill in <see cref="GeomPoint.Coord"/> for each discovered on-screen point, using
    /// whichever join the source's keys support. Points that cannot be identified are left
    /// null and are simply not drawn.
    /// </summary>
    void AssignKeys(IReadOnlyList<DiscoveredMapPoint> points, RunObservation observation);
}
