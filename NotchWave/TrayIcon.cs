using System.Runtime.InteropServices;
using System.Threading;
using NotchWave.Native;
using static NotchWave.Native.Win32;

namespace NotchWave;

/// <summary>
/// A notification-area (tray) icon built straight on Shell_NotifyIcon,
/// with a hidden message-only window to receive its clicks.
/// </summary>
public sealed class TrayIcon : IDisposable
{
    private const string ClassName = "NotchWave.TrayWindow";
    private const uint CallbackMessage = WM_APP + 1;

    private readonly WndProc proc;              // kept alive so the GC never frees it
    private readonly uint taskbarCreated;
    private readonly nint hwnd;
    private readonly nint icon;
    private readonly string tip;
    private bool disposed;
    private int _pendingLeftClick;

    public event Action? LeftClick;

    /// <summary>A registered global shortcut was pressed (its id).</summary>
    public event Action<int>? Hotkey;

    [DllImport("user32.dll")] private static extern bool RegisterHotKey(nint hwnd, int id, uint modifiers, uint vk);
    [DllImport("user32.dll")] private static extern bool UnregisterHotKey(nint hwnd, int id);
    private const uint WM_HOTKEY = 0x0312;
    public const uint MOD_ALT = 0x1, MOD_CONTROL = 0x2, MOD_SHIFT = 0x4, MOD_WIN = 0x8, MOD_NOREPEAT = 0x4000;

    /// <summary>Claims a shortcut for the whole system. False if another app already has it.</summary>
    public bool SetHotkey(int id, uint modifiers, uint vk, bool on)
    {
        UnregisterHotKey(hwnd, id);
        return !on || RegisterHotKey(hwnd, id, modifiers | MOD_NOREPEAT, vk);
    }
    public List<(string Text, Action Run)> Menu { get; } = new();

    public TrayIcon(string tooltip, string iconPath)
    {
        tip = tooltip;
        proc = OnMessage;
        nint inst = GetModuleHandleW(null);

        var wc = new WNDCLASSEXW
        {
            cbSize = (uint)Marshal.SizeOf<WNDCLASSEXW>(),
            lpfnWndProc = Marshal.GetFunctionPointerForDelegate(proc),
            hInstance = inst,
            lpszClassName = ClassName,
        };
        RegisterClassExW(ref wc);
        hwnd = CreateWindowExW(0, ClassName, "NotchWave tray", 0, 0, 0, 0, 0, HWND_MESSAGE, 0, inst, 0);

        // Explorer broadcasts this when it restarts; we re-add the icon then.
        taskbarCreated = RegisterWindowMessageW("TaskbarCreated");

        icon = LoadImageW(0, iconPath, IMAGE_ICON, GetSystemMetrics(SM_CXSMICON), GetSystemMetrics(SM_CYSMICON), LR_LOADFROMFILE);
        Add();
    }

    private NOTIFYICONDATAW Data() => new()
    {
        cbSize = (uint)Marshal.SizeOf<NOTIFYICONDATAW>(),
        hWnd = hwnd,
        uID = 1,
        uFlags = NIF_MESSAGE | NIF_ICON | NIF_TIP | NIF_SHOWTIP,
        uCallbackMessage = CallbackMessage,
        hIcon = icon,
        szTip = tip,
        szInfo = "",
        szInfoTitle = "",
    };

    private void Add()
    {
        var data = Data();
        Shell_NotifyIconW(NIM_ADD, ref data);
        data.uVersion = NOTIFYICON_VERSION_4;
        Shell_NotifyIconW(NIM_SETVERSION, ref data);
    }

    private nint OnMessage(nint h, uint msg, nint wParam, nint lParam)
    {
        if (msg == CallbackMessage)
        {
            uint ev = (uint)(lParam.ToInt64() & 0xFFFF);
            if (ev == WM_LBUTTONUP || ev == NIN_SELECT)
            {
                // Fire once even if Windows sends both events for the same click.
                if (Interlocked.CompareExchange(ref _pendingLeftClick, 1, 0) == 0)
                {
                    LeftClick?.Invoke();
                    // Ready for the next click once this one's echo has passed.
                    _ = Task.Delay(400).ContinueWith(_ => Interlocked.Exchange(ref _pendingLeftClick, 0));
                }
            }
            else if (ev == WM_CONTEXTMENU || ev == WM_RBUTTONUP) ShowMenu();
            return 0;
        }
        if (msg == WM_HOTKEY)
        {
            Hotkey?.Invoke((int)wParam);
            return 0;
        }
        if (msg == taskbarCreated)
        {
            Add();
            return 0;
        }
        return DefWindowProcW(h, msg, wParam, lParam);
    }

    private void ShowMenu()
    {
        nint menu = CreatePopupMenu();
        for (int i = 0; i < Menu.Count; i++)
        {
            AppendMenuW(menu, MF_STRING, (nuint)(i + 1), Menu[i].Text);
        }
        GetCursorPos(out POINT p);
        SetForegroundWindow(hwnd); // required, or the menu won't close when clicking away
        int picked = TrackPopupMenuEx(menu, TPM_RETURNCMD | TPM_RIGHTBUTTON | TPM_BOTTOMALIGN, p.X, p.Y, hwnd, 0);
        DestroyMenu(menu);
        if (picked > 0 && picked <= Menu.Count) Menu[picked - 1].Run();
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        var data = Data();
        Shell_NotifyIconW(NIM_DELETE, ref data);
        if (icon != 0) DestroyIcon(icon);
        DestroyWindow(hwnd);
        UnregisterClassW(ClassName, GetModuleHandleW(null));
    }
}
