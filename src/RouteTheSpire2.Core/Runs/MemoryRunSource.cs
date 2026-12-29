using RouteTheSpire2.Core.Reader;
using RouteTheSpire2.Core.Routing;

namespace RouteTheSpire2.Core.Runs;

/// <summary>
/// Observes the run from the live game heap instead of a save file.
///
/// This is what lets the overlay route for a JOINED CO-OP CLIENT, which never writes a save
/// (<c>RunSaveManager.SaveRun</c> returns early unless singleplayer or host) yet holds the
/// full run in memory — clients simulate the run locally and <c>NMapScreen</c> renders from
/// the same <c>RunState</c> the host has.
///
/// The graph is read from the on-screen <c>N*MapPoint</c> wrappers (<see cref="MapScreenPoints"/>)
/// rather than by walking <c>ActMap.Grid</c>: each wrapper exposes the <c>MapPoint</c> model it was built from
/// (coord, type, children), so the nodes ARE the screen and the on-screen join is exact
/// rather than inferred from geometry.
///
/// Node keys are the same "col,row" strings the save produces, deliberately — that is what
/// makes this source a drop-in and what makes the two sources comparable field-for-field.
/// </summary>
public sealed class MemoryRunSource(IGameReader reader, Bind bind, Action<string>? log = null) : IRunSource
{
    /// <summary>The run cannot meaningfully change faster than this, so don't re-read it every tick.</summary>
    private static readonly TimeSpan MinScanInterval = TimeSpan.FromMilliseconds(500);

    private readonly Action<string> _log = log ?? (_ => { });
    private RunObservation? _observation;
    private DateTime _scannedAt = DateTime.MinValue;
    private string? _lastError;

    public string Name => "memory";

    public RunObservation? Observe(NetRole role)
    {
        if (!reader.IsConnected) return null;

        var now = DateTime.UtcNow;
        if (_observation is not null && now - _scannedAt < MinScanInterval) return _observation;
        _scannedAt = now;

        try
        {
            var fresh = Scan();
            // Hand back the SAME instance while nothing meaningful changed, so the engine
            // doesn't re-route (and re-log) on every scan.
            if (fresh is not null && _observation is not null && RunObservations.AreEquivalent(_observation, fresh))
                return _observation;
            _observation = fresh;
            _lastError = null;
        }
        catch (Exception e)
        {
            if (e.Message != _lastError) _log($"memory source: {e.Message}");
            _lastError = e.Message;
            // Keep the last good observation rather than blinking the overlay off on a
            // transient read failure mid-scan.
        }
        return _observation;
    }

    /// <summary>
    /// Exact join: every on-screen wrapper carries the very <c>MapPoint</c> the graph was built
    /// from, so it names itself — no geometry, no bijection, and no way to silently mis-assign
    /// a row. The coord is re-read rather than matched on the model's heap address, because the
    /// garbage collector can move the model between the observation and this call.
    /// </summary>
    public void AssignKeys(IReadOnlyList<DiscoveredMapPoint> points, RunObservation observation)
    {
        var modelField = F("mapPointModel");
        foreach (var p in points)
        {
            var model = p.Wrapper.GetObject(modelField);
            if (model is not null && ReadCoordKey(model) is { } key && observation.Points.ContainsKey(key))
                p.Geom.Coord = key;
        }
    }

    private RunObservation? Scan()
    {
        // ---- map graph, from the on-screen map-point wrappers -------------------------
        var modelField = F("mapPointModel");
        var childrenField = F("mapPointChildren");
        var typeField = F("mapPointType");

        var wrappers = MapScreenPoints.Read(reader, bind);
        if (wrappers.Count == 0) return null;

        var points = new Dictionary<string, MapNode>(wrappers.Count);
        foreach (var wrapper in wrappers)
        {
            // Every point on the current map has a readable coord, so a miss means the read raced
            // the game. Routing on the remainder would draw a wrong path; keep the last good one.
            var model = wrapper.GetObject(modelField);
            if (model is null || ReadCoordKey(model) is not { } key)
                throw new InvalidOperationException("a map point could not be read");

            var children = model.GetObjects(childrenField).Select(ReadCoordKey).OfType<string>().ToList();
            children.Sort(StringComparer.Ordinal); // stable across scans; HashSet order is not
            points[key] = new MapNode(TypeName(model.GetNumber(typeField)), children);
        }

        // On an act change the game clears the map and adds the new rooms back one at a time, so a
        // read can land partway. It draws a line to every child once it is done, so a child that is
        // not on the map means it is still filling.
        if (points.Values.Any(p => p.Children.Any(c => !points.ContainsKey(c))))
            throw new InvalidOperationException("the map is still loading");

        // Double Boss (Ascension 10+) puts a second boss above the act boss, as its child. The
        // save parser has never included it and there is no choice left to route by then, so it is
        // dropped to keep the two sources describing the same map.
        var bosses = points.Where(p => p.Value.Type == "boss").Select(p => p.Key).OrderBy(RowOf).ToList();
        foreach (var extra in bosses.Skip(1))
        {
            points.Remove(extra);
            points[bosses[0]] = points[bosses[0]] with
            {
                Children = points[bosses[0]].Children.Where(c => c != extra).ToList(),
            };
        }

        // ---- position + party, from the live run state --------------------------------
        var runState = MapScreenPoints.RunScene(reader, bind)?.GetObject(F("runState"));
        var currentKey = CurrentKey(runState, points);
        var party = ReadParty(runState);

        return new RunObservation { Points = points, CurrentKey = currentKey, Party = party };
    }

    // Last visited coord — the same rule the save uses (visited_map_coords.last).
    private string? CurrentKey(IDotNetObject? runState, Dictionary<string, MapNode> points)
    {
        var visited = runState?.GetObjects(F("visitedMapCoords"));
        if (visited is { Count: > 0 } && ReadColRow(visited[^1]) is { } last) return last;

        // Not yet moved this act: the save falls back to the map's starting point, which is the
        // only node no other node leads to.
        var referenced = points.SelectMany(p => p.Value.Children).ToHashSet();
        var starts = points.Keys.Where(k => !referenced.Contains(k)).ToList();
        return starts.Count == 1 ? starts[0] : null;
    }

    private IReadOnlyList<PartyMember> ReadParty(IDotNetObject? runState)
    {
        var party = new List<PartyMember>();
        if (runState is null) return party;
        foreach (var player in runState.GetObjects(F("runPlayers")))
        {
            var gold = player.GetNumber(F("playerGold")) ?? 0;
            var creature = player.GetObject(F("playerCreature"));
            var maxHp = creature?.GetNumber(F("creatureMaxHp")) ?? 0;
            var curHp = creature?.GetNumber(F("creatureCurrentHp")) ?? maxHp;
            party.Add(new PartyMember(maxHp > 0 ? 100 * curHp / maxHp : 100, gold));
        }
        return party;
    }

    // MapPoint.coord is an embedded MapCoord struct; the field/member names come from the
    // bind manifest's existing coord candidates so a rename stays a JSON edit.
    private string? ReadCoordKey(IDotNetObject model)
    {
        foreach (var candidate in CoordFieldCandidates())
        {
            var coord = model.GetObject(candidate);
            if (coord is null) continue;
            if (ReadColRow(coord) is { } key) return key;
        }
        return null;
    }

    private string? ReadColRow(IDotNetObject coord)
    {
        foreach (var pair in bind.ColRowPairs)
        {
            if (pair.Count < 2) continue;
            var col = coord.GetNumber(pair[0]);
            var row = coord.GetNumber(pair[1]);
            if (col is not null && row is not null) return $"{(long)col.Value},{(long)row.Value}";
        }
        return null;
    }

    private static int RowOf(string key) => int.Parse(key.AsSpan(key.IndexOf(',') + 1));

    private IEnumerable<string> CoordFieldCandidates()
    {
        yield return F("mapPointCoord");
        foreach (var c in bind.CoordCandidates) yield return c;
    }

    /// <summary>
    /// <c>MapPointType</c> ordinal → the snake_case name the weights are keyed by (the same
    /// spelling the save's <c>SnakeCaseJsonStringEnumConverter</c> writes).
    /// </summary>
    private string TypeName(double? ordinal)
    {
        if (ordinal is null) return "";
        var i = (int)ordinal.Value;
        var names = bind.MapPointTypeNames;
        return i >= 0 && i < names.Count ? names[i] : "";
    }

    private string F(string key) => bind.Fields.TryGetValue(key, out var v) ? v : key;
}
