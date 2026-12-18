using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Microsoft.Win32;
using SnatchIt.App.Library;
using SnatchIt.App.Recording;
using SnatchIt.App.Shell;
using SnatchIt.Core.Library;
using SnatchIt.Core.Media;
using SnatchIt.Core.Settings;

namespace SnatchIt.App.Video;

/// <summary>
/// Trims a recording and exports it as MP4, WebM or (through the GIF creator) a GIF.
/// The editor shows <see cref="Player"/> where the canvas goes and <see cref="Side"/> where the styles go.
/// </summary>
internal sealed class VideoWorkspace
{
    public string Path => _path;
    public CaptureItem? Item => _item;
    public UIElement Player => _playerHost;
    public UIElement Side { get; }
    public bool IsBusy => _cts != null;
    private readonly Border _playerHost;
    private Window? Owner => Window.GetWindow(_player);

    private string _path;
    private CaptureItem? _item;
    private MediaInfo? _info;
    private readonly VideoPlayerPanel _player = new();
    private readonly StackPanel _videoOptions = new();
    private readonly StackPanel _gifOptions = new();
    private readonly TextBlock _details = Ui.Label("Reading video…", secondary: true, size: 12);
    private readonly ProgressBar _progress = new() { Height = 4, Minimum = 0, Maximum = 1, Visibility = Visibility.Collapsed, Margin = new Thickness(0, 12, 0, 4) };
    private readonly TextBlock _status = Ui.Label("", secondary: true, size: 12);
    private readonly Button _export, _trimOriginal, _cancel;
    private readonly CheckBox _audio;
    private readonly ComboBox _widthCombo, _fpsCombo;
    private readonly StackPanel _widthHost = new(), _fpsHost = new();
    private CancellationTokenSource? _cts;

    private VideoContainer _container = VideoContainer.Mp4;
    private VideoCodec _codec;
    private RecordingQuality _quality;
    private int? _width;
    private double? _fps;
    private double _speed = 1;

    public VideoWorkspace(string path, CaptureItem? item)
    {
        _path = path;
        _item = item;
        var s = AppServices.Settings.Recording;
        _codec = s.Codec;
        _quality = s.Quality;
        _playerHost = new Border { Padding = new Thickness(24, 20, 24, 16), Child = _player };
        var side = new StackPanel { Margin = new Thickness(16, 12, 16, 16) };
        Side = new ScrollViewer { Content = side, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Focusable = false };

        side.Children.Add(Ui.Header("Export"));
        side.Children.Add(Ui.Labeled("Format", Ui.Combo(new[]
        {
            (VideoContainer.Mp4, "MP4 video (plays everywhere)"),
            (VideoContainer.WebM, "WebM video (smaller, for the web)"),
            (VideoContainer.Gif, "Animated GIF"),
        }, _container, c => { _container = c; UpdateOptionVisibility(); })));

        _videoOptions.Children.Add(Ui.Labeled("Video codec", Ui.Combo(new[]
        {
            (VideoCodec.H264, "H.264 (most compatible)"),
            (VideoCodec.Hevc, "HEVC (smaller files)"),
            (VideoCodec.Av1, "AV1 (smallest, newer players)"),
        }, _codec, c => _codec = c)));
        _videoOptions.Children.Add(Ui.Labeled("Quality", Ui.Combo(new[]
        {
            (RecordingQuality.Low, "Low (smallest)"),
            (RecordingQuality.Medium, "Medium"),
            (RecordingQuality.High, "High"),
            (RecordingQuality.Lossless, "Near lossless (largest)"),
        }, _quality, q => _quality = q)));
        _widthCombo = Ui.Combo(new[] { ((int?)null, "Original") }, null, w => _width = w);
        _widthHost.Children.Add(Ui.Labeled("Size", _widthCombo));
        _videoOptions.Children.Add(_widthHost);
        _fpsCombo = Ui.Combo(new[] { ((double?)null, "Original") }, null, f => _fps = f);
        _fpsHost.Children.Add(Ui.Labeled("Frame rate", _fpsCombo));
        _videoOptions.Children.Add(_fpsHost);
        _videoOptions.Children.Add(Ui.Labeled("Speed", Ui.Combo(new[]
        {
            (0.5, "0.5×"), (1.0, "Normal"), (1.25, "1.25×"), (1.5, "1.5×"), (2.0, "2×"), (4.0, "4×"),
        }, 1.0, v => _speed = v)));
        _audio = Ui.Check("Include audio", true, _ => { });
        _videoOptions.Children.Add(_audio);
        side.Children.Add(_videoOptions);

        _gifOptions.Children.Add(Ui.Label("GIFs have their own settings for frame rate, size and colors, with a live size estimate.", secondary: true, size: 12));
        side.Children.Add(_gifOptions);

        var buttons = new WrapPanel { Margin = new Thickness(0, 16, 0, 0) };
        _export = Ui.Button("Export…", () => _ = ExportAsync(), primary: true, glyph: Ui.Glyph.Export);
        buttons.Children.Add(_export);
        _trimOriginal = Ui.Button("Trim this recording", () => _ = TrimOriginalAsync(), glyph: Ui.Glyph.Cut);
        _trimOriginal.ToolTip = "Replace this video with the trimmed part. The cut-away parts are deleted.";
        buttons.Children.Add(_trimOriginal);
        side.Children.Add(buttons);

        side.Children.Add(_progress);
        var statusRow = new DockPanel();
        _cancel = Ui.Button("Cancel", () => _cts?.Cancel());
        _cancel.Visibility = Visibility.Collapsed;
        DockPanel.SetDock(_cancel, Dock.Right);
        statusRow.Children.Add(_cancel);
        statusRow.Children.Add(_status);
        side.Children.Add(statusRow);

        side.Children.Add(Ui.Divider());
        side.Children.Add(Ui.Header("Details"));
        side.Children.Add(_details);
        var actions = new WrapPanel { Margin = new Thickness(0, 10, 0, 0) };
        actions.Children.Add(Ui.IconButton(Ui.Glyph.Copy, "Copy the file (paste into chat or email)", () => ClipboardHelper.SetFiles(new[] { _path }), "Copy"));
        actions.Children.Add(Ui.IconButton(Ui.Glyph.Folder, "Show in folder", () => AppServices.OpenInExplorer(_path), "Folder"));
        actions.Children.Add(Ui.IconButton(Ui.Glyph.Play, "Open in your video player", () => AppServices.OpenWithShell(_path), "Player"));
        side.Children.Add(actions);

        side.Children.Add(Ui.Label("Space plays and pauses. I and O set the start and end. Arrow keys step one frame; with Shift, one second.", secondary: true, size: 12)
            .Also(t => t.Margin = new Thickness(0, 16, 0, 0)));

        _player.Timeline.RangeChanged += UpdateOptionVisibility;
        UpdateOptionVisibility();
    }

    /// <summary>Starts the preview; call once the panels are on screen.</summary>
    public async Task StartAsync()
    {
        _player.Open(_path);
        _player.Focus();
        await LoadInfoAsync();
    }

    public void Focus() => _player.Focus();

    /// <summary>Stops playback and any export, and lets go of the file. False if the user chose to keep exporting.</summary>
    public bool TryClose()
    {
        if (_cts != null)
        {
            if (Ui.Ask(Owner, "Export in progress", "Stop the export and leave this video?", MessageBoxButton.YesNo, "Stop", "Keep exporting") != MessageBoxResult.Yes) return false;
            _cts.Cancel();
        }
        _player.Close();
        return true;
    }

    private async Task LoadInfoAsync()
    {
        var ff = AppServices.Ffmpeg;
        if (ff == null)
        {
            _details.Text = "FFmpeg wasn't found, so this video can be previewed but not exported. Set its location in Settings > Video.";
            _export.IsEnabled = _trimOriginal.IsEnabled = false;
            return;
        }
        try
        {
            var info = _info = await ff.ProbeAsync(_path);
            if (info.FrameRate > 0) _player.FrameRate = info.FrameRate;
            if (_player.Duration <= TimeSpan.Zero && info.Duration > TimeSpan.Zero) _player.Timeline.SetDuration(info.Duration);
            _audio.IsEnabled = info.HasAudio;
            _audio.IsChecked = info.HasAudio;
            _audio.Content = info.AudioStreams > 1 ? $"Include audio ({info.AudioStreams} tracks)" : info.HasAudio ? "Include audio" : "No audio in this video";
            _details.Text = string.Join("\n", new[]
            {
                $"{info.Width} × {info.Height}, {info.FrameRate:0.##} fps",
                "Length " + VideoPlayerPanel.Fmt(info.Duration),
                (info.VideoCodec ?? "unknown").ToUpperInvariant() + (info.HasAudio ? $", {info.AudioStreams} audio track{(info.AudioStreams == 1 ? "" : "s")}" : ", no audio"),
                CleanupPlanner.FormatBytes(info.SizeBytes),
            });
            var widths = new List<(int?, string)> { (null, $"Original ({info.Width} × {info.Height})") };
            foreach (var w in new[] { 2560, 1920, 1600, 1280, 960, 720, 640 })
                if (w < info.Width) widths.Add((w, $"{w} × {(int)Math.Round(info.Height * (double)w / info.Width / 2) * 2}"));
            ReplaceCombo(_widthHost, "Size", Ui.Combo(widths, null, w => _width = w));
            var rates = new List<(double?, string)> { (null, $"Original ({info.FrameRate:0.##} fps)") };
            foreach (var r in new[] { 60.0, 30.0, 24.0, 15.0 })
                if (r < info.FrameRate - 0.5) rates.Add((r, $"{r:0} fps"));
            ReplaceCombo(_fpsHost, "Frame rate", Ui.Combo(rates, null, f => _fps = f));
        }
        catch (Exception ex)
        {
            Log.Error("Probing " + _path, ex);
            _details.Text = "Couldn't read this video's details: " + ex.Message;
        }
    }

    private static void ReplaceCombo(StackPanel host, string label, ComboBox combo)
    {
        host.Children.Clear();
        host.Children.Add(Ui.Labeled(label, combo));
    }

    private void UpdateOptionVisibility()
    {
        bool gif = _container == VideoContainer.Gif;
        _videoOptions.Visibility = gif ? Visibility.Collapsed : Visibility.Visible;
        _gifOptions.Visibility = gif ? Visibility.Visible : Visibility.Collapsed;
        _export.Content = gif ? "Open in GIF creator" : "Export…";
        _trimOriginal.Visibility = _player.Timeline.IsTrimmed && !gif ? Visibility.Visible : Visibility.Collapsed;
    }

    private void SetBusy(bool busy, string text = "")
    {
        _export.IsEnabled = _trimOriginal.IsEnabled = !busy;
        _progress.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        _progress.Value = 0;
        _cancel.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        _status.Text = text;
    }

    private async Task ExportAsync()
    {
        if (_container == VideoContainer.Gif)
        {
            _player.Pause();
            GifController.ShowCreator(_path, _player.Trim);
            return;
        }
        var ext = _container == VideoContainer.WebM ? ".webm" : ".mp4";
        var dlg = new SaveFileDialog
        {
            Title = "Export video",
            InitialDirectory = System.IO.Path.GetDirectoryName(_path),
            FileName = System.IO.Path.GetFileNameWithoutExtension(_path) + (_player.Trim != null ? " (trimmed)" : " (export)") + ext,
            Filter = _container == VideoContainer.WebM ? "WebM video|*.webm" : "MP4 video|*.mp4",
            AddExtension = true,
            OverwritePrompt = true,
        };
        if (dlg.ShowDialog(Owner!) != true) return;
        var output = dlg.FileName;
        if (string.Equals(System.IO.Path.GetFullPath(output), System.IO.Path.GetFullPath(_path), StringComparison.OrdinalIgnoreCase))
        {
            Ui.Error(Owner, "Choose another name", "Exporting over the video that is open isn't possible. Use \"Trim this recording\" to replace it.");
            return;
        }
        var options = new VideoExportOptions
        {
            Container = _container,
            Codec = _codec,
            Encoder = AppServices.Settings.Recording.Encoder,
            Quality = _quality,
            Trim = _player.Trim,
            Width = _width,
            FrameRate = _fps,
            IncludeAudio = _audio.IsChecked == true,
            Speed = _speed,
        };
        if (await RunExportAsync(output, options, "Exporting"))
        {
            var item = await AddToLibraryAsync(output, CaptureKind.Video);
            _status.Text = "Saved " + System.IO.Path.GetFileName(output);
            if (AppServices.Settings.Capture.CopyToClipboard) ClipboardHelper.SetFiles(new[] { output });
            Notifier.Info("Video exported", System.IO.Path.GetFileName(output));
            _ = item;
        }
    }

    private async Task<bool> RunExportAsync(string output, VideoExportOptions options, string verb)
    {
        FfmpegRunner ff;
        try { ff = AppServices.RequireFfmpeg(); }
        catch (Exception ex) { Ui.Error(Owner, "Can't export", ex.Message); return false; }
        _player.Pause();
        var support = await AppServices.Encoders();
        bool hasAudio = _info?.HasAudio ?? true;
        var total = (options.Trim?.Duration ?? _player.Duration) / Math.Max(0.01, options.Speed);
        var encoder = FfmpegCommands.SelectVideoEncoder(options.Container, options.Codec, options.Encoder, support);
        SetBusy(true, verb + " with " + encoder.Replace('_', ' ').ToUpperInvariant().Replace(" NVENC", " (NVIDIA)") + "…");
        _cts = new CancellationTokenSource();
        var progress = new Progress<double>(p => _progress.Value = p);
        var temp = output + ".part" + System.IO.Path.GetExtension(output);
        try
        {
            await ff.RunAsync(FfmpegCommands.ExportVideo(_path, temp, options, support, hasAudio), total, progress, _cts.Token);
            if (File.Exists(output)) File.Delete(output);
            File.Move(temp, output);
            SetBusy(false);
            return true;
        }
        catch (OperationCanceledException)
        {
            SetBusy(false, "Export cancelled.");
            return false;
        }
        catch (Exception ex)
        {
            Log.Error("Video export", ex);
            SetBusy(false, "Export failed.");
            Ui.Error(Owner, "Export failed", ex.Message);
            return false;
        }
        finally
        {
            _cts?.Dispose();
            _cts = null;
            try { if (File.Exists(temp)) File.Delete(temp); } catch (IOException) { }
        }
    }

    /// <summary>Replaces the open video with its trimmed part (re-encoded with the same codec for frame accuracy).</summary>
    private async Task TrimOriginalAsync()
    {
        var trim = _player.Trim;
        if (trim == null) return;
        if (Ui.Ask(Owner, "Trim this recording?",
                $"Only {VideoPlayerPanel.Fmt(trim.Start)} – {VideoPlayerPanel.Fmt(trim.End)} will be kept and the rest deleted. Use Export to keep the original instead.",
                MessageBoxButton.YesNo, "Trim", "Cancel") != MessageBoxResult.Yes) return;

        var codec = (_info?.VideoCodec ?? "h264").ToLowerInvariant() switch { "hevc" or "h265" => VideoCodec.Hevc, "av1" => VideoCodec.Av1, _ => VideoCodec.H264 };
        var container = System.IO.Path.GetExtension(_path).Equals(".webm", StringComparison.OrdinalIgnoreCase) ? VideoContainer.WebM : VideoContainer.Mp4;
        var temp = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(_path)!, System.IO.Path.GetFileNameWithoutExtension(_path) + ".trimmed" + System.IO.Path.GetExtension(_path));
        var ok = await RunExportAsync(temp, new VideoExportOptions
        {
            Container = container,
            Codec = codec,
            Encoder = AppServices.Settings.Recording.Encoder,
            Quality = RecordingQuality.High,
            Trim = trim,
            IncludeAudio = true,
        }, "Trimming");
        if (!ok) return;
        try
        {
            _player.Close();
            await Task.Delay(150); // let the preview release the file
            File.Move(temp, _path, overwrite: true);
        }
        catch (Exception ex)
        {
            Log.Error("Replacing the trimmed video", ex);
            Ui.Error(Owner, "Couldn't replace the video", ex.Message + "\nThe trimmed copy was kept as " + System.IO.Path.GetFileName(temp) + ".");
            _player.Open(_path);
            return;
        }
        _item ??= AppServices.Library.GetByPath(_path);
        if (_item != null)
        {
            _item.FileSize = new FileInfo(_path).Length;
            _item.ModifiedUtc = DateTime.UtcNow;
            try { await LibraryMaintenance.FillDetailsAsync(_item); } catch (Exception ex) { Log.Error("Refreshing details", ex); }
            AppServices.Library.Update(_item);
        }
        _player.Open(_path);
        await LoadInfoAsync();
        _status.Text = "Trimmed.";
    }

    internal static async Task<CaptureItem> AddToLibraryAsync(string path, CaptureKind kind, string? sourceApp = null)
    {
        var existing = AppServices.Library.GetByPath(path);
        if (existing != null) AppServices.Library.Delete(existing.Id);
        var item = new CaptureItem
        {
            Kind = kind,
            FilePath = path,
            Title = System.IO.Path.GetFileNameWithoutExtension(path),
            FileSize = new FileInfo(path).Length,
            SourceApp = sourceApp,
            CreatedUtc = DateTime.UtcNow,
            ModifiedUtc = DateTime.UtcNow,
        };
        item.Id = AppServices.Library.Add(item);
        try
        {
            await LibraryMaintenance.FillDetailsAsync(item);
            AppServices.Library.Update(item);
        }
        catch (Exception ex) { Log.Error("Reading details of " + path, ex); }
        return item;
    }
}
