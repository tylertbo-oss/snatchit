using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using SnatchIt.App.SettingsUi;
using SnatchIt.App.Shell;
using SnatchIt.Core.Settings;
using CaptureMode = SnatchIt.Core.Settings.CaptureMode;

namespace SnatchIt.App.Capture;

/// <summary>
/// The capture window, laid out like Snagit's: tabs on the left, four switches, one round Capture button,
/// and a thin strip with Presets (folded away until asked for) and the editor. Everything else is in Settings.
/// </summary>
public sealed class CapturePanel : ThemedWindow
{
    private enum Tab { AllInOne, Image, Video }

    private static AppSettings S => AppServices.Settings;
    private static CapturePreset Now => S.CurrentCapture;
    private static bool _detailsOpen, _presetsOpen;

    private readonly Dictionary<Tab, ToggleButton> _tabs = new();
    private readonly Border _card = new() { CornerRadius = new CornerRadius(10), BorderThickness = new Thickness(1), Padding = new Thickness(16, 14, 14, 14) };
    private readonly StackPanel _switches = new() { VerticalAlignment = VerticalAlignment.Center, Width = 230 };
    private readonly StackPanel _details = new() { VerticalAlignment = VerticalAlignment.Center, Width = 190, Margin = new Thickness(0, 0, 14, 0) };
    private readonly Button _chevron;
    private readonly TextBlock _shortcut = new() { FontSize = 12, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 8, 0, 0) };
    private readonly StackPanel _presetList = new() { Margin = new Thickness(12, 0, 12, 10) };
    private readonly TextBlock _presetsArrow = new() { FontSize = 9, Margin = new Thickness(8, 1, 0, 0), VerticalAlignment = VerticalAlignment.Center };

    public CapturePanel()
    {
        Title = "SnatchIt";
        SizeToContent = SizeToContent.WidthAndHeight;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        _shortcut.SetResourceReference(TextBlock.ForegroundProperty, "SD.TextSecondary");
        _presetsArrow.FontFamily = Ui.IconFont;

        var root = new DockPanel();

        // ---- bottom strip: Presets, add, editor, settings ----
        var strip = new DockPanel { Margin = new Thickness(6, 4, 8, 6) };
        var right = new StackPanel { Orientation = Orientation.Horizontal };
        right.Children.Add(Quiet(Line(Ui.Glyph.Pen, "Open editor"), AppController.ShowEditor, "Open the SnatchIt editor"));
        right.Children.Add(Quiet(Glyph(Ui.Glyph.Settings, 14), () => AppController.ShowSettings(), "Settings: shortcuts, saving, video, library and more"));
        DockPanel.SetDock(right, Dock.Right);
        strip.Children.Add(right);
        var presetsLabel = new StackPanel { Orientation = Orientation.Horizontal };
        presetsLabel.Children.Add(Glyph("\uE8FD", 14));
        presetsLabel.Children.Add(new TextBlock { Text = "Presets", Margin = new Thickness(8, 0, 0, 1), VerticalAlignment = VerticalAlignment.Center });
        presetsLabel.Children.Add(_presetsArrow);
        var left = new StackPanel { Orientation = Orientation.Horizontal };
        left.Children.Add(Quiet(presetsLabel, () => { _presetsOpen = !_presetsOpen; BuildPresets(); if (_presetsOpen) Motion.Enter(_presetList, 6, 160); }, "Show or hide your presets"));
        left.Children.Add(Quiet(Glyph(Ui.Glyph.Add, 12), AddPreset, "Save the settings above as a new preset"));
        strip.Children.Add(left);
        var bottom = new StackPanel();
        bottom.Children.Add(strip);
        bottom.Children.Add(_presetList);
        DockPanel.SetDock(bottom, Dock.Bottom);
        root.Children.Add(bottom);

        // ---- tabs down the left ----
        var tabs = new StackPanel { Margin = new Thickness(8, 8, 0, 0), Width = 96 };
        void AddTab(Tab t, string icon, string name)
        {
            var sp = new StackPanel();
            sp.Children.Add(Icons.Get(icon, 22));
            sp.Children.Add(new TextBlock { Text = name, FontSize = 13, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 5, 0, 0) });
            var b = new SnatchIt.App.Editor.ToolButton { Content = sp, Style = (Style)FindResource("SD.SideTab"), Height = 66, Focusable = false };
            Ui.AutomationName(b, name);
            b.Click += (_, _) => Switch(t);
            _tabs[t] = b;
            tabs.Children.Add(b);
        }
        AddTab(Tab.AllInOne, "AllInOne", "All-in-one");
        AddTab(Tab.Image, "Image", "Image");
        AddTab(Tab.Video, "Video", "Video");
        DockPanel.SetDock(tabs, Dock.Left);
        Panel.SetZIndex(tabs, 1); // the chosen tab sits over the card's edge and joins it
        root.Children.Add(tabs);

        // ---- the card: [details] ‹ [switches] (Capture) ----
        _card.Brush(Border.BackgroundProperty, "SD.Surface").Brush(Border.BorderBrushProperty, "SD.Stroke");
        _card.Margin = new Thickness(0, 8, 8, 0);
        _card.Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 10, ShadowDepth = 1, Opacity = 0.16, Direction = 270 };
        var inside = new StackPanel { Orientation = Orientation.Horizontal };
        inside.Children.Add(_details);
        _chevron = new Button { Style = (Style)FindResource("SD.Ghost"), Padding = new Thickness(6, 14, 6, 14), Margin = new Thickness(0, 0, 10, 0), VerticalAlignment = VerticalAlignment.Center, ToolTip = "More capture options", Focusable = false };
        _chevron.Click += (_, _) => { _detailsOpen = !_detailsOpen; BuildOptions(); if (_detailsOpen) Motion.Enter(_details, 0, 160); };
        inside.Children.Add(_chevron);
        inside.Children.Add(_switches);

        var go = new Button { Width = 116, Height = 116, Style = (Style)FindResource("SD.CaptureButton"), Tag = new CornerRadius(58), IsDefault = true,
            Content = new TextBlock { Text = "Capture", FontSize = 18 } };
        go.Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 14, ShadowDepth = 3, Opacity = 0.3, Direction = 270, Color = Color.FromRgb(0xC0, 0x30, 0x18) };
        Ui.AutomationName(go, "Capture");
        go.Click += (_, _) => AppController.RunPreset(Now);
        var goCol = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(22, 0, 6, 0) };
        goCol.Children.Add(go);
        goCol.Children.Add(_shortcut);
        inside.Children.Add(goCol);
        _card.Child = inside;
        root.Children.Add(_card);

        Content = root;
        Refresh();
        Loaded += (_, _) => Motion.Enter(root, 8, 180);
        PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) Close(); };
    }

    private Button Quiet(object content, Action click, string tip)
    {
        var b = new Button { Style = (Style)FindResource("SD.Ghost"), Content = content, ToolTip = tip, Padding = new Thickness(10, 6, 10, 6), Focusable = false };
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
        Motion.Enter(_card, 0, 140);
    }

    private static void Save() => AppServices.SaveSettings(raiseChanged: false);

    /// <summary>Redraws everything from the settings (after a tab change, or when Settings changed a shortcut).</summary>
    public void Refresh()
    {
        foreach (var (t, b) in _tabs) b.IsChecked = t == Current;
        // The card's corner next to the chosen tab is square, so the tab and card read as one piece.
        _card.CornerRadius = new CornerRadius(Current == Tab.AllInOne ? 0 : 10, 10, 10, 10);
        var keys = HotkeyFor(Now.Mode) is { } a && S.Hotkeys.TryGetValue(a, out var g) && !g.IsEmpty ? g.ToString() : "";
        _shortcut.Text = keys.Replace("PrintScreen", "Print Screen").Replace("+", " + ");
        _shortcut.Visibility = keys.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        BuildOptions();
        BuildPresets();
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
        _details.Children.Clear();
        void Toggle(string label, bool value, Action<bool> set)
        {
            var row = new DockPanel { Height = 34 };
            var sw = new ToggleSwitch(value, v => { set(v); Save(); }) { VerticalAlignment = VerticalAlignment.Center };
            Ui.AutomationName(sw, label);
            DockPanel.SetDock(sw, Dock.Right);
            row.Children.Add(sw);
            row.Children.Add(new TextBlock { Text = label, FontSize = 14, VerticalAlignment = VerticalAlignment.Center });
            _switches.Children.Add(row);
        }
        void Pick<T>(string label, IEnumerable<(T, string)> items, T value, Action<T> set)
        {
            _details.Children.Add(Ui.Label(label, true, 12).Also(t => t.Margin = new Thickness(2, _details.Children.Count == 0 ? 0 : 10, 0, 4)));
            _details.Children.Add(Ui.Combo(items, value, v => { set(v); Save(); Dispatcher.BeginInvoke(Refresh); }).Also(c => { c.Margin = new Thickness(0); Ui.AutomationName(c, label); }));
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
            Toggle("Mouse pointer", Now.IncludeCursor, v => Now.IncludeCursor = v);
            Toggle(DelayText, Now.DelaySeconds > 0, v => Now.DelaySeconds = v ? DelayLength : 0);
        }
        bool any = _details.Children.Count > 0;
        _chevron.Visibility = any ? Visibility.Visible : Visibility.Collapsed;
        _details.Visibility = any && _detailsOpen ? Visibility.Visible : Visibility.Collapsed;
        _chevron.Content = Glyph(_detailsOpen ? "\uE76B" : "\uE76C", 13);
    }

    /// <summary>How long the delay switch waits; set under Settings › Capture.</summary>
    private static int DelayLength => Math.Clamp(S.Capture.DelaySeconds, 1, 60);
    private static string DelayText => $"{(Now.DelaySeconds > 0 ? Now.DelaySeconds : DelayLength)} second delay";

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
            var go = new Border { CornerRadius = new CornerRadius(10), Padding = new Thickness(10, 2, 10, 3), Child = new TextBlock { Text = "Capture", FontSize = 11.5, Foreground = Brushes.White, FontWeight = FontWeights.SemiBold }, Visibility = Visibility.Hidden, VerticalAlignment = VerticalAlignment.Center }
                .Brush(Border.BackgroundProperty, "SD.Brand");
            DockPanel.SetDock(go, Dock.Right);
            d.Children.Add(go);
            if (!p.Hotkey.IsEmpty) { var k = Ui.Label(p.Hotkey.ToString(), true, 12).Also(t => { t.Margin = new Thickness(0, 0, 12, 0); t.VerticalAlignment = VerticalAlignment.Center; }); DockPanel.SetDock(k, Dock.Right); d.Children.Add(k); }
            d.Children.Add(Icons.Get(IconFor(p), 16).Also(i => DockPanel.SetDock(i, Dock.Left)));
            d.Children.Add(new TextBlock { Text = p.Name, Margin = new Thickness(10, 0, 0, 1), VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis });
            var b = new Button { Content = d, Style = (Style)FindResource("SD.Ghost"), Foreground = (Brush)FindResource("SD.Text"), HorizontalContentAlignment = HorizontalAlignment.Stretch, Padding = new Thickness(10, 7, 8, 7), Focusable = false, ToolTip = "Right-click to rename, set a shortcut or delete." };
            b.MouseEnter += (_, _) => go.Visibility = Visibility.Visible;
            b.MouseLeave += (_, _) => go.Visibility = Visibility.Hidden;
            Ui.AutomationName(b, p.Name);
            b.Click += (_, _) => AppController.RunPreset(p);
            b.ContextMenu = PresetOptions(p);
            _presetList.Children.Add(b);
        }
        if (S.Presets!.Count == 0) _presetList.Children.Add(Ui.Label("No presets yet. Set things up above, then press +.", true, 12).Also(t => t.Margin = new Thickness(10, 4, 0, 6)));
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
