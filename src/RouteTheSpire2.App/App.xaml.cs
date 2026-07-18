using System.IO;
using System.Windows;
using System.Windows.Threading;
using RouteTheSpire2.Core.Engine;
using RouteTheSpire2.Core.Reader;

namespace RouteTheSpire2.App;

/// <summary>
/// Application bootstrap — the single-process replacement for launch.vbs + render.ps1 +
/// overlay.mjs. Owns the tray icon, the transparent overlay window, and the poll loop
/// that drives the in-process <see cref="GameEngine"/>. Single-instance via a named mutex.
/// </summary>
public partial class App : Application
{
    private Mutex? _mutex;
    private TrayIcon? _tray;
    private OverlayWindow? _overlay;
    private GameEngine? _engine;
    private DispatcherTimer? _timer;
    private OverlaySettings _settings = new();
    private int _reconnectTick;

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

        _overlay = new OverlayWindow();

        _tray = new TrayIcon(_settings.Enabled);
        _tray.SettingsRequested += ShowSettings;
        _tray.EnabledToggled += en => { _settings.Enabled = en; _settings.Save(); };
        _tray.DumpRequested += () => Log("DUMP requested (scene-tree dump lands with Stage-1 reader)");
        _tray.ExitRequested += () => Dispatcher.Invoke(Shutdown);

        _timer = new DispatcherTimer(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(16) };
        _timer.Tick += Tick;
        _timer.Start();
    }

    private void Tick(object? sender, EventArgs e)
    {
        if (_engine is null || _overlay is null) return;
        try
        {
            var snap = _engine.Poll();
            _overlay.Apply(snap, _settings);
            if (_timer is not null) _timer.Interval = TimeSpan.FromMilliseconds(Math.Max(4, snap.PollMs));

            // Periodically (re)attach to the game process if not connected.
            if (++_reconnectTick >= 60) { _reconnectTick = 0; _engine.TryConnect(); }
        }
        catch (Exception ex)
        {
            Log("tick: " + ex.Message);
        }
    }

    private void ShowSettings()
    {
        Dispatcher.Invoke(() =>
        {
            var win = new SettingsWindow(_settings);
            win.Saved += () => { _settings.Save(); _tray?.SetEnabled(_settings.Enabled); };
            win.Show();
            win.Activate();
        });
    }

    private static void Log(string msg)
    {
        try { File.AppendAllText(AppPaths.EngineLog, $"{DateTime.Now:HH:mm:ss} {msg}{Environment.NewLine}"); }
        catch { /* ignore */ }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        NativeInterop.timeEndPeriod(1);
        _timer?.Stop();
        _engine?.Dispose();
        _tray?.Dispose();
        _mutex?.Dispose();
        base.OnExit(e);
    }
}
