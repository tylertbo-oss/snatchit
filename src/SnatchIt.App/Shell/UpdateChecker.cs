using System.Net.Http;
using SnatchIt.Core.Util;

namespace SnatchIt.App.Shell;

/// <summary>Asks GitHub, at most once a day, whether a newer SnatchIt is out. Nothing about the user is sent.</summary>
public static class UpdateChecker
{
    public static Version Current => typeof(UpdateChecker).Assembly.GetName().Version ?? new Version(0, 0, 0);

    public static async Task<UpdateInfo?> FetchAsync()
    {
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd($"SnatchIt/{Current.ToString(3)}");
        http.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
        using var res = await http.GetAsync(UpdateInfo.LatestApi);
        if (!res.IsSuccessStatusCode) { Log.Info($"Update check: GitHub answered {(int)res.StatusCode}"); return null; }
        return UpdateInfo.Parse(await res.Content.ReadAsStringAsync());
    }

    /// <summary>The daily background check. Shows a notification once per new version.</summary>
    public static async Task BackgroundAsync()
    {
        var s = AppServices.Settings;
        if (AppServices.Policy.UpdatesDisabled || !s.CheckForUpdates || DateTime.UtcNow - s.LastUpdateCheckUtc < TimeSpan.FromHours(20)) return;
        try
        {
            var info = await FetchAsync();
            s.LastUpdateCheckUtc = DateTime.UtcNow;
            AppServices.SaveSettings(raiseChanged: false);
            if (info == null || !info.IsNewerThan(Current) || s.UpdateNotifiedVersion == info.Version.ToString(3)) return;
            s.UpdateNotifiedVersion = info.Version.ToString(3);
            AppServices.SaveSettings(raiseChanged: false);
            Log.Info($"Update available: {info.Version.ToString(3)}");
            Notifier.Info($"SnatchIt {info.Version.ToString(3)} is out", "Open Settings › About and press Get update.");
        }
        catch (Exception ex) { Log.Info("Update check failed: " + ex.GetType().Name); }
    }

    /// <summary>For the button: downloads the new installer and runs it, or opens the release page.</summary>
    public static async Task<string> CheckNowAsync()
    {
        if (AppServices.Policy.UpdatesDisabled) return "Updates are managed by your organization.";
        try
        {
            var info = await FetchAsync();
            AppServices.Settings.LastUpdateCheckUtc = DateTime.UtcNow;
            AppServices.SaveSettings(raiseChanged: false);
            if (info == null) return "Couldn't reach GitHub. Try again later.";
            if (!info.IsNewerThan(Current)) return $"You have the newest version ({Current.ToString(3)}).";
            if (info.InstallerUrl == null) { AppServices.OpenWithShell(info.PageUrl); return $"SnatchIt {info.Version.ToString(3)} is out. The download page is open."; }
            var file = Path.Combine(Path.GetTempPath(), $"SnatchIt-Setup-{info.Version.ToString(3)}.exe");
            using (var http = new HttpClient { Timeout = TimeSpan.FromMinutes(10) })
            {
                http.DefaultRequestHeaders.UserAgent.ParseAdd($"SnatchIt/{Current.ToString(3)}");
                await using var src = await http.GetStreamAsync(info.InstallerUrl);
                await using var dst = File.Create(file);
                await src.CopyToAsync(dst);
            }
            AppServices.OpenWithShell(file); // the installer closes SnatchIt, updates it and starts it again
            return $"Installing SnatchIt {info.Version.ToString(3)}…";
        }
        catch (Exception ex) { Log.Error("Update", ex); return "The update didn't download. You can get it from the releases page."; }
    }
}
