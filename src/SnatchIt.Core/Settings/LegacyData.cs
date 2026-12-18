namespace SnatchIt.Core.Settings;

/// <summary>
/// SnatchIt was called SnapDesk before version 2. On first start this copies the old settings, library index,
/// templates and styles across. Nothing is moved or deleted: captures stay where they are and stay in the library.
/// </summary>
public static class LegacyData
{
    public const string OldName = "SnapDesk";
    public const string OldProjectExtension = ".snapdesk";
    public const string OldFileNamePattern = "SnapDesk {date:yyyy-MM-dd HH.mm.ss}";

    /// <summary>Returns true when data was copied. Does nothing if SnatchIt already has its own data.</summary>
    public static bool Import(string oldDataDirectory, string newDataDirectory)
    {
        if (!Directory.Exists(oldDataDirectory)) return false;
        if (File.Exists(Path.Combine(newDataDirectory, "settings.json")) || File.Exists(Path.Combine(newDataDirectory, "library.db"))) return false;

        // Copy to a side folder first so an interrupted copy is never mistaken for a finished one.
        var staging = newDataDirectory.TrimEnd(Path.DirectorySeparatorChar) + ".importing";
        if (Directory.Exists(staging)) Directory.Delete(staging, true);
        CopyTree(oldDataDirectory, staging);
        Directory.CreateDirectory(newDataDirectory);
        CopyTree(staging, newDataDirectory);
        Directory.Delete(staging, true);
        return true;
    }

    private static void CopyTree(string from, string to)
    {
        Directory.CreateDirectory(to);
        foreach (var d in Directory.EnumerateDirectories(from, "*", SearchOption.AllDirectories))
            Directory.CreateDirectory(Path.Combine(to, Path.GetRelativePath(from, d)));
        foreach (var f in Directory.EnumerateFiles(from, "*", SearchOption.AllDirectories))
        {
            // SQLite's shared-memory index is rebuilt on open and comes and goes with connections: never copy it.
            if (f.EndsWith("-shm", StringComparison.OrdinalIgnoreCase)) continue;
            try { File.Copy(f, Path.Combine(to, Path.GetRelativePath(from, f)), overwrite: true); }
            catch (FileNotFoundException) { } // removed between listing and copying (a temporary file): nothing to keep
        }
    }
}
