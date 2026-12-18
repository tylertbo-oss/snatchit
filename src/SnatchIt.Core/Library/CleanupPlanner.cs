using SnatchIt.Core.Settings;

namespace SnatchIt.Core.Library;

public sealed record CleanupPlan(IReadOnlyList<CaptureItem> ToDelete, long BytesFreed, long BytesRemaining, string Summary);

/// <summary>
/// Decides which captures an automatic cleanup removes. Protected items (favorites, tagged, in a collection)
/// are never touched. Age rule first, then oldest-first until the library fits the size cap.
/// </summary>
public static class CleanupPlanner
{
    public static CleanupPlan Plan(IReadOnlyList<CaptureItem> items, CleanupSettings policy, DateTime nowUtc, ISet<long>? inCollections = null)
    {
        inCollections ??= new HashSet<long>();
        bool Protected(CaptureItem i) =>
            (policy.KeepFavorites && i.Favorite) ||
            (policy.KeepTagged && i.Tags.Count > 0) ||
            (policy.KeepInCollections && inCollections.Contains(i.Id));

        long total = items.Sum(i => i.FileSize);
        if (!policy.Enabled) return new CleanupPlan(Array.Empty<CaptureItem>(), 0, total, "Automatic cleanup is off.");

        var delete = new List<CaptureItem>();
        var deleteIds = new HashSet<long>();
        if (policy.MaxAgeDays > 0)
        {
            var cutoff = nowUtc.AddDays(-policy.MaxAgeDays);
            foreach (var i in items.Where(i => i.CreatedUtc < cutoff && !Protected(i)))
            { delete.Add(i); deleteIds.Add(i.Id); }
        }

        long remaining = total - delete.Sum(i => i.FileSize);
        long cap = policy.MaxLibrarySizeGb > 0 ? (long)(policy.MaxLibrarySizeGb * 1024 * 1024 * 1024) : long.MaxValue;
        if (remaining > cap)
        {
            foreach (var i in items.Where(i => !deleteIds.Contains(i.Id) && !Protected(i)).OrderBy(i => i.CreatedUtc))
            {
                if (remaining <= cap) break;
                delete.Add(i); deleteIds.Add(i.Id);
                remaining -= i.FileSize;
            }
        }

        long freed = total - remaining;
        string summary = delete.Count == 0
            ? "Nothing to clean up."
            : $"{delete.Count} capture{(delete.Count == 1 ? "" : "s")} ({FormatBytes(freed)}) will be removed.";
        return new CleanupPlan(delete, freed, remaining, summary);
    }

    public static string FormatBytes(long bytes)
    {
        string[] units = { "B", "KB", "MB", "GB", "TB" };
        double v = bytes; int u = 0;
        while (v >= 1024 && u < units.Length - 1) { v /= 1024; u++; }
        return u == 0 ? $"{bytes} B" : $"{v:0.#} {units[u]}";
    }
}

/// <summary>Keeps the database in step with the storage folder (files added or deleted outside SnatchIt).</summary>
public static class LibraryReconciler
{
    public static readonly string[] ImageExtensions = { ".png", ".jpg", ".jpeg", ".bmp" };
    public static readonly string[] VideoExtensions = { ".mp4", ".webm", ".mkv" };
    public const string InstructionExtension = ".sdsteps";

    public sealed record Result(int Added, int Removed, List<CaptureItem> NewItems);

    /// <summary>
    /// Removes rows whose files are gone and returns items for new files (the caller fills in thumbnails/size and adds them).
    /// </summary>
    public static Result Reconcile(CaptureLibrary library, string storageDirectory)
    {
        int removed = 0;
        var known = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in library.All())
        {
            if (!File.Exists(item.FilePath)) { library.Delete(item.Id); removed++; continue; }
            known.Add(Path.GetFullPath(item.FilePath));
            if (item.ProjectPath != null) known.Add(Path.GetFullPath(item.ProjectPath));
        }

        var added = new List<CaptureItem>();
        if (Directory.Exists(storageDirectory))
        {
            foreach (var f in Directory.EnumerateFiles(storageDirectory, "*", SearchOption.AllDirectories))
            {
                var rel = Path.GetRelativePath(storageDirectory, f);
                if (rel.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar).SkipLast(1).Any(seg => seg.StartsWith('.'))) continue;
                if (f.Contains("_images" + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) continue;
                var full = Path.GetFullPath(f);
                if (known.Contains(full)) continue;
                var kind = KindFromExtension(Path.GetExtension(f));
                if (kind == null) continue;
                var info = new FileInfo(f);
                int w = 0, h = 0;
                if (kind == CaptureKind.Image && f.EndsWith(".png", StringComparison.OrdinalIgnoreCase))
                {
                    try
                    {
                        var head = new byte[32];
                        using (var fs = File.OpenRead(f)) fs.ReadExactly(head, 0, Math.Min(32, (int)fs.Length));
                        if (Imaging.PngCodec.IsPng(head)) (w, h) = Imaging.PngCodec.ReadSize(head);
                    }
                    catch (IOException) { }
                }
                added.Add(new CaptureItem
                {
                    Width = w,
                    Height = h,
                    Kind = kind.Value,
                    FilePath = full,
                    Title = Path.GetFileNameWithoutExtension(f),
                    CreatedUtc = info.CreationTimeUtc < info.LastWriteTimeUtc ? info.CreationTimeUtc : info.LastWriteTimeUtc,
                    ModifiedUtc = info.LastWriteTimeUtc,
                    FileSize = info.Length,
                });
            }
        }
        // Callers add NewItems to the library after making thumbnails (and running OCR) for them.
        return new Result(added.Count, removed, added);
    }

    public static CaptureKind? KindFromExtension(string ext)
    {
        ext = ext.ToLowerInvariant();
        if (ImageExtensions.Contains(ext)) return CaptureKind.Image;
        if (VideoExtensions.Contains(ext)) return CaptureKind.Video;
        if (ext == ".gif") return CaptureKind.Gif;
        if (ext == InstructionExtension) return CaptureKind.Instruction;
        return null;
    }
}
