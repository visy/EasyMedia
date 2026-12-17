using System.Runtime.InteropServices;

namespace EasyMedia;

/// <summary>Low-level keyboard hook for one physical key. The handler decides whether the key is swallowed.</summary>
internal sealed class Hotkey : IDisposable
{
    const int WH_KEYBOARD_LL = 13;
    const int WM_KEYDOWN = 0x100, WM_SYSKEYDOWN = 0x104;
    const uint LLKHF_EXTENDED = 0x01;

    readonly Native.HookProc _proc; // kept alive for the lifetime of the hook
    readonly Func<bool> _onPress;
    readonly uint _scanCode;
    IntPtr _hook;
    bool _down, _swallow;

    public Hotkey(int scanCode, Func<bool> onPress)
    {
        _scanCode = (uint)scanCode;
        _onPress = onPress;
        _proc = Callback;
        _hook = Native.SetWindowsHookEx(WH_KEYBOARD_LL, _proc, Native.GetModuleHandle(null), 0);
        if (_hook == IntPtr.Zero)
            Log.Write("SetWindowsHookEx failed: " + Marshal.GetLastWin32Error());
    }

    static bool Held(int vk) => (Native.GetAsyncKeyState(vk) & 0x8000) != 0;

    static bool ModifierHeld() =>
        Held(0x10) || Held(0x11) || Held(0x12) || Held(0x5B) || Held(0x5C); // shift, ctrl, alt, win

    IntPtr Callback(int code, IntPtr wParam, IntPtr lParam)
    {
        try
        {
            if (code >= 0)
            {
                var k = Marshal.PtrToStructure<Native.KBDLLHOOKSTRUCT>(lParam);
                if (k.scanCode == _scanCode && (k.flags & LLKHF_EXTENDED) == 0)
                {
                    int msg = wParam.ToInt32();
                    if (msg is WM_KEYDOWN or WM_SYSKEYDOWN)
                    {
                        if (!_down)
                        {
                            _down = true;
                            _swallow = !ModifierHeld() && _onPress();
                        }
                        if (_swallow) return 1;
                    }
                    else
                    {
                        bool swallow = _swallow;
                        _down = false;
                        _swallow = false;
                        if (swallow) return 1;
                    }
                }
            }
        }
        catch (Exception ex)
        {
            Log.Write(ex);
        }
        return Native.CallNextHookEx(_hook, code, wParam, lParam);
    }

    public void Dispose()
    {
        if (_hook != IntPtr.Zero)
        {
            Native.UnhookWindowsHookEx(_hook);
            _hook = IntPtr.Zero;
        }
    }
}
