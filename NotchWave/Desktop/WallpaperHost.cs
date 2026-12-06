using System.Diagnostics;
using System.Runtime.InteropServices;

namespace NotchWave.Desktop;

/// <summary>
/// Puts a window into the desktop's wallpaper layer: above the wallpaper,
/// below the desktop icons. This is the same trick live-wallpaper apps use.
///
/// Explorer has two layouts:
///  • Classic (Windows 10, Windows 11 before 24H2): after message 0x052C, a
///    top-level "WorkerW" window sits behind the icons; we become its child.
///  • New (Windows 11 24H2 and later): the icons (SHELLDLL_DefView) and the
///    wallpaper (WorkerW) are both children of "Progman"; we become a child
///    of Progman, slotted in between them.
/// </summary>
internal static class WallpaperHost
{
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern nint FindWindowW(string? cls, string? name);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern nint FindWindowExW(nint parent, nint after, string? cls, string? name);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern nint SendMessageTimeoutW(nint hwnd, uint msg, nint wParam, nint lParam, uint flags, uint timeout, out nint result);
    private delegate bool EnumProc(nint hwnd, nint data);
    [DllImport("user32.dll")] private static extern bool EnumWindows(EnumProc proc, nint data);
    [DllImport("user32.dll")] private static extern nint SetParent(nint child, nint parent);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(nint hwnd, nint after, int x, int y, int w, int h, uint flags);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] private static extern nint GetWindowLongPtr(nint hwnd, int index);
    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")] private static extern nint SetWindowLongPtr(nint hwnd, int index, nint value);
    [DllImport("user32.dll")] private static extern int GetSystemMetrics(int index);
    [DllImport("user32.dll")] private static extern bool IsWindow(nint hwnd);
    [DllImport("user32.dll")] private static extern bool GetClientRect(nint hwnd, out RECT rect);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(nint hwnd, out RECT rect);
    [DllImport("user32.dll")] private static extern int MapWindowPoints(nint from, nint to, ref RECT points, uint count);
    [StructLayout(LayoutKind.Sequential)] private struct RECT { public int Left, Top, Right, Bottom; }

    private const uint SMTO_NORMAL = 0;
    private const int GWL_STYLE = -16;
    private const long WS_CHILD = 0x40000000L, WS_POPUP = 0x80000000L, WS_CAPTION = 0x00C00000L, WS_THICKFRAME = 0x00040000L;
    private const uint SWP_NOACTIVATE = 0x10, SWP_NOZORDER = 0x4, SWP_FRAMECHANGED = 0x20;
    private const int SM_XVIRTUALSCREEN = 76, SM_YVIRTUALSCREEN = 77;

    public enum Layout { None, Classic, New }

    /// <summary>The window we're currently inside, so we can tell if Explorer restarted.</summary>
    public static nint CurrentParent { get; private set; }

    /// <summary>
    /// Moves <paramref name="hwnd"/> into the wallpaper layer, covering the given
    /// screen rectangle (physical pixels). Returns which layout was used.
    /// </summary>
    public static Layout Attach(nint hwnd, int screenX, int screenY, int width, int height)
    {
        nint progman = FindWindowW("Progman", null);
        if (progman == 0)
        {
            Debug.WriteLine("desktop: no Progman window (Explorer not running?)");
            return Layout.None;
        }

        // Ask Explorer to create the WorkerW layer behind the icons.
        SendMessageTimeoutW(progman, 0x052C, 0xD, 0x1, SMTO_NORMAL, 1000, out _);
        SendMessageTimeoutW(progman, 0x052C, 0, 0, SMTO_NORMAL, 1000, out _);

        nint parent;
        nint insertAfter = 0;
        Layout layout;

        nint defViewInProgman = FindWindowExW(progman, 0, "SHELLDLL_DefView", null);
        nint workerInProgman = FindWindowExW(progman, 0, "WorkerW", null);
        if (defViewInProgman != 0 && workerInProgman != 0)
        {
            // New layout: Progman > [DefView (icons), us, WorkerW (wallpaper)].
            parent = progman;
            insertAfter = defViewInProgman; // directly below the icons
            layout = Layout.New;
        }
        else
        {
            // Classic layout: the WorkerW that comes right after the window holding the icons.
            nint worker = 0;
            EnumWindows((top, _) =>
            {
                if (FindWindowExW(top, 0, "SHELLDLL_DefView", null) != 0)
                {
                    worker = FindWindowExW(0, top, "WorkerW", null);
                }
                return true;
            }, 0);
            if (worker == 0)
            {
                Debug.WriteLine("desktop: couldn't find the wallpaper WorkerW");
                return Layout.None;
            }
            parent = worker;
            layout = Layout.Classic;
        }

        // Become a plain child window (no frame, no popup).
        long style = GetWindowLongPtr(hwnd, GWL_STYLE).ToInt64();
        style = (style & ~(WS_POPUP | WS_CAPTION | WS_THICKFRAME)) | WS_CHILD;
        SetWindowLongPtr(hwnd, GWL_STYLE, (nint)style);
        SetParent(hwnd, parent);
        CurrentParent = parent;

        // Both parents start at the top-left of the virtual screen (all monitors).
        int x = screenX - GetSystemMetrics(SM_XVIRTUALSCREEN);
        int y = screenY - GetSystemMetrics(SM_YVIRTUALSCREEN);
        uint flags = SWP_NOACTIVATE | SWP_FRAMECHANGED | (insertAfter == 0 ? SWP_NOZORDER : 0);
        SetWindowPos(hwnd, insertAfter, x, y, width, height, flags);

        Debug.WriteLine($"desktop: attached using the {layout} layout");
        return layout;
    }

    /// <summary>
    /// Puts the window back over the whole screen if Windows has moved or resized it
    /// (it sometimes rescales child windows for display scaling, leaving a gap).
    /// Returns true if it had to fix something.
    /// </summary>
    public static bool Fit(nint hwnd, int screenX, int screenY, int width, int height)
    {
        if (CurrentParent == 0) return false;
        int x = screenX - GetSystemMetrics(SM_XVIRTUALSCREEN);
        int y = screenY - GetSystemMetrics(SM_YVIRTUALSCREEN);

        GetWindowRect(hwnd, out var r);
        MapWindowPoints(0, CurrentParent, ref r, 2); // screen -> parent coordinates
        if (r.Left == x && r.Top == y && r.Right - r.Left == width && r.Bottom - r.Top == height) return false;

        SetWindowPos(hwnd, 0, x, y, width, height, SWP_NOACTIVATE | SWP_NOZORDER);
        return true;
    }

    /// <summary>True if the parent we attached to is gone (e.g. Explorer restarted).</summary>
    public static bool ParentLost => CurrentParent != 0 && !IsWindow(CurrentParent);
}
