using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using SnatchIt.App.SettingsUi;
using SnatchIt.Core.Settings;

namespace SnatchIt.App.Shell;

/// <summary>Shown once on a new PC: the keys worth knowing, the Print Screen choice, and where things live.</summary>
public sealed class WelcomeWindow : ThemedWindow
{
    private static WelcomeWindow? _open;
    private static AppSettings S => AppServices.Settings;
    private readonly ContentControl _printScreen = new() { Focusable = false };

    public static void Open()
    {
        if (_open == null) { _open = new WelcomeWindow(); _open.Closed += (_, _) => _open = null; _open.Show(); }
        _open.Activate();
    }

    private WelcomeWindow()
    {
        Title = "Welcome to SnatchIt";
        Width = 600;
        MaxHeight = SystemParameters.WorkArea.Height;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;

        var root = new StackPanel { Margin = new Thickness(32, 24, 32, 24) };
        var head = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 18) };
        head.Children.Add(new Border { Width = 52, Height = 52, CornerRadius = new CornerRadius(12), Child = Icons.Mark(32), Margin = new Thickness(0, 0, 16, 0) }.Brush(Border.BackgroundProperty, "SD.Brand"));
        var words = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        words.Children.Add(Ui.Label("Welcome to SnatchIt", size: Studio.Title, weight: FontWeights.SemiBold));
        words.Children.Add(Ui.Label("Your screenshots and recordings stay on this PC.", true, 13));
        head.Children.Add(words);
        root.Children.Add(head);

        var shortcuts = new StackPanel();
        shortcuts.Children.Add(Key(HotkeyAction.CaptureAllInOne, "AllInOne", "Take a screenshot", "Click a window or drag to select an area."));
        shortcuts.Children.Add(Key(HotkeyAction.RecordVideo, "Video", "Record your screen", "Press it again to stop."));
        shortcuts.Children.Add(Key(HotkeyAction.OcrRegion, "Grab", "Copy text from the screen", "Drag over the words to copy them."));
        root.Children.Add(new Border
        {
            Child = shortcuts, Padding = new Thickness(Studio.Inset, Studio.Gap, Studio.Inset, Studio.Gap),
            CornerRadius = new CornerRadius(Studio.Radius), BorderThickness = new Thickness(1)
        }.Brush(Border.BorderBrushProperty, "SD.Stroke").Brush(Border.BackgroundProperty, "SD.Surface"));
        root.Children.Add(_printScreen);
        ShowPrintScreen(null);

        var start = new DockPanel { Margin = new Thickness(0, 14, 0, 0) };
        var sw = new ToggleSwitch(S.StartWithWindows, v => { S.StartWithWindows = v; AppServices.SaveSettings(); }) { IsEnabled = AppServices.Policy.StartWithWindows == null };
        Ui.AutomationName(sw, "Start SnatchIt when I sign in");
        DockPanel.SetDock(sw, Dock.Right);
        start.Children.Add(sw);
        start.Children.Add(Line("Start SnatchIt when I sign in", "Keep capture shortcuts ready after sign-in."));
        root.Children.Add(start);
        root.Children.Add(Ui.Label("SnatchIt stays in the system tray. Click the icon to capture, or right-click for settings and Quit.", true, 12).Also(t => t.Margin = new Thickness(0, 16, 0, 20)));

        var bar = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        bar.Children.Add(Ui.Button("Change shortcuts", () => { Close(); AppController.ShowSettings("Shortcuts"); }));
        bar.Children.Add(Ui.Button("Start capturing", () => { Close(); AppController.TogglePanel(forceShow: true); }, primary: true).Also(b => { b.IsDefault = true; b.Margin = new Thickness(8, 0, 0, 0); }));
        root.Children.Add(bar);
        Content = new ScrollViewer { Content = root, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        Loaded += (_, _) => Motion.Enter(root);

        Closed += (_, _) =>
        {
            if (S.Welcomed) return;
            S.Welcomed = true;
            AppServices.SaveSettings(raiseChanged: false);
        };
    }

    private static StackPanel Line(string title, string detail)
    {
        var sp = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        sp.Children.Add(Ui.Label(title, size: Studio.Body, weight: FontWeights.SemiBold));
        sp.Children.Add(Ui.Label(detail, true, Studio.Small));
        return sp;
    }

    private static FrameworkElement Key(HotkeyAction action, string icon, string title, string detail)
    {
        var d = new DockPanel { Margin = new Thickness(0, 7, 0, 7) };
        d.Children.Add(Icons.Get(icon, 26).Also(i => { i.Margin = new Thickness(0, 0, 16, 0); DockPanel.SetDock(i, Dock.Left); }));
        var keys = S.Hotkeys.TryGetValue(action, out var g) && !g.IsEmpty ? g.ToString().Replace("PrintScreen", "Print Screen").Replace("+", " + ") : "No shortcut";
        bool taken = AppController.Hotkeys?.Failed.Any(f => f.Action == action) == true && !HotkeyManager.WindowsOwnsPrintScreen();
        var cap = new Border { CornerRadius = new CornerRadius(6), BorderThickness = new Thickness(1, 1, 1, 2), Padding = new Thickness(10, 4, 10, 5), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(16, 0, 0, 0), Child = Ui.Label(keys, size: Studio.Small, weight: FontWeights.SemiBold) }
            .Brush(Border.BorderBrushProperty, "SD.StrokeStrong").Brush(Border.BackgroundProperty, "SD.Surface");
        DockPanel.SetDock(cap, Dock.Right);
        d.Children.Add(cap);
        d.Children.Add(Line(title, taken ? "Another program is using these keys. Pick others with Change shortcuts." : detail));
        return d;
    }

    /// <summary>Windows gives Print Screen to the Snipping Tool by default, so ask for it here.</summary>
    private void ShowPrintScreen(string? done)
    {
        bool uses = S.Hotkeys.Values.Any(g => g.VirtualKey == VirtualKeys.Snapshot);
        if (done == null && (!uses || !HotkeyManager.WindowsOwnsPrintScreen())) { _printScreen.Content = null; return; }
        var sp = new DockPanel();
        if (done == null)
        {
            var b = Ui.Button("Use it for SnatchIt", () =>
            {
                if (!HotkeyManager.ReleasePrintScreen()) { AppServices.OpenWithShell("ms-settings:easeofaccess-keyboard"); return; }
                AppController.ApplyHotkeys(firstRun: true);
                ShowPrintScreen("Try Print Screen now. If the Snipping Tool still opens, sign out of Windows and back in.");
            }, primary: true).Also(x => x.Margin = new Thickness(16, 0, 0, 0));
            DockPanel.SetDock(b, Dock.Right);
            sp.Children.Add(b);
            sp.Children.Add(Line("Print Screen opens the Snipping Tool", "Windows keeps that key for itself until you say otherwise."));
        }
        else sp.Children.Add(Line("Print Screen is set to SnatchIt", done));
        _printScreen.Content = new Border { CornerRadius = new CornerRadius(Studio.Radius), BorderThickness = new Thickness(1), Padding = new Thickness(16, 12, 16, 12), Margin = new Thickness(0, 10, 0, 0), Child = sp }
            .Brush(Border.BorderBrushProperty, "SD.Brand").Brush(Border.BackgroundProperty, "SD.Surface");
    }
}
