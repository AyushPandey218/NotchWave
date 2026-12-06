using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.UI.Dispatching;
using Microsoft.Win32;
using NAudio.CoreAudioApi;
using NAudio.CoreAudioApi.Interfaces;

namespace NotchWave.Native;

internal sealed record PrivacyUse(bool Camera, string App, bool Active, DateTime? Since, DateTime? Stopped);

/// <summary>Live mic capture sessions and validated Windows camera usage records.</summary>
internal sealed class PrivacyWatch : IDisposable
{
    private const string Store = @"Software\Microsoft\Windows\CurrentVersion\CapabilityAccessManager\ConsentStore";
    private static IReadOnlyList<PrivacyUse> latest = Array.Empty<PrivacyUse>();
    private readonly DispatcherQueue ui;
    private readonly CancellationTokenSource stop = new();
    private string? lastKey;
    public event Action<IReadOnlyList<PrivacyUse>>? Changed;
    public PrivacyWatch(DispatcherQueue ui) { this.ui = ui; _ = Task.Run(Loop); }
    private async Task Loop()
    {
        while (!stop.IsCancellationRequested)
        {
            try
            {
                var all = ReadSnapshot();
                Volatile.Write(ref latest, all);
                string key = string.Join("|", all.Select(u => $"{u.Camera}:{u.App}:{u.Active}:{u.Since?.Ticks}:{u.Stopped?.Ticks}"));
                if (key != lastKey)
                {
                    lastKey = key;
                    var active = all.Where(u => u.Active).ToArray();
                    ui.TryEnqueue(() => { if (!stop.IsCancellationRequested) Changed?.Invoke(active); });
                }
            }
            catch (Exception ex) { Debug.WriteLine($"privacy: {ex.Message}"); }
            try { await Task.Delay(1000, stop.Token); } catch (OperationCanceledException) { }
        }
    }
    // UI readers share the worker's result; no registry/COM/process reads on the UI thread.
    public static List<PrivacyUse> Snapshot() => Volatile.Read(ref latest).ToList();
    private sealed record Running(int Id, string Name, string? Path, string? Package, DateTime? Started);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetPackageFamilyName(nint process, ref uint length, StringBuilder? name);
    private static List<Running> Processes()
    {
        var list = new List<Running>();
        foreach (var process in Process.GetProcesses())
        using (process)
        {
            try
            {
                string? path = null, package = null;
                DateTime? started = null;
                try { path = process.MainModule?.FileName; } catch { }
                try { started = process.StartTime; } catch { }
                try
                {
                    uint length = 0;
                    if (GetPackageFamilyName(process.Handle, ref length, null) == 122 && length < 1024)
                    {
                        var buffer = new StringBuilder((int)length);
                        if (GetPackageFamilyName(process.Handle, ref length, buffer) == 0) package = buffer.ToString();
                    }
                }
                catch { }
                list.Add(new Running(process.Id, process.ProcessName, path, package, started));
            }
            catch { }
        }
        return list;
    }
    private static HashSet<int>? CaptureProcesses()
    {
        try
        {
            var active = new HashSet<int>();
            using var enumerator = new MMDeviceEnumerator();
            foreach (var device in enumerator.EnumerateAudioEndPoints(DataFlow.Capture, DeviceState.Active))
            using (device)
            {
                var sessions = device.AudioSessionManager.Sessions;
                for (int i = 0; i < sessions.Count; i++)
                {
                    using var session = sessions[i];
                    if (session.State == AudioSessionState.AudioSessionStateActive && session.GetProcessID > 0)
                        active.Add((int)session.GetProcessID);
                }
            }
            return active;
        }
        catch (Exception ex) { Debug.WriteLine($"privacy capture: {ex.Message}"); return null; }
    }
    internal static bool IsLiveRecord(long start, long? end, DateTime boot, DateTime now)
    {
        var since = Time(start);
        return end == 0 && since >= boot && since <= now.AddSeconds(2);
    }
    private static DateTime? Time(long value)
    {
        try { return value > 0 ? DateTime.FromFileTimeUtc(value).ToLocalTime() : null; } catch { return null; }
    }
    private static List<PrivacyUse> ReadSnapshot()
    {
        var now = DateTime.Now;
        var boot = now - TimeSpan.FromMilliseconds(Environment.TickCount64);
        var running = Processes();
        var capture = CaptureProcesses();
        var all = new List<PrivacyUse>();
        var mappedCapture = new HashSet<int>();
        foreach (var (capability, camera) in new[] { ("webcam", true), ("microphone", false) })
        {
            try
            {
                using var root = Registry.CurrentUser.OpenSubKey($@"{Store}\{capability}");
                if (root == null) continue;
                foreach (string name in root.GetSubKeyNames())
                {
                    using var app = root.OpenSubKey(name);
                    if (app == null) continue;
                    if (name == "NonPackaged")
                    {
                        foreach (string exe in app.GetSubKeyNames())
                        {
                            using var entry = app.OpenSubKey(exe);
                            Read(entry, exe.Replace('#', '\\'), true, camera, 0);
                        }
                    }
                    else Read(app, name, false, camera, 0);
                }
            }
            catch (Exception ex) { Debug.WriteLine($"privacy registry: {ex.Message}"); }
        }
        if (capture != null)
        foreach (var process in running.Where(p => capture.Contains(p.Id) && !mappedCapture.Contains(p.Id)))
        {
            string name = Pretty(process.Path ?? process.Name);
            if (!all.Any(u => !u.Camera && u.Active && u.App.Equals(name, StringComparison.OrdinalIgnoreCase)))
                all.Add(new PrivacyUse(false, name, true, null, null));
        }
        return all.Distinct().Where(u => u.Active || u.Stopped > now.AddDays(-1))
            .OrderByDescending(u => u.Active).ThenByDescending(u => u.Active ? u.Since : u.Stopped).ToList();
        void Read(RegistryKey? key, string identity, bool desktop, bool camera, int depth)
        {
            if (key == null || depth > 4) return;
            try
            {
                long start = key.GetValue("LastUsedTimeStart") is long s ? s : 0;
                long? end = key.GetValue("LastUsedTimeStop") is long e ? e : null;
                var since = Time(start);
                if (since != null)
                {
                    var matches = running.Where(p => desktop
                        ? string.Equals(p.Path, identity, StringComparison.OrdinalIgnoreCase)
                        : string.Equals(p.Package, identity, StringComparison.OrdinalIgnoreCase)).ToArray();
                    bool aliveAtStart = matches.Any(p => p.Started == null || p.Started <= since.Value.AddSeconds(2));
                    bool active = camera || capture == null
                        ? IsLiveRecord(start, end, boot, now) && aliveAtStart
                        : matches.Any(p => capture.Contains(p.Id));
                    if (!camera && active && capture != null)
                        foreach (var process in matches.Where(p => capture.Contains(p.Id))) mappedCapture.Add(process.Id);
                    var stopped = end is long t && t >= start ? Time(t) : null;
                    all.Add(new PrivacyUse(camera, Pretty(identity), active,
                        active && !IsLiveRecord(start, end, boot, now) ? null : since, stopped));
                }
                foreach (string child in key.GetSubKeyNames())
                {
                    using var entry = key.OpenSubKey(child);
                    Read(entry, identity, desktop, camera, depth + 1);
                }
            }
            catch (Exception ex) { Debug.WriteLine($"privacy entry: {ex.Message}"); }
        }
    }
    private static string Pretty(string name)
    {
        if (name.Contains('\\')) return Path.GetFileNameWithoutExtension(name);
        string package = name.Split('_')[0];
        string last = package[(package.LastIndexOf('.') + 1)..];
        return last.StartsWith("Windows", StringComparison.Ordinal) && last.Length > 7 ? last[7..] : last;
    }
    public void Dispose() => stop.Cancel();
}
