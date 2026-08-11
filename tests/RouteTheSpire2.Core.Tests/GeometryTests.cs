using RouteTheSpire2.Core.Geometry;

namespace RouteTheSpire2.Core.Tests;

/// <summary>Pins the screen-geometry math and the geometry coord-assignment fallback.</summary>
public class GeometryTests
{
    [Fact]
    public void AspectRatio_fixed_settings()
    {
        var win = new Rect(0, 0, 2560, 1440);
        Assert.Equal(4.0 / 3.0, ScreenGeometry.AspectRatio(1, win), 9);
        Assert.Equal(16.0 / 9.0, ScreenGeometry.AspectRatio(3, win), 9);
        Assert.Equal(21.0 / 9.0, ScreenGeometry.AspectRatio(4, win), 9);
    }

    [Fact]
    public void AspectRatio_auto_is_clamped_to_window()
    {
        // 16:9 window auto-ratio clamps within [1680/1260, 2580/1080].
        var ar = ScreenGeometry.AspectRatio(0, new Rect(0, 0, 2560, 1440));
        Assert.InRange(ar, 1680.0 / 1260.0, 2580.0 / 1080.0);
    }

    [Fact]
    public void AdjustBlackBars_letterboxes_wide_window()
    {
        // Ultra-wide window, 16:9 content => horizontal bars, content centered vertically.
        var res = new Rect(0, 0, 16, 9);
        var c = ScreenGeometry.AdjustBlackBars(new Rect(0, 0, 3200, 1000), res);
        Assert.True(c.Width < 3200);           // pillarboxed
        Assert.True(c.X > 0);                   // centered
        Assert.Equal(1000, c.Height, 9);
    }

    [Fact]
    public void Geometry_bijects_rows_bottom_up()
    {
        // Two rows of two points. Bottom row = row 0 (higher screen Y).
        var pts = new List<GeomPoint>
        {
            new() { X = 100, Y = 800 }, // bottom-left
            new() { X = 300, Y = 805 }, // bottom-right
            new() { X = 120, Y = 400 }, // top-left
            new() { X = 320, Y = 402 }, // top-right
        };
        var keys = new[] { "0,0", "1,0", "0,1", "1,1" };
        string? err = null;
        GeometryCoords.AssignByGeometry(pts, keys, e => err = e);
        Assert.Null(err);
        Assert.Equal("0,0", pts[0].Coord);
        Assert.Equal("1,0", pts[1].Coord);
        Assert.Equal("0,1", pts[2].Coord);
        Assert.Equal("1,1", pts[3].Coord);
    }

    [Fact]
    public void Geometry_row_count_mismatch_soft_errors()
    {
        var pts = new List<GeomPoint> { new() { X = 100, Y = 800 } };
        string? err = null;
        GeometryCoords.AssignByGeometry(pts, new[] { "0,0", "0,1" }, e => err = e);
        Assert.NotNull(err);
        Assert.Contains("clusters vs", err);
    }

    [Fact]
    public void Geometry_ignores_extra_cluster_above_top_save_row()
    {
        // Act 3 shape: the map renders a second boss point ABOVE the act boss, so the screen has
        // one more row-cluster than the save graph lists. The save rows must still be assigned.
        var pts = new List<GeomPoint>
        {
            new() { X = 100, Y = 800 },  // row 0
            new() { X = 300, Y = 805 },
            new() { X = 120, Y = 400 },  // row 1
            new() { X = 320, Y = 402 },
            new() { X = 200, Y = 100 },  // post-act boss — no save row
        };
        var keys = new[] { "0,0", "1,0", "0,1", "1,1" };
        string? err = null;
        GeometryCoords.AssignByGeometry(pts, keys, e => err = e);
        Assert.Null(err);
        Assert.Equal("0,0", pts[0].Coord);
        Assert.Equal("1,0", pts[1].Coord);
        Assert.Equal("0,1", pts[2].Coord);
        Assert.Equal("1,1", pts[3].Coord);
        Assert.Null(pts[4].Coord); // extra point stays unassigned, never drawn
    }

    [Fact]
    public void Geometry_extra_cluster_does_not_shift_rows()
    {
        // Guard the bottom-up bijection: the dropped cluster must be the TOP one, so a
        // single-point bottom row keeps row 0 rather than inheriting the boss row's column.
        var pts = new List<GeomPoint>
        {
            new() { X = 500, Y = 900 },  // row 0 (single point)
            new() { X = 120, Y = 400 },  // row 1
            new() { X = 320, Y = 402 },
            new() { X = 200, Y = 100 },  // extra
        };
        GeometryCoords.AssignByGeometry(pts, new[] { "2,0", "0,1", "1,1" });
        Assert.Equal("2,0", pts[0].Coord);
        Assert.Equal("0,1", pts[1].Coord);
        Assert.Equal("1,1", pts[2].Coord);
        Assert.Null(pts[3].Coord);
    }
}
