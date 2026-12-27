using SnatchIt.App.Shell;
using SnatchIt.Core.Media;
using SnatchIt.Core.Settings;
using Vortice.Direct3D11;
using Vortice.MediaFoundation;

namespace SnatchIt.App.Recording;

/// <summary>What the writer ended up using, for the log and the "after recording" note.</summary>
public sealed record WriterInfo(VideoCodec Codec, bool Hardware, int Bitrate);

/// <summary>
/// Writes an MP4 with Media Foundation's sink writer. Video frames are GPU textures (BGRA) handed
/// straight to the encoder through a DXGI device manager, so with an NVIDIA card the frames never
/// leave the GPU: the sink writer picks NVIDIA's NVENC encoder (H.264, HEVC or AV1). Audio is
/// 48 kHz 16-bit PCM encoded to AAC. Every sample is stamped from the shared recording clock.
/// </summary>
public sealed class MediaWriter : IDisposable
{
    private static readonly Guid ContainerMpeg4 = new("DC6CD05D-B9D0-40EF-BD35-FA622C1AB28A");
    private static readonly Guid TranscodeContainerType = new("150FF23F-4ABC-478B-AC4F-E1916FBA1CCA");
    private static int _mfStarted;

    // Windows converts HD frames to video colour with BT.709 but leaves the file unlabelled, and FFmpeg (GIFs,
    // exports) then assumes the older BT.601: reds and greens came out visibly off. So say which it is.
    private static readonly Guid YuvMatrix = new("3E23D450-2C75-4D25-A00E-B91670D12327");
    private static readonly Guid VideoPrimaries = new("DBFBE4D7-0740-4EE0-8192-850AB0E21935");
    private static readonly Guid TransferFunction = new("5FB0FCE9-BE5C-4935-A811-EC838F8EED93");
    private static readonly Guid NominalRange = new("C21B8EE5-B956-4071-8DAF-325EDF5CAB11");

    private readonly object _lock = new();
    private IMFSinkWriter? _writer;
    private IMFDXGIDeviceManager? _manager;
    private int _videoStream = -1;
    private readonly List<int> _audioStreams = new();
    private readonly long _frameDuration;
    private bool _finished;
    private long _lastVideoTime = -1;

    public WriterInfo Info { get; }
    public int Width { get; }
    public int Height { get; }

    private MediaWriter(string path, ID3D11Device device, int width, int height, int fps, VideoCodec codec, bool hardware, int bitrate, int audioTracks)
    {
        Width = width; Height = height;
        _frameDuration = 10_000_000L / fps;

        if (Interlocked.Exchange(ref _mfStarted, 1) == 0) MediaFactory.MFStartup().CheckError();

        using var attrs = MediaFactory.MFCreateAttributes(6);
        attrs.Set(SinkWriterAttributeKeys.ReadwriteEnableHardwareTransforms, hardware ? 1u : 0u);
        attrs.Set(SinkWriterAttributeKeys.DisableThrottling, 0u);
        attrs.Set(TranscodeContainerType, ContainerMpeg4);
        if (hardware)
        {
            _manager = MediaFactory.MFCreateDXGIDeviceManager();
            _manager.ResetDevice(device).CheckError();
            attrs.Set(SinkWriterAttributeKeys.D3DManager, _manager);
        }
        _writer = MediaFactory.MFCreateSinkWriterFromURL(path, null, attrs);

        // Video: encoded output type, then the raw BGRA input type.
        using (var outType = MediaFactory.MFCreateMediaType())
        {
            outType.Set(MediaTypeAttributeKeys.MajorType, MediaTypeGuids.Video);
            outType.Set(MediaTypeAttributeKeys.Subtype, SubtypeFor(codec));
            outType.Set(MediaTypeAttributeKeys.AvgBitrate, (uint)bitrate);
            outType.Set(MediaTypeAttributeKeys.InterlaceMode, 2u); // progressive
            outType.Set(MediaTypeAttributeKeys.FrameSize, Pack(width, height));
            outType.Set(MediaTypeAttributeKeys.FrameRate, Pack(fps, 1));
            outType.Set(MediaTypeAttributeKeys.PixelAspectRatio, Pack(1, 1));
            if (codec == VideoCodec.H264) outType.Set(MediaTypeAttributeKeys.Mpeg2Profile, 100u); // High
            outType.Set(YuvMatrix, 1u);        // BT.709
            outType.Set(VideoPrimaries, 2u);   // BT.709
            outType.Set(TransferFunction, 5u); // BT.709
            outType.Set(NominalRange, 2u);     // 16-235
            _videoStream = _writer.AddStream(outType);
        }
        using (var inType = MediaFactory.MFCreateMediaType())
        {
            inType.Set(MediaTypeAttributeKeys.MajorType, MediaTypeGuids.Video);
            inType.Set(MediaTypeAttributeKeys.Subtype, VideoFormatGuids.Argb32);
            inType.Set(MediaTypeAttributeKeys.InterlaceMode, 2u);
            inType.Set(MediaTypeAttributeKeys.FrameSize, Pack(width, height));
            inType.Set(MediaTypeAttributeKeys.FrameRate, Pack(fps, 1));
            inType.Set(MediaTypeAttributeKeys.PixelAspectRatio, Pack(1, 1));
            _writer.SetInputMediaType(_videoStream, inType, null);
        }

        for (int i = 0; i < audioTracks; i++)
        {
            using var aOut = MediaFactory.MFCreateMediaType();
            aOut.Set(MediaTypeAttributeKeys.MajorType, MediaTypeGuids.Audio);
            aOut.Set(MediaTypeAttributeKeys.Subtype, AudioFormatGuids.Aac);
            aOut.Set(MediaTypeAttributeKeys.AudioBitsPerSample, 16u);
            aOut.Set(MediaTypeAttributeKeys.AudioSamplesPerSecond, (uint)AudioSource.SampleRate);
            aOut.Set(MediaTypeAttributeKeys.AudioNumChannels, (uint)AudioSource.Channels);
            aOut.Set(MediaTypeAttributeKeys.AudioAvgBytesPerSecond, 24000u); // 192 kbit/s
            int stream = _writer.AddStream(aOut);
            using var aIn = MediaFactory.MFCreateMediaType();
            aIn.Set(MediaTypeAttributeKeys.MajorType, MediaTypeGuids.Audio);
            aIn.Set(MediaTypeAttributeKeys.Subtype, AudioFormatGuids.Pcm);
            aIn.Set(MediaTypeAttributeKeys.AudioBitsPerSample, 16u);
            aIn.Set(MediaTypeAttributeKeys.AudioSamplesPerSecond, (uint)AudioSource.SampleRate);
            aIn.Set(MediaTypeAttributeKeys.AudioNumChannels, (uint)AudioSource.Channels);
            aIn.Set(MediaTypeAttributeKeys.AudioBlockAlignment, (uint)(AudioSource.Channels * 2));
            aIn.Set(MediaTypeAttributeKeys.AudioAvgBytesPerSecond, (uint)(AudioSource.SampleRate * AudioSource.Channels * 2));
            _writer.SetInputMediaType(stream, aIn, null);
            _audioStreams.Add(stream);
        }

        _writer.BeginWriting();
        Info = new WriterInfo(codec, hardware, bitrate);
    }

    /// <summary>
    /// Opens a writer, falling back step by step: the chosen codec on the GPU, the same codec in software,
    /// then H.264 (which every Windows PC can encode). Returns the first combination Windows accepts.
    /// </summary>
    public static MediaWriter Create(string path, ID3D11Device device, int width, int height, int fps, RecordingSettings s, int audioTracks)
    {
        var attempts = new List<(VideoCodec Codec, bool Hardware)>();
        bool tryHw = s.Encoder != EncoderPreference.Software;
        // A "graphics card only" preference still falls back rather than losing the recording; the log says so.
        if (tryHw) attempts.Add((s.Codec, true));
        if (s.Codec == VideoCodec.H264) attempts.Add((VideoCodec.H264, false));
        if (s.Codec != VideoCodec.H264) { if (tryHw) attempts.Add((VideoCodec.H264, true)); attempts.Add((VideoCodec.H264, false)); }

        // Screens wider than 4096 pixels are past H.264's limit on most encoders; HEVC takes them.
        if (tryHw) attempts.Add((VideoCodec.Hevc, true));
        attempts.Add((VideoCodec.Hevc, false));

        Exception? last = null;
        foreach (var (codec, hw) in attempts.Distinct())
        {
            try
            {
                if (File.Exists(path)) File.Delete(path);
                int bitrate = RecordingMath.VideoBitrate(width, height, fps, s.Quality, codec);
                var w = new MediaWriter(path, device, width, height, fps, codec, hw, bitrate, audioTracks);
                Log.Info($"Recording {width}x{height}@{fps} with {codec} ({(hw ? "hardware" : "software")}), {bitrate / 1000} kbit/s, {audioTracks} audio track(s)");
                return w;
            }
            catch (Exception ex)
            {
                last = ex;
                Log.Error($"Encoder {codec} ({(hw ? "hardware" : "software")}) unavailable", ex);
            }
        }
        throw new InvalidOperationException("Windows couldn't start a video encoder for this size.", last);
    }

    /// <summary>Hands a BGRA texture to the encoder. The texture must not be reused afterwards.</summary>
    public void WriteVideo(ID3D11Texture2D texture, long timeHns)
    {
        lock (_lock)
        {
            if (_writer == null || _finished) return;
            if (timeHns <= _lastVideoTime) timeHns = _lastVideoTime + 1; // strictly increasing
            using var buffer = MediaFactory.MFCreateDXGISurfaceBuffer(typeof(ID3D11Texture2D).GUID, texture, 0, false);
            using (var twoD = buffer.QueryInterface<IMF2DBuffer>())
                buffer.CurrentLength = twoD.ContiguousLength;
            using var sample = MediaFactory.MFCreateSample();
            sample.AddBuffer(buffer);
            sample.SampleTime = timeHns;
            sample.SampleDuration = _frameDuration;
            _writer.WriteSample(_videoStream, sample);
            _lastVideoTime = timeHns;
        }
    }

    public void WriteAudio(int track, byte[] pcm, int count, long timeHns)
    {
        lock (_lock)
        {
            if (_writer == null || _finished || track >= _audioStreams.Count) return;
            using var buffer = MediaFactory.MFCreateMemoryBuffer(count);
            buffer.Lock(out IntPtr ptr, out _, out _);
            try { System.Runtime.InteropServices.Marshal.Copy(pcm, 0, ptr, count); }
            finally { buffer.Unlock(); }
            buffer.CurrentLength = count;
            using var sample = MediaFactory.MFCreateSample();
            sample.AddBuffer(buffer);
            sample.SampleTime = timeHns;
            sample.SampleDuration = count / 4 * 10_000_000L / AudioSource.SampleRate;
            _writer.WriteSample(_audioStreams[track], sample);
        }
    }

    /// <summary>Flushes the encoders and writes the MP4 index. The file is only playable after this.</summary>
    public void Finish()
    {
        lock (_lock)
        {
            if (_writer == null || _finished) return;
            _finished = true;
            _writer.Finalize();
        }
    }

    public void Dispose()
    {
        lock (_lock)
        {
            _writer?.Dispose(); _writer = null;
            _manager?.Dispose(); _manager = null;
        }
    }

    private static ulong Pack(int hi, int lo) => ((ulong)(uint)hi << 32) | (uint)lo;

    /// <summary>Media Foundation subtypes are FOURCC GUIDs: {FOURCC-0000-0010-8000-00AA00389B71}.</summary>
    private static Guid FourCc(string code)
    {
        uint v = (uint)(code[0] | code[1] << 8 | code[2] << 16 | code[3] << 24);
        return new Guid(v, 0x0000, 0x0010, 0x80, 0x00, 0x00, 0xAA, 0x00, 0x38, 0x9B, 0x71);
    }

    private static Guid SubtypeFor(VideoCodec c) => c switch
    {
        VideoCodec.Hevc => FourCc("HEVC"),
        VideoCodec.Av1 => FourCc("AV01"),
        _ => FourCc("H264"),
    };
}
