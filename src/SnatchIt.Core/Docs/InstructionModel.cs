using System.IO.Compression;
using System.Text.Json;
using System.Text.Json.Serialization;
using SnatchIt.Core.Annotations;
using SnatchIt.Core.Geometry;

namespace SnatchIt.Core.Docs;

public enum StepCalloutKind { None, Note, Tip, Warning }

/// <summary>One step of a tutorial / SOP.</summary>
public sealed class InstructionStep
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Title { get; set; } = "";
    /// <summary>Description; supports **bold**, *italic* and `code`. Blank lines separate paragraphs.</summary>
    public string Description { get; set; } = "";
    public StepCalloutKind CalloutKind { get; set; }
    public string CalloutText { get; set; } = "";
    public bool IncludeImage { get; set; } = true;
    public PointD? ClickPoint { get; set; }
    public string? ApplicationName { get; set; }
    public string? WindowTitle { get; set; }
    public string? ElementName { get; set; }
    public DateTime CapturedUtc { get; set; } = DateTime.UtcNow;
    public AnnotationDocument Annotations { get; set; } = new();

    /// <summary>Original screenshot (PNG). Not serialized in JSON; stored as a zip entry.</summary>
    [JsonIgnore] public byte[]? BasePng { get; set; }
    /// <summary>Screenshot with annotations flattened (PNG), produced by the editor. Falls back to BasePng.</summary>
    [JsonIgnore] public byte[]? RenderedPng { get; set; }

    [JsonIgnore] public byte[]? ExportImage => IncludeImage ? RenderedPng ?? BasePng : null;
}

public sealed class RevisionEntry
{
    public string Version { get; set; } = "1.0";
    public DateTime Date { get; set; } = DateTime.Today;
    public string Author { get; set; } = "";
    public string Changes { get; set; } = "Initial version";
}

/// <summary>A tutorial or SOP made of ordered steps.</summary>
public sealed class InstructionDocument
{
    public int FormatVersion { get; set; } = 1;
    public string Title { get; set; } = "Untitled procedure";
    public string Subtitle { get; set; } = "";
    public string Author { get; set; } = "";
    public string Company { get; set; } = "";
    public string DocumentId { get; set; } = "";
    public string Version { get; set; } = "1.0";
    public string Audience { get; set; } = "";
    public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;
    public DateTime ModifiedUtc { get; set; } = DateTime.UtcNow;
    public string Purpose { get; set; } = "";
    public string Scope { get; set; } = "";
    public List<string> Prerequisites { get; set; } = new();
    public string Introduction { get; set; } = "";
    public string Conclusion { get; set; } = "";
    public string TemplateId { get; set; } = "it-sop";
    public List<InstructionStep> Steps { get; set; } = new();
    public List<RevisionEntry> Revisions { get; set; } = new();

    public void MoveStep(int from, int to)
    {
        if (from < 0 || from >= Steps.Count) throw new ArgumentOutOfRangeException(nameof(from));
        to = Math.Clamp(to, 0, Steps.Count - 1);
        var s = Steps[from];
        Steps.RemoveAt(from);
        Steps.Insert(to, s);
    }

    /// <summary>Fills empty step titles from the recorded click context.</summary>
    public void AutoTitleSteps()
    {
        foreach (var s in Steps.Where(s => string.IsNullOrWhiteSpace(s.Title)))
            s.Title = StepTextGenerator.Title(s);
    }
}

/// <summary>Drafts step text from what was clicked (UI Automation name + window/app).</summary>
public static class StepTextGenerator
{
    public static string Title(InstructionStep s)
    {
        if (!string.IsNullOrWhiteSpace(s.ElementName)) return $"Select {Trim(s.ElementName!, 60)}";
        if (!string.IsNullOrWhiteSpace(s.WindowTitle)) return $"Work in {Trim(s.WindowTitle!, 60)}";
        return "New step";
    }

    public static string Description(string? element, string? controlType, string? window, string? app, bool rightClick, bool doubleClick)
    {
        string verb = rightClick ? "Right-click" : doubleClick ? "Double-click" : "Click";
        string where = !string.IsNullOrWhiteSpace(app) ? FriendlyApp(app!) : !string.IsNullOrWhiteSpace(window) ? Trim(window!, 60) : "";
        string target = !string.IsNullOrWhiteSpace(element) ? $"**{Trim(element!, 80)}**" : "the highlighted area";
        string kind = FriendlyControl(controlType);
        if (kind.Length > 0 && !string.IsNullOrWhiteSpace(element)) target += " " + kind;
        return where.Length > 0 ? $"{verb} {target} in {where}." : $"{verb} {target}.";
    }

    public static string FriendlyControl(string? controlType) => controlType?.ToLowerInvariant() switch
    {
        "button" or "splitbutton" => "button",
        "menuitem" => "menu item",
        "tabitem" => "tab",
        "hyperlink" => "link",
        "checkbox" => "check box",
        "radiobutton" => "option",
        "combobox" => "drop-down",
        "edit" => "box",
        "listitem" or "treeitem" or "dataitem" => "item",
        _ => "",
    };

    private static readonly Dictionary<string, string> KnownApps = new(StringComparer.OrdinalIgnoreCase)
    {
        ["msedge"] = "Microsoft Edge", ["chrome"] = "Google Chrome", ["firefox"] = "Firefox", ["explorer"] = "File Explorer",
        ["notepad"] = "Notepad", ["winword"] = "Word", ["excel"] = "Excel", ["powerpnt"] = "PowerPoint", ["outlook"] = "Outlook",
        ["olk"] = "Outlook", ["ms-teams"] = "Microsoft Teams", ["teams"] = "Microsoft Teams", ["mmc"] = "Microsoft Management Console",
        ["systemsettings"] = "Settings", ["control"] = "Control Panel", ["devenv"] = "Visual Studio", ["code"] = "Visual Studio Code",
        ["windowsterminal"] = "Windows Terminal", ["powershell"] = "PowerShell", ["pwsh"] = "PowerShell", ["cmd"] = "Command Prompt",
        ["regedit"] = "Registry Editor", ["taskmgr"] = "Task Manager", ["companyportal"] = "Company Portal",
    };

    public static string FriendlyApp(string processName)
    {
        var name = Path.GetFileNameWithoutExtension(processName);
        return KnownApps.TryGetValue(name, out var f) ? f : name;
    }

    private static string Trim(string s, int max) { s = s.Trim(); return s.Length <= max ? s : s[..(max - 1)].TrimEnd() + "…"; }
}

/// <summary>
/// .sdsteps file: zip with document.json and per-step images, so a procedure is one portable file.
/// </summary>
public static class InstructionFile
{
    public const string Extension = ".sdsteps";

    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter() },
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    public static void Save(InstructionDocument doc, string path)
    {
        doc.ModifiedUtc = DateTime.UtcNow;
        string tmp = path + ".tmp";
        using (var fs = File.Create(tmp))
        using (var zip = new ZipArchive(fs, ZipArchiveMode.Create))
        {
            var e = zip.CreateEntry("document.json", CompressionLevel.Optimal);
            using (var w = e.Open()) JsonSerializer.Serialize(w, doc, Json);
            foreach (var s in doc.Steps)
            {
                if (s.BasePng != null) Write(zip, $"steps/{s.Id:N}/base.png", s.BasePng);
                if (s.RenderedPng != null) Write(zip, $"steps/{s.Id:N}/render.png", s.RenderedPng);
            }
        }
        File.Move(tmp, path, overwrite: true);
    }

    private static void Write(ZipArchive zip, string name, byte[] data)
    {
        var e = zip.CreateEntry(name, CompressionLevel.NoCompression);
        using var s = e.Open();
        s.Write(data);
    }

    public static InstructionDocument Load(string path)
    {
        using var zip = ZipFile.OpenRead(path);
        var entry = zip.GetEntry("document.json") ?? throw new InvalidDataException("Not a SnatchIt instruction file.");
        InstructionDocument doc;
        using (var r = entry.Open()) doc = JsonSerializer.Deserialize<InstructionDocument>(r, Json) ?? new InstructionDocument();
        foreach (var s in doc.Steps)
        {
            s.BasePng = Read(zip, $"steps/{s.Id:N}/base.png");
            s.RenderedPng = Read(zip, $"steps/{s.Id:N}/render.png");
        }
        return doc;
    }

    private static byte[]? Read(ZipArchive zip, string name)
    {
        var e = zip.GetEntry(name);
        if (e == null) return null;
        using var s = e.Open();
        using var ms = new MemoryStream();
        s.CopyTo(ms);
        return ms.ToArray();
    }
}
