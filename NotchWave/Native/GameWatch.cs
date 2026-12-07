using System.Diagnostics;
using System.Runtime.InteropServices;

namespace NotchWave.Native;

/// <summary>What the notch does while a full-screen game runs.</summary>
public enum GameMode
{
    /// <summary>A slim notch with GPU, CPU, memory and the time.</summary>
    Stats,
    /// <summary>Out of the way completely.</summary>
    Hide,
    /// <summary>No game mode: games are treated like any full-screen app.</summary>
    Off,
}

/// <summary>
/// Tells a full-screen game from a full-screen video. It's a game when Windows says a
/// Direct3D app owns the screen, or when the full-screen app itself keeps the graphics
/// card's 3D engine busy (Task Manager's per-process "GPU Engine" counters). Browsers
/// and video players never count. It needs a second of it in a row, so a burst of GPU
/// in a video doesn't flip the notch about, and a quiet game menu doesn't drop out.
/// </summary>
internal sealed class GameWatch : IDisposable
{
    [DllImport("shell32.dll")] private static extern int SHQueryUserNotificationState(out int state);
    private const int RunningD3DFullScreen = 3;

    [DllImport("pdh.dll", CharSet = CharSet.Unicode)] private static extern uint PdhOpenQuery(string? source, nint user, out nint query);
    [DllImport("pdh.dll", CharSet = CharSet.Unicode)] private static extern uint PdhAddEnglishCounter(nint query, string path, nint user, out nint counter);
    [DllImport("pdh.dll")] private static extern uint PdhCollectQueryData(nint query);
    [DllImport("pdh.dll", CharSet = CharSet.Unicode)] private static extern uint PdhGetFormattedCounterArray(nint counter, uint format, ref uint size, out uint count, nint buffer);
    [DllImport("pdh.dll")] private static extern uint PdhCloseQuery(nint query);
    private const uint PdhFmtDouble = 0x200, PdhMoreData = 0x800007D2;

    private static readonly HashSet<string> VideoApps = new(StringComparer.OrdinalIgnoreCase)
    {
        "chrome", "msedge", "firefox", "brave", "opera", "opera_gx", "vivaldi", "arc", "chromium",
        "vlc", "mpv", "mpc-hc", "mpc-hc64", "mpc-be", "mpc-be64", "potplayer", "potplayermini", "potplayermini64",
        "wmplayer", "Video.UI", "Microsoft.Media.Player", "Netflix", "PrimeVideo", "Disney", "kodi", "plex", "stremio",
        "PowerPnt", "POWERPNT", "Teams", "ms-teams", "Zoom",
    };

    private nint query, counter;
    private bool failed, ready;
    private uint lastPid;
    private int hits;
    private readonly Dictionary<uint, string> names = new();

    /// <summary>Is the full-screen app with this process id a game? 0: nothing is full screen.</summary>
    public bool IsGame(uint pid)
    {
        if (pid == 0)
        {
            hits = 0;
            lastPid = 0;
            return false;
        }
        if (pid != lastPid)
        {
            lastPid = pid;
            hits = 0;
        }
        if (IsVideoApp(pid)) return false;

        bool exclusive = SHQueryUserNotificationState(out int state) == 0 && state == RunningD3DFullScreen;
        double gpu = ThreeD(pid);
        bool looks = exclusive || gpu > 18;
        hits = looks ? Math.Min(hits + 1, 6) : Math.Max(hits - 1, 0);
        return hits >= 2;
    }

    private bool IsVideoApp(uint pid)
    {
        if (!names.TryGetValue(pid, out string? name))
        {
            try { name = Process.GetProcessById((int)pid).ProcessName; }
            catch { name = ""; }
            if (names.Count > 64) names.Clear();
            names[pid] = name;
        }
        return VideoApps.Contains(name);
    }

    /// <summary>How busy this process keeps the 3D engines, in percent (0 on the first reading).</summary>
    private double ThreeD(uint pid)
    {
        if (failed) return 0;
        try
        {
            if (query == 0)
            {
                if (PdhOpenQuery(null, 0, out query) != 0 ||
                    PdhAddEnglishCounter(query, @"\GPU Engine(*)\Utilization Percentage", 0, out counter) != 0)
                {
                    failed = true;
                    return 0;
                }
            }
            if (PdhCollectQueryData(query) != 0) return 0;
            if (!ready) { ready = true; return 0; } // a rate needs two readings

            uint size = 0;
            if (PdhGetFormattedCounterArray(counter, PdhFmtDouble, ref size, out uint count, 0) != PdhMoreData || size == 0) return 0;
            nint buffer = Marshal.AllocHGlobal((int)size);
            try
            {
                if (PdhGetFormattedCounterArray(counter, PdhFmtDouble, ref size, out count, buffer) != 0) return 0;
                int item = IntPtr.Size == 8 ? 24 : 16;
                int valueAt = IntPtr.Size == 8 ? 16 : 8;
                string mine = $"pid_{pid}_";
                double total = 0;
                for (int i = 0; i < count; i++)
                {
                    nint at = buffer + i * item;
                    string? name = Marshal.PtrToStringUni(Marshal.ReadIntPtr(at));
                    if (name == null || !name.Contains(mine, StringComparison.Ordinal) || !name.Contains("engtype_3D", StringComparison.OrdinalIgnoreCase)) continue;
                    total += BitConverter.Int64BitsToDouble(Marshal.ReadInt64(at + valueAt));
                }
                return Math.Clamp(total, 0, 100);
            }
            finally
            {
                Marshal.FreeHGlobal(buffer);
            }
        }
        catch
        {
            failed = true; // no counters on this PC: only Windows' own full-screen flag counts
            return 0;
        }
    }

    public void Dispose()
    {
        if (query != 0) PdhCloseQuery(query);
        query = 0;
    }
}
