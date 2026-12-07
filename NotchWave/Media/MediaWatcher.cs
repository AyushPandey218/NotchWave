using System.Diagnostics;
using Microsoft.UI.Dispatching;
using Windows.Media.Control;
using Windows.Storage.Streams;

namespace NotchWave.Media;

/// <summary>A snapshot of what's playing right now.</summary>
public sealed record NowPlaying(
    string Title,
    string Artist,
    string AppId,
    bool IsPlaying,
    TimeSpan Position,
    TimeSpan Duration,
    DateTimeOffset PositionAt,
    double Rate,
    byte[]? Art,
    string ArtKey)
{
    /// <summary>Playing in a web browser (a video, usually): offer ±15 s instead of previous/next.</summary>
    public bool IsBrowser => MediaWatcher.IsBrowser(AppId);

    /// <summary>Where playback is now, estimated from the last position the app reported.</summary>
    public TimeSpan EstimatedPosition
    {
        get
        {
            if (!IsPlaying || PositionAt == default) return Clamp(Position);
            var since = DateTimeOffset.Now - PositionAt;
            return Clamp(Position + TimeSpan.FromTicks((long)(since.Ticks * Rate)));
        }
    }

    public bool HasTimeline => Duration > TimeSpan.FromSeconds(1);

    private TimeSpan Clamp(TimeSpan t) =>
        t < TimeSpan.Zero ? TimeSpan.Zero : (HasTimeline && t > Duration ? Duration : t);
}

/// <summary>
/// Follows Windows' own media controls (the same source as the volume pop-up),
/// so it works with Spotify, browsers, Apple Music, VLC and most other players.
/// </summary>
public sealed class MediaWatcher : IDisposable
{
    private readonly DispatcherQueue ui;
    private readonly SemaphoreSlim refreshing = new(1, 1);
    private GlobalSystemMediaTransportControlsSessionManager? manager;
    private GlobalSystemMediaTransportControlsSession? session;
    private string artKey = "";
    private byte[]? art;
    private bool disposed;
    private bool includeBrowsers = true;

    /// <summary>When off, videos and music in web browsers are ignored.</summary>
    public bool IncludeBrowsers
    {
        get => includeBrowsers;
        set
        {
            if (includeBrowsers == value) return;
            includeBrowsers = value;
            if (manager != null) Follow(Pick());
        }
    }

    public static bool IsBrowser(string appId)
    {
        string id = appId.ToLowerInvariant();
        return id.Contains("chrome") || id.Contains("msedge") || id.Contains("brave") || id.Contains("firefox")
            || id.Contains("opera") || id.Contains("vivaldi") || id.Contains("arc");
    }

    /// <summary>Windows' current player, or, if that's a browser we're ignoring, another one.</summary>
    private GlobalSystemMediaTransportControlsSession? Pick()
    {
        var current = manager?.GetCurrentSession();
        if (current == null || includeBrowsers || !IsBrowser(current.SourceAppUserModelId ?? "")) return current;
        return manager!.GetSessions().FirstOrDefault(s => !IsBrowser(s.SourceAppUserModelId ?? ""));
    }

    /// <summary>Raised on the UI thread. Null means nothing is playing.</summary>
    public event Action<NowPlaying?>? Changed;

    public MediaWatcher(DispatcherQueue ui)
    {
        this.ui = ui;
        // Players only report their position now and then (play, pause, seek…), so the
        // lyrics run on an estimate in between. Every two seconds while something plays,
        // compare with the player's own position and pass on a correction if it has drifted.
        checkTimer = ui.CreateTimer();
        checkTimer.Interval = TimeSpan.FromSeconds(2);
        checkTimer.Tick += (_, _) => CheckDrift();
        checkTimer.Start();
    }

    private readonly DispatcherQueueTimer checkTimer;
    private NowPlaying? last;

    private void CheckDrift()
    {
        var s = session;
        var np = last;
        if (s == null || np == null || !np.IsPlaying || disposed) return;
        try
        {
            var timeline = s.GetTimelineProperties();
            var at = When(timeline.LastUpdatedTime);
            var reported = timeline.Position - timeline.StartTime + (DateTimeOffset.Now - at) * np.Rate;
            if (Math.Abs((reported - np.EstimatedPosition).TotalSeconds) > 0.25) _ = Refresh();
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"media: drift check failed: {ex.Message}");
        }
    }

    /// <summary>When the player says its position was taken; "now" if it gives no time or one from the future.</summary>
    private static DateTimeOffset When(DateTimeOffset reported)
    {
        var now = DateTimeOffset.Now;
        return reported == default || reported > now + TimeSpan.FromSeconds(1) || reported < now - TimeSpan.FromDays(1) ? now : reported;
    }

    public async Task StartAsync()
    {
        try
        {
            manager = await GlobalSystemMediaTransportControlsSessionManager.RequestAsync();
            manager.CurrentSessionChanged += (_, _) => ui.TryEnqueue(() => Follow(Pick()));
            manager.SessionsChanged += (_, _) => ui.TryEnqueue(() => Follow(Pick()));
            Follow(Pick());
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"media: couldn't reach Windows media controls: {ex.Message}");
            Publish(null);
        }
    }

    public Task PlayPause() => Do(s => s.TryTogglePlayPauseAsync().AsTask());
    public Task Next() => Do(s => s.TrySkipNextAsync().AsTask());
    public Task Previous() => Do(s => s.TrySkipPreviousAsync().AsTask());

    /// <summary>Jumps forward or back, e.g. ±15 s in a video.</summary>
    public Task Seek(TimeSpan by) => Do(s =>
    {
        var t = s.GetTimelineProperties();
        var to = t.Position + by;
        if (to < t.StartTime) to = t.StartTime;
        if (to > t.EndTime) to = t.EndTime;
        return s.TryChangePlaybackPositionAsync(to.Ticks).AsTask();
    });

    private async Task Do(Func<GlobalSystemMediaTransportControlsSession, Task<bool>> action)
    {
        var s = session;
        if (s == null) return;
        try { await action(s); }
        catch (Exception ex) { Debug.WriteLine($"media: command failed: {ex.Message}"); }
    }

    private void Follow(GlobalSystemMediaTransportControlsSession? next)
    {
        if (disposed) return;
        if (!ReferenceEquals(next, session))
        {
            if (session != null)
            {
                session.MediaPropertiesChanged -= OnSessionChanged;
                session.PlaybackInfoChanged -= OnSessionChanged;
                session.TimelinePropertiesChanged -= OnSessionChanged;
            }
            session = next;
            if (session != null)
            {
                session.MediaPropertiesChanged += OnSessionChanged;
                session.PlaybackInfoChanged += OnSessionChanged;
                session.TimelinePropertiesChanged += OnSessionChanged;
            }
        }
        _ = Refresh();
    }

    private void OnSessionChanged(GlobalSystemMediaTransportControlsSession s, object e) => _ = Refresh();

    private async Task Refresh()
    {
        await refreshing.WaitAsync();
        try
        {
            var s = session;
            if (s == null || disposed)
            {
                Publish(null);
                return;
            }

            var props = await s.TryGetMediaPropertiesAsync();
            if (props == null || string.IsNullOrWhiteSpace(props.Title))
            {
                Publish(null);
                return;
            }

            var playback = s.GetPlaybackInfo();
            var timeline = s.GetTimelineProperties();

            string key = $"{s.SourceAppUserModelId}|{props.Title}|{props.Artist}|{props.AlbumTitle}";
            if (key != artKey)
            {
                artKey = key;
                art = await ReadArt(props.Thumbnail);
            }
            else if (art == null && props.Thumbnail != null)
            {
                // Some players send the picture a moment after the title.
                art = await ReadArt(props.Thumbnail);
            }

            var np = new NowPlaying(
                Title: props.Title,
                Artist: string.IsNullOrWhiteSpace(props.Artist) ? props.AlbumArtist ?? "" : props.Artist,
                AppId: s.SourceAppUserModelId ?? "",
                IsPlaying: playback?.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing,
                Position: timeline.Position - timeline.StartTime,
                Duration: timeline.EndTime - timeline.StartTime,
                PositionAt: When(timeline.LastUpdatedTime),
                Rate: playback?.PlaybackRate is double r && r > 0 ? r : 1,
                Art: art,
                ArtKey: art == null ? "" : key);
            Publish(np);
        }
        catch (Exception ex)
        {
            // Players come and go mid-call; the next event will catch up.
            Debug.WriteLine($"media: refresh failed: {ex.Message}");
        }
        finally
        {
            refreshing.Release();
        }
    }

    private static async Task<byte[]?> ReadArt(IRandomAccessStreamReference? thumb)
    {
        if (thumb == null) return null;
        try
        {
            using var stream = await thumb.OpenReadAsync();
            if (stream.Size == 0 || stream.Size > 20_000_000) return null;
            using var reader = new DataReader(stream.GetInputStreamAt(0));
            uint size = (uint)stream.Size;
            await reader.LoadAsync(size);
            var bytes = new byte[size];
            reader.ReadBytes(bytes);
            return bytes;
        }
        catch
        {
            return null;
        }
    }

    // Players often report "nothing" for a moment between updates (Spotify does,
    // around pauses, seeks and new songs). Passing that on made everything that follows
    // the song blink: the desktop layer faded out and dropped its lyrics, the lock screen
    // fell back from the cover to the wallpaper. So "nothing playing" only counts once
    // it has lasted a little while; anything real arriving meanwhile cancels it.
    private static readonly TimeSpan NothingGrace = TimeSpan.FromSeconds(1.5);
    private Microsoft.UI.Dispatching.DispatcherQueueTimer? nothingTimer;
    private bool hadSomething;

    private void Publish(NowPlaying? np) => ui.TryEnqueue(() =>
    {
        last = np;
        if (np != null)
        {
            nothingTimer?.Stop();
            hadSomething = true;
            Changed?.Invoke(np);
            return;
        }
        if (!hadSomething)
        {
            Changed?.Invoke(null); // nothing at start-up: say so at once
            return;
        }
        if (nothingTimer == null)
        {
            nothingTimer = ui.CreateTimer();
            nothingTimer.IsRepeating = false;
            nothingTimer.Interval = NothingGrace;
            nothingTimer.Tick += (_, _) =>
            {
                hadSomething = false;
                Changed?.Invoke(null);
            };
        }
        if (!nothingTimer.IsRunning) nothingTimer.Start();
    });

    public void Dispose()
    {
        disposed = true;
        checkTimer.Stop();
        Follow(null);
    }
}
