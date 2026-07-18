using System.IO;

namespace RouteTheSpire2.App;

/// <summary>
/// Per-user, machine-independent paths — replaces the hardcoded Steam ID / sts2overlay
/// temp paths from the old scripts. Config + logs live under
/// <c>%LOCALAPPDATA%\RouteTheSpire2\</c>; the game's save root is auto-detected under
/// <c>%APPDATA%\SlayTheSpire2\steam</c> (the freshest current_run.save wins, so the
/// active Steam account and vanilla/modded profiles resolve automatically).
/// </summary>
public static class AppPaths
{
    public static string DataDir { get; } = EnsureDir(Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "RouteTheSpire2"));

    public static string LogDir { get; } = EnsureDir(Path.Combine(DataDir, "logs"));

    public static string SettingsFile => Path.Combine(DataDir, "settings.json");
    public static string WeightsFile => Path.Combine(DataDir, "weights.json");
    public static string EngineLog => Path.Combine(LogDir, "engine.log");

    /// <summary>The Steam userdata root that holds every account's saves.</summary>
    public static string SaveRoot { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "SlayTheSpire2", "steam");

    /// <summary>Freshest <c>settings.save</c> under the save root (for fps_limit), or null.</summary>
    public static string? ResolveGameSettings()
    {
        try
        {
            return Directory.EnumerateFiles(SaveRoot, "settings.save", SearchOption.AllDirectories)
                .OrderByDescending(File.GetLastWriteTimeUtc)
                .FirstOrDefault();
        }
        catch { return null; }
    }

    private static string EnsureDir(string dir)
    {
        try { Directory.CreateDirectory(dir); } catch { /* best effort */ }
        return dir;
    }
}
