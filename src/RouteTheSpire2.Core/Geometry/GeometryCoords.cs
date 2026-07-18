using System.Globalization;

namespace RouteTheSpire2.Core.Geometry;

/// <summary>A discovered on-screen map point; <see cref="Coord"/> is filled by coord probing or geometry.</summary>
public sealed class GeomPoint
{
    public double X { get; init; }
    public double Y { get; init; }
    public double Width { get; init; }
    public double Height { get; init; }
    public string? Coord { get; set; }
}

/// <summary>
/// Geometry fallback for assigning grid coordinates when the coord field can't be
/// read from memory. ALL map points stay visible even off-screen, so the collected
/// set is complete: cluster by screen y → rows (bottom = lowest row), sort each
/// cluster by x, and biject to the save-file columns sorted ascending. Faithful port
/// of <c>assignCoordsByGeometry</c> in overlay.mjs.
/// </summary>
public static class GeometryCoords
{
    private const double RowGapPx = 60; // row spacing ~150px; cluster tolerance

    /// <summary>
    /// Assign <see cref="GeomPoint.Coord"/> in place. <paramref name="pointKeys"/> is the
    /// set of save-graph keys ("col,row"). <paramref name="softErr"/> receives the same
    /// diagnostic strings the JS logs on a mismatch (and aborts/continues identically).
    /// </summary>
    public static void AssignByGeometry(
        IReadOnlyList<GeomPoint> nodes, IEnumerable<string> pointKeys, Action<string>? softErr = null)
    {
        var saveRows = new Dictionary<int, List<int>>(); // row → [cols]
        foreach (var k in pointKeys)
        {
            var parts = k.Split(',');
            var col = int.Parse(parts[0], CultureInfo.InvariantCulture);
            var row = int.Parse(parts[1], CultureInfo.InvariantCulture);
            if (!saveRows.TryGetValue(row, out var cols)) saveRows[row] = cols = new List<int>();
            cols.Add(col);
        }
        var rowNums = saveRows.Keys.OrderBy(r => r).ToList();
        foreach (var r in rowNums) saveRows[r].Sort();

        var sorted = nodes.OrderByDescending(n => n.Y).ToList(); // bottom-most first
        var clusters = new List<List<GeomPoint>>();
        foreach (var n in sorted)
        {
            var last = clusters.Count > 0 ? clusters[^1] : null;
            if (last is not null && Math.Abs(last[0].Y - n.Y) < RowGapPx) last.Add(n);
            else clusters.Add(new List<GeomPoint> { n });
        }
        if (clusters.Count != rowNums.Count)
        {
            softErr?.Invoke($"geom: {clusters.Count} clusters vs {rowNums.Count} rows");
            return;
        }
        for (var i = 0; i < clusters.Count; i++)
        {
            var cols = saveRows[rowNums[i]];
            var cluster = clusters[i].OrderBy(n => n.X).ToList();
            if (cluster.Count != cols.Count)
            {
                softErr?.Invoke($"geom: row {rowNums[i]} {cluster.Count} vs {cols.Count}");
                continue;
            }
            for (var c = 0; c < cluster.Count; c++)
                cluster[c].Coord = $"{cols[c]},{rowNums[i]}";
        }
    }
}
