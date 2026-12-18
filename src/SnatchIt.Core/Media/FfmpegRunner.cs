using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;

namespace SnatchIt.Core.Media;

public sealed record MediaInfo(TimeSpan Duration, int Width, int Height, double FrameRate, bool HasAudio, int AudioStreams, string? VideoCodec, long SizeBytes, long BitRate);

public sealed class FfmpegException : Exception
{
    public int ExitCode { get; }
    public FfmpegException(string message, int exitCode) : base(message) => ExitCode = exitCode;
}

/// <summary>Parses "-progress pipe:1" key=value output into a 0..1 fraction.</summary>
public sealed class FfmpegProgressParser
{
    private readonly TimeSpan _total;
    public FfmpegProgressParser(TimeSpan total) => _total = total;

    public TimeSpan Position { get; private set; }
    public double Speed { get; private set; }
    public bool Ended { get; private set; }

    /// <summary>Feeds one line; returns the new fraction when it changed.</summary>
    public double? Feed(string line)
    {
        int eq = line.IndexOf('=');
        if (eq <= 0) return null;
        var key = line[..eq].Trim();
        var val = line[(eq + 1)..].Trim();
        switch (key)
        {
            case "out_time_us":
            case "out_time_ms": // FFmpeg reports microseconds under both names
                if (long.TryParse(val, out var us) && us >= 0)
                {
                    Position = TimeSpan.FromTicks(us * 10);
                    return Fraction;
                }
                return null;
            case "speed":
                if (double.TryParse(val.TrimEnd('x'), NumberStyles.Float, CultureInfo.InvariantCulture, out var sp)) Speed = sp;
                return null;
            case "progress":
                if (val == "end") { Ended = true; return 1.0; }
                return null;
        }
        return null;
    }

    public double Fraction => _total <= TimeSpan.Zero ? 0 : Math.Clamp(Position.TotalSeconds / _total.TotalSeconds, 0, 1);
}

/// <summary>Runs ffmpeg/ffprobe as child processes with progress and cancellation.</summary>
public sealed class FfmpegRunner
{
    public string FfmpegPath { get; }
    public string FfprobePath { get; }

    public FfmpegRunner(string ffmpegPath, string? ffprobePath = null)
    {
        FfmpegPath = ffmpegPath;
        FfprobePath = ffprobePath ?? Path.Combine(Path.GetDirectoryName(ffmpegPath) ?? "",
            OperatingSystem.IsWindows() ? "ffprobe.exe" : "ffprobe");
    }

    /// <summary>Finds ffmpeg next to the app, in a configured path, or on PATH.</summary>
    public static string? Locate(string? configured, string appDirectory)
    {
        string exe = OperatingSystem.IsWindows() ? "ffmpeg.exe" : "ffmpeg";
        var candidates = new List<string>();
        if (!string.IsNullOrWhiteSpace(configured)) candidates.Add(configured);
        candidates.Add(Path.Combine(appDirectory, "ffmpeg", exe));
        candidates.Add(Path.Combine(appDirectory, exe));
        foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
            candidates.Add(Path.Combine(dir.Trim('"'), exe));
        return candidates.FirstOrDefault(File.Exists);
    }

    public async Task RunAsync(IReadOnlyList<string> args, TimeSpan? totalDuration = null, IProgress<double>? progress = null, CancellationToken ct = default)
    {
        var parser = new FfmpegProgressParser(totalDuration ?? TimeSpan.Zero);
        var stderr = new StringBuilder();
        var psi = CreateStartInfo(FfmpegPath, args);
        using var p = new Process { StartInfo = psi, EnableRaisingEvents = true };
        p.OutputDataReceived += (_, e) =>
        {
            if (e.Data == null) return;
            var f = parser.Feed(e.Data);
            if (f != null && totalDuration != null) progress?.Report(f.Value);
        };
        p.ErrorDataReceived += (_, e) => { if (e.Data != null) lock (stderr) { if (stderr.Length < 64_000) stderr.AppendLine(e.Data); } };
        if (!p.Start()) throw new FfmpegException("Could not start FFmpeg.", -1);
        p.BeginOutputReadLine();
        p.BeginErrorReadLine();
        using var reg = ct.Register(() => { try { if (!p.HasExited) p.Kill(entireProcessTree: true); } catch { } });
        await p.WaitForExitAsync(CancellationToken.None).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        if (p.ExitCode != 0)
        {
            string msg; lock (stderr) msg = stderr.ToString().Trim();
            throw new FfmpegException(string.IsNullOrEmpty(msg) ? $"FFmpeg failed with exit code {p.ExitCode}." : LastLines(msg, 8), p.ExitCode);
        }
        progress?.Report(1);
    }

    /// <summary>Runs a command and returns (exit code, stdout, stderr).</summary>
    public static async Task<(int ExitCode, string StdOut, string StdErr)> CaptureAsync(string exe, IReadOnlyList<string> args, TimeSpan? timeout = null, CancellationToken ct = default)
    {
        var psi = CreateStartInfo(exe, args);
        using var p = new Process { StartInfo = psi };
        p.Start();
        var outTask = p.StandardOutput.ReadToEndAsync(ct);
        var errTask = p.StandardError.ReadToEndAsync(ct);
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(timeout ?? TimeSpan.FromMinutes(2));
        try { await p.WaitForExitAsync(cts.Token).ConfigureAwait(false); }
        catch (OperationCanceledException) { try { p.Kill(true); } catch { } throw; }
        return (p.ExitCode, await outTask.ConfigureAwait(false), await errTask.ConfigureAwait(false));
    }

    private static ProcessStartInfo CreateStartInfo(string exe, IReadOnlyList<string> args)
    {
        var psi = new ProcessStartInfo(exe)
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = false,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (var a in args) psi.ArgumentList.Add(a);
        return psi;
    }

    public async Task<MediaInfo> ProbeAsync(string file, CancellationToken ct = default)
    {
        var (code, stdout, stderr) = await CaptureAsync(FfprobePath, FfmpegCommands.Probe(file), TimeSpan.FromSeconds(30), ct).ConfigureAwait(false);
        if (code != 0) throw new FfmpegException("Could not read media file: " + stderr.Trim(), code);
        return ParseProbe(stdout, new FileInfo(file).Length);
    }

    public static MediaInfo ParseProbe(string json, long fileSize = 0)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        double duration = 0; long bitrate = 0;
        if (root.TryGetProperty("format", out var fmt))
        {
            if (fmt.TryGetProperty("duration", out var d)) double.TryParse(d.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out duration);
            if (fmt.TryGetProperty("bit_rate", out var br)) long.TryParse(br.GetString(), out bitrate);
            if (fileSize == 0 && fmt.TryGetProperty("size", out var sz)) long.TryParse(sz.GetString(), out fileSize);
        }
        int w = 0, h = 0, audio = 0; double fps = 0; string? vcodec = null;
        if (root.TryGetProperty("streams", out var streams))
        {
            foreach (var s in streams.EnumerateArray())
            {
                var type = s.TryGetProperty("codec_type", out var t) ? t.GetString() : null;
                if (type == "video" && vcodec == null)
                {
                    vcodec = s.TryGetProperty("codec_name", out var cn) ? cn.GetString() : null;
                    w = s.TryGetProperty("width", out var ww) ? ww.GetInt32() : 0;
                    h = s.TryGetProperty("height", out var hh) ? hh.GetInt32() : 0;
                    fps = ParseRate(s.TryGetProperty("avg_frame_rate", out var afr) ? afr.GetString() : null);
                    if (fps <= 0) fps = ParseRate(s.TryGetProperty("r_frame_rate", out var rfr) ? rfr.GetString() : null);
                    if (duration <= 0 && s.TryGetProperty("duration", out var sd))
                        double.TryParse(sd.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out duration);
                }
                else if (type == "audio") audio++;
            }
        }
        return new MediaInfo(TimeSpan.FromSeconds(duration), w, h, fps, audio > 0, audio, vcodec, fileSize, bitrate);
    }

    private static double ParseRate(string? r)
    {
        if (string.IsNullOrEmpty(r)) return 0;
        var parts = r.Split('/');
        if (parts.Length == 2 && double.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var n) &&
            double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var d) && d > 0) return n / d;
        return double.TryParse(r, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : 0;
    }

    /// <summary>Detects encoders by listing them and doing a tiny real encode for each NVENC encoder.</summary>
    public async Task<EncoderSupport> DetectEncodersAsync(CancellationToken ct = default)
    {
        var (code, stdout, _) = await CaptureAsync(FfmpegPath, FfmpegCommands.ListEncoders(), TimeSpan.FromSeconds(20), ct).ConfigureAwait(false);
        if (code != 0) return EncoderSupport.SoftwareOnly;
        var listed = ParseEncoderList(stdout);
        async Task<bool> Works(string enc)
        {
            if (!listed.Contains(enc)) return false;
            try { var r = await CaptureAsync(FfmpegPath, FfmpegCommands.TestEncoder(enc), TimeSpan.FromSeconds(20), ct).ConfigureAwait(false); return r.ExitCode == 0; }
            catch (OperationCanceledException) { throw; }
            catch { return false; }
        }
        return new EncoderSupport(
            await Works("h264_nvenc").ConfigureAwait(false),
            await Works("hevc_nvenc").ConfigureAwait(false),
            await Works("av1_nvenc").ConfigureAwait(false),
            listed.Contains("libx264"), listed.Contains("libvpx-vp9"), listed.Contains("libsvtav1"), listed.Contains("libopus"));
    }

    public static HashSet<string> ParseEncoderList(string output)
    {
        var set = new HashSet<string>(StringComparer.Ordinal);
        foreach (var line in output.Split('\n'))
        {
            var t = line.Trim();
            // Lines look like: " V....D libx264              libx264 H.264 ..."
            var parts = t.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length >= 2 && parts[0].Length == 6 && (parts[0][0] is 'V' or 'A' or 'S')) set.Add(parts[1]);
        }
        return set;
    }

    private static string LastLines(string s, int n)
    {
        var lines = s.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        return string.Join('\n', lines.Skip(Math.Max(0, lines.Length - n)));
    }
}
