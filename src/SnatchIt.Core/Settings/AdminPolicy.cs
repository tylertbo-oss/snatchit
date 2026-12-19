namespace SnatchIt.Core.Settings;

/// <summary>
/// Settings an administrator sets for everyone, read from the registry under
/// <c>HKLM\SOFTWARE\Policies\SnatchIt</c> (wins) and <c>HKCU\SOFTWARE\Policies\SnatchIt</c>.
/// The ADMX template in <c>deploy\policies</c> writes exactly these values.
/// </summary>
public sealed class AdminPolicy
{
    public const string KeyPath = @"SOFTWARE\Policies\SnatchIt";

    /// <summary>DWORD <c>DisableUpdates</c> = 1: no daily update check, no Get update button.</summary>
    public bool UpdatesDisabled { get; init; }

    /// <summary>DWORD <c>StartWithWindows</c> = 0 or 1: forces "Start SnatchIt when I sign in" off or on.</summary>
    public bool? StartWithWindows { get; init; }

    /// <summary>String <c>StorageFolder</c>: where captures are saved. Environment variables such as %OneDrive% are expanded.</summary>
    public string? StorageDirectory { get; init; }

    public static AdminPolicy None { get; } = new();

    public bool IsEmpty => !UpdatesDisabled && StartWithWindows == null && StorageDirectory == null;

    /// <summary>Builds the policy from two value readers (machine first, then user); each returns null when a value is absent.</summary>
    public static AdminPolicy From(Func<string, object?> machine, Func<string, object?> user)
    {
        object? Get(string name) => machine(name) ?? user(name);

        static bool? Flag(object? v) => v switch
        {
            int i => i != 0,
            long l => l != 0,
            string s when int.TryParse(s.Trim(), out var n) => n != 0,
            string s when bool.TryParse(s.Trim(), out var b) => b,
            _ => null,
        };

        string? folder = Get("StorageFolder") is string f && !string.IsNullOrWhiteSpace(f)
            ? Environment.ExpandEnvironmentVariables(f.Trim()).TrimEnd('\\', '/')
            : null;
        if (folder != null && (folder.Contains('%') || !Path.IsPathRooted(folder))) folder = null; // unexpanded or relative: ignore

        return new AdminPolicy
        {
            UpdatesDisabled = Flag(Get("DisableUpdates")) == true,
            StartWithWindows = Flag(Get("StartWithWindows")),
            StorageDirectory = folder,
        };
    }

    /// <summary>Overrides the user's settings with whatever the administrator has set.</summary>
    public void ApplyTo(AppSettings s)
    {
        if (UpdatesDisabled) s.CheckForUpdates = false;
        if (StartWithWindows is { } start) s.StartWithWindows = start;
        if (StorageDirectory != null) s.StorageDirectory = StorageDirectory;
    }
}
