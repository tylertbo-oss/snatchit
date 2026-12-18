using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using Microsoft.Win32;
using SnatchIt.App.Interop;
using SnatchIt.Core.Settings;

namespace SnatchIt.App.Shell;

/// <summary>
/// Light/dark theming. Controls get the built-in WPF Fluent (Windows 11) styles through
/// Application.ThemeMode; SnatchIt's own surfaces use the "SD.*" brushes defined here, so both
/// switch together when the user or Windows changes theme.
/// </summary>
public static class ThemeManager
{
    public static bool IsDark { get; private set; }

    public static event EventHandler? ThemeChanged;

    public static void Initialize()
    {
        SystemEvents.UserPreferenceChanged += (_, e) =>
        {
            if (e.Category is UserPreferenceCategory.General or UserPreferenceCategory.Color or UserPreferenceCategory.VisualStyle)
                Application.Current?.Dispatcher.BeginInvoke(() => Apply(AppServices.Settings.Theme));
        };
        Apply(AppServices.Settings.Theme);
    }

    public static bool SystemUsesDarkTheme()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            return key?.GetValue("AppsUseLightTheme") is int v && v == 0;
        }
        catch (Exception) { return false; }
    }

    public static void Apply(ThemePreference pref)
    {
        var app = Application.Current;
        if (app == null) return;
        bool dark = pref switch
        {
            ThemePreference.Dark => true,
            ThemePreference.Light => false,
            _ => SystemUsesDarkTheme(),
        };
        try
        {
            // Never ThemeMode.System: WPF and SnatchIt can read Windows' setting differently, which leaves
            // pale text on pale windows. One answer, used for both.
            app.ThemeMode = dark ? ThemeMode.Dark : ThemeMode.Light;
        }
        catch (Exception ex) { Log.Error("Fluent theme unavailable", ex); }

        IsDark = dark;
        var res = app.Resources;
        foreach (var (key, color) in Palette(dark))
            res[key] = Frozen(color);
        res["SD.AccentColor"] = Accent();
        res["SD.Accent"] = Frozen(Accent());
        foreach (Window w in app.Windows) ApplyToWindow(w);
        ThemeChanged?.Invoke(null, EventArgs.Empty);
    }

    public static Color Accent()
    {
        try
        {
            var c = SystemColors.AccentColor;
            if (c.A != 0) return IsDarkCached ? SystemColors.AccentColorLight2 : SystemColors.AccentColorDark1;
        }
        catch (Exception) { }
        return Color.FromRgb(0x00, 0x67, 0xC0);
    }

    private static bool IsDarkCached => IsDark;

    private static SolidColorBrush Frozen(Color c)
    {
        var b = new SolidColorBrush(c);
        b.Freeze();
        return b;
    }

    private static IEnumerable<(string Key, Color Color)> Palette(bool dark)
    {
        static Color C(uint argb) => Color.FromArgb((byte)(argb >> 24), (byte)(argb >> 16), (byte)(argb >> 8), (byte)argb);
        if (dark)
        {
            yield return ("SD.Window", C(0xFF202020));
            yield return ("SD.Surface", C(0xFF2B2B2B));
            yield return ("SD.SurfaceAlt", C(0xFF323232));
            yield return ("SD.Sidebar", C(0xFF1C1C1C));
            yield return ("SD.Canvas", C(0xFF181818));
            yield return ("SD.Stroke", C(0x24FFFFFF));
            yield return ("SD.StrokeStrong", C(0x40FFFFFF));
            yield return ("SD.Text", C(0xFFFFFFFF));
            yield return ("SD.TextSecondary", C(0xC5FFFFFF));
            yield return ("SD.TextTertiary", C(0x87FFFFFF));
            yield return ("SD.Hover", C(0x14FFFFFF));
            yield return ("SD.Pressed", C(0x0BFFFFFF));
            yield return ("SD.Selected", C(0x1FFFFFFF));
            yield return ("SD.Toolbar", C(0xF0282828));
            yield return ("SD.OnAccent", C(0xFF000000));
            yield return ("SD.Danger", C(0xFFFF99A4));
            yield return ("SD.Success", C(0xFF6CCB5F));
            yield return ("SD.Warning", C(0xFFFCE100));
            yield return ("SD.Checker1", C(0xFF262626));
            yield return ("SD.Checker2", C(0xFF2E2E2E));
        }
        else
        {
            yield return ("SD.Window", C(0xFFF3F3F3));
            yield return ("SD.Surface", C(0xFFFBFBFB));
            yield return ("SD.SurfaceAlt", C(0xFFFFFFFF));
            yield return ("SD.Sidebar", C(0xFFEEEEEE));
            yield return ("SD.Canvas", C(0xFFE6E6E6));
            yield return ("SD.Stroke", C(0x0F000000));
            yield return ("SD.StrokeStrong", C(0x29000000));
            yield return ("SD.Text", C(0xE4000000));
            yield return ("SD.TextSecondary", C(0x9E000000));
            yield return ("SD.TextTertiary", C(0x72000000));
            yield return ("SD.Hover", C(0x09000000));
            yield return ("SD.Pressed", C(0x06000000));
            yield return ("SD.Selected", C(0x0F000000));
            yield return ("SD.Toolbar", C(0xF5FBFBFB));
            yield return ("SD.OnAccent", C(0xFFFFFFFF));
            yield return ("SD.Danger", C(0xFFC42B1C));
            yield return ("SD.Success", C(0xFF0F7B0F));
            yield return ("SD.Warning", C(0xFF9D5D00));
            yield return ("SD.Checker1", C(0xFFFFFFFF));
            yield return ("SD.Checker2", C(0xFFEDEDED));
        }
    }

    /// <summary>Dark title bar and rounded corners through DWM (Windows 11; harmless on Windows 10).</summary>
    public static void ApplyToWindow(Window w)
    {
        var hwnd = new WindowInteropHelper(w).Handle;
        if (hwnd == IntPtr.Zero) return;
        int dark = IsDark ? 1 : 0;
        Native.DwmSetWindowAttribute(hwnd, Native.DWMWA_USE_IMMERSIVE_DARK_MODE, ref dark, sizeof(int));
        int round = 2; // DWMWCP_ROUND
        Native.DwmSetWindowAttribute(hwnd, Native.DWMWA_WINDOW_CORNER_PREFERENCE, ref round, sizeof(int));
    }
}

/// <summary>Base class for SnatchIt's normal windows: themed title bar, solid themed background.</summary>
public class ThemedWindow : Window
{
    public ThemedWindow()
    {
        SetResourceReference(BackgroundProperty, "SD.Window");
        SetResourceReference(ForegroundProperty, "SD.Text");
        UseLayoutRounding = true;
        SnapsToDevicePixels = true;
        TextOptions.SetTextFormattingMode(this, TextFormattingMode.Display);
        try { Icon = System.Windows.Media.Imaging.BitmapFrame.Create(new Uri("pack://application:,,,/Assets/SnatchIt.ico")); } catch { }
        SourceInitialized += (_, _) =>
        {
            ThemeManager.ApplyToWindow(this);
            if (ExcludeFromCapture) Native.ExcludeFromCapture(new WindowInteropHelper(this).Handle);
        };
    }

    /// <summary>When true, the window never appears in SnatchIt's own screenshots or recordings.</summary>
    public bool ExcludeFromCapture { get; set; }
}
