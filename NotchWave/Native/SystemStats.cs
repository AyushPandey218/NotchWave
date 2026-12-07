using System.Net.NetworkInformation;
using System.Runtime.InteropServices;

namespace NotchWave.Native;

/// <summary>
/// How busy the PC is, read once a second while someone is looking: CPU and GPU use (%),
/// memory in use, and network speed down and up. Keeps the last minute of each for the
/// little graphs. Everything comes from Windows itself (no admin rights, no drivers):
/// GetSystemTimes for the CPU, the "GPU Engine" performance counters for the GPU (the same
/// numbers Task Manager shows), GlobalMemoryStatusEx for memory, and the network adapters'
/// byte counts. Temperatures aren't included: Windows doesn't give them out reliably
/// without admin rights or the graphics card maker's own tools.
/// </summary>
internal sealed class SystemStats : IDisposable
{
    public const int History = 60;

    public readonly Queue<double> Cpu = new(), Gpu = new(), Down = new();
    public double CpuNow { get; private set; } = double.NaN;
    public double GpuNow { get; private set; } = double.NaN;
    public double MemoryUsed { get; private set; }   // bytes
    public double MemoryTotal { get; private set; }  // bytes
    public double DownNow { get; private set; } = double.NaN; // bytes per second
    public double UpNow { get; private set; } = double.NaN;

    private long lastIdle, lastKernel, lastUser;
    private long lastReceived = -1, lastSent;
    private DateTime lastNetwork;
    private nint gpuQuery, gpuCounter;
    private bool gpuReady, gpuFailed;

    /// <summary>Takes a new reading (call about once a second).</summary>
    public void Sample()
    {
        SampleCpu();
        SampleGpu();
        SampleMemory();
        SampleNetwork();
    }

    private static void Push(Queue<double> q, double v)
    {
        if (double.IsNaN(v)) return;
        q.Enqueue(v);
        while (q.Count > History) q.Dequeue();
    }

    // ---------- CPU ----------

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetSystemTimes(out long idle, out long kernel, out long user);

    private void SampleCpu()
    {
        if (!GetSystemTimes(out long idle, out long kernel, out long user)) return;
        if (lastKernel != 0)
        {
            long busy = (kernel - lastKernel) + (user - lastUser); // kernel time includes idle time
            long rest = idle - lastIdle;
            if (busy > 0)
            {
                CpuNow = Math.Clamp((1 - rest / (double)busy) * 100, 0, 100);
                Push(Cpu, CpuNow);
            }
        }
        lastIdle = idle;
        lastKernel = kernel;
        lastUser = user;
    }

    // ---------- GPU (Task Manager's "GPU Engine" counters, 3D engines) ----------

    [DllImport("pdh.dll", CharSet = CharSet.Unicode)] private static extern uint PdhOpenQuery(string? source, nint user, out nint query);
    [DllImport("pdh.dll", CharSet = CharSet.Unicode)] private static extern uint PdhAddEnglishCounter(nint query, string path, nint user, out nint counter);
    [DllImport("pdh.dll")] private static extern uint PdhCollectQueryData(nint query);
    [DllImport("pdh.dll", CharSet = CharSet.Unicode)] private static extern uint PdhGetFormattedCounterArray(nint counter, uint format, ref uint size, out uint count, nint buffer);
    [DllImport("pdh.dll")] private static extern uint PdhCloseQuery(nint query);
    private const uint PdhFmtDouble = 0x200, PdhMoreData = 0x800007D2;

    private void SampleGpu()
    {
        if (gpuFailed) return;
        try
        {
            if (gpuQuery == 0)
            {
                if (PdhOpenQuery(null, 0, out gpuQuery) != 0 ||
                    PdhAddEnglishCounter(gpuQuery, @"\GPU Engine(*)\Utilization Percentage", 0, out gpuCounter) != 0)
                {
                    gpuFailed = true;
                    return;
                }
            }
            if (PdhCollectQueryData(gpuQuery) != 0) return;
            if (!gpuReady) { gpuReady = true; return; } // a rate needs two readings

            uint size = 0;
            uint status = PdhGetFormattedCounterArray(gpuCounter, PdhFmtDouble, ref size, out uint count, 0);
            if (status != PdhMoreData || size == 0) return;
            nint buffer = Marshal.AllocHGlobal((int)size);
            try
            {
                if (PdhGetFormattedCounterArray(gpuCounter, PdhFmtDouble, ref size, out count, buffer) != 0) return;
                // Each item: the instance name (a pointer), then the value (status, then a double, 8-aligned).
                int item = IntPtr.Size == 8 ? 24 : 16;
                int valueAt = IntPtr.Size == 8 ? 16 : 8;
                double total = 0;
                for (int i = 0; i < count; i++)
                {
                    nint at = buffer + i * item;
                    string? name = Marshal.PtrToStringUni(Marshal.ReadIntPtr(at));
                    if (name == null || !name.Contains("engtype_3D", StringComparison.OrdinalIgnoreCase)) continue;
                    total += BitConverter.Int64BitsToDouble(Marshal.ReadInt64(at + valueAt));
                }
                GpuNow = Math.Clamp(total, 0, 100);
                Push(Gpu, GpuNow);
            }
            finally
            {
                Marshal.FreeHGlobal(buffer);
            }
        }
        catch
        {
            gpuFailed = true; // no counters on this PC: the tile says so
        }
    }

    public bool GpuAvailable => !gpuFailed;

    // ---------- memory ----------

    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryStatus
    {
        public uint Length, Load;
        public ulong TotalPhys, AvailPhys, TotalPageFile, AvailPageFile, TotalVirtual, AvailVirtual, AvailExtendedVirtual;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GlobalMemoryStatusEx(ref MemoryStatus status);

    private void SampleMemory()
    {
        var m = new MemoryStatus { Length = (uint)Marshal.SizeOf<MemoryStatus>() };
        if (!GlobalMemoryStatusEx(ref m)) return;
        MemoryTotal = m.TotalPhys;
        MemoryUsed = m.TotalPhys - m.AvailPhys;
    }

    // ---------- network ----------

    private void SampleNetwork()
    {
        long received = 0, sent = 0;
        try
        {
            foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (nic.OperationalStatus != OperationalStatus.Up || nic.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel) continue;
                var stats = nic.GetIPStatistics();
                received += stats.BytesReceived;
                sent += stats.BytesSent;
            }
        }
        catch (NetworkInformationException)
        {
            return;
        }
        var now = DateTime.UtcNow;
        if (lastReceived >= 0)
        {
            double seconds = Math.Max(0.2, (now - lastNetwork).TotalSeconds);
            DownNow = Math.Max(0, (received - lastReceived) / seconds);
            UpNow = Math.Max(0, (sent - lastSent) / seconds);
            Push(Down, DownNow);
        }
        lastReceived = received;
        lastSent = sent;
        lastNetwork = now;
    }

    public void Dispose()
    {
        if (gpuQuery != 0) PdhCloseQuery(gpuQuery);
        gpuQuery = 0;
    }
}
