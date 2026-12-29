ï»¿using System.Net.Http;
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
            Notifier.Info($"SnatchIt {info.Version.ToString(3)} is out", "Open Settings â€º About and press Get update.");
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
            const string refused = "The installer couldn't be verified. No update was started.";
            if (info.ChecksumsUrl == null || info.InstallerName == null) return refused;
            using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(10) };
            http.DefaultRequestHeaders.UserAgent.ParseAdd($"SnatchIt/{Current.ToString(3)}");
            var sums = await http.GetStringAsync(info.ChecksumsUrl);
            if (UpdateInfo.ExpectedHash(sums, info.InstallerName) is not { } expected) return refused;

            var dir = Directory.CreateTempSubdirectory("SnatchIt-");
            var file = Path.Combine(dir.FullName, $"SnatchIt-Setup-{info.Version.ToString(3)}.exe");
            bool started = false;
            try
            {
                await using (var src = await http.GetStreamAsync(info.InstallerUrl))
                await using (var dst = new FileStream(file, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    await src.CopyToAsync(dst);

                // Deny writes and deletion from verification through launch.
                await using var locked = File.OpenRead(file);
                if (!await UpdateInfo.VerifyAsync(locked, expected))
                {
                    Log.Info("Installer checksum mismatch for " + info.Version);
                    return refused;
                }
                using var process = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(file) { UseShellExecute = true });
                started = process != null;
                return started ? $"Installing SnatchIt {info.Version.ToString(3)}…" : "The installer couldn't start.";
            }
            finally
            {
                if (!started)
                {
                    try { File.Delete(file); dir.Delete(); }
                    catch (Exception ex) { Log.Error("Remove incomplete update", ex); }
                }
            }
        }
        catch (Exception ex) { Log.Error("Update", ex); return "The update didn't download. You can get it from the releases page."; }
    }
}
