using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Windows.Foundation;
using Windows.UI;
using NotchWave.Media;
using NotchWave.Settings;

namespace NotchWave.Desktop;

/// <summary>
/// The lyrics picture: background (black, white, blurred cover or moving aura)
/// plus the current line in the chosen style. Used full-screen on the desktop
/// and, shrunk down, as the live preview in the main window.
/// </summary>
internal sealed class LyricsCanvas : Grid
{
    private const double LeaveSeconds = 0.28;

    private readonly Image cover;
    private readonly CompositeTransform coverMove = new();
    private readonly Rectangle shade;
    private readonly Rectangle vignette;
    private readonly Canvas aura;   // a Canvas: it never clips the glows (a Grid cut them into rectangles)
    private readonly (Ellipse Blob, CompositeTransform Move, GradientStop Stop, GradientStop Edge)[] blobs;
    private readonly Grid stage;
    private readonly ScaleTransform stageScale = new();
    private double bottomRoom;

    /// <summary>The Cover-blur setting (0 … 1) as an image blur: soft at most, never a plain wash.</summary>
    public static double CoverBlur(double setting) => 0.6 * Math.Clamp(setting, 0, 1);

    /// <summary>The lyrics-size setting (0 … 1) as a scale: 0.55× … 1.45×, 1× in the middle.</summary>
    public static double SizeScale(double setting) => 0.55 + 0.9 * Math.Clamp(setting, 0, 1);

    /// <summary>How big the words are drawn (1 = normal). The background isn't scaled.</summary>
    public double TextScale
    {
        get => stageScale.ScaleX;
        set
        {
            if (value == stageScale.ScaleX) return;
            stageScale.ScaleX = stageScale.ScaleY = value;
            Rebuild(); // lines are laid out for the room they'll really have (StageSize)
        }
    }

    /// <summary>A share of the height kept free at the bottom (the lock screen's vinyl sits there).</summary>
    public double BottomRoom
    {
        get => bottomRoom;
        set
        {
            if (value == bottomRoom) return;
            bottomRoom = value;
            PlaceStage();
            Rebuild();
        }
    }

    private void PlaceStage()
    {
        double m = ActualWidth * 0.035;
        stage.Margin = new Thickness(m, m, m, m + ActualHeight * bottomRoom);
    }

    // The cinematic Cover look (lyrics on the desktop): the cover only softly blurred,
    // graded dark, a glow of the album's colour from the side, and faint light arcs
    // drifting across like reflections in glass. Album scenes keep the plain wash.
    private readonly Rectangle grade;
    private readonly Rectangle sideGlow;
    private readonly GradientStop sideGlowStop = new() { Offset = 0 };
    private readonly Canvas glints;
    private readonly RotateTransform glintTurn = new();
    private ImageSource? heavyBackdrop, softBackdrop, auraBackdrop;

    // Aura: the lock screen's look — the album blurred (by the lock screen's Blur amount),
    // still, darker at the top and bottom — with a faint glow of its colours over it.
    private readonly Microsoft.UI.Xaml.Shapes.Rectangle lockShade = new()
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
    private bool albumWash;
    private readonly WaterLayer water = new();
    private readonly SilkLayer silk = new(); // Cover's silk folds (the water above is the fallback)
    private readonly AuraLayer auraLayer = new(); // Aura: the album's colours as a flowing glow

    private LyricStyle style = LyricStyle.Lines;
    private LyricBackground background = LyricBackground.Cover;
    private string colorChoice = "album";
    private double scatter = 0.35, tilt = 0.2;
    private IReadOnlyList<Color> albumColors = ArtPalette.Fallback;          // words on dark
    private IReadOnlyList<Color> albumOnLight = ArtPalette.FallbackOnLight;  // words on white
    private IReadOnlyList<Color> albumDeep = ArtPalette.FallbackDeep;        // the Aura gradient

    private LyricScene? current;
    private LineInfo? currentLine;
    private readonly List<(LyricScene Scene, double Since)> leaving = new();

    public LyricsCanvas()
    {
        cover = new Image { Stretch = Stretch.UniformToFill, RenderTransform = coverMove, RenderTransformOrigin = new Point(0.5, 0.5) };
        // Big enough that the slow drift and tilt below never bring a corner on screen.
        coverMove.ScaleX = coverMove.ScaleY = 1.35;

        // Three soft blobs of colour that wander slowly (the Aura background).
        aura = new Canvas();
        blobs = new (Ellipse, CompositeTransform, GradientStop, GradientStop)[3];
        for (int i = 0; i < blobs.Length; i++)
        {
            var stop = new GradientStop { Offset = 0 };
            var edge = new GradientStop { Color = Color.FromArgb(0, 0, 0, 0), Offset = 1 }; // its own colour, see-through
            var blob = new Ellipse
            {
                Fill = new RadialGradientBrush
                {
                    GradientStops = { stop, new GradientStop { Offset = 0.55 }, edge },
                },
                RenderTransformOrigin = new Point(0.5, 0.5),
            };
            var move = new CompositeTransform();
            blob.RenderTransform = move;
            aura.Children.Add(blob);
            blobs[i] = (blob, move, stop, edge);
        }

        shade = new Rectangle { Fill = new SolidColorBrush(Color.FromArgb(110, 0, 0, 0)) };
        vignette = new Rectangle
        {
            Fill = new RadialGradientBrush
            {
                GradientStops =
                {
                    new GradientStop { Color = Color.FromArgb(0, 0, 0, 0), Offset = 0.35 },
                    new GradientStop { Color = Color.FromArgb(200, 0, 0, 0), Offset = 1.0 },
                },
                RadiusX = 0.75,
                RadiusY = 0.75,
            },
        };

        grade = new Rectangle
        {
            Fill = new LinearGradientBrush
            {
                StartPoint = new Point(0, 0),
                EndPoint = new Point(1, 1),
                GradientStops =
                {
                    new GradientStop { Color = Color.FromArgb(150, 2, 6, 10), Offset = 0 },
                    new GradientStop { Color = Color.FromArgb(205, 4, 6, 10), Offset = 0.55 },
                    new GradientStop { Color = Color.FromArgb(235, 2, 2, 4), Offset = 1 },
                },
            },
        };
        sideGlow = new Rectangle
        {
            Fill = new RadialGradientBrush
            {
                Center = new Point(0.05, 0.6),
                GradientOrigin = new Point(0.05, 0.6),
                RadiusX = 0.6,
                RadiusY = 0.8,
                GradientStops = { sideGlowStop, new GradientStop { Color = Color.FromArgb(0, 0, 0, 0), Offset = 1 } },
            },
        };
        glints = new Canvas { RenderTransform = glintTurn, IsHitTestVisible = false };
        foreach (var (x, y, d, a) in new[] { (0.55, -0.25, 0.75, 46.0), (0.72, 0.15, 0.55, 34.0) })
        {
            var arc = new Ellipse
            {
                Width = 100,
                Height = 100,
                Tag = (x, y, d),
                StrokeThickness = 2,
                Stroke = new LinearGradientBrush
                {
                    StartPoint = new Point(0, 0),
                    EndPoint = new Point(1, 0.4),
                    GradientStops =
                    {
                        new GradientStop { Color = Color.FromArgb(0, 255, 255, 255), Offset = 0.35 },
                        new GradientStop { Color = Color.FromArgb((byte)a, 255, 255, 255), Offset = 0.5 },
                        new GradientStop { Color = Color.FromArgb(0, 255, 255, 255), Offset = 0.62 },
                    },
                },
            };
            glints.Children.Add(arc);
        }

        stage = new Grid { RenderTransform = stageScale, RenderTransformOrigin = new Point(0.5, 0.5) };
        Children.Add(cover);
        Children.Add(grade);
        Children.Add(sideGlow);
        Children.Add(water); // in front of the cover, behind the words
        Children.Add(silk);  // Cover: the album as flowing silk (when the graphics card can)
        silk.Broke += ApplyBackground; // the graphics card gave up: back to the water
        Children.Add(auraLayer);
        auraLayer.Broke += ApplyBackground; // …and to the simpler glows
        Children.Add(glints); // light arcs on top of the water
        Children.Add(aura);
        Children.Add(lockShade);
        Children.Add(shade);
        Children.Add(vignette);
        Children.Add(stage);
        SizeChanged += (_, e) =>
        {
            PlaceStage();
            foreach (var (blob, _, _, _) in blobs)
            {
                double d = e.NewSize.Width * 0.75;
                blob.Width = blob.Height = d;
                Canvas.SetLeft(blob, (e.NewSize.Width - d) / 2);   // centred; it drifts from here
                Canvas.SetTop(blob, (e.NewSize.Height - d) / 2);
            }
            foreach (var child in glints.Children)
            {
                var arc = (Ellipse)child;
                var (x, y, d) = ((double, double, double))arc.Tag;
                arc.Width = arc.Height = e.NewSize.Width * d;
                Canvas.SetLeft(arc, e.NewSize.Width * x);
                Canvas.SetTop(arc, e.NewSize.Height * y);
            }
            glintTurn.CenterX = e.NewSize.Width * 0.7;
            glintTurn.CenterY = e.NewSize.Height * 0.3;
            Rebuild();
        };
        ApplyBackground();
    }

    /// <summary>Takes the user's lyric settings.</summary>
    public void Apply(AppSettings s)
    {
        TextScale = SizeScale(s.LyricSize);
        Configure(s.LyricStyle, s.LyricBackground, s.LyricColor, s.LyricScatter, s.LyricTilt, pictures: s.LyricPictures);
    }

    /// <summary>Sets the look directly (the lock screen uses its own).</summary>
    public void Configure(LyricStyle newStyle, LyricBackground newBackground, string color, double newScatter, double newTilt, bool clear = false, bool pictures = false)
    {
        bool changed = newStyle != style || newBackground != background || color != colorChoice
            || newScatter != scatter || newTilt != tilt || clear != transparent || pictures != this.pictures;
        this.pictures = pictures;
        style = newStyle;
        background = newBackground;
        colorChoice = color;
        scatter = newScatter;
        tilt = newTilt;
        transparent = clear;
        if (!changed) return;
        ApplyBackground();
        Rebuild();
    }

    private bool transparent;
    private bool pictures;

    public void SetArt(ArtLook look)
    {
        albumColors = look.Colors;
        albumOnLight = look.OnLight;
        albumDeep = look.Deep;
        heavyBackdrop = look.Backdrop;
        ChooseCover();
        ApplyBackground();
        Rebuild();
    }

    /// <summary>A lightly blurred cover for the cinematic Cover look.</summary>
    /// <summary>The album picture for the water to reveal (Cover background).</summary>
    public void SetCoverArt(byte[]? art)
    {
        water.SetArt(art);
        silk.SetArt(art);
    }

    public void SetSoftBackdrop(ImageSource? image)
    {
        softBackdrop = image;
        ChooseCover();
    }

    /// <summary>On for the album scenes: a plain soft wash instead of the cinematic look.</summary>
    public bool AlbumWash
    {
        get => albumWash;
        set
        {
            if (albumWash == value) return;
            albumWash = value;
            ChooseCover();
            ApplyBackground();
        }
    }

    private bool Cinematic => background == LyricBackground.Cover && !albumWash && !transparent;

    // The original Cover look: the cover blurred into a slow-moving wash. Used by Aura,
    // and by the album scenes under their Cover background.
    private bool Wash => !transparent && background == LyricBackground.Cover && albumWash;

    private bool LockLook => !transparent && background == LyricBackground.Aura;

    private void ChooseCover() => cover.Source =
        Cinematic && softBackdrop != null ? softBackdrop
        : LockLook && auraBackdrop != null ? auraBackdrop
        : heavyBackdrop;

    /// <summary>The album blurred like the lock screen, for Aura.</summary>
    public void SetAuraBackdrop(ImageSource? image)
    {
        auraBackdrop = image;
        ChooseCover();
    }

    /// <summary>Shows a new line (the old one drifts away), or nothing when null.</summary>
    public void ShowLine(LineInfo? line, double now)
    {
        // Metro and String are one picture for the whole song: the next line joins it instead of replacing it.
        if (line != null && current is IContinuousScene continuous && continuous.Continue(line))
        {
            currentLine = line;
            return;
        }
        if (current != null)
        {
            leaving.Add((current, now));
            current = null;
        }
        currentLine = line;
        if (line == null || ActualWidth <= 0) return;
        current = LyricScene.Create(line, StageSize(), Look());
        stage.Children.Add(current);
    }

    public void UpdateLine(TimeSpan position) => current?.Update(position);

    /// <summary>Background motion and departing lines; call every frame.</summary>
    public void Tick(double now)
    {
        if (Native.Motion.Calm)
        {
            // Effects: Light — backgrounds hold still; only the words move.
        }
        else if (Wash)
        {
            coverMove.TranslateX = Math.Sin(now * 0.07) * ActualWidth * 0.02;
            coverMove.TranslateY = Math.Cos(now * 0.05) * ActualHeight * 0.02;
            coverMove.Rotation = Math.Sin(now * 0.03) * 1.5;
        }
        else if (Cinematic)
        {
            // The cover holds still; the water flows over it on its own (composition).
            glintTurn.Angle = Math.Sin(now * 0.05) * 6;
        }
        if (!Native.Motion.Calm && background == LyricBackground.Aura)
        {
            for (int i = 0; i < blobs.Length; i++)
            {
                var (blob, move, _, _) = blobs[i];
                double phase = i * 2.1;
                move.TranslateX = Math.Sin(now * (0.11 + i * 0.03) + phase) * ActualWidth * 0.3 + (i - 1) * ActualWidth * 0.18;
                move.TranslateY = Math.Cos(now * (0.08 + i * 0.025) + phase) * ActualHeight * 0.25;
                double s = 1 + 0.15 * Math.Sin(now * 0.2 + phase);
                move.ScaleX = move.ScaleY = s;
            }
        }

        for (int k = leaving.Count - 1; k >= 0; k--)
        {
            var (scene, since) = leaving[k];
            double t = (now - since) / LeaveSeconds;
            if (t >= 1 || t < 0)
            {
                stage.Children.Remove(scene);
                leaving.RemoveAt(k);
            }
            else
            {
                scene.Leave(t);
            }
        }
    }

    public bool Settled => leaving.Count == 0;

    /// <summary>Removes everything from the stage at once.</summary>
    public void Clear()
    {
        stage.Children.Clear();
        leaving.Clear();
        current = null;
        currentLine = null;
    }

    // Redraws the current line with new settings, colours or size.
    private void Rebuild()
    {
        var line = currentLine;
        if (current != null) stage.Children.Remove(current);
        current = null;
        if (line == null || ActualWidth <= 0) return;
        current = LyricScene.Create(line, StageSize(), Look());
        stage.Children.Add(current);
    }

    // Larger text (TextScale > 1) gets a narrower layout width, so once enlarged the line
    // still fits across the screen: the words grow and wrap onto more rows instead of
    // running off the edges.
    //
    // On a tall screen (a monitor turned to portrait, a narrow window) the stage is never
    // taller than 4:3 of its width, and sits in the middle: the styles size their words from
    // the stage's height, so this keeps the words sized for the width they actually have
    // instead of running off the sides. Landscape and ultrawide screens are unchanged.
    private Size StageSize()
    {
        double w = Math.Max(100, ActualWidth * 0.93 / Math.Max(1, TextScale));
        double h = Math.Max(100, ActualHeight * (1 - bottomRoom) - ActualWidth * 0.07);
        return new Size(w, Math.Max(100, Math.Min(h, w * 0.75)));
    }

    private LyricsLook Look()
    {
        bool light = background == LyricBackground.White;
        IReadOnlyList<Color> colors = colorChoice == "album"
            ? (light ? albumOnLight : albumColors)                         // picked for each background
            : light ? FromHex(colorChoice).Select(Deepen).ToList() : FromHex(colorChoice); // pale colours vanish on white
        Color ink = light ? Color.FromArgb(255, 22, 20, 28) : Color.FromArgb(255, 255, 255, 255);
        Color soft = light ? Color.FromArgb(90, 22, 20, 28) : Color.FromArgb(85, 255, 255, 255);
        return new LyricsLook(style, colors, ink, soft, scatter, tilt, pictures);
    }

    private void ApplyBackground()
    {
        if (transparent)
        {
            // Words only, over whatever is behind (the lock screen's own picture).
            cover.Visibility = aura.Visibility = shade.Visibility = vignette.Visibility = lockShade.Visibility = Visibility.Collapsed;
            grade.Visibility = sideGlow.Visibility = glints.Visibility = water.Visibility = Visibility.Collapsed;
            Background = null;
            return;
        }
        // Aura is only the album's colours, never its picture (it used to be the album blurred,
        // which with little blur was just the album).
        cover.Visibility = Wash || Cinematic ? Visibility.Visible : Visibility.Collapsed;
        lockShade.Visibility = LockLook ? Visibility.Visible : Visibility.Collapsed;
        bool auraGlow = background == LyricBackground.Aura && auraLayer.Working;
        auraLayer.Visibility = auraGlow ? Visibility.Visible : Visibility.Collapsed;
        // Without the graphics card: the album's colours as soft glows drifting over a gradient of them.
        aura.Visibility = background == LyricBackground.Aura && !auraGlow ? Visibility.Visible : Visibility.Collapsed;
        shade.Visibility = Wash || Cinematic ? Visibility.Visible : Visibility.Collapsed;
        ((SolidColorBrush)shade.Fill).Color = Color.FromArgb(Cinematic ? (byte)70 : (byte)110, 0, 0, 0); // a lighter touch on Cover
        bool silky = Cinematic && silk.Working;
        silk.Visibility = silky ? Visibility.Visible : Visibility.Collapsed;
        water.Visibility = Cinematic && !silky ? Visibility.Visible : Visibility.Collapsed;
        grade.Visibility = sideGlow.Visibility = Visibility.Collapsed;
        glints.Visibility = Cinematic && !silky ? Visibility.Visible : Visibility.Collapsed; // faint light arcs, as on wet glass (water only)
        vignette.Visibility = Wash ? Visibility.Visible : Visibility.Collapsed;
        // Still and nearly full-frame under the water; larger while it drifts.
        coverMove.ScaleX = coverMove.ScaleY = Cinematic || LockLook ? 1.04 : 1.35;
        if (Cinematic || LockLook) coverMove.TranslateX = coverMove.TranslateY = coverMove.Rotation = 0;
        ChooseCover();
        Background = new SolidColorBrush(background switch
        {
            LyricBackground.White => Color.FromArgb(255, 244, 242, 239),
            LyricBackground.Black => Color.FromArgb(255, 8, 8, 11),
            _ => Color.FromArgb(255, 12, 8, 18),
        });

        // Aura takes the album's own colours (the deep ones, not the paler text colours),
        // made rich and glowing; or the chosen text colour.
        var palette = colorChoice == "album" ? albumColors : FromHex(colorChoice);
        var auraColours = colorChoice == "album" ? albumDeep : palette;
        auraLayer.SetColours(auraColours);
        for (int i = 0; i < blobs.Length; i++)
        {
            var c = background == LyricBackground.Aura ? AuraLayer.Enrich(auraColours[i % auraColours.Count], i) : palette[i % palette.Count];
            byte a = background == LyricBackground.Aura ? (byte)170 : (byte)150;
            blobs[i].Stop.Color = Typo.WithAlpha(c, a);
            // A smooth falloff that fades to the same colour, not to black: no dark rim.
            ((RadialGradientBrush)blobs[i].Blob.Fill).GradientStops[1].Color = Typo.WithAlpha(c, (byte)(a * 0.35));
            blobs[i].Edge.Color = Typo.WithAlpha(c, 0);
        }
        sideGlowStop.Color = Typo.WithAlpha(palette[0], 70);

        // Aura: a gradient made of the album's own colours, with their glows drifting over it.
        if (background == LyricBackground.Aura)
        {
            // The album's own dominant colours (already deep); a chosen text colour, darkened.
            bool album = colorChoice == "album";
            Color Deep(int i, double k)
            {
                if (album) return albumDeep[i % albumDeep.Count];
                var c = palette[i % palette.Count];
                return Color.FromArgb(255, (byte)(c.R * k), (byte)(c.G * k), (byte)(c.B * k));
            }
            Background = new LinearGradientBrush
            {
                StartPoint = new Point(0, 0),
                EndPoint = new Point(1, 1),
                GradientStops =
                {
                    new GradientStop { Color = Deep(0, 0.55), Offset = 0 },
                    new GradientStop { Color = Deep(1, 0.42), Offset = 0.5 },
                    new GradientStop { Color = Deep(2, 0.30), Offset = 1 },
                },
            };
        }
    }

    /// <summary>A fixed text colour and two lighter tints of it.</summary>
    private static IReadOnlyList<Color> FromHex(string hex)
    {
        try
        {
            hex = hex.TrimStart('#');
            var c = Color.FromArgb(255, Convert.ToByte(hex[..2], 16), Convert.ToByte(hex[2..4], 16), Convert.ToByte(hex[4..6], 16));
            return new[] { c, Tint(c, 0.35), Tint(c, 0.6) };
        }
        catch
        {
            return ArtPalette.Fallback;
        }
    }

    private static Color Tint(Color c, double toWhite) => Color.FromArgb(255,
        (byte)(c.R + (255 - c.R) * toWhite), (byte)(c.G + (255 - c.G) * toWhite), (byte)(c.B + (255 - c.B) * toWhite));

    private static Color Deepen(Color c)
    {
        double max = Math.Max(c.R, Math.Max(c.G, c.B));
        double k = max > 170 ? 170 / max : 1;
        return Color.FromArgb(255, (byte)(c.R * k), (byte)(c.G * k), (byte)(c.B * k));
    }
}
