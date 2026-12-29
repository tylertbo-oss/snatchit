using System.Text.Json;
using System.Text.Json.Serialization;

namespace SnatchIt.Core.Settings;

[Flags]
public enum HotkeyModifiers
{
    None = 0,
    Alt = 0x1,
    Control = 0x2,
    Shift = 0x4,
    Win = 0x8,
}

/// <summary>Every action that can be bound to a global shortcut.</summary>
public enum HotkeyAction
{
    CaptureAllInOne,
    CaptureRegion,
    CaptureWindow,
    CaptureFullscreen,
    CaptureActiveMonitor,
    CaptureScrolling,
    CaptureDelayed,
    RepeatLastCapture,
    RecordVideo,
    PauseResumeRecording,
    StopRecording,
    StartInstructionRecording,
    AddInstructionStep,
    OcrRegion,
    ToggleToolbar,
    OpenLibrary,
    PickColor,
}

/// <summary>A keyboard shortcut: modifiers + Win32 virtual-key code. Serialized as "Ctrl+Shift+S".</summary>
[JsonConverter(typeof(HotkeyGestureJsonConverter))]
public readonly record struct HotkeyGesture(HotkeyModifiers Modifiers, int VirtualKey)
{
    public bool IsEmpty => VirtualKey == 0;

    public static readonly HotkeyGesture None = new(HotkeyModifiers.None, 0);

    public override string ToString()
    {
        if (IsEmpty) return "None";
        var parts = new List<string>(5);
        if (Modifiers.HasFlag(HotkeyModifiers.Control)) parts.Add("Ctrl");
        if (Modifiers.HasFlag(HotkeyModifiers.Alt)) parts.Add("Alt");
        if (Modifiers.HasFlag(HotkeyModifiers.Shift)) parts.Add("Shift");
        if (Modifiers.HasFlag(HotkeyModifiers.Win)) parts.Add("Win");
        parts.Add(VirtualKeys.Name(VirtualKey));
        return string.Join('+', parts);
    }

    public static HotkeyGesture Parse(string text)
    {
        if (!TryParse(text, out var g)) throw new FormatException($"'{text}' is not a valid shortcut.");
        return g;
    }

    public static bool TryParse(string? text, out HotkeyGesture gesture)
    {
        gesture = None;
        if (string.IsNullOrWhiteSpace(text)) return false;
        if (text.Trim().Equals("None", StringComparison.OrdinalIgnoreCase)) return true;
        var mods = HotkeyModifiers.None;
        int key = 0;
        // Allow "Ctrl++" for the plus key.
        var tokens = text.Replace("++", "+Plus").Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        foreach (var t in tokens)
        {
            switch (t.ToLowerInvariant())
            {
                case "ctrl": case "control": mods |= HotkeyModifiers.Control; continue;
                case "alt": mods |= HotkeyModifiers.Alt; continue;
                case "shift": mods |= HotkeyModifiers.Shift; continue;
                case "win": case "windows": case "meta": mods |= HotkeyModifiers.Win; continue;
            }
            if (key != 0) return false; // two non-modifier keys
            if (!VirtualKeys.TryParse(t, out key)) return false;
        }
        if (key == 0) return false;
        gesture = new HotkeyGesture(mods, key);
        return true;
    }

    /// <summary>A global hotkey without modifiers is only sensible for function keys and Print Screen.</summary>
    public bool IsReasonableGlobalHotkey =>
        !IsEmpty && (Modifiers != HotkeyModifiers.None || VirtualKey == VirtualKeys.Snapshot || VirtualKey is >= 0x70 and <= 0x87 || VirtualKey == VirtualKeys.Pause);
}

public sealed class HotkeyGestureJsonConverter : JsonConverter<HotkeyGesture>
{
    public override HotkeyGesture Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        => HotkeyGesture.TryParse(reader.GetString(), out var g) ? g : HotkeyGesture.None;

    public override void Write(Utf8JsonWriter writer, HotkeyGesture value, JsonSerializerOptions options)
        => writer.WriteStringValue(value.ToString());
}

/// <summary>Win32 virtual-key names (subset relevant to shortcuts).</summary>
public static class VirtualKeys
{
    public const int Snapshot = 0x2C;
    public const int Pause = 0x13;

    private static readonly Dictionary<int, string> Names = Build();
    private static readonly Dictionary<string, int> Codes = Names
        .GroupBy(kv => kv.Value, StringComparer.OrdinalIgnoreCase)
        .ToDictionary(g => g.Key, g => g.First().Key, StringComparer.OrdinalIgnoreCase);

    private static Dictionary<int, string> Build()
    {
        var d = new Dictionary<int, string>
        {
            [0x08] = "Backspace", [0x09] = "Tab", [0x0D] = "Enter", [0x13] = "Pause", [0x14] = "CapsLock", [0x1B] = "Esc",
            [0x20] = "Space", [0x21] = "PageUp", [0x22] = "PageDown", [0x23] = "End", [0x24] = "Home",
            [0x25] = "Left", [0x26] = "Up", [0x27] = "Right", [0x28] = "Down",
            [0x2C] = "PrintScreen", [0x2D] = "Insert", [0x2E] = "Delete",
            [0x6A] = "NumMultiply", [0x6B] = "NumAdd", [0x6D] = "NumSubtract", [0x6E] = "NumDecimal", [0x6F] = "NumDivide",
            [0x90] = "NumLock", [0x91] = "ScrollLock",
            [0xBA] = ";", [0xBB] = "Plus", [0xBC] = ",", [0xBD] = "-", [0xBE] = ".", [0xBF] = "/", [0xC0] = "`",
            [0xDB] = "[", [0xDC] = "\\", [0xDD] = "]", [0xDE] = "'",
        };
        for (int c = '0'; c <= '9'; c++) d[c] = ((char)c).ToString();
        for (int c = 'A'; c <= 'Z'; c++) d[c] = ((char)c).ToString();
        for (int i = 0; i < 24; i++) d[0x70 + i] = "F" + (i + 1);
        for (int i = 0; i < 10; i++) d[0x60 + i] = "Num" + i;
        return d;
    }

    public static string Name(int vk) => Names.TryGetValue(vk, out var n) ? n : $"0x{vk:X2}";

    public static bool TryParse(string name, out int vk)
    {
        var aliases = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["PrtSc"] = "PrintScreen", ["PrtScn"] = "PrintScreen", ["Print"] = "PrintScreen", ["Escape"] = "Esc",
            ["Return"] = "Enter", ["Del"] = "Delete", ["Ins"] = "Insert", ["PgUp"] = "PageUp", ["PgDn"] = "PageDown",
        };
        if (aliases.TryGetValue(name, out var alias)) name = alias;
        if (Codes.TryGetValue(name, out vk)) return true;
        if (name.StartsWith("0x", StringComparison.OrdinalIgnoreCase) &&
            int.TryParse(name.AsSpan(2), System.Globalization.NumberStyles.HexNumber, null, out vk)) return true;
        vk = 0;
        return false;
    }
}
