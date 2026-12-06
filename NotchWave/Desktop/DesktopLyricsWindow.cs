using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using Microsoft.UI;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Text;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.UI;
using NotchWave.Lyrics;
using NotchWave.Media;
using NotchWave.Settings;
using static NotchWave.Native.Win32;

namespace NotchWave.Desktop;

/// <summary>
/// The layer inside the wallpaper, behind the desktop icons. While music plays
/// it shows the album (turntable, sleeve, aura, live colours) or the lyrics;
/// the desktop clock can sit on top. With nothing to show it fades away and
/// your normal wallpaper is back; with only the clock on, it draws your
/// wallpaper itself so the clock has something to sit on.
/// </summary>
public sealed class DesktopLyricsWindow : Window
{
    private static readonly TimeSpan Lead = TimeSpan.FromMilliseconds(150);
    private const double FadeSeconds = 0.6;

    [DllImport("user32.dll")] private static extern bool ShowWindow(nint hwnd, int cmd);
    private const int SW_HIDE = 0, SW_SHOWNOACTIVATE = 4;

    private readonly nint hwnd;
    private readonly Grid root;
    private readonly Image wallpaper;
    private readonly LyricsCanvas canvas;
    private readonly AlbumScene album;
    private readonly StackPanel clockPanel;
    private readonly TextBlock clockDay, clockDate, clockTime;
    private readonly Native.RenderLoop frameTimer = new(); // in step with the display
    private readonly DispatcherQueueTimer secondTimer;
    private readonly Stopwatch clock = Stopwatch.StartNew();
    private readonly SubclassProc subclass;

    private NowPlaying? playing;
    private SyncedLyrics? lyrics;
    private string artKey = "-";
    private string wallpaperPath = "";
    private int currentIndex = int.MinValue;

    private bool attached;
    private bool enabled = true;
    private bool clockOn;
    private string screenName = "";

    // The screen the desktop layer is on (the main one unless picked in Displays).
    private Windows.Graphics.RectInt32 Screen => Native.Displays.Find(screenName)?.Bounds ?? DisplayArea.Primary.OuterBounds;
    private DesktopStyle style = DesktopStyle.Lyrics;
    private bool shown;
    private double fade;       // 0 = hidden, 1 = fully shown
    private double lastFrame;
    private double lastFit;
    private string appliedSignature = "";
    private double lockBlur = -1;   // Aura uses the lock screen's blur amount

    public DesktopLyricsWindow()
    {
        Title = "NotchWave desktop";
        hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);

        wallpaper = new Image { Stretch = Stretch.UniformToFill, Visibility = Visibility.Collapsed };
        canvas = new LyricsCanvas();
        canvas.SizeChanged += (_, _) => currentIndex = int.MinValue; // redraw the line at the new size
        album = new AlbumScene { Visibility = Visibility.Collapsed };

        // The clock: weekday, date, then the time, big.
        var white = new SolidColorBrush(Colors.White);
        clockDay = new TextBlock { FontSize = 22, FontWeight = FontWeights.SemiBold, Foreground = white, CharacterSpacing = 200 };
        clockDate = new TextBlock { FontSize = 16, Foreground = new SolidColorBrush(Color.FromArgb(210, 255, 255, 255)) };
        clockTime = new TextBlock { FontSize = 96, FontWeight = FontWeights.SemiBold, Foreground = white, Margin = new Thickness(-4, -10, 0, 0), FontFamily = new FontFamily("Segoe UI Variable Display, Segoe UI") };
        clockPanel = new StackPanel { Visibility = Visibility.Collapsed, Margin = new Thickness(80) };
        clockPanel.Children.Add(clockDay);
        clockPanel.Children.Add(clockDate);
        clockPanel.Children.Add(clockTime);

        root = new Grid { Opacity = 0 };
        root.Children.Add(wallpaper);
        root.Children.Add(canvas);
        root.Children.Add(album);
        root.Children.Add(clockPanel);
        Content = root;

        // Frameless, never in the taskbar or Alt+Tab.
        var presenter = OverlappedPresenter.Create();
        presenter.SetBorderAndTitleBar(false, false);
        presenter.IsResizable = false;
        AppWindow.SetPresenter(presenter);
        AppWindow.IsShownInSwitchers = false;
        subclass = (h, msg, w, l, id, data) => msg == WM_NCCALCSIZE && w != 0 ? 0 : DefSubclassProc(h, msg, w, l);
        SetWindowSubclass(hwnd, subclass, 1, 0);

        var queue = DispatcherQueue.GetForCurrentThread();
        frameTimer.Tick += Frame;
        secondTimer = queue.CreateTimer();
        secondTimer.Interval = TimeSpan.FromSeconds(1);
        secondTimer.Tick += (_, _) => Second();
        secondTimer.Start();
        Closed += (_, _) =>
        {
            frameTimer.Stop();
            secondTimer.Stop();
        };
    }

    /// <summary>Takes on/off, the style, the clock and the lyric look.</summary>
    public void Apply(AppSettings settings)
    {
        // Every saved setting arrives here, most of them not ours (a lock-screen picture,
        // a notch switch). Rebuilding for those cleared the line and redrew the scene,
        // which flashed on picture and cover backgrounds. Only act on our own settings.
        string signature = string.Join("|", settings.DesktopLyrics, settings.DesktopStyle, settings.DesktopClock,
            settings.DesktopClockSpot, settings.DesktopDisplayName, settings.LyricStyle, settings.LyricBackground,
            settings.LyricColor, settings.LyricScatter, settings.LyricTilt, settings.LyricPictures, settings.LockBlur);
        if (signature == appliedSignature) return;
        appliedSignature = signature;
        if (settings.LockBlur != lockBlur)
        {
            lockBlur = settings.LockBlur;
            _ = BlurForAura(playing?.Art, artKey);
        }

        enabled = settings.DesktopLyrics;
        style = settings.DesktopStyle;
        clockOn = settings.DesktopClock;
        screenName = settings.DesktopDisplayName;
        album.SetStyle(style);

        canvas.AlbumWash = style != DesktopStyle.Lyrics;
        if (style == DesktopStyle.Lyrics)
        {
            canvas.Apply(settings);
        }
        else
        {
            // The album styles all sit on a soft blurred wash of the cover.
            canvas.Configure(settings.LyricStyle, LyricBackground.Cover, settings.LyricColor, 0, 0);
            canvas.ShowLine(null, clock.Elapsed.TotalSeconds);
        }

        PlaceClock(settings.DesktopClockSpot);
        currentIndex = int.MinValue;
        Refresh();
    }

    /// <summary>Called whenever the song, its state or its lyrics change.</summary>
    public async void Update(NowPlaying? np, SyncedLyrics? found)
    {
        if (!ReferenceEquals(found, lyrics)) currentIndex = int.MinValue;
        playing = np;
        lyrics = found;
        album.SetSong(np);

        string key = np?.ArtKey ?? "";
        if (key != artKey)
        {
            artKey = key;
            var look = await ArtPalette.FromAsync(np?.Art);
            var cover = await ImageBlur.FromBytesAsync(np?.Art, 0);
            var glow = await ImageBlur.FromBytesAsync(np?.Art, 0.7);
            if (artKey != key) return; // a newer song arrived meanwhile
            canvas.SetArt(look);
            canvas.SetSoftBackdrop(cover);   // Cover background: the album itself, sharp, behind
            canvas.SetCoverArt(np?.Art);     // …and the water that reveals it
            _ = BlurForAura(np?.Art, key);
            album.SetCover(cover, glow);
        }
        Refresh();
    }

    /// <summary>Aura: the album blurred the way the lock screen blurs it.</summary>
    private async Task BlurForAura(byte[]? art, string key)
    {
        var image = await ImageBlur.FromBytesAsync(art, Math.Max(0, lockBlur));
        if (artKey != key) return; // a newer song arrived meanwhile
        canvas.SetAuraBackdrop(image);
    }

    // ---------- what to show ----------

    /// <summary>Music the current style can show: lyrics need synced lyrics; the rest just a song.</summary>
    private bool AlbumShowing => enabled && playing != null &&
        (style != DesktopStyle.Lyrics || (playing.HasTimeline && lyrics != null));

    private bool ShouldShow => AlbumShowing || clockOn;

    private void Refresh()
    {
        bool albumOn = AlbumShowing;
        canvas.Visibility = albumOn ? Visibility.Visible : Visibility.Collapsed;
        album.Visibility = albumOn && style is DesktopStyle.Turntable or DesktopStyle.Sleeve or DesktopStyle.Aura ? Visibility.Visible : Visibility.Collapsed;
        wallpaper.Visibility = albumOn ? Visibility.Collapsed : Visibility.Visible;
        clockPanel.Visibility = clockOn ? Visibility.Visible : Visibility.Collapsed;
        if (!albumOn && clockOn) _ = LoadWallpaper();

        if (ShouldShow && !attached) attached = Attach();
        if (ShouldShow && attached && !shown)
        {
            shown = true;
            ShowWindow(hwnd, SW_SHOWNOACTIVATE);
        }
        lastFrame = clock.Elapsed.TotalSeconds;
        frameTimer.Start();
    }

    // The clock alone needs your wallpaper behind it, drawn by us.
    private async Task LoadWallpaper()
    {
        string? path = ImageBlur.WallpaperPath();
        if (path == null || path == wallpaperPath) return;
        wallpaperPath = path;
        wallpaper.Source = await ImageBlur.FromFileAsync(path, 0);
    }

    private bool Attach()
    {
        var screen = Screen;
        return WallpaperHost.Attach(hwnd, screen.X, screen.Y, screen.Width, screen.Height) != WallpaperHost.Layout.None;
    }

    // ---------- clock ----------

    private void PlaceClock(Spot spot)
    {
        int col = (int)spot % 3, row = (int)spot / 3;
        var h = col switch { 0 => HorizontalAlignment.Left, 1 => HorizontalAlignment.Center, _ => HorizontalAlignment.Right };
        clockPanel.HorizontalAlignment = h;
        clockPanel.VerticalAlignment = row switch { 0 => VerticalAlignment.Top, 1 => VerticalAlignment.Center, _ => VerticalAlignment.Bottom };
        // On the left, keep clear of the desktop icons.
        clockPanel.Margin = new Thickness(col == 0 ? 200 : 80, 80, 80, row == 2 ? 120 : 80);
        foreach (var t in new[] { clockDay, clockDate, clockTime })
        {
            t.HorizontalAlignment = h;
            t.TextAlignment = col switch { 0 => TextAlignment.Left, 1 => TextAlignment.Center, _ => TextAlignment.Right };
        }
        Second();
    }

    private void Second()
    {
        if (!clockOn) return;
        var now = DateTime.Now;
        clockDay.Text = now.ToString("dddd").ToUpperInvariant();
        clockDate.Text = now.ToString("d MMMM yyyy");
        // 12- or 24-hour, as Windows' region settings say.
        bool twentyFour = !CultureInfo.CurrentCulture.DateTimeFormat.ShortTimePattern.Contains('h');
        clockTime.Text = now.ToString(twentyFour ? "HH:mm" : "h:mm", CultureInfo.InvariantCulture);

        // A slideshow wallpaper changes now and then; follow it.
        if (now.Second == 0 && wallpaper.Visibility == Visibility.Visible) _ = LoadWallpaper();
    }

    // ---------- every frame ----------

    private void Frame()
    {
        double now = clock.Elapsed.TotalSeconds;
        double dt = Math.Min(0.1, now - lastFrame);
        lastFrame = now;

        // Explorer restarted: our parent window is gone, so attach again.
        if (attached && WallpaperHost.ParentLost)
        {
            attached = false;
            shown = false;
            Refresh();
        }

        // Once a second, make sure we still cover the whole screen.
        if (attached && now - lastFit > 1)
        {
            lastFit = now;
            var screen = Screen;
            WallpaperHost.Fit(hwnd, screen.X, screen.Y, screen.Width, screen.Height);
        }

        // Fade the whole layer in or out.
        double target = ShouldShow ? 1 : 0;
        fade = target > fade ? Math.Min(1, fade + dt / FadeSeconds) : Math.Max(0, fade - dt / FadeSeconds);
        root.Opacity = fade;
        if (fade == 0 && target == 0)
        {
            if (shown)
            {
                ShowWindow(hwnd, SW_HIDE);
                shown = false;
            }
            canvas.Clear();
            currentIndex = int.MinValue;
            frameTimer.Stop();
            return;
        }

        if (AlbumShowing)
        {
            canvas.Tick(now);
            album.Tick(dt, playing);
            if (style == DesktopStyle.Lyrics && lyrics != null && canvas.ActualWidth > 0)
            {
                var pos = playing!.EstimatedPosition + Lead;
                int i = lyrics.IndexAt(pos);
                if (i != currentIndex)
                {
                    currentIndex = i;
                    canvas.ShowLine(LineFor(playing, lyrics, i), now);
                }
                canvas.UpdateLine(pos);
            }
        }

        // Nothing moving: no need to keep drawing every frame (the clock has its own timer).
        bool moving = AlbumShowing && (playing!.IsPlaying || !album.Settled(playing!.IsPlaying));
        if (!moving && fade == 1 && canvas.Settled) frameTimer.Stop();
    }

    /// <summary>The line at <paramref name="i"/>; nothing before the first line.</summary>
    internal static LineInfo? LineFor(NowPlaying np, SyncedLyrics lyrics, int i)
    {
        int seed = HashCode.Combine(np.Title, i);
        // Before the first line: nothing (the song's name isn't shown as a lyric).
        if (i < 0) return null;
        var line = lyrics.Lines[i];
        var end = i + 1 < lyrics.Lines.Count ? lyrics.Lines[i + 1].At : line.At + TimeSpan.FromSeconds(5);
        string text = string.IsNullOrWhiteSpace(line.Text) ? "♪" : line.Text;
        return new LineInfo(text, line.At, end, lyrics.LineAt(i + 1), seed, After: Following(lyrics, i), Previous: i > 0 ? lyrics.LineAt(i - 1) : null,
            WordTimes: WordTimes(line, end));
    }

    /// <summary>
    /// Word timing from the lyrics, as seconds into the line, with any untagged words
    /// placed evenly between their tagged neighbours; null when the lyrics have none.
    /// </summary>
    private static IReadOnlyList<double>? WordTimes(LyricLine line, TimeSpan end)
    {
        if (line.WordTimes is not { Count: > 0 } given) return null;
        int n = given.Count;
        var t = new double?[n];
        for (int i = 0; i < n; i++) t[i] = given[i] is TimeSpan at ? Math.Max(0, (at - line.At).TotalSeconds) : null;
        t[0] ??= 0;
        double length = (end - line.At).TotalSeconds;
        for (int i = 0; i < n; i++)
        {
            if (t[i] != null) continue;
            int next = i;
            while (next < n && t[next] == null) next++;
            double from = t[i - 1]!.Value, to = next < n ? t[next]!.Value : Math.Max(from + 0.3, length * 0.9);
            for (int k = i; k < next; k++) t[k] = from + (to - from) * (k - i + 1) / (next - i + 1);
            i = next - 1;
        }
        return t.Select(x => x!.Value).ToList();
    }

    /// <summary>The next few lines after <paramref name="i"/>, for styles that show what's coming.</summary>
    private static IReadOnlyList<string> Following(SyncedLyrics lyrics, int i) =>
        Enumerable.Range(i + 1, 4).Where(k => k < lyrics.Lines.Count)
            .Select(k => string.IsNullOrWhiteSpace(lyrics.Lines[k].Text) ? "♪" : lyrics.Lines[k].Text).ToList();
}
