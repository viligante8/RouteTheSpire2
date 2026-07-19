using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using RouteTheSpire2.Core.Routing;

namespace RouteTheSpire2.App;

/// <summary>
/// Settings dialog — port of the render.ps1 WPF settings window. Edits appearance
/// (settings.json) and the routing weights + dynamic-feature config (weights.json),
/// with a Reset-to-defaults that repopulates from the canonical <see cref="RoutingConfig.Defaults"/>.
/// </summary>
public partial class SettingsWindow : Window
{
    private readonly OverlaySettings _settings;
    private RoutingConfig _cfg;

    /// <summary>Raised after a successful Save so the app can persist + refresh.</summary>
    public event Action? Saved;

    private string _pathHex = "#FFC828";
    private string _defHex = "#FF5050";

    public SettingsWindow(OverlaySettings settings)
    {
        InitializeComponent();
        _settings = settings;
        _cfg = LoadWeights();
        Populate(_settings, _cfg);

        // Fly-out drawer: flush to the right edge of the work area, full height cap.
        var wa = SystemParameters.WorkArea;
        MaxHeight = wa.Height;
        Top = wa.Top;
        Left = wa.Right - Width;

        BtnSave.Click += (_, _) => OnSave();
        BtnCancel.Click += (_, _) => Close();
        BtnClose.Click += (_, _) => Close();
        BtnReset.Click += (_, _) => Populate(new OverlaySettings(), RoutingConfig.Defaults());
        SwPath.Click += (_, _) => PickColor(ref _pathHex, SwPath);
        SwDef.Click += (_, _) => PickColor(ref _defHex, SwDef);
    }

    /// <summary>Color swatch click → WinForms ColorDialog (WPF has no built-in picker).</summary>
    private static void PickColor(ref string hex, Button swatch)
    {
        using var dlg = new System.Windows.Forms.ColorDialog { FullOpen = true };
        try
        {
            var h = hex.TrimStart('#');
            dlg.Color = System.Drawing.Color.FromArgb(
                Convert.ToByte(h.Substring(0, 2), 16), Convert.ToByte(h.Substring(2, 2), 16), Convert.ToByte(h.Substring(4, 2), 16));
        }
        catch { /* keep dialog default */ }
        if (dlg.ShowDialog() != System.Windows.Forms.DialogResult.OK) return;
        hex = $"#{dlg.Color.R:X2}{dlg.Color.G:X2}{dlg.Color.B:X2}";
        SetSwatch(swatch, hex);
    }

    private static void SetSwatch(Button swatch, string hex)
    {
        try
        {
            swatch.Background = new System.Windows.Media.SolidColorBrush(
                (System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(hex));
        }
        catch { swatch.Background = System.Windows.Media.Brushes.Gray; }
    }

    private static RoutingConfig LoadWeights()
    {
        try { return RoutingConfig.LoadFromJson(File.ReadAllText(AppPaths.WeightsFile)); }
        catch { return RoutingConfig.Defaults(); }
    }

    private void Populate(OverlaySettings s, RoutingConfig c)
    {
        ChkEnabled.IsChecked = s.Enabled;
        _pathHex = s.PathColor;
        _defHex = s.DefensiveColor;
        SetSwatch(SwPath, _pathHex);
        SetSwatch(SwDef, _defHex);
        TxtLineWidth.Text = s.LineWidth.ToString();
        TxtCircle.Text = s.CircleScale.ToString();
        TxtOpacity.Text = s.Opacity.ToString();
        ChkLetters.IsChecked = s.ShowLetters;

        WMonster.Text = W(c.Weights, "monster");
        WElite.Text = W(c.Weights, "elite");
        WRest.Text = W(c.Weights, "rest_site");
        WShop.Text = W(c.Weights, "shop");
        WUnknown.Text = W(c.Weights, "unknown");

        ChkGold.IsChecked = c.GoldAware.Enabled;
        GMin.Text = c.GoldAware.MinUsefulGold.ToString(CultureInfo.InvariantCulture);
        GFull.Text = c.GoldAware.FullValueGold.ToString(CultureInfo.InvariantCulture);

        ChkHp.IsChecked = c.HpAdaptive.Enabled;
        HpFear.Text = c.HpAdaptive.ThresholdPct.ToString(CultureInfo.InvariantCulture);
        HpPanic.Text = c.HpAdaptive.PanicPct.ToString(CultureInfo.InvariantCulture);
        PRest.Text = W(c.HpAdaptive.Defensive, "rest_site");
        PShop.Text = W(c.HpAdaptive.Defensive, "shop");
        PUnknown.Text = W(c.HpAdaptive.Defensive, "unknown");
        PMonster.Text = W(c.HpAdaptive.Defensive, "monster");
        PElite.Text = W(c.HpAdaptive.Defensive, "elite");

        // keep the full config (incl. boss/ancient/treasure) so Save round-trips them
        _cfg = c.Clone();
    }

    private void OnSave()
    {
        // Appearance -> settings.json (via the shared model)
        _settings.Enabled = ChkEnabled.IsChecked == true;
        _settings.PathColor = _pathHex;
        _settings.DefensiveColor = _defHex;
        _settings.LineWidth = PInt(TxtLineWidth.Text, 1, 10, 3);
        _settings.CircleScale = PInt(TxtCircle.Text, 50, 200, 100);
        _settings.Opacity = PInt(TxtOpacity.Text, 20, 100, 100);
        _settings.ShowLetters = ChkLetters.IsChecked == true;
        _settings.Sanitize();

        // Weights -> weights.json (mutate the round-tripped config)
        _cfg.Weights["monster"] = PDbl(WMonster.Text, 1);
        _cfg.Weights["elite"] = PDbl(WElite.Text, 5);
        _cfg.Weights["rest_site"] = PDbl(WRest.Text, 3);
        _cfg.Weights["shop"] = PDbl(WShop.Text, 2);
        _cfg.Weights["unknown"] = PDbl(WUnknown.Text, 2);

        _cfg.GoldAware.Enabled = ChkGold.IsChecked == true;
        _cfg.GoldAware.MinUsefulGold = PDbl(GMin.Text, 75);
        _cfg.GoldAware.FullValueGold = PDbl(GFull.Text, 250);

        _cfg.HpAdaptive.Enabled = ChkHp.IsChecked == true;
        _cfg.HpAdaptive.ThresholdPct = PDbl(HpFear.Text, 40);
        _cfg.HpAdaptive.PanicPct = PDbl(HpPanic.Text, 15);
        _cfg.HpAdaptive.Defensive["rest_site"] = PDbl(PRest.Text, 99);
        _cfg.HpAdaptive.Defensive["shop"] = PDbl(PShop.Text, 6);
        _cfg.HpAdaptive.Defensive["unknown"] = PDbl(PUnknown.Text, 3);
        _cfg.HpAdaptive.Defensive["monster"] = PDbl(PMonster.Text, 1);
        _cfg.HpAdaptive.Defensive["elite"] = PDbl(PElite.Text, -100);

        WriteWeights(_cfg);
        Saved?.Invoke();
        Close();
    }

    private static void WriteWeights(RoutingConfig c)
    {
        var root = new JsonObject
        {
            ["weights"] = ToNode(c.Weights),
            ["goldAware"] = new JsonObject
            {
                ["enabled"] = c.GoldAware.Enabled,
                ["minUsefulGold"] = c.GoldAware.MinUsefulGold,
                ["fullValueGold"] = c.GoldAware.FullValueGold,
            },
            ["hpAdaptive"] = new JsonObject
            {
                ["enabled"] = c.HpAdaptive.Enabled,
                ["thresholdPct"] = c.HpAdaptive.ThresholdPct,
                ["panicPct"] = c.HpAdaptive.PanicPct,
                ["defensive"] = ToNode(c.HpAdaptive.Defensive),
            },
        };
        try
        {
            File.WriteAllText(AppPaths.WeightsFile, root.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        }
        catch { /* best effort */ }
    }

    private static JsonObject ToNode(Dictionary<string, double> map)
    {
        var o = new JsonObject();
        foreach (var (k, v) in map) o[k] = v;
        return o;
    }

    private static string W(Dictionary<string, double> map, string key)
        => (map.TryGetValue(key, out var v) ? v : 0).ToString(CultureInfo.InvariantCulture);

    private static int PInt(string s, int lo, int hi, int fallback)
        => int.TryParse(s.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var v)
            ? Math.Clamp(v, lo, hi) : fallback;

    private static double PDbl(string s, double fallback)
        => double.TryParse(s.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : fallback;
}
