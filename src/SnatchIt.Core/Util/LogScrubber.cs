using System.Text.RegularExpressions;

namespace SnatchIt.Core.Util;

/// <summary>Takes personal details out of log text before someone shares it: file names, folders, notification text and the account name.</summary>
public static partial class LogScrubber
{
    // A path runs to its extension if it has one (names can hold spaces), otherwise to the next space or quote.
    [GeneratedRegex(@"(?:[A-Za-z]:|\\\\[^\\\s""']+)\\(?:[^\r\n""'<>|]*?(\.(?:png|jpe?g|bmp|gif|mp4|webm|mkv|mov|db|json|exe|dll|snatchit|snapdesk|sdsteps|docx|pdf|html|md|log|old|tmp))(?![\w.])|[^\s""']*)", RegexOptions.IgnoreCase)]
    private static partial Regex Paths();

    [GeneratedRegex(@"(Notify error: [^:\r\n]*:|for preset) [^\r\n]*?(?= is in use|\r?$)", RegexOptions.Multiline)]
    private static partial Regex Names();

    public static string Clean(string log, string? account = null)
    {
        var s = Paths().Replace(log, m => "(path)" + m.Groups[1].Value);
        s = Names().Replace(s, "$1 (removed)");
        return string.IsNullOrWhiteSpace(account) || account.Length < 3 ? s : Regex.Replace(s, Regex.Escape(account), "(user)", RegexOptions.IgnoreCase);
    }
}
