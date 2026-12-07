using System.Runtime.InteropServices;
using System.Text;

namespace NotchWave.Native;

/// <summary>Tells whether a game or full-screen video is covering the notch's monitor.</summary>
internal static class FullScreen
{
    [DllImport("user32.dll")] private static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] private static extern bool IsZoomed(nint hwnd);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(nint hwnd, out RECT rect);
    [DllImport("user32.dll")] private static extern nint MonitorFromWindow(nint hwnd, uint flags);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool GetMonitorInfoW(nint monitor, ref MONITORINFO info);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassNameW(nint hwnd, StringBuilder name, int max);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint hwnd, out uint processId);

    [StructLayout(LayoutKind.Sequential)] private struct RECT { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    private struct MONITORINFO
    {
        public uint cbSize;
        public RECT rcMonitor;
        public RECT rcWork;
        public uint dwFlags;
    }

    private const uint MONITOR_DEFAULTTONEAREST = 2;
    private static readonly HashSet<string> ShellClasses = new() { "Progman", "WorkerW", "Shell_TrayWnd", "Shell_SecondaryTrayWnd" };

    /// <summary>True when the active window fills the whole monitor that <paramref name="ours"/> is on.</summary>
    public static bool IsActiveOn(nint ours) => IsActiveOn(ours, out _);

    /// <summary>The same, and which process it is (0 when it isn't full screen).</summary>
    public static bool IsActiveOn(nint ours, out uint pid)
    {
        pid = 0;
        nint fg = GetForegroundWindow();
        if (fg == 0 || fg == ours) return false;
        // A maximized desktop window is not exclusive/borderless full-screen,
        // even when an auto-hidden taskbar makes its rectangle cover the monitor.
        if (IsZoomed(fg)) return false;

        // The desktop and taskbar are "full screen" in a sense; never hide for those.
        var cls = new StringBuilder(64);
        GetClassNameW(fg, cls, cls.Capacity);
        if (ShellClasses.Contains(cls.ToString())) return false;

        // Our own windows (the main window maximised, say) don't count.
        GetWindowThreadProcessId(fg, out uint owner);
        if (owner == (uint)Environment.ProcessId) return false;

        nint monitor = MonitorFromWindow(fg, MONITOR_DEFAULTTONEAREST);
        if (monitor != MonitorFromWindow(ours, MONITOR_DEFAULTTONEAREST)) return false;

        var info = new MONITORINFO { cbSize = (uint)Marshal.SizeOf<MONITORINFO>() };
        if (!GetMonitorInfoW(monitor, ref info) || !GetWindowRect(fg, out var r)) return false;
        var m = info.rcMonitor;
        bool covers = r.Left <= m.Left && r.Top <= m.Top && r.Right >= m.Right && r.Bottom >= m.Bottom;
        if (covers) pid = owner;
        return covers;
    }
}
