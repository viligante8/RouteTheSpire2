namespace RouteTheSpire2.Core.Geometry;

/// <summary>A window/content rectangle (screen pixels).</summary>
public readonly record struct Rect(double X, double Y, double Width, double Height);

/// <summary>
/// Pure screen-geometry math — port of <c>getAspectRatio</c>/<c>getContentRes</c>/
/// <c>adjustBlackBars</c> in overlay.mjs. Converts the game window rect + settings
/// into the letterbox-corrected content rect used to compute the overlay zoom.
/// </summary>
public static class ScreenGeometry
{
    /// <summary>Port of <c>getAspectRatio(setting, win)</c>. setting: 1=4:3 2=16:10 3=16:9 4=21:9, else auto.</summary>
    public static double AspectRatio(int setting, Rect win)
    {
        var wa = win.Width / win.Height;
        return setting switch
        {
            1 => 4.0 / 3.0,
            2 => 16.0 / 10.0,
            3 => 16.0 / 9.0,
            4 => 21.0 / 9.0,
            _ => Math.Max(1680.0 / 1260.0, Math.Min(2580.0 / 1080.0, wa)),
        };
    }

    /// <summary>Port of <c>getContentRes</c>: the game's logical content resolution.</summary>
    public static Rect ContentRes(int setting, bool isFullscreen, Rect win)
    {
        var ar = AspectRatio(setting, win);
        var width = win.Width;
        var height = win.Height;
        if (win.Width / win.Height > ar) height = width / ar;
        else width = height * ar;
        return new Rect(0, 0, width, height);
    }

    /// <summary>Port of <c>adjustBlackBars</c>: shrink the window rect to the letterboxed content area.</summary>
    public static Rect AdjustBlackBars(Rect wr, Rect res)
    {
        var winAr = wr.Width / wr.Height;
        var contentAr = res.Width / res.Height;
        var c = wr;
        if (winAr < contentAr)
        {
            var h = Math.Floor(wr.Width / contentAr);
            c = c with { Height = h, Y = c.Y + Math.Floor((wr.Height - h) / 2) };
        }
        else if (winAr > contentAr)
        {
            var w = Math.Floor(wr.Height * contentAr);
            c = c with { Width = w, X = c.X + Math.Floor((wr.Width - w) / 2) };
        }
        return c;
    }
}
