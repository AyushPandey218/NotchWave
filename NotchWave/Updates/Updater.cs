using System.Diagnostics;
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
/// </summary>
public sealed class Updater
{
    public const string Repository = "https://github.com/AyushPandey218/NotchWave";

    private readonly UpdateManager manager = new(new GithubSource(Repository, null, false));
    private UpdateInfo? ready;
    private bool busy;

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
        try
        {
            Set("Checking for updates…");
            var info = await manager.CheckForUpdatesAsync();
            if (info == null)
            {
                Set($"You're up to date (version {Version}).");
                return;
            }
            string v = info.TargetFullRelease.Version.ToString();
            await manager.DownloadUpdatesAsync(info, p => Set($"Downloading version {v}… {p}%"));
            ready = info;
            Set($"Version {v} is ready. Restart NotchWave to update.");
            Ready?.Invoke(v);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"updates: {ex.Message}");
            Set("Couldn't check for updates. Check your internet and try again.");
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
        Changed?.Invoke();
    }
}
