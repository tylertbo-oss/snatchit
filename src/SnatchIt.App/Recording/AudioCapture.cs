using NAudio.CoreAudioApi;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;
using SnatchIt.App.Interop;
using SnatchIt.App.Shell;
using SnatchIt.Core.Media;

namespace SnatchIt.App.Recording;

/// <summary>
/// One WASAPI input (microphone, or system audio via loopback) converted to 48 kHz stereo float.
/// Device data lands in a buffer; the mixer pulls from it on the shared recording clock.
/// </summary>
public sealed class AudioSource : IDisposable
{
    public const int SampleRate = 48000;
    public const int Channels = 2;

    private readonly IWaveIn _capture;
    private readonly BufferedWaveProvider _buffer;
    private readonly ISampleProvider _output;
    private readonly VolumeSampleProvider _volume;
    private readonly int _bytesPerMs;
    private bool _discard = true;

    public string Name { get; }
    public float Volume { get; set; }
    public bool Muted { get; set; }
    public Exception? Error { get; private set; }

    private AudioSource(IWaveIn capture, string name, double volume)
    {
        _capture = capture;
        Name = name;
        Volume = (float)volume;
        var fmt = capture.WaveFormat;
        _bytesPerMs = Math.Max(1, fmt.AverageBytesPerSecond / 1000);
        _buffer = new BufferedWaveProvider(fmt)
        {
            ReadFully = true,                      // underruns become silence
            DiscardOnBufferOverflow = true,
            BufferDuration = TimeSpan.FromSeconds(2),
        };
        ISampleProvider s = _buffer.ToSampleProvider();
        if (s.WaveFormat.Channels == 1) s = new MonoToStereoSampleProvider(s);
        else if (s.WaveFormat.Channels > 2) s = new DownmixToStereo(s);
        if (s.WaveFormat.SampleRate != SampleRate) s = new WdlResamplingSampleProvider(s, SampleRate);
        _volume = new VolumeSampleProvider(s);
        _output = _volume;
        capture.DataAvailable += (_, e) => { if (!_discard && e.BytesRecorded > 0) _buffer.AddSamples(e.Buffer, 0, e.BytesRecorded); };
        capture.RecordingStopped += (_, e) => { if (e.Exception != null) { Error = e.Exception; Log.Error($"{Name} audio stopped", e.Exception); } };
    }

    public static AudioSource? CreateMicrophone(string? deviceId, double volume) => Create(deviceId, DataFlow.Capture, volume);

    public static AudioSource? CreateLoopback(string? deviceId, double volume) => Create(deviceId, DataFlow.Render, volume);

    private static AudioSource? Create(string? deviceId, DataFlow flow, double volume)
    {
        try
        {
            using var en = new MMDeviceEnumerator();
            MMDevice? dev = null;
            if (!string.IsNullOrEmpty(deviceId))
            {
                try { dev = en.GetDevice(deviceId); if (dev.State != DeviceState.Active) dev = null; }
                catch (Exception ex)
                {
                    Log.Error("Opening the selected audio device, trying the default", ex);
                    dev = null;
                }
            }
            dev ??= en.GetDefaultAudioEndpoint(flow, flow == DataFlow.Capture ? Role.Communications : Role.Multimedia);
            IWaveIn cap = flow == DataFlow.Capture
                ? new WasapiCapture(dev, useEventSync: true, audioBufferMillisecondsLength: 20)
                : new WasapiLoopbackCapture(dev);
            return new AudioSource(cap, flow == DataFlow.Capture ? "Microphone" : "System audio", volume);
        }
        catch (Exception ex)
        {
            Log.Error($"Opening {(flow == DataFlow.Capture ? "microphone" : "system audio")}", ex);
            return null;
        }
    }

    public void Start() => _capture.StartRecording();

    /// <summary>While discarding, device data is dropped (used while paused) so nothing stale plays after resuming.</summary>
    public void SetDiscard(bool discard)
    {
        _discard = discard;
        if (discard) _buffer.ClearBuffer();
    }

    public TimeSpan Buffered => TimeSpan.FromMilliseconds(_buffer.BufferedBytes / (double)_bytesPerMs);

    /// <summary>Drops the oldest audio when the device runs ahead of the recording clock (clock drift).</summary>
    public void TrimTo(TimeSpan keep)
    {
        var excess = Buffered - keep;
        if (excess <= TimeSpan.FromMilliseconds(5)) return;
        int bytes = (int)(excess.TotalMilliseconds * _bytesPerMs);
        bytes -= bytes % _buffer.WaveFormat.BlockAlign;
        if (bytes <= 0) return;
        var scratch = new byte[bytes];
        _buffer.Read(scratch, 0, bytes);
    }

    /// <summary>Reads exactly <paramref name="frames"/> stereo frames (silence where the device had none).</summary>
    public void Read(float[] dst, int frames)
    {
        _volume.Volume = Muted ? 0 : Volume;
        int needed = frames * Channels, got = 0;
        while (got < needed)
        {
            int n = _output.Read(dst, got, needed - got);
            if (n <= 0) break;
            got += n;
        }
        if (got < needed) Array.Clear(dst, got, needed - got);
    }

    public void Dispose()
    {
        try { _capture.StopRecording(); } catch (Exception ex) { Log.Error("Stopping audio capture", ex); }
        _capture.Dispose();
    }

    /// <summary>Folds 5.1/7.1 down to stereo (ITU-style coefficients) so surround system audio isn't lost.</summary>
    private sealed class DownmixToStereo(ISampleProvider source) : ISampleProvider
    {
        private readonly int _ch = source.WaveFormat.Channels;
        private float[] _scratch = Array.Empty<float>();
        public WaveFormat WaveFormat { get; } = WaveFormat.CreateIeeeFloatWaveFormat(source.WaveFormat.SampleRate, 2);

        public int Read(float[] buffer, int offset, int count)
        {
            int frames = count / 2;
            int need = frames * _ch;
            if (_scratch.Length < need) _scratch = new float[need];
            int got = source.Read(_scratch, 0, need) / _ch;
            for (int f = 0; f < got; f++)
            {
                int i = f * _ch;
                float l = _scratch[i], r = _scratch[i + 1];
                if (_ch >= 3) { l += 0.707f * _scratch[i + 2]; r += 0.707f * _scratch[i + 2]; }   // centre
                for (int c = 4; c + 1 < _ch; c += 2) { l += 0.707f * _scratch[i + c]; r += 0.707f * _scratch[i + c + 1]; } // surrounds (skip LFE)
                buffer[offset + f * 2] = l * 0.6f;
                buffer[offset + f * 2 + 1] = r * 0.6f;
            }
            return got * 2;
        }
    }
}

/// <summary>
/// Pulls audio from each source on the recording clock and hands 16-bit PCM blocks to the writer,
/// either mixed into one track or as one track per source. A short fixed delay lets device buffers
/// fill so reads rarely underrun; the delay is the same for every block, so sync is unaffected.
/// </summary>
public sealed class AudioMixer : IDisposable
{
    private static readonly TimeSpan Delay = TimeSpan.FromMilliseconds(60);
    private static readonly TimeSpan MaxBuffered = TimeSpan.FromMilliseconds(140);

    private readonly List<AudioSource> _sources;
    private readonly bool _separate;
    private readonly RecordingClock _clock;
    private readonly Action<int, byte[], int, long> _write; // (track, pcm, byteCount, startHns)
    private readonly Thread _thread;
    private volatile bool _running;
    private long _framesWritten;

    public int TrackCount => _sources.Count == 0 ? 0 : _separate ? _sources.Count : 1;
    public IReadOnlyList<AudioSource> Sources => _sources;

    internal AudioMixer(List<AudioSource> sources, bool separateTracks, RecordingClock clock, Action<int, byte[], int, long> write)
    {
        _sources = sources;
        _separate = separateTracks && sources.Count > 1;
        _clock = clock;
        _write = write;
        _thread = new Thread(Run) { IsBackground = true, Name = "SnatchIt audio mixer", Priority = ThreadPriority.AboveNormal };
    }

    public void Start()
    {
        foreach (var s in _sources) { s.SetDiscard(false); s.Start(); }
        _running = true;
        _thread.Start();
    }

    public void SetPaused(bool paused) { foreach (var s in _sources) s.SetDiscard(paused); }

    private void Run()
    {
        var mix = new float[AudioSource.SampleRate * AudioSource.Channels];
        var tmp = new float[mix.Length];
        var pcm = new byte[mix.Length * 2];
        while (_running)
        {
            Thread.Sleep(10);
            try { Pump(mix, tmp, pcm, flushAll: false); }
            catch (Exception ex) { Log.Error("Audio mixer", ex); }
        }
    }

    /// <summary>Writes everything due up to the current media time (minus the fixed delay).</summary>
    private void Pump(float[] mix, float[] tmp, byte[] pcm, bool flushAll)
    {
        if ((_clock.IsPaused && !flushAll) || !_clock.IsStarted) return;
        var media = _clock.MediaTime(Native.QpcNow()) - (flushAll ? TimeSpan.Zero : Delay);
        if (media <= TimeSpan.Zero) return;
        int frames = RecordingMath.AudioFramesDue(media, AudioSource.SampleRate, _framesWritten);
        if (frames == 0) return;
        foreach (var s in _sources) s.TrimTo(MaxBuffered);
        long startHns = _framesWritten * 10_000_000L / AudioSource.SampleRate;
        int samples = frames * AudioSource.Channels;
        if (_separate)
        {
            for (int t = 0; t < _sources.Count; t++)
            {
                _sources[t].Read(tmp, frames);
                RecordingMath.FloatToPcm16(tmp.AsSpan(0, samples), pcm);
                _write(t, pcm, samples * 2, startHns);
            }
        }
        else
        {
            Array.Clear(mix, 0, samples);
            foreach (var s in _sources)
            {
                s.Read(tmp, frames);
                for (int i = 0; i < samples; i++) mix[i] += tmp[i];
            }
            RecordingMath.FloatToPcm16(mix.AsSpan(0, samples), pcm);
            _write(0, pcm, samples * 2, startHns);
        }
        _framesWritten += frames;
    }

    /// <summary>Stops the sources and writes the last block so audio runs to the end of the video.</summary>
    public void Stop()
    {
        if (!_running) return;
        _running = false;
        _thread.Join(500);
        try
        {
            var mix = new float[AudioSource.SampleRate * AudioSource.Channels];
            Pump(mix, new float[mix.Length], new byte[mix.Length * 2], flushAll: true);
        }
        catch (Exception ex) { Log.Error("Audio flush", ex); }
        foreach (var s in _sources) s.Dispose();
    }

    public void Dispose() => Stop();
}
