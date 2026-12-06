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
/// UI thread) whenever any app starts or stops, with every app in use.
/// </summary>
internal sealed class PrivacyWatch : IDisposable
{
    private const string Store = @"Software\Microsoft\Windows\CurrentVersion\CapabilityAccessManager\ConsentStore";

    private readonly DispatcherQueue ui;
    private readonly CancellationTokenSource stop = new();
    private string lastKey = "";

    /// <summary>The apps using the camera or microphone now, whenever that set changes.</summary>
    public event Action<IReadOnlyList<PrivacyUse>>? Changed;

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
                // Every app in use now (camera and mic), so a second app starting, or one of
                // two stopping, is a change too — not just the first one.
                var active = Snapshot().Where(u => u.Active).ToList();
                string key = string.Join("|", active.Select(u => $"{(u.Camera ? 'c' : 'm')}:{u.App}").OrderBy(k => k));
                if (key != lastKey)
                {
                    lastKey = key;
                    ui.TryEnqueue(() => Changed?.Invoke(active));
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"privacy: {ex.Message}");
            }
            try { await Task.Delay(1500, stop.Token); } catch (OperationCanceledException) { }
        }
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

    /// <summary>"C:\…\Zoom.exe" → "Zoom"; "Microsoft.WindowsCamera_8wekyb3d8bbwe" → "Camera".</summary>
    private static string Pretty(string name)
    {
        if (name.Contains('\\')) return Path.GetFileNameWithoutExtension(name);
        string package = name.Split('_')[0];
        string last = package[(package.LastIndexOf('.') + 1)..];
        if (last.StartsWith("Windows", StringComparison.Ordinal) && last.Length > 7) last = last[7..]; // WindowsCamera → Camera
        return last;
    }

    public void Dispose() => stop.Cancel();
}
