using RouteTheSpire2.Core.Geometry;
using RouteTheSpire2.Core.Reader;
using RouteTheSpire2.Core.Routing;
using RouteTheSpire2.Core.Runs;

namespace RouteTheSpire2.Core.Engine;

/// <summary>One on-path map point: its stable native Control pointer + save-graph metadata.</summary>
public sealed record MapPointRef(ulong NativePtr, string Coord, string Type, double Width, double Height);

/// <summary>
/// Cached result of a full map discovery. Native Control pointers are stable while on the
/// map (unlike managed heap addresses), so positions can be re-read cheaply each tick.
/// </summary>
public sealed class MapPointCache
{
    public required ulong MapScreenNative { get; init; }
    public required IReadOnlyList<MapPointRef> OnPath { get; init; }
    public DateTime At { get; init; } = DateTime.UtcNow;
}

/// <summary>
/// Clean-room map-point discovery, verified live (61/61 positions reproduce the save-graph
/// rows). Two phases matching the original engine's rediscover-vs-fast-tick split:
///   Discover  — take the map screen's point wrappers, sum each one's Control
///               position up the parent chain (calibrated offsets), let the RUN SOURCE name
///               each point, keep the on-path ones. Run every ~500 ms.
///   ReadPositions — cheap per-tick raw re-read of the cached on-path Control positions.
/// Uses only Control position/size + Node.parent offsets (no native tree walk / visible).
/// </summary>
public static class MapDiscovery
{
    /// <summary>
    /// Full pass: collect the on-screen points, sum positions, let <paramref name="source"/> name each point,
    /// keep the on-path ones.
    ///
    /// Naming is delegated because it is the one source-specific step: a save-backed run can
    /// only match screen to file by geometry, while a heap-backed run already holds the very
    /// objects the screen was built from. Discovery itself is source-agnostic.
    /// </summary>
    public static MapPointCache Discover(IGameReader reader, Bind bind, IRunSource source,
        RunObservation observation, RunGraph graph, ulong mapScreenNative)
    {
        var off = bind.OffsetsForCurrentVersion();
        if (off is null || !off.IsCalibrated || mapScreenNative == 0)
            return new MapPointCache { MapScreenNative = mapScreenNative, OnPath = Array.Empty<MapPointRef>() };

        int posX = off.Control.PositionX!.Value, sizeX = off.Control.SizeX!.Value, parent = off.Node.Parent!.Value;
        var nativePtrField = bind.Fields.GetValueOrDefault("nativePtr", "NativePtr");

        reader.Flush(); // fresh view of the managed heap

        var discovered = new List<DiscoveredMapPoint>();
        foreach (var p in MapScreenPoints.Read(reader, bind))
        {
            var np = p.GetPointer(nativePtrField);
            if (np == 0) continue;
            var (x, y) = SumToRoot(reader, np, mapScreenNative, posX, parent);
            var (w, h) = ReadVec2(reader, np + (ulong)sizeX);
            discovered.Add(new DiscoveredMapPoint(p, np, new GeomPoint { X = x, Y = y, Width = w, Height = h }));
        }
        if (discovered.Count == 0)
            return new MapPointCache { MapScreenNative = mapScreenNative, OnPath = Array.Empty<MapPointRef>() };

        source.AssignKeys(discovered, observation);

        // node key -> (nativePtr, size)
        var byCoord = new Dictionary<string, (ulong Ptr, double W, double H)>();
        foreach (var d in discovered)
            if (d.Geom.Coord is { } c) byCoord[c] = (d.NativePtr, d.Geom.Width, d.Geom.Height);

        var onPath = new List<MapPointRef>();
        foreach (var coord in graph.PathOrder)
            if (byCoord.TryGetValue(coord, out var e))
            {
                var type = graph.Points.TryGetValue(coord, out var mn) ? mn.Type : "";
                onPath.Add(new MapPointRef(e.Ptr, coord, type, e.W, e.H));
            }

        return new MapPointCache { MapScreenNative = mapScreenNative, OnPath = onPath };
    }

    /// <summary>Cheap per-tick re-read of the cached on-path positions (no heap scan).</summary>
    public static (IReadOnlyList<SnapshotPoint> Nodes, IReadOnlyList<SnapshotPathPoint> Path)
        ReadPositions(IGameReader reader, Bind bind, MapPointCache cache)
    {
        var off = bind.OffsetsForCurrentVersion();
        if (off is null || !off.IsCalibrated || cache.OnPath.Count == 0)
            return (Array.Empty<SnapshotPoint>(), Array.Empty<SnapshotPathPoint>());

        int posX = off.Control.PositionX!.Value, parent = off.Node.Parent!.Value;
        var nodes = new List<SnapshotPoint>(cache.OnPath.Count);
        var path = new List<SnapshotPathPoint>(cache.OnPath.Count);
        foreach (var r in cache.OnPath)
        {
            var (x, y) = SumToRoot(reader, r.NativePtr, cache.MapScreenNative, posX, parent);
            nodes.Add(new SnapshotPoint(x, y, r.Width, r.Height, r.Type, true, r.Coord));
            path.Add(new SnapshotPathPoint(x + r.Width / 2, y + r.Height / 2));
        }
        return (nodes, path);
    }

    // Screen position = sum of each Control's LOCAL position up the parent chain, stopping at
    // the MapScreen node (never the stale cached global transform). Port of sumToRoot.
    private static (double X, double Y) SumToRoot(IGameReader reader, ulong node, ulong root, int posOffset, int parentOffset)
    {
        double x = 0, y = 0;
        ulong cur = node;
        var seen = new HashSet<ulong>();
        for (var depth = 0; cur != 0 && cur != root && depth < 32 && seen.Add(cur); depth++)
        {
            var (lx, ly) = ReadVec2(reader, cur + (ulong)posOffset);
            x += lx; y += ly;
            cur = ReadPtr(reader, cur + (ulong)parentOffset);
        }
        return (x, y);
    }

    private static (float X, float Y) ReadVec2(IGameReader reader, ulong addr)
    {
        Span<byte> b = stackalloc byte[8];
        if (!reader.TryReadMemory(addr, b)) return (0, 0);
        return (BitConverter.ToSingle(b[..4]), BitConverter.ToSingle(b.Slice(4, 4)));
    }

    private static ulong ReadPtr(IGameReader reader, ulong addr)
    {
        Span<byte> b = stackalloc byte[8];
        return reader.TryReadMemory(addr, b) ? BitConverter.ToUInt64(b) : 0;
    }
}
