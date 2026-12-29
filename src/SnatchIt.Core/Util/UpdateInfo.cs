using System.Text.Json;

namespace SnatchIt.Core.Util;

/// <summary>What GitHub says about the newest SnatchIt release.</summary>
public sealed record UpdateInfo(Version Version, string PageUrl, string? InstallerUrl, string? InstallerName = null, string? ChecksumsUrl = null)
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
        string? installer = null, name = null, sums = null;
        if (r.TryGetProperty("assets", out var assets))
            foreach (var a in assets.EnumerateArray())
            {
                if (a.GetProperty("name").GetString() == "SHA256SUMS.txt")
                    sums = a.GetProperty("browser_download_url").GetString();
                if (a.GetProperty("name").GetString() is { } n && n.StartsWith("SnatchIt-Setup", StringComparison.OrdinalIgnoreCase) && n.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                {
                    name = n;
                    installer = a.GetProperty("browser_download_url").GetString();
                }
            }
        return new UpdateInfo(v, page, installer, name, sums);
    }

    // The release workflow writes one SHA-256, two spaces and the exact asset name per line.
    public static string? ExpectedHash(string manifest, string asset)
    {
        string? found = null;
        using var lines = new StringReader(manifest);
        while (lines.ReadLine() is { } line)
        {
            int split = line.IndexOfAny([' ', '\t']);
            if (split < 0) continue;
            var name = line[split..].TrimStart();
            if (name.StartsWith('*')) name = name[1..];
            if (name != asset) continue;
            if (found != null || split != 64 || !line[..split].All(char.IsAsciiHexDigit)) return null;
            found = line[..split];
        }
        return found;
    }

    public static async Task<bool> VerifyAsync(Stream file, string expected)
    {
        var actual = await System.Security.Cryptography.SHA256.HashDataAsync(file);
        return Convert.ToHexString(actual).Equals(expected, StringComparison.OrdinalIgnoreCase);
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
