using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Markup;
using Microsoft.UI.Xaml.XamlTypeInfo;
using NotchWave.Desktop;
using NotchWave.Lock;
using NotchWave.Main;
using NotchWave.Native;
using NotchWave.Settings;
using NotchWave.Weather;

namespace NotchWave;

/// <summary>
/// Starts everything. Also tells WinUI about its own built-in controls,
/// which a XAML-free app has to do by hand so the settings window's
/// switches, boxes and buttons get their normal look.
/// </summary>
public sealed class App : Application, IXamlMetadataProvider
{
    private static readonly TimeSpan WeatherEvery = TimeSpan.FromMinutes(20);

    private readonly XamlControlsXamlMetaDataProvider controls = new();
    private readonly AppSettings settings = AppSettings.Load();

    private IslandWindow? island;
    private TrayIcon? tray;
    private MainWindow? mainWindow;
    private DesktopLyricsWindow? desktopLyrics;
    private readonly Dictionary<string, DesktopLyricsWindow> desktopOthers = new(); // other monitors, by device name
    private string desktopScreensKey = "";
    private DispatcherQueueTimer? screensTimer;
    private LockWindow? lockWindow;
    private readonly List<LockCover> lockCovers = new();
    private DispatcherQueueTimer? idleTimer;
    private const int LockHotkeyId = 1, EarlierHotkeyId = 2, LaterHotkeyId = 3;

    /// <summary>Updates from GitHub releases.</summary>
    public Updates.Updater Updater { get; } = new();
    private DispatcherQueueTimer? updateTimer;

    /// <summary>Your calendar, for the notch's reminders (and the Notch page's status line).</summary>
    public global::NotchWave.Calendar.CalendarService Calendar { get; private set; } = null!;
    private DispatcherQueueTimer? weatherTimer;
    private CancellationTokenSource? weatherCancel;
    private string weatherFor = "";

    public App()
    {
        // A mistake somewhere on screen is written to crash.log and NotchWave keeps
        // running, rather than the notch silently disappearing.
        UnhandledException += (_, e) =>
        {
            // Once running, a mistake is written down and NotchWave carries on. While it's
            // still starting up (no notch yet) it closes instead: carrying on would leave it
            // running with nothing on screen, and stop the next start (only one may run).
            bool started = island != null && tray != null;
            CrashLog.Write(started ? "app" : "start-up", e.Exception, fatal: !started);
            e.Handled = started;
        };
    }

    public IXamlType GetXamlType(Type type) => controls.GetXamlType(type);
    public IXamlType GetXamlType(string fullName) => controls.GetXamlType(fullName);
    public XmlnsDefinition[] GetXmlnsDefinitions() => controls.GetXmlnsDefinitions();

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        // New design (Island, black and lime): move older settings onto it once.
        Resources ??= new ResourceDictionary();
        Resources.MergedDictionaries.Add(new XamlControlsResources());

        Motion.Set(settings.Effects); // before anything starts drawing
        ApplySync();
        Calendar = new global::NotchWave.Calendar.CalendarService(DispatcherQueue.GetForCurrentThread());
        Tools.AlarmTool.Shared.Attach(settings); // saved alarms start counting down
        island = new IslandWindow();
        island.Apply(settings);

        desktopLyrics = new DesktopLyricsWindow();
        desktopLyrics.Apply(settings);
        island.SongChanged += (np, lyrics) =>
        {
            desktopLyrics?.Update(np, lyrics);
            foreach (var other in desktopOthers.Values) other.Update(np, lyrics);
        };
        SyncDesktopScreens();
        // Monitors come and go (a laptop docks, a TV turns on): check every few seconds.
        screensTimer = DispatcherQueue.GetForCurrentThread().CreateTimer();
        screensTimer.Interval = TimeSpan.FromSeconds(3);
        screensTimer.Tick += (_, _) => SyncDesktopScreens();
        screensTimer.Start();


        string icon = Path.Combine(AppContext.BaseDirectory, "Assets", "NotchWave.ico");
        tray = new TrayIcon("NotchWave", icon);
        tray.LeftClick += OpenMain;
        tray.Menu.Add(("Open NotchWave", OpenMain));
        tray.Menu.Add(("Lock with NotchWave", Lock));
        tray.Hotkey += id =>
        {
            if (id == LockHotkeyId) Lock();
            else if (id == EarlierHotkeyId) NudgeLyrics(-0.1);
            else if (id == LaterHotkeyId) NudgeLyrics(+0.1);
        };
        // Ctrl+Alt+[ and Ctrl+Alt+]: this song's lyrics a little earlier or later.
        tray.SetHotkey(EarlierHotkeyId, TrayIcon.MOD_CONTROL | TrayIcon.MOD_ALT, 0xDB, true); // [
        tray.SetHotkey(LaterHotkeyId, TrayIcon.MOD_CONTROL | TrayIcon.MOD_ALT, 0xDD, true);   // ]
        tray.Menu.Add(("Show / hide notch", ToggleIsland));
        var clockTool = Tools.ClockTool.Shared;
        tray.Menu.Add(("Timer: 5 minutes", () => clockTool.StartTimer(TimeSpan.FromMinutes(5))));
        tray.Menu.Add(("Timer: 25 minutes", () => clockTool.StartTimer(TimeSpan.FromMinutes(25))));
        tray.Menu.Add(("Stopwatch", clockTool.StartStopwatch));
        tray.Menu.Add(("Pause / resume timer", clockTool.PauseResume));
        tray.Menu.Add(("Stop timer", clockTool.Stop));
        tray.Menu.Add(("Alarms…", () => OpenMain("Notch")));
        tray.Menu.Add(("Check for updates", () => OpenMain("General")));
        tray.Menu.Add(("Quit NotchWave", Quit));

        // Keep Windows shell work out of the installer's completion path.
        _ = Task.Run(Updates.InstallerShortcuts.EnsureAsync);

        // Updates: a first look a little after start-up, then every six hours.
        Updater.Ready += version => island?.ShowNote("\uE895", $"NotchWave {version} is ready · restart to update", TimeSpan.FromSeconds(10));
        updateTimer = DispatcherQueue.GetForCurrentThread().CreateTimer();
        updateTimer.Interval = TimeSpan.FromSeconds(30);
        updateTimer.Tick += (_, _) =>
        {
            updateTimer.Interval = TimeSpan.FromHours(6);
            _ = Updater.CheckAsync();
        };
        updateTimer.Start();

        // Lock when idle: check every 10 s how long since the last key or mouse input.
        idleTimer = DispatcherQueue.GetForCurrentThread().CreateTimer();
        idleTimer.Interval = TimeSpan.FromSeconds(10);
        idleTimer.Tick += (_, _) =>
        {
            if (settings.LockIdleMinutes > 0 && lockWindow == null && Idle.Time >= TimeSpan.FromMinutes(settings.LockIdleMinutes)) Lock();
        };
        idleTimer.Start();
        ApplyLock();

        // Calendar reminders show as a note in the notch.
        Calendar.Remind += (glyph, text) => island?.ShowNote(glyph, text, TimeSpan.FromSeconds(10));
        Calendar.Configure(settings.CalendarLink, settings.CalendarRemind);

        settings.Changed += () =>
        {
            Motion.Set(settings.Effects);
            ApplySync();
            Calendar.Configure(settings.CalendarLink, settings.CalendarRemind);
            island?.Apply(settings);
            ApplyLock();
            desktopLyrics?.Apply(settings);
            foreach (var other in desktopOthers.Values) other.Apply(settings);
            SyncDesktopScreens();
            _ = RefreshWeather();
        };

        weatherTimer = DispatcherQueue.GetForCurrentThread().CreateTimer();
        weatherTimer.Interval = WeatherEvery;
        weatherTimer.Tick += (_, _) => _ = RefreshWeather(force: true);
        weatherTimer.Start();
        _ = RefreshWeather(force: true);
    }

    private async Task RefreshWeather(bool force = false)
    {
        if (island == null) return;
        if (settings.Weather && settings.AutoLocation) await DetectLocation(force);
        if (!settings.Weather || !settings.HasCity)
        {
            weatherFor = "";
            island.SetWeather(null);
            return;
        }

        // Settings changes that don't touch the weather shouldn't refetch it.
        string key = $"{settings.Latitude},{settings.Longitude},{settings.Fahrenheit}";
        if (!force && key == weatherFor) return;
        weatherFor = key;

        weatherCancel?.Cancel();
        var cancel = weatherCancel = new CancellationTokenSource();
        var place = new Place(settings.City, settings.CityDetail, settings.Latitude, settings.Longitude);
        var now = await WeatherService.CurrentAsync(place, settings.Fahrenheit, cancel.Token);
        if (cancel.IsCancellationRequested) return;
        if (now == null)
        {
            weatherFor = ""; // try again on the next change or tick
            return;          // keep showing the last reading rather than nothing
        }
        island.SetWeather(now);
    }

    private DateTime locatedAt = DateTime.MinValue;

    /// <summary>
    /// "Find my location": works out the city at start-up and then every couple of hours
    /// (a laptop moves), and saves it as if it had been typed in.
    /// </summary>
    private async Task DetectLocation(bool force)
    {
        bool due = DateTime.Now - locatedAt > TimeSpan.FromHours(2) || !settings.HasCity;
        if (!due && !(force && DateTime.Now - locatedAt > TimeSpan.FromMinutes(20))) return;
        locatedAt = DateTime.Now;
        var place = await WeatherService.DetectPlaceAsync();
        if (place == null || !settings.AutoLocation) return;
        bool moved = Math.Abs(place.Latitude - settings.Latitude) > 0.02 || Math.Abs(place.Longitude - settings.Longitude) > 0.02 || place.Name != settings.City;
        if (!moved) return;
        settings.City = place.Name;
        settings.CityDetail = place.Detail;
        settings.Latitude = place.Latitude;
        settings.Longitude = place.Longitude;
        settings.Save(); // the weather follows (Changed → RefreshWeather)
    }

    /// <summary>For the Weather page's switch: look again now.</summary>
    public async Task LocateNow()
    {
        locatedAt = DateTime.MinValue;
        await DetectLocation(true);
    }

    // ---------- lyric sync ----------

    private void ApplySync()
    {
        Media.LyricClock.Offset = settings.LyricOffset;
        Media.LyricClock.SongOffsets = settings.SongLyricOffsets;
    }

    /// <summary>The playing song's lyrics a little earlier (−) or later (+), remembered for that song.</summary>
    private void NudgeLyrics(double by)
    {
        var np = island?.Playing;
        if (np == null) return;
        string key = Media.LyricClock.Key(np);
        double now = Math.Round((Media.LyricClock.SongOffset(np) + by) * 10) / 10;
        if (Math.Abs(now) < 0.05) settings.SongLyricOffsets.Remove(key);
        else settings.SongLyricOffsets[key] = now;
        settings.SaveQuietly(); // nothing else needs redrawing
        ApplySync();
        island?.ShowNote("\uE916", Math.Abs(now) < 0.05
            ? "Lyrics back to normal for this song"
            : $"Lyrics {Math.Abs(now):0.0} s {(now > 0 ? "later" : "earlier")} for this song", TimeSpan.FromSeconds(2.5));
    }

    // ---------- NotchWave Lock ----------

    private void ApplyLock()
    {
        tray?.SetHotkey(LockHotkeyId, TrayIcon.MOD_CONTROL | TrayIcon.MOD_ALT, 'L', settings.LockHotkey);
        lockWindow?.Restyle();
        foreach (var cover in lockCovers) cover.Restyle();
    }

    /// <summary>
    /// One desktop layer per monitor: the main one (lyrics or album) on the screen picked
    /// in Displays, and a companion on every other screen with the same background, the
    /// album art and the progress. Runs again whenever screens or the choice change.
    /// </summary>
    private void SyncDesktopScreens()
    {
        if (island == null) return;
        var all = Displays.All();
        var main = Displays.Find(settings.DesktopDisplayName) ?? all.FirstOrDefault(d => d.IsMain);
        string key = string.Join(";", all.Select(d => d.DeviceName)) + "|" + main?.DeviceName + "|" + settings.DesktopOtherScreens;
        if (key == desktopScreensKey) return;
        desktopScreensKey = key;

        var wanted = settings.DesktopOtherScreens
            ? all.Where(d => d.DeviceName != main?.DeviceName).Select(d => d.DeviceName).ToHashSet()
            : new HashSet<string>();
        foreach (var gone in desktopOthers.Keys.Where(k => !wanted.Contains(k)).ToList())
        {
            desktopOthers[gone].Close();
            desktopOthers.Remove(gone);
        }
        foreach (var name in wanted.Where(n => !desktopOthers.ContainsKey(n)))
        {
            var other = new DesktopLyricsWindow(name);
            other.Apply(settings);
            other.Update(island.Shown, island.Lyrics);
            desktopOthers[name] = other;
        }
    }

    /// <summary>Covers the screen with the lock screen (Windows itself stays unlocked).</summary>
    public void Lock()
    {
        if (island == null || lockWindow != null) return;
        lockWindow = new LockWindow(settings, island);
        lockWindow.Dismissed += () =>
        {
            if (settings.UnlockSound) LockSounds.Play("unlock");
            foreach (var c in lockCovers) c.Close();
            lockCovers.Clear();
        };
        lockWindow.Closed += (_, _) => lockWindow = null;

        // NotchWave Lock covers every screen, so nothing on another one shows while it's up.
        foreach (var screen in Displays.All().Where(d => !d.IsMain))
        {
            var cover = new LockCover(screen, settings, island!);
            cover.Activate();
            lockCovers.Add(cover);
        }
        lockWindow.Activate();

        if (settings.LockSound) LockSounds.Play("lock");
    }

    private void OpenMain() => OpenMain(null);

    /// <summary>Opens the main window (the notch's "open NotchWave" button).</summary>
    public void ShowMain(string? page) => OpenMain(page);

    /// <summary>Opens the main window, optionally on a page ("Sound", say).</summary>
    private void OpenMain(string? page)
    {
        if (island == null) return;
        if (mainWindow == null)
        {
            mainWindow = new MainWindow(settings, island, ToggleIsland, Lock, Quit);
            mainWindow.Closed += (_, _) => mainWindow = null;
        }
        if (page != null) mainWindow.ShowPage(page);
        mainWindow.Activate();
    }

    private void ToggleIsland()
    {
        if (island == null) return;
        // Saved, so the notch stays off (or on) after a restart too.
        settings.NotchEnabled = !settings.NotchEnabled;
        settings.Save();
    }

    private void Quit()
    {
        weatherTimer?.Stop();
        idleTimer?.Stop();
        updateTimer?.Stop();
        lockWindow?.Close();
        foreach (var cover in lockCovers) cover.Close();
        lockCovers.Clear();
        weatherCancel?.Cancel();
        tray?.Dispose();
        tray = null;
        mainWindow?.Close();
        screensTimer?.Stop();
        desktopLyrics?.Close();
        foreach (var other in desktopOthers.Values) other.Close();
        desktopOthers.Clear();
        island?.Close();
        Exit();
    }
}
