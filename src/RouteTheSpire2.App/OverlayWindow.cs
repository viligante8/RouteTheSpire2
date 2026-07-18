using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using RouteTheSpire2.Core.Engine;

namespace RouteTheSpire2.App;

/// <summary>
/// The transparent, click-through, never-focused overlay window. Port of the WinForms
/// layered form in render.ps1, done the modern WPF way: per-pixel alpha via
/// <c>AllowsTransparency</c>, and WS_EX_TRANSPARENT | WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW
/// applied at <c>SourceInitialized</c> so clicks pass through and it never steals focus.
/// Positioned/sized to the game's content rect each frame; drawing is delegated to
/// <see cref="OverlayRenderer"/>.
/// </summary>
public sealed class OverlayWindow : Window
{
    private readonly OverlayRenderer _renderer = new();

    public OverlayWindow()
    {
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ShowInTaskbar = false;
        Topmost = true;
        ResizeMode = ResizeMode.NoResize;
        ShowActivated = false;
        Title = "RouteTheSpire2";
        Content = _renderer;
        Width = 1;
        Height = 1;
        Left = 0;
        Top = 0;
    }

    private nint _hwnd;
    private bool _shown;

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        _hwnd = new WindowInteropHelper(this).Handle;
        var ex = NativeInterop.GetWindowLong(_hwnd, NativeInterop.GWL_EXSTYLE);
        NativeInterop.SetWindowLong(_hwnd, NativeInterop.GWL_EXSTYLE,
            ex | NativeInterop.WS_EX_TRANSPARENT | NativeInterop.WS_EX_NOACTIVATE | NativeInterop.WS_EX_TOOLWINDOW);
        NativeInterop.ShowWindow(_hwnd, NativeInterop.SW_HIDE); // start hidden; toggled via ShowWindow (never activates)
    }

    /// <summary>Reposition to the game content rect (only when it changed) and redraw.</summary>
    public void Render(Snapshot s, OverlaySettings settings)
    {
        var scale = DipScale();
        var l = s.X / scale;
        var t = s.Y / scale;
        var w = Math.Max(1, s.W / scale);
        var h = Math.Max(1, s.H / scale);
        // Avoid a WPF layout pass every frame while scrolling — the window rect is unchanged.
        if (Math.Abs(Left - l) > 0.5) Left = l;
        if (Math.Abs(Top - t) > 0.5) Top = t;
        if (Math.Abs(Width - w) > 0.5) Width = w;
        if (Math.Abs(Height - h) > 0.5) Height = h;
        var op = settings.Opacity / 100.0;
        if (Math.Abs(Opacity - op) > 0.001) Opacity = op;
        _renderer.Update(s, settings);
    }

    /// <summary>Show/hide (WS_EX_NOACTIVATE means showing never steals focus); re-assert topmost when shown.</summary>
    public void SetShown(bool shown)
    {
        var vis = shown ? Visibility.Visible : Visibility.Hidden;
        if (Visibility != vis) Visibility = vis;
        if (shown) ReassertTopmost();
        _shown = shown;
    }

    /// <summary>Push back to the top of the z-order (survives the game relaunching over us).</summary>
    public void ReassertTopmost()
    {
        if (_hwnd == 0) return;
        NativeInterop.SetWindowPos(_hwnd, NativeInterop.HWND_TOPMOST, 0, 0, 0, 0,
            NativeInterop.SWP_NOMOVE | NativeInterop.SWP_NOSIZE | NativeInterop.SWP_NOACTIVATE);
    }

    public double DipScale()
    {
        var src = PresentationSource.FromVisual(this);
        return src?.CompositionTarget?.TransformToDevice.M11 ?? 1.0;
    }
}
