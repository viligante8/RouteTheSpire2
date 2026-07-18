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

    /// <summary>Try to attach the reader to the running game process, if any.</summary>
    public bool TryConnect()
    {
        var proc = Process.GetProcessesByName("SlayTheSpire2").FirstOrDefault();
        if (proc is null) return false;
        var ok = _reader.Connect(proc.Id);
        if (ok) _log($"READER: connected to pid {proc.Id} (managed={_reader.IsConnected})");
        return ok;
    }

    /// <summary>Compute one overlay snapshot.</summary>
    public Snapshot Poll()
    {
        RefreshPollInterval();
        var graph = LoadGraph();

        var win = SafeWindowInfo();
        if (!win.Exists) return Snapshot.Empty with { PollMs = _pollMs };

        var wr = win.Rect;
        // Content resolution / zoom. Settings (fullscreen/aspect) come from the reader when
        // connected; otherwise assume the window is the content area (zoom ≈ 1).
        var (setting, isFullscreen) = ReadDisplaySettings();
        var contentRes = ScreenGeometry.ContentRes(setting, isFullscreen, wr);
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
            MapOpen = false,
        };

        // Memory-dependent map discovery — degrades to save-only snapshot until Stage 1.
        try
        {
            if (_reader.IsConnected && graph is not null)
            {
                // Populated once the native Godot offsets are calibrated (Stage 1).
                // MapDiscovery.Build(_reader, _bind, graph, adj, zoom) → nodes/path/clip.
            }
        }
        catch (ReaderNotCalibratedException) { /* expected pre-Stage-1; save-only snapshot */ }
        catch (Exception e) { _log($"discover: {e.Message}"); }

        return baseSnap;
    }

    private WindowInfo SafeWindowInfo()
    {
        try { return _reader.GetWindowInfo(_bind.Window.Class, _bind.Window.Title); }
        catch { return default; }
    }

    private (int Setting, bool Fullscreen) ReadDisplaySettings()
    {
        // 0 => auto aspect (works without the reader). Refined via SettingsSave when connected.
        return (0, true);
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
