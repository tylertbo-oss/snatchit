using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using SnatchIt.App.Interop;

namespace SnatchIt.App.Shell;

/// <summary>A hidden window that receives tray, hotkey and broadcast messages.</summary>
public sealed class MessageWindow : IDisposable
{
    private readonly HwndSource _source;
    public IntPtr Handle => _source.Handle;
    public event Func<int, IntPtr, IntPtr, bool>? Message;

    public MessageWindow(string name)
    {
        // A real (but never shown) top-level window, so TaskbarCreated broadcasts reach it.
        var p = new HwndSourceParameters(name) { Width = 0, Height = 0, WindowStyle = 0, ExtendedWindowStyle = Native.WS_EX_TOOLWINDOW };
        _source = new HwndSource(p);
        _source.AddHook(Hook);
    }

    private IntPtr Hook(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (Message != null)
            foreach (Func<int, IntPtr, IntPtr, bool> h in Message.GetInvocationList())
                if (h(msg, wParam, lParam)) { handled = true; break; }
        return IntPtr.Zero;
    }

    public void Dispose() => _source.Dispose();
}

/// <summary>Notification-area icon built on Shell_NotifyIcon (no WinForms dependency).</summary>
public sealed class TrayIcon : IDisposable
{
    private const int CallbackMessage = 0x8000 + 0x51; // WM_APP + n
    private const int NotifyIconVersion4 = 4;
    private readonly MessageWindow _window;
    private readonly int _taskbarCreated;
    private IntPtr _icon;
    private string _tooltip = "SnatchIt";
    private bool _added;

    public ContextMenu? Menu { get; set; }
    public event EventHandler? LeftClick;
    public event EventHandler? DoubleClick;
    public event EventHandler? BalloonClicked;

    public TrayIcon(MessageWindow window, string iconResource)
    {
        _window = window;
        _taskbarCreated = Native.RegisterWindowMessage("TaskbarCreated");
        _window.Message += OnMessage;
        SetIcon(iconResource);
        Add();
    }

    public void SetIcon(string iconResource)
    {
        var old = _icon;
        _icon = IconLoader.Load(iconResource, Native.GetSystemMetrics(49 /*SM_CXSMICON*/));
        if (_added) Modify(Native.NIF_ICON);
        if (old != IntPtr.Zero) Native.DestroyIcon(old);
    }

    public string Tooltip
    {
        get => _tooltip;
        set { _tooltip = value.Length > 127 ? value[..127] : value; if (_added) Modify(Native.NIF_TIP | Native.NIF_SHOWTIP); }
    }

    private Native.NOTIFYICONDATA Data(int flags) => new()
    {
        cbSize = Marshal.SizeOf<Native.NOTIFYICONDATA>(),
        hWnd = _window.Handle,
        uID = 1,
        uFlags = flags,
        uCallbackMessage = CallbackMessage,
        hIcon = _icon,
        szTip = _tooltip,
        szInfo = "",
        szInfoTitle = "",
    };

    private void Add()
    {
        var d = Data(Native.NIF_MESSAGE | Native.NIF_ICON | Native.NIF_TIP | Native.NIF_SHOWTIP);
        _added = Native.Shell_NotifyIcon(Native.NIM_ADD, ref d);
        d.uVersion = NotifyIconVersion4;
        Native.Shell_NotifyIcon(Native.NIM_SETVERSION, ref d);
    }

    private void Modify(int flags)
    {
        var d = Data(flags);
        Native.Shell_NotifyIcon(Native.NIM_MODIFY, ref d);
    }

    /// <summary>Shows a Windows notification from the tray icon.</summary>
    public void ShowBalloon(string title, string text, bool error = false)
    {
        if (!_added) return;
        var d = Data(Native.NIF_INFO);
        d.szInfoTitle = title.Length > 63 ? title[..62] + "\u2026" : title;
        d.szInfo = text.Length > 255 ? text[..254] + "\u2026" : text;
        d.dwInfoFlags = (error ? Native.NIIF_ERROR : Native.NIIF_INFO) | Native.NIIF_NOSOUND;
        if (!Native.Shell_NotifyIcon(Native.NIM_MODIFY, ref d)) Log.Info("Windows could not show a tray notification.");
    }

    private bool OnMessage(int msg, IntPtr wParam, IntPtr lParam)
    {
        if (msg == _taskbarCreated) { _added = false; Add(); return false; }
        if (msg != CallbackMessage) return false;
        int evt = (int)((long)lParam & 0xFFFF);
        switch (evt)
        {
            case Native.NIN_SELECT:
            case Native.NIN_KEYSELECT:
                LeftClick?.Invoke(this, EventArgs.Empty);
                break;
            case Native.WM_LBUTTONDBLCLK:
                DoubleClick?.Invoke(this, EventArgs.Empty);
                break;
            case Native.WM_CONTEXTMENU:
                ShowMenu();
                break;
            case 0x0405: // NIN_BALLOONUSERCLICK
                BalloonClicked?.Invoke(this, EventArgs.Empty);
                break;
        }
        return true;
    }

    private void ShowMenu()
    {
        if (Menu == null) return;
        // The menu only closes on an outside click if our process owns the foreground.
        Native.SetForegroundWindow(_window.Handle);
        Menu.Placement = System.Windows.Controls.Primitives.PlacementMode.MousePoint;
        Menu.IsOpen = true;
        if (PresentationSource.FromVisual(Menu) is HwndSource src) Native.SetForegroundWindow(src.Handle);
    }

    public void Dispose()
    {
        _window.Message -= OnMessage;
        if (_added)
        {
            var d = Data(0);
            Native.Shell_NotifyIcon(Native.NIM_DELETE, ref d);
            _added = false;
        }
        if (_icon != IntPtr.Zero) { Native.DestroyIcon(_icon); _icon = IntPtr.Zero; }
    }
}

/// <summary>Loads .ico files embedded as WPF resources into native HICONs.</summary>
public static class IconLoader
{
    public static IntPtr Load(string resourceName, int size)
    {
        var dir = Path.Combine(AppServices.CacheDirectory, "Icons");
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, Path.GetFileName(resourceName));
        var info = Application.GetResourceStream(new Uri("pack://application:,,,/" + resourceName.TrimStart('/')));
        if (info != null)
        {
            using var s = info.Stream;
            using var ms = new MemoryStream();
            s.CopyTo(ms);
            var bytes = ms.ToArray();
            if (!File.Exists(path) || new FileInfo(path).Length != bytes.Length) File.WriteAllBytes(path, bytes);
        }
        const uint IMAGE_ICON = 1, LR_LOADFROMFILE = 0x10;
        return Native.LoadImage(IntPtr.Zero, path, IMAGE_ICON, size, size, LR_LOADFROMFILE);
    }
}
