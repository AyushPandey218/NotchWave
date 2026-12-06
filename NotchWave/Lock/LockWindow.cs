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

/// <summary>
/// The whole lock screen's background, behind the clock, the lyrics and the vinyl.
/// Aura and Cover are the Lyrics tab's album backgrounds; with no music they show the
/// desktop instead.
/// </summary>
public enum LockBackground { Aura, Cover, Black, White, Desktop, Picture }
public enum ClockStyle { Rounded, Classic, Light, Serif, Mono, Tall, Weekday }

/// <summary>
/// NotchWave Lock: a full-screen cover with a big clock, the song's vinyl spinning
/// with a progress bar under it, and its synced lyrics — in black and white unless you
/// turn that off. It isn't Windows' lock (Win+L does that); it covers the screen until
/// you dismiss it.
///   • Space or a click: switch between the clock and the lyrics (the vinyl stays).
///   • Twice quickly, or Esc: dismiss.
/// One background (Settings → Lock → Background) covers the whole screen: the lyrics
/// canvas draws it behind everything, the clock included.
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
    private readonly Rectangle shade;
    private readonly LyricsCanvas words;
    private readonly StackPanel clockPanel;
    private readonly TextBlock dateText;
    private readonly TextBlock timeText;
    private readonly StackPanel vinyl;
    private readonly Grid record;
    private readonly RotateTransform spin = new();
    private readonly Ellipse recordLabel;
    private readonly ScaleTransform progressFill = new() { ScaleX = 0 };
    private readonly Border barTrack, barFill;
    private readonly TextBlock elapsedText, leftText;
    private const double BarWidth = 260;
    private string labelKey = "-";

    private enum View { Clock, Lyrics }
    private View view = View.Clock;
    private DateTime lastPress = DateTime.MinValue;
    private string pictureKey = "";
    private LockBackground? appliedMode;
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
        shade = new Rectangle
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

        // ----- the progress bar under the vinyl, with the times -----
        var bar = new Grid { Width = BarWidth, Height = 4, Margin = new Thickness(0, 22, 0, 0) };
        barTrack = new Border { CornerRadius = new CornerRadius(2) };
        barFill = new Border { CornerRadius = new CornerRadius(2), RenderTransform = progressFill };
        bar.Children.Add(barTrack);
        bar.Children.Add(barFill);
        elapsedText = new TextBlock { FontSize = 12, Foreground = new SolidColorBrush(Color.FromArgb(170, 255, 255, 255)) };
        leftText = new TextBlock { FontSize = 12, Foreground = new SolidColorBrush(Color.FromArgb(170, 255, 255, 255)), HorizontalAlignment = HorizontalAlignment.Right };
        var times = new Grid { Width = BarWidth, Margin = new Thickness(0, 6, 0, 0) };
        times.Children.Add(elapsedText);
        times.Children.Add(leftText);

        vinyl = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, 0, 70) };
        vinyl.Children.Add(record);
        vinyl.Children.Add(bar);
        vinyl.Children.Add(times);

        // ----- the background and the lyrics: one full-screen canvas -----
        words = new LyricsCanvas();

        // ----- root -----
        root = new Grid { Background = new SolidColorBrush(Colors.Black), Opacity = 0, RequestedTheme = ElementTheme.Dark };
        root.Children.Add(picture);   // Desktop / Picture
        root.Children.Add(shade);
        root.Children.Add(words);     // Aura / Cover / Black / White, and the lyrics
        root.Children.Add(clockPanel);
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


    private void SetView(View next)
    {
        view = next;
        lyricIndex = int.MinValue;
        bool lyricsView = view == View.Lyrics && island.Lyrics != null && island.Playing?.HasTimeline == true;
        clockPanel.Visibility = lyricsView ? Visibility.Collapsed : Visibility.Visible;
        vinyl.Visibility = island.Playing == null ? Visibility.Collapsed : Visibility.Visible; // under the lyrics too
        if (!lyricsView) words.ShowLine(null, clock.Elapsed.TotalSeconds); // the background stays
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

    /// <summary>The background in use: Aura and Cover need a song's cover, else the desktop.</summary>
    private LockBackground Mode()
    {
        var m = settings.LockBackdrop;
        if (m is LockBackground.Aura or LockBackground.Cover && island.Playing?.Art == null) m = LockBackground.Desktop;
        return m;
    }

    private bool LyricsView => view == View.Lyrics && island.Lyrics != null && island.Playing?.HasTimeline == true;

    /// <summary>The background, and ink that reads on it (dark on White).</summary>
    private void ApplyLook()
    {
        var m = Mode();
        appliedMode = m;
        bool photo = m is LockBackground.Desktop or LockBackground.Picture;
        bool light = m == LockBackground.White;
        string color = settings.LockBlackWhite ? (light ? "#1A1A1A" : "#FFFFFF") : settings.LyricColor;
        words.Configure(
            settings.LyricStyle,
            m switch
            {
                LockBackground.White => LyricBackground.White,
                LockBackground.Cover => LyricBackground.Cover,
                LockBackground.Aura => LyricBackground.Aura,
                _ => LyricBackground.Black,
            },
            color,
            settings.LyricScatter,
            settings.LyricTilt,
            clear: photo,                 // Desktop / Picture show through
            pictures: false);
        picture.Visibility = shade.Visibility = photo ? Visibility.Visible : Visibility.Collapsed;
        root.Background = new SolidColorBrush(light ? Colors.White : Colors.Black);

        Color ink = light ? Color.FromArgb(255, 22, 20, 28) : Colors.White;
        dateText.Foreground = new SolidColorBrush(Typo.WithAlpha(ink, 220));
        barTrack.Background = new SolidColorBrush(Typo.WithAlpha(ink, 60));
        barFill.Background = new SolidColorBrush(ink);
        elapsedText.Foreground = leftText.Foreground = new SolidColorBrush(Typo.WithAlpha(ink, 170));
        timeText.Foreground = settings.ClockGlass
            ? new LinearGradientBrush
            {
                StartPoint = new Point(0, 0), EndPoint = new Point(0, 1),
                GradientStops =
                {
                    new GradientStop { Color = Typo.WithAlpha(ink, 235), Offset = 0 },
                    new GradientStop { Color = Typo.WithAlpha(ink, 70), Offset = 0.55 },
                    new GradientStop { Color = Typo.WithAlpha(ink, 140), Offset = 1 },
                },
            }
            : new SolidColorBrush(ink);
        lyricIndex = int.MinValue; // redraw the line in the new look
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


        // ----- vinyl size -----
        double k = 0.7 + 0.6 * settings.PlayerSize;
        vinyl.RenderTransform = new ScaleTransform { ScaleX = k, ScaleY = k };
        vinyl.RenderTransformOrigin = new Point(0.5, 1);
        record.Visibility = settings.PlayerRecord ? Visibility.Visible : Visibility.Collapsed;

        // ----- lyrics: size, and room for the vinyl below -----
        words.TextScale = LyricsCanvas.SizeScale(settings.LockLyricSize);
        words.BottomRoom = settings.PlayerRecord ? 0.3 : 0;
        ApplyLook();
        labelKey = feedKey = "-";
        OnMedia();

        pictureKey = "";
        _ = LoadBackground();
    }

    // =====================================================================
    //  Background & media
    // =====================================================================

    /// <summary>Desktop and Picture: the image behind everything (blurred, black and white if set).</summary>
    private async Task LoadBackground()
    {
        var mode = Mode();
        if (mode is not (LockBackground.Desktop or LockBackground.Picture))
        {
            pictureKey = "";
            picture.Source = null;
            return;
        }
        string key = $"{mode}|{settings.LockBlur:0.00}|{settings.LockPicture}|{settings.LockBlackWhite}";
        if (key == pictureKey) return;
        pictureKey = key;
        ImageSource? image = mode == LockBackground.Picture
            ? await ImageBlur.FromFileAsync(settings.LockPicture, settings.LockBlur, settings.LockBlackWhite)
            : await ImageBlur.FromFileAsync(ImageBlur.WallpaperPath(), settings.LockBlur, settings.LockBlackWhite);
        if (pictureKey != key) return;
        picture.Source = image;
    }

    private void OnMedia()
    {
        var np = island.Playing;
        vinyl.Visibility = np == null ? Visibility.Collapsed : Visibility.Visible;
        if (Mode() != appliedMode) ApplyLook(); // music started or stopped: Aura/Cover ⇄ desktop
        _ = LoadBackground();
        if (np == null) return;
        _ = LabelRecord(np);
        _ = FeedBackground(np);
        _ = TintWords(np.Art);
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

    /// <summary>Cover and Aura behind everything: the album (in black and white when the lock screen is).</summary>
    private string feedKey = "-";
    private async Task FeedBackground(NowPlaying np)
    {
        if (Mode() is not (LockBackground.Cover or LockBackground.Aura)) return;
        string key = $"{np.ArtKey}|{settings.LockBlackWhite}|{settings.LockBlur:0.00}|{Mode()}";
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

        words.Tick(now); // the background moves in both views
        if (LyricsView && np != null && island.Lyrics is { } lyrics)
        {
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
