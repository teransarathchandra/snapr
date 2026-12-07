using System.Runtime.InteropServices;
using System.Windows.Input;
using System.Windows.Threading;
using Snapr.Core.Recording;

namespace Snapr.App.Platform;

public sealed class InputHooksException(string message) : Exception(message);

/// <summary>Global low-level mouse/keyboard hooks for the recording effects (spec parity 21 §4). Callbacks only copy the event and post it to the UI thread; keys are never logged.</summary>
public sealed class InputHooks : IDisposable
{
    readonly Dispatcher _dispatcher = Dispatcher.CurrentDispatcher;
    readonly Native.HookProc? _mouseProc, _keyProc; // kept in fields so the GC can't collect them while hooked
    IntPtr _mouseHook, _keyHook;
    bool _disposed;
    int _movePending, _mx, _my;
    readonly HashSet<int> _held = new(); // hook thread (the UI thread) only

    public event Action<int, int>? Moved;
    public event Action<int, int, MouseButton>? Clicked;
    public event Action<int, KeyMods>? KeyDown;
    public event Action<int>? KeyHeld; // auto-repeat of a key that is already down

    InputHooks(bool mouse, bool keyboard)
    {
        var module = Native.GetModuleHandle(null);
        try
        {
            if (mouse)
            {
                _mouseProc = MouseProc;
                _mouseHook = Native.SetWindowsHookEx(Native.WH_MOUSE_LL, _mouseProc, module, 0);
                if (_mouseHook == IntPtr.Zero) throw new InputHooksException($"Mouse hook failed (error {Marshal.GetLastWin32Error()}).");
            }
            if (keyboard)
            {
                _keyProc = KeyProc;
                _keyHook = Native.SetWindowsHookEx(Native.WH_KEYBOARD_LL, _keyProc, module, 0);
                if (_keyHook == IntPtr.Zero) throw new InputHooksException($"Keyboard hook failed (error {Marshal.GetLastWin32Error()}).");
            }
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    /// <summary>Call on the UI thread; events are raised on it.</summary>
    public static InputHooks Start(bool mouse, bool keyboard) => new(mouse, keyboard);

    IntPtr MouseProc(int nCode, IntPtr wParam, IntPtr lParam)
    {
        try
        {
            if (nCode >= 0)
            {
                var msg = (int)wParam;
                if (msg is Native.WM_MOUSEMOVE or Native.WM_LBUTTONDOWN or Native.WM_RBUTTONDOWN or Native.WM_MBUTTONDOWN)
                {
                    var pt = Marshal.PtrToStructure<Native.MSLLHOOKSTRUCT>(lParam).pt;
                    if (msg == Native.WM_MOUSEMOVE)
                    {
                        _mx = pt.X;
                        _my = pt.Y;
                        if (Interlocked.Exchange(ref _movePending, 1) == 0)
                            _dispatcher.BeginInvoke(() =>
                            {
                                Interlocked.Exchange(ref _movePending, 0);
                                if (!_disposed) Moved?.Invoke(_mx, _my);
                            });
                    }
                    else
                    {
                        var button = msg == Native.WM_LBUTTONDOWN ? MouseButton.Left : msg == Native.WM_RBUTTONDOWN ? MouseButton.Right : MouseButton.Middle;
                        _dispatcher.BeginInvoke(() => { if (!_disposed) Clicked?.Invoke(pt.X, pt.Y, button); });
                    }
                }
            }
        }
        catch { }
        return Native.CallNextHookEx(IntPtr.Zero, nCode, wParam, lParam);
    }

    IntPtr KeyProc(int nCode, IntPtr wParam, IntPtr lParam)
    {
        try
        {
            if (nCode >= 0 && (int)wParam is Native.WM_KEYDOWN or Native.WM_SYSKEYDOWN)
            {
                var vk = Marshal.ReadInt32(lParam); // KBDLLHOOKSTRUCT.vkCode
                if (!_held.Add(vk) && Down(vk))   // Down: a release we never saw (Win+L, UAC) must not mute the key for good
                    _dispatcher.BeginInvoke(() => { if (!_disposed) KeyHeld?.Invoke(vk); });
                else
                {
                    var mods = ReadMods(vk); // here, at key-down time: the snapshot must not go stale while the UI thread queue drains
                    _dispatcher.BeginInvoke(() => { if (!_disposed) KeyDown?.Invoke(vk, mods); });
                }
            }
            else if (nCode >= 0 && (int)wParam is Native.WM_KEYUP or Native.WM_SYSKEYUP)
                _held.Remove(Marshal.ReadInt32(lParam));
        }
        catch { }
        return Native.CallNextHookEx(IntPtr.Zero, nCode, wParam, lParam);
    }

    // GetAsyncKeyState, not GetKeyState: GetKeyState is per-thread and only sees input our own UI thread received, which is stale while another app has focus.
    static bool Down(int vk) => (Native.GetAsyncKeyState(vk) & 0x8000) != 0;

    static KeyMods ReadMods(int vk)
    {
        var m = KeyMods.None;
        if (Down(0x11)) m |= KeyMods.Ctrl;
        if (Down(0x12)) m |= KeyMods.Alt;
        if (Down(0x10)) m |= KeyMods.Shift;
        if (Down(0x5B) || Down(0x5C)) m |= KeyMods.Win;
        if ((m & (KeyMods.Ctrl | KeyMods.Alt)) == (KeyMods.Ctrl | KeyMods.Alt) && TypesCharacter(vk, (m & KeyMods.Shift) != 0)) m |= KeyMods.AltGr;
        return m;
    }

    // shortcut: right Alt on a US layout is reported as plain Alt, no AltGr layout to tell apart.
    static bool TypesCharacter(int vk, bool shift)
    {
        try
        {
            var front = Native.GetForegroundWindow();
            if (front == IntPtr.Zero) return true;   // no window in front: unsure, no badge
            var layout = Native.GetKeyboardLayout(Native.GetWindowThreadProcessId(front, out _));
            var state = new byte[256];
            state[0x11] = state[0x12] = state[0xA2] = state[0xA5] = 0x80;
            if (shift) state[0x10] = 0x80;
            var buf = new char[8];
            // Flag 0x4: don't touch the keyboard state, so dead keys (´ ^) still combine with the next letter.
            var n = Native.ToUnicodeEx((uint)vk, Native.MapVirtualKeyEx((uint)vk, 0, layout), state, buf, buf.Length, 0x4, layout);
            return n < 0 || n > 0 && !char.IsControl(buf[0]);
        }
        catch { return true; } // unsure: no badge
    }

    public void Dispose()
    {
        _disposed = true;
        if (_mouseHook != IntPtr.Zero) Native.UnhookWindowsHookEx(_mouseHook);
        if (_keyHook != IntPtr.Zero) Native.UnhookWindowsHookEx(_keyHook);
        _mouseHook = _keyHook = IntPtr.Zero;
    }
}
