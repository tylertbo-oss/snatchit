using System.Net;
using System.Text;
using SnatchIt.Core.Imaging;
using SnatchIt.Core.Settings;

namespace SnatchIt.Core.Docs;

public enum ExportFormat { Pdf, Word, Html, Markdown }

public interface IInstructionExporter
{
    ExportFormat Format { get; }
    string Extension { get; }
    void Export(InstructionDocument doc, DocumentTemplate template, string outputPath);
}

public static class InstructionExporters
{
    public static IInstructionExporter For(ExportFormat f) => f switch
    {
        ExportFormat.Pdf => new PdfExporter(),
        ExportFormat.Word => new WordExporter(),
        ExportFormat.Html => new HtmlExporter(),
        _ => new MarkdownExporter(),
    };

    internal static string CalloutLabel(StepCalloutKind k) => k switch
    {
        StepCalloutKind.Tip => "Tip",
        StepCalloutKind.Warning => "Warning",
        _ => "Note",
    };

    internal static string StepContext(InstructionStep s)
    {
        var parts = new List<string>();
        if (!string.IsNullOrWhiteSpace(s.ApplicationName)) parts.Add(StepTextGenerator.FriendlyApp(s.ApplicationName!));
        if (!string.IsNullOrWhiteSpace(s.WindowTitle) && s.WindowTitle != s.ApplicationName) parts.Add(s.WindowTitle!);
        return string.Join(" — ", parts);
    }
}

public sealed class MarkdownExporter : IInstructionExporter
{
    public ExportFormat Format => ExportFormat.Markdown;
    public string Extension => ".md";

    public void Export(InstructionDocument doc, DocumentTemplate t, string outputPath)
    {
        string dir = Path.GetDirectoryName(Path.GetFullPath(outputPath))!;
        string imgFolderName = FileNameSanitizer.Sanitize(Path.GetFileNameWithoutExtension(outputPath)) + "_images";
        string imgDir = Path.Combine(dir, imgFolderName);
        var sb = new StringBuilder();
        sb.Append("# ").AppendLine(Escape(doc.Title));
        if (!string.IsNullOrWhiteSpace(doc.Subtitle)) sb.AppendLine().Append('_').Append(Escape(doc.Subtitle)).AppendLine("_");
        sb.AppendLine();

        if (t.IncludeDocumentInfo)
        {
            sb.AppendLine("| | |").AppendLine("|---|---|");
            void Row(string k, string? v) { if (!string.IsNullOrWhiteSpace(v)) sb.Append("| **").Append(k).Append("** | ").Append(Escape(v!)).AppendLine(" |"); }
            Row("Document ID", doc.DocumentId); Row("Version", doc.Version); Row("Author", doc.Author);
            Row("Company", doc.Company); Row("Audience", doc.Audience);
            Row("Last updated", doc.ModifiedUtc.ToLocalTime().ToString("MMMM d, yyyy", System.Globalization.CultureInfo.InvariantCulture));
            if (!string.IsNullOrWhiteSpace(t.ClassificationLabel)) Row("Classification", t.ClassificationLabel);
            sb.AppendLine();
        }

        if (t.IncludeTableOfContents && doc.Steps.Count > 0)
        {
            sb.AppendLine("## Contents").AppendLine();
            for (int i = 0; i < doc.Steps.Count; i++)
            {
                var h = t.FormatStepHeading(i + 1, doc.Steps[i].Title);
                sb.Append("- [").Append(Escape(h)).Append("](#").Append(Slug(h)).AppendLine(")");
            }
            sb.AppendLine();
        }

        Section(sb, t.IncludePurpose, t.PurposeHeading, doc.Purpose);
        Section(sb, t.IncludeScope, t.ScopeHeading, doc.Scope);
        if (t.IncludePrerequisites && doc.Prerequisites.Any(p => !string.IsNullOrWhiteSpace(p)))
        {
            sb.Append("## ").AppendLine(t.PrerequisitesHeading).AppendLine();
            foreach (var p in doc.Prerequisites.Where(p => !string.IsNullOrWhiteSpace(p))) sb.Append("- ").AppendLine(RenderInline(p));
            sb.AppendLine();
        }
        if (!string.IsNullOrWhiteSpace(doc.Introduction)) { sb.AppendLine(RenderBlocks(doc.Introduction)).AppendLine(); }

        if (doc.Steps.Count > 0) sb.Append("## ").AppendLine(t.ProcedureHeading).AppendLine();
        for (int i = 0; i < doc.Steps.Count; i++)
        {
            var s = doc.Steps[i];
            sb.Append("### ").AppendLine(Escape(t.FormatStepHeading(i + 1, s.Title))).AppendLine();
            if (t.IncludeStepContext)
            {
                var ctx = InstructionExporters.StepContext(s);
                if (ctx.Length > 0) sb.Append('_').Append(Escape(ctx)).AppendLine("_").AppendLine();
            }
            if (!string.IsNullOrWhiteSpace(s.Description)) sb.AppendLine(RenderBlocks(s.Description)).AppendLine();
            if (s.ExportImage is { } png)
            {
                Directory.CreateDirectory(imgDir);
                string file = $"step-{i + 1:00}.png";
                File.WriteAllBytes(Path.Combine(imgDir, file), png);
                sb.Append("![").Append(Escape(t.FormatStepHeading(i + 1, s.Title))).Append("](<").Append(imgFolderName).Append('/').Append(file).AppendLine(">)").AppendLine();
            }
            if (s.CalloutKind != StepCalloutKind.None && !string.IsNullOrWhiteSpace(s.CalloutText))
                sb.Append("> **").Append(InstructionExporters.CalloutLabel(s.CalloutKind)).Append(":** ").AppendLine(RenderInline(s.CalloutText)).AppendLine();
        }
        if (!string.IsNullOrWhiteSpace(doc.Conclusion)) sb.AppendLine(RenderBlocks(doc.Conclusion)).AppendLine();

        if (t.IncludeRevisionHistory && doc.Revisions.Count > 0)
        {
            sb.Append("## ").AppendLine(t.RevisionHeading).AppendLine();
            sb.AppendLine("| Version | Date | Author | Changes |").AppendLine("|---|---|---|---|");
            foreach (var r in doc.Revisions)
                sb.Append("| ").Append(Escape(r.Version)).Append(" | ").Append(r.Date.ToString("yyyy-MM-dd")).Append(" | ")
                  .Append(Escape(r.Author)).Append(" | ").Append(Escape(r.Changes)).AppendLine(" |");
            sb.AppendLine();
        }
        var footer = t.Expand(t.FooterText, doc);
        if (footer.Length > 0) sb.AppendLine("---").AppendLine().Append('_').Append(Escape(footer)).AppendLine("_");
        File.WriteAllText(outputPath, sb.ToString().TrimEnd() + "\n", new UTF8Encoding(false));
    }

    private static void Section(StringBuilder sb, bool include, string heading, string body)
    {
        if (!include || string.IsNullOrWhiteSpace(body)) return;
        sb.Append("## ").AppendLine(heading).AppendLine().AppendLine(RenderBlocks(body)).AppendLine();
    }

    internal static string RenderBlocks(string text)
    {
        var sb = new StringBuilder();
        int n = 1;
        foreach (var b in InlineMarkup.ParseBlocks(text))
        {
            if (sb.Length > 0 && b.Kind == BlockKind.Paragraph) sb.AppendLine();
            string runs = string.Concat(b.Runs.Select(RenderRun));
            switch (b.Kind)
            {
                case BlockKind.Bullet: sb.Append("- ").AppendLine(runs); n = 1; break;
                case BlockKind.Numbered: sb.Append(n++).Append(". ").AppendLine(runs); break;
                default: sb.AppendLine(runs); n = 1; break;
            }
        }
        return sb.ToString().TrimEnd();
    }

    private static string RenderInline(string text) => string.Concat(InlineMarkup.ParseRuns(text).Select(RenderRun));

    private static string RenderRun(TextRun r)
    {
        if (r.Code) return "`" + r.Text.Replace("`", "'") + "`";
        var s = Escape(r.Text);
        if (r.Bold && r.Italic) return "***" + s + "***";
        if (r.Bold) return "**" + s + "**";
        if (r.Italic) return "*" + s + "*";
        return s;
    }

    internal static string Escape(string s) => s.Replace("\\", "\\\\").Replace("*", "\\*").Replace("_", "\\_").Replace("|", "\\|").Replace("`", "\\`");

    internal static string Slug(string heading)
    {
        var sb = new StringBuilder();
        foreach (var c in heading.ToLowerInvariant())
        {
            if (char.IsLetterOrDigit(c)) sb.Append(c);
            else if (c is ' ' or '-') sb.Append('-');
        }
        return sb.ToString();
    }
}

public sealed class HtmlExporter : IInstructionExporter
{
    public ExportFormat Format => ExportFormat.Html;
    public string Extension => ".html";

    public void Export(InstructionDocument doc, DocumentTemplate t, string outputPath)
        => File.WriteAllText(outputPath, Render(doc, t), new UTF8Encoding(false));

    public static string Render(InstructionDocument doc, DocumentTemplate t)
    {
        string E(string? s) => WebUtility.HtmlEncode(s ?? "");
        string accent = Geometry.ArgbColor.TryParse(t.AccentColor, out var ac) ? ac.ToRgbHex() : "#0F6CBD";
        string font = E(t.FontFamily);
        var sb = new StringBuilder();
        sb.Append("<!DOCTYPE html>\n<html lang=\"en\">\n<head>\n<meta charset=\"utf-8\">\n<meta name=\"viewport\" content=\"width=device-width, initial-scale=1\">\n");
        sb.Append("<meta name=\"generator\" content=\"SnatchIt\">\n<title>").Append(E(doc.Title)).Append("</title>\n<style>\n");
        sb.Append($$"""
            :root { --accent: {{accent}}; --text: #1b1b1f; --muted: #5f6068; --line: #e3e3e8; --bg: #ffffff; --panel: #f6f7f9; }
            @media (prefers-color-scheme: dark) { :root { --text: #e9e9ee; --muted: #a8a9b2; --line: #34353c; --bg: #18191d; --panel: #212228; } }
            * { box-sizing: border-box; }
            body { margin: 0; background: var(--bg); color: var(--text); font: {{t.BaseFontSize + 5.5:0.#}}px/1.55 '{{font}}', 'Segoe UI', system-ui, sans-serif; }
            main { max-width: 920px; margin: 0 auto; padding: 48px 28px 64px; }
            header.doc { border-bottom: 3px solid var(--accent); padding-bottom: 20px; margin-bottom: 28px; }
            header.doc h1 { margin: 0 0 6px; font-size: 2.1em; line-height: 1.2; }
            header.doc .subtitle { color: var(--muted); font-size: 1.15em; margin: 0; }
            .badge { display: inline-block; font-size: .78em; font-weight: 600; letter-spacing: .02em; text-transform: uppercase; color: var(--accent); border: 1px solid var(--accent); border-radius: 4px; padding: 1px 8px; margin-bottom: 12px; }
            table.info { border-collapse: collapse; margin: 18px 0 0; font-size: .92em; }
            table.info th { text-align: left; color: var(--muted); font-weight: 600; padding: 3px 18px 3px 0; }
            table.info td { padding: 3px 0; }
            h2 { font-size: 1.35em; margin: 34px 0 10px; color: var(--accent); }
            h3 { font-size: 1.12em; margin: 0 0 8px; }
            nav.toc ol { padding-left: 22px; } nav.toc a { color: inherit; text-decoration: none; } nav.toc a:hover { color: var(--accent); }
            section.step { border: 1px solid var(--line); border-radius: 10px; padding: 18px 20px; margin: 16px 0 22px; background: var(--bg); break-inside: avoid; }
            section.step .num { display: inline-flex; align-items: center; justify-content: center; min-width: 30px; height: 30px; border-radius: 15px; background: var(--accent); color: #fff; font-weight: 700; margin-right: 10px; font-size: .95em; }
            section.step h3 { display: flex; align-items: center; }
            .context { color: var(--muted); font-size: .88em; margin: -2px 0 10px; }
            figure { margin: 14px 0 0; } figure img { max-width: {{(int)(Math.Clamp(t.ImageWidthRatio, 0.3, 1) * 100)}}%; height: auto; display: block; {{(t.ImageBorder ? "border: 1px solid var(--line); border-radius: 6px;" : "")}} }
            .callout { margin-top: 14px; padding: 10px 14px; border-radius: 6px; border-left: 4px solid; background: var(--panel); }
            .callout.note { border-color: #0F6CBD; } .callout.tip { border-color: #107C41; } .callout.warning { border-color: #C4314B; }
            code { font-family: Consolas, 'Cascadia Mono', monospace; background: var(--panel); padding: 1px 5px; border-radius: 4px; font-size: .92em; }
            table.rev { border-collapse: collapse; width: 100%; font-size: .92em; }
            table.rev th, table.rev td { border: 1px solid var(--line); padding: 6px 10px; text-align: left; vertical-align: top; }
            table.rev th { background: var(--panel); }
            footer.doc { margin-top: 40px; padding-top: 14px; border-top: 1px solid var(--line); color: var(--muted); font-size: .85em; }
            @media print { body { font-size: 11pt; } main { padding: 0; max-width: none; } section.step { border: none; padding: 0; margin: 0 0 18px; }
              {{(t.PageBreakBetweenSteps ? "section.step + section.step { break-before: page; }" : "")}} a { color: inherit; } }
            """);
        sb.Append("\n</style>\n</head>\n<body>\n<main>\n<header class=\"doc\">\n");
        if (!string.IsNullOrWhiteSpace(t.ClassificationLabel)) sb.Append("<div class=\"badge\">").Append(E(t.ClassificationLabel)).Append("</div>\n");
        if (t.LogoPath != null && File.Exists(t.LogoPath))
            sb.Append("<img alt=\"\" style=\"max-height:48px;margin-bottom:12px\" src=\"data:image/png;base64,").Append(Convert.ToBase64String(File.ReadAllBytes(t.LogoPath))).Append("\">\n");
        sb.Append("<h1>").Append(E(doc.Title)).Append("</h1>\n");
        if (!string.IsNullOrWhiteSpace(doc.Subtitle)) sb.Append("<p class=\"subtitle\">").Append(E(doc.Subtitle)).Append("</p>\n");
        if (t.IncludeDocumentInfo)
        {
            sb.Append("<table class=\"info\">\n");
            void Row(string k, string? v) { if (!string.IsNullOrWhiteSpace(v)) sb.Append("<tr><th>").Append(k).Append("</th><td>").Append(E(v)).Append("</td></tr>\n"); }
            Row("Document ID", doc.DocumentId); Row("Version", doc.Version); Row("Author", doc.Author); Row("Company", doc.Company);
            Row("Audience", doc.Audience); Row("Last updated", doc.ModifiedUtc.ToLocalTime().ToString("MMMM d, yyyy", System.Globalization.CultureInfo.InvariantCulture));
            sb.Append("</table>\n");
        }
        sb.Append("</header>\n");

        if (t.IncludeTableOfContents && doc.Steps.Count > 0)
        {
            sb.Append("<nav class=\"toc\"><h2>Contents</h2><ol>\n");
            for (int i = 0; i < doc.Steps.Count; i++)
                sb.Append("<li><a href=\"#step-").Append(i + 1).Append("\">").Append(E(doc.Steps[i].Title.Length > 0 ? doc.Steps[i].Title : $"Step {i + 1}")).Append("</a></li>\n");
            sb.Append("</ol></nav>\n");
        }

        void Section(bool include, string heading, string body)
        {
            if (!include || string.IsNullOrWhiteSpace(body)) return;
            sb.Append("<h2>").Append(E(heading)).Append("</h2>\n").Append(Blocks(body));
        }
        Section(t.IncludePurpose, t.PurposeHeading, doc.Purpose);
        Section(t.IncludeScope, t.ScopeHeading, doc.Scope);
        if (t.IncludePrerequisites && doc.Prerequisites.Any(p => !string.IsNullOrWhiteSpace(p)))
        {
            sb.Append("<h2>").Append(E(t.PrerequisitesHeading)).Append("</h2>\n<ul>\n");
            foreach (var p in doc.Prerequisites.Where(p => !string.IsNullOrWhiteSpace(p))) sb.Append("<li>").Append(Runs(InlineMarkup.ParseRuns(p))).Append("</li>\n");
            sb.Append("</ul>\n");
        }
        if (!string.IsNullOrWhiteSpace(doc.Introduction)) sb.Append(Blocks(doc.Introduction));
        if (doc.Steps.Count > 0) sb.Append("<h2>").Append(E(t.ProcedureHeading)).Append("</h2>\n");
        for (int i = 0; i < doc.Steps.Count; i++)
        {
            var s = doc.Steps[i];
            sb.Append("<section class=\"step\" id=\"step-").Append(i + 1).Append("\">\n<h3><span class=\"num\">").Append(i + 1).Append("</span>")
              .Append(E(s.Title.Length > 0 ? s.Title : $"Step {i + 1}")).Append("</h3>\n");
            if (t.IncludeStepContext)
            {
                var ctx = InstructionExporters.StepContext(s);
                if (ctx.Length > 0) sb.Append("<div class=\"context\">").Append(E(ctx)).Append("</div>\n");
            }
            if (!string.IsNullOrWhiteSpace(s.Description)) sb.Append(Blocks(s.Description));
            if (s.ExportImage is { } png)
            {
                string alt = E(t.FormatStepHeading(i + 1, s.Title));
                string size = "";
                if (PngCodec.IsPng(png)) { var (w, h) = PngCodec.ReadSize(png); size = $" width=\"{w}\" height=\"{h}\""; }
                sb.Append("<figure><img alt=\"").Append(alt).Append('"').Append(size).Append(" loading=\"lazy\" src=\"data:image/png;base64,")
                  .Append(Convert.ToBase64String(png)).Append("\"></figure>\n");
            }
            if (s.CalloutKind != StepCalloutKind.None && !string.IsNullOrWhiteSpace(s.CalloutText))
                sb.Append("<div class=\"callout ").Append(s.CalloutKind.ToString().ToLowerInvariant()).Append("\"><strong>")
                  .Append(InstructionExporters.CalloutLabel(s.CalloutKind)).Append(":</strong> ").Append(Runs(InlineMarkup.ParseRuns(s.CalloutText))).Append("</div>\n");
            sb.Append("</section>\n");
        }
        if (!string.IsNullOrWhiteSpace(doc.Conclusion)) sb.Append(Blocks(doc.Conclusion));
        if (t.IncludeRevisionHistory && doc.Revisions.Count > 0)
        {
            sb.Append("<h2>").Append(E(t.RevisionHeading)).Append("</h2>\n<table class=\"rev\"><tr><th>Version</th><th>Date</th><th>Author</th><th>Changes</th></tr>\n");
            foreach (var r in doc.Revisions)
                sb.Append("<tr><td>").Append(E(r.Version)).Append("</td><td>").Append(r.Date.ToString("yyyy-MM-dd")).Append("</td><td>")
                  .Append(E(r.Author)).Append("</td><td>").Append(E(r.Changes)).Append("</td></tr>\n");
            sb.Append("</table>\n");
        }
        var footer = t.Expand(t.FooterText, doc);
        if (footer.Length > 0) sb.Append("<footer class=\"doc\">").Append(E(footer)).Append("</footer>\n");
        sb.Append("</main>\n</body>\n</html>\n");
        return sb.ToString();
    }

    private static string Blocks(string text)
    {
        var sb = new StringBuilder();
        BlockKind? open = null;
        foreach (var b in InlineMarkup.ParseBlocks(text))
        {
            if (open != null && open != b.Kind) { sb.Append(open == BlockKind.Bullet ? "</ul>\n" : "</ol>\n"); open = null; }
            switch (b.Kind)
            {
                case BlockKind.Bullet:
                    if (open == null) { sb.Append("<ul>\n"); open = BlockKind.Bullet; }
                    sb.Append("<li>").Append(Runs(b.Runs)).Append("</li>\n"); break;
                case BlockKind.Numbered:
                    if (open == null) { sb.Append("<ol>\n"); open = BlockKind.Numbered; }
                    sb.Append("<li>").Append(Runs(b.Runs)).Append("</li>\n"); break;
                default:
                    sb.Append("<p>").Append(Runs(b.Runs)).Append("</p>\n"); break;
            }
        }
        if (open != null) sb.Append(open == BlockKind.Bullet ? "</ul>\n" : "</ol>\n");
        return sb.ToString();
    }

    private static string Runs(IEnumerable<TextRun> runs) => string.Concat(runs.Select(r =>
    {
        var s = WebUtility.HtmlEncode(r.Text);
        if (r.Code) return "<code>" + s + "</code>";
        if (r.Italic) s = "<em>" + s + "</em>";
        if (r.Bold) s = "<strong>" + s + "</strong>";
        return s;
    }));
}
