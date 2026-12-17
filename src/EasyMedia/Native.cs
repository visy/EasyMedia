using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace EasyMedia;

internal static class Native
{
    public delegate IntPtr HookProc(int code, IntPtr wParam, IntPtr lParam);
    delegate bool EnumProc(IntPtr hwnd, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential)]
    public struct KBDLLHOOKSTRUCT
    {
        public uint vkCode, scanCode, flags, time;
        public IntPtr dwExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct RECT { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    struct MONITORINFO
    {
        public int cbSize;
        public RECT rcMonitor, rcWork;
        public uint dwFlags;
    }

    [DllImport("user32.dll", SetLastError = true)]
    public static extern IntPtr SetWindowsHookEx(int idHook, HookProc lpfn, IntPtr hMod, uint threadId);
    [DllImport("user32.dll")] public static extern bool UnhookWindowsHookEx(IntPtr hhk);
    [DllImport("user32.dll")] public static extern IntPtr CallNextHookEx(IntPtr hhk, int code, IntPtr wParam, IntPtr lParam);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] public static extern IntPtr GetModuleHandle(string? name);
    [DllImport("user32.dll")] public static extern short GetAsyncKeyState(int vKey);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetKeyNameTextW(int lParam, System.Text.StringBuilder text, int size);

    /// <summary>What the current keyboard layout calls a physical key, e.g. "§" or "F8".</summary>
    public static string? KeyName(int scanCode, bool extended)
    {
        var sb = new System.Text.StringBuilder(64);
        int n = GetKeyNameTextW((scanCode << 16) | (extended ? 1 << 24 : 0), sb, sb.Capacity);
        return n > 0 ? sb.ToString().ToUpperInvariant() : null;
    }

    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr hwnd);
    [DllImport("user32.dll")] static extern bool BringWindowToTop(IntPtr hwnd);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);
    [DllImport("kernel32.dll")] static extern uint GetCurrentThreadId();
    [DllImport("user32.dll")] static extern bool AttachThreadInput(uint idAttach, uint idAttachTo, bool attach);
    [DllImport("user32.dll")] static extern void keybd_event(byte vk, byte scan, uint flags, UIntPtr extra);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassName(IntPtr hwnd, StringBuilder sb, int max);
    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr hwnd, out RECT rect);
    [DllImport("user32.dll")] static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);
    [DllImport("user32.dll")] static extern bool GetMonitorInfo(IntPtr hMonitor, ref MONITORINFO info);
    [DllImport("user32.dll")] static extern bool IsZoomed(IntPtr hwnd);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr hwnd);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr FindWindow(string cls, string? title);
    [DllImport("user32.dll")] static extern bool PostMessage(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetWindowText(IntPtr hwnd, StringBuilder sb, int max);
    [DllImport("user32.dll")]
    static extern IntPtr SendMessageTimeout(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam, uint flags, uint timeoutMs, out IntPtr result);

    public const int PotTotalMs = 0x5002, PotPositionMs = 0x5004, PotStatus = 0x5006;
    public const int PotPlaying = 2;

    public static string WindowTitle(IntPtr hwnd)
    {
        var sb = new StringBuilder(512);
        GetWindowText(hwnd, sb, sb.Capacity);
        return sb.ToString();
    }

    /// <summary>Asks PotPlayer for a value through its message interface. Null when it does not answer.</summary>
    public static int? PotQuery(IntPtr hwnd, int what) =>
        SendMessageTimeout(hwnd, 0x400 /* WM_USER */, (IntPtr)what, IntPtr.Zero, 2 /* ABORTIFHUNG */, 300, out IntPtr r) != IntPtr.Zero
            ? (int)r.ToInt64() : null;
    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] static extern IntPtr GetWindowLongPtr(IntPtr hwnd, int index);
    [DllImport("user32.dll")] static extern bool EnumChildWindows(IntPtr parent, EnumProc proc, IntPtr lParam);
    [DllImport("kernel32.dll")] static extern IntPtr OpenProcess(uint access, bool inherit, uint pid);
    [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr handle);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    static extern bool QueryFullProcessImageName(IntPtr process, uint flags, StringBuilder name, ref uint size);
    [DllImport("shell32.dll")] static extern int SHQueryUserNotificationState(out int state);
    [DllImport("shlwapi.dll", CharSet = CharSet.Unicode)]
    static extern int AssocQueryString(uint flags, int str, string assoc, string? extra, StringBuilder? output, ref uint size);

    const int GWL_STYLE = -16;
    const long WS_CAPTION = 0x00C00000;
    const int QUNS_RUNNING_D3D_FULL_SCREEN = 3;

    static readonly HashSet<string> ShellClasses = new(StringComparer.OrdinalIgnoreCase)
    {
        "Progman", "WorkerW", "Shell_TrayWnd", "Shell_SecondaryTrayWnd",
    };

    static readonly HashSet<string> ShellExes = new(StringComparer.OrdinalIgnoreCase)
    {
        "explorer.exe", "SearchHost.exe", "StartMenuExperienceHost.exe", "ShellExperienceHost.exe",
    };

    public static ForegroundInfo GetForegroundInfo(IntPtr own)
    {
        IntPtr hwnd = GetForegroundWindow();
        if (hwnd == IntPtr.Zero) return new ForegroundInfo(false, true, false, false, null);
        if (hwnd == own) return new ForegroundInfo(true, false, false, false, null);

        var cls = new StringBuilder(256);
        GetClassName(hwnd, cls, cls.Capacity);

        GetWindowThreadProcessId(hwnd, out uint pid);
        string? exe = ExeName(pid);
        if (string.Equals(exe, "ApplicationFrameHost.exe", StringComparison.OrdinalIgnoreCase))
            exe = HostedExe(hwnd, pid) ?? exe;

        bool shell = ShellClasses.Contains(cls.ToString()) || (exe is not null && ShellExes.Contains(exe));

        bool covers = CoversMonitor(hwnd);

        bool d3d = SHQueryUserNotificationState(out int state) == 0 && state == QUNS_RUNNING_D3D_FULL_SCREEN;
        return new ForegroundInfo(false, shell, covers, d3d, exe);
    }

    static bool CoversMonitor(IntPtr hwnd)
    {
        var mi = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
        if (!GetWindowRect(hwnd, out RECT r) || !GetMonitorInfo(MonitorFromWindow(hwnd, 2), ref mi)) return false;
        var m = mi.rcMonitor;
        bool covers = r.Left <= m.Left && r.Top <= m.Top && r.Right >= m.Right && r.Bottom >= m.Bottom;
        // A maximized, captioned window over an auto-hidden taskbar is not fullscreen.
        long style = GetWindowLongPtr(hwnd, GWL_STYLE).ToInt64();
        return covers && !(IsZoomed(hwnd) && (style & WS_CAPTION) == WS_CAPTION);
    }

    public static IntPtr FindPotPlayer()
    {
        foreach (var cls in new[] { "PotPlayer64", "PotPlayer" })
        {
            IntPtr h = FindWindow(cls, null);
            if (h != IntPtr.Zero && IsWindowVisible(h)) return h;
        }
        return IntPtr.Zero;
    }

    /// <summary>
    /// Waits for a PotPlayer window after a launch and switches it to fullscreen. PotPlayer has no
    /// command-line switch for this; Enter is its fullscreen toggle, so it is only sent while the
    /// window is not fullscreen already.
    /// </summary>
    public static async Task PotPlayerFullscreenAsync()
    {
        IntPtr hwnd = IntPtr.Zero;
        for (int i = 0; i < 60 && hwnd == IntPtr.Zero; i++)
        {
            await Task.Delay(150);
            hwnd = FindPotPlayer();
        }
        if (hwnd == IntPtr.Zero) return;

        for (int attempt = 0; attempt < 3; attempt++)
        {
            await Task.Delay(attempt == 0 ? 600 : 1200);
            if (CoversMonitor(hwnd)) return;
            PostMessage(hwnd, 0x100 /* WM_KEYDOWN */, (IntPtr)0x0D, (IntPtr)0x001C0001);
            PostMessage(hwnd, 0x101 /* WM_KEYUP */, (IntPtr)0x0D, unchecked((IntPtr)(long)0xC01C0001));
        }
    }

    static string? ExeName(uint pid)
    {
        IntPtr h = OpenProcess(0x1000 /* QUERY_LIMITED_INFORMATION */, false, pid);
        if (h == IntPtr.Zero) return null;
        try
        {
            var sb = new StringBuilder(1024);
            uint size = (uint)sb.Capacity;
            return QueryFullProcessImageName(h, 0, sb, ref size) ? Path.GetFileName(sb.ToString()) : null;
        }
        finally
        {
            CloseHandle(h);
        }
    }

    /// <summary>UWP apps show inside an ApplicationFrameHost window; the real app owns a child window.</summary>
    static string? HostedExe(IntPtr frame, uint framePid)
    {
        string? found = null;
        EnumChildWindows(frame, (child, _) =>
        {
            GetWindowThreadProcessId(child, out uint pid);
            if (pid == framePid) return true;
            found = ExeName(pid);
            return found is null;
        }, IntPtr.Zero);
        return found;
    }

    /// <summary>File name of the exe Windows opens the given extension with, if it resolves to one.</summary>
    public static string? AssociatedExe(string extension)
    {
        const int ASSOCSTR_EXECUTABLE = 2;
        uint size = 0;
        AssocQueryString(0, ASSOCSTR_EXECUTABLE, extension, null, null, ref size);
        if (size == 0) return null;
        var sb = new StringBuilder((int)size + 1);
        if (AssocQueryString(0, ASSOCSTR_EXECUTABLE, extension, null, sb, ref size) != 0) return null;
        var name = Path.GetFileName(sb.ToString());
        return string.IsNullOrEmpty(name) ? null : name;
    }

    /// <summary>Gives our window keyboard focus even though another app is in the foreground.</summary>
    public static void ForceForeground(IntPtr hwnd)
    {
        IntPtr fg = GetForegroundWindow();
        uint me = GetCurrentThreadId();
        uint other = fg != IntPtr.Zero ? GetWindowThreadProcessId(fg, out _) : 0;
        bool attached = other != 0 && other != me && AttachThreadInput(me, other, true);
        SetForegroundWindow(hwnd);
        BringWindowToTop(hwnd);
        if (attached) AttachThreadInput(me, other, false);

        if (GetForegroundWindow() != hwnd)
        {
            // Windows grants foreground rights to the process that received the last input.
            keybd_event(0xFC, 0, 0, UIntPtr.Zero);
            keybd_event(0xFC, 0, 2, UIntPtr.Zero);
            SetForegroundWindow(hwnd);
        }
    }
}
