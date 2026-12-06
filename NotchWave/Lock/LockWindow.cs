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

/// <summary>
/// NotchWave Lock: a full-screen cover for your screen with a big clock and
/// your music. It is not Windows' lock (Win+L does that); it just covers the
/// screen until you dismiss it.
///   • Space or a click: switch between the clock and the lyrics.
///   • Twice quickly, or Esc: dismiss.
///   • Click the cover: the album becomes the wallpaper; again: the lyrics.
/// </summary>
public sealed class LockWindow : Window
{
    private static readonly TimeSpan DoublePress = TimeSpan.FromMilliseconds(400);

    private readonly AppSettings settings;
    private readonly IslandWindow island;
    private readonly Native.RenderLoop frame = new(); // in step with the display
    private readonly Stopwatch clock = Stopwatch.StartNew();

    private readonly ContentControl focusHost;
    private readonly Grid root;
    private readonly Image picture;
    private readonly LyricsCanvas words;     // the lyrics view
    private readonly StackPanel clockPanel;
    private readonly TextBlock dateText;
    private readonly TextBlock timeText;
    private readonly StackPanel player;
    private readonly Grid record;
    private readonly RotateTransform spin = new();
    private readonly Ellipse recordLabel;
    private readonly Border card;
    private readonly Border cardCover;
    private readonly TextBlock cardTitle, cardArtist;
    private readonly ScaleTransform cardFill = new() { ScaleX = 0 };
    private readonly FontIcon cardPlay;

    private enum View { Clock, CoverWallpaper, Lyrics }
    private View view = View.Clock;
    private DateTime lastPress = DateTime.MinValue;
    private string pictureKey = "";
    private int lyricIndex = int.MinValue;
    private double lastFrame;
    private bool leaving;
    private double fade;

    /// <summary>Raised once the lock screen has faded away.</summary>
    public event Action? Dismissed;

    public LockWindow(AppSettings settings, IslandWindow island)
    {
        this.settings = settings;
        this.island = island;
        Title = "NotchWave Lock";

        // ----- background: the cover, the desktop or your picture -----
        picture = new Image { Stretch = Stretch.UniformToFill };
        var shade = new Rectangle
        {
            Fill = new LinearGradientBrush
            {
                StartPoint = new Point(0, 0),
                EndPoint = new Point(0, 1),
                GradientStops =
                {
                    new GradientStop { Color = Color.FromArgb(110, 0, 0, 0), Offset = 0 },
                    new GradientStop { Color = Color.FromArgb(20, 0, 0, 0), Offset = 0.45 },
                    new GradientStop { Color = Color.FromArgb(150, 0, 0, 0), Offset = 1 },
                },
            },
        };

        // ----- clock -----
        dateText = new TextBlock { FontSize = 20, FontWeight = FontWeights.SemiBold, Foreground = new SolidColorBrush(Color.FromArgb(225, 255, 255, 255)), HorizontalAlignment = HorizontalAlignment.Center };
        timeText = new TextBlock { HorizontalAlignment = HorizontalAlignment.Center, Foreground = new SolidColorBrush(Colors.White) };
        clockPanel = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Top, Spacing = -6 };
        clockPanel.Children.Add(dateText);
        clockPanel.Children.Add(timeText);

        // ----- player: a record, then a card -----
        recordLabel = new Ellipse { Width = 62, Height = 62, Fill = new SolidColorBrush(Color.FromArgb(255, 200, 60, 90)) };
        record = new Grid { Width = 150, Height = 150, HorizontalAlignment = HorizontalAlignment.Center, RenderTransform = spin, RenderTransformOrigin = new Point(0.5, 0.5) };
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
        // A sliver of light across the grooves.
        record.Children.Add(new Ellipse
        {
            Fill = new LinearGradientBrush
            {
                StartPoint = new Point(0, 0),
                EndPoint = new Point(1, 1),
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

        cardCover = new Border { Width = 56, Height = 56, CornerRadius = new CornerRadius(10), Background = new SolidColorBrush(Color.FromArgb(40, 255, 255, 255)) };
        cardCover.Tapped += OnCoverTapped;
        cardTitle = new TextBlock { FontSize = 16, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis };
        cardArtist = new TextBlock { FontSize = 13, Foreground = new SolidColorBrush(Color.FromArgb(190, 255, 255, 255)), TextTrimming = TextTrimming.CharacterEllipsis };
        var bar = new Grid { Height = 4, Margin = new Thickness(0, 10, 0, 6) };
        bar.Children.Add(new Border { Background = new SolidColorBrush(Color.FromArgb(50, 255, 255, 255)), CornerRadius = new CornerRadius(2) });
        bar.Children.Add(new Border { Background = new SolidColorBrush(Colors.White), CornerRadius = new CornerRadius(2), RenderTransform = cardFill });
        cardPlay = new FontIcon { Glyph = "", FontFamily = Views.Theme.Icons, FontSize = 18 };
        var controls = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 26, HorizontalAlignment = HorizontalAlignment.Center };
        controls.Children.Add(Tap(new FontIcon { Glyph = "", FontFamily = Views.Theme.Icons, FontSize = 16 }, () => _ = island.Previous()));
        controls.Children.Add(Tap(cardPlay, () => _ = island.PlayPause()));
        controls.Children.Add(Tap(new FontIcon { Glyph = "", FontFamily = Views.Theme.Icons, FontSize = 16 }, () => _ = island.Next()));
        var info = new StackPanel { Margin = new Thickness(14, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        info.Children.Add(cardTitle);
        info.Children.Add(cardArtist);
        var top = new Grid();
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        Grid.SetColumn(info, 1);
        top.Children.Add(cardCover);
        top.Children.Add(info);
        var cardBody = new StackPanel();
        cardBody.Children.Add(top);
        cardBody.Children.Add(bar);
        cardBody.Children.Add(controls);
        card = new Border { Child = cardBody, Width = 400, Padding = new Thickness(16), CornerRadius = new CornerRadius(22), BorderThickness = new Thickness(1.2) };

        player = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Bottom, Spacing = -40, Margin = new Thickness(0, 0, 0, 70) };
        player.Children.Add(record);
        player.Children.Add(card);
        Canvas.SetZIndex(card, 1);

        // ----- lyrics view -----
        words = new LyricsCanvas { Visibility = Visibility.Collapsed };
        // The lyrics view uses your chosen style from the Lyrics tab, straight on the picture.
        words.Configure(settings.LyricStyle, LyricBackground.Black, settings.LyricColor, settings.LyricScatter, settings.LyricTilt, clear: true, pictures: settings.LyricPictures);

        root = new Grid { Background = new SolidColorBrush(Colors.Black), Opacity = 0, RequestedTheme = ElementTheme.Dark };
        root.Children.Add(picture);
        root.Children.Add(shade);
        root.Children.Add(clockPanel);
        root.Children.Add(player);
        root.Children.Add(words);
        root.Tapped += (_, _) => Press();
        root.SizeChanged += (_, _) => Restyle();

        // Something focusable, so Space and Esc arrive here.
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

        // Full screen on the main display, above everything.
        var area = DisplayArea.Primary.OuterBounds;
        AppWindow.MoveAndResize(new RectInt32(area.X, area.Y, area.Width, area.Height));
        AppWindow.SetPresenter(AppWindowPresenterKind.FullScreen);
        AppWindow.IsShownInSwitchers = false;

        frame.Tick += Frame;
        Activated += (_, _) => focusHost.Focus(FocusState.Programmatic);
        island.MediaUpdated += OnMedia;
        Closed += (_, _) =>
        {
            frame.Stop();
            island.MediaUpdated -= OnMedia;
        };

        Restyle();
        OnMedia();
        if (settings.LyricsOnLock) SetView(View.Lyrics); // "Open when locked": straight into the words
        lastFrame = clock.Elapsed.TotalSeconds;
        frame.Start();
    }

    // =====================================================================
    //  Input
    // =====================================================================

    private void OnKey(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == Windows.System.VirtualKey.Escape)
        {
            Dismiss();
            e.Handled = true;
        }
        else if (e.Key == Windows.System.VirtualKey.Space)
        {
            Press();
            e.Handled = true;
        }
    }

    /// <summary>Once: switch the view. Twice quickly: dismiss.</summary>
    private void Press()
    {
        var now = DateTime.Now;
        if (now - lastPress < DoublePress)
        {
            Dismiss();
            return;
        }
        lastPress = now;
        SetView(view == View.Lyrics ? View.Clock : View.Lyrics);
    }

    // The cover cycles: wallpaper, then lyrics, then back.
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
        player.Visibility = lyricsView || island.Playing == null ? Visibility.Collapsed : Visibility.Visible;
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

    private static FrameworkElement Tap(FrameworkElement content, Action action)
    {
        var b = new Border { Child = content, Width = 40, Height = 40, CornerRadius = new CornerRadius(20), Background = new SolidColorBrush(Colors.Transparent) };
        content.HorizontalAlignment = HorizontalAlignment.Center;
        content.VerticalAlignment = VerticalAlignment.Center;
        b.Tapped += (_, e) =>
        {
            e.Handled = true;
            action();
        };
        return b;
    }

    // =====================================================================
    //  Look
    // =====================================================================

    /// <summary>Applies clock style, sizes and the player's glass from the settings.</summary>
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

        // Glass figures: see-through, lit at the top.
        timeText.Foreground = settings.ClockGlass
            ? new LinearGradientBrush
            {
                StartPoint = new Point(0, 0),
                EndPoint = new Point(0, 1),
                GradientStops =
                {
                    new GradientStop { Color = Color.FromArgb(235, 255, 255, 255), Offset = 0 },
                    new GradientStop { Color = Color.FromArgb(70, 255, 255, 255), Offset = 0.55 },
                    new GradientStop { Color = Color.FromArgb(140, 255, 255, 255), Offset = 1 },
                },
            }
            : new SolidColorBrush(Colors.White);

        // ----- player -----
        double k = 0.7 + 0.6 * settings.PlayerSize;
        player.RenderTransform = new ScaleTransform { ScaleX = k, ScaleY = k };
        player.RenderTransformOrigin = new Point(0.5, 1);
        record.Visibility = settings.PlayerRecord ? Visibility.Visible : Visibility.Collapsed;
        player.Spacing = settings.PlayerRecord ? -40 : 0;

        double o = settings.PlayerOpacity;
        Color fill = settings.PlayerGlass switch
        {
            PlayerGlass.Frosted => Color.FromArgb(70, 255, 255, 255),
            PlayerGlass.Dark => Color.FromArgb(150, 0, 0, 0),
            _ => Color.FromArgb(34, 255, 255, 255),
        };
        card.Background = new SolidColorBrush(fill) { Opacity = o };
        var edge = MainWindow.LitEdge();
        edge.Opacity = settings.PlayerGlass == PlayerGlass.Dark ? 0.4 * o : o;
        card.BorderBrush = edge;
        // No card at all: words and buttons float on the picture with a soft shadow behind.
        card.Shadow = o < 0.05 ? new ThemeShadow() : null;

        words.Configure(settings.LyricStyle, LyricBackground.Black, settings.LyricColor, settings.LyricScatter, settings.LyricTilt, clear: true, pictures: settings.LyricPictures);

        pictureKey = "";
        _ = LoadBackground();
    }

    private async Task LoadBackground()
    {
        var np = island.Playing;
        var mode = view == View.CoverWallpaper ? LockBackground.Cover : settings.LockBackground;
        double blur = view == View.CoverWallpaper ? 0 : settings.LockBlur;
        if (mode == LockBackground.Cover && np?.Art == null) mode = LockBackground.Desktop; // no cover: fall back to the wallpaper

        string key = $"{mode}|{blur:0.00}|{np?.ArtKey}|{settings.LockPicture}";
        if (key == pictureKey) return;
        pictureKey = key;
        ImageSource? image = mode switch
        {
            LockBackground.Cover => await ImageBlur.FromBytesAsync(np?.Art, blur),
            LockBackground.Picture => await ImageBlur.FromFileAsync(settings.LockPicture, blur),
            _ => await ImageBlur.FromFileAsync(ImageBlur.WallpaperPath(), blur),
        };
        if (pictureKey != key) return; // something newer was asked for meanwhile
        picture.Source = image;
    }

    private void OnMedia()
    {
        var np = island.Playing;
        player.Visibility = np == null || view == View.Lyrics ? Visibility.Collapsed : Visibility.Visible;
        if (np == null) return;
        cardTitle.Text = np.Title;
        cardArtist.Text = np.Artist;
        cardPlay.Glyph = np.IsPlaying ? "" : "";
        var cover = island.Cover;
        cardCover.Background = cover != null ? new ImageBrush { ImageSource = cover, Stretch = Stretch.UniformToFill } : new SolidColorBrush(Color.FromArgb(40, 255, 255, 255));
        recordLabel.Fill = cover != null ? new ImageBrush { ImageSource = cover, Stretch = Stretch.UniformToFill } : new SolidColorBrush(Color.FromArgb(255, 200, 60, 90));
        _ = TintWords(np.Art);
        _ = LoadBackground();
    }

    // The lyrics view takes its colours from the cover.
    private string tintKey = "-";
    private async Task TintWords(byte[]? art)
    {
        // Once per song: recolouring rebuilt the lyric on every playback update.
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

        // Fade in on arrival; fade out, then close, when dismissed.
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
            if (np.IsPlaying) spin.Angle = (spin.Angle + dt * 33.3 / 60 * 360 * 0.25) % 360; // a slow, calm turn
            if (np.HasTimeline) cardFill.ScaleX = Math.Clamp(np.EstimatedPosition.TotalSeconds / np.Duration.TotalSeconds, 0, 1);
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
}
