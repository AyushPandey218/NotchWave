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
/// it shows the album (turntable, sleeve, aura) or the lyrics. With nothing to
/// show it fades away and your normal wallpaper is back.
///
/// One of these sits on the screen picked in Displays; every other monitor gets a
/// companion (made with that screen's device name): the same background, with the
/// album art, the song and a progress bar instead of the lyrics or the album scene.
/// It appears and fades with the main one.
/// </summary>
public sealed class DesktopLyricsWindow : Window
{
    private const double FadeSeconds = 0.6;

    [DllImport("user32.dll")] private static extern bool ShowWindow(nint hwnd, int cmd);
    private const int SW_HIDE = 0, SW_SHOWNOACTIVATE = 4;

    private readonly nint hwnd;
    private readonly Grid root;
    private readonly LyricsCanvas canvas;
    private readonly AlbumScene album;
    private readonly NowPlayingCard card = new() { Visibility = Visibility.Collapsed };
    private readonly string? companionOf;   // a companion's screen (device name); null for the main layer
    private bool Companion => companionOf != null;
    private bool lightBackground;
    private readonly Native.RenderLoop frameTimer = new(); // in step with the display
    private readonly Stopwatch clock = Stopwatch.StartNew();
    private readonly SubclassProc subclass;

    private NowPlaying? playing;
    private SyncedLyrics? lyrics;
    private string artKey = "-";
    private int currentIndex = int.MinValue;

    private bool attached;
    private bool enabled = true;
    private string screenName = "";

    // The screen the desktop layer is on (the main one unless picked in Displays).
    private Windows.Graphics.RectInt32 Screen =>
        Native.Displays.Find(Companion ? companionOf : screenName)?.Bounds ?? DisplayArea.Primary.OuterBounds;
    private DesktopStyle style = DesktopStyle.Lyrics;
    private bool shown;
    private double fade;       // 0 = hidden, 1 = fully shown
    private double lastFrame;
    private double lastFit;
    private string appliedSignature = "";
    private double lockBlur = -1;   // Aura uses the lock screen's blur amount
    private double coverBlur = -1;  // Cover: the Lyrics tab's Cover blur (album styles stay sharp)
    private int coverRequest;

    /// <param name="companionScreen">For a companion: the device name of its screen.</param>
    public DesktopLyricsWindow(string? companionScreen = null)
    {
        companionOf = companionScreen;
        Title = "NotchWave desktop";
        hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);

        canvas = new LyricsCanvas();
        canvas.SizeChanged += (_, _) => currentIndex = int.MinValue; // redraw the line at the new size
        album = new AlbumScene { Visibility = Visibility.Collapsed };

        root = new Grid { Opacity = 0 };
        root.Children.Add(canvas);
        root.Children.Add(album);
        root.Children.Add(card);
        Content = root;

        // Frameless, never in the taskbar or Alt+Tab.
        var presenter = OverlappedPresenter.Create();
        presenter.SetBorderAndTitleBar(false, false);
        presenter.IsResizable = false;
        AppWindow.SetPresenter(presenter);
        AppWindow.IsShownInSwitchers = false;
        subclass = (h, msg, w, l, id, data) => msg == WM_NCCALCSIZE && w != 0 ? 0 : DefSubclassProc(h, msg, w, l);
        SetWindowSubclass(hwnd, subclass, 1, 0);

        frameTimer.Tick += Frame;
        Closed += (_, _) => frameTimer.Stop();
    }

    /// <summary>Takes on/off, the style and the lyric look.</summary>
    public void Apply(AppSettings settings)
    {
        // Every saved setting arrives here, most of them not ours (a lock-screen picture,
        // a notch switch). Rebuilding for those cleared the line and redrew the scene,
        // which flashed on picture and cover backgrounds. Only act on our own settings.
        string signature = string.Join("|", settings.DesktopLyrics, settings.DesktopStyle, settings.LyricSize,
            settings.DesktopDisplayName, settings.LyricStyle, settings.LyricBackground,
            settings.LyricColor, settings.LyricScatter, settings.LyricTilt, settings.LyricPictures, settings.LockBlur, settings.LyricCoverBlur, settings.DesktopCardSize);
        if (signature == appliedSignature) return;
        appliedSignature = signature;
        if (settings.LockBlur != lockBlur)
        {
            lockBlur = settings.LockBlur;
            _ = BlurForAura(playing?.Art, artKey);
        }

        enabled = settings.DesktopLyrics;
        style = settings.DesktopStyle;
        double cb = style == DesktopStyle.Lyrics ? LyricsCanvas.CoverBlur(settings.LyricCoverBlur) : 0;
        if (cb != coverBlur)
        {
            coverBlur = cb;
            _ = FeedCover(playing?.Art, artKey);
        }
        lightBackground = style == DesktopStyle.Lyrics && settings.LyricBackground == LyricBackground.White;
        card.SetInk(lightBackground);
        card.Size = settings.DesktopCardSize;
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

        currentIndex = int.MinValue;
        Refresh();
    }

    /// <summary>Called whenever the song, its state or its lyrics change.</summary>
    public async void Update(NowPlaying? np, SyncedLyrics? found)
    {
        try { await UpdateAsync(np, found); }
        catch (Exception ex) { CrashLog.Write("desktop: new song", ex); }
    }

    private async Task UpdateAsync(NowPlaying? np, SyncedLyrics? found)
    {
        if (!ReferenceEquals(found, lyrics)) currentIndex = int.MinValue;
        playing = np;
        lyrics = found;
        album.SetSong(np);
        if (Companion) card.SetSong(np);

        string key = np?.ArtKey ?? "";
        if (key != artKey)
        {
            artKey = key;
            var look = await ArtPalette.FromAsync(np?.Art);
            var cover = await ImageBlur.FromBytesAsync(np?.Art, 0);
            var glow = await ImageBlur.FromBytesAsync(np?.Art, 0.7);
            if (artKey != key) return; // a newer song arrived meanwhile
            canvas.SetArt(look);
            _ = FeedCover(np?.Art, key);     // Cover background: the album and the water over it
            _ = BlurForAura(np?.Art, key);
            album.SetCover(cover, glow);
        }
        Refresh();
    }

    /// <summary>Cover: the album behind, and the water that reveals it, blurred as set.</summary>
    private async Task FeedCover(byte[]? art, string key)
    {
        int request = ++coverRequest;
        byte[]? bytes = await ImageBlur.BytesAsync(art, Math.Max(0, coverBlur));
        var image = await ImageBlur.FromBytesAsync(bytes, 0);
        if (artKey != key || request != coverRequest) return; // a newer song or setting arrived meanwhile
        canvas.SetSoftBackdrop(image);
        canvas.SetCoverArt(bytes);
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

    private bool ShouldShow => AlbumShowing;

    private void Refresh()
    {
        bool albumOn = AlbumShowing;
        canvas.Visibility = albumOn ? Visibility.Visible : Visibility.Collapsed;
        album.Visibility = !Companion && albumOn && style is DesktopStyle.Turntable or DesktopStyle.Sleeve or DesktopStyle.Aura ? Visibility.Visible : Visibility.Collapsed;
        card.Visibility = Companion && albumOn ? Visibility.Visible : Visibility.Collapsed;

        if (ShouldShow && !attached) attached = Attach();
        if (ShouldShow && attached && !shown)
        {
            shown = true;
            ShowWindow(hwnd, SW_SHOWNOACTIVATE);
        }
        lastFrame = clock.Elapsed.TotalSeconds;
        frameTimer.Start();
    }

    private bool Attach()
    {
        var screen = Screen;
        return WallpaperHost.Attach(hwnd, screen.X, screen.Y, screen.Width, screen.Height) != WallpaperHost.Layout.None;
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
            if (Companion) card.Tick(playing);
            else album.Tick(dt, playing);
            if (!Companion && style == DesktopStyle.Lyrics && lyrics != null && canvas.ActualWidth > 0)
            {
                var pos = Media.LyricClock.Now(playing!);
                int i = lyrics.IndexAt(pos);
                if (i != currentIndex)
                {
                    currentIndex = i;
                    canvas.ShowLine(LineFor(playing!, lyrics, i), now);
                }
                canvas.UpdateLine(pos);
            }
        }

        // Nothing moving: no need to keep drawing every frame.
        bool moving = AlbumShowing && (playing!.IsPlaying || (!Companion && !album.Settled(playing!.IsPlaying)));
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
