using System.Text.Json;

namespace RouteTheSpire2.Core.Routing;

/// <summary>
/// Gold-aware shop weighting config. Faithful port of <c>DEFAULT_CONFIG.goldAware</c>
/// and the <c>goldAware</c> block of weights.json (overlay.mjs).
/// </summary>
public sealed class GoldAware
{
    public bool Enabled { get; set; } = true;
    public double MinUsefulGold { get; set; } = 75;
    public double FullValueGold { get; set; } = 250;

    public GoldAware Clone() => new()
    {
        Enabled = Enabled, MinUsefulGold = MinUsefulGold, FullValueGold = FullValueGold,
    };
}

/// <summary>
/// HP-aware defensive gradient config. Port of <c>DEFAULT_CONFIG.hpAdaptive</c>.
/// <c>Defensive</c> is the panic endpoint (reached at <see cref="PanicPct"/>).
/// </summary>
public sealed class HpAdaptive
{
    public bool Enabled { get; set; } = true;
    public double ThresholdPct { get; set; } = 40;
    public double PanicPct { get; set; } = 15;
    public Dictionary<string, double> Defensive { get; set; } = new()
    {
        ["rest_site"] = 99, ["shop"] = 6, ["unknown"] = 3, ["monster"] = 1, ["elite"] = -100,
    };

    public HpAdaptive Clone() => new()
    {
        Enabled = Enabled, ThresholdPct = ThresholdPct, PanicPct = PanicPct,
        Defensive = new Dictionary<string, double>(Defensive),
    };
}

/// <summary>
/// Full routing config (weights + the two dynamic-routing features). Mirrors the
/// <c>DEFAULT_CONFIG</c> / weights.json structure in overlay.mjs. Weights are a
/// string→double map (room type → preference) exactly like the JS object, so
/// unknown/extra types round-trip unchanged.
/// </summary>
public sealed class RoutingConfig
{
    public Dictionary<string, double> Weights { get; set; } = new();
    public GoldAware GoldAware { get; set; } = new();
    public HpAdaptive HpAdaptive { get; set; } = new();

    /// <summary>The committed canonical defaults (DEFAULT_CONFIG in overlay.mjs).</summary>
    public static RoutingConfig Defaults() => new()
    {
        Weights = new Dictionary<string, double>
        {
            ["monster"] = 1, ["elite"] = 5, ["rest_site"] = 3, ["shop"] = 2,
            ["unknown"] = 2, ["treasure"] = 0, ["boss"] = 0, ["ancient"] = 0,
        },
        GoldAware = new GoldAware(),
        HpAdaptive = new HpAdaptive(),
    };

    public RoutingConfig Clone() => new()
    {
        Weights = new Dictionary<string, double>(Weights),
        GoldAware = GoldAware.Clone(),
        HpAdaptive = HpAdaptive.Clone(),
    };

    /// <summary>
    /// Port of <c>loadConfig()</c> (overlay.mjs). Given the raw text of weights.json,
    /// deep-merges it over the defaults. Supports the legacy flat format (a top-level
    /// object with no <c>weights</c> key is treated as the weights map). On any parse
    /// error, returns a clone of the defaults — identical to the JS fallback.
    /// </summary>
    public static RoutingConfig LoadFromJson(string? json)
    {
        var cfg = Defaults();
        if (string.IsNullOrWhiteSpace(json)) return cfg;
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return cfg;

            if (!root.TryGetProperty("weights", out _))
            {
                // Legacy flat format: the whole object merges into weights.
                MergeDoubleMap(cfg.Weights, root);
                return cfg;
            }

            if (root.TryGetProperty("weights", out var w) && w.ValueKind == JsonValueKind.Object)
                MergeDoubleMap(cfg.Weights, w);

            if (root.TryGetProperty("goldAware", out var g) && g.ValueKind == JsonValueKind.Object)
            {
                if (g.TryGetProperty("enabled", out var e) && (e.ValueKind is JsonValueKind.True or JsonValueKind.False))
                    cfg.GoldAware.Enabled = e.GetBoolean();
                if (TryNum(g, "minUsefulGold", out var mn)) cfg.GoldAware.MinUsefulGold = mn;
                if (TryNum(g, "fullValueGold", out var fv)) cfg.GoldAware.FullValueGold = fv;
            }

            if (root.TryGetProperty("hpAdaptive", out var h) && h.ValueKind == JsonValueKind.Object)
            {
                if (h.TryGetProperty("enabled", out var e) && (e.ValueKind is JsonValueKind.True or JsonValueKind.False))
                    cfg.HpAdaptive.Enabled = e.GetBoolean();
                if (TryNum(h, "thresholdPct", out var th)) cfg.HpAdaptive.ThresholdPct = th;
                if (TryNum(h, "panicPct", out var pa)) cfg.HpAdaptive.PanicPct = pa;
                if (h.TryGetProperty("defensive", out var d) && d.ValueKind == JsonValueKind.Object)
                    MergeDoubleMap(cfg.HpAdaptive.Defensive, d);
            }
            return cfg;
        }
        catch
        {
            return Defaults();
        }
    }

    private static void MergeDoubleMap(Dictionary<string, double> target, JsonElement obj)
    {
        foreach (var prop in obj.EnumerateObject())
            if (prop.Value.ValueKind == JsonValueKind.Number)
                target[prop.Name] = prop.Value.GetDouble();
    }

    private static bool TryNum(JsonElement obj, string name, out double value)
    {
        value = 0;
        if (obj.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number)
        {
            value = v.GetDouble();
            return true;
        }
        return false;
    }
}
