using System.IO;
using System.Windows;
using System.Windows.Threading;
using SnatchIt.App.Capture;
using SnatchIt.App.Interop;
using SnatchIt.App.Library;
using SnatchIt.App.Shell;
using SnatchIt.Core.Docs;
using SnatchIt.Core.Geometry;
using SnatchIt.Core.Library;
using SnatchIt.Core.Settings;

namespace SnatchIt.App.Recording;

/// <summary>
/// Runs one screen recording at a time: pick the area, count down, record with the control bar,
/// then save to the library and open the video editor.
/// </summary>
public static class RecordingController
{
    private static ScreenRecorder? _recorder;
    private static RecordingControlBar? _bar;
    private static RecordingBorder? _border;
    private static PointerEffects? _pointer;
    private static DispatcherTimer? _followTimer;
    private static string? _sourceApp, _sourceTitle;
    private static bool _starting, _stopping;

    public static bool IsRecording => _recorder != null;
    public static bool IsPaused => _recorder?.IsPaused == true;
    public static event Action? StateChanged;

    /// <summary>Lets the user pick a region or window, then records it.</summary>
    public static async Task StartAsync()
    {
        if (IsRecording || _starting) return;
        _starting = true;
        try
        {
            var r = await RegionSelector.SelectAsync(SelectionPurpose.Video);
            if (r == null) return;
            _how = null;
            await RecordSelectionAsync(r, r.RecordMicrophone, r.RecordSystemAudio);
        }
        catch (Exception ex)
        {
            Log.Error("Starting a recording", ex);
            Ui.Error(null, "Couldn't start recording", ex.Message);
        }
        finally { _starting = false; }
    }

    private static CapturePreset? _how;

    /// <summary>Records an area that was already picked (all-in-one capture or a preset).</summary>
    public static async Task StartSelectedAsync(RegionResult r, CapturePreset? how)
    {
        if (IsRecording || _starting) return;
        _starting = true;
        try
        {
            _how = how;
            bool preset = how is { IsVideo: true };
            await RecordSelectionAsync(r with { Bounds = r.Bounds.EvenSize() }, preset ? how!.Microphone || r.RecordMicrophone : r.RecordMicrophone, preset ? how!.SystemAudio : r.RecordSystemAudio);
        }
        catch (Exception ex)
        {
            Log.Error("Starting a recording", ex);
            Ui.Error(null, "Couldn't start recording", ex.Message);
        }
        finally { _starting = false; }
    }

    private static async Task RecordSelectionAsync(RegionResult r, bool mic, bool system)
    {
        var follow = IntPtr.Zero;
        if (r.Window != IntPtr.Zero && Native.IsWindow(r.Window))
        {
            // Follow the window only if the selection is still the window itself (not a resized area).
            var wb = Native.GetVisibleBounds(r.Window).ToRectI();
            if (Math.Abs(wb.X - r.Bounds.X) <= 2 && Math.Abs(wb.Y - r.Bounds.Y) <= 2 &&
                Math.Abs(wb.Width - r.Bounds.Width) <= 2 && Math.Abs(wb.Height - r.Bounds.Height) <= 2)
                follow = r.Window;
        }
        await StartWithAsync(new RecordTarget(r.Bounds, follow, mic, system));
    }

    /// <summary>Records the whole monitor under the pointer, with the audio choices from Settings.</summary>
    public static async Task StartFullScreenAsync(CapturePreset? how = null)
    {
        if (IsRecording || _starting) return;
        _starting = true;
        try
        {
            _how = how;
            var s = AppServices.Settings.Recording;
            var mon = Screens.AtCursor();
            await StartWithAsync(new RecordTarget(mon.Bounds.EvenSize(), IntPtr.Zero, how?.Microphone ?? s.RecordMicrophone, how?.SystemAudio ?? s.RecordSystemAudio));
        }
        catch (Exception ex)
        {
            Log.Error("Starting a full-screen recording", ex);
            Ui.Error(null, "Couldn't start recording", ex.Message);
        }
        finally { _starting = false; }
    }

    private static async Task StartWithAsync(RecordTarget target)
    {
        var settings = AppServices.Settings.Recording;
        if (target.Bounds.Width < 16 || target.Bounds.Height < 16)
        {
            Ui.Error(null, "Area too small", "Pick an area at least 16 × 16 pixels to record.");
            return;
        }

        if (!await CountdownWindow.RunAsync(settings.CountdownSeconds, "Recording starts in")) return;

        DescribeSource(target);
        var path = AppServices.NewCapturePath(".mp4", _sourceApp, _sourceTitle);
        var rec = new ScreenRecorder(target, settings, path);
        try
        {
            // Opening devices and the encoder takes a moment; keep it off the UI thread.
            await Task.Run(rec.Start);
        }
        catch
        {
            rec.Dispose();
            TryDelete(path);
            throw;
        }

        _recorder = rec;
        rec.Failed += ex => Application.Current.Dispatcher.BeginInvoke(() => OnFailed(rec, ex));

        bool wholeMonitor = Screens.All().Any(m => m.Bounds.Contains(target.Bounds.X, target.Bounds.Y) && m.Bounds.Width - target.Bounds.Width <= 1 && m.Bounds.Height - target.Bounds.Height <= 1);
        if (settings.ShowRecordingBorder && !wholeMonitor)
        {
            _border = new RecordingBorder();
            _border.Show(rec.CurrentArea);
            if (target.FollowWindow != IntPtr.Zero)
            {
                _followTimer = new DispatcherTimer(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(50) };
                _followTimer.Tick += (_, _) => _border?.MoveTo(rec.CurrentArea);
                _followTimer.Start();
            }
        }

        _pointer = new PointerEffects(settings);
        _pointer.Start();

        _bar = new RecordingControlBar(rec, rec.CurrentArea);
        _bar.PauseClicked += TogglePause;
        _bar.StopClicked += () => _ = StopAsync();
        _bar.DiscardClicked += () => _ = DiscardAsync();
        _bar.Show();

        if (rec.AudioProblems.Count > 0)
            Notifier.Error("Recording without " + string.Join(" and ", rec.AudioProblems),
                "SnatchIt couldn't open the " + string.Join(" or ", rec.AudioProblems) + ". Check the device under Settings > Video.");

        var w = rec.Writer;
        Log.Info($"Recording {rec.Size.Width}x{rec.Size.Height} @ {settings.FrameRate} fps, {w?.Codec} {(w?.Hardware == true ? "hardware" : "software")}, {w?.Bitrate / 1000} kbps → {path}");
        StateChanged?.Invoke();
    }

    private static void DescribeSource(RecordTarget t)
    {
        var hwnd = t.FollowWindow;
        if (hwnd == IntPtr.Zero)
        {
            var c = new Native.POINT(t.Bounds.X + t.Bounds.Width / 2, t.Bounds.Y + t.Bounds.Height / 2);
            hwnd = Native.GetAncestor(Native.WindowFromPoint(c), Native.GA_ROOT);
        }
        Native.GetWindowThreadProcessId(hwnd, out uint pid);
        var info = hwnd != IntPtr.Zero && pid != (uint)Environment.ProcessId ? WindowList.Describe(hwnd) : null;
        _sourceApp = info?.ProcessName is { } p ? StepTextGenerator.FriendlyApp(p) : null;
        _sourceTitle = info?.Title;
    }

    public static void TogglePause()
    {
        var rec = _recorder;
        if (rec == null || _stopping) return;
        if (rec.IsPaused) rec.Resume(); else rec.Pause();
        _pointer?.SetHidden(rec.IsPaused);
        _bar?.Refresh();
        StateChanged?.Invoke();
    }

    /// <summary>Stops, saves to the library and opens the result.</summary>
    public static async Task StopAsync()
    {
        var rec = _recorder;
        if (rec == null || _stopping) return;
        _stopping = true;
        try
        {
            var elapsed = rec.Elapsed;
            TearDownUi();
            try { await Task.Run(rec.Stop); }
            catch (Exception ex)
            {
                Log.Error("Finishing the recording", ex);
                Ui.Error(null, "The recording couldn't be finished", ex.Message);
                return;
            }
            finally { rec.Dispose(); _recorder = null; StateChanged?.Invoke(); }

            if (!File.Exists(rec.OutputPath) || new FileInfo(rec.OutputPath).Length == 0 || rec.FramesWritten == 0)
            {
                TryDelete(rec.OutputPath);
                Notifier.Error("Nothing was recorded", "The recording ended before any frames were captured.");
                return;
            }
            var item = await SaveToLibraryAsync(rec, elapsed);
            var s = AppServices.Settings;
            if (s.Capture.CopyToClipboard) ClipboardHelper.SetFiles(new[] { rec.OutputPath });
            if (_how?.OpenEditor ?? s.Capture.AfterCapture == AfterCaptureAction.OpenEditor) VideoController.OpenEditor(rec.OutputPath, item);
            else Notifier.Info("Recording saved", Path.GetFileName(rec.OutputPath) + " (" + Core.Media.RecordingMath.FormatElapsed(elapsed) + ")");
        }
        finally { _stopping = false; }
    }

    /// <summary>Stops and deletes the recording after asking.</summary>
    public static async Task DiscardAsync()
    {
        var rec = _recorder;
        if (rec == null || _stopping) return;
        bool wasPaused = rec.IsPaused;
        if (!wasPaused) TogglePause();
        if (Ui.Ask(_bar, "Discard this recording?", "The video will be deleted.", MessageBoxButton.YesNo, "Discard", "Keep recording") != MessageBoxResult.Yes)
        {
            if (!wasPaused) TogglePause();
            return;
        }
        _stopping = true;
        try
        {
            TearDownUi();
            try { await Task.Run(rec.Stop); } catch (Exception ex) { Log.Error("Stopping a discarded recording", ex); }
            rec.Dispose();
            _recorder = null;
            TryDelete(rec.OutputPath);
            StateChanged?.Invoke();
        }
        finally { _stopping = false; }
    }

    private static void OnFailed(ScreenRecorder rec, Exception ex)
    {
        if (rec != _recorder) return;
        Log.Error("Recording failed", ex);
        var settings = AppServices.Settings.Recording;
        if (rec.Writer?.Hardware == true && rec.FramesWritten < settings.FrameRate && settings.Encoder != EncoderPreference.Software)
        {
            // The graphics card said yes and then refused the first frames. Don't let that happen twice.
            settings.Encoder = EncoderPreference.Software;
            AppServices.SaveSettings(raiseChanged: false);
            Notifier.Error("Please start that recording again", "Your graphics card couldn't record. SnatchIt will use the processor from now on.");
            _ = StopAsync();
            return;
        }
        Notifier.Error("Recording stopped", "Something went wrong while recording: " + ex.Message + " What was recorded so far is being saved.");
        _ = StopAsync();
    }

    private static async Task<CaptureItem> SaveToLibraryAsync(ScreenRecorder rec, TimeSpan elapsed)
    {
        var item = new CaptureItem
        {
            Kind = CaptureKind.Video,
            FilePath = rec.OutputPath,
            Title = Path.GetFileNameWithoutExtension(rec.OutputPath),
            Width = rec.Size.Width,
            Height = rec.Size.Height,
            DurationMs = (long)elapsed.TotalMilliseconds,
            FileSize = new FileInfo(rec.OutputPath).Length,
            SourceApp = _sourceApp,
            SourceTitle = _sourceTitle,
            CreatedUtc = DateTime.UtcNow,
            ModifiedUtc = DateTime.UtcNow,
        };
        item.Id = AppServices.Library.Add(item);
        try
        {
            await LibraryMaintenance.FillDetailsAsync(item);
            AppServices.Library.Update(item);
        }
        catch (Exception ex) { Log.Error("Reading the new recording's details", ex); }
        return item;
    }

    private static void TearDownUi()
    {
        _followTimer?.Stop();
        _followTimer = null;
        _bar?.Close();
        _bar = null;
        _border?.Dispose();
        _border = null;
        _pointer?.Dispose();
        _pointer = null;
    }

    private static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); } catch (IOException ex) { Log.Error("Deleting " + path, ex); }
        catch (UnauthorizedAccessException ex) { Log.Error("Deleting " + path, ex); }
    }
}
