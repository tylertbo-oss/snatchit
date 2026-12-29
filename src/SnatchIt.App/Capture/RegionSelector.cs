using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using SnatchIt.App.Interop;
using SnatchIt.App.Shell;
using SnatchIt.Core.Geometry;
using SnatchIt.Core.Imaging;

namespace SnatchIt.App.Capture;

public enum SelectionPurpose { Image, Video, Scrolling, Ocr, AllInOne, PickColor }

public enum SelectionAction { Capture, Record, Scroll, Ocr, CopyHex, CopyRgb }

/// <summary>What the user picked. Bounds are global physical pixels (virtual-desktop coordinates).</summary>
public sealed record RegionResult(
    RectI Bounds,
    IntPtr Window,
    PixelBuffer Frozen,
    RectI FrozenBounds,
    SelectionAction Action,
    bool RecordMicrophone,
    bool RecordSystemAudio)
{
    /// <summary>The selected pixels, cut from the frozen desktop image.</summary>
    public PixelBuffer Crop() => ImageOps.Crop(Frozen, Bounds.Offset(-FrozenBounds.X, -FrozenBounds.Y).Intersect(Frozen.Bounds));
}

/// <summary>
/// Full-screen selection across every monitor. The desktop is frozen first (one GDI grab of the
/// virtual screen, physical pixels on every monitor regardless of scaling); each monitor then gets
/// its own overlay window showing its slice, so mixed-DPI setups render crisply. All selection
/// math uses global physical pixels read from GetCursorPos, which avoids per-monitor DIP conversion errors.
/// </summary>
public sealed class RegionSelector
{
    private readonly SelectionPurpose _purpose;
    private readonly List<RegionOverlay> _overlays = new();
    private readonly TaskCompletionSource<RegionResult?> _tcs = new();
    private readonly List<WindowInfo> _windows;
    internal readonly PixelBuffer Frozen;
    internal readonly RectI Virtual;
    internal readonly bool ShowMagnifier;

    // Selection state (global physical pixels)
    internal enum Phase { Hover, Dragging, Adjusting }
    internal Phase State = Phase.Hover;
    internal Native.POINT Cursor;
    internal RectI? Hovered;          // window (or monitor) under the cursor
    internal IntPtr HoveredHandle;
    internal RectI Selection;
    private Native.POINT _dragStart;
    private RectI _adjustStart;
    private Native.POINT _adjustMouseStart;
    internal string? AdjustHandle;     // "move", "n", "se", ...
    internal bool RecordMic;
    internal bool RecordSystem;

    private RegionSelector(SelectionPurpose purpose, PixelBuffer frozen, RectI virtualBounds, List<WindowInfo> windows)
    {
        _purpose = purpose;
        Frozen = frozen;
        Virtual = virtualBounds;
        _windows = windows;
        ShowMagnifier = purpose == SelectionPurpose.PickColor || AppServices.Settings.Capture.ShowMagnifier;
        RecordMic = AppServices.Settings.Recording.RecordMicrophone;
        RecordSystem = AppServices.Settings.Recording.RecordSystemAudio;
    }

    public static Task<RegionResult?> SelectAsync(SelectionPurpose purpose, bool includeCursor = false)
    {
        var vb = Screens.VirtualBounds();
        var frozen = ScreenGrabber.Grab(vb, includeCursor);
        var windows = purpose == SelectionPurpose.PickColor ? new List<WindowInfo>() : WindowList.Visible();
        var sel = new RegionSelector(purpose, frozen, vb, windows);
        sel.Open();
        return sel._tcs.Task;
    }

    internal bool AdjustAfterDrag => _purpose is SelectionPurpose.Video or SelectionPurpose.Scrolling or SelectionPurpose.AllInOne;

    internal string PurposeHint => _purpose switch
    {
        SelectionPurpose.AllInOne => "Click a window or drag an area, then choose an action. Esc cancels.",
        SelectionPurpose.Video => "Click a window or drag an area. Press Enter to record or Esc to cancel.",
        SelectionPurpose.Scrolling => "Select a scrolling area. Press Enter to start or Esc to cancel.",
        SelectionPurpose.PickColor => "Click or press Enter to copy HEX. Hold Shift for RGB. Arrows move one pixel. Esc cancels.",
        SelectionPurpose.Ocr => "Drag over the text to copy. Esc cancels.",
        _ => "Click a window or drag an area. F captures this screen. Arrow keys move one pixel. Esc cancels.",
    };

    private void Open()
    {
        foreach (var mon in Screens.All())
        {
            var o = new RegionOverlay(this, mon);
            _overlays.Add(o);
            o.Show();
        }
        Native.GetCursorPos(out Cursor);
        UpdateHover();
        var active = _overlays.FirstOrDefault(o => o.Monitor.Bounds.Contains(Cursor.X, Cursor.Y)) ?? _overlays[0];
        active.Activate();
        active.Focus();
        Invalidate();
    }

    internal void Invalidate()
    {
        ActionBarOwner = null;
        if (State == Phase.Adjusting && _overlays.Count > 0)
        {
            var s = Selection;
            int ax = s.X + s.Width / 2, ay = Math.Max(s.Top, s.Bottom - 1);
            ActionBarOwner = _overlays.FirstOrDefault(o => o.Monitor.Bounds.Contains(ax, ay));
            if (ActionBarOwner == null)
            {
                int i = GeometryMath.IndexOfLargestOverlap(s, _overlays.Select(o => o.Monitor.Bounds).ToList());
                ActionBarOwner = _overlays[Math.Max(0, i)];
            }
        }
        foreach (var o in _overlays) o.Refresh();
    }

    internal RegionOverlay? ActionBarOwner;

    internal void OnMouseMove()
    {
        Native.GetCursorPos(out Cursor);
        switch (State)
        {
            case Phase.Hover:
                UpdateHover();
                break;
            case Phase.Dragging:
                var a = new PointD(_dragStart.X, _dragStart.Y);
                var b = new PointD(Cursor.X, Cursor.Y);
                if (Keyboard.Modifiers.HasFlag(ModifierKeys.Shift)) b = GeometryMath.SnapSquare(a, b);
                int l = (int)Math.Min(a.X, b.X), t = (int)Math.Min(a.Y, b.Y);
                int r = (int)Math.Max(a.X, b.X) + 1, btm = (int)Math.Max(a.Y, b.Y) + 1;
                Selection = RectI.FromLTRB(l, t, r, btm).Intersect(Virtual);
                break;
            case Phase.Adjusting when AdjustHandle != null:
                int dx = Cursor.X - _adjustMouseStart.X, dy = Cursor.Y - _adjustMouseStart.Y;
                Selection = ResizeByHandle(_adjustStart, AdjustHandle, dx, dy).Intersect(Virtual);
                break;
        }
        Invalidate();
    }

    private static RectI ResizeByHandle(RectI r, string handle, int dx, int dy)
    {
        if (handle == "move") return r.Offset(dx, dy);
        int L = r.Left, T = r.Top, R = r.Right, B = r.Bottom;
        if (handle.Contains('w')) L = Math.Min(L + dx, R - 2);
        if (handle.Contains('e')) R = Math.Max(R + dx, L + 2);
        if (handle.Contains('n')) T = Math.Min(T + dy, B - 2);
        if (handle.Contains('s')) B = Math.Max(B + dy, T + 2);
        return RectI.FromLTRB(L, T, R, B);
    }

    private void UpdateHover()
    {
        if (_purpose == SelectionPurpose.PickColor) return;
        var p = Cursor;
        var hit = _windows.FirstOrDefault(w => w.Bounds.Contains(p.X, p.Y));
        if (hit != null)
        {
            Hovered = hit.Bounds.Intersect(Virtual);
            HoveredHandle = hit.Handle;
        }
        else
        {
            Hovered = Screens.FromPoint(p.X, p.Y).Bounds;
            HoveredHandle = IntPtr.Zero;
        }
    }

    internal void OnMouseDown(MouseButton button, string? handle)
    {
        Native.GetCursorPos(out Cursor);
        if (button == MouseButton.Right)
        {
            if (State == Phase.Adjusting) { State = Phase.Hover; UpdateHover(); Invalidate(); }
            else Finish(null);
            return;
        }
        if (button != MouseButton.Left || _purpose == SelectionPurpose.PickColor) return;
        if (State == Phase.Adjusting)
        {
            if (handle != null)
            {
                AdjustHandle = handle;
                _adjustStart = Selection;
                _adjustMouseStart = Cursor;
            }
            else
            {
                // Clicking outside the selection starts a new one.
                State = Phase.Dragging;
                _selectedWindow = IntPtr.Zero;
                _dragStart = Cursor;
                Selection = new RectI(Cursor.X, Cursor.Y, 1, 1);
            }
            return;
        }
        State = Phase.Dragging;
        _dragStart = Cursor;
        Selection = new RectI(Cursor.X, Cursor.Y, 1, 1);
    }

    internal void OnMouseUp(MouseButton button)
    {
        if (button != MouseButton.Left) return;
        Native.GetCursorPos(out Cursor);
        if (_purpose == SelectionPurpose.PickColor) { PickPixel(); return; }
        if (State == Phase.Adjusting) { AdjustHandle = null; Invalidate(); return; }
        if (State != Phase.Dragging) return;

        bool click = Math.Abs(Cursor.X - _dragStart.X) < 4 && Math.Abs(Cursor.Y - _dragStart.Y) < 4;
        IntPtr window = IntPtr.Zero;
        if (click)
        {
            UpdateHover();
            if (Hovered is not { } h) { State = Phase.Hover; return; }
            Selection = h;
            window = HoveredHandle;
        }
        if (Selection.Width < 2 || Selection.Height < 2) { State = Phase.Hover; Invalidate(); return; }

        if (AdjustAfterDrag)
        {
            State = Phase.Adjusting;
            _selectedWindow = window;
            Invalidate();
            return;
        }
        Complete(window, _purpose == SelectionPurpose.Ocr ? SelectionAction.Ocr : SelectionAction.Capture);
    }

    private void PickPixel()
    {
        if (!Virtual.Contains(Cursor.X, Cursor.Y)) return;
        Selection = new RectI(Cursor.X, Cursor.Y, 1, 1);
        Complete(IntPtr.Zero, Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) ? SelectionAction.CopyRgb : SelectionAction.CopyHex);
    }

    private IntPtr _selectedWindow;

    internal void OnKey(KeyEventArgs e)
    {
        int step = _purpose != SelectionPurpose.PickColor && Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) ? 10 : 1;
        switch (e.Key)
        {
            case Key.Escape:
                if (State == Phase.Adjusting) { State = Phase.Hover; UpdateHover(); Invalidate(); }
                else Finish(null);
                e.Handled = true;
                return;
            case Key.Enter:
            case Key.Space:
                if (_purpose == SelectionPurpose.PickColor) PickPixel();
                else if (State == Phase.Adjusting) Complete(_selectedWindow, DefaultAction);
                else if (State == Phase.Hover && Hovered is { } h)
                {
                    Selection = h;
                    if (AdjustAfterDrag) { State = Phase.Adjusting; _selectedWindow = HoveredHandle; Invalidate(); }
                    else Complete(HoveredHandle, DefaultAction);
                }
                e.Handled = true;
                return;
            case Key.I or Key.V or Key.S or Key.T when _purpose == SelectionPurpose.AllInOne && State == Phase.Adjusting:
                Complete(_selectedWindow, e.Key switch { Key.V => SelectionAction.Record, Key.S => SelectionAction.Scroll, Key.T => SelectionAction.Ocr, _ => SelectionAction.Capture });
                e.Handled = true;
                return;
            case Key.F when _purpose != SelectionPurpose.PickColor:
                // Whole monitor under the cursor.
                Selection = Screens.FromPoint(Cursor.X, Cursor.Y).Bounds;
                if (AdjustAfterDrag) { State = Phase.Adjusting; _selectedWindow = IntPtr.Zero; Invalidate(); }
                else Complete(IntPtr.Zero, DefaultAction);
                e.Handled = true;
                return;
            case Key.Left: case Key.Right: case Key.Up: case Key.Down:
                int dx = e.Key == Key.Left ? -step : e.Key == Key.Right ? step : 0;
                int dy = e.Key == Key.Up ? -step : e.Key == Key.Down ? step : 0;
                if (State == Phase.Adjusting)
                {
                    Selection = Keyboard.Modifiers.HasFlag(ModifierKeys.Control)
                        ? ResizeByHandle(Selection, "se", dx, dy)
                        : Selection.Offset(dx, dy).Intersect(Virtual);
                    Invalidate();
                }
                else
                {
                    // Nudge the pointer one physical pixel at a time for exact selections.
                    Native.GetCursorPos(out var p);
                    Native.SetCursorPos(p.X + dx, p.Y + dy);
                    OnMouseMove();
                }
                e.Handled = true;
                return;
        }
    }

    internal SelectionAction DefaultAction => _purpose switch
    {
        SelectionPurpose.Video => SelectionAction.Record,
        SelectionPurpose.Scrolling => SelectionAction.Scroll,
        SelectionPurpose.Ocr => SelectionAction.Ocr,
        _ => SelectionAction.Capture,
    };

    internal SelectionPurpose Purpose => _purpose;

    /// <summary>Finishes with the current selection, remembering which window was clicked so recordings can follow it.</summary>
    internal void CompleteSelected(SelectionAction action) => Complete(_selectedWindow, action);

    internal void Complete(IntPtr window, SelectionAction action)
    {
        var bounds = Selection;
        if (action == SelectionAction.Record) bounds = bounds.EvenSize(); // encoders need even dimensions
        Finish(new RegionResult(bounds, window, Frozen, Virtual, action, RecordMic, RecordSystem));
    }

    internal void Finish(RegionResult? result)
    {
        foreach (var o in _overlays) o.CloseQuietly();
        _overlays.Clear();
        // Give DWM a frame to remove the overlays before anything else captures the screen.
        Application.Current.Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Background, () => _tcs.TrySetResult(result));
    }
}

/// <summary>One monitor's overlay window.</summary>
internal sealed class RegionOverlay : Window
{
    private readonly RegionSelector _sel;
    public MonitorInfo Monitor { get; }
    private readonly OverlaySurface _surface;
    private readonly Canvas _chrome;
    private Border? _actionBar;
    private readonly Border _hint;
    private bool _closing;

    public RegionOverlay(RegionSelector sel, MonitorInfo monitor)
    {
        _sel = sel;
        Monitor = monitor;
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        Topmost = true;
        ShowActivated = true;
        Background = Brushes.Black;
        Cursor = Cursors.Cross;
        UseLayoutRounding = true;
        // Rough DIP placement; exact physical bounds are applied in SourceInitialized.
        Left = monitor.Bounds.X / monitor.Scale;
        Top = monitor.Bounds.Y / monitor.Scale;
        Width = monitor.Bounds.Width / monitor.Scale;
        Height = monitor.Bounds.Height / monitor.Scale;

        var crop = ImageOps.Crop(sel.Frozen, monitor.Bounds.Offset(-sel.Virtual.X, -sel.Virtual.Y).Intersect(sel.Frozen.Bounds));
        var img = new Image { Source = crop.ToBitmapSource(), Stretch = Stretch.Fill };
        RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.NearestNeighbor);
        _surface = new OverlaySurface(sel, this);
        _chrome = new Canvas();
        _hint = new Border
        {
            Child = Ui.Label(sel.PurposeHint, size: Studio.Body).Brush(TextBlock.ForegroundProperty, "SD.Text"),
            Padding = new Thickness(Studio.Inset, Studio.Gap, Studio.Inset, Studio.Gap),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(Studio.Radius),
            IsHitTestVisible = false,
            Visibility = monitor.IsPrimary ? Visibility.Visible : Visibility.Collapsed,
        }.Brush(Border.BackgroundProperty, "SD.Toolbar").Brush(Border.BorderBrushProperty, "SD.StrokeStrong");
        _hint.VerticalAlignment = VerticalAlignment.Top;
        _hint.HorizontalAlignment = HorizontalAlignment.Center;
        _hint.Margin = new Thickness(Studio.Inset, 24, Studio.Inset, 24);
        Content = new Grid { Children = { img, _surface, _hint, _chrome } };

        SourceInitialized += (_, _) =>
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            Native.ExcludeFromCapture(hwnd);
            Native.SetWindowPos(hwnd, new IntPtr(-1), monitor.Bounds.X, monitor.Bounds.Y, monitor.Bounds.Width, monitor.Bounds.Height, Native.SWP_SHOWWINDOW);
        };
        Loaded += (_, _) =>
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            Native.SetWindowPos(hwnd, new IntPtr(-1), monitor.Bounds.X, monitor.Bounds.Y, monitor.Bounds.Width, monitor.Bounds.Height, Native.SWP_SHOWWINDOW);
        };

        MouseMove += (_, _) => _sel.OnMouseMove();
        MouseDown += (_, e) =>
        {
            if (e.OriginalSource is DependencyObject d && IsInActionBar(d)) return;
            CaptureMouse();
            _sel.OnMouseDown(e.ChangedButton, _surface.HandleAt(e.GetPosition(_surface)));
        };
        MouseUp += (_, e) =>
        {
            if (e.OriginalSource is DependencyObject d && IsInActionBar(d) && !IsMouseCaptured) return;
            ReleaseMouseCapture();
            _sel.OnMouseUp(e.ChangedButton);
        };
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Tab && _sel.ActionBarOwner is { } owner && !ReferenceEquals(owner, this))
            {
                owner.Activate();
                owner._actionBar?.MoveFocus(new TraversalRequest(FocusNavigationDirection.First));
                e.Handled = true;
                return;
            }
            // Space and Enter must invoke the focused action instead of taking the default capture.
            if (_actionBar?.IsKeyboardFocusWithin == true && e.Key is Key.Enter or Key.Space) return;
            _sel.OnKey(e);
        };
        Deactivated += (_, _) => { /* keep open: the user may click another monitor's overlay */ };
    }

    private bool IsInActionBar(DependencyObject d)
    {
        for (var cur = d; cur != null; cur = VisualTreeHelper.GetParent(cur) ?? LogicalTreeHelper.GetParent(cur))
            if (ReferenceEquals(cur, _actionBar)) return true;
        return false;
    }

    /// <summary>Global physical pixel to this window's DIPs.</summary>
    public Point ToLocal(double gx, double gy) =>
        new((gx - Monitor.Bounds.X) * _surface.ActualWidth / Monitor.Bounds.Width, (gy - Monitor.Bounds.Y) * _surface.ActualHeight / Monitor.Bounds.Height);

    public double PxToDip => _surface.ActualWidth / Math.Max(1, Monitor.Bounds.Width);

    public void Refresh()
    {
        bool picking = _sel.Purpose == SelectionPurpose.PickColor;
        if (Monitor.IsPrimary || picking)
        {
            // Never cover the crosshair or the first rows of the magnifier near the top edge.
            var pointer = _sel.Cursor;
            bool nearHint = Monitor.Bounds.Contains(pointer.X, pointer.Y)
                && ToLocal(pointer.X, pointer.Y).Y < _hint.Margin.Top + _hint.ActualHeight + Studio.Inset;
            bool show = picking ? Monitor.Bounds.Contains(pointer.X, pointer.Y) : _sel.State == RegionSelector.Phase.Hover;
            if (picking)
            {
                // Keep format hints accessible even when sampling along the top edge.
                _hint.VerticalAlignment = nearHint ? VerticalAlignment.Bottom : VerticalAlignment.Top;
            }
            _hint.Visibility = show && (picking || !nearHint) ? Visibility.Visible : Visibility.Hidden;
        }
        _surface.InvalidateVisual();
        UpdateActionBar();
    }

    private void UpdateActionBar()
    {
        if (!ReferenceEquals(_sel.ActionBarOwner, this))
        {
            if (_actionBar != null) _actionBar.Visibility = Visibility.Collapsed;
            return;
        }
        var s = _sel.Selection;
        _actionBar ??= BuildActionBar();
        _sizeText!.Text = $"{s.Width} × {s.Height}";
        _actionBar.Visibility = Visibility.Visible;
        _actionBar.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        var size = _actionBar.DesiredSize;
        var p = ToLocal(s.X + s.Width / 2.0, s.Bottom);
        double x = Math.Clamp(p.X - size.Width / 2, 8, Math.Max(8, _surface.ActualWidth - size.Width - 8));
        double y = p.Y + 12;
        if (y + size.Height > _surface.ActualHeight - 8) y = Math.Clamp(p.Y - size.Height - 12, 8, Math.Max(8, _surface.ActualHeight - size.Height - 8));
        Canvas.SetLeft(_actionBar, x);
        Canvas.SetTop(_actionBar, y);
    }

    private TextBlock? _sizeText;

    private Border BuildActionBar()
    {
        var panel = new StackPanel { Orientation = Orientation.Horizontal };
        var bar = new Border
        {
            Child = panel,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(Studio.Radius),
            Padding = new Thickness(Studio.Gap),
            Cursor = Cursors.Arrow,
        }.Brush(Border.BackgroundProperty, "SD.Toolbar").Brush(Border.BorderBrushProperty, "SD.StrokeStrong");
        KeyboardNavigation.SetTabNavigation(bar, KeyboardNavigationMode.Cycle);

        Button Btn(string glyph, string text, Action click, bool primary = false)
        {
            var name = text.Length == 0 ? "Cancel capture" : text;
            var button = Ui.IconButton(glyph, name, click, text, Studio.Body);
            button.Style = (Style)FindResource(primary ? "SD.CaptureButton" : "SD.Ghost");
            button.Focusable = true;
            return button;
        }

        ToggleButton Toggle(string glyph, string tip, bool initial, Action<bool> changed)
        {
            var t = Ui.Toggle(glyph, tip);
            t.Focusable = true;
            t.Style = (Style)FindResource("SD.Tool");
            t.IsChecked = initial;
            t.Checked += (_, _) => changed(true);
            t.Unchecked += (_, _) => changed(false);
            return t;
        }

        _sizeText = Ui.Label("", size: Studio.Body, weight: FontWeights.SemiBold)
            .Brush(TextBlock.ForegroundProperty, "SD.Text");
        _sizeText.Margin = new Thickness(Studio.Gap, 0, Studio.Inset, 0);
        panel.Children.Add(_sizeText);

        switch (_sel.Purpose)
        {
            case SelectionPurpose.AllInOne:
                panel.Children.Add(Btn("\uE722", "Image", () => _sel.CompleteSelected(SelectionAction.Capture), primary: true).Also(b => b.ToolTip = "Take the image (Enter or I)"));
                panel.Children.Add(Btn("\uE714", "Video", () => _sel.CompleteSelected(SelectionAction.Record)).Also(b => b.ToolTip = "Record this area (V)"));
                panel.Children.Add(Btn("\uE74B", "Scrolling", () => _sel.CompleteSelected(SelectionAction.Scroll)).Also(b => b.ToolTip = "Scroll down and capture the whole page (S)"));
                panel.Children.Add(Btn("\uE8D2", "Text", () => _sel.CompleteSelected(SelectionAction.Ocr)).Also(b => b.ToolTip = "Copy the words (T)"));
                break;
            case SelectionPurpose.Video:
                panel.Children.Add(Toggle("\uE720", "Record microphone", _sel.RecordMic, v => _sel.RecordMic = v));
                panel.Children.Add(Toggle("\uE767", "Record system audio", _sel.RecordSystem, v => _sel.RecordSystem = v));
                panel.Children.Add(Btn("\uE7C8", "Record", () => _sel.CompleteSelected(SelectionAction.Record), primary: true));
                break;
            case SelectionPurpose.Scrolling:
                panel.Children.Add(Btn("\uE74B", "Start scrolling capture", () => _sel.CompleteSelected(SelectionAction.Scroll), primary: true));
                break;
            default:
                panel.Children.Add(Btn("\uE722", "Capture", () => _sel.CompleteSelected(SelectionAction.Capture), primary: true));
                break;
        }
        panel.Children.Add(Btn("\uE711", "", () => _sel.Finish(null)));
        _chrome.Children.Add(bar);
        return bar;
    }

    public void CloseQuietly()
    {
        if (_closing) return;
        _closing = true;
        Close();
    }
}

/// <summary>Draws the dimming, selection, crosshair and magnifier for one overlay.</summary>
internal sealed class OverlaySurface : FrameworkElement
{
    private readonly RegionSelector _sel;
    private readonly RegionOverlay _owner;
    private static readonly Brush Dim = Frozen(new SolidColorBrush(Color.FromArgb(0x80, 0, 0, 0)));
    private static readonly Brush HoverDim = Frozen(new SolidColorBrush(Color.FromArgb(0x50, 0, 0, 0)));
    private static readonly Pen Crosshair = Frozen(new Pen(new SolidColorBrush(Color.FromArgb(0x90, 0xFF, 0xFF, 0xFF)), 1) { DashStyle = new DashStyle(new double[] { 4, 4 }, 0) });
    private static readonly Pen CrosshairDark = Frozen(new Pen(new SolidColorBrush(Color.FromArgb(0x60, 0, 0, 0)), 1));
    private static readonly Typeface Ui = new(new FontFamily("Segoe UI Variable Text, Segoe UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);
    private static readonly Typeface Mono = new(new FontFamily("Cascadia Mono, Consolas"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
    private const int MagCells = 15;    // pixels shown in each direction (odd so there is a centre pixel)
    private const double MagCell = 9;   // DIPs per magnified pixel
    private const double HandleSize = 9;
    private WriteableBitmap? _loupe;
    private readonly uint[] _samples = new uint[MagCells * MagCells];
    private static readonly Pen MagGrid = Frozen(new Pen(new SolidColorBrush(Color.FromArgb(0x30, 0x80, 0x80, 0x80)), 1));

    public OverlaySurface(RegionSelector sel, RegionOverlay owner)
    {
        _sel = sel;
        _owner = owner;
        IsHitTestVisible = true;
        RenderOptions.SetBitmapScalingMode(this, BitmapScalingMode.NearestNeighbor);
    }

    private static T Frozen<T>(T f) where T : Freezable { f.Freeze(); return f; }

    private static Brush AccentBrush => (Brush)Application.Current.FindResource("SD.Accent");

    protected override void OnRender(DrawingContext dc)
    {
        var size = new Rect(0, 0, ActualWidth, ActualHeight);
        dc.DrawRectangle(Brushes.Transparent, null, size); // hit-testable everywhere
        var mon = _owner.Monitor.Bounds;
        var accent = AccentBrush;
        var accentPen = new Pen(accent, 2);

        RectI? sel = _sel.State is RegionSelector.Phase.Dragging or RegionSelector.Phase.Adjusting ? _sel.Selection : null;
        RectI? hover = _sel.State == RegionSelector.Phase.Hover ? _sel.Hovered : null;

        // Dim everything except the selection (or the hovered window).
        var focus = sel ?? hover;
        Rect? focusLocal = null;
        if (focus is { } f && f.IntersectsWith(mon))
        {
            var p1 = _owner.ToLocal(f.Left, f.Top);
            var p2 = _owner.ToLocal(f.Right, f.Bottom);
            focusLocal = new Rect(p1, p2);
        }
        if (focusLocal is { } fl)
        {
            var geo = new CombinedGeometry(GeometryCombineMode.Exclude, new RectangleGeometry(size), new RectangleGeometry(fl));
            dc.DrawGeometry(sel != null ? Dim : HoverDim, null, geo);
            dc.DrawRectangle(null, accentPen, Inset(fl, 1));
            if (_sel.State == RegionSelector.Phase.Adjusting) DrawHandles(dc, fl, accent);
        }
        else if (_sel.Purpose != SelectionPurpose.PickColor)
            dc.DrawRectangle(sel != null ? Dim : HoverDim, null, size);

        // Size label near the selection.
        if (sel is { } s && focusLocal is { } sl && _sel.State == RegionSelector.Phase.Dragging && mon.Contains(_sel.Cursor.X, _sel.Cursor.Y))
            DrawLabel(dc, $"{s.Width} × {s.Height}", new Point(sl.Left, sl.Top - 28 < 0 ? sl.Top + 6 : sl.Top - 28), accent);

        bool cursorHere = mon.Contains(_sel.Cursor.X, _sel.Cursor.Y);
        if (cursorHere && _sel.State != RegionSelector.Phase.Adjusting)
        {
            var c = _owner.ToLocal(_sel.Cursor.X + 0.5, _sel.Cursor.Y + 0.5);
            dc.DrawLine(CrosshairDark, new Point(0, c.Y + 1), new Point(ActualWidth, c.Y + 1));
            dc.DrawLine(CrosshairDark, new Point(c.X + 1, 0), new Point(c.X + 1, ActualHeight));
            dc.DrawLine(Crosshair, new Point(0, c.Y), new Point(ActualWidth, c.Y));
            dc.DrawLine(Crosshair, new Point(c.X, 0), new Point(c.X, ActualHeight));
            if (_sel.ShowMagnifier) DrawMagnifier(dc, c);
        }
    }

    private static Rect Inset(Rect r, double d) => r.Width > 2 * d && r.Height > 2 * d ? new Rect(r.X + d, r.Y + d, r.Width - 2 * d, r.Height - 2 * d) : r;

    private static IEnumerable<(string Name, Point P)> HandlePoints(Rect r)
    {
        double cx = r.Left + r.Width / 2, cy = r.Top + r.Height / 2;
        yield return ("nw", r.TopLeft); yield return ("n", new Point(cx, r.Top)); yield return ("ne", r.TopRight);
        yield return ("w", new Point(r.Left, cy)); yield return ("e", new Point(r.Right, cy));
        yield return ("sw", r.BottomLeft); yield return ("s", new Point(cx, r.Bottom)); yield return ("se", r.BottomRight);
    }

    private void DrawHandles(DrawingContext dc, Rect r, Brush accent)
    {
        var pen = new Pen(accent, 1.5);
        foreach (var (_, p) in HandlePoints(r))
            dc.DrawRectangle(Brushes.White, pen, new Rect(p.X - HandleSize / 2, p.Y - HandleSize / 2, HandleSize, HandleSize));
    }

    /// <summary>Which resize handle (or "move") is under a local point while adjusting.</summary>
    public string? HandleAt(Point local)
    {
        if (_sel.State != RegionSelector.Phase.Adjusting) return null;
        var s = _sel.Selection;
        var r = new Rect(_owner.ToLocal(s.Left, s.Top), _owner.ToLocal(s.Right, s.Bottom));
        foreach (var (name, p) in HandlePoints(r))
            if (Math.Abs(local.X - p.X) <= HandleSize && Math.Abs(local.Y - p.Y) <= HandleSize) return name;
        return r.Contains(local) ? "move" : null;
    }

    private void DrawLabel(DrawingContext dc, string text, Point at, Brush bg)
    {
        var ink = (Brush)FindResource("SD.OnAccent");
        var ft = new FormattedText(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, Ui, Studio.Small, ink, VisualTreeHelper.GetDpi(this).PixelsPerDip);
        double width = ft.Width + 2 * Studio.Gap;
        var r = new Rect(Math.Clamp(at.X, 0, Math.Max(0, ActualWidth - width)), Math.Clamp(at.Y, 0, Math.Max(0, ActualHeight - ft.Height - 2 * Studio.Tight)), width, ft.Height + 2 * Studio.Tight);
        dc.DrawRoundedRectangle(bg, null, r, Studio.Tight, Studio.Tight);
        dc.DrawText(ft, new Point(r.X + Studio.Gap, r.Y + Studio.Tight));
    }

    private void DrawMagnifier(DrawingContext dc, Point cursorLocal)
    {
        double side = MagCells * MagCell;
        const double infoH = 64;
        // Keep the loupe on screen: bottom-right of the cursor unless that runs off the edge.
        double x = cursorLocal.X + 24, y = cursorLocal.Y + 24;
        if (x + side > ActualWidth - 4) x = cursorLocal.X - 24 - side;
        if (y + side + infoH > ActualHeight - 4) y = cursorLocal.Y - 24 - side - infoH;

        x = Math.Clamp(x, 6, Math.Max(6, ActualWidth - side - 6));
        y = Math.Clamp(y, 6, Math.Max(6, ActualHeight - side - infoH - 6));
        var frame = new Rect(x, y, side, side + infoH);
        var ink = (Brush)FindResource("SD.Text");
        var stroke = new Pen((Brush)FindResource("SD.StrokeStrong"), 1);
        dc.DrawRoundedRectangle((Brush)FindResource("SD.Surface"), stroke, Inflate(frame, Studio.Tight), Studio.Radius, Studio.Radius);

        var frozen = _sel.Frozen;
        int cx = _sel.Cursor.X - _sel.Virtual.X, cy = _sel.Cursor.Y - _sel.Virtual.Y;
        int half = MagCells / 2;
        // Reuse one tiny bitmap per monitor instead of creating 225 brushes per pointer move.
        _loupe ??= new WriteableBitmap(MagCells, MagCells, 96, 96, PixelFormats.Bgr32, null);
        for (int j = 0; j < MagCells; j++)
            for (int i = 0; i < MagCells; i++)
            {
                int px = cx - half + i, py = cy - half + j;
                _samples[j * MagCells + i] = frozen.Bounds.Contains(px, py) ? frozen.GetPixel(px, py) : 0;
            }
        _loupe.WritePixels(new Int32Rect(0, 0, MagCells, MagCells), _samples, MagCells * 4, 0);
        var preview = new Rect(x, y, side, side);
        dc.PushClip(new RectangleGeometry(preview, Studio.Tight, Studio.Tight));
        dc.DrawImage(_loupe, preview);
        for (int k = 1; k < MagCells; k++)
        {
            dc.DrawLine(MagGrid, new Point(x + k * MagCell, y), new Point(x + k * MagCell, y + side));
            dc.DrawLine(MagGrid, new Point(x, y + k * MagCell), new Point(x + side, y + k * MagCell));
        }
        dc.Pop();
        var centre = new Rect(x + half * MagCell, y + half * MagCell, MagCell, MagCell);
        dc.DrawRectangle(null, new Pen(Brushes.Black, 2.5), centre);
        dc.DrawRectangle(null, new Pen(Brushes.White, 1.2), centre);

        var cc = cx >= 0 && cy >= 0 && cx < frozen.Width && cy < frozen.Height ? frozen.GetColor(cx, cy) : default;
        double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        FormattedText Readout(string text) => new(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, Mono, Studio.Small, ink, dpi);
        dc.DrawText(Readout($"{_sel.Cursor.X}, {_sel.Cursor.Y}"), new Point(x + Studio.Tight, y + side + Studio.Gap));
        var chip = new Rect(x + Studio.Tight, y + side + 28, 14, 14);
        dc.DrawRoundedRectangle(new SolidColorBrush(ToColor(cc)), stroke, chip, 2, 2);
        dc.DrawText(Readout(cc.ToRgbHex()), new Point(chip.Right + Studio.Gap, chip.Y - 1));
        dc.DrawText(Readout($"rgb({cc.R}, {cc.G}, {cc.B})"), new Point(x + Studio.Tight, y + side + 45));
    }

    private static Rect Inflate(Rect r, double d) => new(r.X - d, r.Y - d, r.Width + 2 * d, r.Height + 2 * d);

    private static Color ToColor(ArgbColor c) => Color.FromRgb(c.R, c.G, c.B);
}
