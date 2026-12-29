using SnatchIt.Core.Geometry;

namespace SnatchIt.Core.Util;

/// <summary>Screen samples and photo samples both use RGB, independent of source opacity.</summary>
public static class ColorSamples
{
    public const int Capacity = 6;

    public static string ClipboardText(ArgbColor color, bool rgb) =>
        rgb ? FormattableString.Invariant($"rgb({color.R}, {color.G}, {color.B})") : color.ToRgbHex();

    /// <summary>Keep one row of distinct #RRGGBB values, most recent first.</summary>
    public static List<string> Recent(IEnumerable<string?>? history, ArgbColor? newest = null)
    {
        var result = new List<string>(Capacity);
        if (newest.HasValue) result.Add(newest.Value.ToRgbHex());
        if (history == null) return result;
        foreach (string? hex in history)
        {
            if (hex is not { Length: 7 } || hex[0] != '#' || !hex[1..].All(char.IsAsciiHexDigit)) continue;
            string canonical = hex.ToUpperInvariant();
            if (!result.Contains(canonical)) result.Add(canonical);
            if (result.Count == Capacity) break;
        }
        return result;
    }
}
