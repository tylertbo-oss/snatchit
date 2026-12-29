using SnatchIt.App.Capture;
using SnatchIt.App.Interop;
using SnatchIt.App.Shell;
using SnatchIt.Core.Docs;
using SnatchIt.Core.Imaging;
using SnatchIt.Core.Library;
using SnatchIt.Core.Media;

namespace SnatchIt.App.Library;

/// <summary>Keeps the library in step with the storage folder and applies the cleanup policy.</summary>
public static class LibraryMaintenance
{
    private static readonly SemaphoreSlim Gate = new(1, 1);

    /// <summary>Adds files that appeared in the storage folder (copied in, or made by an older install) and drops rows whose files are gone.</summary>
    public static async Task<LibraryReconciler.Result> ReconcileAsync()
    {
        await Gate.WaitAsync();
        try
        {
            var result = await Task.Run(() => LibraryReconciler.Reconcile(AppServices.Library, AppServices.Settings.StorageDirectory));
            foreach (var item in result.NewItems)
            {
                try
                {
                    await FillDetailsAsync(item);
                    if (!AppServices.Library.TryInsert(item)) continue; // added by SnatchIt while we were scanning
                    if (item.Kind == CaptureKind.Image && AppServices.Settings.Capture.AutoOcr)
                    {
                        var pixels = await StaWorker.RunAsync(() => Bitmaps.LoadFile(item.FilePath).ToPixelBuffer());
                        CaptureService.QueueOcr(item.Id, pixels);
                    }
                }
                catch (Exception ex) { Log.Error("Indexing " + item.FilePath, ex); }
            }
            if (result.Added + result.Removed > 0) Log.Info($"Library reconcile: {result.Added} added, {result.Removed} removed");
            return result;
        }
        finally { Gate.Release(); }
    }

    /// <summary>Fills size, duration and a thumbnail for a file that SnatchIt didn't create itself.</summary>
    public static async Task FillDetailsAsync(CaptureItem item)
    {
        var thumb = AppServices.ThumbnailPathFor(item.FilePath);
        switch (item.Kind)
        {
            case CaptureKind.Image:
                await StaWorker.RunAsync(() =>
                {
                    var bmp = Bitmaps.LoadFile(item.FilePath);
                    item.Width = bmp.PixelWidth;
                    item.Height = bmp.PixelHeight;
                    Bitmaps.SaveThumbnail(bmp, thumb);
                });
                item.ThumbnailPath = thumb;
                break;
            case CaptureKind.Video:
            case CaptureKind.Gif:
                if (AppServices.Ffmpeg is { } ff)
                {
                    var info = await ff.ProbeAsync(item.FilePath);
                    item.Width = info.Width;
                    item.Height = info.Height;
                    item.DurationMs = (long)info.Duration.TotalMilliseconds;
                    await ff.RunAsync(FfmpegCommands.Thumbnail(item.FilePath, thumb, TimeSpan.FromSeconds(Math.Min(1, info.Duration.TotalSeconds / 3)), 360));
                    if (File.Exists(thumb)) item.ThumbnailPath = thumb;
                }
                else if (item.Kind == CaptureKind.Gif)
                {
                    await StaWorker.RunAsync(() => { var bmp = Bitmaps.LoadFile(item.FilePath); item.Width = bmp.PixelWidth; item.Height = bmp.PixelHeight; Bitmaps.SaveThumbnail(bmp, thumb); });
                    item.ThumbnailPath = thumb;
                }
                break;
            case CaptureKind.Instruction:
                try
                {
                    var doc = InstructionFile.Load(item.FilePath);
                    item.Title = doc.Title;
                    item.ProjectPath = item.FilePath;
                    var first = doc.Steps.FirstOrDefault(s => s.ExportImage != null)?.ExportImage;
                    if (first != null)
                    {
                        await StaWorker.RunAsync(() => Bitmaps.SaveThumbnail(Bitmaps.LoadPng(first), thumb));
                        item.ThumbnailPath = thumb;
                    }
                }
                catch (Exception ex) { Log.Error("Reading instructions " + item.FilePath, ex); }
                break;
        }
    }

    /// <summary>Works out (and optionally applies) the cleanup policy from Settings.</summary>
    public static async Task<CleanupPlan?> RunCleanupAsync(bool dryRun)
    {
        var policy = AppServices.Settings.Cleanup;
        if (!dryRun && !policy.Enabled) return null;
        var plan = await Task.Run(() => CleanupPlanner.Plan(AppServices.Library.All(), policy, DateTime.UtcNow, AppServices.Library.CaptureIdsInAnyCollection()));
        if (dryRun || plan.ToDelete.Count == 0) return plan;
        Delete(plan.ToDelete, policy.UseRecycleBin);
        Log.Info("Automatic cleanup: " + plan.Summary);
        Notifier.Info("Library cleaned up", plan.Summary);
        return plan;
    }

    /// <summary>Deletes captures: files (to the Recycle Bin when asked), editable projects, thumbnails and library rows.</summary>
    public static void Delete(IEnumerable<CaptureItem> items, bool recycle)
    {
        var list = items.ToList();
        var files = list.Select(i => i.FilePath)
            .Concat(list.Where(i => i.ProjectPath != null && i.ProjectPath != i.FilePath).Select(i => i.ProjectPath!))
            .Concat(list.Select(i => AppServices.OriginalPathFor(i.FilePath)))
            .Where(File.Exists).ToList();
        if (recycle) Native.RecycleFiles(files);
        else foreach (var f in files) { try { File.Delete(f); } catch (Exception ex) { Log.Error("Delete " + f, ex); } }
        foreach (var i in list)
        {
            if (i.ThumbnailPath != null) { try { File.Delete(i.ThumbnailPath); } catch (Exception ex) { Log.Error("Remove cached thumbnail", ex); } }
            if (!File.Exists(i.FilePath)) AppServices.Library.Delete(i.Id);
        }
    }
}
