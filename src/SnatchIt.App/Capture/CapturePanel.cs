using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using SnatchIt.App.SettingsUi;
using SnatchIt.App.Shell;
using SnatchIt.Core.Settings;
using CaptureMode = SnatchIt.Core.Settings.CaptureMode;

namespace SnatchIt.App.Capture;

/// <summary>
/// The capture modes share a single action and put the current selection above its switches.
/// </summary>
public sealed class CapturePanel : ThemedWindow
{
    private enum Tab { AllInOne, Image, Video }

    private static AppSettings S => AppServices.Settings;
    private static CapturePreset Now => S.CurrentCapture;
    private static bool _presetsOpen;

    private readonly Dictionary<Tab, ToggleButton> _tabs = new();
    private readonly StackPanel _switches = new();
    private readonly TextBlock _shortcut = new() { FontSize = Studio.Small, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 240, Margin = new Thickness(Studio.Inset, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
    private readonly StackPanel _presetList = new() { Margin = new Thickness(0, Studio.Gap, 0, 0) };
    private readonly TextBlock _presetsArrow = new() { FontSize = Studio.Small, Margin = new Thickness(Studio.Gap, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };

    public CapturePanel()
    {
        Title = "SnatchIt";
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Width = 456;
        _presetsArrow.FontFamily = Ui.IconFont;

        var root = new StackPanel { Margin = new Thickness(Studio.Inset, Studio.Gap, Studio.Inset, Studio.Inset) };
        var strip = new DockPanel();
        var right = new StackPanel { Orientation = Orientation.Horizontal };
        var picker = new StackPanel { Orientation = Orientation.Horizontal };
        picker.Children.Add(Icons.Get("Eyedropper", Studio.Body));
        picker.Children.Add(Ui.Label("Pick color", size: Studio.Small)
            .Also(t => t.Margin = new Thickness(Studio.Gap, 0, 0, 0)));
        right.Children.Add(Quiet(picker, () => AppController.Execute(HotkeyAction.PickColor), "Pick a color from the screen"));
        right.Children.Add(Quiet(Line(Ui.Glyph.Pen, "Editor"), AppController.ShowEditor, "Open the SnatchIt editor"));
        right.Children.Add(Quiet(Glyph(Ui.Glyph.Settings, 14), () => AppController.ShowSettings(), "Settings: shortcuts, saving, video, library and more"));
        DockPanel.SetDock(right, Dock.Right);

        var presetsLabel = new StackPanel { Orientation = Orientation.Horizontal };
        presetsLabel.Children.Add(Glyph("\uE8FD", 14));
        presetsLabel.Children.Add(new TextBlock { Text = "Presets", Margin = new Thickness(8, 0, 0, 1), VerticalAlignment = VerticalAlignment.Center });
        presetsLabel.Children.Add(_presetsArrow);
        var left = new StackPanel { Orientation = Orientation.Horizontal };
        left.Children.Add(Quiet(presetsLabel, () => { _presetsOpen = !_presetsOpen; BuildPresets(); if (_presetsOpen) Motion.Enter(_presetList, Studio.Gap, Studio.Transition); }, "Show or hide your presets"));
        left.Children.Add(Quiet(Glyph(Ui.Glyph.Add, 12), AddPreset, "Save current settings as a preset"));
        DockPanel.SetDock(left, Dock.Left);
        strip.LastChildFill = false;
        strip.Children.Add(left);
        strip.Children.Add(right);
        root.Children.Add(strip);
        root.Children.Add(new ScrollViewer
        {
            Content = _presetList, MaxHeight = 160, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Focusable = false,
        });
        root.Children.Add(Ui.Divider());

        var tabs = new UniformGrid { Rows = 1 };
        void AddTab(Tab t, string icon, string name)
        {
            var sp = new StackPanel { Orientation = Orientation.Horizontal };
            sp.Children.Add(Icons.Get(icon, Studio.Heading));
            sp.Children.Add(Ui.Label(name, size: Studio.Body, weight: FontWeights.SemiBold)
                .Also(label => label.Margin = new Thickness(Studio.Gap, 0, 0, 0)));
            var b = new SnatchIt.App.Editor.ToolButton { Content = sp, Style = (Style)FindResource("SD.Tool"), Height = 44, Focusable = true };
            Ui.AutomationName(b, name);
            b.Click += (_, _) => Switch(t);
            _tabs[t] = b;
            tabs.Children.Add(b);
        }
        AddTab(Tab.AllInOne, "AllInOne", "All-in-one");
        AddTab(Tab.Image, "Image", "Image");
        AddTab(Tab.Video, "Video", "Video");
        root.Children.Add(tabs);

        root.Children.Add(new Border
        {
            Child = _switches, Padding = new Thickness(Studio.Inset, Studio.Gap, Studio.Inset, Studio.Gap),
            CornerRadius = new CornerRadius(Studio.Radius), BorderThickness = new Thickness(1),
            Margin = new Thickness(0, Studio.Gap, 0, Studio.Inset),
        }.Brush(Border.BackgroundProperty, "SD.Surface").Brush(Border.BorderBrushProperty, "SD.Stroke"));

        var action = new StackPanel { Orientation = Orientation.Horizontal };
        action.Children.Add(Ui.Label("Capture", size: Studio.Heading, weight: FontWeights.SemiBold));
        action.Children.Add(_shortcut);
        var go = new Button { Height = 52, Style = (Style)FindResource("SD.CaptureButton"), IsDefault = true, Content = action };
        Ui.AutomationName(go, "Capture");
        go.Click += (_, _) => AppController.RunPreset(Now);
        root.Children.Add(go);

        // Keep the Capture action reachable even on short, high-DPI displays with presets open.
        MaxHeight = SystemParameters.WorkArea.Height;
        Content = new ScrollViewer
        {
            Content = root, Focusable = false, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        };
        Refresh();
        Loaded += (_, _) => Motion.Enter(root);
        KeyDown += (_, e) => { if (e.Key == Key.Escape) Close(); };
    }

    private Button Quiet(object content, Action click, string tip)
    {
        var b = new Button { Style = (Style)FindResource("SD.Ghost"), Content = content, ToolTip = tip, Padding = new Thickness(10, 6, 10, 6) };
        Ui.AutomationName(b, tip);
        b.Click += (_, _) => click();
        return b;
    }

    private static TextBlock Glyph(string g, double size) => new() { Text = g, FontFamily = Ui.IconFont, FontSize = size, VerticalAlignment = VerticalAlignment.Center };

    private static StackPanel Line(string glyph, string text)
    {
        var sp = new StackPanel { Orientation = Orientation.Horizontal };
        sp.Children.Add(Glyph(glyph, 14));
        sp.Children.Add(new TextBlock { Text = text, Margin = new Thickness(8, 0, 0, 1), VerticalAlignment = VerticalAlignment.Center });
        return sp;
    }

    private static Tab Current => Now.IsVideo ? Tab.Video : Now.Mode == CaptureMode.AllInOne ? Tab.AllInOne : Tab.Image;

    private void Switch(Tab t)
    {
        if (t != Current) Now.Mode = t switch { Tab.Video => CaptureMode.VideoArea, Tab.Image => CaptureMode.Area, _ => CaptureMode.AllInOne };
        Save();
        Refresh();
        Motion.Enter(_switches, 0, Studio.Transition);
    }

    private static void Save() => AppServices.SaveSettings(raiseChanged: false);

    /// <summary>Redraws everything from the settings (after a tab change, or when Settings changed a shortcut).</summary>
    public void Refresh()
    {
        foreach (var (t, b) in _tabs) b.IsChecked = t == Current;
        RefreshShortcut();
        BuildOptions();
        BuildPresets();
    }

    private void RefreshShortcut()
    {
        var keys = HotkeyFor(Now.Mode) is { } a && S.Hotkeys.TryGetValue(a, out var g) && !g.IsEmpty ? g.ToString() : "";
        _shortcut.Text = keys.Replace("PrintScreen", "Print Screen").Replace("+", " + ");
        _shortcut.Visibility = keys.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    private static HotkeyAction? HotkeyFor(CaptureMode m) => m switch
    {
        CaptureMode.AllInOne => HotkeyAction.CaptureAllInOne,
        CaptureMode.Area => HotkeyAction.CaptureRegion,
        CaptureMode.FullScreen => HotkeyAction.CaptureFullscreen,
        CaptureMode.Scrolling => HotkeyAction.CaptureScrolling,
        CaptureMode.Text => HotkeyAction.OcrRegion,
        CaptureMode.VideoArea => HotkeyAction.RecordVideo,
        _ => null,
    };

    private void BuildOptions()
    {
        _switches.Children.Clear();
        void Toggle(string label, bool value, Action<bool> set)
        {
            var row = new DockPanel { MinHeight = 40 };
            var sw = new ToggleSwitch(value, v => { set(v); Save(); }) { VerticalAlignment = VerticalAlignment.Center };
            Ui.AutomationName(sw, label);
            DockPanel.SetDock(sw, Dock.Right);
            row.Children.Add(sw);
            row.Children.Add(Ui.Label(label, size: Studio.Body));
            _switches.Children.Add(row);
        }
        void Pick<T>(string label, IEnumerable<(T, string)> items, T value, Action<T> set)
        {
            var row = new DockPanel { Margin = new Thickness(0, Studio.Tight, 0, Studio.Gap) };
            var combo = Ui.Combo(items, value, v => { set(v); Save(); RefreshShortcut(); });
            Ui.AutomationName(combo, label);
            combo.Width = 200;
            combo.Margin = new Thickness(0);
            DockPanel.SetDock(combo, Dock.Right);
            row.Children.Add(combo);
            row.Children.Add(Ui.Label(label, size: Studio.Body));
            _switches.Children.Add(row);
        }

        var tab = Current;
        if (tab == Tab.Video)
        {
            Pick("Record", new[] { (CaptureMode.VideoArea, "Area or window"), (CaptureMode.VideoFullScreen, "Full screen") }, Now.Mode, v => Now.Mode = v);
            Toggle("Microphone", Now.Microphone, v => Now.Microphone = v);
            Toggle("System audio", Now.SystemAudio, v => Now.SystemAudio = v);
            Toggle("Open in editor", Now.OpenEditor, v => Now.OpenEditor = v);
            Toggle(DelayText, Now.DelaySeconds > 0, v => Now.DelaySeconds = v ? DelayLength : 0);
        }
        else
        {
            if (tab == Tab.Image)
                Pick("Selection", new[] { (CaptureMode.Area, "Area or window"), (CaptureMode.FullScreen, "Full screen"), (CaptureMode.Scrolling, "Scrolling page"), (CaptureMode.Text, "Text only") }, Now.Mode, v => Now.Mode = v);
            Toggle("Open in editor", Now.OpenEditor, v => Now.OpenEditor = v);
            Toggle("Copy to clipboard", Now.CopyToClipboard, v => Now.CopyToClipboard = v);
            Toggle("Include pointer", Now.IncludeCursor, v => Now.IncludeCursor = v);
            Toggle(DelayText, Now.DelaySeconds > 0, v => Now.DelaySeconds = v ? DelayLength : 0);
        }
    }

    /// <summary>How long the delay switch waits; set under Settings › Capture.</summary>
    private static int DelayLength => Math.Clamp(S.Capture.DelaySeconds, 1, 60);
    private static string DelayText => $"{(Now.DelaySeconds > 0 ? Now.DelaySeconds : DelayLength)}-second delay";

    // ---------------- presets ----------------

    private void BuildPresets()
    {
        _presetList.Children.Clear();
        _presetsArrow.Text = _presetsOpen ? "\uE70E" : "\uE70D";
        _presetList.Visibility = _presetsOpen ? Visibility.Visible : Visibility.Collapsed;
        if (!_presetsOpen) return;
        foreach (var p in S.Presets!)
        {
            var d = new DockPanel();
            var go = Ui.Label("Capture", size: Studio.Small, weight: FontWeights.SemiBold)
                .Brush(TextBlock.ForegroundProperty, "SD.Accent");
            go.Visibility = Visibility.Hidden;
            DockPanel.SetDock(go, Dock.Right);
            d.Children.Add(go);
            if (!p.Hotkey.IsEmpty) { var k = Ui.Label(p.Hotkey.ToString(), true, 12).Also(t => { t.Margin = new Thickness(0, 0, 12, 0); t.VerticalAlignment = VerticalAlignment.Center; }); DockPanel.SetDock(k, Dock.Right); d.Children.Add(k); }
            d.Children.Add(Icons.Get(IconFor(p), 16).Also(i => DockPanel.SetDock(i, Dock.Left)));
            d.Children.Add(new TextBlock { Text = p.Name, Margin = new Thickness(10, 0, 0, 1), VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis });
            var b = new Button { Content = d, Style = (Style)FindResource("SD.Ghost"), HorizontalContentAlignment = HorizontalAlignment.Stretch, Padding = new Thickness(10, 7, 8, 7), ToolTip = "Right-click or press Shift+F10 for options." };
            b.SetResourceReference(ForegroundProperty, "SD.Text");
            void UpdateCue() => go.Visibility = b.IsMouseOver || b.IsKeyboardFocused ? Visibility.Visible : Visibility.Hidden;
            b.MouseEnter += (_, _) => UpdateCue();
            b.MouseLeave += (_, _) => UpdateCue();
            b.IsKeyboardFocusedChanged += (_, _) => UpdateCue();
            Ui.AutomationName(b, "Capture with " + p.Name);
            b.Click += (_, _) => AppController.RunPreset(p);
            b.ContextMenu = PresetOptions(p);
            _presetList.Children.Add(b);
        }
        if (S.Presets!.Count == 0) _presetList.Children.Add(Ui.Label("No presets yet. Choose capture settings, then press +.", true, 12).Also(t => t.Margin = new Thickness(10, 4, 0, 6)));
    }

    private static string IconFor(CapturePreset p) => p.DelaySeconds > 0 ? "Clock" : p.Mode switch
    {
        CaptureMode.AllInOne => "AllInOne", CaptureMode.Scrolling => "Scroll", CaptureMode.Text => "Grab", CaptureMode.VideoArea or CaptureMode.VideoFullScreen => "Video", CaptureMode.FullScreen => "Image", _ => "Area",
    };

    private ContextMenu PresetOptions(CapturePreset p)
    {
        var m = new ContextMenu();
        void Add(string text, Action a) { var i = new MenuItem { Header = text }; i.Click += (_, _) => a(); m.Items.Add(i); }
        Add("Capture", () => AppController.RunPreset(p));
        Add("Load these settings", () => { var id = Now.Id; S.CurrentCapture = p.Copy(); Now.Id = id; Now.Name = ""; Now.Hotkey = HotkeyGesture.None; Save(); Refresh(); });
        Add("Rename and shortcut…", () => { if (new PresetDialog(p, isNew: false) { Owner = this }.ShowDialog() == true) Commit(); });
        m.Items.Add(new Separator());
        Add("Delete", () => { S.Presets!.Remove(p); Commit(); });
        return m;
    }

    private void AddPreset()
    {
        var p = Now.Copy(Suggest());
        if (new PresetDialog(p, isNew: true) { Owner = this }.ShowDialog() != true) return;
        S.Presets!.Add(p);
        Commit();
    }

    private void Commit() { AppServices.SaveSettings(); Refresh(); }

    private static string Suggest()
    {
        var what = Now.Mode switch { CaptureMode.AllInOne => "All-in-one", CaptureMode.Area => "Area", CaptureMode.FullScreen => "Full screen", CaptureMode.Scrolling => "Scrolling page", CaptureMode.Text => "Grab text", CaptureMode.VideoArea => "Record area", _ => "Record screen" };
        if (Now.IsVideo || Now.Mode == CaptureMode.Text) return what;
        var to = Now.OpenEditor ? " to editor" : Now.CopyToClipboard ? " to clipboard" : " to library";
        return what + (Now.DelaySeconds > 0 ? $" in {Now.DelaySeconds} seconds" : to);
    }
}

/// <summary>Names a preset and gives it its own shortcut.</summary>
internal sealed class PresetDialog : Editor.DialogBase
{
    private readonly CapturePreset _p;
    private readonly TextBox _name;
    private HotkeyGesture _keys;
    private readonly TextBlock _problem = Ui.Label("", false, 12);

    public PresetDialog(CapturePreset p, bool isNew) : base(isNew ? "Save as preset" : "Edit preset", "Save")
    {
        _p = p;
        _keys = p.Hotkey;
        _name = Ui.TextBox(p.Name);
        Body.Children.Add(Ui.Labeled("Name", _name));
        var box = new HotkeyBox(p.Hotkey);
        box.GestureChanged += g => { _keys = g; _problem.Text = ""; };
        Body.Children.Add(Ui.Labeled("Shortcut (optional)", box));
        _problem.SetResourceReference(TextBlock.ForegroundProperty, "SD.Danger");
        Body.Children.Add(_problem);
        Loaded += (_, _) => { _name.Focus(); _name.SelectAll(); };
    }

    protected override bool Validate()
    {
        if (string.IsNullOrWhiteSpace(_name.Text)) { _problem.Text = "Give it a name."; return false; }
        var s = AppServices.Settings;
        if (!_keys.IsEmpty && (s.Hotkeys.ContainsValue(_keys) || s.Presets!.Any(x => x != _p && x.Hotkey == _keys)))
        {
            _problem.Text = $"{_keys} is already used in SnatchIt. Pick different keys.";
            return false;
        }
        _p.Name = _name.Text.Trim();
        _p.Hotkey = _keys;
        return true;
    }
}
