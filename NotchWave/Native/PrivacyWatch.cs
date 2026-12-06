using System.Diagnostics;
using Microsoft.UI.Dispatching;
using Microsoft.Win32;

namespace NotchWave.Native;

/// <summary>One app's use of the camera or microphone: in use now, or when it last stopped.</summary>
internal sealed record PrivacyUse(bool Camera, string App, bool Active, DateTime? Since, DateTime? Stopped);

/// <summary>
/// Is an app using the camera or the microphone right now? Windows keeps that in the
/// registry for its own privacy indicator (CapabilityAccessManager\ConsentStore): every
/// app that used the webcam or microphone has a key, and while it's still in use its
/// LastUsedTimeStop is 0. Read every 1.5 s, off the UI thread; Changed fires (on the
/// UI thread) only when something changes, with the name of the app that started.
/// </summary>
internal sealed class PrivacyWatch : IDisposable
{
    private const string Store = @"Software\Microsoft\Windows\CurrentVersion\CapabilityAccessManager\ConsentStore";

    private readonly DispatcherQueue ui;
    private readonly CancellationTokenSource stop = new();
    private (string? Camera, string? Mic) last = (null, null);

    /// <summary>Camera in use (by which app), microphone in use (by which app).</summary>
    public event Action<string?, string?>? Changed;

    public PrivacyWatch(DispatcherQueue ui)
    {
        this.ui = ui;
        _ = Task.Run(Loop);
    }

    private async Task Loop()
    {
        while (!stop.IsCancellationRequested)
        {
            try
            {
                var now = (InUse("webcam"), InUse("microphone"));
                if (now != last)
                {
                    last = now;
                    ui.TryEnqueue(() => Changed?.Invoke(now.Item1, now.Item2));
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"privacy: {ex.Message}");
            }
            try { await Task.Delay(1500, stop.Token); } catch (OperationCanceledException) { }
        }
    }

    /// <summary>The name of an app using <paramref name="capability"/> now, or null.</summary>
    private static string? InUse(string capability)
    {
        using var root = Registry.CurrentUser.OpenSubKey($@"{Store}\{capability}");
        if (root == null) return null;
        foreach (string name in root.GetSubKeyNames())
        {
            using var app = root.OpenSubKey(name);
            if (app == null) continue;
            if (name == "NonPackaged")
            {
                // Desktop apps: one key per program, named by its path with \ written as #.
                foreach (string exe in app.GetSubKeyNames())
                {
                    using var e = app.OpenSubKey(exe);
                    if (Active(e)) return Pretty(exe.Replace('#', '\\'));
                }
            }
            else if (Active(app))
            {
                return Pretty(name);
            }
        }
        return null;
    }

    private static bool Active(RegistryKey? key)
    {
        if (key == null) return false;
        long start = Convert.ToInt64(key.GetValue("LastUsedTimeStart") ?? 0L);
        long end = Convert.ToInt64(key.GetValue("LastUsedTimeStop") ?? 0L);
        return start > 0 && end == 0;
    }

    /// <summary>"C:\…\Zoom.exe" → "Zoom"; "Microsoft.WindowsCamera_8wekyb3d8bbwe" → "Camera".</summary>
    private static string Pretty(string name)
    {
        if (name.Contains('\\')) return Path.GetFileNameWithoutExtension(name);
        string package = name.Split('_')[0];
        string last = package[(package.LastIndexOf('.') + 1)..];
        if (last.StartsWith("Windows", StringComparison.Ordinal) && last.Length > 7) last = last[7..]; // WindowsCamera → Camera
        return last;
    }

    /// <summary>
    /// Every app using the camera or microphone now, and those that used them in the last
    /// day (most recent first). Quick: a few registry reads.
    /// </summary>
    public static List<PrivacyUse> Snapshot()
    {
        var all = new List<PrivacyUse>();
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
                            using var e = app.OpenSubKey(exe);
                            Add(all, e, camera, Pretty(exe.Replace('#', '\\')));
                        }
                    }
                    else
                    {
                        Add(all, app, camera, Pretty(name));
                    }
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"privacy: {ex.Message}");
            }
        }
        var dayAgo = DateTime.Now.AddDays(-1);
        return all
            .Where(u => u.Active || u.Stopped > dayAgo)
            .OrderByDescending(u => u.Active)
            .ThenByDescending(u => u.Active ? u.Since : u.Stopped)
            .ToList();
    }

    private static void Add(List<PrivacyUse> all, RegistryKey? key, bool camera, string app)
    {
        if (key == null) return;
        long start = Convert.ToInt64(key.GetValue("LastUsedTimeStart") ?? 0L);
        long end = Convert.ToInt64(key.GetValue("LastUsedTimeStop") ?? 0L);
        if (start <= 0) return;
        DateTime? Time(long t) { try { return t > 0 ? DateTime.FromFileTime(t) : null; } catch { return null; } }
        all.Add(new PrivacyUse(camera, app, end == 0, Time(start), Time(end)));
    }

    public void Dispose() => stop.Cancel();
}
