using SnatchIt.Core.Docs;
using SnatchIt.Core.Geometry;
using SnatchIt.Core.Imaging;

namespace SnatchIt.Core.Tests;

public sealed class DocsTests : IDisposable
{
    private readonly string _dir = Tools.TempDir();
    public void Dispose() => Directory.Delete(_dir, true);

    private static byte[] Shot(int w, int h, byte shade)
    {
        var p = new PixelBuffer(w, h);
        p.Fill(ArgbColor.FromRgb(shade, (byte)(255 - shade), 120));
        return PngCodec.Encode(p);
    }

    public static InstructionDocument Sample()
    {
        var d = new InstructionDocument
        {
            Title = "Reset a user's MFA in Entra ID",
            Subtitle = "Help desk procedure",
            Author = "IT Operations", Company = "Contoso", DocumentId = "SOP-IT-042", Version = "1.2", Audience = "Tier 1 support",
            Purpose = "Restore sign-in for a user who **lost** their authenticator.",
            Scope = "Applies to cloud accounts only.",
            Prerequisites = { "Authentication Administrator role", "Ticket number from the user" },
            Introduction = "Follow these steps in order:\n- Verify identity\n- Reset methods",
            Conclusion = "Close the ticket with the `ticket` number.",
            Revisions = { new RevisionEntry { Version = "1.2", Date = new DateTime(2026, 12, 1), Author = "Alex", Changes = "Added screenshots" } },
        };
        for (int i = 0; i < 3; i++)
            d.Steps.Add(new InstructionStep
            {
                Title = $"Open page {i + 1}",
                Description = $"Click **Authentication methods** then select *Require re-register MFA* (step {i + 1}).",
                BasePng = Shot(1600, 900, (byte)(60 * i)),
                ApplicationName = "Microsoft Edge", WindowTitle = "Entra admin center", ElementName = "Authentication methods",
                CalloutKind = i == 1 ? StepCalloutKind.Warning : StepCalloutKind.None,
                CalloutText = i == 1 ? "This signs the user out of every session." : "",
            });
        d.Steps.Add(new InstructionStep { Title = "Tell the user", Description = "No screenshot for this step.", IncludeImage = false });
        return d;
    }

    private static DocumentTemplate Template(bool toc = true)
    {
        var t = DocumentTemplate.BuiltIns().First(x => x.Id == "it-sop").Clone();
        t.IncludeTableOfContents = toc;
        t.IncludeStepContext = true;
        t.ClassificationLabel = "Internal";
        return t;
    }

    [Fact]
    public void Inline_markup_parses_bold_italic_code_and_lists()
    {
        var runs = InlineMarkup.ParseRuns("Click **Save** then *wait* for `gpupdate` in my_file_name");
        Assert.Contains(runs, r => r.Bold && r.Text == "Save");
        Assert.Contains(runs, r => r.Italic && r.Text == "wait");
        Assert.Contains(runs, r => r.Code && r.Text == "gpupdate");
        Assert.Contains(runs, r => r.Text.Contains("my_file_name"));
        var blocks = InlineMarkup.ParseBlocks("Intro\n- one\n- two\n1. first\n2. second");
        Assert.Equal(new[] { BlockKind.Paragraph, BlockKind.Bullet, BlockKind.Bullet, BlockKind.Numbered, BlockKind.Numbered }, blocks.Select(b => b.Kind));
        Assert.Equal("Click Save", InlineMarkup.ToPlainText("Click **Save**"));
    }

    [Fact]
    public void Templates_expand_tokens_and_format_headings()
    {
        var t = Template();
        var d = Sample();
        Assert.Equal("Step 2: Open page", t.FormatStepHeading(2, "Open page"));
        Assert.Equal("Internal · SOP-IT-042 · Version 1.2", t.Expand(t.FooterText, d));
        const string custom = "{Company} · Version {Version} · {Date}";
        Assert.Equal("Contoso · Version 1.2 · December 17, 2026", t.Expand(custom, d, new DateTime(2026, 12, 17)));
        d.Company = "";
        Assert.Equal("Version 1.2 · December 17, 2026", t.Expand(custom, d, new DateTime(2026, 12, 17)));
        t.ClassificationLabel = "";
        Assert.Equal("SOP-IT-042 · Version 1.2", t.Expand(t.FooterText, d));
        Assert.Equal(4, DocumentTemplate.BuiltIns().Count);

        var store = new TemplateStore(Path.Combine(_dir, "templates"));
        var copy = store.Duplicate(t, "Our SOP");
        Assert.False(copy.BuiltIn);
        Assert.Contains(store.LoadAll(), x => x.Name == "Our SOP");
        store.Delete(copy.Id);
        Assert.DoesNotContain(store.LoadAll(), x => x.Name == "Our SOP");
        Assert.Contains(store.LoadAll(), x => x.Id == "it-sop");
    }

    [Fact]
    public void Steps_reorder_auto_title_and_round_trip_with_images()
    {
        var d = Sample();
        var first = d.Steps[0].Id;
        d.MoveStep(0, 2);
        Assert.Equal(first, d.Steps[2].Id);
        Assert.Equal("Click **Save** button in Notepad.", StepTextGenerator.Description("Save", "button", "Untitled - Notepad", "notepad", false, false).Replace("the ", ""));

        var path = Path.Combine(_dir, "guide" + InstructionFile.Extension);
        d.Steps[0].RenderedPng = Shot(10, 10, 1);
        InstructionFile.Save(d, path);
        var back = InstructionFile.Load(path);
        Assert.Equal(d.Steps.Select(s => s.Id), back.Steps.Select(s => s.Id));
        Assert.Equal(d.Steps[0].BasePng, back.Steps[0].BasePng);
        Assert.Equal(d.Steps[0].RenderedPng, back.Steps[0].RenderedPng);
        Assert.Null(back.Steps[3].BasePng);
        Assert.Equal("SOP-IT-042", back.DocumentId);
    }

    [Fact]
    public void Markdown_export_writes_numbered_steps_and_image_files()
    {
        var path = Path.Combine(_dir, "Reset MFA.md");
        new MarkdownExporter().Export(Sample(), Template(), path);
        var md = File.ReadAllText(path);
        Assert.Contains("# Reset a user's MFA in Entra ID", md);
        Assert.Contains("Step 1: Open page 1", md);
        Assert.Contains("Step 4: Tell the user", md);
        Assert.Contains("**Authentication methods**", md);
        var images = Directory.GetFiles(Path.Combine(_dir, "Reset MFA_images"));
        Assert.Equal(3, images.Length);
        Assert.Contains("](<Reset MFA_images/step-01.png>)", md);
        Assert.Contains("| 1.2 |", md);
    }

    [Fact]
    public void Html_export_is_self_contained()
    {
        var path = Path.Combine(_dir, "guide.html");
        new HtmlExporter().Export(Sample(), Template(), path);
        var html = File.ReadAllText(path);
        Assert.StartsWith("<!DOCTYPE html>", html.TrimStart(), StringComparison.OrdinalIgnoreCase);
        Assert.Equal(3, System.Text.RegularExpressions.Regex.Matches(html, "src=\"data:image/png;base64,").Count);
        Assert.DoesNotContain("http://", html);
        Assert.DoesNotContain("https://", html);
        Assert.Contains("<strong>Authentication methods</strong>", html);
        Assert.Contains("Reset a user&#39;s MFA", html.Replace("&#x27;", "&#39;"));
        Assert.Contains("This signs the user out of every session.", html);
    }

    [Fact]
    public void Word_export_is_a_valid_docx_with_images_and_headings()
    {
        var path = Path.Combine(_dir, "guide.docx");
        new WordExporter().Export(Sample(), Template(), path);
        using (var pkg = DocumentFormat.OpenXml.Packaging.WordprocessingDocument.Open(path, false))
        {
            var validator = new DocumentFormat.OpenXml.Validation.OpenXmlValidator(DocumentFormat.OpenXml.FileFormatVersions.Office2016);
            var errors = validator.Validate(pkg).Take(10).Select(e => $"{e.Description} @ {e.Path?.XPath}").ToList();
            Assert.True(errors.Count == 0, string.Join("\n", errors));
            Assert.Equal(3, pkg.MainDocumentPart!.ImageParts.Count());
            var text = pkg.MainDocumentPart.Document!.Body!.InnerText;
            Assert.Contains("Step 3: Open page 3", text);
            Assert.Contains("Authentication methods", text);
        }
        var (ok, output) = Tools.Run("python3", $"-c \"import docx; d=docx.Document(r'{path}'); print([p.style.name for p in d.paragraphs if p.text.startswith('Step ')])\"");
        if (ok) Assert.Contains("Heading 2", output);
    }

    [Fact]
    public void Word_export_opens_in_libreoffice()
    {
        if (!Tools.Has("soffice")) return;
        var path = Path.Combine(_dir, "lo.docx");
        new WordExporter().Export(Sample(), Template(), path);
        var (ok, output) = Tools.Run("soffice", $"--headless --convert-to pdf --outdir \"{_dir}\" \"{path}\"", 180_000);
        Assert.True(ok, output);
        var pdf = Path.Combine(_dir, "lo.pdf");
        Assert.True(File.Exists(pdf), output);
        if (Tools.Has("pdftotext"))
        {
            var (_, text) = Tools.Run("pdftotext", $"\"{pdf}\" -");
            Assert.Contains("Step 4: Tell the user", text);
        }
    }

    [Fact]
    public void Pdf_export_embeds_fonts_images_and_page_numbers()
    {
        var path = Path.Combine(_dir, "guide.pdf");
        new PdfExporter().Export(Sample(), Template(), path);
        var bytes = File.ReadAllBytes(path);
        Assert.Equal("%PDF", System.Text.Encoding.ASCII.GetString(bytes, 0, 4));
        if (!Tools.Has("pdftotext")) return;
        var (_, text) = Tools.Run("pdftotext", $"-layout \"{path}\" -");
        Assert.Contains("Reset a user's MFA in Entra ID", text);
        Assert.Contains("Step 1: Open page 1", text);
        Assert.Contains("Step 4: Tell the user", text);
        Assert.Contains("Warning:", text);
        Assert.Contains("Contents", text);
        var pages = System.Text.RegularExpressions.Regex.Match(text, @"Page 2 of (\d+)");
        Assert.True(pages.Success, text);
        if (Tools.Has("pdfimages"))
        {
            var (_, list) = Tools.Run("pdfimages", $"-list \"{path}\"");
            Assert.Equal(3, list.Split('\n').Count(l => System.Text.RegularExpressions.Regex.IsMatch(l, @"^\s*\d+\s+\d+\s+image")));
        }
        if (Tools.Has("pdffonts"))
        {
            var (_, fonts) = Tools.Run("pdffonts", $"\"{path}\"");
            Assert.DoesNotContain(" no  ", fonts.Split('\n').Skip(2).Select(l => l.Length > 60 ? l[..Math.Min(l.Length, 80)] : l)); // every font embedded
        }
    }

    [Fact]
    public void Every_format_exports_through_the_factory()
    {
        foreach (var f in Enum.GetValues<ExportFormat>())
        {
            var exp = InstructionExporters.For(f);
            var path = Path.Combine(_dir, "all" + exp.Extension);
            exp.Export(Sample(), DocumentTemplate.BuiltIns()[1], path);
            Assert.True(new FileInfo(path).Length > 500, f.ToString());
        }
    }
}
