using System.Diagnostics;
using System.Text.Json;
using RouteTheSpire2.Core.Geometry;
using RouteTheSpire2.Core.Reader;
using RouteTheSpire2.Core.Routing;

namespace RouteTheSpire2.Core.Engine;

/// <summary>
/// The in-process engine: on each <see cref="Poll"/> it resolves the active run's
/// optimal path from the save file, locates/focuses the game window, and (once the
/// native Godot reader is calibrated) discovers on-screen map-point positions to build
/// a <see cref="Snapshot"/>. Single-process port of overlay.mjs's poll loop — no HTTP.
///
/// Memory-dependent discovery is wrapped so an uncalibrated/absent reader degrades to a
/// save-only snapshot (path known, nothing drawn) instead of failing. The save graph,
/// window/focus, and zoom math all work with no reader at all.
/// </summary>
public sealed class GameEngine : IDisposable
{
    private readonly Bind _bind;
    private readonly IGameReader _reader;
    private readonly SaveLocator _saveLocator;
    private readonly string _weightsPath;
    private readonly string? _gameSettingsPath;
    private readonly Action<string> _log;

    private int _pollMs = 16;
    private long _fpsMtime;
    private int _fpsLimit = 60; // FALLBACK_FPS

    // save-graph cache (mirrors loadGraph's mtime gating)
    private RunGraph? _graph;
    private DateTime _saveMtime;
    private DateTime _weightsMtime;
    private string? _savePath;

    // Three cadences so scroll tracks smoothly and show/hide stays responsive without heavy
    // ClrMD work on the hot path:
    //   every tick — raw-memory position re-reads (stable native pointers): smooth tracking.
    //   ~StateMs   — managed nav: map-open, covered-screen, HUD-clip, MapScreen native ptr.
    //   ~Rediscover— heap enumeration to refresh the map-point set.
    private const int RediscoverMs = 500;
    private const int StateMs = 100;
    private MapPointCache? _mapCache;
    private bool _mapOpen;
    private ulong _mapScreenNative;
    private double _clipTop;
    private int _aspectSetting;      // 0 = auto; else AspectRatioSetting enum (1=4:3 2=16:10 3=16:9 4=21:9)
    private bool _fullscreen = true;
    private DateTime _lastState = DateTime.MinValue;

    public GameEngine(Bind bind, IGameReader reader, string saveRoot, string weightsPath,
        string? gameSettingsPath = null, Action<string>? log = null)
    {
        _bind = bind;
        _reader = reader;
        _saveLocator = new SaveLocator(saveRoot);
        _weightsPath = weightsPath;
        _gameSettingsPath = gameSettingsPath;
        _log = log ?? (_ => { });
        _saveLocator.SaveFileChanged += f => _log($"SAVE FILE: {f ?? "(none — not in a run)"}");
    }

    /// <summary>Current desired poll interval (ms), following the game's fps_limit.</summary>
    public int PollMs => _pollMs;

    private int _connectedPid;

    /// <summary>Attach the reader to the running game. No-op if already attached to the same pid;
    /// re-attaches if the game restarted under a new pid.</summary>
    public bool TryConnect()
    {
        var proc = Process.GetProcessesByName("SlayTheSpire2").FirstOrDefault();
        if (proc is null) return _reader.IsConnected;
        if (_reader.IsConnected && proc.Id == _connectedPid) return true;
        var ok = _reader.Connect(proc.Id);
        if (ok)
        {
            _connectedPid = proc.Id;
            _mapCache = null; _mapOpen = false; _lastState = DateTime.MinValue;
            _log($"READER: connected to pid {proc.Id} (managed={_reader.IsConnected})");
        }
        return ok;
    }

    /// <summary>Compute one overlay snapshot.</summary>
    public Snapshot Poll()
    {
        RefreshPollInterval();
        var graph = LoadGraph();

        var win = SafeWindowInfo();
        if (!win.Exists) return Snapshot.Empty with { PollMs = _pollMs };

        // Managed state (map-open, covered-screen, HUD clip, display settings, MapScreen native
        // ptr) — refreshed at StateMs so show/hide stays responsive without ClrMD every tick.
        if (_reader.IsConnected && graph is not null
            && DateTime.UtcNow - _lastState > TimeSpan.FromMilliseconds(StateMs))
        {
            _lastState = DateTime.UtcNow;
            try { RefreshMapState(); }
            catch (Exception e) { _log($"state: {e.Message}"); _mapOpen = false; }
        }
        if (!_reader.IsConnected) _mapOpen = false;

        var wr = win.Rect;
        var contentRes = ScreenGeometry.ContentRes(_aspectSetting, _fullscreen, wr);
        var adj = ScreenGeometry.AdjustBlackBars(wr, contentRes);
        var zoom = adj.Width * contentRes.Height / contentRes.Width / 1080.0;

        var baseSnap = new Snapshot
        {
            X = adj.X, Y = adj.Y, W = adj.Width, H = adj.Height,
            Width = wr.Width, Height = wr.Height,
            Zoom = zoom <= 0 ? 1 : zoom,
            Focused = win.Active,
            PollMs = _pollMs,
            Profile = graph?.Profile ?? "normal",
            ClipTop = _clipTop,
            MapOpen = false,
        };

        // Map discovery. Heap enumeration throttled to Rediscover; positions re-read every tick
        // from the cached (stable) native pointers via raw memory — smooth scroll tracking.
        try
        {
            if (_mapOpen && _mapScreenNative != 0 && graph is not null)
            {
                if (_mapCache is null || _mapCache.MapScreenNative != _mapScreenNative
                    || DateTime.UtcNow - _mapCache.At > TimeSpan.FromMilliseconds(RediscoverMs))
                    _mapCache = MapDiscovery.Discover(_reader, _bind, graph, _mapScreenNative);

                if (_mapCache.OnPath.Count > 0)
                {
                    var (nodes, path) = MapDiscovery.ReadPositions(_reader, _bind, _mapCache);
                    return baseSnap with { MapOpen = true, MapNodes = nodes, MapPath = path };
                }
            }
        }
        catch (ReaderNotCalibratedException) { /* offsets not filled — save-only snapshot */ }
        catch (Exception e) { _log($"discover: {e.Message}"); }

        return baseSnap;
    }

    // Managed navigation (by name, patch-resilient): NGame.Instance → _currentScene (NRun) →
    // GlobalUi → { MapScreen.IsOpen + native ptr, covered-screen, TopBar HUD clip } and the
    // display settings for zoom. Runs at StateMs, not every tick.
    private void RefreshMapState()
    {
        _reader.Flush();
        var inst = _reader.GetClass(_bind.Classes.Game)?.GetObject(F("gameInstance"));
        var scene = inst?.GetObject(F("rootSceneContainer"))?.GetObject(F("currentScene"));
        if (scene is null || scene.ClassName != _bind.Classes.RunScene) { _mapOpen = false; _mapScreenNative = 0; return; }

        var gui = scene.GetObject(F("globalUi"));
        var mapScreen = gui?.GetObject(F("mapScreen"));
        if (gui is null || mapScreen is null) { _mapOpen = false; _mapScreenNative = 0; return; }

        var open = mapScreen.GetBool(F("mapIsOpen")) ?? false;
        _mapOpen = open && !IsCovered(gui); // hide when a capstone screen (deck etc.) or submenu covers the map
        _mapScreenNative = mapScreen.GetPointer(F("nativePtr"));
        _clipTop = ClipTopFromTopBar(gui);
        ReadDisplaySettings();
    }

    // Covered-screen: CapstoneContainer.CurrentCapstoneScreen != null, OR a submenu is stacked.
    private bool IsCovered(IDotNetObject gui)
    {
        var capstone = gui.GetObject(F("capstoneContainer"))?.GetObject(F("currentCapstone"));
        if (capstone is not null) return true;
        var size = gui.GetObject(F("submenuStack"))?.GetObject(F("submenuInner"))
                      ?.GetObject(F("submenuList"))?.GetNumber(F("listSize"));
        return size is > 0;
    }

    // HUD clip line = bottom edge of the TopBar control (position summed to root + its height).
    // The TopBar container spans the whole screen, so its own height isn't the bar height; we
    // clamp to a sane HUD range and never let a bogus value clip the whole overlay away.
    private const double MaxHudClip = 240; // logical px; a header bar is well under this
    private double ClipTopFromTopBar(IDotNetObject gui)
    {
        var off = _bind.OffsetsForCurrentVersion();
        if (off is null || !off.IsCalibrated) return 0;
        var ptr = gui.GetObject(F("topBar"))?.GetPointer(F("nativePtr")) ?? 0;
        if (ptr == 0) return 0;
        int posY = off.Control.PositionY!.Value, sizeY = off.Control.SizeY!.Value, parent = off.Node.Parent!.Value;
        double y = 0;
        ulong cur = ptr;
        var seen = new HashSet<ulong>();
        for (var d = 0; cur != 0 && d < 32 && seen.Add(cur); d++)
        {
            y += ReadF32(cur + (ulong)posY);
            cur = ReadPtr(cur + (ulong)parent);
        }
        var bottom = y + ReadF32(ptr + (ulong)sizeY);
        return bottom > 0 && bottom <= MaxHudClip ? bottom : 0; // ignore bogus (full-screen) values
    }

    // Read the game's display settings (SettingsSave) for accurate content-res/zoom; auto on failure.
    private void ReadDisplaySettings()
    {
        _aspectSetting = 0;
        _fullscreen = true;
        try
        {
            var s = _reader.GetClass(_bind.Classes.Settings);
            if (s is null) return;
            if (s.GetNumber(F("aspectRatio")) is { } a) _aspectSetting = (int)a;
            if (s.GetBool(F("fullscreen")) is { } f) _fullscreen = f;
        }
        catch { /* keep auto */ }
    }

    private float ReadF32(ulong addr)
    {
        Span<byte> b = stackalloc byte[4];
        return _reader.TryReadMemory(addr, b) ? BitConverter.ToSingle(b) : 0;
    }

    private ulong ReadPtr(ulong addr)
    {
        Span<byte> b = stackalloc byte[8];
        return _reader.TryReadMemory(addr, b) ? BitConverter.ToUInt64(b) : 0;
    }

    private string F(string key) => _bind.Fields.TryGetValue(key, out var v) ? v : key;

    private WindowInfo SafeWindowInfo()
    {
        try { return _reader.GetWindowInfo(_bind.Window.Class, _bind.Window.Title); }
        catch { return default; }
    }

    // Port of loadGraph's file/mtime gating around the pure SaveGraph.BuildGraph.
    private RunGraph? LoadGraph()
    {
        var saveFile = _saveLocator.Resolve();
        if (saveFile is null) { _graph = null; _savePath = null; return null; }

        DateTime saveMtime, weightsMtime;
        try { saveMtime = File.GetLastWriteTimeUtc(saveFile); } catch { return _graph; }
        try { weightsMtime = File.Exists(_weightsPath) ? File.GetLastWriteTimeUtc(_weightsPath) : default; }
        catch { weightsMtime = default; }

        if (_graph is not null && saveFile == _savePath && saveMtime == _saveMtime && weightsMtime == _weightsMtime)
            return _graph;

        _saveMtime = saveMtime; _weightsMtime = weightsMtime; _savePath = saveFile;
        var cfg = RoutingConfig.LoadFromJson(SafeRead(_weightsPath));
        var save = SafeRead(saveFile);
        _graph = save is null ? null : SaveGraph.BuildGraph(save, cfg);
        if (_graph is not null)
            _log($"GRAPH: {_graph.Points.Count} pts, cur={_graph.CurKey}, party={_graph.PartyCount}, " +
                 $"gold(min)={_graph.Gold}, hp(min)={_graph.MinHpPct:0}%, profile={_graph.Profile}, " +
                 $"path={string.Join(" > ", _graph.PathOrder)}");
        return _graph;
    }

    // Port of refreshPollInterval: follow the game's fps_limit from settings.save.
    private void RefreshPollInterval()
    {
        if (_gameSettingsPath is null || !File.Exists(_gameSettingsPath)) return;
        try
        {
            var mtime = File.GetLastWriteTimeUtc(_gameSettingsPath).Ticks;
            if (mtime == _fpsMtime) return;
            _fpsMtime = mtime;
            using var doc = JsonDocument.Parse(File.ReadAllText(_gameSettingsPath));
            if (doc.RootElement.TryGetProperty("fps_limit", out var f) && f.ValueKind == JsonValueKind.Number)
                _fpsLimit = Math.Clamp((int)f.GetDouble(), 30, 240);
            _pollMs = Math.Max(4, (int)Math.Round(1000.0 / _fpsLimit));
        }
        catch { /* keep previous */ }
    }

    private static string? SafeRead(string path)
    {
        try { return File.ReadAllText(path); } catch { return null; }
    }

    public void Dispose() => _reader.Dispose();
}
