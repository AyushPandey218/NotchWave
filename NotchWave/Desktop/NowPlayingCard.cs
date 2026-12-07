using Microsoft.UI;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.UI;
using NotchWave.Media;

namespace NotchWave.Desktop;

/// <summary>
/// What's playing, for the screens that don't show the lyrics: the album art, the song,
/// the artist and a progress bar with the times. Used on every other monitor, both on
/// the desktop and under NotchWave Lock. Sized from the screen it's on (a Viewbox), so
/// it looks the same on a laptop panel and a 4K monitor.
/// </summary>
public sealed class NowPlayingCard : Grid
{
    private const double BarWidth = 440;

    private readonly Viewbox box;
    private readonly Border art;
    private readonly TextBlock title, artist, elapsed, left;
    private readonly Border track, fill;
    private readonly ScaleTransform progress = new() { ScaleX = 0 };
    private string artKey = "-";
    private double share = 0.6;

    /// <summary>The size setting (0 … 1): the card takes 30 % … 90 % of the screen's height.</summary>
    public double Size
    {
        set
        {
            share = 0.3 + 0.6 * Math.Clamp(value, 0, 1);
            if (ActualHeight > 0) box.Height = Math.Max(160, ActualHeight * share);
        }
    }

    public NowPlayingCard()
    {
        art = new Border
        {
            Width = 340,
            Height = 340,
            CornerRadius = new CornerRadius(26),
            HorizontalAlignment = HorizontalAlignment.Center,
            Background = new SolidColorBrush(Color.FromArgb(40, 255, 255, 255)),
        };
        title = new TextBlock
        {
            FontSize = 34,
            FontWeight = FontWeights.SemiBold,
            TextAlignment = TextAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxWidth = 560,
            Margin = new Thickness(0, 34, 0, 0),
            HorizontalAlignment = HorizontalAlignment.Center,
        };
        artist = new TextBlock
        {
            FontSize = 20,
            TextAlignment = TextAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxWidth = 560,
            Margin = new Thickness(0, 6, 0, 0),
            HorizontalAlignment = HorizontalAlignment.Center,
        };
        track = new Border { CornerRadius = new CornerRadius(2.5) };
        fill = new Border { CornerRadius = new CornerRadius(2.5), RenderTransform = progress };
        var bar = new Grid { Width = BarWidth, Height = 5, Margin = new Thickness(0, 30, 0, 0) };
        bar.Children.Add(track);
        bar.Children.Add(fill);
        elapsed = new TextBlock { FontSize = 14 };
        left = new TextBlock { FontSize = 14, HorizontalAlignment = HorizontalAlignment.Right };
        var times = new Grid { Width = BarWidth, Margin = new Thickness(0, 8, 0, 0) };
        times.Children.Add(elapsed);
        times.Children.Add(left);

        var stack = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center };
        stack.Children.Add(art);
        stack.Children.Add(title);
        stack.Children.Add(artist);
        stack.Children.Add(bar);
        stack.Children.Add(times);

        box = new Viewbox
        {
            Child = stack,
            Stretch = Stretch.Uniform,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        Children.Add(box);
        SizeChanged += (_, e) => box.Height = Math.Max(160, e.NewSize.Height * share);
        SetInk(light: false);
    }

    /// <summary>White text on dark backgrounds; dark text on a White one.</summary>
    public void SetInk(bool light)
    {
        Color ink = light ? Color.FromArgb(255, 22, 20, 28) : Colors.White;
        title.Foreground = new SolidColorBrush(ink);
        artist.Foreground = new SolidColorBrush(Typo.WithAlpha(ink, 170));
        elapsed.Foreground = left.Foreground = new SolidColorBrush(Typo.WithAlpha(ink, 150));
        track.Background = new SolidColorBrush(Typo.WithAlpha(ink, 55));
        fill.Background = new SolidColorBrush(ink);
    }

    /// <summary>The song (and its art, in black and white when <paramref name="gray"/>).</summary>
    public async void SetSong(NowPlaying? np, bool gray = false)
    {
        try { await SetSongAsync(np, gray); }
        catch (Exception ex) { CrashLog.Write("album card: new song", ex); }
    }

    private async Task SetSongAsync(NowPlaying? np, bool gray)
    {
        Visibility = np == null ? Visibility.Collapsed : Visibility.Visible;
        if (np == null) return;
        title.Text = np.Title;
        artist.Text = np.Artist;
        string key = $"{np.ArtKey}|{gray}";
        if (key == artKey) return;
        artKey = key;
        var image = await ImageBlur.FromBytesAsync(np.Art, 0, gray);
        if (artKey != key) return;
        art.Background = image != null
            ? new ImageBrush { ImageSource = image, Stretch = Stretch.UniformToFill }
            : new SolidColorBrush(Color.FromArgb(40, 255, 255, 255));
    }

    /// <summary>Moves the progress bar; call every frame (cheap when nothing changed).</summary>
    public void Tick(NowPlaying? np)
    {
        if (np == null || !np.HasTimeline)
        {
            if (elapsed.Text.Length > 0) elapsed.Text = left.Text = "";
            progress.ScaleX = 0;
            return;
        }
        var pos = np.EstimatedPosition;
        progress.ScaleX = Math.Clamp(pos.TotalSeconds / np.Duration.TotalSeconds, 0, 1);
        string a = Time(pos), b = "-" + Time(np.Duration - pos);
        if (elapsed.Text != a) elapsed.Text = a;
        if (left.Text != b) left.Text = b;
    }

    internal static string Time(TimeSpan t)
    {
        if (t < TimeSpan.Zero) t = TimeSpan.Zero;
        return t.TotalHours >= 1 ? $"{(int)t.TotalHours}:{t.Minutes:00}:{t.Seconds:00}" : $"{(int)t.TotalMinutes}:{t.Seconds:00}";
    }
}
