using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using System.Windows.Threading;
using SnatchIt.App.Capture;
using SnatchIt.App.Editor;
using SnatchIt.App.Interop;
using SnatchIt.App.Shell;
using SnatchIt.Core.Geometry;
using SnatchIt.Core.Media;
using SnatchIt.Core.Settings;

namespace SnatchIt.App.Recording;

/// <summary>
/// Four thin windows drawn just outside the recorded area so the user can see what is being recorded.
/// They are click-through and excluded from capture, so they never appear in the video.
/// </summary>
internal sealed class RecordingBorder : IDisposable
{
    private const int Thickness = 3, Gap = 1;
    private readonly List<Window> _edges = new();

    public RecordingBorder()
    {
        for (int i = 0; i < 4; i++)
        {
            var w = new Window
            {
                WindowStyle = WindowStyle.None,
                ResizeMode = ResizeMode.NoResize,
                ShowInTaskbar = false,
                Topmost = true,
                ShowActivated = false,
                Width = 1,
                Height = 1,
                Background = new SolidColorBrush(Color.FromRgb(0xE8, 0x2E, 0x2E)),
            };
            w.SourceInitialized += (_, _) =>
            {
                var h = new WindowInteropHelper(w).Handle;
                Native.MakeClickThrough(h);
                Native.ExcludeFromCapture(h);
            };
            _edges.Add(w);
        }
    }

    public void Show(RectI area)
    {
        foreach (var w in _edges) if (!w.IsVisible) w.Show();
        MoveTo(area);
    }

    /// <summary>Positions the edges around <paramref name="area"/> (physical pixels).</summary>
    public void MoveTo(RectI a)
    {
        int o = Thickness + Gap;
        Place(_edges[0], a.X - o, a.Y - o, a.Width + 2 * o, Thickness);            // top
        Place(_edges[1], a.X - o, a.Bottom + Gap, a.Width + 2 * o, Thickness);       // bottom
        Place(_edges[2], a.X - o, a.Y - Gap, Thickness, a.Height + 2 * Gap);         // left
        Place(_edges[3], a.Right + Gap, a.Y - Gap, Thickness, a.Height + 2 * Gap);   // right
    }

    private static void Place(Window w, int x, int y, int cx, int cy)
    {
        var h = new WindowInteropHelper(w).Handle;
        if (h != IntPtr.Zero)
            Native.SetWindowPos(h, Native.HWND_TOPMOST, x, y, cx, cy, Native.SWP_NOACTIVATE | Native.SWP_SHOWWINDOW);
    }

    public void Dispose()
    {
        foreach (var w in _edges) w.Close();
        _edges.Clear();
    }
}

/// <summary>
/// The cursor halo and click rings. These windows are deliberately NOT excluded from capture:
/// they are drawn by the desktop compositor, so they appear in the recording exactly where the
/// pointer is. They are click-through so they never get in the way.
/// </summary>
internal sealed class PointerEffects : IDisposable
{
    private const double HaloDip = 56, RingDip = 64;
    private readonly RecordingSettings _s;
    private Window? _halo;
    private IntPtr _haloHwnd;
    private int _lastX = int.MinValue, _lastY = int.MinValue;
    private IDisposable? _mouseHook;
    private bool _hidden;

    public PointerEffects(RecordingSettings settings) => _s = settings;

    public void Start()
    {
        if (_s.HighlightCursor)
        {
            _halo = MakeOverlay(HaloDip);
            _halo.Content = new Ellipse
            {
                Width = HaloDip,
                Height = HaloDip,
                Fill = new SolidColorBrush(AnnotationRenderer.ToColor(_s.CursorHighlightColor)),
            };
            _halo.SourceInitialized += (_, _) => _haloHwnd = new WindowInteropHelper(_halo).Handle;
            _halo.Show();
            CompositionTarget.Rendering += FollowCursor;
        }
        if (_s.ShowClicks)
        {
            _mouseHook = InputHook.ListenMouse();
            InputHook.MouseDown += OnMouseDown;
        }
    }

    /// <summary>Hides the effects while paused, so they don't hang over the screen.</summary>
    public void SetHidden(bool hidden)
    {
        _hidden = hidden;
        if (_halo != null) _halo.Visibility = hidden ? Visibility.Hidden : Visibility.Visible;
        if (!hidden) _lastX = int.MinValue;
    }

    private static Window MakeOverlay(double sizeDip)
    {
        var w = new Window
        {
            WindowStyle = WindowStyle.None,
            AllowsTransparency = true,
            Background = Brushes.Transparent,
            ResizeMode = ResizeMode.NoResize,
            ShowInTaskbar = false,
            Topmost = true,
            ShowActivated = false,
            Width = sizeDip,
            Height = sizeDip,
            Left = -32000,
            Top = -32000,
            IsHitTestVisible = false,
        };
        w.SourceInitialized += (_, _) => Native.MakeClickThrough(new WindowInteropHelper(w).Handle);
        return w;
    }

    private void FollowCursor(object? sender, EventArgs e)
    {
        if (_hidden || _haloHwnd == IntPtr.Zero || !Native.GetCursorPos(out var p)) return;
        if (p.X == _lastX && p.Y == _lastY) return;
        _lastX = p.X; _lastY = p.Y;
        Native.GetWindowRect(_haloHwnd, out var r);
        int w = r.Right - r.Left, h = r.Bottom - r.Top;
        Native.SetWindowPos(_haloHwnd, Native.HWND_TOPMOST, p.X - w / 2, p.Y - h / 2, 0, 0,
            Native.SWP_NOSIZE | Native.SWP_NOACTIVATE | Native.SWP_SHOWWINDOW);
    }

    private void OnMouseDown(GlobalMouseEvent e)
    {
        if (_hidden || e.Button == GlobalMouseButton.Middle) return;
        var color = AnnotationRenderer.ToColor(e.Button == GlobalMouseButton.Right ? _s.RightClickColor : _s.LeftClickColor);
        var ring = new Ellipse
        {
            Width = RingDip,
            Height = RingDip,
            Stroke = new SolidColorBrush(color),
            StrokeThickness = 4,
            Fill = new SolidColorBrush(Color.FromArgb(60, color.R, color.G, color.B)),
            RenderTransformOrigin = new Point(0.5, 0.5),
            RenderTransform = new ScaleTransform(0.35, 0.35),
        };
        var w = MakeOverlay(RingDip);
        w.Content = ring;
        w.SourceInitialized += (_, _) =>
        {
            var h = new WindowInteropHelper(w).Handle;
            Native.GetWindowRect(h, out var r);
            int cx = r.Right - r.Left, cy = r.Bottom - r.Top;
            Native.SetWindowPos(h, Native.HWND_TOPMOST, e.X - cx / 2, e.Y - cy / 2, 0, 0, Native.SWP_NOSIZE | Native.SWP_NOACTIVATE);
        };
        w.Show();
        if (!Motion.Enabled)
        {
            // Preserve the recorded click cue without growing or fading the ring.
            ring.RenderTransform = Transform.Identity;
            var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
            timer.Tick += (_, _) => { timer.Stop(); w.Close(); };
            timer.Start();
            return;
        }
        var duration = new Duration(TimeSpan.FromMilliseconds(380));
        var grow = new DoubleAnimation(0.35, 1.0, duration) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } };
        var fade = new DoubleAnimation(1.0, 0.0, duration) { BeginTime = TimeSpan.FromMilliseconds(120) };
        fade.Completed += (_, _) => w.Close();
        ((ScaleTransform)ring.RenderTransform).BeginAnimation(ScaleTransform.ScaleXProperty, grow);
        ((ScaleTransform)ring.RenderTransform).BeginAnimation(ScaleTransform.ScaleYProperty, grow);
        ring.BeginAnimation(UIElement.OpacityProperty, fade);
    }

    public void Dispose()
    {
        CompositionTarget.Rendering -= FollowCursor;
        InputHook.MouseDown -= OnMouseDown;
        _mouseHook?.Dispose();
        _mouseHook = null;
        _halo?.Close();
        _halo = null;
    }
}

/// <summary>
/// The floating control bar shown while recording: elapsed time, mute toggles, pause, stop and discard.
/// Excluded from capture, draggable.
/// </summary>
internal sealed class RecordingControlBar : Window
{
    private readonly ScreenRecorder _recorder;
    private readonly TextBlock _time;
    private readonly TextBlock _dot;
    private readonly Button _pause;
    private bool? _shownPaused;
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(250) };

    public event Action? PauseClicked;
    public event Action? StopClicked;
    public event Action? DiscardClicked;

    public RecordingControlBar(ScreenRecorder recorder, RectI area)
    {
        _recorder = recorder;
        FloatingWindow.Configure(this, noActivate: true);

        Title = "Recording controls";
        _dot = Ui.Label("", size: Studio.Small, weight: FontWeights.SemiBold);
        _dot.Margin = new Thickness(Studio.Tight, 0, Studio.Gap, 0);
        _time = Ui.Label("0:00", size: Studio.Body, weight: FontWeights.SemiBold);
        _time.MinWidth = 64;
        _time.SetValue(System.Windows.Documents.Typography.NumeralAlignmentProperty, FontNumeralAlignment.Tabular);
        Ui.AutomationName(_time, "Recording time");

        var row = new StackPanel { Orientation = Orientation.Horizontal };
        var grip = Ui.Icon(Ui.Glyph.Drag, 14);
        grip.SetResourceReference(TextBlock.ForegroundProperty, "SD.TextSecondary");
        grip.Margin = new Thickness(2, 0, 6, 0);
        grip.Cursor = Cursors.SizeAll;
        grip.ToolTip = "Drag to move";
        row.Children.Add(grip);
        row.Children.Add(_dot);
        row.Children.Add(_time);

        bool anyAudio = false;
        foreach (var src in recorder.AudioSources)
        {
            anyAudio = true;
            bool mic = src.Name.StartsWith("Mic", StringComparison.OrdinalIgnoreCase);
            var t = Ui.Toggle(mic ? Ui.Glyph.Microphone : Ui.Glyph.Speaker, "", 16);
            t.Style = (Style)FindResource("SD.Tool");
            t.IsChecked = !src.Muted;
            void Sync()
            {
                t.ToolTip = (src.Muted ? "Unmute " : "Mute ") + src.Name.ToLowerInvariant();
                t.SetResourceReference(ForegroundProperty, src.Muted ? "SD.TextSecondary" : "SD.Text");
                Ui.AutomationName(t, (string)t.ToolTip);
            }
            t.Click += (_, _) => { src.Muted = t.IsChecked != true; Sync(); };
            Sync();
            row.Children.Add(t);
        }
        if (anyAudio) row.Children.Add(Ui.VSeparator());

        _pause = Ui.IconButton(Ui.Glyph.Pause, "Pause (" + HotkeyText(HotkeyAction.PauseResumeRecording) + ")", () => PauseClicked?.Invoke());
        _pause.Style = (Style)FindResource("SD.Ghost");
        row.Children.Add(_pause);
        var stop = Ui.Button("Stop", () => StopClicked?.Invoke(), primary: true, glyph: Ui.Glyph.Stop);
        stop.ToolTip = "Stop and save (" + HotkeyText(HotkeyAction.StopRecording) + ")";
        stop.VerticalAlignment = VerticalAlignment.Center;
        row.Children.Add(stop);
        row.Children.Add(Ui.VSeparator());
        var discard = Ui.IconButton(Ui.Glyph.Delete, "Discard recording", () => DiscardClicked?.Invoke());
        discard.Style = (Style)FindResource("SD.Ghost");
        row.Children.Add(discard);

        var card = FloatingWindow.Card(row);
        card.Padding = new Thickness(Studio.Gap, Studio.Tight, Studio.Gap, Studio.Tight);
        Content = card;

        MouseLeftButtonDown += (_, e) =>
        {
            if (e.OriginalSource is FrameworkElement fe && FindParent<ButtonBase>(fe) != null) return;
            if (Mouse.LeftButton == MouseButtonState.Pressed) DragMove();
        };

        _timer.Tick += (_, _) => Refresh();
        Loaded += (_, _) => { Place(area); _timer.Start(); Refresh(); };
        Closed += (_, _) => _timer.Stop();
    }

    private static string HotkeyText(HotkeyAction a) =>
        AppServices.Settings.Hotkeys.TryGetValue(a, out var g) && !g.IsEmpty ? g.ToString() : "no shortcut";

    private static T? FindParent<T>(DependencyObject? d) where T : DependencyObject
    {
        while (d != null && d is not T) d = VisualTreeHelper.GetParent(d) ?? LogicalTreeHelper.GetParent(d);
        return d as T;
    }

    public void Refresh()
    {
        _time.Text = RecordingMath.FormatElapsed(_recorder.Elapsed);
        bool paused = _recorder.IsPaused;
        if (_shownPaused == paused) return;
        _shownPaused = paused;
        _dot.Text = paused ? "Paused" : "\u25CF";
        _dot.SetResourceReference(TextBlock.ForegroundProperty, paused ? "SD.Text" : "SD.Accent");
        Ui.AutomationName(_dot, paused ? "Paused" : "Recording");
        _pause.Content = Ui.Icon(paused ? Ui.Glyph.Play : Ui.Glyph.Pause);
        _pause.ToolTip = (paused ? "Resume (" : "Pause (") + HotkeyText(HotkeyAction.PauseResumeRecording) + ")";
        Ui.AutomationName(_pause, paused ? "Resume" : "Pause");
    }

    /// <summary>Puts the bar just below the recorded area, or above it, or inside its top edge as a last resort.</summary>
    private void Place(RectI area)
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        Native.GetWindowRect(hwnd, out var r);
        int w = r.Right - r.Left, h = r.Bottom - r.Top;
        var mon = Screens.FromPoint(area.X + area.Width / 2, area.Y + area.Height / 2);
        var work = mon.WorkArea;
        int x = Math.Clamp(area.X + (area.Width - w) / 2, work.X, Math.Max(work.X, work.Right - w));
        int y;
        if (area.Bottom + 8 + h <= work.Bottom) y = area.Bottom + 8;
        else if (area.Y - 8 - h >= work.Y) y = area.Y - 8 - h;
        else y = Math.Max(work.Y, area.Y) + 8;
        Native.SetWindowPos(hwnd, Native.HWND_TOPMOST, x, y, 0, 0, Native.SWP_NOSIZE | Native.SWP_NOACTIVATE);
    }
}
