using SnatchIt.Core.Media;
using SnatchIt.Core.Settings;
using Xunit;

namespace SnatchIt.Core.Tests;

public class RecordingMathTests
{
    [Fact]
    public void Clock_excludes_paused_time_and_freezes_while_paused()
    {
        var c = new RecordingClock(1000); // 1 tick = 1 ms
        c.Start(10_000);
        Assert.Equal(TimeSpan.FromSeconds(2), c.MediaTime(12_000));
        c.Pause(12_000);
        Assert.Equal(TimeSpan.FromSeconds(2), c.MediaTime(20_000));
        c.Resume(20_000);
        Assert.Equal(TimeSpan.FromSeconds(3), c.MediaTime(21_000));
        c.Pause(21_000); c.Resume(25_000);
        Assert.Equal(TimeSpan.FromSeconds(4), c.MediaTime(26_000));
    }

    [Fact]
    public void Audio_frames_due_tracks_the_clock_and_never_goes_negative()
    {
        Assert.Equal(48000, RecordingMath.AudioFramesDue(TimeSpan.FromSeconds(1), 48000, 0));
        Assert.Equal(480, RecordingMath.AudioFramesDue(TimeSpan.FromSeconds(1.01), 48000, 48000));
        Assert.Equal(0, RecordingMath.AudioFramesDue(TimeSpan.FromSeconds(1), 48000, 50000));
        // Writing exactly what is due for an hour in 20 ms steps ends exactly on the clock.
        long written = 0;
        for (int ms = 20; ms <= 3_600_000; ms += 20) written += RecordingMath.AudioFramesDue(TimeSpan.FromMilliseconds(ms), 48000, written);
        Assert.Equal(3600L * 48000, written);
    }

    [Fact]
    public void Bitrate_scales_with_quality_and_stays_in_range()
    {
        int low = RecordingMath.VideoBitrate(2560, 1440, 60, RecordingQuality.Low, VideoCodec.H264);
        int high = RecordingMath.VideoBitrate(2560, 1440, 60, RecordingQuality.High, VideoCodec.H264);
        int hevc = RecordingMath.VideoBitrate(2560, 1440, 60, RecordingQuality.High, VideoCodec.Hevc);
        Assert.True(low < high && hevc < high);
        Assert.InRange(high, 15_000_000, 40_000_000);
        Assert.Equal(1_000_000, RecordingMath.VideoBitrate(16, 16, 5, RecordingQuality.Low, VideoCodec.H264));
        Assert.Equal(160_000_000, RecordingMath.VideoBitrate(7680, 4320, 120, RecordingQuality.Lossless, VideoCodec.H264));
        Assert.Equal((1920, 1080), RecordingMath.EvenSize(1921, 1081));
    }

    [Fact]
    public void Pcm_conversion_clips()
    {
        var dst = new byte[6];
        RecordingMath.FloatToPcm16(new[] { 2f, -2f, 0.5f }, dst);
        Assert.Equal(32767, BitConverter.ToInt16(dst, 0));
        Assert.Equal(-32767, BitConverter.ToInt16(dst, 2));
        Assert.Equal(16384, BitConverter.ToInt16(dst, 4));
    }
}
