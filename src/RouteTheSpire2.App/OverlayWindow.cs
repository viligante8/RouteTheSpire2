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

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        var hwnd = new WindowInteropHelper(this).Handle;
        var ex = NativeInterop.GetWindowLong(hwnd, NativeInterop.GWL_EXSTYLE);
        NativeInterop.SetWindowLong(hwnd, NativeInterop.GWL_EXSTYLE,
            ex | NativeInterop.WS_EX_TRANSPARENT | NativeInterop.WS_EX_NOACTIVATE | NativeInterop.WS_EX_TOOLWINDOW);
    }

    /// <summary>Push a new frame: reposition to the game content rect and redraw.</summary>
    public void Apply(Snapshot s, OverlaySettings settings)
    {
        var show = settings.Enabled && s.MapOpen && s.Focused;
        if (!show)
        {
            if (IsVisible) Hide();
            return;
        }

        // Snapshot rect is in device pixels (Win32); convert to WPF DIPs.
        var scale = DipScale();
        Left = s.X / scale;
        Top = s.Y / scale;
        Width = Math.Max(1, s.W / scale);
        Height = Math.Max(1, s.H / scale);
        Opacity = settings.Opacity / 100.0;

        _renderer.Update(s, settings);
        if (!IsVisible) Show();
    }

    private double DipScale()
    {
        var src = PresentationSource.FromVisual(this);
        return src?.CompositionTarget?.TransformToDevice.M11 ?? 1.0;
    }
}
