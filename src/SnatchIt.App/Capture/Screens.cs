using System.Runtime.InteropServices;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using SnatchIt.App.Interop;
using SnatchIt.Core.Geometry;
using SnatchIt.Core.Imaging;

namespace SnatchIt.App.Capture;

/// <summary>A display, in physical pixels of the virtual desktop.</summary>
public sealed record MonitorInfo(IntPtr Handle, string DeviceName, RectI Bounds, RectI WorkArea, double Scale, bool IsPrimary)
{
    public int Dpi => (int)Math.Round(Scale * 96);
    public override string ToString() => $"{DeviceName} {Bounds.Width}x{Bounds.Height} @ {Scale * 100:0}%";
}

public static class Screens
{
    public static List<MonitorInfo> All()
    {
        var list = new List<MonitorInfo>();
        Native.EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (IntPtr h, IntPtr _, ref Native.RECT _, IntPtr _) =>
        {
            var mi = new Native.MONITORINFOEX { cbSize = Marshal.SizeOf<Native.MONITORINFOEX>() };
            if (Native.GetMonitorInfo(h, ref mi))
                list.Add(new MonitorInfo(h, mi.szDevice, mi.rcMonitor.ToRectI(), mi.rcWork.ToRectI(), Native.MonitorScale(h), (mi.dwFlags & 1) != 0));
            return true;
        }, IntPtr.Zero);
        return list.OrderBy(m => m.Bounds.X).ThenBy(m => m.Bounds.Y).ToList();
    }

    public static RectI VirtualBounds() => new(
        Native.GetSystemMetrics(Native.SM_XVIRTUALSCREEN), Native.GetSystemMetrics(Native.SM_YVIRTUALSCREEN),
        Native.GetSystemMetrics(Native.SM_CXVIRTUALSCREEN), Native.GetSystemMetrics(Native.SM_CYVIRTUALSCREEN));

    public static MonitorInfo FromPoint(int x, int y)
    {
        var all = All();
        var h = Native.MonitorFromPoint(new Native.POINT(x, y), Native.MONITOR_DEFAULTTONEAREST);
        return all.FirstOrDefault(m => m.Handle == h) ?? all.First(m => m.IsPrimary);
    }

    public static MonitorInfo AtCursor()
    {
        Native.GetCursorPos(out var p);
        return FromPoint(p.X, p.Y);
    }

    public static Native.POINT CursorPosition() { Native.GetCursorPos(out var p); return p; }
}

/// <summary>Fast GDI capture of any area of the desktop (all monitors, native resolution).</summary>
public static class ScreenGrabber
{
    public static PixelBuffer Grab(RectI area, bool includeCursor = false)
    {
        if (area.Width <= 0 || area.Height <= 0) throw new ArgumentException("Empty capture area.");
        IntPtr screenDc = Native.GetDC(IntPtr.Zero);
        IntPtr memDc = Native.CreateCompatibleDC(screenDc);
        var bmi = new Native.BITMAPINFOHEADER
        {
            biSize = Marshal.SizeOf<Native.BITMAPINFOHEADER>(), biWidth = area.Width, biHeight = -area.Height, biPlanes = 1, biBitCount = 32,
        };
        IntPtr hbmp = Native.CreateDIBSection(screenDc, ref bmi, 0, out IntPtr bits, IntPtr.Zero, 0);
        IntPtr old = Native.SelectObject(memDc, hbmp);
        try
        {
            Native.BitBlt(memDc, 0, 0, area.Width, area.Height, screenDc, area.X, area.Y, Native.SRCCOPY | Native.CAPTUREBLT);
            if (includeCursor) DrawCursor(memDc, area.X, area.Y);
            var buffer = new PixelBuffer(area.Width, area.Height);
            Marshal.Copy(bits, buffer.Data, 0, buffer.Data.Length);
            // GDI leaves alpha at 0; screen content is opaque.
            var d = buffer.Data;
            for (int i = 3; i < d.Length; i += 4) d[i] = 255;
            return buffer;
        }
        finally
        {
            Native.SelectObject(memDc, old);
            Native.DeleteObject(hbmp);
            Native.DeleteDC(memDc);
            Native.ReleaseDC(IntPtr.Zero, screenDc);
        }
    }

    public static PixelBuffer GrabVirtualDesktop(bool includeCursor = false) => Grab(Screens.VirtualBounds(), includeCursor);

    public static void DrawCursor(IntPtr hdc, int originX, int originY)
    {
        var ci = new Native.CURSORINFO { cbSize = Marshal.SizeOf<Native.CURSORINFO>() };
        if (!Native.GetCursorInfo(ref ci) || (ci.flags & Native.CURSOR_SHOWING) == 0 || ci.hCursor == IntPtr.Zero) return;
        if (!Native.GetIconInfo(ci.hCursor, out var info)) return;
        try
        {
            Native.DrawIconEx(hdc, ci.ptScreenPos.X - info.xHotspot - originX, ci.ptScreenPos.Y - info.yHotspot - originY, ci.hCursor, 0, 0, 0, IntPtr.Zero, Native.DI_NORMAL);
        }
        finally
        {
            if (info.hbmMask != IntPtr.Zero) Native.DeleteObject(info.hbmMask);
            if (info.hbmColor != IntPtr.Zero) Native.DeleteObject(info.hbmColor);
        }
    }
}

/// <summary>Conversions between Core pixel buffers and WPF bitmaps.</summary>
public static class Bitmaps
{
    public static BitmapSource ToBitmapSource(this PixelBuffer p)
    {
        var bmp = BitmapSource.Create(p.Width, p.Height, 96, 96, PixelFormats.Bgra32, null, p.Data, p.Stride);
        bmp.Freeze();
        return bmp;
    }

    public static WriteableBitmap ToWriteable(this PixelBuffer p)
    {
        var wb = new WriteableBitmap(p.Width, p.Height, 96, 96, PixelFormats.Bgra32, null);
        wb.WritePixels(new System.Windows.Int32Rect(0, 0, p.Width, p.Height), p.Data, p.Stride, 0);
        return wb;
    }

    public static PixelBuffer ToPixelBuffer(this BitmapSource src)
    {
        BitmapSource s = src.Format == PixelFormats.Bgra32 ? src : new FormatConvertedBitmap(src, PixelFormats.Bgra32, null, 0);
        var p = new PixelBuffer(s.PixelWidth, s.PixelHeight);
        s.CopyPixels(p.Data, p.Stride, 0);
        return p;
    }

    public static BitmapSource LoadFile(string path)
    {
        using var fs = File.OpenRead(path);
        var bmp = new BitmapImage();
        bmp.BeginInit();
        bmp.CacheOption = BitmapCacheOption.OnLoad;
        bmp.CreateOptions = BitmapCreateOptions.IgnoreColorProfile | BitmapCreateOptions.PreservePixelFormat;
        bmp.StreamSource = fs;
        bmp.EndInit();
        bmp.Freeze();
        return bmp;
    }

    public static BitmapSource LoadPng(byte[] png)
    {
        using var ms = new MemoryStream(png);
        var dec = new PngBitmapDecoder(ms, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
        var f = dec.Frames[0];
        f.Freeze();
        return f;
    }

    /// <summary>Small JPEG thumbnail for the library grid.</summary>
    /// <summary>Reads the whole file first: an image opened by path can stay locked, and the next save would then fail.</summary>
    public static BitmapImage LoadThumbnail(string path)
    {
        var bi = new BitmapImage();
        bi.BeginInit();
        bi.CacheOption = BitmapCacheOption.OnLoad;
        bi.StreamSource = new MemoryStream(File.ReadAllBytes(path));
        bi.EndInit();
        bi.Freeze();
        return bi;
    }

    public static void SaveThumbnail(BitmapSource src, string path, int maxSize = 360)
    {
        double scale = Math.Min(1.0, (double)maxSize / Math.Max(src.PixelWidth, src.PixelHeight));
        BitmapSource t = scale < 1 ? new TransformedBitmap(src, new ScaleTransform(scale, scale)) : src;
        // Flatten transparency on white so JPEG thumbnails look right.
        var dv = new DrawingVisual();
        using (var dc = dv.RenderOpen())
        {
            dc.DrawRectangle(Brushes.White, null, new System.Windows.Rect(0, 0, t.PixelWidth, t.PixelHeight));
            dc.DrawImage(t, new System.Windows.Rect(0, 0, t.PixelWidth, t.PixelHeight));
        }
        var rtb = new RenderTargetBitmap(t.PixelWidth, t.PixelHeight, 96, 96, PixelFormats.Pbgra32);
        rtb.Render(dv);
        var enc = new JpegBitmapEncoder { QualityLevel = 85 };
        enc.Frames.Add(BitmapFrame.Create(rtb));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using var fs = File.Create(path);
        enc.Save(fs);
    }

    public static void Save(BitmapSource src, string path, Core.Settings.ImageFileFormat format, int jpegQuality)
    {
        BitmapEncoder enc = format switch
        {
            Core.Settings.ImageFileFormat.Jpeg => new JpegBitmapEncoder { QualityLevel = jpegQuality },
            Core.Settings.ImageFileFormat.Bmp => new BmpBitmapEncoder(),
            _ => new PngBitmapEncoder(),
        };
        BitmapSource frame = src;
        if (format != Core.Settings.ImageFileFormat.Png && src.Format != PixelFormats.Bgr24)
            frame = new FormatConvertedBitmap(Flatten(src), PixelFormats.Bgr24, null, 0);
        enc.Frames.Add(BitmapFrame.Create(frame));
        string tmp = path + ".tmp";
        using (var fs = File.Create(tmp)) enc.Save(fs);
        File.Move(tmp, path, true);
    }

    private static BitmapSource Flatten(BitmapSource src)
    {
        var dv = new DrawingVisual();
        using (var dc = dv.RenderOpen())
        {
            dc.DrawRectangle(Brushes.White, null, new System.Windows.Rect(0, 0, src.PixelWidth, src.PixelHeight));
            dc.DrawImage(src, new System.Windows.Rect(0, 0, src.PixelWidth, src.PixelHeight));
        }
        var rtb = new RenderTargetBitmap(src.PixelWidth, src.PixelHeight, 96, 96, PixelFormats.Pbgra32);
        rtb.Render(dv);
        return rtb;
    }

    public static string Extension(Core.Settings.ImageFileFormat f) => f switch
    {
        Core.Settings.ImageFileFormat.Jpeg => ".jpg",
        Core.Settings.ImageFileFormat.Bmp => ".bmp",
        _ => ".png",
    };
}
