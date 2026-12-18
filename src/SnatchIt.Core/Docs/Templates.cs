using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace SnatchIt.Core.Docs;

/// <summary>Reusable layout and section settings for exported procedures (e.g. IT SOPs).</summary>
public sealed class DocumentTemplate
{
    public string Id { get; set; } = "custom";
    public string Name { get; set; } = "Custom template";
    public string Description { get; set; } = "";
    public bool BuiltIn { get; set; }

    public string AccentColor { get; set; } = "#0F6CBD";
    public string FontFamily { get; set; } = "Segoe UI";
    public double BaseFontSize { get; set; } = 10.5;

    public bool IncludeTitlePage { get; set; } = true;
    public bool IncludeTableOfContents { get; set; }
    public bool IncludeDocumentInfo { get; set; } = true;
    public bool IncludePurpose { get; set; } = true;
    public bool IncludeScope { get; set; } = true;
    public bool IncludePrerequisites { get; set; } = true;
    public bool IncludeRevisionHistory { get; set; } = true;
    public bool IncludeStepContext { get; set; }
    public bool PageBreakBetweenSteps { get; set; }

    /// <summary>Heading pattern for steps. Tokens: {n}, {title}.</summary>
    public string StepHeadingFormat { get; set; } = "Step {n}: {title}";
    public string HeaderText { get; set; } = "{Title}";
    public string FooterText { get; set; } = "{Company} · Version {Version} · {Date}";
    public string ClassificationLabel { get; set; } = "";
    /// <summary>Optional logo for the title page and header (absolute path to PNG).</summary>
    public string? LogoPath { get; set; }
    /// <summary>Largest share of the text width a screenshot may take (0.3 .. 1.0).</summary>
    public double ImageWidthRatio { get; set; } = 1.0;
    public bool ImageBorder { get; set; } = true;

    public string PurposeHeading { get; set; } = "Purpose";
    public string ScopeHeading { get; set; } = "Scope";
    public string PrerequisitesHeading { get; set; } = "Prerequisites";
    public string ProcedureHeading { get; set; } = "Procedure";
    public string RevisionHeading { get; set; } = "Revision history";

    public DocumentTemplate Clone() =>
        JsonSerializer.Deserialize<DocumentTemplate>(JsonSerializer.Serialize(this, TemplateStore.Json), TemplateStore.Json)!;

    public string FormatStepHeading(int n, string title)
    {
        var t = StepHeadingFormat.Replace("{n}", n.ToString(System.Globalization.CultureInfo.InvariantCulture)).Replace("{title}", title.Trim());
        // Tidy "Step 3: " when the title is empty.
        return Regex.Replace(t, @"[:\-–—]\s*$", "").Trim();
    }

    /// <summary>Replaces {Title}, {Author}, {Company}, {Version}, {Date}, {DocumentId}, {Classification}.</summary>
    public string Expand(string text, InstructionDocument doc, DateTime? now = null)
    {
        var date = (now ?? DateTime.Now).ToString("MMMM d, yyyy", System.Globalization.CultureInfo.InvariantCulture);
        var s = text
            .Replace("{Title}", doc.Title).Replace("{Author}", doc.Author).Replace("{Company}", doc.Company)
            .Replace("{Version}", doc.Version).Replace("{Date}", date).Replace("{DocumentId}", doc.DocumentId)
            .Replace("{Classification}", ClassificationLabel);
        // Collapse separators left dangling by empty tokens, e.g. " ·  · Version 1.0".
        s = Regex.Replace(s, @"^(\s*[·|\-–]\s*)+", "");
        s = Regex.Replace(s, @"(\s*[·|\-–]\s*)+$", "");
        s = Regex.Replace(s, @"(\s[·|]\s)(\s*[·|]\s)+", "$1");
        return s.Trim();
    }

    public static IReadOnlyList<DocumentTemplate> BuiltIns() => new[]
    {
        new DocumentTemplate
        {
            Id = "it-sop", Name = "IT Standard Operating Procedure", BuiltIn = true,
            Description = "Title page, document control, purpose, scope, prerequisites, numbered procedure and revision history.",
            IncludeTitlePage = true, IncludeTableOfContents = true, IncludeStepContext = true,
            ClassificationLabel = "Internal use only",
            FooterText = "{Classification} · {DocumentId} · Version {Version}",
        },
        new DocumentTemplate
        {
            Id = "quick-howto", Name = "Quick how-to", BuiltIn = true,
            Description = "Short, single-page friendly guide with numbered steps and no front matter.",
            IncludeTitlePage = false, IncludeDocumentInfo = false, IncludePurpose = false, IncludeScope = false,
            IncludePrerequisites = true, IncludeRevisionHistory = false, AccentColor = "#107C41",
            StepHeadingFormat = "{n}. {title}", FooterText = "{Author} · {Date}",
        },
        new DocumentTemplate
        {
            Id = "kb-article", Name = "Knowledge base article", BuiltIn = true,
            Description = "Help-desk style article: summary, applies-to, resolution steps.",
            IncludeTitlePage = false, IncludeRevisionHistory = false, AccentColor = "#5B5FC7",
            PurposeHeading = "Summary", ScopeHeading = "Applies to", PrerequisitesHeading = "Before you start", ProcedureHeading = "Resolution",
            FooterText = "{Company} Knowledge Base · {DocumentId}",
        },
        new DocumentTemplate
        {
            Id = "change-procedure", Name = "Change implementation plan", BuiltIn = true,
            Description = "Change-management layout with prerequisites, implementation steps on separate pages and sign-off history.",
            IncludeTitlePage = true, IncludeTableOfContents = true, PageBreakBetweenSteps = true, IncludeStepContext = true,
            AccentColor = "#C4314B", ClassificationLabel = "Confidential",
            PurposeHeading = "Change summary", ScopeHeading = "Impact and scope", PrerequisitesHeading = "Pre-implementation checks",
            ProcedureHeading = "Implementation steps", RevisionHeading = "Approval and revision history",
            FooterText = "{Classification} · Change {DocumentId} · Version {Version}",
        },
    };
}

/// <summary>Built-in templates plus user templates stored as JSON files.</summary>
public sealed class TemplateStore
{
    internal static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter() },
    };

    public string Directory { get; }

    public TemplateStore(string directory) => Directory = directory;

    public List<DocumentTemplate> LoadAll()
    {
        var list = DocumentTemplate.BuiltIns().ToList();
        if (!System.IO.Directory.Exists(Directory)) return list;
        foreach (var f in System.IO.Directory.EnumerateFiles(Directory, "*.json"))
        {
            try
            {
                var t = JsonSerializer.Deserialize<DocumentTemplate>(File.ReadAllText(f), Json);
                if (t == null) continue;
                t.BuiltIn = false;
                list.RemoveAll(x => x.Id == t.Id && !x.BuiltIn);
                if (list.Any(x => x.Id == t.Id)) t.Id += "-custom";
                list.Add(t);
            }
            catch (JsonException) { /* skip unreadable template */ }
        }
        return list;
    }

    public DocumentTemplate Get(string id) =>
        LoadAll().FirstOrDefault(t => t.Id == id) ?? DocumentTemplate.BuiltIns()[0];

    public void Save(DocumentTemplate t)
    {
        if (t.BuiltIn) throw new InvalidOperationException("Built-in templates cannot be changed; duplicate it first.");
        System.IO.Directory.CreateDirectory(Directory);
        var safe = Regex.Replace(t.Id, @"[^A-Za-z0-9_\-]", "-");
        File.WriteAllText(Path.Combine(Directory, safe + ".json"), JsonSerializer.Serialize(t, Json));
    }

    public void Delete(string id)
    {
        var safe = Regex.Replace(id, @"[^A-Za-z0-9_\-]", "-");
        var path = Path.Combine(Directory, safe + ".json");
        if (File.Exists(path)) File.Delete(path);
    }

    public DocumentTemplate Duplicate(DocumentTemplate source, string newName)
    {
        var c = source.Clone();
        c.BuiltIn = false;
        c.Name = newName;
        c.Id = Regex.Replace(newName.ToLowerInvariant(), @"[^a-z0-9]+", "-").Trim('-');
        if (string.IsNullOrEmpty(c.Id)) c.Id = "template-" + Guid.NewGuid().ToString("N")[..6];
        var existing = LoadAll().Select(x => x.Id).ToHashSet();
        string baseId = c.Id; int i = 2;
        while (existing.Contains(c.Id)) c.Id = $"{baseId}-{i++}";
        Save(c);
        return c;
    }
}
