using System.Windows;
using SnatchIt.App.Interop;
using SnatchIt.App.Shell;
using SnatchIt.Core.Docs;
using SnatchIt.Core.Geometry;
using SnatchIt.Core.Imaging;
using SnatchIt.Core.Library;
using SnatchIt.Core.Settings;

namespace SnatchIt.App.Capture;

/// <summary>Where a capture came from, for file names, the library and the editor title.</summary>
public sealed record CaptureContext(string Mode, string? SourceApp, string? SourceTitle, RectI? ScreenBounds = null);

/// <summary>
/// Runs every kind of still capture and the "after capture" steps: clipboard, saving into the
/// library (with thumbnail and background OCR), then the editor or a small confirmation toast.
/// </summary>
public sealed class CaptureService
{
    private bool _busy;
    private RectI? _lastRegion;

    /// <summary>Raised when a capture starts/finishes so the toolbar can hide itself.</summary>
    public event Action<bool>? BusyChanged;

    public bool IsBusy => _busy;

    /// <summary>Set by the controller: hides our own windows first and waits until they are off the screen.</summary>
    public Func<Task>? BeforeCapture { get; set; }

    private async Task Run(Func<Task> work, int delaySeconds = 0)
    {
        if (_busy) return;
        _busy = true;
        BusyChanged?.Invoke(true);
        try
        {
            if (BeforeCapture != null) await BeforeCapture();
            if (!await CountdownWindow.RunAsync(delaySeconds, "Capture in")) return;
            await work();
        }
        catch (Exception ex)
        {
            Log.Error("Capture failed", ex);
            Notifier.Error("Capture failed", ex.Message);
        }
        finally
        {
            _busy = false;
            BusyChanged?.Invoke(false);
        }
    }

    public Task PickColorAsync() => Run(ScreenColorPicker.PickAsync);

    public Task CaptureRegionAsync() => Run(async () =>
    {
        await FinishImageAsync(await RegionSelector.SelectAsync(SelectionPurpose.Image), null);
    });

    private async Task FinishImageAsync(RegionResult? r, CapturePreset? how)
    {
        if (r == null) return;
        _lastRegion = r.Bounds;
        var img = r.Crop();
        if (r.Window != IntPtr.Zero && AppServices.Settings.Capture.CaptureWindowShadow) img = ImageOps.AddShadow(img);
        await HandleAsync(img, ContextFor(r.Bounds, r.Window, "Region"), how);
    }

    /// <summary>Runs whatever a preset (or the capture window) describes. <paramref name="how"/> null means all-in-one with your normal settings.</summary>
    public async Task RunPresetAsync(CapturePreset? how)
    {
        RegionResult? record = null;
        var mode = how?.Mode ?? CaptureMode.AllInOne;
        bool cursor = how?.IncludeCursor ?? AppServices.Settings.Capture.IncludeCursor;
        await Run(async () =>
        {
            switch (mode)
            {
                case CaptureMode.Area:
                    await FinishImageAsync(await RegionSelector.SelectAsync(SelectionPurpose.Image, cursor), how);
                    break;
                case CaptureMode.FullScreen:
                    var vb = Screens.VirtualBounds();
                    _lastRegion = vb;
                    await HandleAsync(ScreenGrabber.Grab(vb, cursor), new CaptureContext("Full screen", null, "All displays", vb), how);
                    break;
                case CaptureMode.Scrolling:
                    if (await RegionSelector.SelectAsync(SelectionPurpose.Scrolling) is { } sc) await FinishScrollingAsync(sc, how);
                    break;
                case CaptureMode.Text:
                    if (await RegionSelector.SelectAsync(SelectionPurpose.Ocr) is { } tx) await FinishTextAsync(tx);
                    break;
                case CaptureMode.VideoArea:
                    record = await RegionSelector.SelectAsync(SelectionPurpose.Video);
                    Captured = record != null;
                    break;
                case CaptureMode.VideoFullScreen:
                    Captured = true;
                    break;
                default:
                    var r = await RegionSelector.SelectAsync(SelectionPurpose.AllInOne, cursor);
                    if (r == null) break;
                    switch (r.Action)
                    {
                        case SelectionAction.Record: record = r; Captured = true; break;
                        case SelectionAction.Scroll: await FinishScrollingAsync(r, how); break;
                        case SelectionAction.Ocr: await FinishTextAsync(r); break;
                        default: await FinishImageAsync(r, how); break;
                    }
                    break;
            }
        }, how is { IsVideo: false } ? how.DelaySeconds : 0);
        // Recording runs on its own after the selection, so other captures still work while it does.
        if (mode == CaptureMode.VideoFullScreen) await Recording.RecordingController.StartFullScreenAsync(how);
        else if (record != null) await Recording.RecordingController.StartSelectedAsync(record, how);
    }

    /// <summary>Captures the active window with Windows Graphics Capture (content even if covered).</summary>
    public Task CaptureActiveWindowAsync() => Run(async () =>
    {
        var hwnd = Native.GetAncestor(Native.GetForegroundWindow(), Native.GA_ROOT);
        if (hwnd == IntPtr.Zero || IsOwnWindow(hwnd) || Native.GetClassNameOf(hwnd) is "Progman" or "WorkerW" or "Shell_TrayWnd")
        {
            // Nothing sensible is active (desktop, taskbar, or SnatchIt itself): let the user pick.
            var pick = await RegionSelector.SelectAsync(SelectionPurpose.Image);
            if (pick == null) return;
            _lastRegion = pick.Bounds;
            await HandleAsync(pick.Crop(), ContextFor(pick.Bounds, pick.Window, "Window"));
            return;
        }
        var img = await GrabWindowAsync(hwnd);
        if (img == null) { Notifier.Error("Couldn't capture that window", "Windows didn't return an image for it. Try a region capture instead."); return; }
        var info = WindowList.Describe(hwnd);
        await HandleAsync(img, new CaptureContext("Window", info?.ProcessName is { } p ? StepTextGenerator.FriendlyApp(p) : null, info?.Title, info?.Bounds));
    });

    public static async Task<PixelBuffer?> GrabWindowAsync(IntPtr hwnd)
    {
        var s = AppServices.Settings.Capture;
        PixelBuffer? img = null;
        if (Native.IsIconic(hwnd)) { Native.ShowWindow(hwnd, Native.SW_RESTORE); await Task.Delay(250); }
        try { img = await WindowGrabber.CaptureAsync(hwnd, s.IncludeCursor, TimeSpan.FromSeconds(2)); }
        catch (Exception ex) { Log.Error("WGC window capture failed, falling back", ex); }
        img ??= WindowGrabber.PrintWindowCapture(hwnd);
        if (img == null) return null;
        img = ImageOps.TrimTransparent(img);
        if (s.CaptureWindowShadow) img = ImageOps.AddShadow(img);
        return img;
    }

    public Task CaptureFullscreenAsync() => Run(async () =>
    {
        var vb = Screens.VirtualBounds();
        _lastRegion = vb;
        var img = ScreenGrabber.Grab(vb, AppServices.Settings.Capture.IncludeCursor);
        await HandleAsync(img, new CaptureContext("Full screen", null, "All displays", vb));
    });

    public Task CaptureActiveMonitorAsync() => Run(async () =>
    {
        var mon = Screens.AtCursor();
        _lastRegion = mon.Bounds;
        var img = ScreenGrabber.Grab(mon.Bounds, AppServices.Settings.Capture.IncludeCursor);
        await HandleAsync(img, new CaptureContext("Display", null, mon.DeviceName.TrimStart('\\', '.'), mon.Bounds));
    });

    /// <summary>Counts down (so menus and hover states can be opened), then freezes the screen for selection.</summary>
    public Task CaptureDelayedAsync() => Run(async () =>
    {
        int seconds = AppServices.Settings.Capture.DelaySeconds;
        if (!await CountdownWindow.RunAsync(seconds, "Capture in")) return;
        var r = await RegionSelector.SelectAsync(SelectionPurpose.Image);
        if (r == null) return;
        _lastRegion = r.Bounds;
        await HandleAsync(r.Crop(), ContextFor(r.Bounds, r.Window, "Delayed"));
    });

    public Task RepeatLastAsync() => _lastRegion is { } last
        ? Run(async () =>
        {
            var area = last.Intersect(Screens.VirtualBounds());
            if (area.IsEmpty) return;
            var img = ScreenGrabber.Grab(area, AppServices.Settings.Capture.IncludeCursor);
            await HandleAsync(img, ContextFor(area, IntPtr.Zero, "Region"));
        })
        : CaptureRegionAsync();

    public Task CaptureScrollingAsync() => Run(async () =>
    {
        if (await RegionSelector.SelectAsync(SelectionPurpose.Scrolling) is { } r) await FinishScrollingAsync(r, null);
    });

    private async Task FinishScrollingAsync(RegionResult r, CapturePreset? how)
    {
        var img = await ScrollingCapture.RunAsync(r.Bounds, AppServices.Settings.Capture);
        if (img == null) return;
        await HandleAsync(img, ContextFor(r.Bounds, r.Window, "Scrolling"), how);
    }

    /// <summary>Select an area, read its text and put the text on the clipboard.</summary>
    public Task OcrRegionAsync() => Run(async () =>
    {
        if (await RegionSelector.SelectAsync(SelectionPurpose.Ocr) is { } r) await FinishTextAsync(r);
    });

    private async Task FinishTextAsync(RegionResult r)
    {
        if (!OcrService.IsAvailable) { Notifier.Error("Text recognition isn't available", "Add a language with OCR support in Windows Settings > Time & language > Language & region."); return; }
        var result = await OcrService.RecognizeAsync(r.Crop());
        var text = result.Text;
        if (string.IsNullOrWhiteSpace(text)) { Notifier.Info("No text found", "SnatchIt couldn't find any text in that area."); return; }
        ClipboardHelper.SetText(text);
        Captured = true;
        var preview = text.Length > 120 ? text[..120] + "…" : text;
        Notifier.Info($"Copied {result.Lines.Count} line{(result.Lines.Count == 1 ? "" : "s")} of text", preview.Replace(Environment.NewLine, " "));
    }

    private static bool IsOwnWindow(IntPtr hwnd)
    {
        Native.GetWindowThreadProcessId(hwnd, out uint pid);
        return pid == (uint)Environment.ProcessId;
    }

    private static CaptureContext ContextFor(RectI bounds, IntPtr window, string mode)
    {
        IntPtr hwnd = window;
        if (hwnd == IntPtr.Zero)
        {
            var centre = new Native.POINT(bounds.X + bounds.Width / 2, bounds.Y + bounds.Height / 2);
            hwnd = Native.GetAncestor(Native.WindowFromPoint(centre), Native.GA_ROOT);
        }
        var info = hwnd != IntPtr.Zero && !IsOwnWindow(hwnd) ? WindowList.Describe(hwnd) : null;
        return new CaptureContext(mode, info?.ProcessName is { } p ? StepTextGenerator.FriendlyApp(p) : null, info?.Title, bounds);
    }

    /// <summary>The shared "after capture" pipeline.</summary>
    public async Task HandleAsync(PixelBuffer img, CaptureContext ctx, CapturePreset? how = null)
    {
        var s = AppServices.Settings;
        bool copy = how?.CopyToClipboard ?? (s.Capture.CopyToClipboard || s.Capture.AfterCapture == AfterCaptureAction.CopyOnly);
        bool edit = how?.OpenEditor ?? s.Capture.AfterCapture == AfterCaptureAction.OpenEditor;
        if (s.Capture.PlaySound) ShutterSound.Play();
        var bitmap = img.ToBitmapSource();
        if (copy)
            ClipboardHelper.SetImage(bitmap, img);

        CaptureItem? item = null;
        if (s.Capture.AutoSave)
            item = await StaWorker.RunAsync(() => SaveNewImage(img, bitmap, ctx));

        Captured = true;
        if (edit) Editor.EditorWindow.Open(new Editor.EditorRequest(img, item, null, ctx));
        else CaptureToast.Show(bitmap, item, img, ctx, item != null && copy ? "Saved and copied" : copy ? "Copied to the clipboard" : item != null ? "Saved to your library" : "Captured");
    }

    /// <summary>Whether the capture that just ran produced something (false when it was cancelled).</summary>
    public bool Captured { get; private set; }
    public void ResetOutcome() => Captured = false;

    /// <summary>Saves an image capture into the storage folder and the library. Run it on the UI thread or StaWorker.</summary>
    public static CaptureItem SaveNewImage(PixelBuffer img, System.Windows.Media.Imaging.BitmapSource bitmap, CaptureContext ctx)
    {
        var s = AppServices.Settings;
        var path = AppServices.NewCapturePath(Bitmaps.Extension(s.ImageFormat), ctx.SourceApp, ctx.SourceTitle);
        if (s.ImageFormat == ImageFileFormat.Png) File.WriteAllBytes(path, PngCodec.Encode(img, System.IO.Compression.CompressionLevel.Fastest));
        else Bitmaps.Save(bitmap, path, s.ImageFormat, s.JpegQuality);
        var thumb = AppServices.ThumbnailPathFor(path);
        Bitmaps.SaveThumbnail(bitmap, thumb);
        var item = new CaptureItem
        {
            Kind = CaptureKind.Image,
            FilePath = path,
            ThumbnailPath = thumb,
            Title = Path.GetFileNameWithoutExtension(path),
            Width = img.Width,
            Height = img.Height,
            FileSize = new FileInfo(path).Length,
            SourceApp = ctx.SourceApp,
            SourceTitle = ctx.SourceTitle,
            CreatedUtc = DateTime.UtcNow,
            ModifiedUtc = DateTime.UtcNow,
        };
        item.Id = AppServices.Library.Add(item);
        if (s.Capture.AutoOcr) QueueOcr(item.Id, img);
        return item;
    }

    /// <summary>Reads the text in a saved capture in the background so library search can find it.</summary>
    public static void QueueOcr(long id, PixelBuffer img)
    {
        _ = Task.Run(async () =>
        {
            try
            {
                var o = await OcrService.RecognizeAsync(img);
                AppServices.Library.SetOcrText(id, OcrService.ToSearchText(o));
            }
            catch (Exception ex) { Log.Error("Background OCR failed", ex); }
        });
    }
}
