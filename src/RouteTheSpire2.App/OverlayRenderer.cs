using System.Globalization;
using System.Windows;
using System.Windows.Media;
using RouteTheSpire2.Core.Engine;

namespace RouteTheSpire2.App;

/// <summary>
/// Draws the optimal path (gold line + circles + room-type letters) from a
/// <see cref="Snapshot"/>. WPF <c>OnRender</c> port of the GDI+ drawing in render.ps1:
/// coordinates are game-content px × <see cref="Snapshot.Zoom"/>; circle radius and HUD
/// clipping match the original. Colours/line width/circle scale come from settings; a
/// "defensive" snapshot switches to the defensive colour (the "route is playing it safe"
/// signal). This element is per-pixel transparent where nothing is drawn.
/// </summary>
public sealed class OverlayRenderer : FrameworkElement
{
    private static readonly Dictionary<string, string> TypeChar = new()
    {
        ["monster"] = "M", ["elite"] = "E", ["rest_site"] = "R", ["shop"] = "S",
        ["treasure"] = "T", ["unknown"] = "?", ["boss"] = "B", ["ancient"] = "A",
    };

    private Snapshot _snapshot = Snapshot.Empty;
    private OverlaySettings _settings = new();

    public void Update(Snapshot snapshot, OverlaySettings settings)
    {
        _snapshot = snapshot;
        _settings = settings;
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        var s = _snapshot;
        if (!s.MapOpen || (s.MapNodes.Count == 0 && s.MapPath.Count == 0)) return;

        var z = s.Zoom <= 0 ? 1 : s.Zoom;
        var defensive = s.Profile == "defensive";
        var color = ParseColor(defensive ? _settings.DefensiveColor : _settings.PathColor);

        var linePen = new Pen(new SolidColorBrush(WithAlpha(color, 200)), _settings.LineWidth);
        var circlePen = new Pen(new SolidColorBrush(WithAlpha(color, 240)), _settings.LineWidth + 1);
        linePen.Freeze();
        circlePen.Freeze();

        // Snapshot positions are DEVICE pixels; WPF draws in DIPs. Draw everything in device-px
        // space by pre-scaling by 1/dpiScale, so the path aligns at any monitor DPI.
        var dpi = VisualTreeHelper.GetDpi(this);
        dc.PushTransform(new ScaleTransform(1.0 / dpi.DpiScaleX, 1.0 / dpi.DpiScaleY));
        var devW = ActualWidth * dpi.DpiScaleX;
        var devH = ActualHeight * dpi.DpiScaleY;

        // HUD clip: draw only below the HUD bar (clipTop is content px; scale by zoom).
        var clipTop = s.ClipTop * z;
        var pushedClip = clipTop > 0;
        if (pushedClip)
            dc.PushClip(new RectangleGeometry(new Rect(0, clipTop, devW, Math.Max(0, devH - clipTop))));

        // Path line.
        for (var i = 1; i < s.MapPath.Count; i++)
        {
            var a = s.MapPath[i - 1];
            var b = s.MapPath[i];
            dc.DrawLine(linePen, new Point(a.X * z, a.Y * z), new Point(b.X * z, b.Y * z));
        }

        // Circles + letters.
        var csc = _settings.CircleScale / 100.0;
        foreach (var n in s.MapNodes)
        {
            var cx = (n.X + n.Width / 2) * z;
            var cy = (n.Y + n.Height / 2) * z;
            var r = Math.Clamp(Math.Max(n.Width, n.Height) * z * 0.65 * csc, 12, 140);
            dc.DrawEllipse(null, circlePen, new Point(cx, cy), r, r);

            if (_settings.ShowLetters && TypeChar.TryGetValue(n.Type, out var ch))
            {
                var ft = new FormattedText(ch, CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                    new Typeface("Consolas"), 14, Brushes.White, VisualTreeHelper.GetDpi(this).PixelsPerDip);
                dc.DrawText(ft, new Point(cx + r * 0.72, cy - r - 8));
            }
        }

        if (pushedClip) dc.Pop();
        dc.Pop(); // scale transform
    }

    private static Color ParseColor(string hex)
    {
        try { return (Color)ColorConverter.ConvertFromString(hex); }
        catch { return Color.FromRgb(0xFF, 0xC8, 0x28); }
    }

    private static Color WithAlpha(Color c, byte a) => Color.FromArgb(a, c.R, c.G, c.B);
}
