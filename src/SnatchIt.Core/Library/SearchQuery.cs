using System.Globalization;
using System.Text;

namespace SnatchIt.Core.Library;

/// <summary>
/// Parsed library search. Free text matches OCR text, titles, file names, tags, notes and source app.
/// Filters: tag:x  type:image|video|gif|instruction  is:fav  in:"collection"  app:chrome
///          before:2026-12-01  after:2026-11-01  on:2026-12-17  date:today|yesterday|week|month
/// Quoted phrases are matched as phrases. A leading '-' excludes a word.
/// </summary>
public sealed class SearchQuery
{
    public List<string> Terms { get; } = new();
    public List<string> Phrases { get; } = new();
    public List<string> ExcludedTerms { get; } = new();
    public List<string> Tags { get; } = new();
    public List<CaptureKind> Kinds { get; } = new();
    public bool FavoritesOnly { get; set; }
    public string? Collection { get; set; }
    public string? App { get; set; }
    public DateTime? FromUtc { get; set; }
    public DateTime? ToUtc { get; set; }

    public bool IsEmpty => Terms.Count == 0 && Phrases.Count == 0 && ExcludedTerms.Count == 0 && Tags.Count == 0 && Kinds.Count == 0
                           && !FavoritesOnly && Collection == null && App == null && FromUtc == null && ToUtc == null;

    public bool HasTextQuery => Terms.Count > 0 || Phrases.Count > 0;

    public static SearchQuery Parse(string? text, DateTime? nowLocal = null, TimeZoneInfo? tz = null)
    {
        var q = new SearchQuery();
        if (string.IsNullOrWhiteSpace(text)) return q;
        tz ??= TimeZoneInfo.Local;
        var now = nowLocal ?? TimeZoneInfo.ConvertTime(DateTime.UtcNow, tz);

        foreach (var token in Tokenize(text))
        {
            var (raw, quoted) = token;
            if (quoted) { if (raw.Length > 0) q.Phrases.Add(raw); continue; }

            int colon = raw.IndexOf(':');
            if (colon > 0 && colon < raw.Length - 1)
            {
                string key = raw[..colon].ToLowerInvariant();
                string val = raw[(colon + 1)..].Trim('"');
                if (ApplyFilter(q, key, val, now, tz)) continue;
            }
            if (raw.StartsWith('-') && raw.Length > 1) { q.ExcludedTerms.Add(raw[1..]); continue; }
            q.Terms.Add(raw);
        }
        return q;
    }

    private static bool ApplyFilter(SearchQuery q, string key, string val, DateTime now, TimeZoneInfo tz)
    {
        switch (key)
        {
            case "tag": case "tags": case "#": q.Tags.Add(val); return true;
            case "type": case "kind":
                switch (val.ToLowerInvariant())
                {
                    case "image": case "img": case "screenshot": case "png": q.Kinds.Add(CaptureKind.Image); return true;
                    case "video": case "mp4": case "recording": q.Kinds.Add(CaptureKind.Video); return true;
                    case "gif": q.Kinds.Add(CaptureKind.Gif); return true;
                    case "instruction": case "instructions": case "doc": case "sop": q.Kinds.Add(CaptureKind.Instruction); return true;
                }
                return false;
            case "is":
                if (val is "fav" or "favorite" or "favorite" or "starred") { q.FavoritesOnly = true; return true; }
                return false;
            case "in": case "collection": q.Collection = val; return true;
            case "app": case "from": q.App = val; return true;
            case "before": if (TryDate(val, now, out var d1, out _)) { q.ToUtc = LocalToUtc(d1, tz); return true; } return false;
            case "after": case "since": if (TryDate(val, now, out var d2, out var e2)) { q.FromUtc = LocalToUtc(e2, tz); return true; } return false;
            case "on": case "date":
                if (TryDate(val, now, out var s, out var e)) { q.FromUtc = LocalToUtc(s, tz); q.ToUtc = LocalToUtc(e, tz); return true; }
                return false;
        }
        return false;
    }

    private static DateTime LocalToUtc(DateTime local, TimeZoneInfo tz) =>
        TimeZoneInfo.ConvertTimeToUtc(DateTime.SpecifyKind(local, DateTimeKind.Unspecified), tz);

    /// <summary>Parses a date or keyword into a [start, end) local range.</summary>
    internal static bool TryDate(string val, DateTime now, out DateTime start, out DateTime end)
    {
        var today = now.Date;
        switch (val.ToLowerInvariant())
        {
            case "today": start = today; end = today.AddDays(1); return true;
            case "yesterday": start = today.AddDays(-1); end = today; return true;
            case "week": case "thisweek": start = today.AddDays(-(((int)today.DayOfWeek + 6) % 7)); end = today.AddDays(1); return true;
            case "month": case "thismonth": start = new DateTime(today.Year, today.Month, 1); end = today.AddDays(1); return true;
            case "year": case "thisyear": start = new DateTime(today.Year, 1, 1); end = today.AddDays(1); return true;
        }
        if (DateTime.TryParseExact(val, new[] { "yyyy-MM-dd", "yyyy/MM/dd", "M/d/yyyy", "MM/dd/yyyy" }, CultureInfo.InvariantCulture, DateTimeStyles.None, out var d))
        { start = d.Date; end = d.Date.AddDays(1); return true; }
        if (DateTime.TryParseExact(val, new[] { "yyyy-MM", "yyyy/MM" }, CultureInfo.InvariantCulture, DateTimeStyles.None, out var m))
        { start = new DateTime(m.Year, m.Month, 1); end = start.AddMonths(1); return true; }
        if (val.Length == 4 && int.TryParse(val, out int y) && y is > 1990 and < 3000)
        { start = new DateTime(y, 1, 1); end = start.AddYears(1); return true; }
        start = end = default;
        return false;
    }

    private static IEnumerable<(string Text, bool Quoted)> Tokenize(string s)
    {
        var sb = new StringBuilder();
        bool inQuote = false, wasQuoted = false;
        for (int i = 0; i < s.Length; i++)
        {
            char c = s[i];
            if (c == '"')
            {
                // key:"value with spaces" stays a single filter token
                if (!inQuote && sb.Length > 0 && sb[^1] == ':') { inQuote = true; continue; }
                if (inQuote) { inQuote = false; if (sb.Length > 0 && !sb.ToString().Contains(':')) wasQuoted = true; continue; }
                if (sb.Length > 0) { yield return (sb.ToString(), false); sb.Clear(); }
                inQuote = true; wasQuoted = true;
                continue;
            }
            if (char.IsWhiteSpace(c) && !inQuote)
            {
                if (sb.Length > 0 || wasQuoted) yield return (sb.ToString(), wasQuoted);
                sb.Clear(); wasQuoted = false;
                continue;
            }
            sb.Append(c);
        }
        if (sb.Length > 0 || wasQuoted) yield return (sb.ToString(), wasQuoted);
    }

    /// <summary>Builds an FTS5 MATCH expression (prefix search for terms, exact phrases), or null if no text.</summary>
    public string? ToFtsMatch()
    {
        var parts = new List<string>();
        foreach (var t in Terms)
            foreach (var clean in SplitFtsTokens(t))
                parts.Add($"\"{clean}\"*");
        foreach (var p in Phrases)
        {
            var clean = p.Replace("\"", "\"\"").Trim();
            if (clean.Length > 0) parts.Add($"\"{clean}\"");
        }
        if (parts.Count == 0) return null;
        var expr = string.Join(" AND ", parts);
        foreach (var x in ExcludedTerms)
            foreach (var clean in SplitFtsTokens(x))
                expr += $" NOT \"{clean}\"*";
        return expr;
    }

    /// <summary>Splits on anything that is not a letter or digit, mirroring FTS5's unicode61 tokenizer.</summary>
    internal static IEnumerable<string> SplitFtsTokens(string t)
    {
        var sb = new StringBuilder();
        foreach (var c in t)
        {
            if (char.IsLetterOrDigit(c)) sb.Append(c);
            else if (sb.Length > 0) { yield return sb.ToString(); sb.Clear(); }
        }
        if (sb.Length > 0) yield return sb.ToString();
    }
}
