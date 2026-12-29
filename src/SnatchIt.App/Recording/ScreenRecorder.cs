using SnatchIt.App.Capture;
using SnatchIt.App.Interop;
using SnatchIt.App.Shell;
using SnatchIt.Core.Geometry;
using SnatchIt.Core.Media;
using SnatchIt.Core.Settings;
using Vortice.Direct3D11;
using Vortice.DXGI;
using Windows.Graphics.Capture;
using Windows.Graphics.DirectX;
using Windows.Graphics.DirectX.Direct3D11;

namespace SnatchIt.App.Recording;

/// <summary>What to record: a fixed screen area, or an area that follows a window as it moves.</summary>
public sealed record RecordTarget(RectI Bounds, IntPtr FollowWindow, bool Microphone, bool SystemAudio);

/// <summary>
/// Records the screen with Windows.Graphics.Capture. Each monitor that the target can touch gets its
/// own capture session; a pacing thread composes the target rectangle from the latest frame of each
/// monitor (so areas spanning monitors with different scaling work, in physical pixels) and passes the
/// texture to the encoder at a steady frame rate. SnatchIt's own border and control bar are excluded
/// from capture by Windows (WDA_EXCLUDEFROMCAPTURE); the pointer highlight and click rings are not, so
/// they appear in the video.
/// </summary>
public sealed class ScreenRecorder : IDisposable
{
    private sealed class MonitorSource : IDisposable
    {
        public required MonitorInfo Monitor;
        public required GraphicsCaptureItem Item;
        public required Direct3D11CaptureFramePool Pool;
        public required GraphicsCaptureSession Session;
        public ID3D11Texture2D? Latest;   // copy of the newest frame, same size as the monitor
        public Windows.Graphics.SizeInt32 Size;
        public bool HasFrame;

        private bool _sessionClosed;

        public void CloseSession()
        {
            if (_sessionClosed) return;
            try { Session.Dispose(); _sessionClosed = true; }
            catch (Exception ex) { Log.Error("Closing the screen capture session", ex); }
        }

        public void Dispose()
        {
            CloseSession();
            try { Pool.Dispose(); } catch (Exception ex) { Log.Error("Releasing the frame pool", ex); }
            Latest?.Dispose();
        }
    }

    private readonly RecordTarget _target;
    private readonly RecordingSettings _settings;
    private readonly ID3D11Device _device;
    private readonly IDirect3DDevice _winrtDevice;
    private readonly List<MonitorSource> _sources = new();
    private readonly object _gpuLock = new();
    private readonly RecordingClock _clock = new(Native.QpcFrequency);
    private readonly int _fps;
    private readonly int _width, _height;
    private MediaWriter? _writer;
    private AudioMixer? _mixer;
    private Thread? _pacer;
    private volatile bool _running;
    private RectI _lastRect;
    private long _framesWritten, _framesDropped;

    public string OutputPath { get; }
    public bool IsPaused => _clock.IsPaused;
    public TimeSpan Elapsed => _clock.MediaTime(Native.QpcNow());
    public WriterInfo? Writer => _writer?.Info;
    public IReadOnlyList<string> AudioProblems { get; private set; } = Array.Empty<string>();
    public IReadOnlyList<AudioSource> AudioSources => _mixer?.Sources ?? (IReadOnlyList<AudioSource>)Array.Empty<AudioSource>();
    public (int Width, int Height) Size => (_width, _height);
    /// <summary>The area being recorded now, in physical screen pixels (moves when following a window).</summary>
    public RectI CurrentArea => _lastRect;

    /// <summary>Raised (on the pacing thread) if recording fails part-way, e.g. the GPU was reset.</summary>
    public event Action<Exception>? Failed;

    public ScreenRecorder(RecordTarget target, RecordingSettings settings, string outputPath)
    {
        _target = target;
        _settings = settings;
        OutputPath = outputPath;
        _fps = Math.Clamp(settings.FrameRate, 5, 240);
        (_width, _height) = RecordingMath.EvenSize(target.Bounds.Width, target.Bounds.Height);
        _lastRect = new RectI(target.Bounds.X, target.Bounds.Y, _width, _height);
        _device = D3D.CreateDevice();
        _winrtDevice = D3D.CreateWinRTDevice(_device);
    }

    public void Start()
    {
        if (!GraphicsCaptureSession.IsSupported()) throw new NotSupportedException("Screen recording needs Windows 10 version 1903 or later.");

        // A window-following recording can wander onto any monitor; a fixed area needs only those it overlaps.
        var monitors = Screens.All().Where(m => _target.FollowWindow != IntPtr.Zero || m.Bounds.IntersectsWith(_lastRect)).ToList();
        if (monitors.Count == 0) monitors = new() { Screens.FromPoint(_lastRect.X, _lastRect.Y) };
        foreach (var m in monitors) _sources.Add(OpenMonitor(m));

        // Audio first, so a missing device is known before the writer fixes the track count.
        var audio = new List<AudioSource>();
        var problems = new List<string>();
        if (_target.SystemAudio)
        {
            var s = AudioSource.CreateLoopback(_settings.SystemAudioDeviceId, _settings.SystemAudioVolume);
            if (s != null) audio.Add(s); else problems.Add("system audio");
        }
        if (_target.Microphone)
        {
            var s = AudioSource.CreateMicrophone(_settings.MicrophoneDeviceId, _settings.MicrophoneVolume);
            if (s != null) audio.Add(s); else problems.Add("microphone");
        }
        AudioProblems = problems;
        _mixer = new AudioMixer(audio, _settings.SeparateAudioTracks, _clock, (t, pcm, n, time) => _writer?.WriteAudio(t, pcm, n, time));
        _writer = MediaWriter.Create(OutputPath, _device, _width, _height, _fps, _settings, _mixer.TrackCount);

        foreach (var s in _sources) s.Session.StartCapture();
        Native.timeBeginPeriod(1);
        _running = true;
        _clock.Start(Native.QpcNow());
        _mixer.Start();
        _pacer = new Thread(PaceLoop) { IsBackground = true, Name = "SnatchIt recorder", Priority = ThreadPriority.Highest };
        _pacer.Start();
    }

    private MonitorSource OpenMonitor(MonitorInfo m)
    {
        var item = D3D.ItemForMonitor(m.Handle);
        var pool = Direct3D11CaptureFramePool.CreateFreeThreaded(_winrtDevice, DirectXPixelFormat.B8G8R8A8UIntNormalized, 2, item.Size);
        var session = pool.CreateCaptureSession(item);
        session.IsCursorCaptureEnabled = _settings.ShowCursor;
        try { session.IsBorderRequired = false; } catch { /* older Windows: the yellow border stays */ }
        var src = new MonitorSource { Monitor = m, Item = item, Pool = pool, Session = session, Size = item.Size };
        pool.FrameArrived += (p, _) => OnFrame(src, p);
        return src;
    }

    private void OnFrame(MonitorSource src, Direct3D11CaptureFramePool pool)
    {
        try
        {
            using var frame = pool.TryGetNextFrame();
            if (frame == null) return;
            var size = frame.ContentSize;
            lock (_gpuLock)
            {
                if (size.Width != src.Size.Width || size.Height != src.Size.Height || src.Latest == null)
                {
                    // Resolution changed (or first frame): resize our copy and the pool.
                    src.Size = size;
                    src.Latest?.Dispose();
                    src.Latest = _device.CreateTexture2D(new Texture2DDescription
                    {
                        Width = (uint)size.Width, Height = (uint)size.Height, MipLevels = 1, ArraySize = 1, Format = Format.B8G8R8A8_UNorm,
                        SampleDescription = new SampleDescription(1, 0), Usage = ResourceUsage.Default, BindFlags = BindFlags.ShaderResource,
                    });
                    pool.Recreate(_winrtDevice, DirectXPixelFormat.B8G8R8A8UIntNormalized, 2, size);
                }
                using var tex = D3D.TextureFromSurface(frame.Surface);
                var d = tex.Description;
                uint w = Math.Min(d.Width, (uint)size.Width), h = Math.Min(d.Height, (uint)size.Height);
                _device.ImmediateContext.CopySubresourceRegion(src.Latest, 0, 0, 0, 0, tex, 0, new Vortice.Mathematics.Box(0, 0, 0, (int)w, (int)h, 1));
                src.HasFrame = true;
            }
        }
        catch (Exception ex) { Log.Error("Frame arrived", ex); }
    }

    private void PaceLoop()
    {
        long period = Native.QpcFrequency / _fps;
        long next = Native.QpcNow();
        try
        {
            while (_running)
            {
                long now = Native.QpcNow();
                if (now < next)
                {
                    long waitMs = (next - now) * 1000 / Native.QpcFrequency;
                    if (waitMs > 1) Thread.Sleep((int)waitMs - 1); else Thread.SpinWait(200);
                    continue;
                }
                // If the encoder stalled, skip missed slots instead of bursting; timestamps stay real-time.
                long behind = (now - next) / period;
                if (behind > 0) { _framesDropped += behind; next += behind * period; }
                next += period;
                if (_clock.IsPaused) continue;
                ComposeAndWrite(_clock.MediaTime(now));
            }
        }
        catch (Exception ex)
        {
            Log.Error("Recording stopped unexpectedly", ex);
            _running = false;
            Failed?.Invoke(ex);
        }
    }

    private void ComposeAndWrite(TimeSpan mediaTime)
    {
        var rect = CurrentRect();
        ID3D11Texture2D output;
        lock (_gpuLock)
        {
            if (!_sources.Any(s => s.HasFrame)) return; // nothing captured yet
            output = _device.CreateTexture2D(new Texture2DDescription
            {
                Width = (uint)_width, Height = (uint)_height, MipLevels = 1, ArraySize = 1, Format = Format.B8G8R8A8_UNorm,
                SampleDescription = new SampleDescription(1, 0), Usage = ResourceUsage.Default,
                BindFlags = BindFlags.RenderTarget | BindFlags.ShaderResource,
            });
            var ctx = _device.ImmediateContext;
            var parts = new List<(MonitorSource Source, RectI Part, RectI Mon)>();
            long coveredArea = 0;
            foreach (var s in _sources)
            {
                if (!s.HasFrame || s.Latest == null) continue;
                var mon = new RectI(s.Monitor.Bounds.X, s.Monitor.Bounds.Y, s.Size.Width, s.Size.Height);
                var part = rect.Intersect(mon);
                if (part.Width <= 0 || part.Height <= 0) continue;
                coveredArea += (long)part.Width * part.Height;
                parts.Add((s, part, mon));
            }
            if (coveredArea < (long)_width * _height)
            {
                // Part of the area is off every screen (between monitors of different sizes, or a window dragged
                // partly off-screen): paint it black rather than leaving undefined pixels.
                using var rtv = _device.CreateRenderTargetView(output);
                ctx.ClearRenderTargetView(rtv, new Vortice.Mathematics.Color4(0, 0, 0, 1));
            }
            foreach (var (s, part, mon) in parts)
                ctx.CopySubresourceRegion(output, 0, (uint)(part.X - rect.X), (uint)(part.Y - rect.Y), 0, s.Latest, 0,
                    new Vortice.Mathematics.Box(part.X - mon.X, part.Y - mon.Y, 0, part.Right - mon.X, part.Bottom - mon.Y, 1));
        }
        try
        {
            _writer!.WriteVideo(output, mediaTime.Ticks);
            _framesWritten++;
        }
        finally
        {
            // The sample holds its own reference; ours can go.
            output.Dispose();
        }
    }

    /// <summary>The area to record this frame: fixed, or the followed window's top-left with the original size.</summary>
    private RectI CurrentRect()
    {
        var hwnd = _target.FollowWindow;
        if (hwnd != IntPtr.Zero && Native.IsWindow(hwnd) && !Native.IsIconic(hwnd))
        {
            var r = Native.GetVisibleBounds(hwnd);
            _lastRect = new RectI(r.Left, r.Top, _width, _height);
        }
        return _lastRect;
    }

    public void Pause()
    {
        if (_clock.IsPaused) return;
        _clock.Pause(Native.QpcNow());
        _mixer?.SetPaused(true);
    }

    public void Resume()
    {
        if (!_clock.IsPaused) return;
        _mixer?.SetPaused(false);
        _clock.Resume(Native.QpcNow());
    }

    /// <summary>Stops capturing and finishes the file. Safe to call more than once.</summary>
    public void Stop()
    {
        if (!_running && _writer == null) return;
        _running = false;
        _pacer?.Join(2000);
        foreach (var s in _sources) s.CloseSession();
        _mixer?.Stop();
        try { _writer?.Finish(); }
        finally
        {
            _writer?.Dispose();
            _writer = null;
            Native.timeEndPeriod(1);
            Log.Info($"Recording finished: {_framesWritten} frames written, {_framesDropped} slots skipped");
        }
    }

    public long FramesDropped => _framesDropped;
    public long FramesWritten => _framesWritten;

    public void Dispose()
    {
        try { Stop(); } catch (Exception ex) { Log.Error("Stopping recorder", ex); }
        foreach (var s in _sources) s.Dispose();
        _sources.Clear();
        _device.Dispose();
    }
}
