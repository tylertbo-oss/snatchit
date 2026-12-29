using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;
using NAudio.CoreAudioApi;
using SnatchIt.App.Library;
using SnatchIt.App.Shell;
using SnatchIt.Core.Geometry;
using SnatchIt.Core.Library;
using SnatchIt.Core.Media;
using SnatchIt.Core.Settings;

namespace SnatchIt.App.SettingsUi;

/// <summary>
/// Settings apply as soon as they change (saved after a short pause), like Windows Settings.
/// There is no OK/Cancel: every control edits the live settings object.
/// </summary>
public sealed class SettingsWindow : ThemedWindow
{
    private static SettingsWindow? _open;

    private readonly ListBox _nav = new() { BorderThickness = new Thickness(0), Background = Brushes.Transparent, Margin = new Thickness(10, 4, 10, 8) };
    private readonly ContentControl _page = new();
    private readonly DispatcherTimer _save = new() { Interval = TimeSpan.FromMilliseconds(500) };
    private readonly List<(string Name, string Glyph, Func<UIElement> Build)> _pages;

    private static AppSettings S => AppServices.Settings;

    public static void ShowPage(string? page)
    {
        if (_open == null) { _open = new SettingsWindow(); _open.Closed += (_, _) => _open = null; _open.Show(); }
        if (_open.WindowState == WindowState.Minimized) _open.WindowState = WindowState.Normal;
        _open.Activate();
        if (page != null) _open.Navigate(page);
    }

    private SettingsWindow()
    {
        Title = "SnatchIt Settings";
        Width = 960; Height = 720; MinWidth = 700; MinHeight = 480;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        _pages = new()
        {
            ("General", Ui.Glyph.Settings, GeneralPage),
            ("Capture", Ui.Glyph.Camera, CapturePage),
            ("Shortcuts", Ui.Glyph.Cursor, ShortcutsPage),
            ("Video", Ui.Glyph.Video, VideoPage),
            ("GIF", Ui.Glyph.Gif, GifPage),
            ("Instructions", Ui.Glyph.Steps, InstructionsPage),
            ("Library", Ui.Glyph.Library, LibraryPage),
            ("About", Ui.Glyph.Info, AboutPage),
        };
        foreach (var p in _pages)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(4, 0, 4, 0) };
            row.Children.Add(Ui.Icon(p.Glyph, 16).Also(i => { i.Margin = new Thickness(0, 0, 14, 0); i.VerticalAlignment = VerticalAlignment.Center; }));
            row.Children.Add(new TextBlock { Text = p.Name, FontSize = Studio.Body, VerticalAlignment = VerticalAlignment.Center });
            var item = new ListBoxItem { Content = row, Tag = p.Name, Height = 38, Style = (Style)FindResource("SD.NavItem") };
            Ui.AutomationName(item, p.Name);
            _nav.Items.Add(item);
        }
        _nav.SelectionChanged += (_, _) =>
        {
            if (_nav.SelectedItem is ListBoxItem li && _pages.FirstOrDefault(p => p.Name == (string)li.Tag) is { Build: not null } pg)
            {
                var view = new ScrollViewer
                {
                    VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                    Content = new StackPanel { Margin = new Thickness(32, 24, 32, 32), MaxWidth = 820, HorizontalAlignment = HorizontalAlignment.Stretch }.Also(sp =>
                    {
                        sp.Children.Add(Ui.Label(pg.Name, size: Studio.Title, weight: FontWeights.SemiBold).Also(t => t.Margin = new Thickness(0, 0, 0, 18)));
                        sp.Children.Add(pg.Build());
                    }),
                };
                _page.Content = view;
                Motion.Enter(view);
            }
        };

        var root = new DockPanel();
        var sideStack = new DockPanel();
        var brand = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(22, 20, 0, 14) };
        brand.Children.Add(new Border { Width = 28, Height = 28, CornerRadius = new CornerRadius(7), Child = Icons.Mark(18) }.Brush(Border.BackgroundProperty, "SD.Brand"));
        brand.Children.Add(Ui.Label("Settings", size: Studio.Heading, weight: FontWeights.SemiBold).Also(t => { t.Margin = new Thickness(12, 0, 0, 1); t.VerticalAlignment = VerticalAlignment.Center; }));
        DockPanel.SetDock(brand, Dock.Top);
        sideStack.Children.Add(brand);
        sideStack.Children.Add(_nav);
        var side = new Border { Width = 236, Child = sideStack };
        DockPanel.SetDock(side, Dock.Left);
        root.Children.Add(side);
        root.Children.Add(_page);
        Content = root;

        _save.Tick += (_, _) => { _save.Stop(); Commit(); };
        Closing += (_, _) => { if (_save.IsEnabled) { _save.Stop(); Commit(); } AppController.Hotkeys?.Apply(S); };
        _nav.SelectedIndex = 0;
    }

    private void Navigate(string name)
    {
        foreach (ListBoxItem li in _nav.Items)
            if (string.Equals((string)li.Tag, name, StringComparison.OrdinalIgnoreCase)) { _nav.SelectedItem = li; return; }
    }

    private void Changed() { _save.Stop(); _save.Start(); }

    private static void Commit()
    {
        try { AppServices.SaveSettings(); }
        catch (Exception ex) { Log.Error("Saving settings", ex); Notifier.Error("Settings weren't saved", ex.Message); }
    }

    // ---------------- building blocks ----------------

    private static Border Card(params UIElement[] children)
    {
        var sp = new StackPanel();
        bool first = true;
        foreach (var c in children)
        {
            // A hairline between settings rows, edge to edge, like Windows Settings.
            if (!first && c is DockPanel)
            {
                var line = new Border { Height = 1, Margin = new Thickness(-Studio.Inset, 2, -Studio.Inset, 2) }.Brush(Border.BackgroundProperty, "SD.Stroke");
                line.SetBinding(VisibilityProperty, new System.Windows.Data.Binding(nameof(Visibility)) { Source = c }); // a hidden row takes its line with it
                sp.Children.Add(line);
            }
            sp.Children.Add(c);
            first = false;
        }
        return new Border { Padding = new Thickness(Studio.Inset, Studio.Gap, Studio.Inset, Studio.Gap), Margin = new Thickness(0, 0, 0, 10), CornerRadius = new CornerRadius(Studio.Radius), BorderThickness = new Thickness(1), Child = sp }
            .Brush(Border.BackgroundProperty, "SD.Surface").Brush(Border.BorderBrushProperty, "SD.Stroke");
    }

    private static TextBlock Section(string text) => Ui.Label(text, size: Studio.Body, weight: FontWeights.SemiBold).Also(t => t.Margin = new Thickness(2, 20, 0, 8));

    /// <summary>A row with a title and description on the left and a control on the right.</summary>
    private static FrameworkElement Row(string title, string? description, UIElement control)
    {
        var d = new DockPanel { MinHeight = 52, Margin = new Thickness(0, 4, 0, 4), LastChildFill = true };
        if (control is FrameworkElement fe) { fe.VerticalAlignment = VerticalAlignment.Center; fe.Margin = new Thickness(16, 0, 0, 0); }
        DockPanel.SetDock(control, Dock.Right);
        d.Children.Add(control);
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(new TextBlock { Text = title, FontSize = Studio.Body, TextWrapping = TextWrapping.Wrap });
        if (!string.IsNullOrEmpty(description)) text.Children.Add(Ui.Label(description, true, Studio.Small).Also(t => t.Margin = new Thickness(0, Studio.Tight, 0, 0)));
        d.Children.Add(text);
        System.Windows.Automation.AutomationProperties.SetName(control, title);
        return d;
    }

    private const string ManagedNote = "Set by your organization.";

    private ToggleSwitch Switch(bool value, Action<bool> set) => new(value, v => { set(v); Changed(); });

    private ComboBox Pick<T>(IEnumerable<(T, string)> items, T value, Action<T> set) =>
        Ui.Combo(items, value, v => { set(v); Changed(); }).Also(c => { c.MinWidth = 200; c.Margin = new Thickness(0); });

    private TextBox Int(int value, int min, int max, Action<int> set) => Ui.IntBox(value, min, max, v => { set(v); Changed(); });

    // ---------------- pages ----------------

    private UIElement GeneralPage()
    {
        var sp = new StackPanel();
        sp.Children.Add(Card(
            Row("App theme", "Follow Windows, or always use light or dark.",
                Pick(new[] { (ThemePreference.System, "Use Windows setting"), (ThemePreference.Light, "Light"), (ThemePreference.Dark, "Dark") }, S.Theme, v => S.Theme = v)),
            Row("Start SnatchIt when I sign in", AppServices.Policy.StartWithWindows != null ? ManagedNote : "It starts in the system tray so your shortcuts work right away.",
                Switch(S.StartWithWindows, v => S.StartWithWindows = v).Also(t => t.IsEnabled = AppServices.Policy.StartWithWindows == null))));

        sp.Children.Add(Section("Saving"));
        var where = Ui.Label(S.StorageDirectory, true, 12).Also(t => t.TextTrimming = TextTrimming.CharacterEllipsis);
        var folderButtons = new StackPanel { Orientation = Orientation.Horizontal };
        folderButtons.Children.Add(Ui.Button("Open", () => AppServices.OpenInExplorer(S.StorageDirectory)));
        folderButtons.Children.Add(Ui.Button("Change…", () =>
        {
            var dlg = new OpenFolderDialog { Title = "Choose where SnatchIt saves captures", InitialDirectory = Directory.Exists(S.StorageDirectory) ? S.StorageDirectory : null };
            if (dlg.ShowDialog(this) != true) return;
            S.StorageDirectory = dlg.FolderName;
            where.Text = dlg.FolderName;
            Changed();
            Ui.Ask(this, "Storage folder changed", "New captures will be saved in the new folder. Captures you already have stay where they are and remain in your library. Any SnatchIt files already in the new folder will be added to the library shortly.", MessageBoxButton.OK);
            _ = Task.Delay(1000).ContinueWith(_ => LibraryMaintenance.ReconcileAsync(), TaskScheduler.Default);
        }).Also(b => { b.Margin = new Thickness(8, 0, 0, 0); b.IsEnabled = AppServices.Policy.StorageDirectory == null; }));
        var folderText = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        folderText.Children.Add(new TextBlock { Text = "Storage folder", FontSize = Studio.Body });
        folderText.Children.Add(Ui.Label(AppServices.Policy.StorageDirectory != null ? ManagedNote + " A folder for each month inside:" : "A folder for each month inside:", true, 12));
        folderText.Children.Add(where);
        var folderRow = new DockPanel { MinHeight = 52, Margin = new Thickness(0, 8, 0, 8) };
        folderButtons.VerticalAlignment = VerticalAlignment.Center;
        folderButtons.Margin = new Thickness(16, 0, 0, 0);
        DockPanel.SetDock(folderButtons, Dock.Right);
        folderRow.Children.Add(folderButtons);
        folderRow.Children.Add(folderText);
        sp.Children.Add(Card(folderRow));

        var preview = Ui.Label("", true, 12);
        void UpdatePreview() => preview.Text = "Example: " + S.BuildFileName(DateTime.Now, "Edge", "Example page", 1) + Extension();
        var pattern = Ui.TextBox(S.FileNamePattern, v => { S.FileNamePattern = v; UpdatePreview(); Changed(); });
        pattern.MinWidth = 300;
        UpdatePreview();
        var jpeg = Row("JPEG quality", "Higher looks better and makes bigger files.", Int(S.JpegQuality, 10, 100, v => S.JpegQuality = v));
        jpeg.Visibility = S.ImageFormat == ImageFileFormat.Jpeg ? Visibility.Visible : Visibility.Collapsed;
        var name = new StackPanel { Margin = new Thickness(0, 10, 0, 10) };
        name.Children.Add(new TextBlock { Text = "File name", FontSize = Studio.Body });
        name.Children.Add(Ui.Label("You can use {date:yyyy-MM-dd HH.mm.ss}, {app}, {title} and {counter}.", true, 12).Also(t => t.TextWrapping = TextWrapping.Wrap));
        pattern.Margin = new Thickness(0, 8, 0, 4);
        pattern.HorizontalAlignment = HorizontalAlignment.Stretch;
        name.Children.Add(pattern);
        name.Children.Add(preview);
        sp.Children.Add(Card(
            Row("Image format", "PNG keeps every pixel. JPEG makes smaller files.",
                Pick(new[] { (ImageFileFormat.Png, "PNG"), (ImageFileFormat.Jpeg, "JPEG"), (ImageFileFormat.Bmp, "BMP") }, S.ImageFormat, v => { S.ImageFormat = v; UpdatePreview(); jpeg.Visibility = v == ImageFileFormat.Jpeg ? Visibility.Visible : Visibility.Collapsed; })),
            jpeg,
            new DockPanel { Children = { name } }));
        return sp;
    }

    private static string Extension() => S.ImageFormat switch { ImageFileFormat.Jpeg => ".jpg", ImageFileFormat.Bmp => ".bmp", _ => ".png" };

    private UIElement CapturePage()
    {
        var c = S.Capture;
        var sp = new StackPanel();
        sp.Children.Add(Card(
            Row("After a capture", null, Pick(new[] { (AfterCaptureAction.OpenEditor, "Open the editor"), (AfterCaptureAction.SaveOnly, "Save it and show a notification"), (AfterCaptureAction.CopyOnly, "Copy it only") }, c.AfterCapture, v => c.AfterCapture = v)),
            Row("Copy every capture to the clipboard", null, Switch(c.CopyToClipboard, v => c.CopyToClipboard = v)),
            Row("Save every capture to the library", "Turn off to keep captures only on the clipboard and in the editor until you save.", Switch(c.AutoSave, v => c.AutoSave = v)),
            Row("Read text in captures", "Makes the text inside screenshots searchable in the library. Runs on this PC with Windows' own text recognition.", Switch(c.AutoOcr, v => c.AutoOcr = v)),
            Row("Play a shutter sound", null, Switch(c.PlaySound, v => c.PlaySound = v))));

        sp.Children.Add(Section("Selecting"));
        sp.Children.Add(Card(
            Row("Show the magnifier", "A zoomed view of the pixels under the pointer while you select.", Switch(c.ShowMagnifier, v => c.ShowMagnifier = v)),
            Row("Include the mouse pointer", null, Switch(c.IncludeCursor, v => c.IncludeCursor = v)),
            Row("Include the window shadow in window captures", null, Switch(c.CaptureWindowShadow, v => c.CaptureWindowShadow = v)),
            Row("Delay for delayed captures (seconds)", null, Int(c.DelaySeconds, 1, 60, v => c.DelaySeconds = v))));

        sp.Children.Add(Section("Scrolling captures"));
        sp.Children.Add(Card(
            Row("Wait between scrolls (milliseconds)", "Raise this for pages that load content as you scroll.", Int(c.ScrollStepDelayMs, 50, 3000, v => c.ScrollStepDelayMs = v)),
            Row("Mouse wheel notches per step", null, Int(c.ScrollWheelNotchesPerStep, 1, 20, v => c.ScrollWheelNotchesPerStep = v)),
            Row("Maximum height (pixels)", null, Int(c.ScrollMaxHeight, 2000, 60000, v => c.ScrollMaxHeight = v))));
        return sp;
    }

    // ---------------- shortcuts ----------------

    private static readonly (HotkeyAction Action, string Name)[] ActionNames =
    {
        (HotkeyAction.CaptureAllInOne, "All-in-one capture"),
        (HotkeyAction.CaptureRegion, "Capture an area"),
        (HotkeyAction.CaptureWindow, "Capture a window"),
        (HotkeyAction.CaptureFullscreen, "Capture all screens"),
        (HotkeyAction.CaptureActiveMonitor, "Capture the screen under the pointer"),
        (HotkeyAction.CaptureScrolling, "Scrolling capture"),
        (HotkeyAction.CaptureDelayed, "Delayed capture"),
        (HotkeyAction.RepeatLastCapture, "Repeat the last area"),
        (HotkeyAction.PickColor, "Pick a color from the screen"),
        (HotkeyAction.OcrRegion, "Copy text from an area"),
        (HotkeyAction.RecordVideo, "Start or stop a video recording"),
        (HotkeyAction.PauseResumeRecording, "Pause or resume a recording"),
        (HotkeyAction.StopRecording, "Stop a recording"),
        (HotkeyAction.StartInstructionRecording, "Start or stop recording instructions"),
        (HotkeyAction.AddInstructionStep, "Add an instruction step now"),
        (HotkeyAction.ToggleToolbar, "Show or hide the capture window"),
        (HotkeyAction.OpenLibrary, "Open the library"),
    };

    private UIElement ShortcutsPage()
    {
        var sp = new StackPanel();
        var warn = new StackPanel();
        sp.Children.Add(warn);
        var card = new StackPanel();
        void RefreshWarnings()
        {
            warn.Children.Clear();
            var conflicts = S.FindHotkeyConflicts();
            foreach (var (g, actions) in conflicts)
                warn.Children.Add(Notice($"{g} is set for more than one action: {string.Join(", ", actions.Select(NameOf))}. Only one of them will work.", true));
            var failed = AppController.Hotkeys?.Failed ?? Array.Empty<(HotkeyAction, HotkeyGesture)>();
            foreach (var (a, g) in failed)
                warn.Children.Add(Notice($"{g} ({NameOf(a)}) is being used by another program, so Windows didn't give it to SnatchIt. Pick different keys.", true));
            foreach (var p in AppController.Hotkeys?.FailedPresets ?? Array.Empty<CapturePreset>())
                warn.Children.Add(Notice($"{p.Hotkey} (preset \"{p.Name}\") is being used by another program. Right-click the preset in the capture window to pick different keys.", true));
            if (S.Hotkeys.Values.Any(g => g.VirtualKey == VirtualKeys.Snapshot) && HotkeyManager.WindowsOwnsPrintScreen())
            {
                var n = Notice("Windows opens the Snipping Tool when you press Print Screen. To use Print Screen for SnatchIt, switch that off. If the Snipping Tool still opens, sign out of Windows and back in.", false);
((StackPanel)((DockPanel)n.Child).Children[1]).Children.Add(Ui.Button("Use Print Screen for SnatchIt", () => { if (HotkeyManager.ReleasePrintScreen()) { AppController.Hotkeys?.Apply(S); RefreshWarnings(); } else AppServices.OpenWithShell("ms-settings:easeofaccess-keyboard"); }).Also(b => { b.HorizontalAlignment = HorizontalAlignment.Left; b.Margin = new Thickness(0, 8, 0, 0); }));
                warn.Children.Add(n);
            }
        }
        foreach (var (action, name) in ActionNames)
        {
            var box = new HotkeyBox(S.Hotkeys.TryGetValue(action, out var g) ? g : HotkeyGesture.None);
            box.GestureChanged += ng =>
            {
                S.Hotkeys[action] = ng;
                Commit(); // apply immediately so the new key works as soon as the box loses focus
                RefreshWarnings();
            };
            card.Children.Add(Row(name, null, box));
        }
        RefreshWarnings();
        sp.Children.Add(Ui.Label("Select a shortcut and press the keys you want. Backspace clears a shortcut. Shortcuts work everywhere in Windows, even when SnatchIt is only in the tray.", true, 12).Also(t => { t.TextWrapping = TextWrapping.Wrap; t.Margin = new Thickness(2, 0, 0, 10); }));
        var rows = card.Children.Cast<UIElement>().ToArray();
        card.Children.Clear();
        sp.Children.Add(Card(rows));
        sp.Children.Add(Ui.Button("Restore default shortcuts", () =>
        {
            S.Hotkeys = AppSettings.DefaultHotkeys();
            Commit();
            Navigate("General"); Navigate("Shortcuts");
        }).Also(b => b.HorizontalAlignment = HorizontalAlignment.Left));
        return sp;
    }

    private static string NameOf(HotkeyAction a) => ActionNames.FirstOrDefault(x => x.Action == a).Name ?? a.ToString();

    private static Border Notice(string text, bool warning)
    {
        var d = new DockPanel();
        var icon = Ui.Icon(warning ? "\uE7BA" : Ui.Glyph.Info, 16).Also(i => { i.Margin = new Thickness(0, 1, 12, 0); i.VerticalAlignment = VerticalAlignment.Top; });
        DockPanel.SetDock(icon, Dock.Left);
        d.Children.Add(icon);
        var body = new StackPanel();
        body.Children.Add(new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap });
        d.Children.Add(body);
        var b = new Border { Padding = new Thickness(14, 10, 14, 10), Margin = new Thickness(0, 0, 0, 8), CornerRadius = new CornerRadius(6), Child = d,
            Background = new SolidColorBrush(warning ? Color.FromArgb(0x30, 0xFF, 0xB9, 0x00) : Color.FromArgb(0x26, 0x0F, 0x6C, 0xBD)) };
        return b;
    }

    // ---------------- video ----------------

    private UIElement VideoPage()
    {
        var r = S.Recording;
        var sp = new StackPanel();
        var encoderNote = Ui.Label("Checking which encoders this PC can use…", true, 12).Also(t => t.TextWrapping = TextWrapping.Wrap);
        _ = Task.Run(async () =>
        {
            var e = await AppServices.Encoders();
            var text = AppServices.Ffmpeg == null ? "FFmpeg wasn't found, so WebM and GIF export and trimming are unavailable. Reinstall SnatchIt, or set the FFmpeg location below."
                : e.AnyNvenc ? $"This PC's NVIDIA card can export video ({string.Join(", ", new[] { e.H264Nvenc ? "H.264" : null, e.HevcNvenc ? "HEVC" : null, e.Av1Nvenc ? "AV1" : null }.Where(x => x != null))}). Recording uses the graphics card too, so games keep their frame rate."
                : "Recording uses your graphics card when it can and the processor when it can't. Exporting from the video editor uses the processor on this PC, which takes a little longer.";
            await Dispatcher.InvokeAsync(() => encoderNote.Text = text);
        });
        sp.Children.Add(Card(
            Row("Frame rate", "60 frames per second keeps motion smooth. 30 makes smaller files.", Pick(new[] { (24, "24 fps"), (30, "30 fps"), (60, "60 fps"), (120, "120 fps") }, r.FrameRate, v => r.FrameRate = v)),
            Row("Quality", null, Pick(new[] { (RecordingQuality.Low, "Smaller files"), (RecordingQuality.Medium, "Balanced"), (RecordingQuality.High, "High"), (RecordingQuality.Lossless, "Near lossless (large files)") }, r.Quality, v => r.Quality = v)),
            Row("Video format", "H.264 plays everywhere. HEVC and AV1 make smaller files but some apps can't play them.", Pick(new[] { (VideoCodec.H264, "H.264 (MP4)"), (VideoCodec.Hevc, "HEVC (MP4)"), (VideoCodec.Av1, "AV1 (MP4)") }, r.Codec, v => r.Codec = v)),
            Row("Encoder", null, Pick(new[] { (EncoderPreference.Auto, "Automatic"), (EncoderPreference.Hardware, "Graphics card"), (EncoderPreference.Software, "Processor") }, r.Encoder, v => r.Encoder = v)),
            encoderNote,
            Row("Countdown before recording (seconds)", null, Int(r.CountdownSeconds, 0, 10, v => r.CountdownSeconds = v)),
            Row("Show a border around the recorded area", "The border itself isn't recorded.", Switch(r.ShowRecordingBorder, v => r.ShowRecordingBorder = v))));

        sp.Children.Add(Section("Audio"));
        var mics = AudioDevices(DataFlow.Capture);
        var outs = AudioDevices(DataFlow.Render);
        sp.Children.Add(Card(
            Row("Record my microphone", null, Switch(r.RecordMicrophone, v => r.RecordMicrophone = v)),
            Row("Microphone", null, Pick(mics, r.MicrophoneDeviceId ?? "", v => r.MicrophoneDeviceId = v.Length == 0 ? null : v)),
            Ui.Slider("Microphone volume", 0, 200, r.MicrophoneVolume * 100, v => { r.MicrophoneVolume = v / 100; Changed(); }, "0'%'"),
            Row("Record system audio", "Sound from apps, games and videos.", Switch(r.RecordSystemAudio, v => r.RecordSystemAudio = v)),
            Row("Speakers to record from", null, Pick(outs, r.SystemAudioDeviceId ?? "", v => r.SystemAudioDeviceId = v.Length == 0 ? null : v)),
            Ui.Slider("System audio volume", 0, 200, r.SystemAudioVolume * 100, v => { r.SystemAudioVolume = v / 100; Changed(); }, "0'%'"),
            Row("Keep microphone and system audio on separate tracks", "Useful if you edit the video later. Most players only play the first track.", Switch(r.SeparateAudioTracks, v => r.SeparateAudioTracks = v))));

        sp.Children.Add(Section("Pointer"));
        sp.Children.Add(Card(
            Row("Show the mouse pointer", null, Switch(r.ShowCursor, v => r.ShowCursor = v)),
            Row("Highlight the pointer", null, Switch(r.HighlightCursor, v => r.HighlightCursor = v)),
            Ui.ColorPicker("Highlight color", ToColor(r.CursorHighlightColor), c => { r.CursorHighlightColor = FromColor(c); Changed(); }),
            Row("Show mouse clicks", "A ring appears where you click.", Switch(r.ShowClicks, v => r.ShowClicks = v)),
            Ui.ColorPicker("Left click color", ToColor(r.LeftClickColor), c => { r.LeftClickColor = FromColor(c); Changed(); }, false),
            Ui.ColorPicker("Right click color", ToColor(r.RightClickColor), c => { r.RightClickColor = FromColor(c); Changed(); }, false)));

        sp.Children.Add(Section("FFmpeg"));
        var ffPath = Ui.TextBox(S.FfmpegPath, v => { S.FfmpegPath = v.Trim(); Changed(); }, "Use the copy installed with SnatchIt");
        ffPath.MinWidth = 320;
        var ffRow = new StackPanel { Orientation = Orientation.Horizontal };
        ffRow.Children.Add(ffPath);
        ffRow.Children.Add(Ui.Button("Browse…", () =>
        {
            var dlg = new OpenFileDialog { Filter = "ffmpeg.exe|ffmpeg.exe|Programs (*.exe)|*.exe", Title = "Find ffmpeg.exe" };
            if (dlg.ShowDialog(this) == true) { ffPath.Text = dlg.FileName; }
        }).Also(b => b.Margin = new Thickness(8, 0, 0, 0)));
        var found = AppServices.Ffmpeg?.FfmpegPath;
        sp.Children.Add(Card(
            new TextBlock { Text = "FFmpeg location" },
            Ui.Label(found != null ? $"In use: {found}" : "FFmpeg wasn't found.", true, 12).Also(t => t.TextWrapping = TextWrapping.Wrap),
            ffRow.Also(x => x.Margin = new Thickness(0, 8, 0, 0))));
        return sp;
    }

    private static List<(string, string)> AudioDevices(DataFlow flow)
    {
        var list = new List<(string, string)> { ("", "Windows default") };
        try
        {
            using var en = new MMDeviceEnumerator();
            foreach (var d in en.EnumerateAudioEndPoints(flow, DeviceState.Active))
                using (d) list.Add((d.ID, d.FriendlyName));
        }
        catch (Exception ex) { Log.Error("Listing audio devices", ex); }
        return list;
    }

    private static Color ToColor(ArgbColor c) => Color.FromArgb(c.A, c.R, c.G, c.B);
    private static ArgbColor FromColor(Color c) => new(c.A, c.R, c.G, c.B);

    // ---------------- gif ----------------

    private UIElement GifPage()
    {
        var g = S.Gif;
        var sp = new StackPanel();
        sp.Children.Add(Card(
            Row("Starting preset", "The GIF creator opens with these settings. You can change them for each GIF.",
                Pick(GifPresets.All.Select(p => (p.Name, $"{p.Name}: {p.Description}")), g.Preset, v => g.Preset = v)),
            Row("Frame rate", null, Int(g.FrameRate, 1, 50, v => g.FrameRate = v)),
            Row("Maximum width (pixels)", null, Int(g.MaxWidth, 120, 3840, v => g.MaxWidth = v)),
            Row("Colors", "Fewer colors make smaller files.", Pick(new[] { (256, "256"), (128, "128"), (64, "64"), (32, "32") }, g.Colors, v => g.Colors = v)),
            Row("Dithering", "Smooths gradients. None gives the sharpest text and smallest files.",
                Pick(new[] { ("sierra2_4a", "Balanced"), ("floyd_steinberg", "Smooth"), ("bayer", "Patterned"), ("none", "None") }, g.Dither, v => g.Dither = v)),
            Row("Repeat", null, Pick(new[] { (0, "Forever"), (-1, "Play once"), (2, "3 times") }, g.Loop, v => g.Loop = v))));
        return sp;
    }

    // ---------------- instructions ----------------

    private UIElement InstructionsPage()
    {
        var i = S.Instructions;
        var templates = AppServices.Templates.LoadAll();
        var sp = new StackPanel();
        sp.Children.Add(Card(
            Row("Capture for each step", null, Pick(new[] { (InstructionCaptureArea.ActiveWindow, "The window I clicked"), (InstructionCaptureArea.ActiveMonitor, "The screen I clicked on"), (InstructionCaptureArea.AllMonitors, "All screens") }, i.CaptureArea, v => i.CaptureArea = v)),
            Row("Mark where I clicked", "Draws a ring around the spot you clicked in each screenshot.", Switch(i.MarkClickPoint, v => i.MarkClickPoint = v)),
            Row("Also capture on right-click", null, Switch(i.CaptureOnRightClick, v => i.CaptureOnRightClick = v)),
            Row("Also capture when I press Enter", "Useful for forms and command prompts.", Switch(i.CaptureOnEnterKey, v => i.CaptureOnEnterKey = v))));
        sp.Children.Add(Section("Documents"));
        sp.Children.Add(Card(
            Row("Default template", null, Pick(templates.Select(t => (t.Id, t.Name)), i.DefaultTemplateId, v => i.DefaultTemplateId = v)),
            Row("Author", "Shown on exported documents.", Ui.TextBox(i.Author, v => { i.Author = v; Changed(); }).Also(t => t.MinWidth = 220)),
            Row("Company or team", null, Ui.TextBox(i.Company, v => { i.Company = v; Changed(); }).Also(t => t.MinWidth = 220)),
            new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 8, 0, 0) }.Also(r =>
            {
                r.Children.Add(Ui.Button("Edit templates…", () => { new SnatchIt.App.Instructions.TemplateManagerWindow(i.DefaultTemplateId) { Owner = this }.ShowDialog(); Navigate("General"); Navigate("Instructions"); }, primary: true));
                r.Children.Add(Ui.Button("Open the templates folder", () => { Directory.CreateDirectory(AppServices.Templates.Directory); AppServices.OpenInExplorer(AppServices.Templates.Directory); }).Also(b => b.Margin = new Thickness(8, 0, 0, 0)));
            }),
            Ui.Label("Duplicate a built-in template to make your own SOP layout with your logo, colors and headings. Templates are saved as JSON files in the templates folder.", true, 12).Also(t => { t.TextWrapping = TextWrapping.Wrap; t.Margin = new Thickness(0, 6, 0, 0); })));
        return sp;
    }

    // ---------------- library ----------------

    private UIElement LibraryPage()
    {
        var c = S.Cleanup;
        var sp = new StackPanel();
        var stats = AppServices.Library.Stats();
        sp.Children.Add(Card(
            new TextBlock { Text = $"{stats.Count} captures using {CleanupPlanner.FormatBytes(stats.TotalBytes)}" },
            Ui.Label($"{stats.Images} screenshots, {stats.Videos} videos, {stats.Gifs} GIFs, {stats.Instructions} instruction sets", true, 12)));

        sp.Children.Add(Section("Automatic cleanup"));
        var summary = Ui.Label("", true, 12).Also(t => t.TextWrapping = TextWrapping.Wrap);
        async void Preview()
        {
            var plan = await LibraryMaintenance.RunCleanupAsync(dryRun: true);
            summary.Text = plan == null ? "" : plan.ToDelete.Count == 0 ? "With these rules, nothing would be deleted right now." : "With these rules, right now: " + plan.Summary;
        }
        Action<bool> sw(Action<bool> set) => v => { set(v); Changed(); Preview(); };
        sp.Children.Add(Card(
            Row("Delete old captures automatically", "Runs a few seconds after SnatchIt starts.", new ToggleSwitch(c.Enabled, sw(v => c.Enabled = v))),
            Row("Delete captures older than (days)", null, Ui.IntBox(c.MaxAgeDays, 1, 3650, v => { c.MaxAgeDays = v; Changed(); Preview(); })),
            Row("Keep the library under (GB)", "The oldest captures go first.", Ui.IntBox((int)Math.Round(c.MaxLibrarySizeGb), 1, 4000, v => { c.MaxLibrarySizeGb = v; Changed(); Preview(); })),
            Row("Never delete favorites", null, new ToggleSwitch(c.KeepFavorites, sw(v => c.KeepFavorites = v))),
            Row("Never delete tagged captures", null, new ToggleSwitch(c.KeepTagged, sw(v => c.KeepTagged = v))),
            Row("Never delete captures in collections", null, new ToggleSwitch(c.KeepInCollections, sw(v => c.KeepInCollections = v))),
            Row("Move deleted files to the Recycle Bin", null, new ToggleSwitch(c.UseRecycleBin, sw(v => c.UseRecycleBin = v))),
            summary));
        Preview();
        return sp;
    }

    private UIElement AboutPage()
    {
        var v = typeof(SettingsWindow).Assembly.GetName().Version;
        var sp = new StackPanel();
        sp.Children.Add(Card(
            Ui.Label("SnatchIt", size: 16, weight: FontWeights.SemiBold),
            Ui.Label($"Version {v?.ToString(3)}", true, 12),
            Ui.Label("Everything runs on this PC. SnatchIt has no accounts and no subscriptions, and the only thing it sends over the internet is the update check below.", false, 13).Also(t => { t.TextWrapping = TextWrapping.Wrap; t.Margin = new Thickness(0, 8, 0, 0); })));
        sp.Children.Add(Card(
            Row("Settings and library database", AppServices.DataDirectory, Ui.Button("Open", () => AppServices.OpenInExplorer(AppServices.DataDirectory))),
            Row("Log file", AppServices.LogPath, Ui.Button("Open", () => AppServices.OpenInExplorer(AppServices.LogPath)))));
        var updateNote = Ui.Label("", true, 12);
        Button? getUpdate = null;
        getUpdate = Ui.Button("Get update", async () =>
        {
            getUpdate!.IsEnabled = false;
            updateNote.Text = "Checking…";
            updateNote.Text = await UpdateChecker.CheckNowAsync();
            getUpdate.IsEnabled = true;
        });
        var updateText = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        updateText.Children.Add(new TextBlock { Text = $"SnatchIt {UpdateChecker.Current.ToString(3)}", FontSize = Studio.Body });
        updateText.Children.Add(updateNote.Also(t => t.Text = "Checks GitHub for a newer version and installs it."));
        var updateRow = new DockPanel { MinHeight = 52, Margin = new Thickness(0, 4, 0, 4) };
        getUpdate.VerticalAlignment = VerticalAlignment.Center;
        DockPanel.SetDock(getUpdate, Dock.Right);
        updateRow.Children.Add(getUpdate);
        updateRow.Children.Add(updateText);
        if (AppServices.Policy.UpdatesDisabled)
        {
            getUpdate.Visibility = Visibility.Collapsed;
            updateNote.Text = "Updates are managed by your organization. SnatchIt doesn't connect to the internet.";
        }
        sp.Children.Add(Card(updateRow,
            Row("Check for updates automatically", AppServices.Policy.UpdatesDisabled ? ManagedNote : "Once a day. Only asks GitHub which version is newest; nothing about you or your captures is sent.",
                new ToggleSwitch(S.CheckForUpdates, v => { S.CheckForUpdates = v; Changed(); }).Also(t => t.IsEnabled = !AppServices.Policy.UpdatesDisabled))));
        sp.Children.Add(Card(
            Row("Something not working?", "Copies a report to paste into a message: your Windows version, screens, graphics card and the last things SnatchIt logged. No captures, and file names and folders are taken out.",
                Ui.Button("Copy problem report", () => { ClipboardHelper.SetText(ProblemReport.Build()); Ui.Ask(this, "Problem report copied", "Paste it into a message to whoever gave you SnatchIt, and add what you were doing when it went wrong.", MessageBoxButton.OK); })),
            Row("Welcome screen", "The shortcuts to know, and setting up Print Screen.", Ui.Button("Show it again", WelcomeWindow.Open))));
        sp.Children.Add(Card(
            Row("Open-source software", "SnatchIt is built with FFmpeg, SQLite, NAudio, PDFsharp and others.", Ui.Button("View licenses", () => AppServices.OpenInExplorer(Path.Combine(AppServices.AppDirectory, "licenses"))))));
        return sp;
    }
}

/// <summary>Keyboard-accessible switch with a short, optional thumb transition.</summary>
public sealed class ToggleSwitch : CheckBox
{
    private readonly TranslateTransform _slide = new();

    public override void OnApplyTemplate()
    {
        base.OnApplyTemplate();
        if (GetTemplateChild("Thumb") is FrameworkElement thumb)
        {
            thumb.RenderTransform = _slide;
            Motion.SlideTo(_slide, IsChecked == true ? 20 : 0, animate: false);
        }
    }

    public ToggleSwitch(bool value, Action<bool> changed)
    {
        IsChecked = value;
        Style = (Style)Application.Current.FindResource("SD.Switch");
        Checked += (_, _) => { Motion.SlideTo(_slide, 20); changed(true); };
        Unchecked += (_, _) => { Motion.SlideTo(_slide, 0); changed(false); };
    }
}

/// <summary>Records a keyboard shortcut. Global hotkeys are paused while it has focus so the keys reach it.</summary>
public sealed class HotkeyBox : TextBox
{
    public HotkeyGesture Gesture { get; private set; }
    public event Action<HotkeyGesture>? GestureChanged;

    public HotkeyBox(HotkeyGesture gesture)
    {
        Gesture = gesture;
        SetResourceReference(StyleProperty, typeof(TextBox)); // a subclass doesn't pick up the theme's text box style by itself
        IsReadOnly = true;
        IsReadOnlyCaretVisible = false;
        MinWidth = 200;
        Cursor = Cursors.Hand;
        Show();
        GotKeyboardFocus += (_, _) => { AppController.Hotkeys?.Suspend(); Text = "Press keys…"; };
        LostKeyboardFocus += (_, _) => { Show(); AppController.Hotkeys?.Apply(AppServices.Settings); };
    }

    private void Show() => Text = Gesture.IsEmpty ? "Not set" : Gesture.ToString();

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        e.Handled = true;
        var key = e.Key == Key.System ? e.SystemKey : e.Key == Key.ImeProcessed ? e.ImeProcessedKey : e.Key;
        if (key == Key.Tab && Keyboard.Modifiers is ModifierKeys.None or ModifierKeys.Shift) { e.Handled = false; return; }
        if (key is Key.Back or Key.Delete && Keyboard.Modifiers == ModifierKeys.None) { Set(HotkeyGesture.None); return; }
        if (key is Key.Escape) { Keyboard.ClearFocus(); return; }
        if (key is Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt or Key.LeftShift or Key.RightShift or Key.LWin or Key.RWin)
        {
            Text = ModText(Keyboard.Modifiers) + "…";
            return;
        }
        var mods = HotkeyModifiers.None;
        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Control)) mods |= HotkeyModifiers.Control;
        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Alt)) mods |= HotkeyModifiers.Alt;
        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Shift)) mods |= HotkeyModifiers.Shift;
        if (Keyboard.IsKeyDown(Key.LWin) || Keyboard.IsKeyDown(Key.RWin)) mods |= HotkeyModifiers.Win;
        var g = new HotkeyGesture(mods, KeyInterop.VirtualKeyFromKey(key));
        if (!g.IsReasonableGlobalHotkey)
        {
            Text = "Add Ctrl, Alt, Shift or Win";
            return;
        }
        Set(g);
    }

    // Print Screen arrives only as KeyUp in WPF.
    protected override void OnPreviewKeyUp(KeyEventArgs e)
    {
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (key == Key.Snapshot)
        {
            var mods = HotkeyModifiers.None;
            if (Keyboard.Modifiers.HasFlag(ModifierKeys.Control)) mods |= HotkeyModifiers.Control;
            if (Keyboard.Modifiers.HasFlag(ModifierKeys.Alt)) mods |= HotkeyModifiers.Alt;
            if (Keyboard.Modifiers.HasFlag(ModifierKeys.Shift)) mods |= HotkeyModifiers.Shift;
            Set(new HotkeyGesture(mods, VirtualKeys.Snapshot));
            e.Handled = true;
        }
        else if (Text.EndsWith('…') && Text != "Press keys…" && Keyboard.Modifiers == ModifierKeys.None) Text = "Press keys…";
    }

    private static string ModText(ModifierKeys m) =>
        string.Join("+", new[] { m.HasFlag(ModifierKeys.Control) ? "Ctrl" : null, m.HasFlag(ModifierKeys.Alt) ? "Alt" : null, m.HasFlag(ModifierKeys.Shift) ? "Shift" : null, m.HasFlag(ModifierKeys.Windows) ? "Win" : null }.Where(x => x != null));

    private void Set(HotkeyGesture g)
    {
        Gesture = g;
        Show();
        GestureChanged?.Invoke(g);
        // Move on, like Windows' own shortcut boxes.
        MoveFocus(new TraversalRequest(FocusNavigationDirection.Next));
    }
}
