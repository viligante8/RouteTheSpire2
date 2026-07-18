using RouteTheSpire2.Core.Geometry;

namespace RouteTheSpire2.Core.Engine;

/// <summary>One on-path map point in a <see cref="Snapshot"/> (screen px, pre-zoom).</summary>
public sealed record SnapshotPoint(double X, double Y, double Width, double Height, string Type, bool OnPath, string? Coord);

/// <summary>One point on the drawn path polyline (center of a map point, pre-zoom).</summary>
public readonly record struct SnapshotPathPoint(double X, double Y);

/// <summary>
/// The complete per-frame overlay state — the in-process replacement for the old
/// HTTP <c>/positions</c> payload. Field names/units match the JS snapshot so the
/// golden fixtures in <c>harness/golden/</c> remain the regression oracle:
/// coordinates are game-content pixels multiplied by <see cref="Zoom"/> at draw time.
/// </summary>
public sealed record Snapshot
{
    public double X { get; init; }
    public double Y { get; init; }
    public double W { get; init; }
    public double H { get; init; }
    public double Zoom { get; init; } = 1;
    public bool MapOpen { get; init; }
    public IReadOnlyList<SnapshotPoint> MapNodes { get; init; } = Array.Empty<SnapshotPoint>();
    public IReadOnlyList<SnapshotPathPoint> MapPath { get; init; } = Array.Empty<SnapshotPathPoint>();
    public double ClipTop { get; init; }
    public bool Focused { get; init; }
    public double Width { get; init; }
    public double Height { get; init; }
    public int PollMs { get; init; } = 16;
    public string Profile { get; init; } = "normal";

    /// <summary>An empty, not-in-a-run snapshot (nothing drawn).</summary>
    public static Snapshot Empty { get; } = new();
}
