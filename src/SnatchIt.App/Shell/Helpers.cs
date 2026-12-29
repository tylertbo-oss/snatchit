using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using SnatchIt.Core.Imaging;

namespace SnatchIt.App.Shell;

/// <summary>
/// A background STA thread with its own dispatcher, for WPF imaging work (encoding, thumbnails)
/// that should not block the UI thread.
/// </summary>
public static class StaWorker
{
    private static readonly Lazy<Dispatcher> Worker = new(() =>
    {
        Dispatcher? d = null;
        using var ready = new ManualResetEventSlim();
        var t = new Thread(() =>
        {
            d = Dispatcher.CurrentDispatcher;
            ready.Set();
            Dispatcher.Run();
        })
        { IsBackground = true, Name = "SnatchIt imaging", Priority = ThreadPriority.BelowNormal };
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
        ready.Wait();
        return d!;
    });

    public static Task<T> RunAsync<T>(Func<T> work) => Worker.Value.InvokeAsync(work).Task;

    public static Task RunAsync(Action work) => Worker.Value.InvokeAsync(work).Task;

    public static void Shutdown()
    {
        if (Worker.IsValueCreated) Worker.Value.BeginInvokeShutdown(DispatcherPriority.Normal);
    }
}

public static class ClipboardHelper
{
    /// <summary>Puts an image on the clipboard as both a bitmap and PNG (PNG keeps transparency in apps that read it).</summary>
    public static void SetImage(BitmapSource bitmap, PixelBuffer? pixels = null)
    {
        var data = new DataObject();
        data.SetImage(bitmap);
        try
        {
            var png = pixels != null ? PngCodec.Encode(pixels, System.IO.Compression.CompressionLevel.Fastest) : EncodePng(bitmap);
            data.SetData("PNG", new MemoryStream(png), false);
        }
        catch (Exception ex) { Log.Error("PNG clipboard format", ex); }
        Retry(() => Clipboard.SetDataObject(data, true));
    }

    public static void SetText(string text) => Retry(() => Clipboard.SetDataObject(new DataObject(DataFormats.UnicodeText, text), true));

    public static void SetFiles(IEnumerable<string> paths)
    {
        var list = new System.Collections.Specialized.StringCollection();
        list.AddRange(paths.ToArray());
        Retry(() => Clipboard.SetFileDropList(list));
    }

    private static byte[] EncodePng(BitmapSource bmp)
    {
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(bmp));
        using var ms = new MemoryStream();
        enc.Save(ms);
        return ms.ToArray();
    }

    /// <summary>Another program may hold the clipboard for a moment; try a few times.</summary>
    private static void Retry(Action a)
    {
        for (int i = 0; ; i++)
        {
            try { a(); return; }
            catch (COMException) when (i < 8) { Thread.Sleep(40); }
            catch (ExternalException ex) when (i < 8) { _ = ex; Thread.Sleep(40); }
        }
    }
}

/// <summary>A short camera-shutter click, generated in code (no sound files to ship).</summary>
public static class ShutterSound
{
    private static byte[]? _wav;

    public static void Play()
    {
        try
        {
            _wav ??= Build();
            var player = new System.Media.SoundPlayer(new MemoryStream(_wav));
            player.Play();
        }
        catch (Exception ex) { Log.Error("Sound", ex); }
    }

    private static byte[] Build()
    {
        const int rate = 44100;
        int samples = rate * 90 / 1000;
        var rnd = new Random(42);
        var pcm = new short[samples];
        for (int i = 0; i < samples; i++)
        {
            double t = (double)i / rate;
            // Two quick filtered-noise clicks: shutter open and close.
            double env = Math.Exp(-t * 140) + 0.6 * (t > 0.045 ? Math.Exp(-(t - 0.045) * 160) : 0);
            double noise = rnd.NextDouble() * 2 - 1;
            double tone = Math.Sin(2 * Math.PI * 1800 * t) * 0.25;
            pcm[i] = (short)(Math.Clamp((noise * 0.55 + tone) * env * 0.35, -1, 1) * short.MaxValue);
        }
        using var ms = new MemoryStream();
        using var w = new BinaryWriter(ms);
        int dataBytes = samples * 2;
        w.Write("RIFF"u8); w.Write(36 + dataBytes); w.Write("WAVE"u8);
        w.Write("fmt "u8); w.Write(16); w.Write((short)1); w.Write((short)1); w.Write(rate); w.Write(rate * 2); w.Write((short)2); w.Write((short)16);
        w.Write("data"u8); w.Write(dataBytes);
        foreach (var s in pcm) w.Write(s);
        w.Flush();
        return ms.ToArray();
    }
}

/// <summary>Windows notifications through the tray icon.</summary>
public static class Notifier
{
    public static TrayIcon? Tray { get; set; }

    public static void Info(string title, string text) => Dispatch(() => Tray?.ShowBalloon(title, text));

    public static void Error(string title, string text)
    {
        Log.Info($"Notify error: {title}: {text}");
        Dispatch(() => Tray?.ShowBalloon(title, text, error: true));
    }

    private static void Dispatch(Action a)
    {
        var d = Application.Current?.Dispatcher;
        if (d == null) return;
        if (d.CheckAccess()) a(); else d.BeginInvoke(a);
    }
}
