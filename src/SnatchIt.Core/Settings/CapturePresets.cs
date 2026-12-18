using System.Text.Json.Serialization;

namespace SnatchIt.Core.Settings;

public enum CaptureMode
{
    /// <summary>Pick a window or area first, then choose image, video, scrolling or text.</summary>
    AllInOne,
    Area,
    FullScreen,
    Scrolling,
    Text,
    VideoArea,
    VideoFullScreen,
}

/// <summary>One complete way to capture: what to capture and what happens next. Saved presets and the capture window both use it.</summary>
public sealed class CapturePreset
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = "";
    public CaptureMode Mode { get; set; } = CaptureMode.AllInOne;
    public bool CopyToClipboard { get; set; } = true;
    public bool OpenEditor { get; set; } = true;
    public bool IncludeCursor { get; set; }
    public int DelaySeconds { get; set; }
    public bool Microphone { get; set; }
    public bool SystemAudio { get; set; } = true;
    public HotkeyGesture Hotkey { get; set; } = HotkeyGesture.None;

    [JsonIgnore] public bool IsVideo => Mode is CaptureMode.VideoArea or CaptureMode.VideoFullScreen;

    public CapturePreset Copy(string? name = null)
    {
        var c = (CapturePreset)MemberwiseClone();
        if (name != null) { c.Name = name; c.Id = Guid.NewGuid(); c.Hotkey = HotkeyGesture.None; }
        return c;
    }

    public static List<CapturePreset> Defaults() => new()
    {
        new() { Name = "Area to clipboard", Mode = CaptureMode.Area, OpenEditor = false },
        new() { Name = "Full screen to editor", Mode = CaptureMode.FullScreen },
        new() { Name = "Area in 5 seconds", Mode = CaptureMode.Area, DelaySeconds = 5 },
        new() { Name = "Grab text", Mode = CaptureMode.Text, OpenEditor = false },
    };
}
