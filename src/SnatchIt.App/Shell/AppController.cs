using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using SnatchIt.App.Capture;
using SnatchIt.App.Editor;
using SnatchIt.App.Instructions;
using SnatchIt.App.Library;
using SnatchIt.App.Recording;
using SnatchIt.App.SettingsUi;
using SnatchIt.Core.Library;
using SnatchIt.Core.Settings;

namespace SnatchIt.App.Shell;

/// <summary>Owns the long-lived pieces (tray, shortcuts, capture window) and routes every command in the app.</summary>
public static class AppController
{
    public const string AppId = "SnatchIt";

    public static CaptureService Capture { get; } = new();
    private static MessageWindow? _messages;
    private static TrayIcon? _tray;
    private static HotkeyManager? _hotkeys;
    private static CapturePanel? _panel;
    private static bool _exiting;

    public static HotkeyManager? Hotkeys => _hotkeys;

    public static void Start(string[] args)
    {
        AppServices.Initialize();
        if (args.Contains("--autostart", StringComparer.OrdinalIgnoreCase) && !AppServices.Settings.StartWithWindows)
        {
            // Started by the all-users sign-in entry, but this person has turned starting at sign-in off.
            Application.Current.Shutdown();
            return;
        }
        ThemeManager.Initialize();
        ThemeManager.Apply(AppServices.Settings.Theme);

        _messages = new MessageWindow("SnatchIt.Messages");
        _tray = new TrayIcon(_messages, "Assets/SnatchIt.ico") { Tooltip = "SnatchIt", Menu = BuildTrayMenu() };
        _tray.LeftClick += (_, _) => TogglePanel(forceShow: true);
        _tray.DoubleClick += (_, _) => ShowEditor();
        Notifier.Tray = _tray;

        _hotkeys = new HotkeyManager(_messages);
        _hotkeys.Pressed += a => Execute(a);
        _hotkeys.PresetPressed += id => { if (AppServices.Settings.Presets!.FirstOrDefault(p => p.Id == id) is { } p) RunPreset(p); };
        ApplyHotkeys(firstRun: true);

        Capture.BeforeCapture = HidePanelAsync;
        Capture.BusyChanged += OnCaptureBusy;
        RecordingController.StateChanged += () =>
        {
            _tray?.SetIcon(RecordingController.IsRecording ? "Assets/TrayRecording.ico" : "Assets/SnatchIt.ico");
            _tray!.Tooltip = RecordingController.IsRecording ? "SnatchIt — recording" : "SnatchIt";
        };
        AppServices.SettingsChanged += (_, _) => OnSettingsChanged();
        ApplyStartWithWindows();

        bool welcome = !AppServices.Settings.Welcomed;
        bool quiet = args.Contains("--tray", StringComparer.OrdinalIgnoreCase) || args.Contains("--autostart", StringComparer.OrdinalIgnoreCase);
        HandleArgs(args, startup: true);
        if (!quiet && args.Length == 0 && !welcome) TogglePanel(forceShow: true);
        if (welcome) Application.Current.Dispatcher.BeginInvoke(WelcomeWindow.Open, System.Windows.Threading.DispatcherPriority.ApplicationIdle);

        _ = Task.Run(BackgroundMaintenance);
    }

    // ---------------- commands ----------------

    public static void Execute(HotkeyAction action)
    {
        try
        {
            switch (action)
            {
                case HotkeyAction.CaptureAllInOne: _ = Capture.RunPresetAsync(null); break;
                case HotkeyAction.CaptureRegion: _ = Capture.CaptureRegionAsync(); break;
                case HotkeyAction.CaptureWindow: _ = Capture.CaptureActiveWindowAsync(); break;
                case HotkeyAction.CaptureFullscreen: _ = Capture.CaptureFullscreenAsync(); break;
                case HotkeyAction.CaptureActiveMonitor: _ = Capture.CaptureActiveMonitorAsync(); break;
                case HotkeyAction.CaptureScrolling: _ = Capture.CaptureScrollingAsync(); break;
                case HotkeyAction.CaptureDelayed: _ = Capture.CaptureDelayedAsync(); break;
                case HotkeyAction.RepeatLastCapture: _ = Capture.RepeatLastAsync(); break;
                case HotkeyAction.PickColor: _ = Capture.PickColorAsync(); break;
                case HotkeyAction.OcrRegion: _ = Capture.OcrRegionAsync(); break;
                case HotkeyAction.RecordVideo:
                    if (RecordingController.IsRecording) _ = RecordingController.StopAsync();
                    else _ = RecordingController.StartAsync();
                    break;
                case HotkeyAction.PauseResumeRecording: RecordingController.TogglePause(); break;
                case HotkeyAction.StopRecording: _ = RecordingController.StopAsync(); break;
                case HotkeyAction.StartInstructionRecording: InstructionController.ToggleRecording(); break;
                case HotkeyAction.AddInstructionStep: _ = InstructionController.AddStepNowAsync(); break;
                case HotkeyAction.ToggleToolbar: TogglePanel(); break;
                case HotkeyAction.OpenLibrary: ShowLibrary(); break;
            }
        }
        catch (Exception ex)
        {
            Log.Error("Command " + action, ex);
            Notifier.Error("SnatchIt", ex.Message);
        }
    }

    /// <summary>Command-line arguments, from startup or from a second launch (e.g. a Start menu shortcut).</summary>
    public static void HandleArgs(string[] args, bool startup = false)
    {
        for (int i = 0; i < args.Length; i++)
        {
            var a = args[i].ToLowerInvariant();
            string? Next() => i + 1 < args.Length ? args[++i] : null;
            switch (a)
            {
                case "--tray": case "--autostart": break;
                case "--exit": Exit(); return;
                case "--show": if (AppServices.Settings.Welcomed) TogglePanel(forceShow: true); break; // the welcome screen comes first
                case "--editor": ShowEditor(); break;
                case "--library": ShowLibrary(); break;
                case "--settings": ShowSettings(); break;
                case "--welcome": WelcomeWindow.Open(); break;
                case "--record": Execute(HotkeyAction.RecordVideo); break;
                case "--instructions": InstructionController.ShowBuilder(); break;
                case "--gif": GifController.ShowCreator(null); break;
                case "--capture":
                    var mode = (Next() ?? "all").ToLowerInvariant();
                    Execute(mode switch
                    {
                        "window" => HotkeyAction.CaptureWindow,
                        "fullscreen" or "screen" => HotkeyAction.CaptureFullscreen,
                        "monitor" => HotkeyAction.CaptureActiveMonitor,
                        "scrolling" or "scroll" => HotkeyAction.CaptureScrolling,
                        "delayed" => HotkeyAction.CaptureDelayed,
                        "ocr" or "text" => HotkeyAction.OcrRegion,
                        "region" or "area" => HotkeyAction.CaptureRegion,
                        _ => HotkeyAction.CaptureAllInOne,
                    });
                    break;
                case "--open":
                    if (Next() is { } f) OpenFile(f);
                    break;
                default:
                    if (!a.StartsWith("--") && File.Exists(args[i])) OpenFile(args[i]);
                    break;
            }
        }
        if (!startup && args.Length == 0) TogglePanel(forceShow: true);
    }

    public static void OpenFile(string path)
    {
        var ext = Path.GetExtension(path).ToLowerInvariant();
        if (ext == SnatchIt.Core.Docs.InstructionFile.Extension) InstructionController.OpenFile(path);
        else if (ext is ".mp4" or ".webm" or ".mkv" or ".mov") VideoController.OpenEditor(path, AppServices.Library.GetByPath(path));
        else if (EditorWindow.IsImageFile(path)) EditorWindow.OpenFile(path);
        else AppServices.OpenWithShell(path);
    }

    /// <summary>Opens a library item with the right SnatchIt tool.</summary>
    public static void OpenItem(CaptureItem item)
    {
        switch (item.Kind)
        {
            case CaptureKind.Image: EditorWindow.Open(new EditorRequest(null, item, null, null)); break;
            case CaptureKind.Video: VideoController.OpenEditor(item.FilePath, item); break;
            case CaptureKind.Gif: AppServices.OpenWithShell(item.FilePath); break;
            case CaptureKind.Instruction: InstructionController.OpenFile(item.ProjectPath ?? item.FilePath); break;
        }
    }

    private static LibraryWindow? _library;
    public static void ShowLibrary()
    {
        if (_library == null) { _library = new LibraryWindow(); _library.Closed += (_, _) => _library = null; }
        _library.Show();
        if (_library.WindowState == WindowState.Minimized) _library.WindowState = WindowState.Normal;
        _library.Activate();
    }

    public static void ShowSettings(string? page = null) => SettingsWindow.ShowPage(page);

    /// <summary>The editor on your newest capture; with nothing captured yet, the capture window instead.</summary>
    public static void ShowEditor() { if (!EditorWindow.ShowMain()) TogglePanel(forceShow: true); }

    public static void TogglePanel(bool forceShow = false)
    {
        if (_panel is { IsVisible: true, IsActive: true } && !forceShow) { _panel.Close(); return; }
        if (_panel == null) { _panel = new CapturePanel(); _panel.Closed += (_, _) => _panel = null; }
        _panel.Show();
        if (_panel.WindowState == WindowState.Minimized) _panel.WindowState = WindowState.Normal;
        _panel.Activate();
    }

    private static Action? _bringBack;
    private static bool _panelHidden;

    /// <summary>Runs a preset. Started from the editor, the editor steps aside first and comes back afterwards.</summary>
    public static void RunPreset(CapturePreset p, bool fromEditor = false)
    {
        if (Capture.IsBusy) return;
        if (p.IsVideo && RecordingController.IsRecording) { Notifier.Info("Already recording", "Stop the recording before starting another."); return; }
        if (fromEditor) _bringBack = EditorWindow.StepAside();
        _ = Capture.RunPresetAsync(p.Copy());
    }

    /// <summary>Our own windows must be gone from the screen, not just hidden, before it's copied.</summary>
    private static async Task HidePanelAsync()
    {
        _panelHidden = _panel is { IsVisible: true };
        if (_panelHidden) _panel!.Hide();
        if (_panelHidden || _bringBack != null) await Task.Delay(260);
    }

    private static void OnCaptureBusy(bool busy)
    {
        if (busy) { Capture.ResetOutcome(); return; }
        _bringBack?.Invoke();
        _bringBack = null;
        // Cancelled: put the capture window back. Captured: it has done its job.
        if (_panelHidden && _panel != null) { if (Capture.Captured) _panel.Close(); else _panel.Show(); }
        _panelHidden = false;
    }

    /// <summary>Presets plus the capture window, for the editor's Capture button and the tray.</summary>
    public static ContextMenu PresetMenu(bool fromEditor)
    {
        var m = new ContextMenu { Padding = new Thickness(Studio.Tight), FontSize = Studio.Body };
        foreach (var p in AppServices.Settings.Presets!)
        {
            var i = new MenuItem { Header = p.Name.Replace("_", "__"), InputGestureText = p.Hotkey.IsEmpty ? "" : p.Hotkey.ToString() };
            i.Click += (_, _) => RunPreset(p, fromEditor);
            m.Items.Add(i);
        }
        if (m.Items.Count > 0) m.Items.Add(new Separator());
        var w = new MenuItem { Header = "Capture window…" };
        w.Click += (_, _) => TogglePanel(forceShow: true);
        m.Items.Add(w);
        return m;
    }

    public static void Exit()
    {
        if (_exiting) return;
        if (RecordingController.IsRecording &&
            Ui.Ask(null, "A recording is in progress", "Stop the recording and save it before quitting?", MessageBoxButton.YesNo, "Stop and quit", "Keep recording") != MessageBoxResult.Yes)
            return;
        foreach (Window w in Application.Current.Windows.Cast<Window>().ToList())
        {
            w.Close();
            if (w.IsVisible) return; // the user cancelled (unsaved edits)
        }
        _exiting = true;
        _ = ExitAsync();
    }

    private static async Task ExitAsync()
    {
        try { if (RecordingController.IsRecording) await RecordingController.StopAsync(); } catch (Exception ex) { Log.Error("Stopping recording on exit", ex); }
        _hotkeys?.Dispose();
        _tray?.Dispose();
        _messages?.Dispose();
        StaWorker.Shutdown();
        Application.Current.Shutdown();
    }

    // ---------------- tray ----------------

    private static ContextMenu BuildTrayMenu()
    {
        var m = new ContextMenu { Padding = new Thickness(Studio.Tight), FontSize = Studio.Body };
        MenuItem Item(string text, Action a, HotkeyAction? hk = null, string? glyph = null)
        {
            var mi = new MenuItem { Header = text, MinHeight = 30 };
            if (glyph != null) mi.Icon = Ui.Icon(glyph, 14);
            mi.Click += (_, _) => a();
            if (hk is { } h) mi.Tag = h;
            return mi;
        }
        m.Items.Add(Item("Capture", () => Execute(HotkeyAction.CaptureAllInOne), HotkeyAction.CaptureAllInOne, Ui.Glyph.Camera).Also(i => i.FontWeight = FontWeights.SemiBold));
        var presets = new MenuItem { Header = "Presets" };
        m.Items.Add(presets);
        m.Items.Add(new Separator());
        m.Items.Add(Item("Capture a region", () => Execute(HotkeyAction.CaptureRegion), HotkeyAction.CaptureRegion));
        m.Items.Add(Item("Capture window", () => Execute(HotkeyAction.CaptureWindow), HotkeyAction.CaptureWindow, Ui.Glyph.Window));
        m.Items.Add(Item("Capture full screen", () => Execute(HotkeyAction.CaptureFullscreen), HotkeyAction.CaptureFullscreen, Ui.Glyph.FullScreen));
        m.Items.Add(Item("Scrolling capture", () => Execute(HotkeyAction.CaptureScrolling), HotkeyAction.CaptureScrolling, Ui.Glyph.Scroll));
        m.Items.Add(Item("Delayed capture", () => Execute(HotkeyAction.CaptureDelayed), HotkeyAction.CaptureDelayed, Ui.Glyph.Timer));
        m.Items.Add(Item("Pick a screen color", () => Execute(HotkeyAction.PickColor), HotkeyAction.PickColor)
            .Also(i => i.Icon = Icons.Get("Eyedropper", Studio.Body)));
        m.Items.Add(Item("Copy text from screen (OCR)", () => Execute(HotkeyAction.OcrRegion), HotkeyAction.OcrRegion, Ui.Glyph.Ocr));
        m.Items.Add(new Separator());
        m.Items.Add(Item("Record video", () => Execute(HotkeyAction.RecordVideo), HotkeyAction.RecordVideo, Ui.Glyph.Video));
        m.Items.Add(Item("Record full screen", () => _ = RecordingController.StartFullScreenAsync(), null, Ui.Glyph.FullScreen));
        m.Items.Add(Item("Make a GIF from a video…", () => GifController.ShowCreator(null), null, Ui.Glyph.Gif));
        m.Items.Add(Item("Record step-by-step instructions", () => InstructionController.ToggleRecording(), HotkeyAction.StartInstructionRecording, Ui.Glyph.Steps));
        m.Items.Add(Item("Instruction builder", () => InstructionController.ShowBuilder(), null));
        m.Items.Add(new Separator());
        m.Items.Add(Item("Editor", ShowEditor, null, Ui.Glyph.Image));
        m.Items.Add(Item("Library", ShowLibrary, HotkeyAction.OpenLibrary, Ui.Glyph.Library));
        m.Items.Add(Item("Show capture panel", () => TogglePanel(forceShow: true), HotkeyAction.ToggleToolbar));
        m.Items.Add(Item("Settings", () => ShowSettings(), null, Ui.Glyph.Settings));
        m.Items.Add(new Separator());
        m.Items.Add(Item("Quit SnatchIt", Exit));
        m.Opened += (_, _) =>
        {
            presets.Items.Clear();
            foreach (var p in AppServices.Settings.Presets!)
                presets.Items.Add(Item(p.Name.Replace("_", "__"), () => RunPreset(p)).Also(i => i.InputGestureText = p.Hotkey.IsEmpty ? "" : p.Hotkey.ToString()));
            presets.Visibility = presets.Items.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            foreach (var mi in m.Items.OfType<MenuItem>())
                mi.InputGestureText = mi.Tag is HotkeyAction h && AppServices.Settings.Hotkeys.TryGetValue(h, out var g) && !g.IsEmpty ? g.ToString().Replace("PrintScreen", "Print Screen").Replace("+", " + ") : "";
        };
        return m;
    }

    // ---------------- settings ----------------

    private static void OnSettingsChanged()
    {
        ThemeManager.Apply(AppServices.Settings.Theme);
        ApplyHotkeys(firstRun: false);
        ApplyStartWithWindows();
        _panel?.Refresh();
    }

    public static void ApplyHotkeys(bool firstRun)
    {
        if (_hotkeys == null) return;
        _hotkeys.Apply(AppServices.Settings);
        if (_hotkeys.Failed.Count > 0 && !firstRun)
            Notifier.Error("Some shortcuts are taken", string.Join(", ", _hotkeys.Failed.Select(f => f.Gesture.ToString())) + " are used by another program. Pick different keys in Settings.");
        else if (_hotkeys.Failed.Count > 0)
            Log.Info("Shortcuts unavailable at startup: " + string.Join(", ", _hotkeys.Failed.Select(f => f.Gesture.ToString())));
    }

    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";

    private static void ApplyStartWithWindows()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKey, writable: true);
            if (key == null) return;
            var exe = Environment.ProcessPath;
            if (MachineStartEntry())
            {
                // Installed for all users: the installer's sign-in entry starts SnatchIt for everyone and
                // "--autostart" quits straight away for anyone who turned it off. A second, per-user entry would start it twice.
                if (key.GetValue(AppId) != null) key.DeleteValue(AppId, false);
                return;
            }
            if (AppServices.Settings.StartWithWindows && exe != null && !Debugger.IsAttached)
                key.SetValue(AppId, $"\"{exe}\" --tray");
            else if (key.GetValue(AppId) != null)
                key.DeleteValue(AppId, false);
        }
        catch (Exception ex) { Log.Error("Updating start-with-Windows", ex); }
    }

    private static bool MachineStartEntry()
    {
        try { using var k = Registry.LocalMachine.OpenSubKey(RunKey); return k?.GetValue(AppId) != null; }
        catch { return false; }
    }

    // ---------------- maintenance ----------------

    /// <summary>Indexes files added to the storage folder outside SnatchIt, then applies the cleanup policy.</summary>
    private static async Task BackgroundMaintenance()
    {
        await Task.Delay(TimeSpan.FromSeconds(8));
        await UpdateChecker.BackgroundAsync();
        try { await LibraryMaintenance.ReconcileAsync(); }
        catch (Exception ex) { Log.Error("Library reconcile", ex); }
        try { await LibraryMaintenance.RunCleanupAsync(dryRun: false); }
        catch (Exception ex) { Log.Error("Automatic cleanup", ex); }
        try
        {
            foreach (var f in Directory.EnumerateFiles(AppServices.TempDirectory))
                if (File.GetLastWriteTimeUtc(f) < DateTime.UtcNow.AddDays(-2)) File.Delete(f);
        }
        catch (Exception ex) { Log.Error("Remove old temporary files", ex); }
    }
}
