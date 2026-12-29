using System.Runtime.InteropServices;
using SnatchIt.App.Interop;
using SnatchIt.App.Shell;
using SnatchIt.Core.Geometry;
using SnatchIt.Core.Imaging;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;
using Windows.Graphics.Capture;
using Windows.Graphics.DirectX;
using Windows.Graphics.DirectX.Direct3D11;
using WinRT;

namespace SnatchIt.App.Capture;

[ComImport, Guid("3628E81B-3CAC-4C60-B7F4-23CE0E0C3356"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IGraphicsCaptureItemInterop
{
    IntPtr CreateForWindow([In] IntPtr window, [In] ref Guid iid);
    IntPtr CreateForMonitor([In] IntPtr monitor, [In] ref Guid iid);
}

[ComImport, Guid("A9B3D012-3DF2-4EE3-B8D1-8695F457D3C1"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IDirect3DDxgiInterfaceAccess
{
    IntPtr GetInterface([In] ref Guid iid);
}

/// <summary>Direct3D 11 + Windows.Graphics.Capture plumbing shared by window capture and the recorder.</summary>
public static class D3D
{
    private static readonly Guid GraphicsCaptureItemIid = new("79C3F95B-31F7-4EC2-A464-632EF5D30760");

    [DllImport("d3d11.dll", ExactSpelling = true)]
    private static extern int CreateDirect3D11DeviceFromDXGIDevice(IntPtr dxgiDevice, out IntPtr graphicsDevice);

    public static ID3D11Device CreateDevice()
    {
        var levels = new[] { FeatureLevel.Level_11_1, FeatureLevel.Level_11_0, FeatureLevel.Level_10_1 };
        var flags = DeviceCreationFlags.BgraSupport | DeviceCreationFlags.VideoSupport;
        var hr = D3D11.D3D11CreateDevice(null, DriverType.Hardware, flags, levels, out ID3D11Device? device);
        if (hr.Failure || device == null)
        {
            hr = D3D11.D3D11CreateDevice(null, DriverType.Warp, DeviceCreationFlags.BgraSupport, levels, out device);
            hr.CheckError();
        }
        using (var mt = device!.QueryInterfaceOrNull<ID3D11Multithread>()) mt?.SetMultithreadProtected(true);
        return device!;
    }

    public static IDirect3DDevice CreateWinRTDevice(ID3D11Device device)
    {
        using var dxgi = device.QueryInterface<IDXGIDevice>();
        Marshal.ThrowExceptionForHR(CreateDirect3D11DeviceFromDXGIDevice(dxgi.NativePointer, out IntPtr ptr));
        try { return MarshalInterface<IDirect3DDevice>.FromAbi(ptr); }
        finally { Marshal.Release(ptr); }
    }

    public static ID3D11Texture2D TextureFromSurface(IDirect3DSurface surface)
    {
        var access = surface.As<IDirect3DDxgiInterfaceAccess>();
        var iid = typeof(ID3D11Texture2D).GUID;
        return new ID3D11Texture2D(access.GetInterface(ref iid));
    }

    public static GraphicsCaptureItem ItemForWindow(IntPtr hwnd)
    {
        var interop = ActivationFactory.Get("Windows.Graphics.Capture.GraphicsCaptureItem").AsInterface<IGraphicsCaptureItemInterop>();
        var iid = GraphicsCaptureItemIid;
        var ptr = interop.CreateForWindow(hwnd, ref iid);
        try { return GraphicsCaptureItem.FromAbi(ptr); }
        finally { Marshal.Release(ptr); }
    }

    public static GraphicsCaptureItem ItemForMonitor(IntPtr hmon)
    {
        var interop = ActivationFactory.Get("Windows.Graphics.Capture.GraphicsCaptureItem").AsInterface<IGraphicsCaptureItemInterop>();
        var iid = GraphicsCaptureItemIid;
        var ptr = interop.CreateForMonitor(hmon, ref iid);
        try { return GraphicsCaptureItem.FromAbi(ptr); }
        finally { Marshal.Release(ptr); }
    }

    /// <summary>Copies a GPU texture (or a sub-rectangle) into a CPU pixel buffer.</summary>
    public static PixelBuffer ReadTexture(ID3D11Device device, ID3D11Texture2D texture, RectI? crop = null)
    {
        var desc = texture.Description;
        var r = crop ?? new RectI(0, 0, (int)desc.Width, (int)desc.Height);
        r = r.Intersect(new RectI(0, 0, (int)desc.Width, (int)desc.Height));
        var stagingDesc = new Texture2DDescription
        {
            Width = (uint)r.Width, Height = (uint)r.Height, MipLevels = 1, ArraySize = 1, Format = desc.Format,
            SampleDescription = new SampleDescription(1, 0), Usage = ResourceUsage.Staging, CPUAccessFlags = CpuAccessFlags.Read,
        };
        using var staging = device.CreateTexture2D(stagingDesc);
        var ctx = device.ImmediateContext;
        ctx.CopySubresourceRegion(staging, 0, 0, 0, 0, texture, 0, new Vortice.Mathematics.Box(r.X, r.Y, 0, r.Right, r.Bottom, 1));
        var map = ctx.Map(staging, 0, MapMode.Read);
        try
        {
            var buf = new PixelBuffer(r.Width, r.Height);
            unsafe
            {
                var src = new ReadOnlySpan<byte>((void*)map.DataPointer, (int)(map.RowPitch * (uint)r.Height));
                for (int y = 0; y < r.Height; y++)
                    src.Slice(y * (int)map.RowPitch, r.Width * 4).CopyTo(buf.Row(y));
            }
            return buf;
        }
        finally { ctx.Unmap(staging, 0); }
    }
}

/// <summary>One-shot window capture with Windows.Graphics.Capture (includes covered parts and layered windows).</summary>
public static class WindowGrabber
{
    public static bool IsSupported
    {
        get { try { return GraphicsCaptureSession.IsSupported(); } catch { return false; } }
    }

    public static async Task<PixelBuffer?> CaptureAsync(IntPtr hwnd, bool includeCursor, TimeSpan timeout)
    {
        if (!IsSupported || !Native.IsWindow(hwnd)) return null;
        using var device = D3D.CreateDevice();
        var winrtDevice = D3D.CreateWinRTDevice(device);
        var item = D3D.ItemForWindow(hwnd);
        var size = item.Size;
        if (size.Width <= 0 || size.Height <= 0) return null;
        using var pool = Direct3D11CaptureFramePool.CreateFreeThreaded(winrtDevice, DirectXPixelFormat.B8G8R8A8UIntNormalized, 1, size);
        using var session = pool.CreateCaptureSession(item);
        try { session.IsCursorCaptureEnabled = includeCursor; }
        catch (Exception ex) { Log.Error("Applying cursor visibility to window capture", ex); }
        try { session.IsBorderRequired = false; }
        catch (Exception ex) { Log.Info("Windows kept the capture border: " + ex.GetType().Name); }
        var tcs = new TaskCompletionSource<PixelBuffer>(TaskCreationOptions.RunContinuationsAsynchronously);
        pool.FrameArrived += (p, _) =>
        {
            try
            {
                using var frame = p.TryGetNextFrame();
                if (frame == null || tcs.Task.IsCompleted) return;
                using var tex = D3D.TextureFromSurface(frame.Surface);
                var content = frame.ContentSize;
                tcs.TrySetResult(D3D.ReadTexture(device, tex, new RectI(0, 0, content.Width, content.Height)));
            }
            catch (Exception ex) { tcs.TrySetException(ex); }
        };
        session.StartCapture();
        var done = await Task.WhenAny(tcs.Task, Task.Delay(timeout)).ConfigureAwait(false);
        return done == tcs.Task ? await tcs.Task.ConfigureAwait(false) : null;
    }

    /// <summary>Fallback for windows that WGC cannot capture: PrintWindow with full DWM content.</summary>
    public static PixelBuffer? PrintWindowCapture(IntPtr hwnd)
    {
        if (!Native.GetWindowRect(hwnd, out var wr) || wr.Width <= 0 || wr.Height <= 0) return null;
        IntPtr screenDc = Native.GetDC(IntPtr.Zero);
        IntPtr memDc = Native.CreateCompatibleDC(screenDc);
        var bmi = new Native.BITMAPINFOHEADER { biSize = Marshal.SizeOf<Native.BITMAPINFOHEADER>(), biWidth = wr.Width, biHeight = -wr.Height, biPlanes = 1, biBitCount = 32 };
        IntPtr hbmp = Native.CreateDIBSection(screenDc, ref bmi, 0, out IntPtr bits, IntPtr.Zero, 0);
        IntPtr old = Native.SelectObject(memDc, hbmp);
        try
        {
            if (!Native.PrintWindow(hwnd, memDc, Native.PW_RENDERFULLCONTENT)) return null;
            var buf = new PixelBuffer(wr.Width, wr.Height);
            Marshal.Copy(bits, buf.Data, 0, buf.Data.Length);
            for (int i = 3; i < buf.Data.Length; i += 4) buf.Data[i] = 255;
            // Trim the invisible resize border so the result matches what the user sees.
            var vis = Native.GetVisibleBounds(hwnd);
            var crop = new RectI(vis.Left - wr.Left, vis.Top - wr.Top, vis.Width, vis.Height).Intersect(new RectI(0, 0, wr.Width, wr.Height));
            return crop.Width > 0 && crop.Height > 0 && (crop.Width != wr.Width || crop.Height != wr.Height) ? ImageOps.Crop(buf, crop) : buf;
        }
        finally
        {
            Native.SelectObject(memDc, old);
            Native.DeleteObject(hbmp);
            Native.DeleteDC(memDc);
            Native.ReleaseDC(IntPtr.Zero, screenDc);
        }
    }
}

/// <summary>A top-level window the user can pick in the capture overlay.</summary>
public sealed record WindowInfo(IntPtr Handle, string Title, string? ProcessName, RectI Bounds);

public static class WindowList
{
    private static readonly HashSet<string> IgnoredClasses = new(StringComparer.OrdinalIgnoreCase)
    { "Progman", "WorkerW", "Windows.UI.Core.CoreWindow", "ApplicationFrameInputSinkWindow", "Shell_InputSwitchTopLevelWindow", "XamlExplorerHostIslandWindow" };

    /// <summary>Visible top-level windows in z-order (topmost first), excluding SnatchIt's own windows.</summary>
    public static List<WindowInfo> Visible(IEnumerable<IntPtr>? exclude = null)
    {
        var skip = new HashSet<IntPtr>(exclude ?? Array.Empty<IntPtr>());
        uint ownPid = (uint)Environment.ProcessId;
        var list = new List<WindowInfo>();
        Native.EnumWindows((h, _) =>
        {
            if (skip.Contains(h) || !Native.IsWindowVisible(h) || Native.IsIconic(h) || Native.IsCloaked(h)) return true;
            Native.GetWindowThreadProcessId(h, out uint pid);
            if (pid == ownPid) return true;
            var cls = Native.GetClassNameOf(h);
            if (IgnoredClasses.Contains(cls)) return true;
            var r = Native.GetVisibleBounds(h);
            if (r.Width < 8 || r.Height < 8) return true;
            var title = Native.GetWindowTitle(h);
            if (string.IsNullOrEmpty(title) && cls != "Shell_TrayWnd" && cls != "Shell_SecondaryTrayWnd") return true;
            list.Add(new WindowInfo(h, title, null, r.ToRectI()));
            return true;
        }, IntPtr.Zero);
        return list;
    }

    public static WindowInfo? Describe(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero || !Native.IsWindow(hwnd)) return null;
        var root = Native.GetAncestor(hwnd, Native.GA_ROOT);
        if (root != IntPtr.Zero) hwnd = root;
        return new WindowInfo(hwnd, Native.GetWindowTitle(hwnd), Native.GetProcessName(hwnd), Native.GetVisibleBounds(hwnd).ToRectI());
    }
}
