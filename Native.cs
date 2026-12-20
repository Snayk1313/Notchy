using System;
using System.Runtime.InteropServices;
using System.Text;

namespace Notchy;

internal static class Native
{
    // ---------------------------------------------------------------- windows

    [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

    /// <summary>Allows composition's HostBackdropBrush in this window.</summary>
    public static void UseHostBackdrop(IntPtr hwnd)
    {
        int on = 1;
        DwmSetWindowAttribute(hwnd, 17 /* DWMWA_USE_HOSTBACKDROPBRUSH */, ref on, sizeof(int));
    }

    /// <summary>
    /// For a framed window with its own title bar (WindowChrome): maximized, Windows puts it a frame's width past the screen on every
    /// side, cutting what's at the edges; what's drawn (the client area) becomes only what can be seen. (Asking for the exact size in
    /// WM_GETMINMAXINFO doesn't help: it's stretched again after that.)
    /// </summary>
    public static void FitMaximized(IntPtr window) => System.Windows.Interop.HwndSource.FromHwnd(window)?.AddHook((IntPtr h, int msg, IntPtr w, IntPtr l, ref bool handled) =>
    {
        if (msg != 0x0083 /* WM_NCCALCSIZE */ || w == IntPtr.Zero || !IsZoomed(h)) return IntPtr.Zero;
        var mi = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
        if (!GetMonitorInfo(MonitorFromWindow(h, 2 /* MONITOR_DEFAULTTONEAREST */), ref mi)) return IntPtr.Zero;
        var r = Marshal.PtrToStructure<RECT>(l);
        r.Left = Math.Max(r.Left, mi.rcWork.Left);
        r.Top = Math.Max(r.Top, mi.rcWork.Top);
        r.Right = Math.Min(r.Right, mi.rcWork.Right);
        r.Bottom = Math.Min(r.Bottom, mi.rcWork.Bottom);
        Marshal.StructureToPtr(r, l, false);
        return IntPtr.Zero; // (not handled: WindowChrome does its part after)
    });

    [DllImport("user32.dll")] private static extern bool IsZoomed(IntPtr hWnd);

    /// <summary>Moves/resizes a window (device pixels) and keeps it right below <paramref name="above"/>.</summary>
    public static void MoveBelow(IntPtr hwnd, IntPtr above, int x, int y, int w, int h) =>
        SetWindowPos(hwnd, above == IntPtr.Zero ? HWND_TOPMOST : above, x, y, w, h, SWP_NOACTIVATE);

    /// <summary>Lets the island take keyboard focus (to type in Notchy Chat) or go back to never stealing focus.</summary>
    public static void SetActivatable(IntPtr hwnd, bool on)
    {
        long ex = (long)GetWindowLongPtr(hwnd, GWL_EXSTYLE);
        ex = on ? ex & ~WS_EX_NOACTIVATE : ex | WS_EX_NOACTIVATE;
        SetWindowLongPtr(hwnd, GWL_EXSTYLE, new IntPtr(ex));
    }

    public static bool IsNoActivate(IntPtr hwnd) => ((long)GetWindowLongPtr(hwnd, GWL_EXSTYLE) & WS_EX_NOACTIVATE) != 0;

    public static void MakeClickThrough(IntPtr hwnd)
    {
        long ex = (long)GetWindowLongPtr(hwnd, GWL_EXSTYLE);
        ex |= 0x20 /* WS_EX_TRANSPARENT */ | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE;
        SetWindowLongPtr(hwnd, GWL_EXSTYLE, new IntPtr(ex));
    }

    /// <summary>Lets points through a (layered) window, or stops; true if this changed it.</summary>
    public static bool SetClickThrough(IntPtr hwnd, bool on)
    {
        long ex = (long)GetWindowLongPtr(hwnd, GWL_EXSTYLE);
        long want = on ? ex | 0x20 /* WS_EX_TRANSPARENT */ : ex & ~0x20L;
        if (want == ex) return false;
        SetWindowLongPtr(hwnd, GWL_EXSTYLE, new IntPtr(want));
        return true;
    }

    /// <summary>Brings a topmost window in front of the other topmost ones, without activating it.</summary>
    public static void BringTopmost(IntPtr hwnd) => SetWindowPos(hwnd, HWND_TOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);

    /// <summary>Puts <paramref name="hwnd"/> right below <paramref name="above"/> in z-order.</summary>
    public static void PlaceBelow(IntPtr hwnd, IntPtr above) =>
        SetWindowPos(hwnd, above, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);

    // ---------------------------------------------------------------- power

    [StructLayout(LayoutKind.Sequential)]
    private struct PowerThrottling { public uint Version, ControlMask, StateMask; }

    [DllImport("kernel32.dll")]
    private static extern bool SetProcessInformation(IntPtr process, int infoClass, ref PowerThrottling info, int size);

    /// <summary>
    /// When the island stops redrawing (empty, nothing moving) Windows 11 treats Notchy as a background app and
    /// stretches its timers to seconds, so hover and alarms lag. Opt out of execution-speed and timer throttling.
    /// </summary>
    public static void DisablePowerThrottling()
    {
        var info = new PowerThrottling { Version = 1, ControlMask = 0x1 | 0x4 /* EXECUTION_SPEED | IGNORE_TIMER_RESOLUTION */, StateMask = 0 };
        SetProcessInformation(System.Diagnostics.Process.GetCurrentProcess().Handle, 4 /* ProcessPowerThrottling */, ref info, Marshal.SizeOf<PowerThrottling>());
    }

    // ---------------------------------------------------------------- cursor

    [StructLayout(LayoutKind.Sequential)]
    public struct POINT { public int X, Y; }

    [DllImport("user32.dll")] public static extern bool GetCursorPos(out POINT p);
    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int vk);

    /// <summary>True while the key is held, even though the island never has the keyboard focus.</summary>
    public static bool IsKeyDown(int vk) => (GetAsyncKeyState(vk) & 0x8000) != 0;

    [StructLayout(LayoutKind.Sequential)]
    private struct LASTINPUTINFO { public uint cbSize, dwTime; }

    [DllImport("user32.dll")] private static extern bool GetLastInputInfo(ref LASTINPUTINFO info);

    /// <summary>Seconds since the last mouse or keyboard input anywhere in Windows (the same clock the screen saver uses).</summary>
    public static double IdleSeconds()
    {
        var i = new LASTINPUTINFO { cbSize = 8 };
        return GetLastInputInfo(ref i) ? unchecked((uint)Environment.TickCount - i.dwTime) / 1000.0 : 0;
    }

    /// <summary>Moves a window (device pixels), keeping its size and staying on top.</summary>
    public static void MoveTopmost(IntPtr hwnd, int x, int y) => SetWindowPos(hwnd, HWND_TOPMOST, x, y, 0, 0, SWP_NOSIZE | SWP_NOACTIVATE);

    // ---------------------------------------------------------------- shell icons

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct SHFILEINFO
    {
        public IntPtr hIcon;
        public int iIcon;
        public uint dwAttributes;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string szDisplayName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 80)] public string szTypeName;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr SHGetFileInfo(string path, uint attrs, ref SHFILEINFO info, uint size, uint flags);

    [DllImport("user32.dll")] private static extern bool DestroyIcon(IntPtr h);

    /// <summary>A file's or folder's icon: Windows' own drawing at 256 px (the "large" icon is only 32 px, blurry once scaled).</summary>
    public static System.Windows.Media.ImageSource? ShellIcon(string path)
    {
        return DesktopAppIcon.ShellImage(path) ?? ShellIconSmall(path);
    }

    /// <summary>Windows' "large" icon (32 px): only when the sharp one can't be had.</summary>
    internal static System.Windows.Media.ImageSource? ShellIconSmall(string path)
    {
        var info = new SHFILEINFO();
        IntPtr r = SHGetFileInfo(path, 0, ref info, (uint)Marshal.SizeOf(info), 0x100 /* SHGFI_ICON | LARGE(0) */);
        if (r == IntPtr.Zero || info.hIcon == IntPtr.Zero) return null;
        try
        {
            var src = System.Windows.Interop.Imaging.CreateBitmapSourceFromHIcon(info.hIcon, System.Windows.Int32Rect.Empty,
                System.Windows.Media.Imaging.BitmapSizeOptions.FromEmptyOptions());
            src.Freeze();
            return src;
        }
        finally
        {
            DestroyIcon(info.hIcon);
        }
    }

    private const int GWL_EXSTYLE = -20;
    private const long WS_EX_TOOLWINDOW = 0x00000080;
    private const long WS_EX_NOACTIVATE = 0x08000000;
    private const long WS_EX_APPWINDOW = 0x00040000;

    private static readonly IntPtr HWND_TOPMOST = new(-1);
    private const uint SWP_NOSIZE = 0x0001, SWP_NOMOVE = 0x0002, SWP_NOACTIVATE = 0x0010;

    [StructLayout(LayoutKind.Sequential)]
    public struct RECT { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    private struct MONITORINFO
    {
        public int cbSize;
        public RECT rcMonitor;
        public RECT rcWork;
        public uint dwFlags;
    }

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    private static extern IntPtr GetWindowLongPtr(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")]
    private static extern IntPtr SetWindowLongPtr(IntPtr hWnd, int nIndex, IntPtr value);

    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(IntPtr hWnd, IntPtr after, int x, int y, int cx, int cy, uint flags);

    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern IntPtr GetShellWindow();
    [DllImport("user32.dll")] private static extern IntPtr GetDesktopWindow();
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hWnd, out RECT rect);
    [DllImport("user32.dll")] private static extern IntPtr MonitorFromWindow(IntPtr hWnd, uint flags);
    [DllImport("user32.dll")] private static extern IntPtr MonitorFromPoint(POINT pt, uint flags);

    /// <summary>The main screen as Windows has it right now, in pixels: the whole of it and the part the taskbar leaves (null: unknown).</summary>
    public static (RECT screen, RECT work)? PrimaryScreen()
    {
        IntPtr mon = MonitorFromPoint(new POINT(), 1 /* MONITOR_DEFAULTTOPRIMARY */);
        var mi = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
        return mon != IntPtr.Zero && GetMonitorInfo(mon, ref mi) && mi.rcMonitor.Right > mi.rcMonitor.Left ? (mi.rcMonitor, mi.rcWork) : null;
    }
    [DllImport("user32.dll")] private static extern bool GetMonitorInfo(IntPtr hMonitor, ref MONITORINFO info);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr hWnd, StringBuilder sb, int max);
    [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr hWnd, int cmd);
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr hWnd);
    /// <summary>Lets another process bring its window to the front (-1 = any); only works while we have the input.</summary>
    [DllImport("user32.dll")] public static extern bool AllowSetForegroundWindow(int processId);

    public static void MakeOverlayWindow(IntPtr hwnd)
    {
        long ex = (long)GetWindowLongPtr(hwnd, GWL_EXSTYLE);
        ex |= WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE;
        ex &= ~WS_EX_APPWINDOW;
        SetWindowLongPtr(hwnd, GWL_EXSTYLE, new IntPtr(ex));
    }

    /// <summary>Whether <paramref name="top"/> is in front of <paramref name="below"/> in the window order.</summary>
    public static bool IsInFront(IntPtr top, IntPtr below)
    {
        for (var h = GetWindow(below, 3 /* GW_HWNDPREV */); h != IntPtr.Zero; h = GetWindow(h, 3))
            if (h == top) return true;
        return false;
    }

    public static void BringToTopmost(IntPtr hwnd) =>
        SetWindowPos(hwnd, HWND_TOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);

    /// <summary>True when the foreground window covers the whole primary monitor (games, videos in fullscreen).</summary>
    public static uint ProcessOf(IntPtr hwnd)
    {
        GetWindowThreadProcessId(hwnd, out uint pid);
        return pid;
    }

    /// <summary>The window in front and its process (0: none, or the desktop / taskbar).</summary>
    public static (IntPtr hwnd, uint pid) Foreground()
    {
        IntPtr fg = GetForegroundWindow();
        if (fg == IntPtr.Zero || fg == GetShellWindow() || fg == GetDesktopWindow()) return (IntPtr.Zero, 0);
        var sb = new StringBuilder(64);
        GetClassName(fg, sb, sb.Capacity);
        if (sb.ToString() is "WorkerW" or "Progman" or "Shell_TrayWnd") return (IntPtr.Zero, 0);
        GetWindowThreadProcessId(fg, out uint pid);
        return (fg, pid);
    }

    /// <summary>Maximized or full screen on the main screen (the island's): it covers at least the whole work area.</summary>
    public static bool FillsPrimaryScreen(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero || IsIconic(hwnd) || !GetWindowRect(hwnd, out RECT r)) return false;
        IntPtr mon = MonitorFromWindow(hwnd, 2 /* MONITOR_DEFAULTTONEAREST */);
        var mi = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
        if (!GetMonitorInfo(mon, ref mi) || (mi.dwFlags & 1) == 0) return false;
        return r.Left <= mi.rcWork.Left && r.Top <= mi.rcWork.Top && r.Right >= mi.rcWork.Right && r.Bottom >= mi.rcWork.Bottom;
    }

    public static bool IsForegroundFullscreen(IntPtr own)
    {
        IntPtr fg = GetForegroundWindow();
        if (fg == IntPtr.Zero || fg == own || fg == GetShellWindow() || fg == GetDesktopWindow())
            return false;
        // Notchy's own windows are never a game (the screen capture covers the whole screen, a maximised Settings too)
        GetWindowThreadProcessId(fg, out uint pid);
        if (pid == (uint)Environment.ProcessId) return false;

        var sb = new StringBuilder(64);
        GetClassName(fg, sb, sb.Capacity);
        string cls = sb.ToString();
        if (cls is "WorkerW" or "Progman" or "Shell_TrayWnd")
            return false;

        if (!GetWindowRect(fg, out RECT r)) return false;
        IntPtr mon = MonitorFromWindow(fg, 2 /* MONITOR_DEFAULTTONEAREST */);
        var mi = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
        if (!GetMonitorInfo(mon, ref mi)) return false;
        bool primary = (mi.dwFlags & 1) != 0;
        if (!primary) return false;

        return r.Left <= mi.rcMonitor.Left && r.Top <= mi.rcMonitor.Top &&
               r.Right >= mi.rcMonitor.Right && r.Bottom >= mi.rcMonitor.Bottom;
    }

    private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);
    [DllImport("user32.dll")] private static extern bool EnumWindows(EnumWindowsProc cb, IntPtr lParam);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hWnd);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowText(IntPtr hWnd, StringBuilder sb, int max);
    [DllImport("user32.dll")] private static extern IntPtr GetWindow(IntPtr hWnd, uint cmd);

    /// <summary>A visible top-level window whose title has the app's name ("Amigos - Discord", "WhatsApp"…).</summary>
    public static IntPtr FindAppWindow(string appName)
    {
        IntPtr found = IntPtr.Zero;
        EnumWindows((h, _) =>
        {
            if (!IsWindowVisible(h) || GetWindow(h, 4 /* GW_OWNER */) != IntPtr.Zero) return true;
            var sb = new StringBuilder(256);
            GetWindowText(h, sb, sb.Capacity);
            string title = sb.ToString();
            // (or by its program: Telegram's title is the open chat's name)
            if (title.Length > 0 && (title.EndsWith(appName, StringComparison.OrdinalIgnoreCase) || title.StartsWith(appName, StringComparison.OrdinalIgnoreCase)
                || ProcessNameOf(h).Equals(appName, StringComparison.OrdinalIgnoreCase)))
            {
                found = h;
                return false;
            }
            return true;
        }, IntPtr.Zero);
        return found;
    }

    private static string ProcessNameOf(IntPtr hwnd)
    {
        GetWindowThreadProcessId(hwnd, out uint pid);
        try { using var p = System.Diagnostics.Process.GetProcessById((int)pid); return p.ProcessName; }
        catch { return ""; }
    }

    public static bool IsForeground(IntPtr hwnd) => GetForegroundWindow() == hwnd;

    [DllImport("user32.dll")] private static extern bool PostMessage(IntPtr hwnd, uint msg, IntPtr w, IntPtr l);

    /// <summary>Asks a window to close (as its X would).</summary>
    public static void CloseWindow(IntPtr hwnd) => PostMessage(hwnd, 0x0010 /* WM_CLOSE */, IntPtr.Zero, IntPtr.Zero);

    /// <summary>
    /// Brings a window to the front. SetForegroundWindow is refused when Windows doesn't think this app has the user's
    /// attention (the island never takes focus, a shortcut taken by a keyboard hook…): borrowing the foreground thread's
    /// input queue for a moment makes it allowed.
    /// </summary>
    public static void FocusWindow(IntPtr hwnd)
    {
        if (IsIconic(hwnd)) ShowWindow(hwnd, 9 /* SW_RESTORE */);
        if (SetForegroundWindow(hwnd) && GetForegroundWindow() == hwnd) return;
        uint fgThread = GetWindowThreadProcessId(GetForegroundWindow(), out _);
        uint me = GetCurrentThreadId();
        bool attached = fgThread != 0 && fgThread != me && AttachThreadInput(me, fgThread, true);
        try
        {
            BringWindowToTop(hwnd);
            SetForegroundWindow(hwnd);
        }
        finally
        {
            if (attached) AttachThreadInput(me, fgThread, false);
        }
    }

    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
    [DllImport("user32.dll")] private static extern bool AttachThreadInput(uint a, uint b, bool attach);
    [DllImport("user32.dll")] private static extern bool BringWindowToTop(IntPtr h);
}
