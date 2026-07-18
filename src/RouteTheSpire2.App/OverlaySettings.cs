using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace RouteTheSpire2.App;

/// <summary>
/// Renderer appearance settings (settings.json) — port of the PowerShell renderer's
/// settings model + Load/Save/sanitize. Personal prefs; created at runtime in the
/// per-user data dir.
/// </summary>
public sealed partial class OverlaySettings
{
    public bool Enabled { get; set; } = true;
    public string PathColor { get; set; } = "#FFC828";
    public string DefensiveColor { get; set; } = "#FF5555";
    public int LineWidth { get; set; } = 3;
    public int CircleScale { get; set; } = 100;
    public int Opacity { get; set; } = 100;
    public bool ShowLetters { get; set; } = true;

    [GeneratedRegex("^#[0-9A-Fa-f]{6}$")]
    private static partial Regex HexColor();

    public static OverlaySettings Load()
    {
        try
        {
            var s = JsonSerializer.Deserialize<OverlaySettings>(File.ReadAllText(AppPaths.SettingsFile),
                new JsonSerializerOptions { PropertyNameCaseInsensitive = true }) ?? new OverlaySettings();
            s.Sanitize();
            return s;
        }
        catch { return new OverlaySettings(); }
    }

    public void Save()
    {
        try
        {
            File.WriteAllText(AppPaths.SettingsFile,
                JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch { /* best effort */ }
    }

    /// <summary>Clamp/validate to the same bounds the PowerShell Load-Settings enforced.</summary>
    public void Sanitize()
    {
        if (!HexColor().IsMatch(PathColor)) PathColor = "#FFC828";
        if (!HexColor().IsMatch(DefensiveColor)) DefensiveColor = "#FF5555";
        LineWidth = Math.Max(1, Math.Min(10, LineWidth));
        CircleScale = Math.Max(50, Math.Min(200, CircleScale));
        Opacity = Math.Max(20, Math.Min(100, Opacity));
    }
}
