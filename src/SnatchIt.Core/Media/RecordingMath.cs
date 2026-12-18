using SnatchIt.Core.Settings;

namespace SnatchIt.Core.Media;

/// <summary>
/// The recording timeline. Everything (video frames and audio samples) is stamped from one
/// monotonic clock (QueryPerformanceCounter on Windows), minus the time spent paused, so audio
/// and video stay in sync by construction rather than by correction afterwards.
/// </summary>
public sealed class RecordingClock
{
    private readonly long _frequency;
    private long _start = -1;
    private long _pausedTotal;
    private long _pausedAt = -1;

    public RecordingClock(long ticksPerSecond) => _frequency = ticksPerSecond;

    public bool IsStarted => _start >= 0;
    public bool IsPaused => _pausedAt >= 0;

    public void Start(long now) { _start = now; _pausedTotal = 0; _pausedAt = -1; }

    public void Pause(long now) { if (IsStarted && !IsPaused) _pausedAt = now; }

    public void Resume(long now)
    {
        if (!IsPaused) return;
        _pausedTotal += now - _pausedAt;
        _pausedAt = -1;
    }

    /// <summary>Recorded (media) time at the given clock reading, excluding pauses. Frozen while paused.</summary>
    public TimeSpan MediaTime(long now)
    {
        if (!IsStarted) return TimeSpan.Zero;
        long effective = (IsPaused ? _pausedAt : now) - _start - _pausedTotal;
        if (effective < 0) effective = 0;
        return TimeSpan.FromTicks((long)(effective * (TimeSpan.TicksPerSecond / (double)_frequency)));
    }
}

public static class RecordingMath
{
    /// <summary>Video encoders need even dimensions (4:2:0 chroma).</summary>
    public static (int Width, int Height) EvenSize(int width, int height) => (Math.Max(2, width & ~1), Math.Max(2, height & ~1));

    /// <summary>Target bitrate in bits per second for screen content.</summary>
    public static int VideoBitrate(int width, int height, int fps, RecordingQuality quality, VideoCodec codec)
    {
        double bitsPerPixel = quality switch
        {
            RecordingQuality.Low => 0.045,
            RecordingQuality.Medium => 0.075,
            RecordingQuality.High => 0.11,
            _ => 0.28,
        };
        // Frame rates above 30 add motion detail but most of each frame repeats.
        double effectiveFps = fps <= 30 ? fps : 30 + (fps - 30) * 0.6;
        double bps = width * (double)height * effectiveFps * bitsPerPixel;
        if (codec is VideoCodec.Hevc or VideoCodec.Av1) bps *= 0.65;
        return (int)Math.Clamp(bps, 1_000_000, 160_000_000);
    }

    /// <summary>
    /// How many audio frames should exist at this media time, minus how many were written.
    /// The mixer writes exactly this many (padding with silence) so audio follows the shared clock.
    /// </summary>
    public static int AudioFramesDue(TimeSpan mediaTime, int sampleRate, long framesWritten)
    {
        long due = (long)Math.Floor(mediaTime.TotalSeconds * sampleRate) - framesWritten;
        return due <= 0 ? 0 : (int)Math.Min(due, sampleRate); // never more than 1 s at once
    }

    /// <summary>Converts float samples to 16-bit PCM with clipping.</summary>
    public static void FloatToPcm16(ReadOnlySpan<float> src, Span<byte> dst)
    {
        for (int i = 0; i < src.Length; i++)
        {
            float f = src[i];
            if (f > 1f) f = 1f; else if (f < -1f) f = -1f;
            short s = (short)Math.Round(f * 32767f);
            dst[i * 2] = (byte)s;
            dst[i * 2 + 1] = (byte)(s >> 8);
        }
    }

    /// <summary>Formats an elapsed time for the recording control bar.</summary>
    public static string FormatElapsed(TimeSpan t) => t.TotalHours >= 1 ? t.ToString(@"h\:mm\:ss") : t.ToString(@"mm\:ss");
}
