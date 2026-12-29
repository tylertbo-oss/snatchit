using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;
using SnatchIt.App.Shell;
using SnatchIt.Core.Library;
using SnatchIt.Core.Media;

namespace SnatchIt.App.Video;

/// <summary>
/// Turns a video into a GIF: trim, frame rate, size, colours and speed, with presets for Discord,
/// Teams and documentation and a size estimate made by encoding samples of the clip.
/// </summary>
internal sealed class GifCreatorWindow : ThemedWindow
{
    private static GifCreatorWindow? _instance;

    private string? _source;
    private MediaInfo? _info;
    private readonly VideoPlayerPanel _player = new();
    private readonly TextBlock _sourceName = Ui.Label("No video chosen", size: 14, weight: FontWeights.SemiBold);
    private readonly StackPanel _presetList = new();
    private readonly List<ToggleButton> _presetButtons = new();
    private readonly StackPanel _settingsHost = new();
    private readonly TextBlock _estimate = Ui.Label("—", size: 22, weight: FontWeights.SemiBold);
    private readonly TextBlock _estimateNote = Ui.Label("", secondary: true, size: 12);
    private readonly TextBlock _target = Ui.Label("", size: 12);
    private readonly Button _fit;
    private readonly Button _export;
    private readonly ProgressBar _progress = new() { Height = 4, Minimum = 0, Maximum = 1, Visibility = Visibility.Collapsed, Margin = new Thickness(0, 12, 0, 4) };
    private readonly TextBlock _status = Ui.Label("", secondary: true, size: 12);
    private readonly Button _cancel;
    private readonly WrapPanel _done = new() { Visibility = Visibility.Collapsed, Margin = new Thickness(0, 8, 0, 0) };
    private readonly DispatcherTimer _estimateDebounce = new() { Interval = TimeSpan.FromMilliseconds(700) };
    private CancellationTokenSource? _estimateCts, _exportCts;
    private string? _lastOutput;

    // Current settings
    private GifPreset? _preset;
    private int _fps = 15, _width = 640, _colors = 256, _loop;
    private string _dither = "sierra2_4a";
    private double _speed = 1;
    private long _lastEstimate;
    private bool _applyingPreset;

    public static void Show(string? path, TrimRange? trim)
    {
        if (_instance == null)
        {
            _instance = new GifCreatorWindow();
            _instance.Closed += (_, _) => _instance = null;
            _instance.Show();
        }
        else
        {
            if (_instance.WindowState == WindowState.Minimized) _instance.WindowState = WindowState.Normal;
            _instance.Activate();
        }
        if (path != null) _ = _instance.LoadSourceAsync(path, trim);
        else if (_instance._source == null) _instance.Dispatcher.BeginInvoke(DispatcherPriority.Background, () => _instance?.ChooseSource());
    }

    private GifCreatorWindow()
    {
        Title = "GIF creator — SnatchIt";
        Width = 1180;
        Height = 780;
        MinWidth = 800;
        MinHeight = 520;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        var gs = AppServices.Settings.Gif;
        _fps = gs.FrameRate; _width = gs.MaxWidth; _colors = gs.Colors; _dither = gs.Dither; _loop = gs.Loop;

        var root = new Grid { Margin = new Thickness(16) };
        root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(340) });

        var left = new DockPanel();
        var sourceRow = new DockPanel { Margin = new Thickness(0, 0, 0, 10) };
        var pick = Ui.Button("Choose video…", ChooseSource, glyph: Ui.Glyph.Folder);
        DockPanel.SetDock(pick, Dock.Right);
        sourceRow.Children.Add(pick);
        var recent = Ui.IconButton(Ui.Glyph.Library, "Recent recordings", () => { });
        recent.Click += (_, _) => ShowRecentMenu(recent);
        DockPanel.SetDock(recent, Dock.Right);
        sourceRow.Children.Add(recent);
        _sourceName.TextTrimming = TextTrimming.CharacterEllipsis;
        _sourceName.TextWrapping = TextWrapping.NoWrap;
        sourceRow.Children.Add(_sourceName);
        DockPanel.SetDock(sourceRow, Dock.Top);
        left.Children.Add(sourceRow);
        left.Children.Add(_player);
        root.Children.Add(left);

        var side = new StackPanel { Margin = new Thickness(18, 0, 16, 0) }; // room for the scrollbar
        var scroll = new ScrollViewer { Content = side, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        Grid.SetColumn(scroll, 1);
        root.Children.Add(scroll);

        side.Children.Add(Ui.Header("Made for"));
        foreach (var p in GifPresets.All)
        {
            var text = new StackPanel();
            text.Margin = new Thickness(Studio.Gap, Studio.Tight, Studio.Gap, Studio.Tight);
            text.Children.Add(Ui.Label(p.Name, size: Studio.Body, weight: FontWeights.SemiBold));
            text.Children.Add(Ui.Label(p.Description, secondary: true, size: 12));
            var b = new SnatchIt.App.Editor.ToolButton
            {
                HorizontalAlignment = HorizontalAlignment.Stretch,
                Content = text,
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                Style = (Style)FindResource("SD.Tile"),
                Margin = new Thickness(0, 0, 0, 6),
                Tag = p,
            };
            Ui.AutomationName(b, p.Name + " preset");
            b.Click += (_, _) => ApplyPreset(p);
            _presetButtons.Add(b);
            _presetList.Children.Add(b);
        }
        side.Children.Add(_presetList);

        side.Children.Add(Ui.Divider());
        side.Children.Add(_settingsHost);

        side.Children.Add(Ui.Divider());
        side.Children.Add(Ui.Label("Estimated size", secondary: true, size: 12));
        side.Children.Add(_estimate);
        side.Children.Add(_estimateNote);
        side.Children.Add(_target);
        _fit = Ui.Button("Make it fit", FitToTarget);
        _fit.Visibility = Visibility.Collapsed;
        _fit.Margin = new Thickness(0, 6, 0, 0);
        _fit.HorizontalAlignment = HorizontalAlignment.Left;
        side.Children.Add(_fit);

        _export = Ui.Button("Save GIF", () => _ = ExportAsync(), primary: true, glyph: Ui.Glyph.Gif);
        _export.Margin = new Thickness(0, 16, 0, 0);
        _export.HorizontalAlignment = HorizontalAlignment.Left;
        _export.IsEnabled = false;
        side.Children.Add(_export);
        side.Children.Add(_progress);
        var statusRow = new DockPanel();
        _cancel = Ui.Button("Cancel", () => _exportCts?.Cancel());
        _cancel.Visibility = Visibility.Collapsed;
        DockPanel.SetDock(_cancel, Dock.Right);
        statusRow.Children.Add(_cancel);
        statusRow.Children.Add(_status);
        side.Children.Add(statusRow);
        _done.Children.Add(Ui.IconButton(Ui.Glyph.Copy, "Copy the GIF file", () => { if (_lastOutput != null) ClipboardHelper.SetFiles(new[] { _lastOutput }); }, "Copy"));
        _done.Children.Add(Ui.IconButton(Ui.Glyph.Folder, "Show in folder", () => { if (_lastOutput != null) AppServices.OpenInExplorer(_lastOutput); }, "Folder"));
        _done.Children.Add(Ui.IconButton(Ui.Glyph.Play, "Open the GIF", () => { if (_lastOutput != null) AppServices.OpenWithShell(_lastOutput); }, "Open"));
        side.Children.Add(_done);

        Content = root;
        _preset = GifPresets.Find(gs.Preset);
        _lastTargetPreset = _preset?.TargetBytes != null ? _preset : null;
        BuildSettings();
        SyncPresetButtons();

        _player.Timeline.RangeChanged += ScheduleEstimate;
        _estimateDebounce.Tick += (_, _) => { _estimateDebounce.Stop(); _ = EstimateAsync(); };
        Closing += (_, e) =>
        {
            if (_exportCts != null && Ui.Ask(this, "Saving a GIF", "Stop saving and close?", MessageBoxButton.YesNo, "Stop and close", "Keep going") != MessageBoxResult.Yes)
                e.Cancel = true;
        };
        Closed += (_, _) => { _estimateCts?.Cancel(); _exportCts?.Cancel(); _player.Close(); SaveDefaults(); };
        PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape && _exportCts == null) Close(); };
    }

    private int SourceWidth => _info?.Width ?? 1920;

    private void BuildSettings()
    {
        _settingsHost.Children.Clear();
        int maxW = Math.Max(160, Math.Min(SourceWidth, 1920));
        _width = Math.Clamp(_width, 120, maxW);
        _settingsHost.Children.Add(Ui.Slider("Frame rate", 5, 30, _fps, v => { _fps = (int)v; Changed(); }, "0 'fps'"));
        _settingsHost.Children.Add(Ui.Slider("Width", 120, maxW, _width, v => { _width = (int)v & ~1; Changed(); }, "0 'px'", 2));
        _settingsHost.Children.Add(Ui.Labeled("Colors", Ui.Combo(new[] { (256, "256 (best)"), (192, "192"), (128, "128"), (64, "64"), (32, "32 (smallest)") }, Nearest(_colors, 256, 192, 128, 64, 32), c => { _colors = c; Changed(); })));
        _settingsHost.Children.Add(Ui.Labeled("Dithering", Ui.Combo(new[]
        {
            ("sierra2_4a", "Smooth (photos, gradients)"),
            ("bayer", "Pattern (sharp UI text, smaller)"),
            ("none", "None (flat colors, smallest)"),
        }, _dither is "bayer" or "none" ? _dither : "sierra2_4a", d => { _dither = d; Changed(); })));
        _settingsHost.Children.Add(Ui.Labeled("Speed", Ui.Combo(new[] { (0.5, "0.5×"), (1.0, "Normal"), (1.5, "1.5×"), (2.0, "2×"), (3.0, "3×") }, _speed, s => { _speed = s; Changed(); })));
        _settingsHost.Children.Add(Ui.Check("Loop forever", _loop == 0, on => { _loop = on ? 0 : -1; Changed(); }));
    }

    private static int Nearest(int v, params int[] options) => options.OrderBy(o => Math.Abs(o - v)).First();

    private void Changed()
    {
        if (_applyingPreset) return;
        _preset = null;
        SyncPresetButtons();
        ScheduleEstimate();
    }

    private void ApplyPreset(GifPreset p)
    {
        _preset = p;
        _lastTargetPreset = p.TargetBytes != null ? p : null;
        _fps = p.FrameRate;
        _width = Math.Min(p.MaxWidth, SourceWidth) & ~1;
        _colors = p.Colors;
        _dither = p.Dither;
        _applyingPreset = true;
        try { BuildSettings(); } finally { _applyingPreset = false; }
        SyncPresetButtons();
        ScheduleEstimate();
    }

    private void SyncPresetButtons()
    {
        foreach (var b in _presetButtons) b.IsChecked = ReferenceEquals(b.Tag, _preset);
    }

    private GifExportOptions CurrentOptions() => new()
    {
        FrameRate = _fps,
        Width = _width < SourceWidth ? _width : null,
        Colors = _colors,
        Dither = _dither,
        Loop = _loop,
        Trim = _player.Trim,
        Speed = _speed,
    };

    private void ChooseSource()
    {
        var dlg = new OpenFileDialog
        {
            Title = "Choose a video to turn into a GIF",
            Filter = "Videos|*.mp4;*.webm;*.mkv;*.mov;*.avi;*.gif|All files|*.*",
            InitialDirectory = AppServices.CurrentCaptureFolder(),
        };
        if (dlg.ShowDialog(this) == true) _ = LoadSourceAsync(dlg.FileName, null);
    }

    private void ShowRecentMenu(FrameworkElement anchor)
    {
        var menu = new ContextMenu { PlacementTarget = anchor, Placement = PlacementMode.Bottom };
        var videos = AppServices.Library.Search(SearchQuery.Parse("type:video"), limit: 12);
        if (videos.Count == 0) menu.Items.Add(new MenuItem { Header = "No recordings yet", IsEnabled = false });
        foreach (var v in videos)
        {
            var mi = new MenuItem { Header = v.Title + "  ·  " + v.CreatedUtc.ToLocalTime().ToString("g") };
            mi.Click += (_, _) => _ = LoadSourceAsync(v.FilePath, null);
            menu.Items.Add(mi);
        }
        menu.IsOpen = true;
    }

    private async Task LoadSourceAsync(string path, TrimRange? trim)
    {
        if (!File.Exists(path)) { Ui.Error(this, "Video not found", path); return; }
        var ff = AppServices.Ffmpeg;
        if (ff == null)
        {
            Ui.Error(this, "FFmpeg is needed", "Making GIFs needs FFmpeg. It is installed with SnatchIt; if you removed it, set its location in Settings > Video.");
            return;
        }
        _source = path;
        _sourceName.Text = Path.GetFileName(path);
        _sourceName.ToolTip = path;
        _done.Visibility = Visibility.Collapsed;
        _status.Text = "";
        try
        {
            _info = await ff.ProbeAsync(path);
        }
        catch (Exception ex)
        {
            Log.Error("Probing " + path, ex);
            Ui.Error(this, "Can't read this video", ex.Message);
            return;
        }
        _player.Open(path, _info.Duration);
        if (_info.FrameRate > 0) _player.FrameRate = _info.FrameRate;
        if (trim != null) _player.Timeline.SetRange(trim.Start, trim.End);
        if (_preset != null) ApplyPreset(_preset); else { BuildSettings(); ScheduleEstimate(); }
        _export.IsEnabled = true;
    }

    private void ScheduleEstimate()
    {
        if (_source == null || _info == null) return;
        var o = CurrentOptions();
        var clip = (o.Trim ?? TrimRange.Full(_info.Duration)).Duration / Math.Max(0.01, o.Speed);
        int w = o.Width ?? _info.Width, h = (int)Math.Round(_info.Height * (double)w / Math.Max(1, _info.Width));
        long quick = GifSizeEstimator.Heuristic(w, h, o.FrameRate, clip, o.Colors);
        ShowEstimate(quick, "rough guess, checking…");
        _estimateCts?.Cancel();
        _estimateDebounce.Stop();
        _estimateDebounce.Start();
    }

    private async Task EstimateAsync()
    {
        var ff = AppServices.Ffmpeg;
        if (ff == null || _source == null || _info == null) return;
        var cts = _estimateCts = new CancellationTokenSource();
        try
        {
            var o = CurrentOptions();
            var est = await GifSizeEstimator.EstimateAsync(ff, _source, o, _info.Duration, AppServices.TempDirectory, cts.Token);
            if (!cts.IsCancellationRequested) ShowEstimate(est.Bytes, est.IsExact ? "exact" : "from " + est.Method);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            Log.Error("GIF size estimate", ex);
            if (!cts.IsCancellationRequested) _estimateNote.Text = "rough guess (sampling failed)";
        }
    }

    private void ShowEstimate(long bytes, string note)
    {
        _lastEstimate = bytes;
        var o = CurrentOptions();
        int w = o.Width ?? _info?.Width ?? 0, h = _info == null ? 0 : (int)Math.Round(_info.Height * (double)w / Math.Max(1, _info.Width));
        _estimate.Text = "About " + CleanupPlanner.FormatBytes(bytes);
        _estimateNote.Text = $"{w} × {h}, {o.FrameRate} fps, {o.Colors} colors · {note}";
        var limit = (_preset ?? LastTargetPreset())?.TargetBytes;
        if (limit is { } t)
        {
            bool fits = bytes <= t;
            _target.Text = fits ? $"Fits the {(_preset ?? LastTargetPreset())!.Name} limit of {CleanupPlanner.FormatBytes(t)}." : $"Over the {(_preset ?? LastTargetPreset())!.Name} limit of {CleanupPlanner.FormatBytes(t)}.";
            _target.SetResourceReference(TextBlock.ForegroundProperty, fits ? "SD.TextSecondary" : "SD.Danger");
            _fit.Visibility = fits ? Visibility.Collapsed : Visibility.Visible;
        }
        else { _target.Text = ""; _fit.Visibility = Visibility.Collapsed; }
    }

    private GifPreset? _lastTargetPreset;
    private GifPreset? LastTargetPreset() => _lastTargetPreset;

    private void FitToTarget()
    {
        var target = (_preset ?? LastTargetPreset())?.TargetBytes;
        if (target == null || _info == null || _lastEstimate <= 0) return;
        _lastTargetPreset = _preset ?? _lastTargetPreset;
        // Aim a little under the limit: the estimate is extrapolated from samples.
        var s = GifFitPlanner.Suggest(CurrentOptions(), _info.Width, _lastEstimate, (long)(target.Value * 0.92));
        _fps = s.Options.FrameRate;
        _width = (s.Options.Width ?? _info.Width) & ~1;
        _colors = s.Options.Colors;
        _applyingPreset = true;
        try { BuildSettings(); } finally { _applyingPreset = false; }
        _status.Text = s.Explanation;
        ScheduleEstimate();
    }

    private async Task ExportAsync()
    {
        if (_source == null || _info == null) return;
        FfmpegRunner ff;
        try { ff = AppServices.RequireFfmpeg(); }
        catch (Exception ex) { Ui.Error(this, "Can't save the GIF", ex.Message); return; }
        if (_preset != null) _lastTargetPreset = _preset;
        _player.Pause();
        _estimateCts?.Cancel();
        var o = CurrentOptions();
        var output = AppServices.NewCapturePath(".gif", "GIF", Path.GetFileNameWithoutExtension(_source));
        var temp = output + ".part.gif";
        var total = (o.Trim ?? TrimRange.Full(_info.Duration)).Duration / Math.Max(0.01, o.Speed);
        _exportCts = new CancellationTokenSource();
        _export.IsEnabled = false;
        _progress.Visibility = Visibility.Visible;
        _progress.Value = 0;
        _cancel.Visibility = Visibility.Visible;
        _done.Visibility = Visibility.Collapsed;
        _status.Text = "Saving GIF…";
        try
        {
            await ff.RunAsync(FfmpegCommands.ExportGif(_source, temp, o), total, new Progress<double>(p => _progress.Value = p), _exportCts.Token);
            File.Move(temp, output, overwrite: true);
            _lastOutput = output;
            await VideoWorkspace.AddToLibraryAsync(output, CaptureKind.Gif);
            var size = new FileInfo(output).Length;
            _status.Text = "Saved " + Path.GetFileName(output) + " (" + CleanupPlanner.FormatBytes(size) + ")";
            var limit = (_preset ?? LastTargetPreset())?.TargetBytes;
            if (limit is { } t && size > t)
                _status.Text += $". It is over the {CleanupPlanner.FormatBytes(t)} limit; try \"Make it fit\".";
            _done.Visibility = Visibility.Visible;
            if (AppServices.Settings.Capture.CopyToClipboard) ClipboardHelper.SetFiles(new[] { output });
        }
        catch (OperationCanceledException) { _status.Text = "Cancelled."; }
        catch (Exception ex)
        {
            Log.Error("GIF export", ex);
            _status.Text = "Saving failed.";
            Ui.Error(this, "Couldn't save the GIF", ex.Message);
        }
        finally
        {
            try { if (File.Exists(temp)) File.Delete(temp); } catch (IOException) { }
            _exportCts?.Dispose();
            _exportCts = null;
            _export.IsEnabled = true;
            _progress.Visibility = Visibility.Collapsed;
            _cancel.Visibility = Visibility.Collapsed;
        }
    }

    /// <summary>Remembers the last settings as the defaults for next time.</summary>
    private void SaveDefaults()
    {
        var g = AppServices.Settings.Gif;
        g.FrameRate = _fps;
        g.MaxWidth = _width;
        g.Colors = _colors;
        g.Dither = _dither;
        g.Loop = _loop;
        g.Preset = _preset?.Name ?? "";
        AppServices.SaveSettings(raiseChanged: false);
    }
}
