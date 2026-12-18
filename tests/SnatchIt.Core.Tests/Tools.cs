using System.Diagnostics;

namespace SnatchIt.Core.Tests;

internal static class Tools
{
    public static (bool Ok, string Output) Run(string file, string args, int timeoutMs = 120_000)
    {
        try
        {
            var psi = new ProcessStartInfo(file, args) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
            using var p = Process.Start(psi)!;
            var o = p.StandardOutput.ReadToEndAsync(); var e = p.StandardError.ReadToEndAsync();
            if (!p.WaitForExit(timeoutMs)) { p.Kill(true); return (false, "timeout"); }
            return (p.ExitCode == 0, o.Result + e.Result);
        }
        catch (System.ComponentModel.Win32Exception ex) { return (false, "No module: " + ex.Message); }
    }

    public static bool Has(string tool) => Run("which", tool).Ok;

    public static string TempDir()
    {
        var d = Path.Combine(Path.GetTempPath(), "sdtest-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(d);
        return d;
    }
}
