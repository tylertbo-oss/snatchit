using MigraDoc.DocumentObjectModel;
using MigraDoc.DocumentObjectModel.Tables;
using MigraDoc.Rendering;
using PdfSharp.Fonts;
using SnatchIt.Core.Imaging;

namespace SnatchIt.Core.Docs;

/// <summary>Exports a procedure to PDF (MigraDoc layout engine, fonts embedded, works offline).</summary>
public sealed class PdfExporter : IInstructionExporter
{
    public ExportFormat Format => ExportFormat.Pdf;
    public string Extension => ".pdf";

    private const double PageWidthPt = 612, PageHeightPt = 792, MarginPt = 54;

    public void Export(InstructionDocument doc, DocumentTemplate t, string outputPath)
    {
        SystemFontResolver.EnsureRegistered();
        var document = Build(doc, t);
        var renderer = new PdfDocumentRenderer { Document = document };
        renderer.RenderDocument();
        string tmp = outputPath + ".tmp";
        renderer.PdfDocument.Save(tmp);
        File.Move(tmp, outputPath, overwrite: true);
    }

    internal static Document Build(InstructionDocument doc, DocumentTemplate t)
    {
        var accent = Geometry.ArgbColor.TryParse(t.AccentColor, out var ac) ? new Color(ac.R, ac.G, ac.B) : new Color(0x0F, 0x6C, 0xBD);
        var muted = new Color(0x5F, 0x60, 0x68);
        string font = SystemFontResolver.ResolveFamilyName(t.FontFamily);

        var d = new Document();
        d.Info.Title = doc.Title;
        d.Info.Author = doc.Author;
        d.Info.Subject = doc.Subtitle;

        var normal = d.Styles[StyleNames.Normal]!;
        normal.Font.Name = font;
        normal.Font.Size = t.BaseFontSize;
        normal.Font.Color = new Color(0x1B, 0x1B, 0x1F);
        normal.ParagraphFormat.SpaceAfter = 6;
        normal.ParagraphFormat.LineSpacingRule = MigraDoc.DocumentObjectModel.LineSpacingRule.Multiple;
        normal.ParagraphFormat.LineSpacing = 1.15;

        var h1 = d.Styles[StyleNames.Heading1]!;
        h1.Font.Size = 16; h1.Font.Bold = true; h1.Font.Color = accent;
        h1.ParagraphFormat.SpaceBefore = 18; h1.ParagraphFormat.SpaceAfter = 6; h1.ParagraphFormat.KeepWithNext = true;
        var h2 = d.Styles[StyleNames.Heading2]!;
        h2.Font.Size = 13; h2.Font.Bold = true; h2.Font.Color = new Color(0x1B, 0x1B, 0x1F);
        h2.ParagraphFormat.SpaceBefore = 16; h2.ParagraphFormat.SpaceAfter = 5; h2.ParagraphFormat.KeepWithNext = true;
        h2.ParagraphFormat.Borders.Bottom.Width = 0.5; h2.ParagraphFormat.Borders.Bottom.Color = new Color(0xE3, 0xE3, 0xE8);
        h2.ParagraphFormat.Borders.DistanceFromBottom = 3;

        var title = d.Styles.AddStyle("DocTitle", StyleNames.Normal);
        title.Font.Size = 28; title.Font.Bold = true; title.ParagraphFormat.SpaceAfter = 6;
        var subtitle = d.Styles.AddStyle("DocSubtitle", StyleNames.Normal);
        subtitle.Font.Size = 15; subtitle.Font.Color = muted; subtitle.ParagraphFormat.SpaceAfter = 18;
        var classification = d.Styles.AddStyle("Classification", StyleNames.Normal);
        classification.Font.Size = 9; classification.Font.Bold = true; classification.Font.Color = accent; classification.ParagraphFormat.SpaceAfter = 8;
        var ctxStyle = d.Styles.AddStyle("StepContext", StyleNames.Normal);
        ctxStyle.Font.Italic = true; ctxStyle.Font.Size = 9; ctxStyle.Font.Color = muted; ctxStyle.ParagraphFormat.KeepWithNext = true;
        var hf = d.Styles.AddStyle("HeaderFooter", StyleNames.Normal);
        hf.Font.Size = 8.5; hf.Font.Color = muted;
        var code = d.Styles.AddStyle("InlineCode", StyleNames.Normal);
        code.Font.Name = SystemFontResolver.ResolveFamilyName("Consolas");
        var listStyle = d.Styles.AddStyle("ListItem", StyleNames.Normal);
        listStyle.ParagraphFormat.LeftIndent = 18; listStyle.ParagraphFormat.FirstLineIndent = -12; listStyle.ParagraphFormat.SpaceAfter = 3;
        var toc = d.Styles.AddStyle("TocEntry", StyleNames.Normal);
        toc.ParagraphFormat.AddTabStop(Unit.FromPoint(PageWidthPt - 2 * MarginPt), TabAlignment.Right, TabLeader.Dots);

        var sec = d.AddSection();
        var ps = sec.PageSetup;
        ps.PageWidth = Unit.FromPoint(PageWidthPt); ps.PageHeight = Unit.FromPoint(PageHeightPt);
        ps.TopMargin = Unit.FromPoint(MarginPt + 10); ps.BottomMargin = Unit.FromPoint(MarginPt + 10);
        ps.LeftMargin = Unit.FromPoint(MarginPt); ps.RightMargin = Unit.FromPoint(MarginPt);
        ps.HeaderDistance = Unit.FromPoint(28); ps.FooterDistance = Unit.FromPoint(28);
        ps.DifferentFirstPageHeaderFooter = t.IncludeTitlePage;

        var header = sec.Headers.Primary.AddParagraph(t.Expand(t.HeaderText, doc));
        header.Style = "HeaderFooter";
        var footer = sec.Footers.Primary.AddParagraph();
        footer.Style = "HeaderFooter";
        footer.Format.AddTabStop(Unit.FromPoint(PageWidthPt - 2 * MarginPt), TabAlignment.Right);
        footer.AddText(t.Expand(t.FooterText, doc));
        footer.AddTab();
        footer.AddText("Page ");
        footer.AddPageField();
        footer.AddText(" of ");
        footer.AddNumPagesField();

        // Title block
        if (t.IncludeTitlePage)
        {
            sec.AddParagraph().Format.SpaceBefore = Unit.FromPoint(150);
            if (t.LogoPath != null && File.Exists(t.LogoPath))
            {
                var logo = File.ReadAllBytes(t.LogoPath);
                if (PngCodec.IsPng(logo)) AddImage(sec, logo, 160, 64, border: false);
            }
        }
        if (!string.IsNullOrWhiteSpace(t.ClassificationLabel)) sec.AddParagraph(t.ClassificationLabel.ToUpperInvariant(), "Classification");
        sec.AddParagraph(doc.Title, "DocTitle");
        if (!string.IsNullOrWhiteSpace(doc.Subtitle)) sec.AddParagraph(doc.Subtitle, "DocSubtitle");
        var rule = sec.AddParagraph();
        rule.Format.Borders.Bottom.Width = 2; rule.Format.Borders.Bottom.Color = accent; rule.Format.SpaceAfter = 12;
        if (t.IncludeDocumentInfo) AddInfoTable(sec, doc, muted);
        if (t.IncludeTitlePage) sec.AddPageBreak();

        if (t.IncludeTableOfContents && doc.Steps.Count > 0)
        {
            sec.AddParagraph("Contents", StyleNames.Heading1);
            for (int i = 0; i < doc.Steps.Count; i++)
            {
                var p = sec.AddParagraph();
                p.Style = "TocEntry";
                var link = p.AddHyperlink($"step{i + 1}");
                link.AddText(t.FormatStepHeading(i + 1, doc.Steps[i].Title));
                link.AddTab();
                link.AddPageRefField($"step{i + 1}");
            }
            sec.AddPageBreak();
        }

        void Section(bool include, string heading, string body)
        {
            if (!include || string.IsNullOrWhiteSpace(body)) return;
            sec.AddParagraph(heading, StyleNames.Heading1);
            AddBlocks(sec, body);
        }
        Section(t.IncludePurpose, t.PurposeHeading, doc.Purpose);
        Section(t.IncludeScope, t.ScopeHeading, doc.Scope);
        if (t.IncludePrerequisites && doc.Prerequisites.Any(p => !string.IsNullOrWhiteSpace(p)))
        {
            sec.AddParagraph(t.PrerequisitesHeading, StyleNames.Heading1);
            foreach (var p in doc.Prerequisites.Where(p => !string.IsNullOrWhiteSpace(p)))
            {
                var para = sec.AddParagraph(); para.Style = "ListItem";
                para.AddText("•\u00A0\u00A0");
                AddRuns(para, InlineMarkup.ParseRuns(p));
            }
        }
        if (!string.IsNullOrWhiteSpace(doc.Introduction)) AddBlocks(sec, doc.Introduction);

        if (doc.Steps.Count > 0) sec.AddParagraph(t.ProcedureHeading, StyleNames.Heading1);
        for (int i = 0; i < doc.Steps.Count; i++)
        {
            var s = doc.Steps[i];
            if (t.PageBreakBetweenSteps && i > 0) sec.AddPageBreak();
            var h = sec.AddParagraph(t.FormatStepHeading(i + 1, s.Title), StyleNames.Heading2);
            h.AddBookmark($"step{i + 1}");
            if (t.IncludeStepContext)
            {
                var ctx = InstructionExporters.StepContext(s);
                if (ctx.Length > 0) sec.AddParagraph(ctx, "StepContext");
            }
            int before = sec.Elements.Count;
            if (!string.IsNullOrWhiteSpace(s.Description)) AddBlocks(sec, s.Description);
            if (s.ExportImage is { } png && PngCodec.IsPng(png))
            {
                // Keep the step's text with its screenshot so a heading is never left alone at the bottom of a page.
                for (int k = before; k < sec.Elements.Count; k++)
                    if (sec.Elements[k] is Paragraph para) para.Format.KeepWithNext = true;
                AddImage(sec, png, (PageWidthPt - 2 * MarginPt) * Math.Clamp(t.ImageWidthRatio, 0.3, 1), 430, t.ImageBorder);
            }
            if (s.CalloutKind != StepCalloutKind.None && !string.IsNullOrWhiteSpace(s.CalloutText))
            {
                var color = s.CalloutKind switch { StepCalloutKind.Warning => new Color(0xC4, 0x31, 0x4B), StepCalloutKind.Tip => new Color(0x10, 0x7C, 0x41), _ => new Color(0x0F, 0x6C, 0xBD) };
                var c = sec.AddParagraph();
                c.Format.Shading.Color = new Color(0xF3, 0xF4, 0xF6);
                c.Format.Borders.Left.Width = 3; c.Format.Borders.Left.Color = color;
                c.Format.Borders.DistanceFromLeft = 8; c.Format.LeftIndent = 6; c.Format.SpaceBefore = 4; c.Format.SpaceAfter = 10;
                c.Format.Borders.DistanceFromTop = 4; c.Format.Borders.DistanceFromBottom = 4;
                c.AddFormattedText(InstructionExporters.CalloutLabel(s.CalloutKind) + ": ", TextFormat.Bold);
                AddRuns(c, InlineMarkup.ParseRuns(s.CalloutText));
            }
        }
        if (!string.IsNullOrWhiteSpace(doc.Conclusion)) AddBlocks(sec, doc.Conclusion);

        if (t.IncludeRevisionHistory && doc.Revisions.Count > 0)
        {
            sec.AddParagraph(t.RevisionHeading, StyleNames.Heading1);
            var table = sec.AddTable();
            table.Borders.Width = 0.5; table.Borders.Color = new Color(0xD0, 0xD0, 0xD7);
            foreach (var w in new[] { 60.0, 80, 110, 254 }) table.AddColumn(Unit.FromPoint(w));
            var hr = table.AddRow(); hr.HeadingFormat = true; hr.Shading.Color = new Color(0xF3, 0xF4, 0xF6); hr.Format.Font.Bold = true;
            string[] heads = { "Version", "Date", "Author", "Changes" };
            for (int i = 0; i < 4; i++) hr.Cells[i].AddParagraph(heads[i]);
            foreach (var r in doc.Revisions)
            {
                var row = table.AddRow();
                row.Cells[0].AddParagraph(r.Version); row.Cells[1].AddParagraph(r.Date.ToString("yyyy-MM-dd"));
                row.Cells[2].AddParagraph(r.Author); row.Cells[3].AddParagraph(r.Changes);
            }
            for (int ri = 0; ri < table.Rows.Count; ri++) { var row = table.Rows[ri]!; row.TopPadding = 3; row.BottomPadding = 3; }
        }
        return d;
    }

    private static void AddInfoTable(MigraDoc.DocumentObjectModel.Section sec, InstructionDocument doc, Color muted)
    {
        var rows = new List<(string, string)>();
        void Add(string k, string? v) { if (!string.IsNullOrWhiteSpace(v)) rows.Add((k, v!)); }
        Add("Document ID", doc.DocumentId); Add("Version", doc.Version); Add("Author", doc.Author); Add("Company", doc.Company);
        Add("Audience", doc.Audience); Add("Last updated", doc.ModifiedUtc.ToLocalTime().ToString("MMMM d, yyyy", System.Globalization.CultureInfo.InvariantCulture));
        if (rows.Count == 0) return;
        var table = sec.AddTable();
        table.AddColumn(Unit.FromPoint(110)); table.AddColumn(Unit.FromPoint(300));
        foreach (var (k, v) in rows)
        {
            var row = table.AddRow();
            var kp = row.Cells[0].AddParagraph(k); kp.Format.Font.Bold = true; kp.Format.Font.Color = muted;
            row.Cells[1].AddParagraph(v);
        }
        sec.AddParagraph().Format.SpaceAfter = 6;
    }

    private static void AddBlocks(MigraDoc.DocumentObjectModel.Section sec, string text)
    {
        int n = 1;
        foreach (var b in InlineMarkup.ParseBlocks(text))
        {
            var p = sec.AddParagraph();
            switch (b.Kind)
            {
                case BlockKind.Bullet: p.Style = "ListItem"; p.AddText("•\u00A0\u00A0"); n = 1; break;
                case BlockKind.Numbered: p.Style = "ListItem"; p.AddText($"{n++}.\u00A0"); break;
                default: n = 1; break;
            }
            AddRuns(p, b.Runs);
        }
    }

    private static void AddRuns(Paragraph p, IEnumerable<TextRun> runs)
    {
        foreach (var r in runs)
        {
            if (r.Code) { var ft = p.AddFormattedText(r.Text); ft.Style = "InlineCode"; continue; }
            var f = p.AddFormattedText(r.Text);
            if (r.Bold) f.Bold = true;
            if (r.Italic) f.Italic = true;
        }
    }

    private static void AddImage(MigraDoc.DocumentObjectModel.Section sec, byte[] png, double maxWidthPt, double maxHeightPt, bool border)
    {
        var (w, h) = PngCodec.ReadSize(png);
        double wPt = w * 0.75, hPt = h * 0.75; // 96 DPI pixels → points
        double scale = Math.Min(1.0, Math.Min(maxWidthPt / wPt, maxHeightPt / hPt));
        var p = sec.AddParagraph();
        p.Format.SpaceBefore = 4; p.Format.SpaceAfter = 10;
        var img = p.AddImage("base64:" + Convert.ToBase64String(png));
        img.LockAspectRatio = true;
        img.Width = Unit.FromPoint(wPt * scale);
        if (border) { img.LineFormat.Width = 0.5; img.LineFormat.Color = new Color(0xD0, 0xD0, 0xD7); }
    }
}

/// <summary>
/// Resolves fonts from the Windows font folder (and common Linux folders for tests/CI) so PDFs embed real fonts offline.
/// </summary>
public sealed class SystemFontResolver : IFontResolver
{
    private static readonly object Gate = new();
    private static bool _registered;

    private static readonly Dictionary<string, string[]> WindowsFiles = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Segoe UI"] = new[] { "segoeui.ttf", "segoeuib.ttf", "segoeuii.ttf", "segoeuiz.ttf" },
        ["Arial"] = new[] { "arial.ttf", "arialbd.ttf", "ariali.ttf", "arialbi.ttf" },
        ["Calibri"] = new[] { "calibri.ttf", "calibrib.ttf", "calibrii.ttf", "calibriz.ttf" },
        ["Verdana"] = new[] { "verdana.ttf", "verdanab.ttf", "verdanai.ttf", "verdanaz.ttf" },
        ["Georgia"] = new[] { "georgia.ttf", "georgiab.ttf", "georgiai.ttf", "georgiaz.ttf" },
        ["Times New Roman"] = new[] { "times.ttf", "timesbd.ttf", "timesi.ttf", "timesbi.ttf" },
        ["Tahoma"] = new[] { "tahoma.ttf", "tahomabd.ttf", "tahoma.ttf", "tahomabd.ttf" },
        ["Consolas"] = new[] { "consola.ttf", "consolab.ttf", "consolai.ttf", "consolaz.ttf" },
        ["Liberation Sans"] = new[] { "LiberationSans-Regular.ttf", "LiberationSans-Bold.ttf", "LiberationSans-Italic.ttf", "LiberationSans-BoldItalic.ttf" },
        ["Liberation Mono"] = new[] { "LiberationMono-Regular.ttf", "LiberationMono-Bold.ttf", "LiberationMono-Italic.ttf", "LiberationMono-BoldItalic.ttf" },
        ["DejaVu Sans"] = new[] { "DejaVuSans.ttf", "DejaVuSans-Bold.ttf", "DejaVuSans-Oblique.ttf", "DejaVuSans-BoldOblique.ttf" },
        ["Carlito"] = new[] { "Carlito-Regular.ttf", "Carlito-Bold.ttf", "Carlito-Italic.ttf", "Carlito-BoldItalic.ttf" },
    };

    private static readonly Dictionary<string, string[]> Fallbacks = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Segoe UI"] = new[] { "Arial", "Liberation Sans", "DejaVu Sans" },
        ["Calibri"] = new[] { "Carlito", "Arial", "Liberation Sans", "DejaVu Sans" },
        ["Consolas"] = new[] { "Liberation Mono", "DejaVu Sans" },
        ["Verdana"] = new[] { "DejaVu Sans", "Arial", "Liberation Sans" },
        ["Tahoma"] = new[] { "DejaVu Sans", "Arial", "Liberation Sans" },
        ["Arial"] = new[] { "Liberation Sans", "DejaVu Sans" },
        ["Georgia"] = new[] { "Times New Roman", "DejaVu Sans" },
        ["Times New Roman"] = new[] { "DejaVu Sans" },
    };

    private static readonly Lazy<Dictionary<string, string>> FileIndex = new(BuildIndex);

    public static void EnsureRegistered()
    {
        lock (Gate)
        {
            if (_registered) return;
            if (GlobalFontSettings.FontResolver == null) GlobalFontSettings.FontResolver = new SystemFontResolver();
            _registered = true;
        }
    }

    private static Dictionary<string, string> BuildIndex()
    {
        var dirs = new List<string>();
        var win = Environment.GetFolderPath(Environment.SpecialFolder.Fonts);
        if (!string.IsNullOrEmpty(win)) dirs.Add(win);
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (!string.IsNullOrEmpty(local)) dirs.Add(Path.Combine(local, "Microsoft", "Windows", "Fonts"));
        dirs.Add("/usr/share/fonts"); dirs.Add("/usr/local/share/fonts");
        var index = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var dir in dirs.Where(Directory.Exists))
        {
            try
            {
                foreach (var f in Directory.EnumerateFiles(dir, "*.ttf", SearchOption.AllDirectories))
                    index.TryAdd(Path.GetFileName(f), f);
            }
            catch (UnauthorizedAccessException) { }
        }
        return index;
    }

    private static bool Available(string family) =>
        WindowsFiles.TryGetValue(family, out var files) && FileIndex.Value.ContainsKey(files[0]);

    /// <summary>Returns the family to use: the requested one if installed, else the closest fallback.</summary>
    public static string ResolveFamilyName(string family)
    {
        if (Available(family)) return family;
        if (Fallbacks.TryGetValue(family, out var fb)) foreach (var f in fb) if (Available(f)) return f;
        foreach (var f in new[] { "Segoe UI", "Arial", "Liberation Sans", "DejaVu Sans" }) if (Available(f)) return f;
        return family;
    }

    public FontResolverInfo? ResolveTypeface(string familyName, bool bold, bool italic)
    {
        var family = ResolveFamilyName(familyName);
        if (!WindowsFiles.TryGetValue(family, out var files)) return null;
        int idx = (bold ? 1 : 0) + (italic ? 2 : 0);
        if (FileIndex.Value.TryGetValue(files[idx], out var path) && (idx == 0 || files[idx] != files[idx & 1]))
            return new FontResolverInfo(path);
        // Simulate missing styles from the closest available face.
        if (bold && FileIndex.Value.TryGetValue(files[1], out var b)) return new FontResolverInfo(b, false, italic);
        if (FileIndex.Value.TryGetValue(files[0], out var r)) return new FontResolverInfo(r, bold, italic);
        return null;
    }

    public byte[]? GetFont(string faceName) => File.Exists(faceName) ? File.ReadAllBytes(faceName) : null;
}
