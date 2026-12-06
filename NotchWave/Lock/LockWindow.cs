using System.Diagnostics;
using Microsoft.UI;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Text;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Windows.Foundation;
using Windows.Graphics;
using Windows.UI;
using NotchWave.Desktop;
using NotchWave.Main;
using NotchWave.Media;
using NotchWave.Settings;

namespace NotchWave.Lock;

public enum LockBackground { Cover, Desktop, Picture }
public enum ClockStyle { Rounded, Classic, Light, Serif, Mono, Tall, Weekday }
public enum PlayerGlass { Liquid, Frosted, Dark }

/// <summary>Behind the lock-screen lyrics: the lock screen's own picture, or a lyric background.</summary>
public enum LockLyricBackground { Lock, Black, White, Cover, Aura }

/// <summary>
/// NotchWave Lock: a full-screen cover with a big clock, the song's vinyl spinning
/// with a progress bar under it, and its synced lyrics — in black and white unless you
/// turn that off. It isn't Windows' lock (Win+L does that); it covers the screen until
/// you dismiss it.
///   • Space or a click: switch between the clock and the lyrics (the vinyl stays).
///   • Twice quickly, or Esc: dismiss.
///   • Click the vinyl: the album becomes the wallpaper; again: the lyrics.
/// </summary>
public sealed class LockWindow : Window
{
    private static readonly TimeSpan DoublePress = TimeSpan.FromMilliseconds(400);

    private readonly AppSettings settings;
    private readonly IslandWindow island;
    private readonly Native.RenderLoop frame = new();
    private readonly Stopwatch clock = Stopwatch.StartNew();

    private readonly ContentControl focusHost;
    private readonly Grid root;
    private readonly Image picture;
    private readonly LyricsCanvas words;
    private readonly StackPanel clockPanel;
    private readonly TextBlock dateText;
    private readonly TextBlock timeText;
    private readonly StackPanel vinyl;
    private readonly Grid record;
    private readonly RotateTransform spin = new();
    private readonly Ellipse recordLabel;
    private readonly ScaleTransform progressFill = new() { ScaleX = 0 };
    private readonly TextBlock elapsedText, leftText;
    private const double BarWidth = 260;
    private string labelKey = "-";

    private enum View { Clock, CoverWallpaper, Lyrics }
    private View view = View.Clock;
    private DateTime lastPress = DateTime.MinValue;
    private string pictureKey = "";
    private int lyricIndex = int.MinValue;
    private double lastFrame;
    private bool leaving;
    private double fade;

    public event Action? Dismissed;

    // =====================================================================
    //  Constructor
    // =====================================================================

    public LockWindow(AppSettings settings, IslandWindow island)
    {
        this.settings = settings;
        this.island = island;
        Title = "NotchWave Lock";

        // ----- background -----
        picture = new Image { Stretch = Stretch.UniformToFill };
        var shade = new Rectangle
        {
            Fill = new LinearGradientBrush
            {
                StartPoint = new Point(0, 0), EndPoint = new Point(0, 1),
                GradientStops =
                {
                    new GradientStop { Color = Color.FromArgb(120, 0, 0, 0), Offset = 0 },
                    new GradientStop { Color = Color.FromArgb(20, 0, 0, 0), Offset = 0.45 },
                    new GradientStop { Color = Color.FromArgb(160, 0, 0, 0), Offset = 1 },
                },
            },
        };

        // ----- clock -----
        dateText = new TextBlock { FontSize = 20, FontWeight = FontWeights.SemiBold, Foreground = new SolidColorBrush(Color.FromArgb(220, 255, 255, 255)), HorizontalAlignment = HorizontalAlignment.Center };
        timeText = new TextBlock { HorizontalAlignment = HorizontalAlignment.Center, Foreground = new SolidColorBrush(Colors.White) };
        clockPanel = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Top, Spacing = -4 };
        clockPanel.Children.Add(dateText);
        clockPanel.Children.Add(timeText);

        // ----- vinyl -----
        recordLabel = new Ellipse { Width = 64, Height = 64 };
        record = new Grid { Width = 160, Height = 160, HorizontalAlignment = HorizontalAlignment.Center, RenderTransform = spin, RenderTransformOrigin = new Point(0.5, 0.5) };
        record.Children.Add(new Ellipse
        {
            Fill = new RadialGradientBrush
            {
                GradientStops =
                {
                    new GradientStop { Color = Color.FromArgb(255, 24, 24, 28), Offset = 0.42 },
                    new GradientStop { Color = Color.FromArgb(255, 10, 10, 12), Offset = 0.6 },
                    new GradientStop { Color = Color.FromArgb(255, 28, 28, 32), Offset = 0.75 },
                    new GradientStop { Color = Color.FromArgb(255, 8, 8, 10), Offset = 1 },
                },
            },
        });
        record.Children.Add(new Ellipse
        {
            Fill = new LinearGradientBrush
            {
                StartPoint = new Point(0, 0), EndPoint = new Point(1, 1),
                GradientStops =
                {
                    new GradientStop { Color = Color.FromArgb(0, 255, 255, 255), Offset = 0.3 },
                    new GradientStop { Color = Color.FromArgb(36, 255, 255, 255), Offset = 0.5 },
                    new GradientStop { Color = Color.FromArgb(0, 255, 255, 255), Offset = 0.7 },
                },
            },
        });
        record.Children.Add(recordLabel);
        record.Children.Add(new Ellipse { Width = 8, Height = 8, Fill = new SolidColorBrush(Color.FromArgb(255, 12, 12, 14)) });
        record.Tapped += OnCoverTapped;

        // ----- the progress bar under the vinyl, with the times -----
        var bar = new Grid { Width = BarWidth, Height = 4, Margin = new Thickness(0, 22, 0, 0) };
        bar.Children.Add(new Border { CornerRadius = new CornerRadius(2), Background = new SolidColorBrush(Color.FromArgb(60, 255, 255, 255)) });
        bar.Children.Add(new Border { CornerRadius = new CornerRadius(2), Background = new SolidColorBrush(Colors.White), RenderTransform = progressFill });
        elapsedText = new TextBlock { FontSize = 12, Foreground = new SolidColorBrush(Color.FromArgb(170, 255, 255, 255)) };
        leftText = new TextBlock { FontSize = 12, Foreground = new SolidColorBrush(Color.FromArgb(170, 255, 255, 255)), HorizontalAlignment = HorizontalAlignment.Right };
        var times = new Grid { Width = BarWidth, Margin = new Thickness(0, 6, 0, 0) };
        times.Children.Add(elapsedText);
        times.Children.Add(leftText);

        vinyl = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, 0, 70) };
        vinyl.Children.Add(record);
        vinyl.Children.Add(bar);
        vinyl.Children.Add(times);

        // ----- lyrics (above the vinyl) -----
        words = new LyricsCanvas { Visibility = Visibility.Collapsed };
        ApplyLyricLook();

        // ----- root -----
        root = new Grid { Background = new SolidColorBrush(Colors.Black), Opacity = 0, RequestedTheme = ElementTheme.Dark };
        root.Children.Add(picture);
        root.Children.Add(shade);
        root.Children.Add(clockPanel);
        root.Children.Add(words);   // under the vinyl, so a lyric background never hides it
        root.Children.Add(vinyl);
        root.Tapped += (_, _) => Press();
        root.SizeChanged += (_, _) => Restyle();

        focusHost = new ContentControl
        {
            Content = root,
            IsTabStop = true,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            VerticalContentAlignment = VerticalAlignment.Stretch,
            UseSystemFocusVisuals = false,
        };
        focusHost.KeyDown += OnKey;
        Content = focusHost;

        // Full-screen on the main display, above everything.
        var area = DisplayArea.Primary.OuterBounds;
        AppWindow.MoveAndResize(new RectInt32(area.X, area.Y, area.Width, area.Height));
        AppWindow.SetPresenter(AppWindowPresenterKind.FullScreen);
        AppWindow.IsShownInSwitchers = false;

        frame.Tick += Frame;
        Activated += (_, _) => focusHost.Focus(FocusState.Programmatic);
        island.MediaUpdated += OnMedia;
        Closed += (_, _) => { frame.Stop(); island.MediaUpdated -= OnMedia; };

        Restyle();
        OnMedia();
        if (settings.LyricsOnLock) SetView(View.Lyrics);
        lastFrame = clock.Elapsed.TotalSeconds;
        frame.Start();
    }

    // =====================================================================
    //  Input
    // =====================================================================

    private void OnKey(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == Windows.System.VirtualKey.Escape) { Dismiss(); e.Handled = true; }
        else if (e.Key == Windows.System.VirtualKey.Space) { Press(); e.Handled = true; }
    }

    private void Press()
    {
        var now = DateTime.Now;
        if (now - lastPress < DoublePress) { Dismiss(); return; }
        lastPress = now;
        SetView(view == View.Lyrics ? View.Clock : View.Lyrics);
    }

    private void OnCoverTapped(object sender, TappedRoutedEventArgs e)
    {
        e.Handled = true;
        SetView(view switch { View.Clock => View.CoverWallpaper, View.CoverWallpaper => View.Lyrics, _ => View.Clock });
    }

    private void SetView(View next)
    {
        view = next;
        lyricIndex = int.MinValue;
        bool lyricsView = view == View.Lyrics && island.Lyrics != null && island.Playing?.HasTimeline == true;
        words.Visibility = lyricsView ? Visibility.Visible : Visibility.Collapsed;
        clockPanel.Visibility = lyricsView ? Visibility.Collapsed : Visibility.Visible;
        vinyl.Visibility = island.Playing == null ? Visibility.Collapsed : Visibility.Visible; // stays under the lyrics too
        if (!lyricsView) words.Clear();
        pictureKey = "";
        _ = LoadBackground();
    }

    public void Dismiss()
    {
        if (leaving) return;
        leaving = true;
        frame.Start();
    }

    // =====================================================================
    //  Look
    // =====================================================================

    private void ApplyLyricLook()
    {
        // Black and white: every lyric colour becomes white (the faint words stay grey).
        // "Lock" keeps the lock screen's own picture behind the words; the rest are the
        // Lyrics tab's backgrounds, fed with the album below (FeedBackground).
        var choice = settings.LockLyricBackground;
        words.Configure(
            settings.LyricStyle,
            choice switch
            {
                LockLyricBackground.White => LyricBackground.White,
                LockLyricBackground.Cover => LyricBackground.Cover,
                LockLyricBackground.Aura => LyricBackground.Aura,
                _ => LyricBackground.Black,
            },
            settings.LockBlackWhite ? "#FFFFFF" : settings.LyricColor,
            settings.LyricScatter,
            settings.LyricTilt,
            clear: choice == LockLyricBackground.Lock,
            pictures: false);
    }

    public void Restyle()
    {
        double h = root.ActualHeight > 0 ? root.ActualHeight : 1080;
        clockPanel.Margin = new Thickness(0, h * 0.1, 0, 0);

        // ----- clock -----
        double size = h * (0.1 + 0.16 * settings.ClockSize);
        timeText.FontSize = size;
        timeText.CharacterSpacing = 0;
        timeText.FontStyle = Windows.UI.Text.FontStyle.Normal;
        (timeText.FontFamily, timeText.FontWeight) = settings.ClockStyle switch
        {
            ClockStyle.Classic => (new FontFamily("Segoe UI"), FontWeights.SemiBold),
            ClockStyle.Light => (new FontFamily("Segoe UI Variable Display, Segoe UI"), FontWeights.ExtraLight),
            ClockStyle.Serif => (new FontFamily("Georgia, Cambria"), FontWeights.Normal),
            ClockStyle.Mono => (new FontFamily("Cascadia Mono, Consolas"), FontWeights.Normal),
            ClockStyle.Tall => (new FontFamily("Bahnschrift, Segoe UI"), FontWeights.Bold),
            ClockStyle.Weekday => (new FontFamily("Segoe UI Variable Display, Segoe UI"), FontWeights.Light),
            _ => (new FontFamily("Segoe UI Variable Display, Segoe UI"), FontWeights.SemiBold),
        };
        if (settings.ClockStyle == ClockStyle.Tall) timeText.FontStretch = Windows.UI.Text.FontStretch.Condensed;
        if (settings.ClockStyle == ClockStyle.Weekday)
        {
            timeText.FontSize = size * 0.42;
            timeText.CharacterSpacing = 900;
        }

        timeText.Foreground = settings.ClockGlass
            ? new LinearGradientBrush
            {
                StartPoint = new Point(0, 0), EndPoint = new Point(0, 1),
                GradientStops =
                {
                    new GradientStop { Color = Color.FromArgb(235, 255, 255, 255), Offset = 0 },
                    new GradientStop { Color = Color.FromArgb(70, 255, 255, 255), Offset = 0.55 },
                    new GradientStop { Color = Color.FromArgb(140, 255, 255, 255), Offset = 1 },
                },
            }
            : new SolidColorBrush(Colors.White);

        // ----- vinyl size -----
        double k = 0.7 + 0.6 * settings.PlayerSize;
        vinyl.RenderTransform = new ScaleTransform { ScaleX = k, ScaleY = k };
        vinyl.RenderTransformOrigin = new Point(0.5, 1);
        record.Visibility = settings.PlayerRecord ? Visibility.Visible : Visibility.Collapsed;

        // ----- lyrics: size, and room for the vinyl below -----
        words.TextScale = LyricsCanvas.SizeScale(settings.LockLyricSize);
        words.BottomRoom = settings.PlayerRecord ? 0.3 : 0;
        ApplyLyricLook();
        labelKey = feedKey = "-";
        OnMedia();

        pictureKey = "";
        _ = LoadBackground();
    }

    // =====================================================================
    //  Background & media
    // =====================================================================

    private async Task LoadBackground()
    {
        var np = island.Playing;
        var mode = view == View.CoverWallpaper ? LockBackground.Cover : settings.LockBackground;
        double blur = view == View.CoverWallpaper ? 0 : settings.LockBlur;
        if (mode == LockBackground.Cover && np?.Art == null) mode = LockBackground.Desktop;

        string key = $"{mode}|{blur:0.00}|{np?.ArtKey}|{settings.LockPicture}|{settings.LockBlackWhite}";
        if (key == pictureKey) return;
        pictureKey = key;
        ImageSource? image = mode switch
        {
            LockBackground.Cover => await ImageBlur.FromBytesAsync(np?.Art, blur, settings.LockBlackWhite),
            LockBackground.Picture => await ImageBlur.FromFileAsync(settings.LockPicture, blur, settings.LockBlackWhite),
            _ => await ImageBlur.FromFileAsync(ImageBlur.WallpaperPath(), blur, settings.LockBlackWhite),
        };
        if (pictureKey != key) return;
        picture.Source = image;
    }

    private void OnMedia()
    {
        var np = island.Playing;
        vinyl.Visibility = np == null ? Visibility.Collapsed : Visibility.Visible;
        if (np == null) return;
        _ = LabelRecord(np);
        _ = FeedBackground(np);
        _ = TintWords(np.Art);
        _ = LoadBackground();
    }

    /// <summary>The record's label: the cover (black and white when the lock screen is).</summary>
    private async Task LabelRecord(NowPlaying np)
    {
        string key = $"{np.ArtKey}|{settings.LockBlackWhite}";
        if (key == labelKey) return;
        labelKey = key;
        ImageSource? image = settings.LockBlackWhite ? await ImageBlur.FromBytesAsync(np.Art, 0, gray: true) : island.Cover;
        if (labelKey != key) return;
        recordLabel.Fill = image != null
            ? new ImageBrush { ImageSource = image, Stretch = Stretch.UniformToFill }
            : new SolidColorBrush(Color.FromArgb(255, 60, 60, 64));
    }

    /// <summary>Cover and Aura behind the lyrics: the album (in black and white when the lock screen is).</summary>
    private string feedKey = "-";
    private async Task FeedBackground(NowPlaying np)
    {
        if (settings.LockLyricBackground is not (LockLyricBackground.Cover or LockLyricBackground.Aura)) return;
        string key = $"{np.ArtKey}|{settings.LockBlackWhite}|{settings.LockBlur:0.00}|{settings.LockLyricBackground}";
        if (key == feedKey) return;
        feedKey = key;
        byte[]? art = settings.LockBlackWhite ? await ImageBlur.GrayBytesAsync(np.Art) : np.Art;
        var sharp = await ImageBlur.FromBytesAsync(art, 0);
        var soft = await ImageBlur.FromBytesAsync(art, Math.Max(0.35, settings.LockBlur));
        if (feedKey != key) return;
        words.SetSoftBackdrop(sharp);
        words.SetCoverArt(art);
        words.SetAuraBackdrop(soft);
    }

    private string tintKey = "-";
    private async Task TintWords(byte[]? art)
    {
        string key = island.Playing?.ArtKey ?? "";
        if (key == tintKey) return;
        tintKey = key;
        words.SetArt(await ArtPalette.FromAsync(art));
    }

    // =====================================================================
    //  Every frame
    // =====================================================================

    private void Frame()
    {
        double now = clock.Elapsed.TotalSeconds;
        double dt = Math.Min(0.1, now - lastFrame);
        lastFrame = now;

        fade = leaving ? Math.Max(0, fade - dt / 0.25) : Math.Min(1, fade + dt / 0.35);
        root.Opacity = fade;
        if (leaving && fade == 0)
        {
            frame.Stop();
            Dismissed?.Invoke();
            Close();
            return;
        }

        var t = DateTime.Now;
        string time = t.ToString("h:mm", System.Globalization.CultureInfo.InvariantCulture);
        if (settings.ClockStyle == ClockStyle.Weekday)
        {
            timeText.Text = t.ToString("dddd").ToUpperInvariant();
            dateText.Text = $"{time}  ·  {t:d MMMM}";
        }
        else
        {
            timeText.Text = time;
            dateText.Text = t.ToString("dddd, d MMMM");
        }

        var np = island.Playing;
        if (np != null)
        {
            if (np.IsPlaying) spin.Angle = (spin.Angle + dt * 33.3 / 60 * 360 * 0.25) % 360;

            if (np.HasTimeline)
            {
                var pos = np.EstimatedPosition;
                progressFill.ScaleX = Math.Clamp(pos.TotalSeconds / np.Duration.TotalSeconds, 0, 1);
                string elapsed = Time(pos), left = "-" + Time(np.Duration - pos);
                if (elapsedText.Text != elapsed) elapsedText.Text = elapsed;
                if (leftText.Text != left) leftText.Text = left;
            }
        }

        if (words.Visibility == Visibility.Visible && np != null && island.Lyrics is { } lyrics)
        {
            words.Tick(now);
            var pos = np.EstimatedPosition + TimeSpan.FromMilliseconds(150);
            int i = lyrics.IndexAt(pos);
            if (i != lyricIndex)
            {
                lyricIndex = i;
                words.ShowLine(DesktopLyricsWindow.LineFor(np, lyrics, i), now);
            }
            words.UpdateLine(pos);
        }
    }

    private static string Time(TimeSpan t)
    {
        if (t < TimeSpan.Zero) t = TimeSpan.Zero;
        return t.TotalHours >= 1 ? $"{(int)t.TotalHours}:{t.Minutes:00}:{t.Seconds:00}" : $"{(int)t.TotalMinutes}:{t.Seconds:00}";
    }
}
