using RouteTheSpire2.Core.Reader;

namespace RouteTheSpire2.Core.Runs;

/// <summary>
/// The <c>N*MapPoint</c> wrappers of the map that is on screen NOW.
///
/// Read from the map screen's own dictionary, which the game clears and refills whenever the
/// map changes. A heap scan is only the fallback for a renamed field: it walks every managed
/// object (hundreds of ms), and it also finds the previous act's wrappers, which stay on the
/// heap until they are garbage collected and would be merged into the current map.
/// </summary>
public static class MapScreenPoints
{
    public static IReadOnlyList<IDotNetObject> Read(IGameReader reader, Bind bind)
    {
        if (RunScene(reader, bind) is not { } scene) return Array.Empty<IDotNetObject>();

        var points = scene.GetObject(F(bind, "globalUi"))
                          ?.GetObject(F(bind, "mapScreen"))
                          ?.GetObjects(F(bind, "mapPointDictionary"));
        if (points is { Count: > 0 }) return points;

        // A freed Godot node zeroes its wrapper's native pointer, which tells leftovers apart.
        return reader.EnumerateManaged(bind.Classes.MapPointRegex)
            .Where(p => p.GetPointer(F(bind, "nativePtr")) != 0)
            .ToList();
    }

    /// <summary>NGame.Instance → RootSceneContainer._currentScene, or null when that is not a run.</summary>
    public static IDotNetObject? RunScene(IGameReader reader, Bind bind)
    {
        var scene = reader.GetClass(bind.Classes.Game)
                          ?.GetObject(F(bind, "gameInstance"))
                          ?.GetObject(F(bind, "rootSceneContainer"))
                          ?.GetObject(F(bind, "currentScene"));
        return scene?.ClassName == bind.Classes.RunScene ? scene : null;
    }

    private static string F(Bind bind, string key) => bind.Fields.TryGetValue(key, out var v) ? v : key;
}
