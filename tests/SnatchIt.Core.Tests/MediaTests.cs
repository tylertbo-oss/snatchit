using SnatchIt.Core.Media;
using SnatchIt.Core.Settings;

namespace SnatchIt.Core.Tests;

/// <summary>Runs the real export pipelines with the ffmpeg build on this machine (skips when ffmpeg is missing).</summary>
public sealed class MediaTests : IDisposable
{
    private readonly string _dir = Tools.TempDir();
    private readonly FfmpegRunner? _ff;

    public MediaTests()
    {
        var path = FfmpegRunner.Locate(null, AppContext.BaseDirectory);
        if (path != null) _ff = new FfmpegRunner(path);
    }

    public void Dispose() => Directory.Delete(_dir, true);

    /// <summary>A 1920x1080 60 fps screen-like clip (moving test pattern) with a 1 kHz tone.</summary>
    private async Task<string> MakeSource(double seconds = 4, bool audio = true)
    {
        var path = Path.Combine(_dir, $"src-{Guid.NewGuid():N}.mp4");
        var args = new List<string> { "-hide_banner", "-y", "-loglevel", "error", "-f", "lavfi", "-i", $"testsrc2=size=1920x1080:rate=60:duration={seconds}" };
        if (audio) args.AddRange(new[] { "-f", "lavfi", "-i", $"sine=frequency=1000:sample_rate=48000:duration={seconds}" });
        args.AddRange(new[] { "-c:v", "libx264", "-preset", "ultrafast", "-pix_fmt", "yuv420p", "-g", "60" }); // 1 s keyframes, like SnatchIt recordings
        if (audio) args.AddRange(new[] { "-c:a", "aac" });
        args.Add(path);
        await _ff!.RunAsync(args);
        return path;
    }

    [Fact]
    public async Task Encoder_detection_only_reports_encoders_that_really_work()
    {
        if (_ff == null) return;
        var support = await _ff.DetectEncodersAsync();
        Assert.True(support.LibX264);
        // This build lists NVENC encoders but the container has no NVIDIA GPU: the test encode must rule them out.
        Assert.False(support.AnyNvenc);
        Assert.Equal("libx264", FfmpegCommands.SelectVideoEncoder(VideoContainer.Mp4, VideoCodec.H264, EncoderPreference.Auto, support));
        var rtx = support with { H264Nvenc = true, HevcNvenc = true, Av1Nvenc = true };
        Assert.Equal("h264_nvenc", FfmpegCommands.SelectVideoEncoder(VideoContainer.Mp4, VideoCodec.H264, EncoderPreference.Auto, rtx));
        Assert.Equal("av1_nvenc", FfmpegCommands.SelectVideoEncoder(VideoContainer.Mp4, VideoCodec.Av1, EncoderPreference.Hardware, rtx));
        Assert.Equal("libx264", FfmpegCommands.SelectVideoEncoder(VideoContainer.Mp4, VideoCodec.H264, EncoderPreference.Software, rtx));
    }

    [Fact]
    public async Task Mp4_export_trims_scales_and_keeps_audio()
    {
        if (_ff == null) return;
        var src = await MakeSource();
        var info = await _ff.ProbeAsync(src);
        Assert.Equal((1920, 1080), (info.Width, info.Height));
        Assert.True(info.HasAudio);

        var outPath = Path.Combine(_dir, "out.mp4");
        var progress = new List<double>();
        var opts = new VideoExportOptions { Trim = new TrimRange(TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(3)), Width = 1280, FrameRate = 30, Quality = RecordingQuality.Medium };
        await _ff.RunAsync(FfmpegCommands.ExportVideo(src, outPath, opts, EncoderSupport.SoftwareOnly, true), opts.Trim.Duration, new Progress<double>(progress.Add));
        var o = await _ff.ProbeAsync(outPath);
        Assert.Equal(1280, o.Width); Assert.Equal(720, o.Height);
        Assert.InRange(o.Duration.TotalSeconds, 1.9, 2.15);
        Assert.InRange(o.FrameRate, 29.9, 30.1);
        Assert.True(o.HasAudio);
        Assert.Equal("h264", o.VideoCodec);
    }

    /// <summary>Recordings made with "separate audio tracks" carry mic and system audio as two streams; exports must keep both.</summary>
    [Fact]
    public async Task Export_keeps_both_audio_tracks_of_a_two_track_recording()
    {
        if (_ff == null) return;
        var src = Path.Combine(_dir, "two-tracks.mp4");
        await _ff.RunAsync(new List<string>
        {
            "-hide_banner", "-y", "-loglevel", "error",
            "-f", "lavfi", "-i", "testsrc2=size=640x360:rate=30:duration=3",
            "-f", "lavfi", "-i", "sine=frequency=440:sample_rate=48000:duration=3",
            "-f", "lavfi", "-i", "sine=frequency=880:sample_rate=48000:duration=3",
            "-map", "0:v", "-map", "1:a", "-map", "2:a", "-c:v", "libx264", "-preset", "ultrafast", "-pix_fmt", "yuv420p", "-c:a", "aac", src,
        });
        Assert.Equal(2, (await _ff.ProbeAsync(src)).AudioStreams);
        var outPath = Path.Combine(_dir, "two-tracks-trimmed.mp4");
        var opts = new VideoExportOptions { Trim = new TrimRange(TimeSpan.FromSeconds(0.5), TimeSpan.FromSeconds(2.5)) };
        await _ff.RunAsync(FfmpegCommands.ExportVideo(src, outPath, opts, EncoderSupport.SoftwareOnly, true));
        var o = await _ff.ProbeAsync(outPath);
        Assert.Equal(2, o.AudioStreams);
        Assert.InRange(o.Duration.TotalSeconds, 1.9, 2.15);
    }

    [Fact]
    public async Task WebM_export_uses_vp9_and_opus()
    {
        if (_ff == null) return;
        var src = await MakeSource(2);
        var outPath = Path.Combine(_dir, "out.webm");
        var opts = new VideoExportOptions { Container = VideoContainer.WebM, Width = 640, Quality = RecordingQuality.Low };
        await _ff.RunAsync(FfmpegCommands.ExportVideo(src, outPath, opts, EncoderSupport.SoftwareOnly, true));
        var o = await _ff.ProbeAsync(outPath);
        Assert.Equal("vp9", o.VideoCodec);
        Assert.Equal(640, o.Width);
        Assert.True(o.HasAudio);
        var (_, json, _) = await FfmpegRunner.CaptureAsync(_ff.FfprobePath, new[] { "-v", "error", "-show_entries", "stream=codec_name", "-of", "csv=p=0", outPath });
        Assert.Contains("opus", json);
    }

    [Fact]
    public async Task Speed_change_shortens_video_and_audio_together()
    {
        if (_ff == null) return;
        var src = await MakeSource(4);
        var outPath = Path.Combine(_dir, "fast.mp4");
        var opts = new VideoExportOptions { Speed = 2, Width = 640, Quality = RecordingQuality.Low };
        await _ff.RunAsync(FfmpegCommands.ExportVideo(src, outPath, opts, EncoderSupport.SoftwareOnly, true));
        var o = await _ff.ProbeAsync(outPath);
        Assert.InRange(o.Duration.TotalSeconds, 1.9, 2.15);
    }

    [Fact]
    public async Task Gif_export_respects_fps_width_loop_and_palette()
    {
        if (_ff == null) return;
        var src = await MakeSource(3, audio: false);
        var gif = Path.Combine(_dir, "out.gif");
        var o = new GifExportOptions { FrameRate = 10, Width = 480, Colors = 64, Trim = new TrimRange(TimeSpan.Zero, TimeSpan.FromSeconds(2)) };
        await _ff.RunAsync(FfmpegCommands.ExportGif(src, gif, o));
        var bytes = File.ReadAllBytes(gif);
        Assert.Equal("GIF89a", System.Text.Encoding.ASCII.GetString(bytes, 0, 6));
        Assert.Equal(480, BitConverter.ToUInt16(bytes, 6));
        Assert.Equal(270, BitConverter.ToUInt16(bytes, 8));
        var (ok, output) = Tools.Run("python3", $"-c \"from PIL import Image; im=Image.open(r'{gif}'); print(im.n_frames, im.info.get('loop'), len(im.getpalette())//3)\"");
        if (ok)
        {
            var parts = output.Trim().Split(' ');
            Assert.InRange(int.Parse(parts[0]), 19, 21);   // 2 s at 10 fps
            Assert.Equal("0", parts[1]);                    // loops forever
            Assert.True(int.Parse(parts[2]) <= 256);
        }
    }

    [Fact]
    public async Task Gif_size_estimate_is_close_to_the_real_size()
    {
        if (_ff == null) return;
        var src = await MakeSource(12, audio: false);
        var o = GifPresets.ToOptions(GifPresets.Find("Discord")!, 1920);
        var estimate = await GifSizeEstimator.EstimateAsync(_ff, src, o, TimeSpan.FromSeconds(12), Path.Combine(_dir, "est"));
        Assert.False(estimate.IsExact);
        var gif = Path.Combine(_dir, "full.gif");
        await _ff.RunAsync(FfmpegCommands.ExportGif(src, gif, o));
        double actual = new FileInfo(gif).Length;
        Assert.InRange(estimate.Bytes / actual, 0.75, 1.33);

        var shortSrc = await MakeSource(1.5, audio: false);
        var exact = await GifSizeEstimator.EstimateAsync(_ff, shortSrc, o, TimeSpan.FromSeconds(1.5), Path.Combine(_dir, "est"));
        Assert.True(exact.IsExact);
    }

    [Fact]
    public void Fit_planner_reduces_settings_to_meet_a_target()
    {
        var o = new GifExportOptions { FrameRate = 20, Width = 1280, Colors = 256 };
        var s = GifFitPlanner.Suggest(o, 1920, 40 * GifPresets.MB, 8 * GifPresets.MB);
        Assert.True(s.PredictedBytes <= 8 * GifPresets.MB);
        Assert.True(s.Options.FrameRate < 20 || s.Options.Width < 1280);
        Assert.False(string.IsNullOrWhiteSpace(s.Explanation));
        var unchanged = GifFitPlanner.Suggest(o, 1920, 5 * GifPresets.MB, 8 * GifPresets.MB);
        Assert.Equal(o, unchanged.Options);
    }

    [Fact]
    public async Task Separate_audio_tracks_are_muxed_with_their_start_offsets()
    {
        if (_ff == null) return;
        // Video: black, with a white flash from 1.0 s. Mic track starts 0.5 s late and beeps at 0.5 s of its own time (1.0 s overall).
        var video = Path.Combine(_dir, "v.mp4");
        await _ff.RunAsync(new[] { "-hide_banner", "-y", "-loglevel", "error", "-f", "lavfi", "-i", "color=black:size=320x240:rate=30:duration=3",
            "-vf", "drawbox=enable='gte(t,1)':color=white:t=fill", "-c:v", "libx264", "-preset", "ultrafast", "-pix_fmt", "yuv420p", video });
        var mic = Path.Combine(_dir, "mic.wav");
        await _ff.RunAsync(new[] { "-hide_banner", "-y", "-loglevel", "error", "-f", "lavfi", "-i", "aevalsrc='if(gte(t,0.5),sin(2*PI*1000*t),0)':s=48000:d=2.5", mic });
        var sys = Path.Combine(_dir, "sys.wav");
        await _ff.RunAsync(new[] { "-hide_banner", "-y", "-loglevel", "error", "-f", "lavfi", "-i", "anullsrc=r=48000:cl=stereo", "-t", "3", sys });

        var outPath = Path.Combine(_dir, "muxed.mp4");
        await _ff.RunAsync(FfmpegCommands.MuxAudio(video, new[] { (sys, TimeSpan.Zero), (mic, TimeSpan.FromSeconds(0.5)) }, outPath, mix: false));
        var info = await _ff.ProbeAsync(outPath);
        Assert.Equal(2, info.AudioStreams);

        // Find when the beep starts in the mic track of the output.
        var (_, _, err) = await FfmpegRunner.CaptureAsync(_ff.FfmpegPath, new[] { "-hide_banner", "-i", outPath, "-map", "0:a:1", "-af", "silencedetect=n=-30dB:d=0.2", "-f", "null", "-" });
        var m = System.Text.RegularExpressions.Regex.Match(err, @"silence_end: ([\d.]+)");
        Assert.True(m.Success, err);
        double beep = double.Parse(m.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture);
        Assert.InRange(beep, 0.95, 1.06);

        // And the mixed version keeps the same alignment in one track.
        var mixed = Path.Combine(_dir, "mixed.mp4");
        await _ff.RunAsync(FfmpegCommands.MuxAudio(video, new[] { (sys, TimeSpan.Zero), (mic, TimeSpan.FromSeconds(0.5)) }, mixed, mix: true));
        Assert.Equal(1, (await _ff.ProbeAsync(mixed)).AudioStreams);
    }

    [Fact]
    public async Task Trim_copy_concat_thumbnail_and_cancellation()
    {
        if (_ff == null) return;
        var src = await MakeSource(4);
        var a = Path.Combine(_dir, "a.mp4"); var b = Path.Combine(_dir, "b.mp4");
        await _ff.RunAsync(FfmpegCommands.TrimCopy(src, a, new TrimRange(TimeSpan.Zero, TimeSpan.FromSeconds(2))));
        await _ff.RunAsync(FfmpegCommands.TrimCopy(src, b, new TrimRange(TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(4))));
        var list = Path.Combine(_dir, "list.txt");
        File.WriteAllText(list, FfmpegCommands.BuildConcatList(new[] { a, b }));
        var joined = Path.Combine(_dir, "joined.mp4");
        await _ff.RunAsync(FfmpegCommands.Concat(list, joined));
        Assert.InRange((await _ff.ProbeAsync(joined)).Duration.TotalSeconds, 3.8, 4.2);

        var thumb = Path.Combine(_dir, "thumb.png");
        await _ff.RunAsync(FfmpegCommands.Thumbnail(src, thumb, TimeSpan.FromSeconds(1), 320));
        Assert.Equal((320, 180), Imaging.PngCodec.ReadSize(File.ReadAllBytes(thumb)));

        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(300));
        var slow = await MakeSource(20);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            _ff.RunAsync(FfmpegCommands.ExportVideo(slow, Path.Combine(_dir, "cancel.webm"), new VideoExportOptions { Container = VideoContainer.WebM, Quality = RecordingQuality.Lossless }, EncoderSupport.SoftwareOnly, true), ct: cts.Token));
    }

    [Fact]
    public void Progress_parser_reads_ffmpeg_progress_lines()
    {
        var p = new FfmpegProgressParser(TimeSpan.FromSeconds(10));
        p.Feed("frame=10"); p.Feed("out_time_us=2500000"); p.Feed("speed=3.5x");
        Assert.Equal(0.25, p.Fraction, 3);
        Assert.Equal(3.5, p.Speed, 3);
        p.Feed("progress=end");
        Assert.True(p.Ended);
    }

    [Fact]
    public void Probe_json_is_parsed()
    {
        const string json = """
        {"streams":[{"codec_type":"video","codec_name":"h264","width":2560,"height":1440,"avg_frame_rate":"60000/1001"},
                    {"codec_type":"audio","codec_name":"aac"},{"codec_type":"audio","codec_name":"aac"}],
         "format":{"duration":"12.345","bit_rate":"8000000"}}
        """;
        var m = FfmpegRunner.ParseProbe(json, 1234);
        Assert.Equal((2560, 1440), (m.Width, m.Height));
        Assert.Equal(59.94, m.FrameRate, 2);
        Assert.Equal(2, m.AudioStreams);
        Assert.Equal(12.345, m.Duration.TotalSeconds, 3);
    }
}
