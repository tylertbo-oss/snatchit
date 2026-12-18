using System.Text;

namespace SnatchIt.Core.Docs;

public readonly record struct TextRun(string Text, bool Bold, bool Italic, bool Code);

public enum BlockKind { Paragraph, Bullet, Numbered }

public sealed record TextBlock(BlockKind Kind, IReadOnlyList<TextRun> Runs);

/// <summary>
/// Tiny markup used in step descriptions: **bold**, *italic*, `code`, "- " bullets and "1. " numbered lines.
/// Shared by every exporter so all formats render the same text.
/// </summary>
public static class InlineMarkup
{
    public static IReadOnlyList<TextBlock> ParseBlocks(string? text)
    {
        var blocks = new List<TextBlock>();
        if (string.IsNullOrWhiteSpace(text)) return blocks;
        var para = new StringBuilder();
        void Flush()
        {
            if (para.Length > 0) { blocks.Add(new TextBlock(BlockKind.Paragraph, ParseRuns(para.ToString()))); para.Clear(); }
        }
        foreach (var raw in text.Replace("\r\n", "\n").Split('\n'))
        {
            var line = raw.TrimEnd();
            var trimmed = line.TrimStart();
            if (trimmed.Length == 0) { Flush(); continue; }
            if (trimmed.StartsWith("- ") || trimmed.StartsWith("* ") || trimmed.StartsWith("• "))
            {
                Flush();
                blocks.Add(new TextBlock(BlockKind.Bullet, ParseRuns(trimmed[2..].Trim())));
                continue;
            }
            int dot = trimmed.IndexOf(". ", StringComparison.Ordinal);
            if (dot is > 0 and <= 3 && trimmed[..dot].All(char.IsDigit))
            {
                Flush();
                blocks.Add(new TextBlock(BlockKind.Numbered, ParseRuns(trimmed[(dot + 2)..].Trim())));
                continue;
            }
            if (para.Length > 0) para.Append(' ');
            para.Append(trimmed);
        }
        Flush();
        return blocks;
    }

    public static IReadOnlyList<TextRun> ParseRuns(string text)
    {
        var runs = new List<TextRun>();
        var sb = new StringBuilder();
        bool bold = false, italic = false;
        void Emit(bool code = false)
        {
            if (sb.Length > 0) { runs.Add(new TextRun(sb.ToString(), bold, italic, code)); sb.Clear(); }
        }
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (c == '\\' && i + 1 < text.Length && "*`\\_".Contains(text[i + 1])) { sb.Append(text[++i]); continue; }
            if (c == '`')
            {
                int end = text.IndexOf('`', i + 1);
                if (end > i)
                {
                    Emit();
                    sb.Append(text, i + 1, end - i - 1);
                    Emit(code: true);
                    i = end;
                    continue;
                }
            }
            if (c == '*' && i + 1 < text.Length && text[i + 1] == '*')
            {
                if (bold || text.IndexOf("**", i + 2, StringComparison.Ordinal) > i + 1)
                {
                    Emit(); bold = !bold; i++; continue;
                }
            }
            else if (c == '*' || c == '_')
            {
                bool canOpen = !italic && i + 1 < text.Length && !char.IsWhiteSpace(text[i + 1]) && text.IndexOf(c, i + 1) > i;
                bool canClose = italic && i > 0 && !char.IsWhiteSpace(text[i - 1]);
                // underscores inside words (snake_case) are literal
                if (c == '_' && i > 0 && char.IsLetterOrDigit(text[i - 1]) && i + 1 < text.Length && char.IsLetterOrDigit(text[i + 1])) { sb.Append(c); continue; }
                if (canOpen || canClose) { Emit(); italic = !italic; continue; }
            }
            sb.Append(c);
        }
        Emit();
        return runs;
    }

    public static string ToPlainText(string? text) =>
        string.Join("\n\n", ParseBlocks(text).Select(b => (b.Kind == BlockKind.Bullet ? "• " : "") + string.Concat(b.Runs.Select(r => r.Text))));
}
