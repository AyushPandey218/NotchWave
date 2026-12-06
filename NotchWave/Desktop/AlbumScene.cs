using Microsoft.UI;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Windows.Foundation;
using Windows.UI;
using NotchWave.Media;

namespace NotchWave.Desktop;

/// <summary>
/// The album drawn big on the desktop, over a soft blurred wash of the cover
/// (the wash is the lyrics canvas behind this, set to its Cover background).
///
///  Aura      — the cover centred, then the title, artist and progress under it.
///  Sleeve    — the cover with its record half out to the right; title, artist and
///              progress under it, left-aligned.
///  Turntable — the cover leaning at the left, half under a turntable: platter with a
///              strobe rim, spinning record, tonearm, buttons and a pitch slider.
///
/// Everything is laid out for a 1080-pixel-tall screen and scaled to the real one.
/// </summary>
internal sealed class AlbumScene : Grid
{
    private readonly Grid aura, sleeve, turntable;
    private readonly List<Border> covers = new();       // every square cover
    private readonly List<Ellipse> labels = new();      // every record label
    private readonly RotateTransform sleeveSpin = new(), deckSpin = new();
    private readonly RotateTransform arm = new() { Angle = ArmRest };
    private readonly List<(TextBlock Title, TextBlock Artist, ScaleTransform Fill, TextBlock Elapsed, TextBlock Left)> infos = new();

    private const double ArmRest = 100, ArmPlay = 140; // degrees, from the pivot

    private DesktopStyle style = DesktopStyle.Turntable;

    public AlbumScene()
    {
        IsHitTestVisible = false;
        aura = BuildAura();
        sleeve = BuildSleeve();
        turntable = BuildTurntable();
        Children.Add(aura);
        Children.Add(sleeve);
        Children.Add(turntable);
        SetStyle(style);
        SizeChanged += (_, e) =>
        {
            double k = e.NewSize.Height / 1080;
            RenderTransform = new ScaleTransform { ScaleX = k, ScaleY = k, CenterX = e.NewSize.Width / 2, CenterY = e.NewSize.Height / 2 };
        };
    }

    // =====================================================================
    //  The three scenes
    // =====================================================================

    private Grid BuildAura()
    {
        const double size = 420;
        var stack = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        stack.Children.Add(Shadowed(Cover(size, 22), size, size, 22));
        stack.Children.Add(Info(520, centred: true, top: 44));
        return Wrap(stack);
    }

    private Grid BuildSleeve()
    {
        const double size = 500, record = 470, overhang = 280;
        var art = new Grid { Width = size + overhang, Height = size, HorizontalAlignment = HorizontalAlignment.Left };
        var disc = Record(record, sleeveSpin, rim: false);
        disc.HorizontalAlignment = HorizontalAlignment.Left;
        disc.VerticalAlignment = VerticalAlignment.Center;
        disc.Margin = new Thickness(size + overhang - record, 0, 0, 0);
        art.Children.Add(SoftShadow(record, record, record / 2, disc.Margin, 0.8));
        art.Children.Add(disc);
        art.Children.Add(Shadowed(Cover(size, 4), size, size, 4, HorizontalAlignment.Left));

        var stack = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Width = size + overhang };
        stack.Children.Add(art);
        stack.Children.Add(Info(size + overhang, centred: false, top: 40));
        return Wrap(stack);
    }

    private Grid BuildTurntable()
    {
        const double deckW = 700, deckH = 540, coverSize = 500;
        var scene = new Grid { Width = 1160, Height = 620, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };

        // The cover, leaning, half under the deck.
        var cover = Shadowed(Cover(coverSize, 2), coverSize, coverSize, 2);
        cover.HorizontalAlignment = HorizontalAlignment.Left;
        cover.VerticalAlignment = VerticalAlignment.Center;
        cover.Margin = new Thickness(10, 70, 0, 0);
        cover.RenderTransform = new RotateTransform { Angle = -4 };
        cover.RenderTransformOrigin = new Point(0.5, 0.5);
        scene.Children.Add(cover);

        // The deck.
        var deck = new Canvas { Width = deckW, Height = deckH };
        var body = new Border
        {
            Width = deckW,
            Height = deckH,
            CornerRadius = new CornerRadius(16),
            Background = new LinearGradientBrush
            {
                StartPoint = new Point(0, 0),
                EndPoint = new Point(0, 1),
                GradientStops = { Stop(255, 34, 34, 36, 0), Stop(255, 22, 22, 24, 1) },
            },
            BorderBrush = new SolidColorBrush(Color.FromArgb(60, 255, 255, 255)),
            BorderThickness = new Thickness(1),
        };
        deck.Children.Add(body);
        // Hinges along the top edge.
        Place(deck, new Border { Width = 50, Height = 6, Background = new SolidColorBrush(Color.FromArgb(255, 10, 10, 12)) }, 96, 0);
        Place(deck, new Border { Width = 50, Height = 6, Background = new SolidColorBrush(Color.FromArgb(255, 10, 10, 12)) }, deckW - 146, 0);

        // Platter: a silver rim with strobe dots, the record on it.
        const double cx = 270, cy = 262, rim = 470, record = 438;
        Place(deck, new Ellipse { Width = rim + 14, Height = rim + 14, Fill = new SolidColorBrush(Color.FromArgb(120, 0, 0, 0)) }, cx - rim / 2 - 7, cy - rim / 2 - 2);
        Place(deck, new Ellipse
        {
            Width = rim,
            Height = rim,
            Fill = new SolidColorBrush(Color.FromArgb(255, 18, 18, 20)),
            Stroke = new LinearGradientBrush
            {
                StartPoint = new Point(0, 0),
                EndPoint = new Point(1, 1),
                GradientStops = { Stop(255, 210, 210, 214, 0), Stop(255, 120, 120, 126, 0.5), Stop(255, 200, 200, 206, 1) },
            },
            StrokeThickness = 9,
        }, cx - rim / 2, cy - rim / 2);
        var strobe = new Ellipse
        {
            Width = rim - 9,
            Height = rim - 9,
            Stroke = new SolidColorBrush(Color.FromArgb(150, 60, 60, 66)),
            StrokeThickness = 2.5,
            StrokeDashArray = new DoubleCollection { 0.6, 2.4 },
            StrokeDashCap = PenLineCap.Round,
            RenderTransform = deckSpin,
            RenderTransformOrigin = new Point(0.5, 0.5),
        };
        Place(deck, strobe, cx - (rim - 9) / 2, cy - (rim - 9) / 2);
        Place(deck, Record(record, deckSpin, rim: true), cx - record / 2, cy - record / 2);

        // Controls: power, start/stop, 33/45, a little light.
        Place(deck, new Ellipse { Width = 30, Height = 30, Fill = new SolidColorBrush(Color.FromArgb(255, 14, 14, 16)), Stroke = new SolidColorBrush(Color.FromArgb(255, 70, 70, 74)), StrokeThickness = 1.5 }, 26, 428);
        Place(deck, new Ellipse { Width = 18, Height = 18, Fill = new SolidColorBrush(Color.FromArgb(255, 220, 40, 34)) }, 32, 434);
        Place(deck, Button(70, 30), 34, 476);
        Place(deck, new Ellipse { Width = 5, Height = 5, Fill = new SolidColorBrush(Color.FromArgb(255, 230, 90, 40)) }, 136, 470);
        Place(deck, Button(36, 20, "33"), 120, 482);
        Place(deck, Button(36, 20, "45"), 164, 482);

        // Pitch slider with tick marks, a small switch and a knob.
        Place(deck, new Border { Width = 6, Height = 200, CornerRadius = new CornerRadius(3), Background = new SolidColorBrush(Color.FromArgb(255, 8, 8, 10)) }, 637, 296);
        for (int i = 0; i < 9; i++)
        {
            Place(deck, new Border { Width = 8, Height = 1, Background = new SolidColorBrush(Color.FromArgb(70, 255, 255, 255)) }, 616, 316 + i * 20);
        }
        Place(deck, Button(36, 16), 622, 390);
        Place(deck, new Border { Width = 18, Height = 26, CornerRadius = new CornerRadius(2), Background = new SolidColorBrush(Color.FromArgb(255, 14, 14, 16)), BorderBrush = new SolidColorBrush(Color.FromArgb(40, 255, 255, 255)), BorderThickness = new Thickness(1) }, 576, 352);
        Place(deck, new Border { Width = 6, Height = 30, CornerRadius = new CornerRadius(3), Background = new SolidColorBrush(Color.FromArgb(255, 170, 170, 176)), RenderTransform = new RotateTransform { Angle = -35 } }, 634, 244);
        Place(deck, new Ellipse { Width = 24, Height = 24, Fill = Metal() }, 540, 62);

        // Tonearm: base rings at the pivot, the arm, a counterweight and the headshell.
        const double px = 590, py = 126;
        Place(deck, new Ellipse { Width = 84, Height = 84, Fill = Metal(), Opacity = 0.9 }, px - 42, py - 42);
        Place(deck, new Ellipse { Width = 66, Height = 66, Fill = new SolidColorBrush(Color.FromArgb(255, 26, 26, 28)), Stroke = new SolidColorBrush(Color.FromArgb(120, 255, 255, 255)), StrokeThickness = 1 }, px - 33, py - 33);
        var armGroup = new Canvas { Width = 0, Height = 0, RenderTransform = arm };
        const double length = 312;
        Place(armGroup, new Border { Width = length, Height = 7, CornerRadius = new CornerRadius(3.5), Background = Metal(vertical: true) }, 0, -3.5);
        Place(armGroup, new Border { Width = 44, Height = 28, CornerRadius = new CornerRadius(5), Background = Metal(vertical: true) }, -62, -14);   // counterweight
        Place(armGroup, new Border { Width = 46, Height = 24, CornerRadius = new CornerRadius(3), Background = new SolidColorBrush(Color.FromArgb(255, 20, 20, 22)), BorderBrush = new SolidColorBrush(Color.FromArgb(90, 255, 255, 255)), BorderThickness = new Thickness(1) }, length - 6, -12); // headshell
        Place(armGroup, new Border { Width = 4, Height = 12, Background = new SolidColorBrush(Color.FromArgb(255, 220, 40, 34)) }, length + 10, -6);
        Place(deck, armGroup, px, py);
        Place(deck, new Ellipse { Width = 26, Height = 26, Fill = Metal() }, px - 13, py - 13);

        var deckHolder = new Grid { Width = deckW, Height = deckH, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
        deckHolder.Children.Add(SoftShadow(deckW, deckH, 16, new Thickness(0), 1));
        deckHolder.Children.Add(deck);
        scene.Children.Add(deckHolder);
        return Wrap(scene);
    }

    // =====================================================================
    //  Updates
    // =====================================================================

    public void SetStyle(DesktopStyle s)
    {
        style = s;
        aura.Visibility = s == DesktopStyle.Aura ? Visibility.Visible : Visibility.Collapsed;
        sleeve.Visibility = s == DesktopStyle.Sleeve ? Visibility.Visible : Visibility.Collapsed;
        turntable.Visibility = s == DesktopStyle.Turntable ? Visibility.Visible : Visibility.Collapsed;
    }

    public void SetCover(ImageSource? cover, ImageSource? glow)
    {
        Brush fill = cover != null ? new ImageBrush { ImageSource = cover, Stretch = Stretch.UniformToFill } : new SolidColorBrush(Color.FromArgb(255, 60, 60, 66));
        foreach (var c in covers) c.Background = fill;
        foreach (var l in labels) l.Fill = fill;
    }

    public void SetSong(NowPlaying? np)
    {
        foreach (var info in infos)
        {
            info.Title.Text = np?.Title ?? "";
            info.Artist.Text = np?.Artist ?? "";
        }
    }

    /// <summary>Turns the records, moves the arm, and fills the progress bars.</summary>
    public void Tick(double dt, NowPlaying? np)
    {
        bool playing = np?.IsPlaying == true;
        if (playing)
        {
            double step = dt * 33.3 / 60 * 360; // 33⅓ rpm
            deckSpin.Angle = (deckSpin.Angle + step) % 360;
            sleeveSpin.Angle = (sleeveSpin.Angle + step * 0.25) % 360;
        }
        double target = playing ? ArmPlay : ArmRest;
        arm.Angle += (target - arm.Angle) * Math.Min(1, dt * 2.5);

        if (np != null && np.HasTimeline)
        {
            var pos = np.EstimatedPosition;
            double p = Math.Clamp(pos.TotalSeconds / np.Duration.TotalSeconds, 0, 1);
            string elapsed = Time(pos), left = "-" + Time(np.Duration - pos);
            foreach (var info in infos)
            {
                info.Fill.ScaleX = p;
                if (info.Elapsed.Text != elapsed) info.Elapsed.Text = elapsed;
                if (info.Left.Text != left) info.Left.Text = left;
            }
        }
    }

    /// <summary>The arm has reached where it's going (no more frames needed).</summary>
    public bool Settled(bool playing) => Math.Abs(arm.Angle - (playing ? ArmPlay : ArmRest)) < 0.2;

    // =====================================================================
    //  Pieces
    // =====================================================================

    private static Grid Wrap(UIElement child)
    {
        var g = new Grid();
        g.Children.Add(child);
        return g;
    }

    private Border Cover(double size, double radius)
    {
        var b = new Border
        {
            Width = size,
            Height = size,
            CornerRadius = new CornerRadius(radius),
            BorderBrush = new SolidColorBrush(Color.FromArgb(40, 255, 255, 255)),
            BorderThickness = new Thickness(1),
        };
        covers.Add(b);
        return b;
    }

    /// <summary>A soft shadow: rounded layers, each larger and fainter, a little below.</summary>
    private static Grid SoftShadow(double w, double h, double radius, Thickness margin, double strength)
    {
        var g = new Grid { Width = w, Height = h, Margin = margin, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center, IsHitTestVisible = false };
        for (int i = 8; i >= 1; i--)
        {
            double grow = i * 5;
            g.Children.Add(new Border
            {
                Width = w + grow * 2,
                Height = h + grow * 2,
                Margin = new Thickness(-grow, -grow + 18, -grow, -grow - 18),
                CornerRadius = new CornerRadius(radius + grow),
                Background = new SolidColorBrush(Color.FromArgb((byte)(16 * strength), 0, 0, 0)),
            });
        }
        return g;
    }

    private static Grid Shadowed(FrameworkElement thing, double w, double h, double radius, HorizontalAlignment align = HorizontalAlignment.Center)
    {
        var g = new Grid { Width = w, Height = h, HorizontalAlignment = align };
        g.Children.Add(SoftShadow(w, h, radius, new Thickness(0), 1));
        g.Children.Add(thing);
        return g;
    }

    /// <summary>Title, artist, a thin progress bar and the times under it.</summary>
    private StackPanel Info(double width, bool centred, double top)
    {
        var align = centred ? HorizontalAlignment.Center : HorizontalAlignment.Left;
        var title = new TextBlock { FontSize = 36, FontWeight = FontWeights.SemiBold, Foreground = new SolidColorBrush(Colors.White), FontFamily = new FontFamily("Segoe UI Variable Display, Segoe UI"), HorizontalAlignment = align, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = width };
        var artist = new TextBlock { FontSize = 22, Foreground = new SolidColorBrush(Color.FromArgb(170, 255, 255, 255)), HorizontalAlignment = align, Margin = new Thickness(0, 4, 0, 0), TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = width };
        var fill = new ScaleTransform { ScaleX = 0 };
        var bar = new Grid { Height = 4, Width = width, Margin = new Thickness(0, 22, 0, 0) };
        bar.Children.Add(new Border { CornerRadius = new CornerRadius(2), Background = new SolidColorBrush(Color.FromArgb(55, 255, 255, 255)) });
        bar.Children.Add(new Border { CornerRadius = new CornerRadius(2), Background = new SolidColorBrush(Color.FromArgb(230, 255, 255, 255)), RenderTransform = fill });
        var elapsed = new TextBlock { FontSize = 14, Foreground = new SolidColorBrush(Color.FromArgb(140, 255, 255, 255)) };
        var left = new TextBlock { FontSize = 14, Foreground = new SolidColorBrush(Color.FromArgb(140, 255, 255, 255)), HorizontalAlignment = HorizontalAlignment.Right };
        var times = new Grid { Width = width, Margin = new Thickness(0, 8, 0, 0) };
        times.Children.Add(elapsed);
        times.Children.Add(left);
        var s = new StackPanel { Width = width, Margin = new Thickness(0, top, 0, 0), HorizontalAlignment = HorizontalAlignment.Center };
        s.Children.Add(title);
        s.Children.Add(artist);
        s.Children.Add(bar);
        s.Children.Add(times);
        infos.Add((title, artist, fill, elapsed, left));
        return s;
    }

    /// <summary>A vinyl record: black, fine grooves, a label of the cover, a sheen that doesn't turn.</summary>
    private Grid Record(double size, RotateTransform spin, bool rim)
    {
        var g = new Grid { Width = size, Height = size };
        var turning = new Grid { RenderTransform = spin, RenderTransformOrigin = new Point(0.5, 0.5) };
        turning.Children.Add(new Ellipse { Fill = new SolidColorBrush(Color.FromArgb(255, 12, 12, 13)) });
        // Grooves: thin rings, a few slightly brighter where tracks meet.
        for (int i = 0; i < 16; i++)
        {
            double d = size * (0.95 - i * 0.034);
            if (d < size * 0.4) break;
            bool gap = i % 4 == 3;
            turning.Children.Add(new Ellipse
            {
                Width = d,
                Height = d,
                Stroke = new SolidColorBrush(Color.FromArgb(gap ? (byte)34 : (byte)16, 255, 255, 255)),
                StrokeThickness = gap ? 1.2 : 0.8,
            });
        }
        var label = new Ellipse { Width = size * 0.32, Height = size * 0.32 };
        labels.Add(label);
        turning.Children.Add(label);
        turning.Children.Add(new Ellipse { Width = 9, Height = 9, Fill = new SolidColorBrush(Color.FromArgb(255, 8, 8, 9)) });
        g.Children.Add(turning);

        // The light on the vinyl stays put while the record turns.
        g.Children.Add(new Ellipse
        {
            IsHitTestVisible = false,
            Fill = new LinearGradientBrush
            {
                StartPoint = new Point(0, 0.5),
                EndPoint = new Point(1, 0.5),
                GradientStops = { Stop(0, 255, 255, 255, 0.25), Stop(22, 255, 255, 255, 0.45), Stop(0, 255, 255, 255, 0.55), Stop(18, 255, 255, 255, 0.7), Stop(0, 255, 255, 255, 0.85) },
            },
        });
        if (!rim)
        {
            g.Children.Add(new Ellipse { Stroke = new SolidColorBrush(Color.FromArgb(40, 255, 255, 255)), StrokeThickness = 1 });
        }
        return g;
    }

    private static Border Button(double w, double h, string? text = null) => new()
    {
        Width = w,
        Height = h,
        CornerRadius = new CornerRadius(3),
        Background = Metal(vertical: true),
        Child = text == null ? null : new TextBlock { Text = text, FontSize = 10, Foreground = new SolidColorBrush(Color.FromArgb(200, 40, 40, 44)), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
    };

    private static LinearGradientBrush Metal(bool vertical = false) => new()
    {
        StartPoint = new Point(0, 0),
        EndPoint = vertical ? new Point(0, 1) : new Point(1, 1),
        GradientStops = { Stop(255, 222, 222, 226, 0), Stop(255, 150, 150, 156, 0.55), Stop(255, 200, 200, 204, 1) },
    };

    private static GradientStop Stop(byte a, byte r, byte g, byte b, double at) => new() { Color = Color.FromArgb(a, r, g, b), Offset = at };

    private static void Place(Canvas canvas, UIElement e, double x, double y)
    {
        Canvas.SetLeft(e, x);
        Canvas.SetTop(e, y);
        canvas.Children.Add(e);
    }

    private static string Time(TimeSpan t)
    {
        if (t < TimeSpan.Zero) t = TimeSpan.Zero;
        return t.TotalHours >= 1 ? $"{(int)t.TotalHours}:{t.Minutes:00}:{t.Seconds:00}" : $"{(int)t.TotalMinutes}:{t.Seconds:00}";
    }
}
