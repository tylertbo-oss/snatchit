using SnatchIt.Core.Geometry;
using SnatchIt.Core.Util;

namespace SnatchIt.App.Shell;

/// <summary>Both pickers run on the UI thread. Refresh only open color fields after a sample.</summary>
internal static class SampledColors
{
    public static event Action? Changed;

    public static void Copy(ArgbColor color, bool rgb)
    {
        var text = ColorSamples.ClipboardText(color, rgb);
        bool copied = false;
        try
        {
            ClipboardHelper.SetText(text);
            copied = true;
        }
        catch (Exception ex) { Log.Error("Copy sampled color", ex); }

        var settings = AppServices.Settings;
        settings.RecentColors = ColorSamples.Recent(settings.RecentColors, color);
        Changed?.Invoke();
        try
        {
            AppServices.SaveSettings(raiseChanged: false);
        }
        catch (Exception ex)
        {
            Log.Error("Save recent colors", ex);
            Notifier.Error(copied ? $"Copied {text}" : $"Couldn't copy {text}",
                "This color is available in Recent colors until you quit SnatchIt.");
            return;
        }

        if (copied) Notifier.Info("Color copied", text);
        else Notifier.Error($"Couldn't copy {text}", "The clipboard is unavailable. Find this color in Recent colors.");
    }
}
