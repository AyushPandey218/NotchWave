using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Windows.Foundation;
using Windows.UI;
using NotchWave.Desktop;
using NotchWave.Main;
using NotchWave.Media;
using NotchWave.Settings;

namespace NotchWave.Lock;

/// <summary>
/// NotchWave Lock's background (Settings → Lock → Background), shared by the main lock
/// screen and the cover on every other monitor so they always match:
///   • Aura, Cover, Black, White: drawn by a full-screen lyrics canvas (the same
///     backgrounds as the Lyrics tab); the main screen also puts its lyrics on it.
///   • Desktop, Picture: an image (blurred, black and white if set) under a soft shade.
/// Aura and Cover need a song's cover; with nothing playing they show the desktop.
/// </summary>
internal sealed class LockBackdrop
{
    private readonly AppSettings settings;
    private readonly IslandWindow island;
    private readonly Grid root;
    private readonly Image picture = new() { Stretch = Stretch.UniformToFill };
    private readonly Rectangle shade;
    private string pictureKey = "", feedKey = "-", tintKey = "-";

    /// <summary>The full-screen canvas: the background, and the main screen's lyrics.</summary>
    public LyricsCanvas Canvas { get; } = new();

    /// <summary>The background in use since the last <see cref="ApplyLook"/>.</summary>
    public LockBackground? Applied { get; private set; }

    /// <summary>A White background: whatever sits on it needs dark ink.</summary>
    public bool Light => Applied == LockBackground.White;

    /// <summary>Adds its three layers to the bottom of <paramref name="root"/>.</summary>
    public LockBackdrop(AppSettings settings, IslandWindow island, Grid root)
    {
        this.settings = settings;
        this.island = island;
        this.root = root;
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
        root.Children.Insert(0, picture);   // Desktop / Picture
        root.Children.Insert(1, shade);
        root.Children.Insert(2, Canvas);    // Aura / Cover / Black / White (and lyrics)
    }

    /// <summary>The chosen background, or the desktop when Aura/Cover have no cover to show.</summary>
    public LockBackground Mode()
    {
        var m = settings.LockBackdrop;
        if (m is LockBackground.Aura or LockBackground.Cover && island.Playing?.Art == null) m = LockBackground.Desktop;
        return m;
    }

    /// <summary>Sets the canvas, the layers and the window colour for the current background.</summary>
    public void ApplyLook()
    {
        var m = Mode();
        Applied = m;
        bool photo = m is LockBackground.Desktop or LockBackground.Picture;
        bool light = m == LockBackground.White;
        // Black and white: every lyric colour becomes white (dark on White).
        string color = settings.LockBlackWhite ? (light ? "#1A1A1A" : "#FFFFFF") : settings.LyricColor;
        Canvas.Configure(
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
        pictureKey = "";
        feedKey = tintKey = "-";
    }

    /// <summary>
    /// After a song or setting change: re-applies the look when the background in use
    /// changed (music started or stopped), and loads the pictures it needs.
    /// Returns true when the look changed (ink may need to follow).
    /// </summary>
    public bool Refresh()
    {
        bool changed = Mode() != Applied;
        if (changed) ApplyLook();
        _ = LoadPicture();
        if (island.Playing is { } np)
        {
            _ = Feed(np);
            _ = Tint(np);
        }
        return changed;
    }

    /// <summary>Background motion; call every frame.</summary>
    public void Tick(double now) => Canvas.Tick(now);

    private async Task LoadPicture()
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

    /// <summary>Cover and Aura: the album (in black and white when the lock screen is).</summary>
    private async Task Feed(NowPlaying np)
    {
        var mode = Mode();
        if (mode is not (LockBackground.Cover or LockBackground.Aura)) return;
        string key = $"{np.ArtKey}|{settings.LockBlackWhite}|{settings.LockBlur:0.00}|{settings.LyricCoverBlur:0.00}|{mode}";
        if (key == feedKey) return;
        feedKey = key;
        byte[]? art = settings.LockBlackWhite ? await ImageBlur.GrayBytesAsync(np.Art) : np.Art;
        // Cover: the album and its water, blurred as on the Lyrics tab.
        byte[]? coverArt = await ImageBlur.BytesAsync(art, LyricsCanvas.CoverBlur(settings.LyricCoverBlur));
        var sharp = await ImageBlur.FromBytesAsync(coverArt, 0);
        var soft = await ImageBlur.FromBytesAsync(art, Math.Max(0.35, settings.LockBlur));
        if (feedKey != key) return;
        Canvas.SetSoftBackdrop(sharp);
        Canvas.SetCoverArt(coverArt);
        Canvas.SetAuraBackdrop(soft);
    }

    /// <summary>The album's colours, for the glows and the lyrics.</summary>
    private async Task Tint(NowPlaying np)
    {
        string key = $"{np.ArtKey}|{settings.LockBlackWhite}";
        if (key == tintKey) return;
        tintKey = key;
        byte[]? art = settings.LockBlackWhite ? await ImageBlur.GrayBytesAsync(np.Art) : np.Art;
        Canvas.SetArt(await ArtPalette.FromAsync(art));
    }
}
