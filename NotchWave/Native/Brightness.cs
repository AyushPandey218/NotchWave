using System.Diagnostics;
using System.Management;
using System.Runtime.InteropServices;

namespace NotchWave.Native;

/// <summary>
/// Screen brightness: laptop screens through Windows (WMI), external monitors
/// through DDC/CI, the same channel as the monitor's own buttons. Monitors
/// with DDC/CI switched off in their menu can't be changed.
/// </summary>
internal static class Brightness
{
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct PHYSICAL_MONITOR
    {
        public nint hPhysicalMonitor;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string szPhysicalMonitorDescription;
    }

    private delegate bool MonitorEnumProc(nint monitor, nint hdc, nint rect, nint data);
    [DllImport("user32.dll")] private static extern bool EnumDisplayMonitors(nint hdc, nint clip, MonitorEnumProc proc, nint data);
    [DllImport("dxva2.dll")] private static extern bool GetNumberOfPhysicalMonitorsFromHMONITOR(nint monitor, out uint count);
    [DllImport("dxva2.dll")] private static extern bool GetPhysicalMonitorsFromHMONITOR(nint monitor, uint count, [Out] PHYSICAL_MONITOR[] monitors);
    [DllImport("dxva2.dll")] private static extern bool DestroyPhysicalMonitors(uint count, PHYSICAL_MONITOR[] monitors);
    [DllImport("dxva2.dll")] private static extern bool GetMonitorBrightness(nint monitor, out uint min, out uint current, out uint max);
    [DllImport("dxva2.dll")] private static extern bool SetMonitorBrightness(nint monitor, uint value);

    private static readonly object gate = new();
    private static int? pending;

    /// <summary>The first screen's brightness, 0..100, or null if no screen can report it.</summary>
    public static int? Get()
    {
        try
        {
            using var search = new ManagementObjectSearcher(new ManagementScope(@"root\WMI"), new SelectQuery("WmiMonitorBrightness"));
            foreach (ManagementObject m in search.Get()) return Convert.ToInt32(m["CurrentBrightness"]);
        }
        catch { }

        int? result = null;
        ForEachMonitor(h =>
        {
            if (result == null && GetMonitorBrightness(h, out uint min, out uint cur, out uint max) && max > min)
            {
                result = (int)Math.Round((cur - min) * 100.0 / (max - min));
            }
        });
        return result;
    }

    /// <summary>
    /// Sets every screen. DDC/CI is slow (tens of ms per monitor), so this runs in
    /// the background and only the latest value is sent while a slider is dragged.
    /// </summary>
    public static void Set(int percent)
    {
        lock (gate)
        {
            bool running = pending != null;
            pending = Math.Clamp(percent, 0, 100);
            if (running) return;
        }
        Task.Run(() =>
        {
            while (true)
            {
                int value;
                lock (gate)
                {
                    if (pending == null) return;
                    value = pending.Value;
                }
                Apply(value);
                lock (gate)
                {
                    if (pending == value)
                    {
                        pending = null;
                        return;
                    }
                }
            }
        });
    }

    private static void Apply(int percent)
    {
        try
        {
            using var methods = new ManagementClass(new ManagementScope(@"root\WMI"), new ManagementPath("WmiMonitorBrightnessMethods"), null);
            foreach (ManagementObject m in methods.GetInstances()) m.InvokeMethod("WmiSetBrightness", new object[] { (uint)1, (byte)percent });
        }
        catch { }

        ForEachMonitor(h =>
        {
            if (GetMonitorBrightness(h, out uint min, out _, out uint max) && max > min)
            {
                SetMonitorBrightness(h, (uint)(min + (max - min) * percent / 100.0));
            }
        });
    }

    private static void ForEachMonitor(Action<nint> act)
    {
        try
        {
            EnumDisplayMonitors(0, 0, (monitor, _, _, _) =>
            {
                if (!GetNumberOfPhysicalMonitorsFromHMONITOR(monitor, out uint n) || n == 0) return true;
                var list = new PHYSICAL_MONITOR[n];
                if (!GetPhysicalMonitorsFromHMONITOR(monitor, n, list)) return true;
                foreach (var pm in list) act(pm.hPhysicalMonitor);
                DestroyPhysicalMonitors(n, list);
                return true;
            }, 0);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"brightness: {ex.Message}");
        }
    }
}
