using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;

namespace RouteTheSpire2.App;

/// <summary>
/// The floating "PATH" settings button — port of the render.ps1 pill button. Sits at the
/// right edge of the game while the map is open and the game is focused; clicking it opens
/// Settings. Topmost and never-activated (so it doesn't steal focus from the game), but —
/// unlike the overlay — NOT click-through, so it receives the click.
/// </summary>
public sealed class PathButton : Window
{
    public event Action? Clicked;

    public PathButton()
    {
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ShowInTaskbar = false;
        Topmost = true;
        ResizeMode = ResizeMode.NoResize;
        ShowActivated = false;
        Width = 34;
        Height = 92;
        Left = -200;
        Top = -200;

        var border = new Border
        {
            Background = new SolidColorBrush(Color.FromArgb(235, 30, 30, 40)),
            CornerRadius = new CornerRadius(7, 0, 0, 7),
            Cursor = Cursors.Hand,
            Child = new TextBlock
            {
                Text = "P\nA\nT\nH",
                Foreground = new SolidColorBrush(Color.FromRgb(255, 200, 40)),
                FontFamily = new FontFamily("Consolas"),
                FontSize = 13,
                FontWeight = FontWeights.Bold,
                TextAlignment = TextAlignment.Center,
                LineHeight = 15,
                LineStackingStrategy = LineStackingStrategy.BlockLineHeight,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            },
        };
        border.MouseLeftButtonUp += (_, _) => Clicked?.Invoke();
        Content = border;
    }

    private nint _hwnd;
    private bool _shown;

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        _hwnd = new WindowInteropHelper(this).Handle;
        var ex = NativeInterop.GetWindowLong(_hwnd, NativeInterop.GWL_EXSTYLE);
        // NOACTIVATE + TOOLWINDOW (never steals focus, no taskbar) but NOT TRANSPARENT (clickable).
        NativeInterop.SetWindowLong(_hwnd, NativeInterop.GWL_EXSTYLE,
            ex | NativeInterop.WS_EX_NOACTIVATE | NativeInterop.WS_EX_TOOLWINDOW);
        NativeInterop.ShowWindow(_hwnd, NativeInterop.SW_HIDE);
    }

    /// <summary>Position at the right edge of the game content rect (device px → DIP), vertically centered.</summary>
    public void Place(double deviceRightX, double deviceCenterY, double dipScale)
    {
        Left = deviceRightX / dipScale - Width - 2;
        Top = deviceCenterY / dipScale - Height / 2;
    }

    public void SetShown(bool shown)
    {
        var vis = shown ? Visibility.Visible : Visibility.Hidden;
        if (Visibility != vis) Visibility = vis;
        if (shown && _hwnd != 0)
            NativeInterop.SetWindowPos(_hwnd, NativeInterop.HWND_TOPMOST, 0, 0, 0, 0,
                NativeInterop.SWP_NOMOVE | NativeInterop.SWP_NOSIZE | NativeInterop.SWP_NOACTIVATE);
        _shown = shown;
    }
}
