using System.Text.Json;
using System.Text.Json.Serialization;
using SnatchIt.Core.Geometry;

namespace SnatchIt.Core.Settings;

public enum ThemePreference { System, Light, Dark }

public enum ImageFileFormat { Png, Jpeg, Bmp }

public enum AfterCaptureAction { OpenEditor, SaveOnly, CopyOnly }

public enum VideoCodec { H264, Hevc, Av1 }

public enum EncoderPreference { Auto, Hardware, Software }

public enum RecordingQuality { Low, Medium, High, Lossless }

public enum InstructionCaptureArea { ActiveWindow, ActiveMonitor, AllMonitors }

public sealed class CaptureSettings
{
    public bool CopyToClipboard { get; set; } = true;
    public AfterCaptureAction AfterCapture { get; set; } = AfterCaptureAction.OpenEditor;
    public bool AutoSave { get; set; } = true;
    public bool IncludeCursor { get; set; }
    public int DelaySeconds { get; set; } = 5;
    public bool ShowMagnifier { get; set; } = true;
    public bool PlaySound { get; set; } = true;
    public bool CaptureWindowShadow { get; set; }
    /// <summary>Delay between scroll steps so pages can render lazy content.</summary>
    public int ScrollStepDelayMs { get; set; } = 350;
    public int ScrollWheelNotchesPerStep { get; set; } = 3;
    public int ScrollMaxHeight { get; set; } = 32000;
    public bool AutoOcr { get; set; } = true;
}

public sealed class RecordingSettings
{
    public int FrameRate { get; set; } = 60;
    public RecordingQuality Quality { get; set; } = RecordingQuality.High;
    public VideoCodec Codec { get; set; } = VideoCodec.H264;
    public EncoderPreference Encoder { get; set; } = EncoderPreference.Auto;
    public bool RecordMicrophone { get; set; }
    public string? MicrophoneDeviceId { get; set; }
    public double MicrophoneVolume { get; set; } = 1.0;
    public bool RecordSystemAudio { get; set; } = true;
    public string? SystemAudioDeviceId { get; set; }
    public double SystemAudioVolume { get; set; } = 1.0;
    /// <summary>Keep mic and system audio as two separate tracks instead of mixing them.</summary>
    public bool SeparateAudioTracks { get; set; }
    public bool ShowCursor { get; set; } = true;
    public bool HighlightCursor { get; set; }
    public bool ShowClicks { get; set; } = true;
    public ArgbColor CursorHighlightColor { get; set; } = ArgbColor.Yellow.WithAlpha(90);
    public ArgbColor LeftClickColor { get; set; } = ArgbColor.FromRgb(0x2E, 0x8B, 0xFF);
    public ArgbColor RightClickColor { get; set; } = ArgbColor.FromRgb(0xFF, 0x5A, 0x36);
    public int CountdownSeconds { get; set; } = 3;
    public bool ShowRecordingBorder { get; set; } = true;
}

public sealed class GifSettings
{
    public int FrameRate { get; set; } = 15;
    public int MaxWidth { get; set; } = 800;
    public int Colors { get; set; } = 256;
    public string Dither { get; set; } = "sierra2_4a";
    public int Loop { get; set; }
    public string Preset { get; set; } = "Documentation";
}

public sealed class CleanupSettings
{
    public bool Enabled { get; set; }
    public int MaxAgeDays { get; set; } = 90;
    public double MaxLibrarySizeGb { get; set; } = 20;
    public bool KeepFavorites { get; set; } = true;
    public bool KeepTagged { get; set; } = true;
    public bool KeepInCollections { get; set; } = true;
    public bool UseRecycleBin { get; set; } = true;
}

public sealed class InstructionSettings
{
    public InstructionCaptureArea CaptureArea { get; set; } = InstructionCaptureArea.ActiveWindow;
    public bool MarkClickPoint { get; set; } = true;
    public bool CaptureOnRightClick { get; set; } = true;
    public bool CaptureOnEnterKey { get; set; } = true;
    public string DefaultTemplateId { get; set; } = "it-sop";
    public string Author { get; set; } = Environment.UserName;
    public string Company { get; set; } = "";
}

public sealed class AppSettings
{
    public int SchemaVersion { get; set; } = CurrentSchema;
    public const int CurrentSchema = 2;
    public string StorageDirectory { get; set; } = DefaultStorageDirectory();
    /// <summary>File name pattern. Tokens: {date:format}, {app}, {title}, {counter}.</summary>
    public string FileNamePattern { get; set; } = DefaultFileNamePattern;
    public const string DefaultFileNamePattern = "SnatchIt {date:yyyy-MM-dd HH.mm.ss}";
    public ImageFileFormat ImageFormat { get; set; } = ImageFileFormat.Png;
    public int JpegQuality { get; set; } = 92;
    public ThemePreference Theme { get; set; } = ThemePreference.System;
    public bool StartWithWindows { get; set; } = true;
    /// <summary>What the capture window is set to right now; its big button runs this.</summary>
    public CapturePreset CurrentCapture { get; set; } = new();
    /// <summary>Null until first use, so deleting every preset sticks.</summary>
    public List<CapturePreset>? Presets { get; set; }
    /// <summary>Show the strip of recent captures along the bottom of the editor.</summary>
    public bool ShowTray { get; set; } = true;
    public string FfmpegPath { get; set; } = "";
    /// <summary>The effects last applied, offered first next time.</summary>
    public SnatchIt.Core.Imaging.EffectOptions Effects { get; set; } = new() { Edge = SnatchIt.Core.Imaging.EdgeStyle.Torn, Sides = SnatchIt.Core.Imaging.EdgeSides.Bottom, EdgeSize = 16, Shadow = true };
    /// <summary>Look on GitHub once a day for a newer version.</summary>
    public bool CheckForUpdates { get; set; } = true;
    public DateTime LastUpdateCheckUtc { get; set; }
    public string? UpdateNotifiedVersion { get; set; }
    /// <summary>False until the welcome screen has been seen on this PC.</summary>
    public bool Welcomed { get; set; }
    /// <summary>Set once SnatchIt has explained the Windows Print Screen setting.</summary>
    public bool PrintScreenHintShown { get; set; }

    public CaptureSettings Capture { get; set; } = new();
    public RecordingSettings Recording { get; set; } = new();
    public GifSettings Gif { get; set; } = new();
    public CleanupSettings Cleanup { get; set; } = new();
    public InstructionSettings Instructions { get; set; } = new();
    public List<string> RecentColors { get; set; } = new();
    public Dictionary<HotkeyAction, HotkeyGesture> Hotkeys { get; set; } = DefaultHotkeys();

    public static string DefaultStorageDirectory() =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "SnatchIt");

    public static Dictionary<HotkeyAction, HotkeyGesture> DefaultHotkeys() => new()
    {
        [HotkeyAction.CaptureAllInOne] = HotkeyGesture.Parse("PrintScreen"),
        [HotkeyAction.CaptureRegion] = HotkeyGesture.Parse("Ctrl+Shift+PrintScreen"),
        [HotkeyAction.CaptureWindow] = HotkeyGesture.Parse("Ctrl+PrintScreen"),
        [HotkeyAction.CaptureFullscreen] = HotkeyGesture.Parse("Shift+PrintScreen"),
        [HotkeyAction.CaptureActiveMonitor] = HotkeyGesture.Parse("Ctrl+Alt+M"),
        [HotkeyAction.CaptureScrolling] = HotkeyGesture.Parse("Ctrl+Alt+S"),
        [HotkeyAction.CaptureDelayed] = HotkeyGesture.Parse("Ctrl+Alt+D"),
        [HotkeyAction.RepeatLastCapture] = HotkeyGesture.Parse("Ctrl+Alt+L"),
        [HotkeyAction.RecordVideo] = HotkeyGesture.Parse("Ctrl+Alt+R"),
        [HotkeyAction.PauseResumeRecording] = HotkeyGesture.Parse("Ctrl+Alt+P"),
        [HotkeyAction.StopRecording] = HotkeyGesture.Parse("Ctrl+Alt+X"),
        [HotkeyAction.StartInstructionRecording] = HotkeyGesture.Parse("Ctrl+Alt+I"),
        [HotkeyAction.AddInstructionStep] = HotkeyGesture.Parse("Ctrl+Alt+A"),
        [HotkeyAction.OcrRegion] = HotkeyGesture.Parse("Ctrl+Alt+T"),
        [HotkeyAction.ToggleToolbar] = HotkeyGesture.Parse("Ctrl+Alt+B"),
        [HotkeyAction.PickColor] = HotkeyGesture.Parse("Ctrl+Alt+C"),
        [HotkeyAction.OpenLibrary] = HotkeyGesture.Parse("Ctrl+Alt+O"),
    };

    /// <summary>Returns actions that share the same non-empty shortcut.</summary>
    public IReadOnlyList<(HotkeyGesture Gesture, HotkeyAction[] Actions)> FindHotkeyConflicts() =>
        Hotkeys.Where(kv => !kv.Value.IsEmpty)
            .GroupBy(kv => kv.Value)
            .Where(g => g.Count() > 1)
            .Select(g => (g.Key, g.Select(kv => kv.Key).ToArray()))
            .ToList();

    /// <summary>Builds a file name (without extension) from the pattern.</summary>
    public string BuildFileName(DateTime localTime, string? app, string? title, int counter)
    {
        var name = System.Text.RegularExpressions.Regex.Replace(FileNamePattern, @"\{(\w+)(?::([^}]*))?\}", m =>
        {
            string token = m.Groups[1].Value.ToLowerInvariant();
            string fmt = m.Groups[2].Success ? m.Groups[2].Value : "";
            return token switch
            {
                "date" => localTime.ToString(string.IsNullOrEmpty(fmt) ? "yyyy-MM-dd HH.mm.ss" : fmt, System.Globalization.CultureInfo.InvariantCulture),
                "app" => app ?? "",
                "title" => title ?? "",
                "counter" => counter.ToString(string.IsNullOrEmpty(fmt) ? "0" : fmt, System.Globalization.CultureInfo.InvariantCulture),
                _ => m.Value,
            };
        });
        name = FileNameSanitizer.Sanitize(name);
        return string.IsNullOrWhiteSpace(name) ? "SnatchIt " + localTime.ToString("yyyy-MM-dd HH.mm.ss", System.Globalization.CultureInfo.InvariantCulture) : name;
    }

    /// <summary>Brings settings saved by an older version up to date. Runs once, before <see cref="Normalize"/>.</summary>
    public void Upgrade()
    {
        if (SchemaVersion < 2)
        {
            // All-in-one capture takes over Print Screen; whatever had it moves to Ctrl+Shift+Print Screen.
            var main = HotkeyGesture.Parse("PrintScreen");
            var spare = HotkeyGesture.Parse("Ctrl+Shift+PrintScreen");
            if (Hotkeys.TryGetValue(HotkeyAction.CaptureRegion, out var region) && region == main)
                Hotkeys[HotkeyAction.CaptureRegion] = Hotkeys.ContainsValue(spare) ? HotkeyGesture.None : spare;
            Hotkeys[HotkeyAction.CaptureAllInOne] = Hotkeys.ContainsValue(main) ? HotkeyGesture.None : main;
            if (FileNamePattern == LegacyData.OldFileNamePattern) FileNamePattern = DefaultFileNamePattern;
            // Only the old default folder changes, and only for new captures; a folder you chose yourself is kept.
            var oldDefault = Path.Combine(Path.GetDirectoryName(DefaultStorageDirectory())!, LegacyData.OldName);
            if (string.Equals(StorageDirectory.TrimEnd('\\', '/'), oldDefault, StringComparison.OrdinalIgnoreCase)) StorageDirectory = DefaultStorageDirectory();
            CurrentCapture.CopyToClipboard = Capture.CopyToClipboard;
            CurrentCapture.OpenEditor = Capture.AfterCapture == AfterCaptureAction.OpenEditor;
        }
        SchemaVersion = CurrentSchema;
    }

    /// <summary>Fills any missing defaults (e.g. new hotkey actions after an upgrade) and clamps values.</summary>
    public void Normalize()
    {
        Presets ??= CapturePreset.Defaults();
        RecentColors = Util.ColorSamples.Recent(RecentColors);
        foreach (var (action, shortcut) in DefaultHotkeys())
        {
            // An upgrade must never take a shortcut from an existing command or preset.
            if (!Hotkeys.ContainsKey(action))
                Hotkeys[action] = Hotkeys.ContainsValue(shortcut) || Presets.Any(p => p.Hotkey == shortcut)
                    ? HotkeyGesture.None : shortcut;
        }
        CurrentCapture ??= new CapturePreset();
        foreach (var p in Presets.Append(CurrentCapture)) p.DelaySeconds = Math.Clamp(p.DelaySeconds, 0, 60);
        Recording.FrameRate = Math.Clamp(Recording.FrameRate, 5, 240);
        JpegQuality = Math.Clamp(JpegQuality, 10, 100);
        Gif.FrameRate = Math.Clamp(Gif.FrameRate, 1, 50);
        Gif.Colors = Math.Clamp(Gif.Colors, 2, 256);
        Capture.DelaySeconds = Math.Clamp(Capture.DelaySeconds, 1, 60);
        Capture.ScrollMaxHeight = Math.Clamp(Capture.ScrollMaxHeight, 2000, 60000);
        if (string.IsNullOrWhiteSpace(StorageDirectory)) StorageDirectory = DefaultStorageDirectory();
        if (string.IsNullOrWhiteSpace(FileNamePattern)) FileNamePattern = DefaultFileNamePattern;
    }
}

public static class FileNameSanitizer
{
    private static readonly char[] Invalid = { '<', '>', ':', '"', '/', '\\', '|', '?', '*', '\0' };
    private static readonly HashSet<string> Reserved = new(StringComparer.OrdinalIgnoreCase)
    { "CON", "PRN", "AUX", "NUL", "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9", "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9" };

    /// <summary>Makes a string safe as a Windows file name (always applies Windows rules, even off Windows).</summary>
    public static string Sanitize(string name, int maxLength = 120)
    {
        var sb = new System.Text.StringBuilder(name.Length);
        foreach (var c in name) sb.Append(c < 32 || Array.IndexOf(Invalid, c) >= 0 ? '_' : c);
        var s = System.Text.RegularExpressions.Regex.Replace(sb.ToString(), @"\s+", " ").Trim().TrimEnd('.', ' ');
        if (s.Length > maxLength) s = s[..maxLength].TrimEnd('.', ' ');
        if (Reserved.Contains(s)) s = "_" + s;
        return s;
    }

    /// <summary>Returns a path that does not exist yet by appending " (2)", " (3)" ...</summary>
    public static string MakeUnique(string directory, string baseName, string extension)
    {
        string path = Path.Combine(directory, baseName + extension);
        int i = 2;
        while (File.Exists(path) || Directory.Exists(path)) path = Path.Combine(directory, $"{baseName} ({i++}){extension}");
        return path;
    }
}

/// <summary>Loads and saves settings as JSON with atomic writes; corrupt files are backed up, never lost.</summary>
public sealed class SettingsStore
{
    public static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        // Keep "Ctrl+Shift+S" readable in the file (the default encoder escapes '+').
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        Converters = { new JsonStringEnumConverter() },
    };

    public string FilePath { get; }

    public SettingsStore(string filePath) => FilePath = filePath;

    public static string DefaultDataDirectory() =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "SnatchIt");

    public AppSettings Load()
    {
        if (!File.Exists(FilePath)) { var s = new AppSettings(); s.Normalize(); return s; }
        try
        {
            var settings = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(FilePath), JsonOptions) ?? new AppSettings();
            settings.Upgrade();
            settings.Normalize();
            return settings;
        }
        catch (JsonException)
        {
            File.Copy(FilePath, FilePath + ".corrupt-" + DateTime.Now.ToString("yyyyMMddHHmmss"), overwrite: true);
            var s = new AppSettings();
            s.Normalize();
            return s;
        }
    }

    public void Save(AppSettings settings)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
        string tmp = FilePath + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(settings, JsonOptions));
        File.Move(tmp, FilePath, overwrite: true);
    }
}
