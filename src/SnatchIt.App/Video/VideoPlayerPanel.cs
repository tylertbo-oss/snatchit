using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using SnatchIt.App.Shell;
using SnatchIt.Core.Media;

namespace SnatchIt.App.Video;

/// <summary>
/// A timeline with a frame strip, in/out trim handles and a playhead. Times are clamped so that
/// 0 ≤ In &lt; Out ≤ Duration, with at least <see cref="MinLength"/> between the handles.
/// </summary>
internal sealed class TrimTimeline : FrameworkElement
{
    private enum Drag { None, In, Out, Playhead }
    private const double HandleWidth = 10, Pad = 6;
    private Drag _drag;
    private IReadOnlyList<BitmapSource> _thumbs = Array.Empty<BitmapSource>();

    public static readonly TimeSpan MinLength = TimeSpan.FromMilliseconds(100);

    public TimeSpan Duration { get; private set; }
    public TimeSpan In { get; private set; }
    public TimeSpan Out { get; private set; }
    public TimeSpan Position { get; private set; }
    public bool IsTrimmed => In > TimeSpan.Zero || Out < Duration;

    /// <summary>Raised when the user drags the playhead or a handle (the argument is where to seek).</summary>
    public event Action<TimeSpan>? SeekRequested;
    public event Action? RangeChanged;

    public TrimTimeline()
    {
        Height = 64;
        Focusable = true;
        Cursor = Cursors.Hand;
        SnapsToDevicePixels = true;
        System.Windows.Automation.AutomationProperties.SetName(this, "Timeline. I sets the start, O sets the end.");
    }

    public void SetDuration(TimeSpan d)
    {
        Duration = d;
        In = TimeSpan.Zero;
        Out = d;
        Position = TimeSpan.Zero;
        InvalidateVisual();
        RangeChanged?.Invoke();
    }

    public void SetThumbnails(IReadOnlyList<BitmapSource> thumbs) { _thumbs = thumbs; InvalidateVisual(); }

    public void SetPosition(TimeSpan t) { Position = Clamp(t, TimeSpan.Zero, Duration); InvalidateVisual(); }

    public void SetRange(TimeSpan start, TimeSpan end)
    {
        if (Duration <= TimeSpan.Zero) return;
        start = Clamp(start, TimeSpan.Zero, Duration - MinLength);
        end = Clamp(end, start + MinLength, Duration);
        In = start; Out = end;
        InvalidateVisual();
        RangeChanged?.Invoke();
    }

    public void SetInAtPlayhead() => SetRange(Position, Out <= Position + MinLength ? Duration : Out);
    public void SetOutAtPlayhead() => SetRange(In >= Position - MinLength ? TimeSpan.Zero : In, Position);
    public void ResetRange() => SetRange(TimeSpan.Zero, Duration);

    private static TimeSpan Clamp(TimeSpan v, TimeSpan lo, TimeSpan hi) => v < lo ? lo : v > hi ? hi : v;

    private Rect Track => new(Pad, 4, Math.Max(1, ActualWidth - 2 * Pad), Math.Max(1, ActualHeight - 8));
    private double X(TimeSpan t) => Track.X + (Duration.Ticks == 0 ? 0 : Track.Width * t.Ticks / (double)Duration.Ticks);
    private TimeSpan T(double x) => Duration.Ticks == 0 ? TimeSpan.Zero : Clamp(TimeSpan.FromTicks((long)((x - Track.X) / Track.Width * Duration.Ticks)), TimeSpan.Zero, Duration);

    protected override void OnRender(DrawingContext dc)
    {
        var track = Track;
        var accent = (Brush)(TryFindResource("SD.Accent") ?? Brushes.DodgerBlue);
        var stroke = (Brush)(TryFindResource("SD.StrokeStrong") ?? Brushes.Gray);
        var alt = (Brush)(TryFindResource("SD.SurfaceAlt") ?? Brushes.DimGray);

        dc.PushClip(new RectangleGeometry(track, 6, 6));
        dc.DrawRectangle(alt, null, track);
        if (_thumbs.Count > 0)
        {
            double w = track.Width / _thumbs.Count;
            for (int i = 0; i < _thumbs.Count; i++)
            {
                var b = _thumbs[i];
                double h = track.Height, tw = b.PixelHeight > 0 ? h * b.PixelWidth / b.PixelHeight : w;
                // Fill each slot, cropping the thumbnail to its centre.
                dc.PushClip(new RectangleGeometry(new Rect(track.X + i * w, track.Y, w + 0.5, h)));
                dc.DrawImage(b, new Rect(track.X + i * w + (w - Math.Max(tw, w)) / 2, track.Y, Math.Max(tw, w), Math.Max(tw, w) * b.PixelHeight / Math.Max(1, b.PixelWidth)));
                dc.Pop();
            }
        }
        // Dim what is trimmed away.
        var dim = new SolidColorBrush(Color.FromArgb(170, 0, 0, 0));
        double xi = X(In), xo = X(Out);
        if (xi > track.X) dc.DrawRectangle(dim, null, new Rect(track.X, track.Y, xi - track.X, track.Height));
        if (xo < track.Right) dc.DrawRectangle(dim, null, new Rect(xo, track.Y, track.Right - xo, track.Height));
        dc.Pop();
        dc.DrawRoundedRectangle(null, new Pen(stroke, 1), track, 6, 6);

        // Selected range and handles.
        dc.DrawRectangle(null, new Pen(accent, 2), new Rect(xi, track.Y + 1, Math.Max(0, xo - xi), track.Height - 2));
        foreach (var x in new[] { xi, xo })
        {
            var r = new Rect(x - HandleWidth / 2, track.Y - 2, HandleWidth, track.Height + 4);
            dc.DrawRoundedRectangle(accent, null, r, 3, 3);
            var grip = new Pen(Brushes.White, 1.2);
            dc.DrawLine(grip, new Point(x - 1.5, r.Y + r.Height * 0.35), new Point(x - 1.5, r.Y + r.Height * 0.65));
            dc.DrawLine(grip, new Point(x + 1.5, r.Y + r.Height * 0.35), new Point(x + 1.5, r.Y + r.Height * 0.65));
        }

        // Playhead.
        double xp = X(Position);
        dc.DrawRectangle(Brushes.White, new Pen(Brushes.Black, 0.6), new Rect(xp - 1.5, 0, 3, ActualHeight));
        if (IsKeyboardFocused) dc.DrawRoundedRectangle(null, new Pen(accent, 1) { DashStyle = DashStyles.Dot }, new Rect(0.5, 0.5, ActualWidth - 1, ActualHeight - 1), 6, 6);
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        Focus();
        if (Duration <= TimeSpan.Zero) return;
        double x = e.GetPosition(this).X;
        if (Math.Abs(x - X(In)) <= HandleWidth) _drag = Drag.In;
        else if (Math.Abs(x - X(Out)) <= HandleWidth) _drag = Drag.Out;
        else _drag = Drag.Playhead;
        CaptureMouse();
        Apply(x);
        e.Handled = true;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        double x = e.GetPosition(this).X;
        if (_drag != Drag.None) { Apply(x); return; }
        Cursor = Math.Abs(x - X(In)) <= HandleWidth || Math.Abs(x - X(Out)) <= HandleWidth ? Cursors.SizeWE : Cursors.Hand;
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        _drag = Drag.None;
        ReleaseMouseCapture();
    }

    protected override void OnLostMouseCapture(MouseEventArgs e) => _drag = Drag.None;
    protected override void OnGotKeyboardFocus(KeyboardFocusChangedEventArgs e) => InvalidateVisual();
    protected override void OnLostKeyboardFocus(KeyboardFocusChangedEventArgs e) => InvalidateVisual();

    private void Apply(double x)
    {
        var t = T(x);
        switch (_drag)
        {
            case Drag.In: SetRange(t, Out); SetPosition(In); SeekRequested?.Invoke(In); break;
            case Drag.Out: SetRange(In, t); SetPosition(Out); SeekRequested?.Invoke(Out); break;
            case Drag.Playhead: SetPosition(t); SeekRequested?.Invoke(t); break;
        }
    }
}

/// <summary>
/// Video preview with transport controls and a trim timeline. Playback stays inside the trimmed range.
/// Keys: Space play/pause, I/O set start/end, ←/→ one frame (Shift: one second), Home/End jump to the range ends.
/// </summary>
internal sealed class VideoPlayerPanel : Grid
{
    private readonly MediaElement _media = new()
    {
        LoadedBehavior = MediaState.Manual,
        UnloadedBehavior = MediaState.Manual,
        ScrubbingEnabled = true,
        Stretch = Stretch.Uniform,
    };
    private readonly DispatcherTimer _tick = new(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(30) };
    private readonly Button _play;
    private readonly TextBlock _time = Ui.Label("0:00.0 / 0:00.0", secondary: true, size: 12);
    private readonly TextBlock _range = Ui.Label("", secondary: true, size: 12);
    private readonly TextBlock _error = Ui.Label("", size: 13);
    private bool _playing;
    private string? _path;
    private CancellationTokenSource? _stripCts;

    public TrimTimeline Timeline { get; } = new();
    public double FrameRate { get; set; } = 30;
    public TimeSpan Duration => Timeline.Duration;
    public string? Path => _path;
    public event Action? Opened;

    public TrimRange? Trim => Timeline.IsTrimmed ? new TrimRange(Timeline.In, Timeline.Out) : null;
    public TrimRange Range => new(Timeline.In, Timeline.Out);

    public VideoPlayerPanel()
    {
        RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var stage = new Border { CornerRadius = new CornerRadius(8), ClipToBounds = true, Background = Brushes.Black, MinHeight = 200 };
        var stageGrid = new Grid();
        stageGrid.Children.Add(_media);
        _error.Foreground = Brushes.White;
        _error.HorizontalAlignment = HorizontalAlignment.Center;
        _error.TextAlignment = TextAlignment.Center;
        _error.Margin = new Thickness(24);
        _error.Visibility = Visibility.Collapsed;
        stageGrid.Children.Add(_error);
        stage.Child = stageGrid;
        stage.MouseLeftButtonDown += (_, _) => TogglePlay();
        Children.Add(stage);

        Timeline.Margin = new Thickness(0, 10, 0, 0);
        Timeline.SeekRequested += t => { if (_playing) Pause(); Seek(t); };
        Timeline.RangeChanged += UpdateLabels;
        SetRow(Timeline, 1);
        Children.Add(Timeline);

        var bar = new DockPanel { Margin = new Thickness(0, 6, 0, 0), LastChildFill = false };
        _play = Ui.IconButton(Ui.Glyph.Play, "Play (Space)", TogglePlay);
        bar.Children.Add(_play);
        bar.Children.Add(Ui.IconButton(Ui.Glyph.Back, "Set start here (I)", () => Timeline.SetInAtPlayhead(), "Start"));
        bar.Children.Add(Ui.IconButton(Ui.Glyph.Front, "Set end here (O)", () => Timeline.SetOutAtPlayhead(), "End"));
        bar.Children.Add(Ui.IconButton(Ui.Glyph.Refresh, "Reset trim", () => Timeline.ResetRange()));
        _time.Margin = new Thickness(10, 0, 0, 0);
        bar.Children.Add(_time);
        DockPanel.SetDock(_range, Dock.Right);
        bar.Children.Add(_range);
        SetRow(bar, 2);
        Children.Add(bar);

        _media.MediaOpened += (_, _) =>
        {
            var d = _media.NaturalDuration.HasTimeSpan ? _media.NaturalDuration.TimeSpan : TimeSpan.Zero;
            if (Timeline.Duration != d) Timeline.SetDuration(d);
            Seek(TimeSpan.Zero);
            UpdateLabels();
            Opened?.Invoke();
        };
        _media.MediaFailed += (_, e) =>
        {
            Log.Error("Video preview failed for " + _path, e.ErrorException);
            _error.Text = "This video can't be previewed here (Windows may need the HEVC, AV1 or WebM video extension from the Microsoft Store). Exporting still works.";
            _error.Visibility = Visibility.Visible;
        };
        _media.MediaEnded += (_, _) => { Pause(); Seek(Timeline.In); };
        _tick.Tick += (_, _) => OnTick();
        Unloaded += (_, _) => Close();
        Focusable = true;
        PreviewKeyDown += OnKey;
    }

    /// <summary>Opens a file. <paramref name="knownDuration"/> lets the timeline work even if preview fails.</summary>
    public void Open(string path, TimeSpan? knownDuration = null)
    {
        Close();
        _path = path;
        _error.Visibility = Visibility.Collapsed;
        if (knownDuration is { } d && d > TimeSpan.Zero) Timeline.SetDuration(d);
        _media.Source = new Uri(path);
        _media.Pause(); // with LoadedBehavior=Manual this loads the first frame
        _ = LoadStripAsync(path);
    }

    /// <summary>Releases the file (needed before it is replaced or deleted).</summary>
    public void Close()
    {
        _stripCts?.Cancel();
        _tick.Stop();
        _playing = false;
        _media.Stop();
        _media.Close();
        _media.Source = null;
    }

    private async Task LoadStripAsync(string path)
    {
        var ff = AppServices.Ffmpeg;
        if (ff == null) return;
        _stripCts?.Cancel();
        var cts = _stripCts = new CancellationTokenSource();
        var dir = System.IO.Path.Combine(AppServices.TempDirectory, "strip-" + Guid.NewGuid().ToString("N")[..8]);
        try
        {
            var info = await ff.ProbeAsync(path, cts.Token);
            if (info.Duration <= TimeSpan.Zero) return;
            if (info.FrameRate > 0) FrameRate = info.FrameRate;
            Directory.CreateDirectory(dir);
            const int count = 14;
            double fps = count / Math.Max(0.5, info.Duration.TotalSeconds);
            await ff.RunAsync(FfmpegCommands.ExtractFrames(path, System.IO.Path.Combine(dir, "f%03d.jpg"), fps, 160), ct: cts.Token);
            var thumbs = Directory.GetFiles(dir, "f*.jpg").OrderBy(f => f, StringComparer.Ordinal).Take(count).Select(f =>
            {
                var b = new BitmapImage();
                b.BeginInit();
                b.CacheOption = BitmapCacheOption.OnLoad;
                b.UriSource = new Uri(f);
                b.EndInit();
                b.Freeze();
                return (BitmapSource)b;
            }).ToList();
            if (!cts.IsCancellationRequested) Timeline.SetThumbnails(thumbs);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { Log.Error("Building the frame strip", ex); }
        finally { try { Directory.Delete(dir, true); } catch (Exception ex) { Log.Error("Remove temporary video frames", ex); } }
    }

    public void TogglePlay() { if (_playing) Pause(); else Play(); }

    public void Play()
    {
        if (_media.Source == null) return;
        var pos = _media.Position;
        if (pos < Timeline.In || pos >= Timeline.Out - TimeSpan.FromMilliseconds(40)) Seek(Timeline.In);
        _media.Play();
        _playing = true;
        _tick.Start();
        _play.Content = Ui.Icon(Ui.Glyph.Pause, 16);
        _play.ToolTip = "Pause (Space)";
    }

    public void Pause()
    {
        _media.Pause();
        _playing = false;
        _tick.Stop();
        _play.Content = Ui.Icon(Ui.Glyph.Play, 16);
        _play.ToolTip = "Play (Space)";
        Timeline.SetPosition(_media.Position);
        UpdateLabels();
    }

    public void Seek(TimeSpan t)
    {
        t = t < TimeSpan.Zero ? TimeSpan.Zero : t > Duration ? Duration : t;
        _media.Position = t;
        Timeline.SetPosition(t);
        UpdateLabels();
    }

    private void OnTick()
    {
        var p = _media.Position;
        if (p >= Timeline.Out) { Pause(); Seek(Timeline.Out); return; }
        Timeline.SetPosition(p);
        UpdateLabels();
    }

    private void OnKey(object sender, KeyEventArgs e)
    {
        if (e.OriginalSource is TextBox or ComboBox) return;
        var frame = TimeSpan.FromSeconds(1.0 / Math.Max(1, FrameRate));
        bool shift = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift);
        switch (e.Key)
        {
            case Key.Space: TogglePlay(); break;
            case Key.I: Timeline.SetInAtPlayhead(); break;
            case Key.O: Timeline.SetOutAtPlayhead(); break;
            case Key.Left: if (_playing) Pause(); Seek(Timeline.Position - (shift ? TimeSpan.FromSeconds(1) : frame)); break;
            case Key.Right: if (_playing) Pause(); Seek(Timeline.Position + (shift ? TimeSpan.FromSeconds(1) : frame)); break;
            case Key.Home: Seek(Timeline.In); break;
            case Key.End: Seek(Timeline.Out); break;
            default: return;
        }
        e.Handled = true;
    }

    private void UpdateLabels()
    {
        _time.Text = Fmt(Timeline.Position) + " / " + Fmt(Duration);
        _range.Text = Timeline.IsTrimmed
            ? $"Keeping {Fmt(Timeline.In)} – {Fmt(Timeline.Out)} ({Fmt(Timeline.Out - Timeline.In)})"
            : "Whole video";
    }

    public static string Fmt(TimeSpan t) =>
        t.TotalHours >= 1 ? t.ToString(@"h\:mm\:ss\.f", CultureInfo.InvariantCulture) : t.ToString(@"m\:ss\.f", CultureInfo.InvariantCulture);
}
