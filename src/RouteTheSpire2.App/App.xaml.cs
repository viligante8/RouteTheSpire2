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
    private GameEngine? _engine;
    private OverlaySettings _settings = new();

    private Thread? _pollThread;
    private volatile bool _running;
    private int _hideCount;   // focus-gate debounce (hide only after N consecutive hidden frames)
    private int _frame;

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
        _tray.ExitRequested += () => Dispatcher.Invoke(Shutdown);

        _running = true;
        _pollThread = new Thread(PollLoop) { IsBackground = true, Name = "poll" };
        _pollThread.Start();
    }

    // Background thread: poll the engine, marshal each snapshot to the UI thread to render.
    private void PollLoop()
    {
        var reconnect = 0;
        while (_running)
        {
            Snapshot snap;
            try { snap = _engine!.Poll(); }
            catch (Exception ex) { Log("poll: " + ex.Message); snap = Snapshot.Empty; }

            try { Dispatcher.Invoke(() => ApplyFrame(snap)); }
            catch (System.Threading.Tasks.TaskCanceledException) { break; } // shutting down

            // Re-attach roughly every 2s (handles the game starting/restarting). Reader access
            // stays on THIS thread only.
            if (++reconnect >= 20) { reconnect = 0; try { _engine!.TryConnect(); } catch { } }

            Thread.Sleep(Math.Max(8, snap.PollMs));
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

        // Heartbeat (~1s) so the log explains what the overlay is doing in the user's session.
        if (_frame % 30 == 0)
            Log($"FRAME show={show} mapOpen={snap.MapOpen} focused={snap.Focused} enabled={_settings.Enabled} " +
                $"nodes={snap.MapNodes.Count} clipTop={snap.ClipTop:0} zoom={snap.Zoom:0.##} win={snap.X:0},{snap.Y:0} {snap.W:0}x{snap.H:0}");

        if (show)
        {
            _overlay.Render(snap, _settings);
            _overlay.SetShown(true);
            if (_frame % 15 == 0) _overlay.ReassertTopmost(); // survive the game re-asserting topmost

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

    private static void Log(string msg)
    {
        try { File.AppendAllText(AppPaths.EngineLog, $"{DateTime.Now:HH:mm:ss} {msg}{Environment.NewLine}"); }
        catch { /* ignore */ }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _running = false;
        _pollThread?.Join(500);
        NativeInterop.timeEndPeriod(1);
        _engine?.Dispose();
        _tray?.Dispose();
        _mutex?.Dispose();
        base.OnExit(e);
    }
}
