using System.Runtime.InteropServices;
using System.Windows.Threading;
using SnatchIt.App.Interop;

namespace SnatchIt.App.Shell;

public enum GlobalMouseButton { Left, Right, Middle }

/// <summary>A mouse button press anywhere on the desktop. X/Y are global physical pixels.</summary>
public sealed record GlobalMouseEvent(GlobalMouseButton Button, int X, int Y, long Qpc);

/// <summary>A key press anywhere. Modifiers are read at the moment of the press.</summary>
public sealed record GlobalKeyEvent(int VirtualKey, bool Ctrl, bool Alt, bool Shift, bool Win, long Qpc);

/// <summary>
/// Low-level (global) mouse and keyboard hooks. Windows calls these on the installing thread's message
/// loop and drops hooks that take too long, so the callback only records the event and posts it to the
/// dispatcher. Hooks are reference-counted: recording click indicators and the instruction builder can
/// both listen at once. Nothing is logged or stored by the hook itself.
/// </summary>
public static class InputHook
{
    private static IntPtr _mouseHook, _keyHook;
    private static Native.LowLevelProc? _mouseProc, _keyProc; // kept alive: the delegates must not be collected
    private static int _mouseUsers, _keyUsers;
    private static Dispatcher? _dispatcher;

    public static event Action<GlobalMouseEvent>? MouseDown;
    public static event Action<GlobalKeyEvent>? KeyDown;

    /// <summary>Raised on the hook thread for every mouse move (cheap handlers only).</summary>
    public static event Action<int, int>? MouseMoveRaw;

    public static IDisposable ListenMouse()
    {
        EnsureDispatcher();
        if (_mouseUsers++ == 0)
        {
            _mouseProc = MouseProc;
            _mouseHook = Native.SetWindowsHookEx(Native.WH_MOUSE_LL, _mouseProc, Native.GetModuleHandle(null), 0);
            if (_mouseHook == IntPtr.Zero) Log.Error("Mouse hook failed: " + Marshal.GetLastWin32Error());
        }
        return new Release(() =>
        {
            if (--_mouseUsers == 0 && _mouseHook != IntPtr.Zero) { Native.UnhookWindowsHookEx(_mouseHook); _mouseHook = IntPtr.Zero; }
        });
    }

    public static IDisposable ListenKeyboard()
    {
        EnsureDispatcher();
        if (_keyUsers++ == 0)
        {
            _keyProc = KeyProc;
            _keyHook = Native.SetWindowsHookEx(Native.WH_KEYBOARD_LL, _keyProc, Native.GetModuleHandle(null), 0);
            if (_keyHook == IntPtr.Zero) Log.Error("Keyboard hook failed: " + Marshal.GetLastWin32Error());
        }
        return new Release(() =>
        {
            if (--_keyUsers == 0 && _keyHook != IntPtr.Zero) { Native.UnhookWindowsHookEx(_keyHook); _keyHook = IntPtr.Zero; }
        });
    }

    private static void EnsureDispatcher()
    {
        _dispatcher ??= System.Windows.Application.Current.Dispatcher;
        if (!_dispatcher.CheckAccess()) throw new InvalidOperationException("Install input hooks from the UI thread.");
    }

    private static IntPtr MouseProc(int code, IntPtr wParam, IntPtr lParam)
    {
        if (code >= 0)
        {
            int msg = (int)wParam;
            var data = Marshal.PtrToStructure<Native.MSLLHOOKSTRUCT>(lParam);
            if (msg == Native.WM_MOUSEMOVE) MouseMoveRaw?.Invoke(data.pt.X, data.pt.Y);
            else
            {
                GlobalMouseButton? b = msg switch
                {
                    Native.WM_LBUTTONDOWN => GlobalMouseButton.Left,
                    Native.WM_RBUTTONDOWN => GlobalMouseButton.Right,
                    Native.WM_MBUTTONDOWN => GlobalMouseButton.Middle,
                    _ => null,
                };
                if (b != null && MouseDown != null)
                {
                    var e = new GlobalMouseEvent(b.Value, data.pt.X, data.pt.Y, Native.QpcNow());
                    _dispatcher!.BeginInvoke(DispatcherPriority.Send, () => MouseDown?.Invoke(e));
                }
            }
        }
        return Native.CallNextHookEx(IntPtr.Zero, code, wParam, lParam);
    }

    private static IntPtr KeyProc(int code, IntPtr wParam, IntPtr lParam)
    {
        if (code >= 0 && ((int)wParam == Native.WM_KEYDOWN || (int)wParam == Native.WM_SYSKEYDOWN) && KeyDown != null)
        {
            var data = Marshal.PtrToStructure<Native.KBDLLHOOKSTRUCT>(lParam);
            var e = new GlobalKeyEvent((int)data.vkCode,
                Native.IsKeyDown(0x11), Native.IsKeyDown(0x12), Native.IsKeyDown(0x10), Native.IsKeyDown(0x5B) || Native.IsKeyDown(0x5C), Native.QpcNow());
            _dispatcher!.BeginInvoke(DispatcherPriority.Send, () => KeyDown?.Invoke(e));
        }
        return Native.CallNextHookEx(IntPtr.Zero, code, wParam, lParam);
    }

    private sealed class Release(Action action) : IDisposable
    {
        private Action? _action = action;
        public void Dispose() { _action?.Invoke(); _action = null; }
    }
}
