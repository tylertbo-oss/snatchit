using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using SnatchIt.App.Capture;
using SnatchIt.App.Editor;
using SnatchIt.App.Interop;
using SnatchIt.App.Shell;
using SnatchIt.Core.Annotations;
using SnatchIt.Core.Docs;
using SnatchIt.Core.Geometry;
using SnatchIt.Core.Imaging;
using SnatchIt.Core.Settings;
using TextBlock = System.Windows.Controls.TextBlock;

namespace SnatchIt.App.Instructions;

/// <summary>What was under the pointer when a step was captured.</summary>
internal sealed record ClickContext(IntPtr Window, string? App, string? WindowTitle, string? ElementName, string? ControlType);

/// <summary>
/// Captures a step for every click (and optionally Enter) while recording a procedure. The screenshot is
/// taken as soon as the click arrives, before the clicked app has usually repainted, and the clicked
/// control's name is read through UI Automation to draft the step text.
/// </summary>
internal sealed class InstructionRecorder : IDisposable
{
    private readonly InstructionDocument _doc;
    private readonly InstructionSettings _s;
    private IDisposable? _mouse, _keys;
    private RecorderPanel? _panel;
    private bool _paused;
    private InstructionStep? _lastStep;
    private (int X, int Y, long Qpc)? _lastClick;
    private readonly long _doubleClickTicks = (long)(Native.GetDoubleClickTime() / 1000.0 * Native.QpcFrequency);

    public InstructionDocument Document => _doc;
    private readonly int _startCount;
    /// <summary>Steps captured in this recording (the document may already hold earlier ones).</summary>
    public int StepCount => _doc.Steps.Count - _startCount;
    public int FirstNewIndex => _startCount;
    public event Action? Finished;
    public event Action? Cancelled;

    public InstructionRecorder(InstructionDocument doc)
    {
        _doc = doc;
        _startCount = doc.Steps.Count;
        _s = AppServices.Settings.Instructions;
    }

    public void Start()
    {
        _mouse = InputHook.ListenMouse();
        InputHook.MouseDown += OnMouseDown;
        if (_s.CaptureOnEnterKey)
        {
            _keys = InputHook.ListenKeyboard();
            InputHook.KeyDown += OnKeyDown;
        }
        _panel = new RecorderPanel(this);
        _panel.Show();
    }

    public bool IsPaused => _paused;

    public void TogglePause()
    {
        _paused = !_paused;
        _panel?.Refresh();
    }

    public void Finish() { Stop(); Finished?.Invoke(); }

    public void Cancel()
    {
        Stop();
        // Drop only what this recording added; steps that were already in the document stay.
        while (_doc.Steps.Count > _startCount) _doc.Steps.RemoveAt(_doc.Steps.Count - 1);
        Cancelled?.Invoke();
    }

    private void Stop()
    {
        InputHook.MouseDown -= OnMouseDown;
        InputHook.KeyDown -= OnKeyDown;
        _mouse?.Dispose(); _mouse = null;
        _keys?.Dispose(); _keys = null;
        _panel?.Close(); _panel = null;
    }

    public void Dispose() => Stop();

    private static PointD CenterOf(RectI r) => new(r.X + r.Width / 2.0, r.Y + r.Height / 2.0);

    private static bool IsOwnWindow(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero) return false;
        Native.GetWindowThreadProcessId(hwnd, out uint pid);
        return pid == (uint)Environment.ProcessId;
    }

    private void OnMouseDown(GlobalMouseEvent e)
    {
        if (_paused || e.Button == GlobalMouseButton.Middle) return;
        if (e.Button == GlobalMouseButton.Right && !_s.CaptureOnRightClick) return;
        var root = Native.GetAncestor(Native.WindowFromPoint(new Native.POINT(e.X, e.Y)), Native.GA_ROOT);
        if (IsOwnWindow(root)) return;

        // A second click on the same spot within the double-click time turns the last step into a double-click.
        if (e.Button == GlobalMouseButton.Left && _lastClick is { } lc && _lastStep != null &&
            e.Qpc - lc.Qpc <= _doubleClickTicks && Math.Abs(e.X - lc.X) <= 4 && Math.Abs(e.Y - lc.Y) <= 4)
        {
            _lastStep.Description = _lastStep.Description.Replace("Click ", "Double-click ");
            _lastClick = null;
            return;
        }
        _lastClick = (e.X, e.Y, e.Qpc);
        CaptureStep(root, new PointD(e.X, e.Y), e.Button == GlobalMouseButton.Right, pressedKey: null);
    }

    private void OnKeyDown(GlobalKeyEvent e)
    {
        if (_paused || e.VirtualKey != 0x0D || e.Ctrl || e.Alt || e.Win) return;
        var fg = Native.GetForegroundWindow();
        if (IsOwnWindow(fg)) return;
        _lastClick = null;
        CaptureStep(fg, null, rightClick: false, pressedKey: "Enter");
    }

    /// <summary>Captures the foreground window as a step with no click (the "add step" shortcut).</summary>
    public void CaptureNow()
    {
        var fg = Native.GetForegroundWindow();
        if (IsOwnWindow(fg)) fg = IntPtr.Zero;
        CaptureStep(fg, null, false, null);
    }

    private void CaptureStep(IntPtr window, PointD? click, bool rightClick, string? pressedKey)
    {
        RectI area;
        var anchor = click ?? CenterOf(window != IntPtr.Zero ? Native.GetVisibleBounds(window).ToRectI() : Screens.AtCursor().Bounds);
        var mon = Screens.FromPoint((int)anchor.X, (int)anchor.Y);
        switch (_s.CaptureArea)
        {
            case InstructionCaptureArea.AllMonitors: area = Screens.VirtualBounds(); break;
            case InstructionCaptureArea.ActiveMonitor: area = mon.Bounds; break;
            default:
                area = window != IntPtr.Zero && !Native.IsIconic(window) ? Native.GetVisibleBounds(window).ToRectI() : mon.Bounds;
                // Maximised windows extend past the screen; keep to what is visible.
                var vis = area.Intersect(Screens.VirtualBounds());
                area = vis.Width >= 8 && vis.Height >= 8 ? vis : mon.Bounds;
                break;
        }

        PixelBuffer img;
        try { img = ScreenGrabber.Grab(area, includeCursor: false); }
        catch (Exception ex) { Log.Error("Capturing a step", ex); return; }

        var step = new InstructionStep { CapturedUtc = DateTime.UtcNow };
        var doc = new AnnotationDocument(img.Width, img.Height);
        if (click is { } c && _s.MarkClickPoint)
        {
            var local = new PointD(c.X - area.X, c.Y - area.Y);
            if (local.X >= 0 && local.Y >= 0 && local.X < img.Width && local.Y < img.Height)
            {
                step.ClickPoint = local;
                double r = Math.Max(18, 22 * mon.Scale);
                doc.Items.Add(new ShapeAnnotation
                {
                    Shape = ShapeKind.Ellipse,
                    Rect = new RectD(local.X - r, local.Y - r, 2 * r, 2 * r),
                    Stroke = rightClick ? ArgbColor.FromRgb(0xFF, 0x5A, 0x36) : ArgbColor.Red,
                    Thickness = Math.Max(3, 3 * mon.Scale),
                });
            }
        }
        step.Annotations = doc;
        step.BasePng = PngCodec.Encode(img, System.IO.Compression.CompressionLevel.Fastest);
        step.RenderedPng = doc.Items.Count > 0 ? PngCodec.Encode(AnnotationRenderer.Flatten(img, doc), System.IO.Compression.CompressionLevel.Fastest) : null;

        var info = window != IntPtr.Zero ? WindowList.Describe(window) : null;
        step.ApplicationName = info?.ProcessName;
        step.WindowTitle = info?.Title;
        step.Title = pressedKey != null ? $"Press {pressedKey}" : click == null ? (info?.Title is { Length: > 0 } t ? "Work in " + t : "New step") : "";
        step.Description = pressedKey != null
            ? $"Press **{pressedKey}**" + (info?.ProcessName is { } app ? $" in {StepTextGenerator.FriendlyApp(app)}." : ".")
            : click == null ? "" : StepTextGenerator.Description(null, null, info?.Title, info?.ProcessName, rightClick, false);
        if (string.IsNullOrEmpty(step.Title)) step.Title = StepTextGenerator.Title(step);
        _doc.Steps.Add(step);
        _lastStep = step;
        _panel?.Refresh();
        if (AppServices.Settings.Capture.PlaySound) ShutterSound.Play();

        // Name the clicked control in the background; UI Automation calls into the other app and can be slow.
        if (click is { } p)
        {
            _ = Task.Run(() => DescribeElement(p)).ContinueWith(t =>
            {
                if (t.Result is not { } el || string.IsNullOrWhiteSpace(el.Name)) return;
                Application.Current.Dispatcher.BeginInvoke(() =>
                {
                    step.ElementName = el.Name;
                    bool dbl = step.Description.StartsWith("Double-click", StringComparison.Ordinal);
                    step.Description = StepTextGenerator.Description(el.Name, el.Type, step.WindowTitle, step.ApplicationName, rightClick, dbl);
                    step.Title = StepTextGenerator.Title(step);
                    _panel?.Refresh();
                });
            }, TaskScheduler.Default);
        }
    }

    private static (string? Name, string? Type)? DescribeElement(PointD p)
    {
        try
        {
            var el = AutomationElement.FromPoint(new Point(p.X, p.Y));
            if (el == null) return null;
            var name = el.Current.Name;
            var type = el.Current.ControlType?.ProgrammaticName?.Replace("ControlType.", "");
            // Text inside a button or list item: prefer the named parent the user thinks of as "the button".
            if (string.IsNullOrWhiteSpace(name) || type is "Text" or "Image")
            {
                var parent = TreeWalker.ControlViewWalker.GetParent(el);
                if (parent != null && !string.IsNullOrWhiteSpace(parent.Current.Name) &&
                    parent.Current.ControlType != ControlType.Window && parent.Current.ControlType != ControlType.Pane)
                {
                    name = parent.Current.Name;
                    type = parent.Current.ControlType?.ProgrammaticName?.Replace("ControlType.", "");
                }
            }
            name = name?.Trim();
            if (string.IsNullOrEmpty(name) || name.Length > 120) return null;
            return (name, type);
        }
        catch (Exception ex)
        {
            Log.Info("UI Automation lookup failed: " + ex.Message);
            return null;
        }
    }

    /// <summary>The small panel shown while recording steps. Excluded from capture and ignored as a click target.</summary>
    private sealed class RecorderPanel : Window
    {
        private readonly InstructionRecorder _r;
        private readonly TextBlock _count = Ui.Label("", size: 13, weight: FontWeights.SemiBold);
        private readonly TextBlock _last = Ui.Label("Click through the task. Each click becomes a step.", secondary: true, size: 12);
        private readonly Button _pause;

        public RecorderPanel(InstructionRecorder r)
        {
            _r = r;
            FloatingWindow.Configure(this, noActivate: true);
            var root = new StackPanel { Width = 360 };
            var top = new DockPanel();
            var dot = new TextBlock { Text = "\u25CF", FontSize = Studio.Body, Margin = new Thickness(0, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center };
            dot.SetResourceReference(TextBlock.ForegroundProperty, "SD.Danger");
            top.Children.Add(dot);
            top.Children.Add(_count);
            root.Children.Add(top);
            _last.TextTrimming = TextTrimming.CharacterEllipsis;
            _last.TextWrapping = TextWrapping.NoWrap;
            _last.Margin = new Thickness(0, 4, 0, 8);
            root.Children.Add(_last);
            var buttons = new WrapPanel();
            buttons.Children.Add(Ui.IconButton(Ui.Glyph.Camera, "Add a step now without clicking (" + HotkeyText(HotkeyAction.AddInstructionStep) + ")", () => _r.CaptureNow(), "Add step"));
            _pause = Ui.IconButton(Ui.Glyph.Pause, "Pause", () => _r.TogglePause(), "Pause");
            buttons.Children.Add(_pause);
            buttons.Children.Add(Ui.Button("Finish", () => _r.Finish(), primary: true, glyph: Ui.Glyph.Check));
            buttons.Children.Add(Ui.IconButton(Ui.Glyph.Close, "Cancel and discard the steps", () =>
            {
                if (_r.StepCount == 0 || Ui.Ask(this, "Discard these steps?", $"{_r.StepCount} captured step{(_r.StepCount == 1 ? "" : "s")} will be lost.", MessageBoxButton.YesNo, "Discard", "Keep recording") == MessageBoxResult.Yes)
                    _r.Cancel();
            }));
            root.Children.Add(buttons);
            Content = FloatingWindow.Card(root, 10);
            FloatingWindow.PlaceOnCursorMonitor(this, (work, size) => new Point(work.Right - size.Width - 16, work.Bottom - size.Height - 16));
            Loaded += (_, _) => Refresh();
            MouseLeftButtonDown += (_, e) => { if (e.OriginalSource is not Button) try { DragMove(); } catch (InvalidOperationException) { } };
        }

        private static string HotkeyText(HotkeyAction a) =>
            AppServices.Settings.Hotkeys.TryGetValue(a, out var g) && !g.IsEmpty ? g.ToString() : "no shortcut";

        public void Refresh()
        {
            int n = _r.StepCount;
            _count.Text = _r.IsPaused ? $"Paused · {n} step{(n == 1 ? "" : "s")}" : $"Recording steps · {n} captured";
            if (n > 0) _last.Text = n + ". " + _r._doc.Steps[^1].Title;
            _pause.ToolTip = _r.IsPaused ? "Resume" : "Pause";
            System.Windows.Automation.AutomationProperties.SetName(_pause, _r.IsPaused ? "Resume" : "Pause");
            _pause.Content = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Children = { Ui.Icon(_r.IsPaused ? Ui.Glyph.Record : Ui.Glyph.Pause, 16), Ui.Label(_r.IsPaused ? " Resume" : " Pause", size: 12) },
            };
        }
    }
}
