using System.Diagnostics;
using SnatchIt.Core.Docs;
using SnatchIt.Core.Library;
using SnatchIt.Core.Media;
using SnatchIt.Core.Settings;

namespace SnatchIt.App.Shell;

/// <summary>
/// The app's shared services. Created once at startup on the UI thread.
/// Everything is local: settings and the database live under %AppData%\SnatchIt,
/// thumbnails under %LocalAppData%\SnatchIt, captures in the user's chosen folder.
/// </summary>
public static class AppServices
{
    public static string DataDirectory { get; private set; } = "";
    public static string CacheDirectory { get; private set; } = "";
    public static string ThumbnailDirectory => Path.Combine(CacheDirectory, "Thumbnails");
    public static string TempDirectory => Path.Combine(CacheDirectory, "Temp");
    public static string LogPath => Path.Combine(CacheDirectory, "snatchit.log");
    public static string AppDirectory => AppContext.BaseDirectory;

    public static SettingsStore SettingsStore { get; private set; } = null!;
    public static AppSettings Settings { get; private set; } = null!;
    /// <summary>What an administrator has set through Group Policy or Intune (see deploy/policies).</summary>
    public static AdminPolicy Policy { get; private set; } = AdminPolicy.None;
    public static CaptureLibrary Library { get; private set; } = null!;
    public static TemplateStore Templates { get; private set; } = null!;

    /// <summary>Raised on the UI thread after settings are saved.</summary>
    public static event EventHandler? SettingsChanged;

    private static FfmpegRunner? _ffmpeg;
    private static Task<EncoderSupport>? _encoders;

    private static bool _imported;
    private static Exception? _importError;

    public static void Initialize()
    {
        DataDirectory = SettingsStore.DefaultDataDirectory();
        try
        {
            if (LegacyData.Import(Path.Combine(Path.GetDirectoryName(DataDirectory)!, LegacyData.OldName), DataDirectory)) _imported = true;
        }
        catch (Exception ex) { _importError = ex; }
        CacheDirectory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SnatchIt");
        Directory.CreateDirectory(DataDirectory);
        Directory.CreateDirectory(ThumbnailDirectory);
        Directory.CreateDirectory(TempDirectory);
        if (_imported) Log.Info("Copied settings and library from SnapDesk");
        if (_importError != null) Log.Error("Copying SnapDesk data", _importError);
        CleanTemp();

        SettingsStore = new SettingsStore(Path.Combine(DataDirectory, "settings.json"));
        Settings = SettingsStore.Load();
        Policy = ReadPolicy();
        if (!Policy.IsEmpty) { Log.Info("Admin policy in effect"); Policy.ApplyTo(Settings); }
        Library = new CaptureLibrary(Path.Combine(DataDirectory, "library.db"));
        Templates = new TemplateStore(Path.Combine(DataDirectory, "Templates"));
        EnsureStorageDirectory();
    }

    public static void SaveSettings(bool raiseChanged = true)
    {
        Policy.ApplyTo(Settings);
        Settings.Normalize();
        SettingsStore.Save(Settings);
        EnsureStorageDirectory();
        _ffmpeg = null; // the FFmpeg path may have changed
        _encoders = null;
        if (raiseChanged) SettingsChanged?.Invoke(null, EventArgs.Empty);
    }

    private static AdminPolicy ReadPolicy()
    {
        static Func<string, object?> Reader(Microsoft.Win32.RegistryKey hive) => name =>
        {
            try { using var k = hive.OpenSubKey(AdminPolicy.KeyPath); return k?.GetValue(name); }
            catch { return null; }
        };
        try
        {
            var machine = Reader(Microsoft.Win32.Registry.LocalMachine);
            var p = AdminPolicy.From(machine, Reader(Microsoft.Win32.Registry.CurrentUser));
            if (IsMsiInstall() && !p.UpdatesDisabled)
            {
                // Installed from the MSI (Intune, SCCM): the administrator deploys new versions. Get update would
                // install a second, per-user copy next to the managed one.
                p = new AdminPolicy { UpdatesDisabled = true, StartWithWindows = p.StartWithWindows, StorageDirectory = p.StorageDirectory };
            }
            return p;
        }
        catch (Exception ex) { Log.Error("Reading admin policy", ex); return AdminPolicy.None; }
    }

    /// <summary>True when this copy came from SnatchIt.msi (it writes HKLM\SOFTWARE\SnatchIt InstallerType = msi)
    /// and is the copy in that install's folder.</summary>
    private static bool IsMsiInstall()
    {
        try
        {
            using var k = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SOFTWARE\SnatchIt");
            if (!string.Equals(k?.GetValue("InstallerType") as string, "msi", StringComparison.OrdinalIgnoreCase)) return false;
            var exeDir = Path.GetDirectoryName(Environment.ProcessPath) ?? "";
            var managed = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "SnatchIt");
            return string.Equals(Path.GetFullPath(exeDir).TrimEnd('\\'), Path.GetFullPath(managed).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);
        }
        catch { return false; }
    }

    public static void EnsureStorageDirectory()
    {
        try { Directory.CreateDirectory(Settings.StorageDirectory); }
        catch (Exception ex)
        {
            Log.Error("Storage folder unusable, falling back to default", ex);
            Settings.StorageDirectory = AppSettings.DefaultStorageDirectory();
            Directory.CreateDirectory(Settings.StorageDirectory);
        }
    }

    /// <summary>Captures are organized into one folder per month, e.g. Pictures\SnatchIt\2026-12.</summary>
    public static string CurrentCaptureFolder()
    {
        var dir = Path.Combine(Settings.StorageDirectory, DateTime.Now.ToString("yyyy-MM", System.Globalization.CultureInfo.InvariantCulture));
        Directory.CreateDirectory(dir);
        return dir;
    }

    /// <summary>Editable projects (.snatchit) are kept in a hidden folder beside the captures.</summary>
    public static string ProjectFolder()
    {
        var dir = Path.Combine(Settings.StorageDirectory, ".snatchit");
        if (!Directory.Exists(dir))
        {
            var di = Directory.CreateDirectory(dir);
            try { di.Attributes |= FileAttributes.Hidden; } catch (IOException) { }
        }
        return dir;
    }

    /// <summary>Where the untouched capture is kept once a crop or resize has been saved over it.</summary>
    public static string OriginalPathFor(string filePath)
    {
        var hash = Convert.ToHexString(System.Security.Cryptography.SHA1.HashData(System.Text.Encoding.UTF8.GetBytes(Path.GetFullPath(filePath).ToLowerInvariant())));
        return Path.Combine(ProjectFolder(), "original-" + hash[..20] + ".png");
    }

    public static string NewCapturePath(string extension, string? app = null, string? title = null)
    {
        var folder = CurrentCaptureFolder();
        var baseName = Settings.BuildFileName(DateTime.Now, app, title, Directory.EnumerateFiles(folder).Count() + 1);
        return FileNameSanitizer.MakeUnique(folder, baseName, extension);
    }

    public static string ThumbnailPathFor(string filePath)
    {
        var hash = Convert.ToHexString(System.Security.Cryptography.SHA1.HashData(System.Text.Encoding.UTF8.GetBytes(Path.GetFullPath(filePath).ToLowerInvariant())));
        return Path.Combine(ThumbnailDirectory, hash[..16] + ".jpg");
    }

    /// <summary>FFmpeg ships next to SnatchIt.exe (installer) or can be configured in Settings.</summary>
    public static FfmpegRunner? Ffmpeg
    {
        get
        {
            if (_ffmpeg != null) return _ffmpeg;
            var path = FfmpegRunner.Locate(Settings.FfmpegPath, AppDirectory);
            if (path == null) return null;
            _ffmpeg = new FfmpegRunner(path);
            return _ffmpeg;
        }
    }

    /// <summary>Forget the cached FFmpeg location after the path setting changes.</summary>
    public static void ResetFfmpeg() { _ffmpeg = null; _encoders = null; }

    public static FfmpegRunner RequireFfmpeg() =>
        Ffmpeg ?? throw new InvalidOperationException("FFmpeg wasn't found. It is installed with SnatchIt; if you removed it, set its location in Settings > Video.");

    /// <summary>Which encoders this machine's FFmpeg can actually use (NVENC is tested, not assumed).</summary>
    public static Task<EncoderSupport> Encoders()
    {
        var ff = Ffmpeg;
        if (ff == null) return Task.FromResult(EncoderSupport.SoftwareOnly);
        return _encoders ??= Task.Run(async () =>
        {
            try { return await ff.DetectEncodersAsync(); }
            catch (Exception ex) { Log.Error("Encoder detection failed", ex); return EncoderSupport.SoftwareOnly; }
        });
    }

    public static string NewTempPath(string extension) => Path.Combine(TempDirectory, Guid.NewGuid().ToString("N") + extension);

    private static void CleanTemp()
    {
        try
        {
            foreach (var f in Directory.EnumerateFiles(TempDirectory))
                if (File.GetLastWriteTimeUtc(f) < DateTime.UtcNow.AddDays(-2)) File.Delete(f);
        }
        catch (Exception ex) { Log.Error("Clean temporary files", ex); }
    }

    public static void OpenInExplorer(string path)
    {
        try
        {
            if (File.Exists(path)) Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{path}\"") { UseShellExecute = false });
            else if (Directory.Exists(path)) Process.Start(new ProcessStartInfo("explorer.exe", $"\"{path}\"") { UseShellExecute = false });
        }
        catch (Exception ex) { Log.Error("Explorer failed", ex); Notifier.Error("Couldn't open the folder", "Check that the folder is still available."); }
    }

    public static void OpenWithShell(string path)
    {
        try { Process.Start(new ProcessStartInfo(path) { UseShellExecute = true }); }
        catch (Exception ex) { Log.Error("Open failed: " + path, ex); Notifier.Error("Couldn't open this item", "Check the file or link and its default app in Windows."); }
    }
}

/// <summary>A small local log file (never sent anywhere) to help diagnose problems.</summary>
public static class Log
{
    private static readonly object Gate = new();

    public static void Info(string message) => Write("INFO", message);

    public static void Error(string message, Exception? ex = null) => Write("ERROR", ex == null ? message : $"{message}: {ex}");

    private static void Write(string level, string message)
    {
        try
        {
            lock (Gate)
            {
                var path = AppServices.LogPath;
                if (string.IsNullOrEmpty(AppServices.CacheDirectory)) return;
                var fi = new FileInfo(path);
                if (fi.Exists && fi.Length > 2 * 1024 * 1024) File.Move(path, path + ".old", true);
                File.AppendAllText(path, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} [{level}] {message}{Environment.NewLine}");
            }
        }
        catch (Exception ex) { Debug.WriteLine(ex); }
        Debug.WriteLine($"[{level}] {message}");
    }
}
