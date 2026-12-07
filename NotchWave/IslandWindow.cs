using System.Diagnostics;
using System.Globalization;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.Graphics;
using NotchWave.Lyrics;
using NotchWave.Media;
using NotchWave.Moments;
using NotchWave.Native;
using NotchWave.Settings;
using NotchWave.Weather;
using NotchWave.Views;
using static NotchWave.Native.Win32;

namespace NotchWave;

/// <summary>
/// The notch at the top of the screen. Compact by default, it grows into
/// a card while the mouse is over it, and shows what's playing.
/// </summary>
public sealed class IslandWindow : Window
{
    // Sizes in device-independent pixels (DIPs); scaled for the monitor's DPI.
    private const double CompactW = 210, CompactH = 38;
    // The open card's heights include the tab strip at its top (ExpandedView.TabBarH).
    private const double ExpandedW = 420, ExpandedH = 180, ExpandedRadius = 32;
    private const double ControlsH = 212, CalendarH = 300, ListTabH = 256; // Privacy / Devices: up to five rows
    private const double ClockH = 208; // timer, alarm, the alarms set, and what's running
    private const double SystemH = 276; // the title and the 2 × 2 tiles, with room to breathe at the bottom
    private const double AppsH = 248;   // the title and two rows of four tiles
    private const double PetH = 226;    // the big pet and its things to do
    private const double GameW = 300;   // game mode's strip: GPU · CPU · RAM · time
    private const double MaxExpandedH = 300; // the tallest tab: the window is sized for it
    private const double CompactLyricsW = 360;  // the notch widens to fit a lyric line
    private const double ExpandedLyricsH = 266; // the card grows to fit three lyric lines
    private const double Shoulder = 10; // the inward curves where the notch meets the top edge
    private const double AnimSeconds = 0.32;
    private const double Overshoot = 1.12; // room for the springy overshoot

    private readonly AppWindow app;
    private readonly nint hwnd;
    private readonly Native.RenderLoop animTimer = new();
    private readonly DispatcherQueueTimer clockTimer;
    // Both in step with the screen's refresh (and the Effects cap), not on timers.
    private readonly Native.RenderLoop frameTimer = new();
    private readonly Stopwatch clock = Stopwatch.StartNew();
    private readonly SubclassProc subclass; // kept alive so the GC never frees it

    private readonly CompactView compactView;
    private readonly ExpandedView expandedView;
    private readonly MediaWatcher media;
    private string petName = ""; // for the pet's notes
    private readonly Native.GameWatch gameWatch = new();
    private readonly Native.SystemStats gameStats = new();
    private Native.GameMode gameMode = Native.GameMode.Stats;
    private bool gameNow;
    private int gameTicks;

    private double progress;     // 0 = compact, 1 = expanded
    private double target;
    private double lastTick;
    private RectInt32 placed;

    private NowPlaying? playing;
    private ImageSource? cover;
    private string coverKey = "";

    // Current sizes ease toward their targets when lyrics appear or go away.
    private double compactW = CompactW, expandedH = ExpandedH;
    private double compactWTarget = CompactW, expandedHTarget = ExpandedH;

    private SyncedLyrics? lyrics;
    private int lyricIndex = int.MinValue;
    private string lyricsFor = "";
    private CancellationTokenSource? lyricsCancel;
    private bool lyricsEnabled = true;
    private double sizeFactor = 1;
    private readonly ScaleTransform stageScale = new();

    /// <summary>Lyrics can be switched off from the tray menu.</summary>
    public bool LyricsEnabled
    {
        get => lyricsEnabled;
        set
        {
            lyricsEnabled = value;
            ShowLyricLine(force: true);
        }
    }

    public bool IsIslandVisible => app.IsVisible;

    /// <summary>The song or its lyrics changed (shared with the desktop lyrics).</summary>
    public event Action<NowPlaying?, SyncedLyrics?>? SongChanged;

    /// <summary>Anything about the current song changed, cover included (for the main window).</summary>
    public event Action? MediaUpdated;

    // ---------- notch settings ----------
    private const double MomentW = 290;         // the notch widens to fit a level bar
    private const double NoteW = 340;           // …and a little more for a note
    private readonly DispatcherQueueTimer noteTimer;
    private bool noteShown;
    private const double FloatGap = 8;          // floating notch: space above it
    private static readonly TimeSpan MomentTime = TimeSpan.FromSeconds(1.8);
    private readonly MomentsWatcher moments;
    private readonly Native.PrivacyWatch privacy;
    private readonly Native.DeviceBatteryWatch batteries;
    private bool privacyDots = true, deviceBattery = true;
    private (string? Camera, string? Mic) inUse;
    private IReadOnlyList<Native.PrivacyUse> activeUses = Array.Empty<Native.PrivacyUse>();
    private readonly DispatcherQueueTimer momentTimer;
    private readonly DispatcherQueueTimer watchTimer;
    private Grid root = null!;
    private bool enabled = true, floating, followMouse, hideInFullScreen = true;
    private bool momentShown;
    private bool keepScreenOn;
    private bool fullScreenNow;
    private DisplayArea display = DisplayArea.Primary;
    private string chosenDisplay = "";

    /// <summary>The device name of the screen the notch is on now.</summary>
    public string DisplayDeviceName { get; private set; } = "";
    private double wantCompact = CompactW, wantExpanded = ExpandedH;

    public NowPlaying? Playing => playing;

    /// <summary>
    /// What the desktop, the lock screen and the closed notch show: the song — unless it has
    /// been paused for a while (<see cref="PauseRest"/>), when everything goes back to normal
    /// (wallpaper, clock) until it plays again. <see cref="Playing"/> keeps the paused song,
    /// so the open notch and the main window can still play it.
    /// </summary>
    public NowPlaying? Shown => pausedLong ? null : playing;

    private static readonly TimeSpan PauseRest = TimeSpan.FromSeconds(7);
    private DispatcherQueueTimer? pauseTimer;
    private bool pausedLong;

    /// <summary>Starts or stops the "paused for a while" countdown for the latest song state.</summary>
    private void WatchPause(NowPlaying? np)
    {
        bool paused = np != null && !np.IsPlaying;
        if (!paused)
        {
            pauseTimer?.Stop();
            pausedLong = false;
            return;
        }
        if (pausedLong) return;
        if (pauseTimer == null)
        {
            pauseTimer = DispatcherQueue.GetForCurrentThread().CreateTimer();
            pauseTimer.IsRepeating = false;
            pauseTimer.Interval = PauseRest;
            pauseTimer.Tick += (_, _) =>
            {
                if (playing == null || playing.IsPlaying) return;
                pausedLong = true; // paused long enough: back to normal everywhere
                compactView.SetMedia(Shown, cover);
                compactView.Pet.SetMusic(Shown);
                ShowLyricLine(force: true);
                SongChanged?.Invoke(Shown, lyrics);
                MediaUpdated?.Invoke();
            };
        }
        if (!pauseTimer.IsRunning) pauseTimer.Start();
    }
    public ImageSource? Cover => cover;
    public SyncedLyrics? Lyrics => lyrics;
    public WeatherNow? Weather { get; private set; }

    public Task PlayPause() => media.PlayPause();
    public Task Next() => media.Next();
    public Task Previous() => media.Previous();

    // A browser video skips 15 s instead of changing track.
    private void Back() => _ = playing?.IsVideo == true ? media.Seek(TimeSpan.FromSeconds(-15)) : media.Previous();
    private void Forward() => _ = playing?.IsVideo == true ? media.Seek(TimeSpan.FromSeconds(15)) : media.Next();

    public IslandWindow()
    {
        Title = "NotchWave";
        hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
        app = AppWindow;
        var queue = DispatcherQueue.GetForCurrentThread();
        media = new MediaWatcher(queue);

        // ---------- content ----------
        compactView = new CompactView(CompactW, CompactH);
        expandedView = new ExpandedView(ExpandedW, ExpandedH,
            previous: Back,
            playPause: () => _ = media.PlayPause(),
            next: Forward,
            calendarService: (Application.Current as App)?.Calendar);
        expandedView.TabChanged += _ => ApplySizes();
        expandedView.OpenAppRequested += () => (Application.Current as App)?.ShowMain(null);
        expandedView.Opacity = 0;

        // The stage holds the views and is scaled for the Small/Normal/Large setting,
        // around the top-centre so the notch stays attached to the screen edge.
        var stage = new Grid { RenderTransform = stageScale, RenderTransformOrigin = new Windows.Foundation.Point(0.5, 0) };
        stage.Children.Add(expandedView);
        stage.Children.Add(compactView);
        root = new Grid { Background = Theme.Background };
        root.Children.Add(stage);
        root.PointerEntered += (_, _) =>
        {
            if (target < 1) expandedView.Opened();
            Animate(1);
        };
        root.PointerExited += (_, _) => Animate(0);
        Content = root;

        // ---------- behaviour: a frameless, always-on-top tool window ----------
        var presenter = OverlappedPresenter.Create();
        presenter.SetBorderAndTitleBar(false, false);
        presenter.IsResizable = false;
        presenter.IsMaximizable = false;
        presenter.IsMinimizable = false;
        presenter.IsAlwaysOnTop = true;
        app.SetPresenter(presenter);
        app.IsShownInSwitchers = false; // not in the taskbar or Alt+Tab

        // Windows still reserves a thin frame strip at the top of frameless windows,
        // and draws a light line at its edge. Answering WM_NCCALCSIZE with 0 says
        // "no frame": the whole window becomes our content.
        subclass = (h, msg, w, l, id, data) =>
            msg == WM_NCCALCSIZE && w != 0 ? 0 : DefSubclassProc(h, msg, w, l);
        SetWindowSubclass(hwnd, subclass, 1, 0);

        // A plain popup has no frame at all, so nothing white peeks out around the pill.
        long style = GetWindowLongPtr(hwnd, GWL_STYLE).ToInt64();
        SetWindowLongPtr(hwnd, GWL_STYLE, (nint)(WS_POPUP | (style & WS_VISIBLE)));
        SetWindowPos(hwnd, HWND_TOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE | SWP_FRAMECHANGED);

        nint ex = GetWindowLongPtr(hwnd, GWL_EXSTYLE);
        SetWindowLongPtr(hwnd, GWL_EXSTYLE, ex | WS_EX_TOOLWINDOW);

        // Our own rounded shape replaces Windows 11's corners and 1px border.
        int noRound = DWMWCP_DONOTROUND, noBorder = DWMWA_COLOR_NONE;
        DwmSetWindowAttribute(hwnd, DWMWA_WINDOW_CORNER_PREFERENCE, ref noRound, sizeof(int));
        DwmSetWindowAttribute(hwnd, DWMWA_BORDER_COLOR, ref noBorder, sizeof(int));

        // ---------- timers ----------
        animTimer.Tick += Step;

        clockTimer = queue.CreateTimer();
        clockTimer.Interval = TimeSpan.FromSeconds(1);
        clockTimer.Tick += (_, _) => UpdateClock();
        clockTimer.Start();
        UpdateClock();

        // ~30 fps for the wave and progress bar, only while music is on.
        frameTimer.Tick += Frame;

        // ---------- music ----------
        media.Changed += OnMedia;
        _ = media.StartAsync();

        // A volume / brightness / charging moment shows for a short while.
        moments = new MomentsWatcher(queue);
        moments.Happened += OnMoment;
        momentTimer = queue.CreateTimer();
        momentTimer.Interval = MomentTime;
        momentTimer.IsRepeating = false;
        momentTimer.Tick += (_, _) =>
        {
            momentShown = false;
            compactView.SetMoment(null);
            ApplySizes();
        };

        noteTimer = queue.CreateTimer();
        noteTimer.IsRepeating = false;
        noteTimer.Tick += (_, _) =>
        {
            noteShown = false;
            compactView.SetNote(null, null);
            ApplySizes();
        };

        // The timer and stopwatch show in the notch; "Time's up" when a timer ends.
        var clockTool = Tools.ClockTool.Shared;
        clockTool.Changed += () => compactView.SetTool(
            clockTool.Mode == Tools.ClockTool.Kind.None ? null : clockTool.Display,
            clockTool.Mode == Tools.ClockTool.Kind.Stopwatch, clockTool.Running);
        clockTool.Finished += () =>
        {
            Lock.LockSounds.Play("unlock");
            ShowNote("\uE823", "Time's up", TimeSpan.FromSeconds(8));
            compactView.Pet.Celebrate();
        };

        // An alarm: three chimes and a note that stays for half a minute.
        int chimes = 0;
        var chimeTimer = queue.CreateTimer();
        chimeTimer.Interval = TimeSpan.FromSeconds(1.6);
        chimeTimer.Tick += (_, _) =>
        {
            Lock.LockSounds.Play("unlock");
            if (++chimes >= 3) chimeTimer.Stop();
        };
        Tools.AlarmTool.Shared.Ringing += at =>
        {
            ShowNote("\uEA8F", "Alarm · " + Tools.AlarmTool.Format(at), TimeSpan.FromSeconds(30));
            Lock.LockSounds.Play("unlock");
            chimes = 1;
            chimeTimer.Start();
            compactView.Pet.Ring(5);
        };

        // Fifty minutes without a break: the pet stretches, and says so.
        compactView.Pet.BreakDue += () =>
            ShowNote("\uE76E", (petName.Length > 0 ? petName : "Your pet") + " says: time for a stretch", TimeSpan.FromSeconds(8));

        // Camera and microphone in use: dots in the notch, and a note naming the app.
        privacy = new Native.PrivacyWatch(queue);
        privacy.Changed += active =>
        {
            var started = active.Where(u => !activeUses.Any(w => w.Camera == u.Camera && w.App == u.App)).ToList();
            activeUses = active;
            string? Names(bool camera)
            {
                var names = active.Where(u => u.Camera == camera).Select(u => u.App).Distinct().ToArray();
                return names.Length == 0 ? null : string.Join(", ", names);
            }
            inUse = (Names(true), Names(false));
            ShowPrivacy(); // dots, the pill, and the Privacy tab if it's open
            if (!privacyDots || started.Count == 0) return;
            var first = started.FirstOrDefault(u => u.Camera) ?? started[0]; // the camera is the bigger news
            ShowNote(first.Camera ? "\uE714" : "\uE720", $"{first.App} is using your {(first.Camera ? "camera" : "microphone")}", TimeSpan.FromSeconds(4));
        };

        // Earbuds, headphones and controllers: their battery when they connect.
        batteries = new Native.DeviceBatteryWatch(queue);
        batteries.Connected += (glyph, name, percent) =>
        {
            if (deviceBattery) ShowNote(glyph, percent is int p ? $"{name} · {p}%" : $"{name} connected", TimeSpan.FromSeconds(5));
        };

        // Twice a second: which monitor to be on, and whether a full-screen app is up.
        watchTimer = queue.CreateTimer();
        watchTimer.Interval = TimeSpan.FromMilliseconds(500);
        watchTimer.Tick += (_, _) => Watch();
        watchTimer.Start();

        Closed += (_, _) =>
        {
            animTimer.Stop();
            clockTimer.Stop();
            frameTimer.Stop();
            momentTimer.Stop();
            noteTimer.Stop();
            watchTimer.Stop();
            moments.Dispose();
            privacy.Dispose();
            batteries.Dispose();
            media.Dispose();
            lyricsCancel?.Cancel();
        };

        Layout(0);
    }

    private void ShowPrivacy()
    {
        bool cam = privacyDots && inUse.Camera != null, mic = privacyDots && inUse.Mic != null;
        compactView.SetPrivacy(cam, mic);
        expandedView.SetPrivacy(cam ? inUse.Camera : null, mic ? inUse.Mic : null);
    }

    public void ShowIsland()
    {
        Layout(progress);
        app.Show(false); // show without stealing focus from what you're doing
        // Showing can bring the presenter's frame back; ask Windows to re-measure it.
        SetWindowPos(hwnd, HWND_TOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE | SWP_FRAMECHANGED);
    }

    public void HideIsland() => app.Hide();

    /// <summary>Shown when switched on, unless a full-screen app is in the way.</summary>
    private void UpdateVisibility()
    {
        bool want = enabled && !fullScreenNow; // fullScreenNow already weighs the settings and game mode
        if (want && !app.IsVisible) ShowIsland();
        else if (!want && app.IsVisible) HideIsland();
    }

    private void Watch()
    {
        if (followMouse && GetCursorPos(out var p))
        {
            var here = DisplayArea.GetFromPoint(new PointInt32(p.X, p.Y), DisplayAreaFallback.Primary);
            if (here.DisplayId.Value != display.DisplayId.Value)
            {
                display = here;
                placed = default;
                Layout(progress);
                var b = here.OuterBounds;
                DisplayDeviceName = Displays.All().FirstOrDefault(d => d.Bounds.X == b.X && d.Bounds.Y == b.Y)?.DeviceName ?? "";
            }
        }

        // Full screen: a game (shown as game mode's strip, or hidden), or a video (hidden if asked).
        bool covering = FullScreen.IsActiveOn(hwnd, out uint coveringPid);
        bool game = covering && gameMode != Native.GameMode.Off && gameWatch.IsGame(coveringPid);
        if (!covering) gameWatch.IsGame(0);
        bool full = covering && (game ? gameMode == Native.GameMode.Hide : hideInFullScreen);
        if (game != gameNow)
        {
            gameNow = game;
            gameTicks = 0;
            if (!game) compactView.SetGame(null);
            ApplySizes();
        }
        if (gameNow && gameMode == Native.GameMode.Stats && gameTicks++ % 2 == 0) UpdateGameHud(); // once a second
        if (full != fullScreenNow)
        {
            fullScreenNow = full;
            UpdateVisibility();
        }
        // WinUI/Explorer and other overlays can change z-order after activation or
        // monitor changes. Reassert without activating or unhiding a hidden notch.
        if (app.IsVisible)
            SetWindowPos(hwnd, HWND_TOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
    }

    /// <summary>Game mode's numbers: GPU, CPU and memory use, and the time.</summary>
    private void UpdateGameHud()
    {
        gameStats.Sample();
        static string Pct(double v) => double.IsNaN(v) ? "–" : $"{v:0}%";
        double ram = gameStats.MemoryTotal > 0 ? gameStats.MemoryUsed / gameStats.MemoryTotal * 100 : double.NaN;
        compactView.SetGame(new GameHud(Pct(gameStats.GpuNow), Pct(gameStats.CpuNow), Pct(ram), DateTime.Now.ToString("h:mm", CultureInfo.InvariantCulture)));
    }

    /// <summary>A short note in the notch ("Time's up", a calendar reminder) for a few seconds.</summary>
    public void ShowNote(string glyph, string text, TimeSpan forHowLong)
    {
        if (!enabled) return;
        noteShown = true;
        compactView.SetNote(glyph, text);
        ApplySizes();
        noteTimer.Stop();
        noteTimer.Interval = forHowLong;
        noteTimer.Start();
    }

    private void OnMoment(Moment m)
    {
        if (!enabled || !app.IsVisible) return;
        momentShown = true;
        compactView.SetMoment(m);
        ApplySizes();
        momentTimer.Stop();
        momentTimer.Start();
    }

    /// <summary>Takes on the user's settings; safe to call any time they change.</summary>
    public void Apply(AppSettings settings)
    {
        LyricsEnabled = settings.Lyrics;
        keepScreenOn = settings.KeepScreenOn;
        Awake.Keep(keepScreenOn && playing?.IsPlaying == true);
        media.IncludeBrowsers = settings.BrowserVideos;
        media.LookUpArt = settings.OnlineArt;
        moments.Configure(settings.VolumeMoments, settings.ChargingMoments);
        followMouse = settings.NotchFollowsMouse;
        privacyDots = settings.PrivacyDots;
        deviceBattery = settings.DeviceBattery;
        compactView.Pet.Enabled = settings.NotchPet;
        compactView.Pet.Dress(settings.PetColor, settings.PetAccessory);
        compactView.Pet.BreakReminders = settings.PetBreaks;
        petName = settings.PetName;
        gameMode = settings.GameMode;
        expandedView.SetLauncher(settings.Launcher);
        expandedView.SetPet(settings.NotchPet, settings.PetName, settings.PetColor, settings.PetAccessory);
        ShowPrivacy();
        hideInFullScreen = settings.HideInFullScreen;
        chosenDisplay = settings.NotchDisplayName;
        if (!followMouse)
        {
            var d = Displays.Find(chosenDisplay);
            var next = d?.Area ?? DisplayArea.Primary;
            if (next.DisplayId.Value != display.DisplayId.Value)
            {
                display = next;
                placed = default;
                Layout(progress);
            }
            DisplayDeviceName = d?.DeviceName ?? "";
        }

        bool reshape = sizeFactor != settings.SizeFactor || floating != settings.NotchFloating;
        sizeFactor = settings.SizeFactor;
        floating = settings.NotchFloating;
        stageScale.ScaleX = stageScale.ScaleY = sizeFactor;
        if (reshape)
        {
            placed = default; // the window needs a new size or place
            Layout(progress);
        }

        enabled = settings.NotchEnabled;
        UpdateVisibility();
    }

    public void SetWeather(WeatherNow? now)
    {
        Weather = now;
        compactView.SetWeather(now);
        expandedView.SetWeather(now);
    }

    private void UpdateClock()
    {
        var now = DateTime.Now;
        // Always a colon, whatever separator the Windows region settings use.
        string time = now.ToString("h:mm", CultureInfo.InvariantCulture);
        compactView.SetTime(time);
        expandedView.SetTime(now, time);
    }

    private async void OnMedia(NowPlaying? np)
    {
        playing = np;
        WatchPause(np);

        // Load the cover only when it actually changes.
        if (np == null || np.Art == null)
        {
            cover = null;
            coverKey = "";
            Theme.Accent.Color = Theme.AccentColor;
        }
        else if (np.ArtKey != coverKey)
        {
            coverKey = np.ArtKey;
            ImageSource? image = null;
            Windows.UI.Color? accent = null;
            try
            {
                (image, accent) = await ArtLoader.LoadAsync(np.Art);
            }
            catch (Exception ex)
            {
                CrashLog.Write("notch: album art", ex); // shown without a cover instead
            }
            if (coverKey != np.ArtKey) return; // a newer song arrived while loading
            cover = image;
            Theme.Accent.Color = accent ?? Theme.AccentColor;
        }

        compactView.SetMedia(Shown, cover);
        compactView.Pet.SetMusic(Shown);
        expandedView.SetMedia(playing, cover); // the open notch keeps the paused song, to play it again

        string songKey = np == null ? "" : $"{np.Artist}\n{np.Title}";
        if (songKey != lyricsFor)
        {
            // A new song while the notch is closed: it opens on Music next time.
            if (np != null && target < 1) expandedView.Show(ExpandedView.Tab.Music);
            lyricsFor = songKey;
            _ = LoadLyrics(np);
        }
        ShowLyricLine(force: true); // a seek or pause can move the line too
        SongChanged?.Invoke(Shown, lyrics);

        if (playing?.IsPlaying == true) frameTimer.Start();
        Awake.Keep(keepScreenOn && playing?.IsPlaying == true); // "Keep screen on" while music plays
        MediaUpdated?.Invoke();
    }


    /// <summary>Plays from <paramref name="at"/> (for listening to a song from its start).</summary>
    public Task SeekTo(TimeSpan at) => playing == null ? Task.CompletedTask : media.Seek(at - playing.EstimatedPosition);

    private async Task LoadLyrics(NowPlaying? np)
    {
        lyricsCancel?.Cancel();
        lyrics = null;
        ShowLyricLine(force: true);
        if (np == null || !np.HasTimeline) return; // no position to sync to

        var cancel = lyricsCancel = new CancellationTokenSource();
        string key = lyricsFor;
        try
        {
            var found = await LyricsService.FindAsync(np.Artist, np.Title, np.Duration, np.IsVideo, cancel.Token);
            if (cancel.IsCancellationRequested || key != lyricsFor) return;
            lyrics = found;
            ShowLyricLine(force: true);
            SongChanged?.Invoke(Shown, lyrics);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            Debug.WriteLine($"lyrics: {ex.Message}");
        }
    }

    /// <summary>Puts the right lyric line on screen, and sizes the notch for it.</summary>
    private void ShowLyricLine(bool force = false)
    {
        var np = Shown; // no lyrics once paused for a while
        bool show = lyricsEnabled && lyrics != null && np != null && np.HasTimeline;
        if (!show)
        {
            lyricIndex = int.MinValue;
            compactView.SetLyric(null);
            expandedView.SetLyrics(null, null, null);
            Resize(CompactW, ExpandedH);
            return;
        }

        int i = lyrics!.IndexAt(LyricClock.Now(np!));
        if (i == lyricIndex && !force) return;
        lyricIndex = i;
        compactView.SetLyric(lyrics.LineAt(i));
        expandedView.SetLyrics(lyrics.LineAt(i - 1), lyrics.LineAt(i), lyrics.LineAt(i + 1));
        Resize(CompactLyricsW, ExpandedLyricsH);
    }

    private void Resize(double compact, double expanded)
    {
        wantCompact = compact;
        wantExpanded = expanded;
        ApplySizes();
    }

    // A moment needs room for its level bar, whatever else wants.
    private void ApplySizes()
    {
        double compact = noteShown ? Math.Max(wantCompact, NoteW) : momentShown ? Math.Max(wantCompact, MomentW) : wantCompact;
        if (gameNow && !noteShown && !momentShown) compact = Math.Max(compact, GameW);
        double expanded = expandedView.Current switch
        {
            ExpandedView.Tab.Controls => ControlsH,
            ExpandedView.Tab.Calendar => CalendarH,
            ExpandedView.Tab.Clock => ClockH,
            ExpandedView.Tab.Apps => AppsH,
            ExpandedView.Tab.Pet => PetH,
            ExpandedView.Tab.System => SystemH,
            ExpandedView.Tab.Privacy or ExpandedView.Tab.Devices => ListTabH,
            _ => wantExpanded,
        };
        if (compact == compactWTarget && expanded == expandedHTarget) return;
        compactWTarget = compact;
        expandedHTarget = expanded;
        lastTick = clock.Elapsed.TotalSeconds;
        animTimer.Start();
    }

    private double lastFrame = -1;
    private double settling;

    private void Frame()
    {
        double t = clock.Elapsed.TotalSeconds;
        double dt = lastFrame < 0 ? 1 / 60.0 : Math.Clamp(t - lastFrame, 0, 0.1);
        lastFrame = t;
        compactView.Wave.Tick(t, dt);
        if (progress > 0) expandedView.UpdateProgress();
        ShowLyricLine();
        compactView.FadeTick(dt);
        expandedView.FadeTick(dt);

        // Keep running briefly after pausing so the bars can settle down.
        if (playing?.IsPlaying != true && compactView.Wave.Playing == false)
        {
            settling += dt;
            if (settling > 0.7)
            {
                frameTimer.Stop();
                settling = 0;
                lastFrame = -1;
            }
        }
        else
        {
            settling = 0;
        }
    }

    private void Animate(double to)
    {
        target = to;
        lastTick = clock.Elapsed.TotalSeconds;
        animTimer.Start();
    }

    private void Step()
    {
        double now = clock.Elapsed.TotalSeconds;
        double dt = now - lastTick;
        lastTick = now;

        double delta = dt / AnimSeconds;
        progress = target > progress ? Math.Min(target, progress + delta) : Math.Max(target, progress - delta);

        // Glide the sizes toward their targets; snap once they're within half a pixel.
        double k = Math.Min(1, dt * 9);
        compactW += (compactWTarget - compactW) * k;
        expandedH += (expandedHTarget - expandedH) * k;
        if (Math.Abs(compactW - compactWTarget) < 0.5) compactW = compactWTarget;
        if (Math.Abs(expandedH - expandedHTarget) < 0.5) expandedH = expandedHTarget;

        Layout(progress);
        if (progress == target && compactW == compactWTarget && expandedH == expandedHTarget) animTimer.Stop();
    }

    /// <summary>
    /// The window itself never changes size (resizing flashes white at the edges).
    /// It hangs from the very top of the monitor, and only its visible shape grows
    /// and shrinks: a notch with square top corners, rounded bottom corners and
    /// curved shoulders, so it looks like part of the screen.
    /// </summary>
    private void Layout(double t)
    {
        double e = EaseOutBack(t);
        double scale = GetDpiForWindow(hwnd) / 96.0;
        if (scale <= 0) scale = 1;
        scale *= sizeFactor;
        int sh = (int)Math.Round(Shoulder * scale);

        // 1. Place the fixed-size window flush with the top of the monitor.
        int winW = (int)Math.Ceiling(ExpandedW * Overshoot * scale) + 2 * sh;
        int winH = (int)Math.Ceiling(MaxExpandedH * Overshoot * scale);
        var screen = display.OuterBounds;
        int gap = floating ? (int)Math.Round(FloatGap * scale) : 0;
        var rect = new RectInt32(screen.X + (screen.Width - winW) / 2, screen.Y + gap, winW, winH);
        if (!rect.Equals(placed))
        {
            app.MoveAndResize(rect);
            placed = rect;
            compactView.Pet.ScreenCenterX = rect.X + rect.Width / 2.0; // so its eyes can follow the mouse
            compactView.Pet.ScreenTop = rect.Y;
        }

        // 2. Cut the notch shape out of it.
        compactView.Width = compactW;
        expandedView.Height = expandedH;
        int wpx = (int)Math.Round(Lerp(compactW, ExpandedW, e) * scale);
        int hpx = (int)Math.Round(Lerp(CompactH, expandedH, e) * scale);
        int rpx = (int)Math.Round(Lerp(CompactH / 2, ExpandedRadius, Math.Clamp(e, 0, 1)) * scale);
        rpx = Math.Min(rpx, hpx);
        int x0 = (winW - wpx) / 2, x1 = x0 + wpx;

        nint shape;
        if (floating)
        {
            // Floating: a pill just under the top edge, rounded all round (like an iPhone).
            int r = (int)Math.Round(Lerp(CompactH / 2, ExpandedRadius, Math.Clamp(e, 0, 1)) * scale);
            shape = CreateRoundRectRgn(x0, 0, x1 + 1, hpx + 1, r * 2, r * 2);
        }
        else
        {
            // Classic: a rounded rectangle pushed up past the top edge, so only its
            // bottom corners are rounded and the top meets the bezel squarely.
            shape = CreateRoundRectRgn(x0, -rpx, x1 + 1, hpx + 1, rpx * 2, rpx * 2);
            AddShoulder(shape, x0 - sh, x0, sh, circleLeft: x0 - 2 * sh);
            AddShoulder(shape, x1, x1 + sh, sh, circleLeft: x1);
        }

        // The window takes ownership of the region; we must not delete it.
        SetWindowRgn(hwnd, shape, true);

        compactView.Opacity = Math.Clamp(1 - t * 2.5, 0, 1);
        expandedView.Opacity = Math.Clamp((t - 0.45) / 0.55, 0, 1);
    }

    /// <summary>
    /// A concave fillet: a small square at the top edge with a quarter circle
    /// carved out, which bends the screen edge smoothly into the notch.
    /// </summary>
    private static void AddShoulder(nint shape, int left, int right, int size, int circleLeft)
    {
        nint square = CreateRectRgn(left, 0, right, size);
        nint circle = CreateEllipticRgn(circleLeft, 0, circleLeft + 2 * size, 2 * size);
        CombineRgn(square, square, circle, RGN_DIFF);
        CombineRgn(shape, shape, square, RGN_OR);
        DeleteObject(square);
        DeleteObject(circle);
    }

    private static double Lerp(double a, double b, double t) => a + (b - a) * t;

    // A touch of overshoot so it feels springy, like the iPhone's island.
    private static double EaseOutBack(double t)
    {
        const double c1 = 1.2, c3 = c1 + 1;
        return 1 + c3 * Math.Pow(t - 1, 3) + c1 * Math.Pow(t - 1, 2);
    }
}
