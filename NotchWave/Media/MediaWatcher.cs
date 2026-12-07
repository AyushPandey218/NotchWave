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
    string ArtKey,
    string Album = "")
{
    /// <summary>Playing in a web browser: a music site (Spotify, YouTube Music…) or a video.</summary>
    public bool IsBrowser => MediaWatcher.IsBrowser(AppId);

    /// <summary>
    /// A video in a browser, not a song: music sites (Spotify, YouTube Music, Apple Music,
    /// Deezer, Tidal…) name the album, videos don't. A video gets ±15 s instead of
    /// previous / next, and its title is read as "Artist - Song".
    /// </summary>
    public bool IsVideo => IsBrowser && string.IsNullOrWhiteSpace(Album);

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
/// When several are open it follows the one that's playing. In a browser, music sites
/// pass on the song, artist, album and cover; the cover is read again for a few seconds
/// (sites often send a better one a moment later), and when there's none, or it's a
/// frame of a music video, the real album cover is looked up online (see ArtLookup).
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
    private DateTime artSince;        // when the current song's cover was first read
    private bool artFromWeb;          // the cover came from the online lookup
    private string lookupFor = "";  // the song the lookup is (or was) for
    private readonly List<GlobalSystemMediaTransportControlsSession> watched = new();

    /// <summary>Look covers up online when a browser sends none (the "Album art online" setting).</summary>
    public bool LookUpArt { get; set; } = true;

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
        return id.Contains("chrome") || id.Contains("chromium") || id.Contains("msedge") || id.Contains("brave")
            || id.Contains("firefox") || id.Contains("opera") || id.Contains("vivaldi") || id.Contains("arc")
            || id.Contains("yandex") || id.Contains("thorium") || id.Contains("librewolf") || id.Contains("waterfox")
            // Firefox registers with Windows under a hashed id, not its name.
            || id == "308046b0af4a39cb" || id == "6f193ccc56814779" || id == "e7cf176e110c211b";
    }

    /// <summary>
    /// The player to follow: Windows' current one if it's playing; otherwise one that is
    /// (a paused YouTube tab shouldn't hide Spotify playing); otherwise the one we had.
    /// Browsers are skipped when the Videos in the browser setting is off.
    /// </summary>
    private GlobalSystemMediaTransportControlsSession? Pick()
    {
        if (manager == null) return null;
        List<GlobalSystemMediaTransportControlsSession> all;
        try { all = manager.GetSessions().Where(s => includeBrowsers || !IsBrowser(s.SourceAppUserModelId ?? "")).ToList(); }
        catch { return null; }
        var current = manager.GetCurrentSession();
        bool listed(GlobalSystemMediaTransportControlsSession? s) => s != null && all.Any(a => ReferenceEquals(a, s));
        if (listed(current) && IsPlaying(current!)) return current;
        var playing = all.FirstOrDefault(IsPlaying);
        if (playing != null) return playing;
        if (listed(session)) return session;
        return listed(current) ? current : all.FirstOrDefault();
    }

    private static bool IsPlaying(GlobalSystemMediaTransportControlsSession s)
    {
        try { return s.GetPlaybackInfo()?.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing; }
        catch { return false; }
    }

    /// <summary>Listens to every player's play / pause, so a switch to another one is noticed.</summary>
    private void WatchAll()
    {
        foreach (var w in watched) w.PlaybackInfoChanged -= OnAnyPlayback;
        watched.Clear();
        if (manager == null || disposed) return;
        try
        {
            foreach (var s in manager.GetSessions())
            {
                s.PlaybackInfoChanged += OnAnyPlayback;
                watched.Add(s);
            }
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"media: couldn't list players: {ex.Message}");
        }
    }

    private void OnAnyPlayback(GlobalSystemMediaTransportControlsSession s, object e) => ui.TryEnqueue(() => Follow(Pick()));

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
            manager.SessionsChanged += (_, _) => ui.TryEnqueue(() => { WatchAll(); Follow(Pick()); });
            WatchAll();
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

            string appId = s.SourceAppUserModelId ?? "";
            string album = props.AlbumTitle ?? "";
            string artist = string.IsNullOrWhiteSpace(props.Artist) ? props.AlbumArtist ?? "" : props.Artist;
            string key = $"{appId}|{props.Title}|{props.Artist}|{props.AlbumTitle}";
            if (key != artKey)
            {
                artKey = key;
                artSince = DateTime.UtcNow;
                artFromWeb = false;
                art = await ReadArt(props.Thumbnail);
            }
            else if (!artFromWeb && props.Thumbnail != null && (art == null || DateTime.UtcNow - artSince < TimeSpan.FromSeconds(8)))
            {
                // Players, browsers above all, often send the picture a moment after the title,
                // or a small one first and a sharp one a little later: take the newest.
                var again = await ReadArt(props.Thumbnail);
                if (again != null && (art == null || again.Length != art.Length)) art = again;
            }

            bool browser = IsBrowser(appId);
            bool video = browser && string.IsNullOrWhiteSpace(album);
            if (LookUpArt && browser && (art == null || video) && lookupFor != key) LookUp(key, artist, props.Title, video);

            var np = new NowPlaying(
                Title: props.Title,
                Artist: artist,
                AppId: appId,
                IsPlaying: playback?.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing,
                Position: timeline.Position - timeline.StartTime,
                Duration: timeline.EndTime - timeline.StartTime,
                PositionAt: When(timeline.LastUpdatedTime),
                Rate: playback?.PlaybackRate is double r && r > 0 ? r : 1,
                Art: art,
                ArtKey: art == null ? "" : $"{key}|{art.Length}",
                Album: album);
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

    /// <summary>
    /// Looks the song's album cover up online, in the background. If it's found while the
    /// song is still playing, it replaces the missing picture or the video frame.
    /// </summary>
    private void LookUp(string key, string artist, string title, bool video)
    {
        lookupFor = key;
        _ = Task.Run(async () =>
        {
            var cover = await ArtLookup.FindAsync(artist, title, video);
            if (cover == null || disposed) return;
            await refreshing.WaitAsync();
            try
            {
                if (artKey != key) return; // the song changed meanwhile
                art = cover;
                artFromWeb = true;
            }
            finally
            {
                refreshing.Release();
            }
            await Refresh();
        });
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
        foreach (var w in watched) w.PlaybackInfoChanged -= OnAnyPlayback;
        watched.Clear();
        Follow(null);
    }
}
