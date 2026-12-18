namespace SnatchIt.Core.Media;

public sealed record GifPreset(string Name, string Description, int FrameRate, int MaxWidth, int Colors, string Dither, long? TargetBytes);

public static class GifPresets
{
    public const long MB = 1024 * 1024;

    public static readonly IReadOnlyList<GifPreset> All = new[]
    {
        new GifPreset("Discord", "Fits Discord's 10 MB upload limit for regular accounts.", 15, 640, 256, "sierra2_4a", 10 * MB - 256 * 1024),
        new GifPreset("Teams", "Small and smooth for Microsoft Teams chats.", 12, 720, 192, "sierra2_4a", 8 * MB),
        new GifPreset("Documentation", "Crisp UI text for docs and KB articles, small files.", 12, 800, 128, "bayer", 5 * MB),
        new GifPreset("High quality", "Full color and frame rate; no size target.", 20, 1280, 256, "sierra2_4a", null),
    };

    public static GifPreset? Find(string name) => All.FirstOrDefault(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase));

    /// <summary>Builds export options from a preset for a given source width (never upscales).</summary>
    public static GifExportOptions ToOptions(GifPreset p, int sourceWidth, TrimRange? trim = null) => new()
    {
        FrameRate = p.FrameRate,
        Width = sourceWidth > p.MaxWidth ? p.MaxWidth : null,
        Colors = p.Colors,
        Dither = p.Dither,
        Trim = trim,
    };
}

public sealed record GifEstimate(long Bytes, bool IsExact, string Method);

/// <summary>
/// Estimates GIF size. The accurate path encodes short samples with the real settings and extrapolates;
/// clips under the sample budget are encoded completely, so the "estimate" is exact.
/// </summary>
public static class GifSizeEstimator
{
    /// <summary>Instant rough guess for screen content (used while sliders move, before sampling finishes).</summary>
    public static long Heuristic(int width, int height, double fps, TimeSpan duration, int colors, bool screenContent = true)
    {
        double pixelsPerFrame = (double)width * height;
        double frames = Math.Max(1, fps * duration.TotalSeconds);
        // First frame is a full LZW image (~0.45 B/px for UI), later frames only store changed rectangles.
        double first = pixelsPerFrame * (screenContent ? 0.45 : 0.9);
        double changeRatio = screenContent ? 0.08 : 0.35;
        double colorFactor = 0.55 + 0.45 * Math.Log2(Math.Clamp(colors, 2, 256)) / 8.0;
        double later = (frames - 1) * pixelsPerFrame * changeRatio * 0.6;
        return (long)((first + later) * colorFactor);
    }

    /// <summary>Sample windows used for estimation: up to three windows of <paramref name="window"/> spread across the clip.</summary>
    public static IReadOnlyList<TrimRange> SampleWindows(TrimRange clip, TimeSpan window, int count = 3)
    {
        var dur = clip.Duration;
        if (dur <= window * count) return new[] { clip };
        var list = new List<TrimRange>(count);
        for (int i = 0; i < count; i++)
        {
            // centre of each third
            var centre = clip.Start + TimeSpan.FromTicks(dur.Ticks * (2 * i + 1) / (2 * count));
            var start = centre - window / 2;
            list.Add(new TrimRange(start, start + window));
        }
        return list;
    }

    public static long Extrapolate(long sampleBytes, TimeSpan sampleDuration, TimeSpan totalDuration)
    {
        if (sampleDuration <= TimeSpan.Zero) return sampleBytes;
        return (long)(sampleBytes * (totalDuration.TotalSeconds / sampleDuration.TotalSeconds));
    }

    /// <summary>Encodes samples with FFmpeg and extrapolates to the full clip.</summary>
    public static async Task<GifEstimate> EstimateAsync(FfmpegRunner runner, string input, GifExportOptions options, TimeSpan inputDuration, string tempDirectory, CancellationToken ct = default)
    {
        var clip = options.Trim ?? TrimRange.Full(inputDuration);
        var windows = SampleWindows(clip, TimeSpan.FromSeconds(2));
        long bytes = 0;
        TimeSpan sampled = TimeSpan.Zero;
        Directory.CreateDirectory(tempDirectory);
        for (int i = 0; i < windows.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            string tmp = Path.Combine(tempDirectory, $"estimate-{Guid.NewGuid():N}.gif");
            try
            {
                await runner.RunAsync(FfmpegCommands.ExportGif(input, tmp, options with { Trim = windows[i] }), ct: ct).ConfigureAwait(false);
                bytes += new FileInfo(tmp).Length;
                sampled += windows[i].Duration;
            }
            finally { try { File.Delete(tmp); } catch { } }
        }
        bool exact = windows.Count == 1 && windows[0] == clip;
        // Samples are spread over the clip so static and busy parts both count; the result is extrapolated by duration.
        return exact
            ? new GifEstimate(bytes, true, "Full encode")
            : new GifEstimate(Extrapolate(bytes, sampled, clip.Duration), false, $"{windows.Count} samples");
    }
}

/// <summary>Suggests settings that bring a GIF under a size target with the least visible loss.</summary>
public static class GifFitPlanner
{
    public sealed record Suggestion(GifExportOptions Options, long PredictedBytes, string Explanation);

    /// <summary>Relative size model: frames ∝ fps, pixels ∝ width², palette has a mild effect.</summary>
    public static double RelativeSize(int fps, int width, int colors) =>
        Math.Pow(fps, 0.85) * width * (double)width * (0.55 + 0.45 * Math.Log2(Math.Clamp(colors, 2, 256)) / 8.0);

    public static Suggestion Suggest(GifExportOptions current, int sourceWidth, long currentBytes, long targetBytes)
    {
        int width = current.Width ?? sourceWidth;
        if (currentBytes <= targetBytes) return new Suggestion(current, currentBytes, "Already under the size target.");

        double baseRel = RelativeSize(current.FrameRate, width, current.Colors);
        int fps = current.FrameRate, w = width, colors = current.Colors;
        var steps = new List<string>();
        long Predict() => (long)(currentBytes * RelativeSize(fps, w, colors) / baseRel);

        // 1) frame rate down to 10 fps (screen recordings rarely need more)
        while (Predict() > targetBytes && fps > 10) fps = Math.Max(10, fps - 2);
        if (fps != current.FrameRate) steps.Add($"{fps} fps");
        // 2) width down to 480 px in 5% steps
        while (Predict() > targetBytes && w > 480) w = Math.Max(480, (int)(w * 0.95) & ~1);
        if (w != width) steps.Add($"{w} px wide");
        // 3) colours down to 64
        while (Predict() > targetBytes && colors > 64) colors = Math.Max(64, colors / 2);
        if (colors != current.Colors) steps.Add($"{colors} colors");
        // 4) still too big: keep shrinking width (text gets small, but it fits)
        while (Predict() > targetBytes && w > 240) w = Math.Max(240, (int)(w * 0.9) & ~1);
        if (w != width && !steps.Contains($"{w} px wide")) { steps.RemoveAll(s => s.EndsWith("px wide")); steps.Add($"{w} px wide"); }

        var opts = current with { FrameRate = fps, Width = w >= sourceWidth ? null : w, Colors = colors };
        long predicted = Predict();
        string text = steps.Count == 0 ? "No change." : "Suggested: " + string.Join(", ", steps) + ".";
        if (predicted > targetBytes) text += " Trimming the clip is the only way to get it smaller.";
        return new Suggestion(opts, predicted, text);
    }
}
