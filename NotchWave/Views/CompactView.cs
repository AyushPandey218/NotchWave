using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using NotchWave.Media;
using NotchWave.Moments;
using NotchWave.Weather;

namespace NotchWave.Views;

/// <summary>
/// What the small notch shows: a dot and the time when idle,
/// or the album art and a moving wave while music is on.
/// </summary>
internal sealed class CompactView : Grid
{
    private readonly Ellipse dot;
    private readonly Border art;
    private readonly TextBlock time;
    private readonly WaveBars wave;
    private readonly TextBlock lyric;
    private readonly TextBlock weather;
    private bool music;
    private readonly Grid momentView;
    private readonly FontIcon momentIcon;
    private readonly ScaleTransform momentFill;
    private readonly TextBlock momentText;
    private readonly Grid normalView;
    private readonly StackPanel tool;          // timer / stopwatch, in place of the time
    private readonly FontIcon toolIcon;
    private readonly TextBlock toolText;
    private readonly Grid noteView;            // a short note: "Time's up", "Class in 10 min"
    private readonly FontIcon noteIcon;
    private readonly TextBlock noteText;
    private bool hasCover;
    private readonly Ellipse cameraDot, micDot;
    private readonly StackPanel privacyDots;
    private readonly Grid gameRow;             // game mode: GPU · CPU · RAM · time
    private readonly TextBlock gameGpu, gameCpu, gameRam, gameTime;

    public WaveBars Wave => wave;

    /// <summary>The little friend in the middle (when no lyric line is there).</summary>
    public NotchPet Pet { get; } = new();

    public CompactView(double width, double height)
    {
        Width = width;
        Height = height;
        Padding = new Thickness(12, 0, 14, 0);
        HorizontalAlignment = HorizontalAlignment.Center;
        VerticalAlignment = VerticalAlignment.Top;
        ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        dot = new Ellipse { Width = 8, Height = 8, Fill = Theme.Accent, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4, 0, 0, 0) };
        art = new Border
        {
            Width = 24,
            Height = 24,
            CornerRadius = new CornerRadius(6),
            Background = Theme.ArtPlaceholder,
            VerticalAlignment = VerticalAlignment.Center,
            Visibility = Visibility.Collapsed,
        };
        weather = new TextBlock
        {
            Foreground = Theme.White,
            FontSize = 12.5,
            FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
            Visibility = Visibility.Collapsed,
        };
        var left = new Grid();
        left.Children.Add(dot);
        left.Children.Add(art);
        left.Children.Add(weather);

        time = new TextBlock { Foreground = Theme.White, FontSize = 13, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };
        wave = new WaveBars { Visibility = Visibility.Collapsed };
        toolIcon = new FontIcon { FontFamily = Theme.Icons, FontSize = 12, Foreground = Theme.Accent, VerticalAlignment = VerticalAlignment.Center };
        toolText = new TextBlock { Foreground = Theme.White, FontSize = 13, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };
        tool = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 5, Visibility = Visibility.Collapsed, VerticalAlignment = VerticalAlignment.Center };
        tool.Children.Add(toolIcon);
        tool.Children.Add(toolText);
        var right = new Grid();
        right.Children.Add(time);
        right.Children.Add(wave);
        right.Children.Add(tool);

        lyric = new TextBlock
        {
            Foreground = Theme.White,
            FontSize = 12.5,
            FontWeight = FontWeights.SemiBold,
            TextTrimming = TextTrimming.CharacterEllipsis,
            TextWrapping = TextWrapping.NoWrap,
            TextAlignment = TextAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(10, 0, 10, 0),
            Visibility = Visibility.Collapsed,
        };

        // The usual three slots live in their own grid, so a moment can replace them.
        normalView = new Grid();
        foreach (var c in ColumnDefinitions.ToList())
        {
            ColumnDefinitions.Remove(c);
            normalView.ColumnDefinitions.Add(c);
        }
        SetColumn(left, 0);
        SetColumn(lyric, 1);
        SetColumn(right, 2);
        normalView.Children.Add(left);
        normalView.Children.Add(lyric);
        SetColumn(Pet, 1);
        normalView.Children.Add(Pet);
        normalView.Children.Add(right);

        // Game mode: a slim strip of numbers over the usual three slots.
        TextBlock Stat(StackPanel into, string label)
        {
            into.Children.Add(new TextBlock { Text = label, FontSize = 10, FontWeight = FontWeights.Bold, Foreground = Theme.Faint, VerticalAlignment = VerticalAlignment.Center });
            var value = new TextBlock { FontSize = 12.5, FontWeight = FontWeights.SemiBold, Foreground = Theme.White, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4, 0, 10, 0) };
            into.Children.Add(value);
            return value;
        }
        var gameStats = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        gameStats.Children.Add(new FontIcon { Glyph = "\uE7FC", FontFamily = Theme.Icons, FontSize = 13, Foreground = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 200, 255, 62)), Margin = new Thickness(2, 0, 10, 0), VerticalAlignment = VerticalAlignment.Center });
        gameGpu = Stat(gameStats, "GPU");
        gameCpu = Stat(gameStats, "CPU");
        gameRam = Stat(gameStats, "RAM");
        gameTime = new TextBlock { FontSize = 13, FontWeight = FontWeights.SemiBold, Foreground = Theme.White, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
        gameRow = new Grid { Background = Theme.Background, Visibility = Visibility.Collapsed };
        gameRow.Children.Add(gameStats);
        gameRow.Children.Add(gameTime);
        SetColumnSpan(gameRow, 3);
        normalView.Children.Add(gameRow);
        Children.Add(normalView);

        // Moment: icon | level bar | percent (volume, brightness, charging).
        momentIcon = new FontIcon { FontFamily = Theme.Icons, FontSize = 15, Foreground = Theme.White, VerticalAlignment = VerticalAlignment.Center };
        momentFill = new ScaleTransform { ScaleX = 0 };
        var bar = new Grid { Height = 6, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 12, 0) };
        bar.Children.Add(new Border { Background = Theme.Track, CornerRadius = new CornerRadius(3) });
        bar.Children.Add(new Border { Background = Theme.White, CornerRadius = new CornerRadius(3), RenderTransform = momentFill });
        momentText = new TextBlock { Foreground = Theme.White, FontSize = 12, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center, MinWidth = 30, TextAlignment = TextAlignment.Right };
        momentView = new Grid { Visibility = Visibility.Collapsed, Padding = new Thickness(4, 0, 0, 0) };
        momentView.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        momentView.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        momentView.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        SetColumn(bar, 1);
        SetColumn(momentText, 2);
        momentView.Children.Add(momentIcon);
        momentView.Children.Add(bar);
        momentView.Children.Add(momentText);
        Children.Add(momentView);

        // Note: an icon and a line of text, centred.
        noteIcon = new FontIcon { FontFamily = Theme.Icons, FontSize = 14, Foreground = Theme.Accent, VerticalAlignment = VerticalAlignment.Center };
        noteText = new TextBlock { Foreground = Theme.White, FontSize = 12.5, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
        var noteRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        noteRow.Children.Add(noteIcon);
        noteRow.Children.Add(noteText);
        noteView = new Grid { Visibility = Visibility.Collapsed };
        noteView.Children.Add(noteRow);
        Children.Add(noteView);

        // Camera (green) and microphone (orange) in use: side by side in their own slot
        // after the time / wave, so they never sit on top of anything.
        cameraDot = PrivacyDot(Windows.UI.Color.FromArgb(255, 52, 199, 89));
        micDot = PrivacyDot(Windows.UI.Color.FromArgb(255, 255, 159, 10));
        privacyDots = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0), Visibility = Visibility.Collapsed };
        privacyDots.Children.Add(cameraDot);
        privacyDots.Children.Add(micDot);
        normalView.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        SetColumn(privacyDots, 3);
        normalView.Children.Add(privacyDots);
    }

    /// <summary>Shows a timer or stopwatch in place of the time (and the wave); null hides it.</summary>
    public void SetTool(string? text, bool stopwatch, bool running)
    {
        bool on = text != null;
        tool.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
        time.Opacity = wave.Opacity = on ? 0 : 1;
        if (!on) return;
        toolText.Text = text!;
        toolIcon.Glyph = stopwatch ? "\uE916" : "\uE823";
        tool.Opacity = running ? 1 : 0.55; // paused: dimmed
    }

    /// <summary>A short note in place of everything else; null goes back.</summary>
    public void SetPrivacy(bool camera, bool microphone)
    {
        cameraDot.Visibility = camera ? Visibility.Visible : Visibility.Collapsed;
        micDot.Visibility = microphone ? Visibility.Visible : Visibility.Collapsed;
        privacyDots.Visibility = camera || microphone ? Visibility.Visible : Visibility.Collapsed;
    }

    private static Ellipse PrivacyDot(Windows.UI.Color color) => new()
    {
        Width = 7,
        Height = 7,
        Fill = new SolidColorBrush(color),
        Visibility = Visibility.Collapsed,
    };

    public void SetNote(string? glyph, string? text)
    {
        bool on = text != null;
        noteView.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
        normalView.Visibility = on || momentView.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible;
        if (!on)
        {
            if (momentView.Visibility != Visibility.Visible) normalView.Visibility = Visibility.Visible;
            return;
        }
        noteIcon.Glyph = glyph ?? "\uE7E7";
        noteText.Text = text!;
        momentView.Visibility = Visibility.Collapsed;
    }

    public void SetTime(string text) => time.Text = text;

    /// <summary>Game mode's numbers over the usual slots; null takes them away.</summary>
    public void SetGame(GameHud? hud)
    {
        gameRow.Visibility = hud == null ? Visibility.Collapsed : Visibility.Visible;
        if (hud == null) return;
        gameGpu.Text = hud.Gpu;
        gameCpu.Text = hud.Cpu;
        gameRam.Text = hud.Ram;
        gameTime.Text = hud.Time;
    }

    /// <summary>Shows a volume, brightness or charging level in place of everything else; null goes back.</summary>
    public void SetMoment(Moment? m)
    {
        normalView.Visibility = m == null ? Visibility.Visible : Visibility.Collapsed;
        momentView.Visibility = m == null ? Visibility.Collapsed : Visibility.Visible;
        if (m == null) return;
        momentIcon.Glyph = m.Kind switch
        {
            MomentKind.Muted => "\uE74F",
            MomentKind.Brightness => "\uE706",
            MomentKind.Charging => "\uE83E",
            _ => m.Level < 0.34 ? "\uE993" : m.Level < 0.67 ? "\uE994" : "\uE995",
        };
        momentFill.ScaleX = m.Kind == MomentKind.Muted ? 0 : Math.Clamp(m.Level, 0, 1);
        momentText.Text = m.Kind == MomentKind.Muted ? "Off" : $"{Math.Round(m.Level * 100)}%";
    }

    /// <summary>Shows the weather on the left while no music plays; null hides it.</summary>
    public void SetWeather(WeatherNow? now)
    {
        weather.Text = now == null ? "" : $"{now.Emoji} {now.Short}";
        UpdateLeft();
    }

    // Left slot: album art with music, else the weather, else a plain dot.
    private void UpdateLeft()
    {
        bool showArt = music && hasCover;
        bool showWeather = !music && weather.Text.Length > 0;
        art.Visibility = showArt ? Visibility.Visible : Visibility.Collapsed;
        weather.Visibility = showWeather ? Visibility.Visible : Visibility.Collapsed;
        dot.Visibility = !showArt && !showWeather ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>Shows a lyric line in the middle, or hides it when <paramref name="text"/> is null.</summary>
    public void SetLyric(string? text)
    {
        if (text == null)
        {
            lyric.Visibility = Visibility.Collapsed;
            Pet.Opacity = 1; // the middle is free again
            return;
        }
        Pet.Opacity = 0; // a lyric line takes the middle
        string shown = text.Length == 0 ? "♪" : text;
        if (lyric.Visibility == Visibility.Visible && lyric.Text == shown) return;
        lyric.Text = shown;
        lyric.Visibility = Visibility.Visible;
        lyric.Opacity = 0; // fades in over the next frames
    }

    /// <summary>Called every frame to fade a new line in.</summary>
    /// <summary>Fades a new lyric in over about a quarter of a second, at any frame rate.</summary>
    public void FadeTick(double dt)
    {
        if (lyric.Opacity < 1) lyric.Opacity = Math.Min(1, lyric.Opacity + dt / 0.28);
    }

    public void SetMedia(NowPlaying? np, ImageSource? cover)
    {
        music = np != null;
        hasCover = cover != null;
        UpdateLeft();
        art.Background = cover != null ? new ImageBrush { ImageSource = cover, Stretch = Stretch.UniformToFill } : Theme.ArtPlaceholder;

        time.Visibility = music ? Visibility.Collapsed : Visibility.Visible;
        wave.Visibility = music ? Visibility.Visible : Visibility.Collapsed;
        wave.Playing = np?.IsPlaying == true;
    }
}

/// <summary>What game mode shows: GPU, CPU and memory use, and the time.</summary>
internal sealed record GameHud(string Gpu, string Cpu, string Ram, string Time);
