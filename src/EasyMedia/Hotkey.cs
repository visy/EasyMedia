using System.Runtime.InteropServices;
using System.Text;

namespace EasyMedia;

/// <summary>A physical key plus the modifier keys that must be held with it.</summary>
public sealed record KeyCombo(int ScanCode, bool Extended = false, bool Ctrl = false, bool Alt = false, bool Shift = false, bool Win = false)
{
    public const int CtrlBit = 1, AltBit = 2, ShiftBit = 4, WinBit = 8;

    public int Modifiers => (Ctrl ? CtrlBit : 0) | (Alt ? AltBit : 0) | (Shift ? ShiftBit : 0) | (Win ? WinBit : 0);

    public static KeyCombo From(int scanCode, bool extended, int modifiers) => new(scanCode, extended,
        (modifiers & CtrlBit) != 0, (modifiers & AltBit) != 0, (modifiers & ShiftBit) != 0, (modifiers & WinBit) != 0);

    /// <summary>True for this key with exactly these modifiers held, no more and no fewer.</summary>
    public bool Matches(int scanCode, bool extended, int heldModifiers) =>
        scanCode == ScanCode && extended == Extended && heldModifiers == Modifiers;

    /// <summary>"Ctrl+Alt+M"; the key is named the way the current keyboard layout labels it.</summary>
    public string Name(Func<int, bool, string?>? keyName = null)
    {
        string key = (keyName ?? Native.KeyName)(ScanCode, Extended) is { Length: > 0 } n ? n : $"key 0x{ScanCode:X2}";
        return (Ctrl ? "Ctrl+" : "") + (Alt ? "Alt+" : "") + (Shift ? "Shift+" : "") + (Win ? "Win+" : "") + key;
    }
}

/// <summary>
/// Low-level keyboard hook for one key combination. The handler decides whether the key is
/// swallowed. Can also report the next combination pressed, for choosing a new one.
/// </summary>
internal sealed class Hotkey : IDisposable
{
    const int WH_KEYBOARD_LL = 13;
    const int WM_KEYDOWN = 0x100, WM_SYSKEYDOWN = 0x104;
    const uint LLKHF_EXTENDED = 0x01;
    const uint VK_ESCAPE = 0x1B;

    readonly Native.HookProc _proc; // kept alive for the lifetime of the hook
    readonly Func<bool> _onPress;
    IntPtr _hook;
    bool _down, _swallow;
    Action<KeyCombo?>? _capture;
    uint _swallowUp; // scan code of a captured key whose release is still to come

    public KeyCombo Combo { get; set; }

    public Hotkey(KeyCombo combo, Func<bool> onPress)
    {
        Combo = combo;
        _onPress = onPress;
        _proc = Callback;
        _hook = Native.SetWindowsHookEx(WH_KEYBOARD_LL, _proc, Native.GetModuleHandle(null), 0);
        if (_hook == IntPtr.Zero)
            Log.Write("SetWindowsHookEx failed: " + Marshal.GetLastWin32Error());
    }

    /// <summary>
    /// The next key pressed (with the modifiers held then) is reported instead of acted on;
    /// Esc reports null. Passing null stops waiting.
    /// </summary>
    public void Capture(Action<KeyCombo?>? done) => _capture = done;

    static bool Held(int vk) => (Native.GetAsyncKeyState(vk) & 0x8000) != 0;

    static int HeldModifiers() =>
        (Held(0x11) ? KeyCombo.CtrlBit : 0) | (Held(0x12) ? KeyCombo.AltBit : 0)
        | (Held(0x10) ? KeyCombo.ShiftBit : 0) | (Held(0x5B) || Held(0x5C) ? KeyCombo.WinBit : 0);

    static bool IsModifier(uint vk) => vk is 0x10 or 0x11 or 0x12 or 0x5B or 0x5C or (>= 0xA0 and <= 0xA5);

    IntPtr Callback(int code, IntPtr wParam, IntPtr lParam)
    {
        try
        {
            if (code >= 0)
            {
                var k = Marshal.PtrToStructure<Native.KBDLLHOOKSTRUCT>(lParam);
                int msg = wParam.ToInt32();
                bool isDown = msg is WM_KEYDOWN or WM_SYSKEYDOWN;
                bool extended = (k.flags & LLKHF_EXTENDED) != 0;

                if (!isDown && _swallowUp != 0 && k.scanCode == _swallowUp)
                {
                    _swallowUp = 0;
                    return 1;
                }

                if (_capture is { } capture)
                {
                    if (isDown && !IsModifier(k.vkCode) && k.scanCode != 0)
                    {
                        _capture = null;
                        _swallowUp = k.scanCode;
                        capture(k.vkCode == VK_ESCAPE ? null : KeyCombo.From((int)k.scanCode, extended, HeldModifiers()));
                        return 1;
                    }
                }
                else if (k.scanCode == (uint)Combo.ScanCode && extended == Combo.Extended)
                {
                    if (isDown)
                    {
                        if (!_down)
                        {
                            _down = true;
                            _swallow = Combo.Matches((int)k.scanCode, extended, HeldModifiers()) && _onPress();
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
