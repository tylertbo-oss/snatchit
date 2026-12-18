using Microsoft.Win32;
using SnatchIt.App.Interop;
using SnatchIt.Core.Settings;

namespace SnatchIt.App.Shell;

/// <summary>Registers SnatchIt's global shortcuts with RegisterHotKey.</summary>
public sealed class HotkeyManager : IDisposable
{
    private readonly MessageWindow _window;
    private readonly Dictionary<int, HotkeyAction> _ids = new();
    private readonly Dictionary<int, Guid> _presetIds = new();
    private int _nextId = 0x5000;

    public event Action<HotkeyAction>? Pressed;
    public event Action<Guid>? PresetPressed;

    /// <summary>Presets whose shortcut another program already owns.</summary>
    public IReadOnlyList<CapturePreset> FailedPresets { get; private set; } = Array.Empty<CapturePreset>();

    /// <summary>Shortcuts another program already owns, from the last Apply.</summary>
    public IReadOnlyList<(HotkeyAction Action, HotkeyGesture Gesture)> Failed { get; private set; } = Array.Empty<(HotkeyAction, HotkeyGesture)>();

    public HotkeyManager(MessageWindow window)
    {
        _window = window;
        _window.Message += OnMessage;
    }

    public void Apply(AppSettings s) => Apply(s.Hotkeys, s.Presets ?? new());

    private void Apply(IReadOnlyDictionary<HotkeyAction, HotkeyGesture> bindings, IEnumerable<CapturePreset> presets)
    {
        UnregisterAll();
        var failed = new List<(HotkeyAction, HotkeyGesture)>();
        foreach (var (action, gesture) in bindings)
        {
            if (gesture.IsEmpty) continue;
            int id = _nextId++;
            if (Native.RegisterHotKey(_window.Handle, id, ToNativeModifiers(gesture.Modifiers) | Native.MOD_NOREPEAT, gesture.VirtualKey))
                _ids[id] = action;
            else
            {
                failed.Add((action, gesture));
                Log.Info($"Hotkey {gesture} for {action} is in use by another program");
            }
        }
        Failed = failed;
        var lost = new List<CapturePreset>();
        foreach (var p in presets.Where(p => !p.Hotkey.IsEmpty))
        {
            int id = _nextId++;
            if (Native.RegisterHotKey(_window.Handle, id, ToNativeModifiers(p.Hotkey.Modifiers) | Native.MOD_NOREPEAT, p.Hotkey.VirtualKey)) _presetIds[id] = p.Id;
            else { lost.Add(p); Log.Info($"Hotkey {p.Hotkey} for preset {p.Name} is in use by another program"); }
        }
        FailedPresets = lost;
    }

    /// <summary>Temporarily releases every shortcut (used while recording a new one in Settings).</summary>
    public void Suspend() => UnregisterAll();

    public static int ToNativeModifiers(HotkeyModifiers m) =>
        (m.HasFlag(HotkeyModifiers.Alt) ? Native.MOD_ALT : 0) |
        (m.HasFlag(HotkeyModifiers.Control) ? Native.MOD_CONTROL : 0) |
        (m.HasFlag(HotkeyModifiers.Shift) ? Native.MOD_SHIFT : 0) |
        (m.HasFlag(HotkeyModifiers.Win) ? Native.MOD_WIN : 0);

    /// <summary>
    /// Windows 11 can reserve Print Screen for Snipping Tool
    /// (Settings > Accessibility > Keyboard > "Use the Print screen key to open screen capture").
    /// </summary>
    public static bool WindowsOwnsPrintScreen()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Control Panel\Keyboard");
            return key?.GetValue("PrintScreenKeyForSnippingEnabled") is int v && v == 1;
        }
        catch (Exception) { return false; }
    }

    /// <summary>Turns that Windows setting off. Only ever called from a button the user pressed.</summary>
    public static bool ReleasePrintScreen()
    {
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(@"Control Panel\Keyboard");
            key.SetValue("PrintScreenKeyForSnippingEnabled", 0, RegistryValueKind.DWord);
            return true;
        }
        catch (Exception ex) { Log.Error("Releasing Print Screen", ex); return false; }
    }

    private bool OnMessage(int msg, IntPtr wParam, IntPtr lParam)
    {
        if (msg != Native.WM_HOTKEY) return false;
        if (_ids.TryGetValue((int)wParam, out var action)) Pressed?.Invoke(action);
        else if (_presetIds.TryGetValue((int)wParam, out var preset)) PresetPressed?.Invoke(preset);
        return true;
    }

    private void UnregisterAll()
    {
        foreach (var id in _ids.Keys) Native.UnregisterHotKey(_window.Handle, id);
        foreach (var id in _presetIds.Keys) Native.UnregisterHotKey(_window.Handle, id);
        _ids.Clear();
        _presetIds.Clear();
    }

    public void Dispose()
    {
        UnregisterAll();
        _window.Message -= OnMessage;
    }
}
