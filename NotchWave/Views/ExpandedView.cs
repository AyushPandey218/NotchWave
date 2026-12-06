using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using NotchWave.Media;
using NotchWave.Weather;

namespace NotchWave.Views;

/// <summary>
/// The open card: a big clock when nothing plays, otherwise
/// the album art, song, artist, progress and playback buttons.
/// </summary>
internal sealed class ExpandedView : Grid
{
    // --- clock card ---
    private readonly Grid clockCard;
    private readonly TextBlock bigTime;
    private readonly TextBlock dateLine;
    private readonly StackPanel weatherPanel;
    private readonly TextBlock weatherBig;
    private readonly TextBlock weatherCondition;
    private readonly TextBlock weatherPlace;

    // --- media card ---
    private readonly Grid mediaCard;
    private readonly Border art;
    private readonly TextBlock artGlyph;
    private readonly TextBlock title;
    private readonly TextBlock artist;
    private readonly TextBlock elapsed;
    private readonly TextBlock remaining;
    private readonly Grid progressRow;
    private readonly ScaleTransform fill;
    private readonly TextBlock playGlyph;
    private readonly TextBlock prevGlyph;
    private readonly TextBlock nextGlyph;

    private readonly StackPanel lyricsPanel;
    private readonly TextBlock lyricBefore;
    private readonly TextBlock lyricNow;
    private readonly TextBlock lyricAfter;
    private readonly TranslateTransform lyricsSlide;

    private NowPlaying? current;

    public ExpandedView(double width, double height, Action previous, Action playPause, Action next)
    {
        Width = width;
        Height = height;
        Padding = new Thickness(22, 14, 22, 16);
        HorizontalAlignment = HorizontalAlignment.Center;
        VerticalAlignment = VerticalAlignment.Top;

        // ----- clock -----
        bigTime = new TextBlock { Foreground = Theme.White, FontSize = 34, FontWeight = FontWeights.SemiBold };
        dateLine = new TextBlock { Foreground = Theme.Dim, FontSize = 13 };
        var idle = new TextBlock
        {
            Text = "♪  Nothing playing",
            Foreground = Theme.Faint,
            FontSize = 12,
            Margin = new Thickness(0, 8, 0, 0),
        };
        var clockText = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        clockText.Children.Add(bigTime);
        clockText.Children.Add(dateLine);
        clockText.Children.Add(idle);

        weatherBig = new TextBlock { Foreground = Theme.White, FontSize = 28, FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Right };
        weatherCondition = new TextBlock { Foreground = Theme.Dim, FontSize = 13, HorizontalAlignment = HorizontalAlignment.Right };
        weatherPlace = new TextBlock { Foreground = Theme.Faint, FontSize = 11, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 2, 0, 0) };
        weatherPanel = new StackPanel { VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Right, Visibility = Visibility.Collapsed };
        weatherPanel.Children.Add(weatherBig);
        weatherPanel.Children.Add(weatherCondition);
        weatherPanel.Children.Add(weatherPlace);

        clockCard = new Grid { VerticalAlignment = VerticalAlignment.Top, Height = height - Padding.Top - Padding.Bottom };
        clockCard.Children.Add(clockText);
        clockCard.Children.Add(weatherPanel);

        // ----- media -----
        artGlyph = new TextBlock
        {
            Text = Theme.GlyphMusic,
            FontFamily = Theme.Icons,
            FontSize = 30,
            Foreground = Theme.Faint,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        art = new Border
        {
            Width = 92,
            Height = 92,
            CornerRadius = new CornerRadius(14),
            Background = Theme.ArtPlaceholder,
            VerticalAlignment = VerticalAlignment.Center,
            Child = artGlyph,
        };

        title = new TextBlock
        {
            Foreground = Theme.White,
            FontSize = 16,
            FontWeight = FontWeights.SemiBold,
            TextTrimming = TextTrimming.CharacterEllipsis,
            TextWrapping = TextWrapping.NoWrap,
        };
        artist = new TextBlock
        {
            Foreground = Theme.Dim,
            FontSize = 13,
            TextTrimming = TextTrimming.CharacterEllipsis,
            TextWrapping = TextWrapping.NoWrap,
            Margin = new Thickness(0, 1, 0, 0),
        };

        // progress: elapsed | bar | remaining
        elapsed = new TextBlock { Foreground = Theme.Faint, FontSize = 11, VerticalAlignment = VerticalAlignment.Center, MinWidth = 32 };
        remaining = new TextBlock { Foreground = Theme.Faint, FontSize = 11, VerticalAlignment = VerticalAlignment.Center, MinWidth = 32, TextAlignment = TextAlignment.Right };
        fill = new ScaleTransform { ScaleX = 0 };
        var track = new Grid { Height = 4, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 6, 0) };
        track.Children.Add(new Border { Background = Theme.Track, CornerRadius = new CornerRadius(2) });
        track.Children.Add(new Border
        {
            Background = Theme.Accent,
            CornerRadius = new CornerRadius(2),
            RenderTransform = fill,
            RenderTransformOrigin = new Windows.Foundation.Point(0, 0.5),
        });
        progressRow = new Grid { Margin = new Thickness(0, 10, 0, 0) };
        progressRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        progressRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        progressRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        SetColumn(elapsed, 0);
        SetColumn(track, 1);
        SetColumn(remaining, 2);
        progressRow.Children.Add(elapsed);
        progressRow.Children.Add(track);
        progressRow.Children.Add(remaining);

        // buttons
        playGlyph = Glyph(Theme.GlyphPlay, 18);
        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Center,
            Spacing = 14,
            Margin = new Thickness(0, 4, 0, 0),
        };
        prevGlyph = Glyph(Theme.GlyphPrevious, 14);
        nextGlyph = Glyph(Theme.GlyphNext, 14);
        buttons.Children.Add(IconButton(prevGlyph, previous));
        buttons.Children.Add(IconButton(playGlyph, () =>
        {
            // Flip the icon straight away; the real state follows a moment later.
            if (current != null) ShowPlaying(!current.IsPlaying);
            playPause();
        }, size: 36));
        buttons.Children.Add(IconButton(nextGlyph, next));

        var info = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(16, 0, 0, 0) };
        info.Children.Add(title);
        info.Children.Add(artist);
        info.Children.Add(progressRow);
        info.Children.Add(buttons);

        mediaCard = new Grid { Visibility = Visibility.Collapsed };
        mediaCard.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        mediaCard.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        SetColumn(art, 0);
        SetColumn(info, 1);
        mediaCard.Children.Add(art);
        mediaCard.Children.Add(info);

        // ----- lyrics: the line before, the current line, the line after -----
        lyricBefore = LyricText(13, Theme.Faint, FontWeights.Normal);
        lyricNow = LyricText(16, Theme.White, FontWeights.SemiBold);
        lyricAfter = LyricText(13, Theme.Faint, FontWeights.Normal);
        lyricsSlide = new TranslateTransform();
        lyricsPanel = new StackPanel
        {
            VerticalAlignment = VerticalAlignment.Bottom,
            Spacing = 4,
            Margin = new Thickness(4, 0, 4, 2),
            RenderTransform = lyricsSlide,
            Visibility = Visibility.Collapsed,
        };
        lyricsPanel.Children.Add(lyricBefore);
        lyricsPanel.Children.Add(lyricNow);
        lyricsPanel.Children.Add(lyricAfter);

        // The media card keeps its height at the top; lyrics sit underneath.
        mediaCard.VerticalAlignment = VerticalAlignment.Top;
        mediaCard.Height = height - Padding.Top - Padding.Bottom;

        Children.Add(clockCard);
        Children.Add(mediaCard);
        Children.Add(lyricsPanel);
    }

    private static TextBlock LyricText(double size, Brush color, Windows.UI.Text.FontWeight weight) => new()
    {
        FontSize = size,
        Foreground = color,
        FontWeight = weight,
        TextTrimming = TextTrimming.CharacterEllipsis,
        TextWrapping = TextWrapping.NoWrap,
        TextAlignment = TextAlignment.Center,
        HorizontalAlignment = HorizontalAlignment.Stretch,
    };

    /// <summary>Shows three lyric lines, or hides the panel when <paramref name="now"/> is null.</summary>
    public void SetLyrics(string? before, string? now, string? after)
    {
        if (now == null)
        {
            lyricsPanel.Visibility = Visibility.Collapsed;
            return;
        }
        string shown = now.Length == 0 ? "♪" : now;
        bool changed = lyricNow.Text != shown || lyricsPanel.Visibility != Visibility.Visible;
        lyricsPanel.Visibility = Visibility.Visible;
        lyricBefore.Text = before ?? "";
        lyricNow.Text = shown;
        lyricAfter.Text = after ?? "";
        if (changed)
        {
            // Start a little low and slide up, so lines appear to scroll.
            lyricsSlide.Y = 10;
            lyricNow.Opacity = 0.3;
        }
    }

    /// <summary>Called every frame to finish the scroll-in of a new line.</summary>
    /// <summary>The new line glides up and fades in, timed in seconds, not frames.</summary>
    public void FadeTick(double dt)
    {
        if (lyricsSlide.Y > 0) lyricsSlide.Y = Math.Max(0, lyricsSlide.Y - dt * 48);
        if (lyricNow.Opacity < 1) lyricNow.Opacity = Math.Min(1, lyricNow.Opacity + dt / 0.28);
    }

    /// <summary>Shows the weather beside the clock; null hides it.</summary>
    public void SetWeather(WeatherNow? now)
    {
        weatherPanel.Visibility = now == null ? Visibility.Collapsed : Visibility.Visible;
        if (now == null) return;
        weatherBig.Text = $"{now.Emoji} {now.Short}";
        weatherCondition.Text = now.Condition;
        weatherPlace.Text = now.Place;
    }

    public void SetTime(DateTime now, string time)
    {
        bigTime.Text = time;
        dateLine.Text = now.ToString("dddd, d MMMM");
    }

    public void SetMedia(NowPlaying? np, ImageSource? cover)
    {
        current = np;
        clockCard.Visibility = np == null ? Visibility.Visible : Visibility.Collapsed;
        mediaCard.Visibility = np == null ? Visibility.Collapsed : Visibility.Visible;
        if (np == null) return;

        title.Text = np.Title;
        artist.Text = np.Artist;
        artist.Visibility = string.IsNullOrWhiteSpace(np.Artist) ? Visibility.Collapsed : Visibility.Visible;
        art.Background = cover != null ? new ImageBrush { ImageSource = cover, Stretch = Stretch.UniformToFill } : Theme.ArtPlaceholder;
        artGlyph.Visibility = cover == null ? Visibility.Visible : Visibility.Collapsed;
        progressRow.Visibility = np.HasTimeline ? Visibility.Visible : Visibility.Collapsed;
        ShowPlaying(np.IsPlaying);
        UpdateProgress();

        // A browser video gets "back 15 s / on 15 s" instead of previous/next.
        foreach (var (g, glyph, text) in new[] { (prevGlyph, Theme.GlyphPrevious, "−15"), (nextGlyph, Theme.GlyphNext, "+15") })
        {
            g.Text = np.IsBrowser ? text : glyph;
            g.FontFamily = np.IsBrowser ? new FontFamily("Segoe UI Variable Text, Segoe UI") : Theme.Icons;
            g.FontSize = np.IsBrowser ? 12 : 14;
            g.FontWeight = np.IsBrowser ? FontWeights.SemiBold : FontWeights.Normal;
        }
    }

    /// <summary>Moves the progress bar; called a few times a second while open.</summary>
    public void UpdateProgress()
    {
        var np = current;
        if (np == null || !np.HasTimeline) return;
        var pos = np.EstimatedPosition;
        fill.ScaleX = Math.Clamp(pos.TotalSeconds / np.Duration.TotalSeconds, 0, 1);
        elapsed.Text = Format(pos);
        remaining.Text = "-" + Format(np.Duration - pos);
    }

    private void ShowPlaying(bool playing) => playGlyph.Text = playing ? Theme.GlyphPause : Theme.GlyphPlay;

    private static string Format(TimeSpan t) =>
        t.TotalHours >= 1 ? $"{(int)t.TotalHours}:{t.Minutes:00}:{t.Seconds:00}" : $"{(int)t.TotalMinutes}:{t.Seconds:00}";

    private static TextBlock Glyph(string glyph, double size) => new()
    {
        Text = glyph,
        FontFamily = Theme.Icons,
        FontSize = size,
        Foreground = Theme.White,
        HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Center,
    };

    // A round, hover-highlighted button built from plain parts
    // (the built-in Button needs XAML theme resources we don't load).
    private static Border IconButton(TextBlock glyph, Action onTap, double size = 30)
    {
        var b = new Border
        {
            Width = size,
            Height = size,
            CornerRadius = new CornerRadius(size / 2),
            Background = Theme.Clear,
            Child = glyph,
        };
        b.PointerEntered += (_, _) => b.Background = Theme.Hover;
        b.PointerExited += (_, _) => b.Background = Theme.Clear;
        b.Tapped += (_, e) =>
        {
            e.Handled = true;
            onTap();
        };
        return b;
    }
}
