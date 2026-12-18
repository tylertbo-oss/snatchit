using System.Globalization;
using SnatchIt.Core.Settings;

namespace SnatchIt.Core.Media;

public enum VideoContainer { Mp4, WebM, Gif }

public sealed record TrimRange(TimeSpan Start, TimeSpan End)
{
    public TimeSpan Duration => End - Start;
    public static TrimRange Full(TimeSpan duration) => new(TimeSpan.Zero, duration);
}

/// <summary>Encoders that FFmpeg reports as available (and that actually initialise on this machine).</summary>
public sealed record EncoderSupport(bool H264Nvenc, bool HevcNvenc, bool Av1Nvenc, bool LibX264, bool LibVpxVp9, bool LibSvtAv1, bool LibOpus)
{
    public static readonly EncoderSupport SoftwareOnly = new(false, false, false, true, true, false, true);
    public bool AnyNvenc => H264Nvenc || HevcNvenc || Av1Nvenc;
}

public sealed record VideoExportOptions
{
    public VideoContainer Container { get; init; } = VideoContainer.Mp4;
    public VideoCodec Codec { get; init; } = VideoCodec.H264;
    public EncoderPreference Encoder { get; init; } = EncoderPreference.Auto;
    public RecordingQuality Quality { get; init; } = RecordingQuality.High;
    public TrimRange? Trim { get; init; }
    /// <summary>Output width; height follows the aspect ratio. Null keeps the source size.</summary>
    public int? Width { get; init; }
    public double? FrameRate { get; init; }
    public bool IncludeAudio { get; init; } = true;
    /// <summary>Playback speed multiplier (1 = normal).</summary>
    public double Speed { get; init; } = 1;
}

public sealed record GifExportOptions
{
    public int FrameRate { get; init; } = 15;
    /// <summary>Output width in pixels (height keeps aspect). Null keeps source width.</summary>
    public int? Width { get; init; }
    public int Colors { get; init; } = 256;
    /// <summary>FFmpeg paletteuse dither: none, bayer, floyd_steinberg, sierra2, sierra2_4a.</summary>
    public string Dither { get; init; } = "sierra2_4a";
    public int BayerScale { get; init; } = 3;
    /// <summary>0 = loop forever, -1 = play once, n = repeat n times.</summary>
    public int Loop { get; init; }
    public TrimRange? Trim { get; init; }
    public double Speed { get; init; } = 1;
    /// <summary>Only redraw changed areas between frames (much smaller files for screen content).</summary>
    public bool OptimizeTransparency { get; init; } = true;
}

/// <summary>
/// Builds FFmpeg argument lists. Arguments are returned as lists for ProcessStartInfo.ArgumentList,
/// so paths with spaces or quotes never need escaping.
/// </summary>
public static class FfmpegCommands
{
    private static string F(double v) => v.ToString("0.###", CultureInfo.InvariantCulture);
    public static string Ts(TimeSpan t) => t.TotalSeconds.ToString("0.000", CultureInfo.InvariantCulture);

    private static List<string> Base() => new() { "-hide_banner", "-y", "-nostdin", "-loglevel", "error", "-progress", "pipe:1", "-nostats" };

    private static void AddInput(List<string> a, string input, TrimRange? trim)
    {
        if (trim != null && trim.Start > TimeSpan.Zero) { a.Add("-ss"); a.Add(Ts(trim.Start)); }
        if (trim != null) { a.Add("-t"); a.Add(Ts(trim.Duration)); }
        a.Add("-i"); a.Add(input);
    }

    /// <summary>Chooses the encoder name for a codec given the preference and what the machine supports.</summary>
    public static string SelectVideoEncoder(VideoContainer container, VideoCodec codec, EncoderPreference pref, EncoderSupport support)
    {
        bool hw = pref != EncoderPreference.Software;
        if (container == VideoContainer.WebM)
        {
            // WebM allows VP9 or AV1. AV1 NVENC exists on RTX 40-series and newer.
            if (codec == VideoCodec.Av1)
            {
                if (hw && support.Av1Nvenc) return "av1_nvenc";
                if (support.LibSvtAv1) return "libsvtav1";
            }
            return "libvpx-vp9";
        }
        return codec switch
        {
            VideoCodec.Hevc when hw && support.HevcNvenc => "hevc_nvenc",
            VideoCodec.Hevc => "libx265",
            VideoCodec.Av1 when hw && support.Av1Nvenc => "av1_nvenc",
            VideoCodec.Av1 when support.LibSvtAv1 => "libsvtav1",
            _ when hw && support.H264Nvenc => "h264_nvenc",
            _ => "libx264",
        };
    }

    private static void AddVideoQuality(List<string> a, string encoder, RecordingQuality q)
    {
        switch (encoder)
        {
            case "h264_nvenc":
            case "hevc_nvenc":
            case "av1_nvenc":
            {
                int cq = q switch { RecordingQuality.Low => 32, RecordingQuality.Medium => 27, RecordingQuality.High => 21, _ => 16 };
                a.AddRange(new[] { "-preset", "p5", "-tune", "hq", "-rc", "vbr", "-cq", cq.ToString(CultureInfo.InvariantCulture), "-b:v", "0", "-spatial-aq", "1" });
                if (encoder == "h264_nvenc") a.AddRange(new[] { "-profile:v", "high" });
                break;
            }
            case "libx264":
            case "libx265":
            {
                int crf = q switch { RecordingQuality.Low => 30, RecordingQuality.Medium => 25, RecordingQuality.High => 20, _ => 14 };
                a.AddRange(new[] { "-preset", q == RecordingQuality.Lossless ? "slow" : "medium", "-crf", crf.ToString(CultureInfo.InvariantCulture) });
                break;
            }
            case "libvpx-vp9":
            {
                int crf = q switch { RecordingQuality.Low => 42, RecordingQuality.Medium => 36, RecordingQuality.High => 31, _ => 24 };
                a.AddRange(new[] { "-crf", crf.ToString(CultureInfo.InvariantCulture), "-b:v", "0", "-deadline", "good", "-cpu-used", "4", "-row-mt", "1", "-tile-columns", "2" });
                break;
            }
            case "libsvtav1":
            {
                int crf = q switch { RecordingQuality.Low => 45, RecordingQuality.Medium => 38, RecordingQuality.High => 32, _ => 24 };
                a.AddRange(new[] { "-crf", crf.ToString(CultureInfo.InvariantCulture), "-preset", "8" });
                break;
            }
        }
    }

    private static string? BuildVideoFilter(int? width, double? fps, double speed)
    {
        var f = new List<string>();
        if (Math.Abs(speed - 1) > 1e-6) f.Add($"setpts=PTS/{F(speed)}");
        if (fps is { } r) f.Add($"fps={F(r)}");
        if (width is { } w) f.Add($"scale={w}:-2:flags=lanczos");
        // Encoders need even dimensions; yuv420p for broad player compatibility.
        f.Add("scale=trunc(iw/2)*2:trunc(ih/2)*2");
        f.Add("format=yuv420p");
        return string.Join(',', f);
    }

    private static string? BuildAudioSpeedFilter(double speed)
    {
        if (Math.Abs(speed - 1) < 1e-6) return null;
        // atempo accepts 0.5..2.0 per instance; chain for larger factors.
        var parts = new List<string>();
        double s = speed;
        while (s > 2.0) { parts.Add("atempo=2.0"); s /= 2.0; }
        while (s < 0.5) { parts.Add("atempo=0.5"); s /= 0.5; }
        parts.Add($"atempo={F(s)}");
        return string.Join(',', parts);
    }

    /// <summary>Video export (MP4/WebM) with optional trim, resize, frame rate and speed change.</summary>
    public static List<string> ExportVideo(string input, string output, VideoExportOptions o, EncoderSupport support, bool inputHasAudio)
    {
        if (o.Container == VideoContainer.Gif) throw new ArgumentException("Use ExportGif for GIF output.");
        var a = Base();
        AddInput(a, input, o.Trim);
        string enc = SelectVideoEncoder(o.Container, o.Codec, o.Encoder, support);
        a.Add("-map"); a.Add("0:v:0");
        bool audio = o.IncludeAudio && inputHasAudio;
        if (audio) { a.Add("-map"); a.Add("0:a?"); }
        a.Add("-vf"); a.Add(BuildVideoFilter(o.Width, o.FrameRate, o.Speed)!);
        a.Add("-c:v"); a.Add(enc);
        AddVideoQuality(a, enc, o.Quality);
        if (audio)
        {
            var af = BuildAudioSpeedFilter(o.Speed);
            if (af != null) { a.Add("-af"); a.Add(af); }
            if (o.Container == VideoContainer.WebM) a.AddRange(new[] { "-c:a", "libopus", "-b:a", "160k" });
            else a.AddRange(new[] { "-c:a", "aac", "-b:a", "192k" });
        }
        else a.Add("-an");
        if (o.Container == VideoContainer.Mp4) { a.Add("-movflags"); a.Add("+faststart"); }
        a.Add(output);
        return a;
    }

    /// <summary>Lossless-as-possible trim (stream copy). Cuts snap to keyframes; use ExportVideo for frame accuracy.</summary>
    public static List<string> TrimCopy(string input, string output, TrimRange trim)
    {
        var a = Base();
        AddInput(a, input, trim);
        a.AddRange(new[] { "-map", "0", "-c", "copy", "-avoid_negative_ts", "make_zero", "-movflags", "+faststart", output });
        return a;
    }

    /// <summary>High quality GIF in one pass: per-clip palette (diff stats) + dithering.</summary>
    public static List<string> ExportGif(string input, string output, GifExportOptions o)
    {
        var a = Base();
        AddInput(a, input, o.Trim);
        a.Add("-filter_complex"); a.Add(BuildGifFilter(o));
        a.Add("-map"); a.Add("[out]");
        a.Add("-loop"); a.Add(o.Loop.ToString(CultureInfo.InvariantCulture));
        a.Add(output);
        return a;
    }

    public static string BuildGifFilter(GifExportOptions o)
    {
        var pre = new List<string>();
        if (Math.Abs(o.Speed - 1) > 1e-6) pre.Add($"setpts=PTS/{F(o.Speed)}");
        pre.Add($"fps={Math.Clamp(o.FrameRate, 1, 50)}");
        if (o.Width is { } w) pre.Add($"scale={w}:-1:flags=lanczos");
        int colors = Math.Clamp(o.Colors, 2, 256);
        string stats = o.OptimizeTransparency ? "diff" : "full";
        string dither = o.Dither switch
        {
            "bayer" => $"bayer:bayer_scale={Math.Clamp(o.BayerScale, 0, 5)}",
            "none" or "floyd_steinberg" or "sierra2" or "sierra2_4a" or "sierra3" or "burkes" or "atkinson" => o.Dither,
            _ => "sierra2_4a",
        };
        string diff = o.OptimizeTransparency ? ":diff_mode=rectangle" : "";
        return $"[0:v]{string.Join(',', pre)},split[a][b];[a]palettegen=max_colors={colors}:stats_mode={stats}[p];[b][p]paletteuse=dither={dither}{diff}[out]";
    }

    /// <summary>Joins recording segments that share codec parameters (pause/resume or crash recovery).</summary>
    public static List<string> Concat(string listFile, string output)
    {
        var a = Base();
        a.AddRange(new[] { "-f", "concat", "-safe", "0", "-i", listFile, "-c", "copy", "-movflags", "+faststart", output });
        return a;
    }

    public static string BuildConcatList(IEnumerable<string> files) =>
        string.Join('\n', files.Select(f => $"file '{f.Replace("\\", "/").Replace("'", "'\\''")}'")) + "\n";

    /// <summary>Single frame thumbnail.</summary>
    public static List<string> Thumbnail(string input, string output, TimeSpan at, int width = 320)
    {
        var a = new List<string> { "-hide_banner", "-y", "-nostdin", "-loglevel", "error", "-ss", Ts(at), "-i", input, "-frames:v", "1", "-vf", $"scale={width}:-2:flags=lanczos", output };
        return a;
    }

    /// <summary>Extracts frames at a fixed rate (used by the GIF creator frame strip).</summary>
    public static List<string> ExtractFrames(string input, string outputPattern, double fps, int width)
    {
        return new List<string> { "-hide_banner", "-y", "-nostdin", "-loglevel", "error", "-i", input, "-vf", $"fps={F(fps)},scale={width}:-2:flags=bilinear", outputPattern };
    }

    /// <summary>Muxes recorded audio tracks onto a video, shifting each by its start offset.</summary>
    public static List<string> MuxAudio(string video, IReadOnlyList<(string Path, TimeSpan Offset)> audioTracks, string output, bool mix)
    {
        var a = Base();
        a.Add("-i"); a.Add(video);
        foreach (var (path, offset) in audioTracks)
        {
            if (offset > TimeSpan.Zero) { a.Add("-itsoffset"); a.Add(Ts(offset)); }
            a.Add("-i"); a.Add(path);
        }
        a.Add("-map"); a.Add("0:v:0");
        if (audioTracks.Count == 0) a.Add("-an");
        else if (mix && audioTracks.Count > 1)
        {
            var inputs = string.Concat(Enumerable.Range(1, audioTracks.Count).Select(i => $"[{i}:a]"));
            a.Add("-filter_complex"); a.Add($"{inputs}amix=inputs={audioTracks.Count}:duration=longest:normalize=0[aout]");
            a.Add("-map"); a.Add("[aout]");
        }
        else for (int i = 1; i <= audioTracks.Count; i++) { a.Add("-map"); a.Add($"{i}:a:0"); }
        a.AddRange(new[] { "-c:v", "copy" });
        if (audioTracks.Count > 0) a.AddRange(new[] { "-c:a", "aac", "-b:a", "192k" });
        a.AddRange(new[] { "-shortest", "-movflags", "+faststart", output });
        return a;
    }

    public static List<string> Probe(string input) =>
        new() { "-v", "error", "-print_format", "json", "-show_format", "-show_streams", input };

    public static List<string> ListEncoders() => new() { "-hide_banner", "-encoders" };

    /// <summary>Tiny test encode that proves the NVENC encoder initialises on this GPU/driver.</summary>
    public static List<string> TestEncoder(string encoder) =>
        new() { "-hide_banner", "-nostdin", "-loglevel", "error", "-f", "lavfi", "-i", "color=c=black:s=256x256:r=30:d=0.2", "-c:v", encoder, "-f", "null", "-" };
}
