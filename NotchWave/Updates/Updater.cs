using System.Diagnostics;
using Microsoft.UI.Dispatching;
using Velopack;
using Velopack.Sources;

namespace NotchWave.Updates;

/// <summary>
/// Keeps NotchWave up to date from its GitHub releases. Checks a little after start-up
/// and then every few hours; when there's a newer release it downloads it quietly in
/// the background and says so. The new version goes in when NotchWave restarts
/// ("Restart to update", or simply the next time it starts).
///
/// Only works in the installed app; a dev build ("dotnet run") says so instead.
///
/// Velopack reports download progress from a background thread, so everything this
/// class tells the app (Changed, Ready) is passed to the UI thread first. Touching the
/// window from that thread used to throw and kill the download in 0.1.2.
/// </summary>
public sealed class Updater
{
    public const string Repository = "https://github.com/AyushPandey218/NotchWave";

    private readonly UpdateManager manager = new(new GithubSource(Repository, null, false));
    private UpdateInfo? ready;
    private bool busy;
    private DispatcherQueue? ui = DispatcherQueue.GetForCurrentThread();

    /// <summary>A short line for the General page: "Up to date", "Downloading 0.2.0…".</summary>
    public string Status { get; private set; } = "";

    public bool Installed => manager.IsInstalled;
    public string Version => manager.CurrentVersion?.ToString() ?? "dev build";
    public string? ReadyVersion => ready?.TargetFullRelease.Version.ToString();

    /// <summary>Something changed (status text, or an update became ready).</summary>
    public event Action? Changed;

    /// <summary>A new version finished downloading (its number).</summary>
    public event Action<string>? Ready;

    public async Task CheckAsync()
    {
        if (busy) return;
        ui ??= DispatcherQueue.GetForCurrentThread();
        if (!Installed)
        {
            Set("Updates work in the installed app (this is a dev build).");
            return;
        }
        if (ready != null)
        {
            Set($"Version {ReadyVersion} is ready. Restart NotchWave to update.");
            return;
        }
        busy = true;
        UpdateInfo? info = null;
        try
        {
            Set("Checking for updates…");
            info = await manager.CheckForUpdatesAsync();
            if (info == null)
            {
                Set($"You're up to date (version {Version}).");
                return;
            }
            string v = info.TargetFullRelease.Version.ToString();
            int shown = -1;
            await manager.DownloadUpdatesAsync(info, p =>
            {
                if (p == shown) return;   // only when the percentage moves
                shown = p;
                Set($"Downloading version {v}… {p}%");
            });
            ready = info;
            Set($"Version {v} is ready. Restart NotchWave to update.");
            OnUi(() => Ready?.Invoke(v));
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"updates: {ex}");
            Set(info == null
                ? "Couldn't check for updates. Check your internet and try again."
                : $"Couldn't download version {info.TargetFullRelease.Version}. Try again in a moment.");
        }
        finally
        {
            busy = false;
        }
    }

    /// <summary>Closes NotchWave, puts the new version in, and starts it again.</summary>
    public void RestartToUpdate()
    {
        if (ready != null) manager.ApplyUpdatesAndRestart(ready);
    }

    private void Set(string status)
    {
        Status = status;
        OnUi(() => Changed?.Invoke());
    }

    /// <summary>Runs on the UI thread; a listener's mistake never reaches Velopack.</summary>
    private void OnUi(Action action)
    {
        void Safe()
        {
            try { action(); }
            catch (Exception ex) { Debug.WriteLine($"updates (listener): {ex.Message}"); }
        }
        if (ui == null || ui.HasThreadAccess) Safe();
        else ui.TryEnqueue(Safe);
    }
}
