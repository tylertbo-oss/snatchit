using System.Text;
using Microsoft.Win32;
using SnatchIt.App.Capture;
using SnatchIt.Core.Util;

namespace SnatchIt.App.Shell;

/// <summary>Plain text a person can paste into a message when something doesn't work. Nothing is sent anywhere.</summary>
public static class ProblemReport
{
    public static string Build()
    {
        var sb = new StringBuilder();
        void Try(string name, Func<string> f) { try { sb.AppendLine($"{name}: {f()}"); } catch (Exception ex) { sb.AppendLine($"{name}: unavailable ({ex.GetType().Name})"); } }
        sb.AppendLine("SnatchIt problem report");
        Try("SnatchIt", () => typeof(ProblemReport).Assembly.GetName().Version!.ToString(3));
        Try("Windows", () =>
        {
            using var k = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion");
            return $"{k?.GetValue("DisplayVersion")} build {Environment.OSVersion.Version.Build}.{k?.GetValue("UBR")}";
        });
        Try("Graphics", Graphics);
        Try("Processor threads", () => Environment.ProcessorCount.ToString());
        Try("Screens", () => string.Join(", ", Screens.All().Select(m => $"{m.Bounds.Width}x{m.Bounds.Height} at {m.Bounds.X},{m.Bounds.Y}")));
        Try("Text recognition", () => OcrService.IsAvailable ? "available" : "not available");
        Try("FFmpeg", () => AppServices.Ffmpeg != null ? "found" : "missing");
        Try("Windows keeps Print Screen", () => HotkeyManager.WindowsOwnsPrintScreen() ? "yes" : "no");
        Try("Shortcuts taken", () => string.Join(", ", AppController.Hotkeys!.Failed.Select(f => f.Gesture.ToString())) is { Length: > 0 } t ? t : "none");
        Try("Recording", () => { var r = AppServices.Settings.Recording; return $"{r.Codec}, {r.Encoder}, {r.FrameRate} fps"; });
        sb.AppendLine().AppendLine("Last log lines:");
        try { sb.Append(LogScrubber.Clean(string.Join(Environment.NewLine, File.ReadLines(AppServices.LogPath).TakeLast(120)), Environment.UserName)); }
        catch (Exception ex) { sb.Append("unavailable (" + ex.GetType().Name + ")"); }
        return sb.ToString();
    }

    private static string Graphics()
    {
        using var cls = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}");
        var names = new List<string>();
        foreach (var n in cls!.GetSubKeyNames().Where(n => n.Length == 4 && n.All(char.IsDigit)))
        {
            using var k = cls.OpenSubKey(n);
            if (k?.GetValue("DriverDesc") is string d) names.Add($"{d} ({k.GetValue("DriverVersion")})");
        }
        return string.Join(", ", names.Distinct());
    }
}
