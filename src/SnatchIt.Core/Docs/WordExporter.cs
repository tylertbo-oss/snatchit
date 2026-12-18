using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Wordprocessing;
using SnatchIt.Core.Imaging;
using A = DocumentFormat.OpenXml.Drawing;
using DW = DocumentFormat.OpenXml.Drawing.Wordprocessing;
using PIC = DocumentFormat.OpenXml.Drawing.Pictures;

namespace SnatchIt.Core.Docs;

/// <summary>Exports a procedure to a native .docx (OpenXML) with real styles, headers/footers and page numbers.</summary>
public sealed class WordExporter : IInstructionExporter
{
    public ExportFormat Format => ExportFormat.Word;
    public string Extension => ".docx";

    private const int PageWidthTwips = 12240, PageHeightTwips = 15840, MarginTwips = 1440;
    private const long EmuPerTwip = 635;
    private const long EmuPerPixel96 = 9525;

    private uint _drawingId = 1;
    private int _numInstance = 10;
    private NumberingDefinitionsPart _numbering = null!;
    private string _accent = "0F6CBD";

    public void Export(InstructionDocument doc, DocumentTemplate t, string outputPath)
    {
        _accent = Geometry.ArgbColor.TryParse(t.AccentColor, out var c) ? c.ToRgbHex().TrimStart('#') : "0F6CBD";
        string tmp = outputPath + ".tmp";
        using (var word = WordprocessingDocument.Create(tmp, WordprocessingDocumentType.Document))
        {
            word.PackageProperties.Title = doc.Title;
            word.PackageProperties.Creator = doc.Author;
            word.PackageProperties.Subject = doc.Subtitle;
            word.PackageProperties.Created = DateTime.UtcNow;

            var main = word.AddMainDocumentPart();
            main.Document = new Document(new Body());
            var body = main.Document.Body!;
            AddStyles(main, t);
            AddNumbering(main);
            AddSettings(main, t);

            // Header / footer (not on the title page when there is one).
            var headerPart = main.AddNewPart<HeaderPart>();
            headerPart.Header = new Header(Para(t.Expand(t.HeaderText, doc), "Header"));
            var footerPart = main.AddNewPart<FooterPart>();
            footerPart.Footer = BuildFooter(t.Expand(t.FooterText, doc));
            string? firstHeaderId = null, firstFooterId = null;
            if (t.IncludeTitlePage)
            {
                var fh = main.AddNewPart<HeaderPart>(); fh.Header = new Header(new Paragraph());
                var ff = main.AddNewPart<FooterPart>(); ff.Footer = new Footer(new Paragraph());
                firstHeaderId = main.GetIdOfPart(fh); firstFooterId = main.GetIdOfPart(ff);
            }

            if (t.IncludeTitlePage) AddTitlePage(body, doc, t, main);
            else
            {
                if (!string.IsNullOrWhiteSpace(t.ClassificationLabel)) body.Append(Para(t.ClassificationLabel.ToUpperInvariant(), "Classification"));
                body.Append(Para(doc.Title, "Title"));
                if (!string.IsNullOrWhiteSpace(doc.Subtitle)) body.Append(Para(doc.Subtitle, "Subtitle"));
                if (t.IncludeDocumentInfo) body.Append(InfoTable(doc));
            }

            if (t.IncludeTableOfContents && doc.Steps.Count > 0) AddToc(body, doc.Steps.Select((st, i) => t.FormatStepHeading(i + 1, st.Title)).ToList());

            AddSection(body, t.IncludePurpose, t.PurposeHeading, doc.Purpose);
            AddSection(body, t.IncludeScope, t.ScopeHeading, doc.Scope);
            if (t.IncludePrerequisites && doc.Prerequisites.Any(p => !string.IsNullOrWhiteSpace(p)))
            {
                body.Append(Para(t.PrerequisitesHeading, "Heading1"));
                foreach (var p in doc.Prerequisites.Where(p => !string.IsNullOrWhiteSpace(p)))
                    body.Append(ListPara(InlineMarkup.ParseRuns(p), 1));
            }
            if (!string.IsNullOrWhiteSpace(doc.Introduction)) AppendBlocks(body, doc.Introduction);

            if (doc.Steps.Count > 0) body.Append(Para(t.ProcedureHeading, "Heading1"));
            for (int i = 0; i < doc.Steps.Count; i++)
            {
                var s = doc.Steps[i];
                var heading = Para(t.FormatStepHeading(i + 1, s.Title), "Heading2");
                if (t.PageBreakBetweenSteps && i > 0)
                    heading.ParagraphProperties!.Append(new PageBreakBefore());
                body.Append(heading);
                if (t.IncludeStepContext)
                {
                    var ctx = InstructionExporters.StepContext(s);
                    if (ctx.Length > 0) body.Append(Para(ctx, "StepContext"));
                }
                int before = body.ChildElements.Count;
                if (!string.IsNullOrWhiteSpace(s.Description)) AppendBlocks(body, s.Description);
                if (s.ExportImage is { } png && PngCodec.IsPng(png))
                {
                    // Keep the step's text on the same page as its screenshot.
                    foreach (var para in body.ChildElements.Skip(before).OfType<Paragraph>())
                    {
                        var pp = para.ParagraphProperties ??= new ParagraphProperties();
                        if (pp.KeepNext == null)
                        {
                            if (pp.ParagraphStyleId != null) pp.InsertAfter(new KeepNext(), pp.ParagraphStyleId);
                            else pp.PrependChild(new KeepNext());
                        }
                    }
                    body.Append(ImageParagraph(main, png, t, $"Step {i + 1}"));
                }
                if (s.CalloutKind != StepCalloutKind.None && !string.IsNullOrWhiteSpace(s.CalloutText))
                    body.Append(Callout(s.CalloutKind, s.CalloutText));
            }
            if (!string.IsNullOrWhiteSpace(doc.Conclusion)) AppendBlocks(body, doc.Conclusion);

            if (t.IncludeRevisionHistory && doc.Revisions.Count > 0)
            {
                body.Append(Para(t.RevisionHeading, "Heading1"));
                body.Append(RevisionTable(doc));
            }

            var sect = new SectionProperties(
                new HeaderReference { Type = HeaderFooterValues.Default, Id = main.GetIdOfPart(headerPart) },
                new FooterReference { Type = HeaderFooterValues.Default, Id = main.GetIdOfPart(footerPart) });
            if (firstHeaderId != null)
            {
                sect.Append(new HeaderReference { Type = HeaderFooterValues.First, Id = firstHeaderId });
                sect.Append(new FooterReference { Type = HeaderFooterValues.First, Id = firstFooterId });
            }
            sect.Append(new PageSize { Width = PageWidthTwips, Height = PageHeightTwips });
            sect.Append(new PageMargin { Top = MarginTwips, Bottom = MarginTwips, Left = (uint)MarginTwips, Right = (uint)MarginTwips, Header = 720, Footer = 720, Gutter = 0 });
            if (firstHeaderId != null) sect.Append(new TitlePage());
            body.Append(sect);
            main.Document.Save();
        }
        File.Move(tmp, outputPath, overwrite: true);
    }

    // ------------------------------------------------------------ building blocks

    private static Paragraph Para(string text, string style)
    {
        var p = new Paragraph(new ParagraphProperties(new ParagraphStyleId { Val = style }));
        if (text.Length > 0) p.Append(TextRun(text));
        return p;
    }

    private static Run TextRun(string text, bool bold = false, bool italic = false, bool code = false)
    {
        var rp = new RunProperties();
        if (code) { rp.Append(new RunStyle { Val = "InlineCode" }); }
        if (bold) rp.Append(new Bold());
        if (italic) rp.Append(new Italic());
        var run = new Run();
        if (rp.HasChildren) run.Append(rp);
        run.Append(new Text(text) { Space = SpaceProcessingModeValues.Preserve });
        return run;
    }

    private static Paragraph RunsPara(IEnumerable<TextRun> runs, string style)
    {
        var p = new Paragraph(new ParagraphProperties(new ParagraphStyleId { Val = style }));
        foreach (var r in runs) p.Append(TextRun(r.Text, r.Bold, r.Italic, r.Code));
        return p;
    }

    private static Paragraph ListPara(IEnumerable<TextRun> runs, int numId)
    {
        var p = new Paragraph(new ParagraphProperties(
            new ParagraphStyleId { Val = "ListParagraph" },
            new NumberingProperties(new NumberingLevelReference { Val = 0 }, new NumberingId { Val = numId })));
        foreach (var r in runs) p.Append(TextRun(r.Text, r.Bold, r.Italic, r.Code));
        return p;
    }

    private void AppendBlocks(Body body, string text)
    {
        int? currentNumbered = null;
        foreach (var b in InlineMarkup.ParseBlocks(text))
        {
            switch (b.Kind)
            {
                case BlockKind.Bullet: body.Append(ListPara(b.Runs, 1)); currentNumbered = null; break;
                case BlockKind.Numbered:
                    currentNumbered ??= NewNumberedList();
                    body.Append(ListPara(b.Runs, currentNumbered.Value)); break;
                default: body.Append(RunsPara(b.Runs, "Normal")); currentNumbered = null; break;
            }
        }
    }

    private void AddSection(Body body, bool include, string heading, string text)
    {
        if (!include || string.IsNullOrWhiteSpace(text)) return;
        body.Append(Para(heading, "Heading1"));
        AppendBlocks(body, text);
    }

    private Paragraph Callout(StepCalloutKind kind, string text)
    {
        string color = kind switch { StepCalloutKind.Warning => "C4314B", StepCalloutKind.Tip => "107C41", _ => "0F6CBD" };
        var p = new Paragraph(new ParagraphProperties(
            new ParagraphStyleId { Val = "Callout" },
            new ParagraphBorders(new LeftBorder { Val = BorderValues.Single, Size = 24, Color = color, Space = 8 }),
            new Shading { Val = ShadingPatternValues.Clear, Fill = "F3F4F6", Color = "auto" }));
        p.Append(TextRun(InstructionExporters.CalloutLabel(kind) + ": ", bold: true));
        foreach (var r in InlineMarkup.ParseRuns(text)) p.Append(TextRun(r.Text, r.Bold, r.Italic, r.Code));
        return p;
    }

    private void AddTitlePage(Body body, InstructionDocument doc, DocumentTemplate t, MainDocumentPart main)
    {
        for (int i = 0; i < 6; i++) body.Append(new Paragraph());
        if (t.LogoPath != null && File.Exists(t.LogoPath))
        {
            var logo = File.ReadAllBytes(t.LogoPath);
            if (PngCodec.IsPng(logo)) body.Append(ImageParagraph(main, logo, t, "Logo", maxWidthEmu: 2286000, maxHeightEmu: 914400));
        }
        if (!string.IsNullOrWhiteSpace(t.ClassificationLabel)) body.Append(Para(t.ClassificationLabel.ToUpperInvariant(), "Classification"));
        body.Append(Para(doc.Title, "Title"));
        if (!string.IsNullOrWhiteSpace(doc.Subtitle)) body.Append(Para(doc.Subtitle, "Subtitle"));
        if (t.IncludeDocumentInfo) body.Append(InfoTable(doc));
        body.Append(new Paragraph(new Run(new Break { Type = BreakValues.Page })));
    }

    private Table InfoTable(InstructionDocument doc)
    {
        var rows = new List<(string, string)>();
        void Add(string k, string? v) { if (!string.IsNullOrWhiteSpace(v)) rows.Add((k, v!)); }
        Add("Document ID", doc.DocumentId); Add("Version", doc.Version); Add("Author", doc.Author); Add("Company", doc.Company);
        Add("Audience", doc.Audience); Add("Last updated", doc.ModifiedUtc.ToLocalTime().ToString("MMMM d, yyyy", System.Globalization.CultureInfo.InvariantCulture));
        var table = new Table(new TableProperties(
            new TableWidth { Width = "0", Type = TableWidthUnitValues.Auto },
            new TableBorders(new TopBorder { Val = BorderValues.None }, new LeftBorder { Val = BorderValues.None },
                new BottomBorder { Val = BorderValues.None }, new RightBorder { Val = BorderValues.None },
                new InsideHorizontalBorder { Val = BorderValues.None }, new InsideVerticalBorder { Val = BorderValues.None })),
            new TableGrid(new GridColumn { Width = "2200" }, new GridColumn { Width = "6000" }));
        foreach (var (k, v) in rows)
        {
            table.Append(new TableRow(
                Cell(k, 2200, bold: true, color: "5F6068"),
                Cell(v, 6000)));
        }
        return table;
    }

    private static TableCell Cell(string text, int widthTwips, bool bold = false, string? color = null, string? fill = null)
    {
        var rp = new RunProperties();
        if (bold) rp.Append(new Bold());
        if (color != null) rp.Append(new Color { Val = color });
        var run = new Run();
        if (rp.HasChildren) run.Append(rp);
        run.Append(new Text(text) { Space = SpaceProcessingModeValues.Preserve });
        var tcp = new TableCellProperties(new TableCellWidth { Width = widthTwips.ToString(), Type = TableWidthUnitValues.Dxa });
        if (fill != null) tcp.Append(new Shading { Val = ShadingPatternValues.Clear, Fill = fill, Color = "auto" });
        return new TableCell(tcp, new Paragraph(new ParagraphProperties(new ParagraphStyleId { Val = "TableText" }), run));
    }

    private Table RevisionTable(InstructionDocument doc)
    {
        var border = new TableBorders(
            new TopBorder { Val = BorderValues.Single, Size = 4, Color = "D0D0D7" }, new LeftBorder { Val = BorderValues.Single, Size = 4, Color = "D0D0D7" },
            new BottomBorder { Val = BorderValues.Single, Size = 4, Color = "D0D0D7" }, new RightBorder { Val = BorderValues.Single, Size = 4, Color = "D0D0D7" },
            new InsideHorizontalBorder { Val = BorderValues.Single, Size = 4, Color = "D0D0D7" }, new InsideVerticalBorder { Val = BorderValues.Single, Size = 4, Color = "D0D0D7" });
        var table = new Table(new TableProperties(new TableWidth { Width = "5000", Type = TableWidthUnitValues.Pct }, border),
            new TableGrid(new GridColumn { Width = "1200" }, new GridColumn { Width = "1500" }, new GridColumn { Width = "2000" }, new GridColumn { Width = "4660" }));
        table.Append(new TableRow(new TableRowProperties(new TableHeader()),
            Cell("Version", 1200, true, fill: "F3F4F6"), Cell("Date", 1500, true, fill: "F3F4F6"), Cell("Author", 2000, true, fill: "F3F4F6"), Cell("Changes", 4660, true, fill: "F3F4F6")));
        foreach (var r in doc.Revisions)
            table.Append(new TableRow(Cell(r.Version, 1200), Cell(r.Date.ToString("yyyy-MM-dd"), 1500), Cell(r.Author, 2000), Cell(r.Changes, 4660)));
        return table;
    }

    /// <summary>
    /// Writes a real TOC field. Its cached result already lists the steps, so the table reads correctly
    /// before Word refreshes it (Word updates page numbers on open because UpdateFieldsOnOpen is set).
    /// </summary>
    private static void AddToc(Body body, IReadOnlyList<string> headings)
    {
        body.Append(Para("Contents", "TOCHeading"));
        for (int i = 0; i < headings.Count; i++)
        {
            var p = new Paragraph(new ParagraphProperties(new ParagraphStyleId { Val = "TOC2" }));
            if (i == 0)
            {
                p.Append(new Run(new FieldChar { FieldCharType = FieldCharValues.Begin, Dirty = true }));
                p.Append(new Run(new FieldCode(" TOC \\o \"2-2\" \\h \\z \\u ") { Space = SpaceProcessingModeValues.Preserve }));
                p.Append(new Run(new FieldChar { FieldCharType = FieldCharValues.Separate }));
            }
            p.Append(new Run(new Text(headings[i]) { Space = SpaceProcessingModeValues.Preserve }));
            if (i == headings.Count - 1) p.Append(new Run(new FieldChar { FieldCharType = FieldCharValues.End }));
            body.Append(p);
        }
        body.Append(new Paragraph(new Run(new Break { Type = BreakValues.Page })));
    }

    private static Footer BuildFooter(string text)
    {
        var p = new Paragraph(new ParagraphProperties(new ParagraphStyleId { Val = "Footer" },
            new Tabs(new TabStop { Val = TabStopValues.Right, Position = PageWidthTwips - 2 * MarginTwips })));
        if (text.Length > 0) p.Append(new Run(new Text(text) { Space = SpaceProcessingModeValues.Preserve }));
        p.Append(new Run(new TabChar()));
        p.Append(new Run(new Text("Page ") { Space = SpaceProcessingModeValues.Preserve }));
        AppendField(p, "PAGE");
        p.Append(new Run(new Text(" of ") { Space = SpaceProcessingModeValues.Preserve }));
        AppendField(p, "NUMPAGES");
        return new Footer(p);
    }

    private static void AppendField(Paragraph p, string code)
    {
        p.Append(new Run(new FieldChar { FieldCharType = FieldCharValues.Begin }));
        p.Append(new Run(new FieldCode($" {code} ") { Space = SpaceProcessingModeValues.Preserve }));
        p.Append(new Run(new FieldChar { FieldCharType = FieldCharValues.Separate }));
        p.Append(new Run(new Text("1")));
        p.Append(new Run(new FieldChar { FieldCharType = FieldCharValues.End }));
    }

    private Paragraph ImageParagraph(MainDocumentPart main, byte[] png, DocumentTemplate t, string name, long? maxWidthEmu = null, long? maxHeightEmu = null)
    {
        var (w, h) = PngCodec.ReadSize(png);
        var part = main.AddImagePart(ImagePartType.Png);
        using (var ms = new MemoryStream(png)) part.FeedData(ms);
        string relId = main.GetIdOfPart(part);

        long textWidthEmu = (PageWidthTwips - 2 * MarginTwips) * EmuPerTwip;
        long maxW = maxWidthEmu ?? (long)(textWidthEmu * Math.Clamp(t.ImageWidthRatio, 0.3, 1.0));
        long maxH = maxHeightEmu ?? (long)(8.3 * 914400);
        long cx = w * EmuPerPixel96, cy = h * EmuPerPixel96;
        double scale = Math.Min(1.0, Math.Min((double)maxW / cx, (double)maxH / cy));
        cx = (long)(cx * scale); cy = (long)(cy * scale);
        uint id = _drawingId++;

        var picProps = new PIC.ShapeProperties(
            new A.Transform2D(new A.Offset { X = 0L, Y = 0L }, new A.Extents { Cx = cx, Cy = cy }),
            new A.PresetGeometry(new A.AdjustValueList()) { Preset = A.ShapeTypeValues.Rectangle });
        if (t.ImageBorder)
            picProps.Append(new A.Outline(new A.SolidFill(new A.RgbColorModelHex { Val = "D0D0D7" })) { Width = 9525 });

        var inline = new DW.Inline(
            new DW.Extent { Cx = cx, Cy = cy },
            new DW.EffectExtent { LeftEdge = 0L, TopEdge = 0L, RightEdge = 0L, BottomEdge = 0L },
            new DW.DocProperties { Id = id, Name = $"{name} {id}" },
            new DW.NonVisualGraphicFrameDrawingProperties(new A.GraphicFrameLocks { NoChangeAspect = true }),
            new A.Graphic(new A.GraphicData(
                new PIC.Picture(
                    new PIC.NonVisualPictureProperties(
                        new PIC.NonVisualDrawingProperties { Id = 0U, Name = $"image{id}.png" },
                        new PIC.NonVisualPictureDrawingProperties()),
                    new PIC.BlipFill(new A.Blip { Embed = relId, CompressionState = A.BlipCompressionValues.Print }, new A.Stretch(new A.FillRectangle())),
                    picProps)) { Uri = "http://schemas.openxmlformats.org/drawingml/2006/picture" }))
        { DistanceFromTop = 0U, DistanceFromBottom = 0U, DistanceFromLeft = 0U, DistanceFromRight = 0U };

        return new Paragraph(new ParagraphProperties(new ParagraphStyleId { Val = "Figure" }), new Run(new Drawing(inline)));
    }

    // ------------------------------------------------------------ parts

    private void AddStyles(MainDocumentPart main, DocumentTemplate t)
    {
        var part = main.AddNewPart<StyleDefinitionsPart>();
        string font = t.FontFamily;
        int sz = (int)Math.Round(t.BaseFontSize * 2);
        var styles = new Styles(
            new DocDefaults(
                new RunPropertiesDefault(new RunPropertiesBaseStyle(
                    new RunFonts { Ascii = font, HighAnsi = font, ComplexScript = font, EastAsia = font },
                    new Color { Val = "1B1B1F" },
                    new FontSize { Val = sz.ToString() }, new FontSizeComplexScript { Val = sz.ToString() })),
                new ParagraphPropertiesDefault(new ParagraphPropertiesBaseStyle(
                    new SpacingBetweenLines { After = "120", Line = "276", LineRule = LineSpacingRuleValues.Auto }))));

        styles.Append(PStyle("Normal", "Normal", isDefault: true));
        styles.Append(PStyle("Title", "Title", runProps: new RunProperties(new Bold(), new Color { Val = "1B1B1F" }, new FontSize { Val = "56" }),
            paraProps: new StyleParagraphProperties(new SpacingBetweenLines { After = "120" })));
        styles.Append(PStyle("Subtitle", "Subtitle", runProps: new RunProperties(new Color { Val = "5F6068" }, new FontSize { Val = "30" }),
            paraProps: new StyleParagraphProperties(new SpacingBetweenLines { After = "360" })));
        styles.Append(PStyle("Classification", "Classification", runProps: new RunProperties(new Bold(), new Color { Val = _accent }, new Spacing { Val = 20 }, new FontSize { Val = "18" })));
        styles.Append(PStyle("Heading1", "heading 1", next: "Normal", runProps: new RunProperties(new Bold(), new Color { Val = _accent }, new FontSize { Val = "32" }),
            paraProps: new StyleParagraphProperties(new KeepNext(), new SpacingBetweenLines { Before = "360", After = "120" }, new OutlineLevel { Val = 0 })));
        styles.Append(PStyle("Heading2", "heading 2", next: "Normal", runProps: new RunProperties(new Bold(), new Color { Val = "1B1B1F" }, new FontSize { Val = "26" }),
            paraProps: new StyleParagraphProperties(new KeepNext(), new KeepLines(),
                new ParagraphBorders(new BottomBorder { Val = BorderValues.Single, Size = 4, Color = "E3E3E8", Space = 4 }),
                new SpacingBetweenLines { Before = "320", After = "100" }, new OutlineLevel { Val = 1 })));
        styles.Append(PStyle("TOCHeading", "TOC Heading", runProps: new RunProperties(new Bold(), new Color { Val = _accent }, new FontSize { Val = "32" })));
        styles.Append(PStyle("TOC2", "toc 2", paraProps: new StyleParagraphProperties(
            new Tabs(new TabStop { Val = TabStopValues.Right, Leader = TabStopLeaderCharValues.Dot, Position = 9350 }),
            new SpacingBetweenLines { After = "60" })));
        styles.Append(PStyle("StepContext", "Step Context", runProps: new RunProperties(new Italic(), new Color { Val = "5F6068" }, new FontSize { Val = "18" }),
            paraProps: new StyleParagraphProperties(new KeepNext())));
        styles.Append(PStyle("ListParagraph", "List Paragraph", paraProps: new StyleParagraphProperties(new SpacingBetweenLines { After = "60" }, new Indentation { Left = "720" })));
        styles.Append(PStyle("Figure", "Figure", paraProps: new StyleParagraphProperties(new KeepLines(), new SpacingBetweenLines { Before = "120", After = "200" })));
        styles.Append(PStyle("Callout", "Callout", paraProps: new StyleParagraphProperties(new SpacingBetweenLines { Before = "60", After = "200" }, new Indentation { Left = "180", Right = "180" })));
        styles.Append(PStyle("TableText", "Table Text", paraProps: new StyleParagraphProperties(new SpacingBetweenLines { After = "40" })));
        styles.Append(PStyle("Header", "header", runProps: new RunProperties(new Color { Val = "5F6068" }, new FontSize { Val = "17" })));
        styles.Append(PStyle("Footer", "footer", runProps: new RunProperties(new Color { Val = "5F6068" }, new FontSize { Val = "17" })));
        styles.Append(new Style(new StyleName { Val = "Inline Code" },
            new StyleRunProperties(new RunFonts { Ascii = "Consolas", HighAnsi = "Consolas" }, new Shading { Val = ShadingPatternValues.Clear, Fill = "F3F4F6", Color = "auto" }))
        { Type = StyleValues.Character, StyleId = "InlineCode" });
        part.Styles = styles;
    }

    private static Style PStyle(string id, string name, bool isDefault = false, string? next = null, RunProperties? runProps = null, StyleParagraphProperties? paraProps = null)
    {
        var s = new Style { Type = StyleValues.Paragraph, StyleId = id, Default = isDefault ? true : null };
        s.Append(new StyleName { Val = name });
        if (id != "Normal") s.Append(new BasedOn { Val = "Normal" });
        if (next != null) s.Append(new NextParagraphStyle { Val = next });
        s.Append(new PrimaryStyle());
        if (paraProps != null) s.Append(paraProps);
        if (runProps != null)
        {
            var srp = new StyleRunProperties();
            foreach (var child in runProps.ChildElements) srp.Append(child.CloneNode(true));
            s.Append(srp);
        }
        return s;
    }

    private void AddNumbering(MainDocumentPart main)
    {
        _numbering = main.AddNewPart<NumberingDefinitionsPart>();
        var bullet = new AbstractNum(new Level(
            new NumberingFormat { Val = NumberFormatValues.Bullet }, new LevelText { Val = "•" },
            new LevelJustification { Val = LevelJustificationValues.Left },
            new PreviousParagraphProperties(new Indentation { Left = "720", Hanging = "360" })) { LevelIndex = 0 }) { AbstractNumberId = 1 };
        var decimalList = new AbstractNum(new Level(
            new StartNumberingValue { Val = 1 }, new NumberingFormat { Val = NumberFormatValues.Decimal }, new LevelText { Val = "%1." },
            new LevelJustification { Val = LevelJustificationValues.Left },
            new PreviousParagraphProperties(new Indentation { Left = "720", Hanging = "360" })) { LevelIndex = 0 }) { AbstractNumberId = 2 };
        _numbering.Numbering = new Numbering(bullet, decimalList,
            new NumberingInstance(new AbstractNumId { Val = 1 }) { NumberID = 1 });
    }

    private int NewNumberedList()
    {
        int id = _numInstance++;
        _numbering.Numbering!.Append(new NumberingInstance(new AbstractNumId { Val = 2 },
            new LevelOverride(new StartOverrideNumberingValue { Val = 1 }) { LevelIndex = 0 }) { NumberID = id });
        return id;
    }

    private static void AddSettings(MainDocumentPart main, DocumentTemplate t)
    {
        var part = main.AddNewPart<DocumentSettingsPart>();
        var settings = new DocumentFormat.OpenXml.Wordprocessing.Settings();
        if (t.IncludeTableOfContents) settings.Append(new UpdateFieldsOnOpen { Val = true });
        settings.Append(new Compatibility(new CompatibilitySetting
        {
            Name = CompatSettingNameValues.CompatibilityMode, Uri = "http://schemas.microsoft.com/office/word", Val = "15",
        }));
        part.Settings = settings;
    }
}
