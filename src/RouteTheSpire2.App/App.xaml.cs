using System.IO;
using System.Windows;
using RouteTheSpire2.Core.Engine;
using RouteTheSpire2.Core.Reader;

namespace RouteTheSpire2.App;

/// <summary>
/// Application bootstrap — the single-process replacement for launch.vbs + render.ps1 +
/// overlay.mjs. Owns the tray icon, the transparent overlay window + floating PATH button,
/// and a background poll loop driving the in-process <see cref="GameEngine"/> (kept off the
/// UI thread so the 500 ms heap rediscovery never stutters the overlay). Single-instance.
/// </summary>
public partial class App : Application
{
    private Mutex? _mutex;
    private TrayIcon? _tray;
    private OverlayWindow? _overlay;
    private PathButton? _pathButton;
    private SettingsWindow? _settingsWindow;
    private AboutWindow? _aboutWindow;
    private GameEngine? _engine;
    private OverlaySettings _settings = new();

    private Thread? _renderThread;
    private Thread? _stateThread;
    private volatile bool _running;
    private volatile bool _framePending;
    private volatile Snapshot _latest = Snapshot.Empty;
    private int _hideCount;   // focus-gate debounce (hide only after N consecutive hidden frames)
    private int _frame;
    private string? _lastFrameState;  // heartbeat de-dupe: only log FRAME when something changes
    private int _frameRepeats;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        _mutex = new Mutex(true, "RouteTheSpire2", out var isNew);
        if (!isNew) { Shutdown(); return; }

        ShutdownMode = ShutdownMode.OnExplicitShutdown;
        NativeInterop.timeBeginPeriod(1); // 1ms sleep resolution (else ~64fps cap)

        _settings = OverlaySettings.Load();

        var bind = Bind.Load();
        var reader = new GameReader(bind);
        _engine = new GameEngine(bind, reader, AppPaths.SaveRoot, AppPaths.WeightsFile,
            AppPaths.ResolveGameSettings(), Log);
        _engine.TryConnect();

        // Create both windows once (applies the ex-styles), then keep them hidden until shown.
        _overlay = new OverlayWindow();
        _overlay.Show();
        _overlay.SetShown(false);

        _pathButton = new PathButton();
        _pathButton.Clicked += ShowSettings;
        _pathButton.Show();
        _pathButton.SetShown(false);

        _tray = new TrayIcon(_settings.Enabled);
        _tray.SettingsRequested += ShowSettings;
        _tray.EnabledToggled += en => { _settings.Enabled = en; _settings.Save(); };
        _tray.DumpRequested += () => Log("DUMP requested — run tools/RouteTheSpire2.Diag for the scene dump");
        _tray.AboutRequested += ShowAbout;
        _tray.ExitRequested += () => Dispatcher.Invoke(Shutdown);

        _running = true;
        _renderThread = new Thread(RenderLoop) { IsBackground = true, Name = "render" };
        _stateThread = new Thread(StateLoop) { IsBackground = true, Name = "state" };
        _renderThread.Start();
        _stateThread.Start();

        _ = CheckForUpdateAsync();
    }

    // Runs once per launch (throttled internally to every 12h) after a short delay so
    // it never competes with the overlay's first frames. Silent no-op on any failure.
    private async Task CheckForUpdateAsync()
    {
        await Task.Delay(TimeSpan.FromSeconds(15));
        await Updater.CheckAndApplyAsync(Log, (title, text) => Dispatcher.Invoke(() => _tray?.ShowBalloonTip(title, text)));
    }

    // FAST loop: cheap position re-read, then hand the newest frame to the UI (coalesced, async
    // — never blocks on rendering). No ClrMD here, so scrolling stays smooth.
    private void RenderLoop()
    {
        while (_running)
        {
            try { _latest = _engine!.ReadFrame(); }
            catch (Exception ex) { Log("read: " + ex.Message); _latest = Snapshot.Empty; }

            if (!_framePending)
            {
                _framePending = true;
                try { Dispatcher.BeginInvoke(RenderPending); }
                catch { break; } // shutting down
            }
            Thread.Sleep(Math.Max(6, _latest.PollMs));
        }
    }

    private void RenderPending()
    {
        _framePending = false;
        ApplyFrame(_latest);
    }

    // SLOW loop: all ClrMD work (managed nav + heap rediscovery) + reconnect. Isolated from the
    // render loop so a 500ms rediscovery can never stutter the overlay.
    private void StateLoop()
    {
        var reconnect = 0;
        while (_running)
        {
            try { _engine!.Tick(); }
            catch (Exception ex) { Log("state: " + ex.Message); }
            if (++reconnect >= 25) { reconnect = 0; try { _engine!.TryConnect(); } catch { } }
            Thread.Sleep(70);
        }
    }

    // UI thread: apply one frame to the overlay + PATH button, with focus gating + debounce.
    private void ApplyFrame(Snapshot snap)
    {
        if (_overlay is null || _pathButton is null) return;
        _frame++;

        var dlgFocused = _settingsWindow is { IsVisible: true, IsActive: true };
        var showNow = _settings.Enabled && snap.MapOpen && (snap.Focused || dlgFocused);
        _hideCount = showNow ? 0 : _hideCount + 1;
        var show = showNow || _hideCount < 5; // debounce: keep visible a few frames to avoid flicker

        // Heartbeat so the log explains what the overlay is doing in the user's session. Logged
        // on STATE CHANGE plus a slow keepalive — an unconditional every-30-frames line wrote
        // ~2 lines/second, which buries the transitions that actually explain a failure.
        if (_frame % 30 == 0)
        {
            var state = $"show={show} mapOpen={snap.MapOpen} focused={snap.Focused} enabled={_settings.Enabled} " +
                        $"nodes={snap.MapNodes.Count} clipTop={snap.ClipTop:0} zoom={snap.Zoom:0.##} " +
                        $"win={snap.X:0},{snap.Y:0} {snap.W:0}x{snap.H:0}";
            if (state != _lastFrameState || ++_frameRepeats >= 60) // keepalive ~every 30s
            {
                Log($"FRAME {state}");
                _lastFrameState = state;
                _frameRepeats = 0;
            }
        }

        if (show)
        {
            _overlay.Render(snap, _settings);
            _overlay.SetShown(true);
            // Survive the game re-asserting topmost — but not while our settings window is open,
            // or we'd push the overlay above it.
            if (_frame % 15 == 0 && _settingsWindow is not { IsVisible: true }) _overlay.ReassertTopmost();

            // PATH button at the right edge, unless our own settings dialog is focused.
            if (!dlgFocused && snap.MapOpen && snap.Focused)
            {
                _pathButton.Place(snap.X + snap.W, snap.Y + snap.H / 2, _overlay.DipScale());
                _pathButton.SetShown(true);
            }
            else
            {
                _pathButton.SetShown(false);
            }
        }
        else
        {
            _overlay.SetShown(false);
            _pathButton.SetShown(false);
        }
    }

    private void ShowSettings()
    {
        Dispatcher.Invoke(() =>
        {
            if (_settingsWindow is { IsVisible: true })
            {
                _settingsWindow.Activate();
                return;
            }
            _settingsWindow = new SettingsWindow(_settings);
            _settingsWindow.Saved += () => { _settings.Save(); _tray?.SetEnabled(_settings.Enabled); };
            _settingsWindow.Closed += (_, _) => _settingsWindow = null;
            _settingsWindow.Show();
            _settingsWindow.Activate();
        });
    }

    private void ShowAbout()
    {
        Dispatcher.Invoke(() =>
        {
            if (_aboutWindow is { IsVisible: true })
            {
                _aboutWindow.Activate();
                return;
            }
            _aboutWindow = new AboutWindow(Log);
            _aboutWindow.Closed += (_, _) => _aboutWindow = null;
            _aboutWindow.Show();
            _aboutWindow.Activate();
        });
    }

    private const long MaxLogBytes = 8 * 1024 * 1024; // roll at 8 MB; one previous file is kept
    private static int _logWrites;

    private static void Log(string msg)
    {
        try
        {
            // Roll before the log grows too big to open. Checked every ~256 writes rather than
            // every line, so the size stat never sits on the render path.
            if (++_logWrites % 256 == 0) RollLogIfOversized();
            File.AppendAllText(AppPaths.EngineLog, $"{DateTime.Now:HH:mm:ss} {msg}{Environment.NewLine}");
        }
        catch { /* ignore */ }
    }

    private static void RollLogIfOversized()
    {
        try
        {
            var log = new FileInfo(AppPaths.EngineLog);
            if (!log.Exists || log.Length < MaxLogBytes) return;
            var previous = Path.Combine(AppPaths.LogDir, "engine.1.log");
            File.Delete(previous);            // no-op when absent
            File.Move(AppPaths.EngineLog, previous);
        }
        catch { /* ignore — logging must never break the overlay */ }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _running = false;
        _renderThread?.Join(500);
        _stateThread?.Join(500);
        NativeInterop.timeEndPeriod(1);
        _engine?.Dispose();
        _tray?.Dispose();
        _mutex?.Dispose();
        base.OnExit(e);
    }
}
