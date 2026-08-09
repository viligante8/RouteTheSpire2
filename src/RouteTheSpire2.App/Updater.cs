using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Reflection;
using System.Text.Json;

namespace RouteTheSpire2.App;

/// <summary>
/// Self-update: polls the GitHub Releases API for a newer tag, downloads the installer
/// asset, and launches it silently with /CLOSEAPPLICATIONS /RESTARTAPPLICATIONS. Inno
/// Setup's AppMutex (set to "RouteTheSpire2", matching the app's own single-instance
/// mutex) lets Windows Restart Manager find, close, and relaunch this process around
/// the file swap — the running app never has to babysit the handoff itself, it just
/// starts the installer and exits.
/// </summary>
public enum UpdateResult { UpToDate, Skipped, Installing, Error }

public static class Updater
{
    private const string LatestReleaseApi = "https://api.github.com/repos/viligante8/RouteTheSpire2/releases/latest";
    private static readonly TimeSpan CheckInterval = TimeSpan.FromHours(12);

    /// <param name="force">Bypass the 12h throttle — used by the manual "Check for Updates" action.</param>
    public static async Task<UpdateResult> CheckAndApplyAsync(Action<string> log, Action<string, string>? notify = null, bool force = false)
    {
        try
        {
            if (!force && !ShouldCheck()) return UpdateResult.Skipped;
            TouchLastCheck();

            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
            http.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("RouteTheSpire2", CurrentVersion.ToString()));
            http.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));

            using var resp = await http.GetAsync(LatestReleaseApi);
            if (!resp.IsSuccessStatusCode)
            {
                log($"UPDATE check: GitHub returned {(int)resp.StatusCode}");
                return UpdateResult.Error;
            }

            using var doc = JsonDocument.Parse(await resp.Content.ReadAsStreamAsync());
            var tag = doc.RootElement.GetProperty("tag_name").GetString() ?? "";
            if (!Version.TryParse(tag.TrimStart('v', 'V'), out var latest) || latest <= CurrentVersion)
            {
                log($"UPDATE check: up to date (current v{CurrentVersion}, latest {tag})");
                return UpdateResult.UpToDate;
            }

            var assetUrl = doc.RootElement.GetProperty("assets").EnumerateArray()
                .Select(a => a.GetProperty("browser_download_url").GetString())
                .FirstOrDefault(u => u is not null &&
                    u.Contains("-Setup-", StringComparison.OrdinalIgnoreCase) &&
                    u.EndsWith(".exe", StringComparison.OrdinalIgnoreCase));
            if (assetUrl is null)
            {
                log($"UPDATE found v{latest} but no installer asset — skipping");
                return UpdateResult.Error;
            }

            log($"UPDATE found v{latest} (current v{CurrentVersion}) — downloading");
            notify?.Invoke("Update available", $"Downloading RouteTheSpire2 v{latest}…");

            var installerPath = Path.Combine(Path.GetTempPath(), $"RouteTheSpire2-Setup-{latest}.exe");
            await File.WriteAllBytesAsync(installerPath, await http.GetByteArrayAsync(assetUrl));

            log($"UPDATE downloaded v{latest} -> launching silent installer, restarting");
            notify?.Invoke("Installing update", $"RouteTheSpire2 will restart on v{latest}.");

            Process.Start(new ProcessStartInfo(installerPath,
                "/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /CLOSEAPPLICATIONS /RESTARTAPPLICATIONS /SP-")
            {
                UseShellExecute = true,
            });

            System.Windows.Application.Current.Dispatcher.Invoke(() => System.Windows.Application.Current.Shutdown());
            return UpdateResult.Installing;
        }
        catch (Exception ex)
        {
            log("UPDATE check failed: " + ex.Message);
            return UpdateResult.Error;
        }
    }

    public static Version CurrentVersion
    {
        get
        {
            var info = Assembly.GetExecutingAssembly().GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
            return Version.TryParse(info, out var v) ? v : new Version(0, 0, 0);
        }
    }

    private static string LastCheckFile => Path.Combine(AppPaths.DataDir, "last-update-check.txt");

    private static bool ShouldCheck()
    {
        try
        {
            return !File.Exists(LastCheckFile) || DateTime.UtcNow - File.GetLastWriteTimeUtc(LastCheckFile) > CheckInterval;
        }
        catch { return true; }
    }

    private static void TouchLastCheck()
    {
        try { File.WriteAllText(LastCheckFile, DateTime.UtcNow.ToString("O")); }
        catch { /* best effort */ }
    }
}
