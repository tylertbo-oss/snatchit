using System.Text.Json;

namespace SnatchIt.Core.Util;

/// <summary>What GitHub says about the newest SnatchIt release.</summary>
public sealed record UpdateInfo(Version Version, string PageUrl, string? InstallerUrl)
{
    public const string Repo = "tylertbo-oss/snatchit";
    public const string LatestApi = "https://api.github.com/repos/" + Repo + "/releases/latest";
    public const string ReleasesPage = "https://github.com/" + Repo + "/releases/latest";

    /// <summary>Reads GitHub's "latest release" JSON. Drafts and pre-releases never come back from that call.</summary>
    public static UpdateInfo? Parse(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var r = doc.RootElement;
        if (!r.TryGetProperty("tag_name", out var tag) || ParseVersion(tag.GetString()) is not { } v) return null;
        string page = r.TryGetProperty("html_url", out var h) ? h.GetString() ?? ReleasesPage : ReleasesPage;
        string? installer = null;
        if (r.TryGetProperty("assets", out var assets))
            foreach (var a in assets.EnumerateArray())
                if (a.GetProperty("name").GetString() is { } n && n.StartsWith("SnatchIt-Setup", StringComparison.OrdinalIgnoreCase) && n.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                    installer = a.GetProperty("browser_download_url").GetString();
        return new UpdateInfo(v, page, installer);
    }

    public static Version? ParseVersion(string? tag)
    {
        var t = tag?.Trim().TrimStart('v', 'V') ?? "";
        int dash = t.IndexOfAny(new[] { '-', '+' });
        if (dash >= 0) t = t[..dash];
        return Version.TryParse(t, out var v) ? new Version(v.Major, v.Minor, Math.Max(0, v.Build)) : null;
    }

    public bool IsNewerThan(Version current) => Version > new Version(current.Major, current.Minor, Math.Max(0, current.Build));
}
