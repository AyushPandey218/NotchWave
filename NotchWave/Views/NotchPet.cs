using System.Runtime.InteropServices;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using NAudio.CoreAudioApi;
using Windows.Foundation;
using Windows.UI;

namespace NotchWave.Views;

/// <summary>What the notch pet wears.</summary>
public enum PetAccessory { None, Headphones, PartyHat, Sunglasses, Crown, Bow }

/// <summary>
/// A little friend who lives in the middle of the closed notch: a round blob in the album's
/// colour (so it changes with every song), with big eyes and a tiny mouth. It's shaded to look
/// solid: lit from the top left, a glint on top, eyes with depth and catchlights, and a contact
/// shadow on a soft glow below it that shrinks as it hops (a dark shadow alone would vanish on
/// the black notch). Its face turns a little towards where it looks, the shine the other way.
///   • Music playing: it listens to how loud the sound is and hops on the beats, swaying,
///     its mouth opening on the loud parts as if singing along.
///   • Paused: it sits, breathing, and looks around — its eyes follow your mouse.
///   • Nothing for a while: it falls asleep, eyes shut, little z's floating up.
///   • A new song: a surprised hop, eyes wide. It blinks every few seconds.
///   • You type fast: it watches the keyboard and nods along with each key (it only counts
///     key presses, never which keys).
///   • A timer ends: it celebrates, a spin, two big hops, happy eyes and confetti.
///   • An alarm rings: it jumps awake and shakes until it stops.
///   • A sudden loud bit in the music: it flinches, squashed, eyes screwed shut.
///   • In the Pet tab: pat it (hearts), feed it (a cookie, munched), make it dance, or
///     put it down for a nap.
///   • Fifty minutes at the PC without a break: it stretches and yawns, and asks you to
///     take one (the notch shows a note).
/// It runs its own light animation (about 30 frames a second) and reads only the speakers'
/// level, never the sound itself.
/// </summary>
internal sealed class NotchPet : Grid
{
    private const double W = 34, H = 28;
    private static readonly TimeSpan SleepAfter = TimeSpan.FromSeconds(25);
    private static readonly TimeSpan BreakAfter = TimeSpan.FromMinutes(50); // at the PC, without a pause
    private static readonly TimeSpan PauseCounts = TimeSpan.FromMinutes(5);  // this long idle is a break

    private readonly CompositeTransform body = new();
    private readonly ScaleTransform eyesOpen = new(), mouthOpen = new();
    private readonly TranslateTransform leftPupil = new(), rightPupil = new();
    private readonly Grid eyes;
    private readonly Canvas shut;
    private readonly TextBlock[] zs;
    private readonly TranslateTransform faceShift = new(), shineShift = new();
    private readonly ScaleTransform contactScale = new();
    private readonly Ellipse contact, floorGlow;
    private readonly RadialGradientBrush bodyFill = new() { Center = new Point(0.4, 0.32), GradientOrigin = new Point(0.3, 0.2), RadiusX = 0.72, RadiusY = 0.78 };
    private readonly RadialGradientBrush glowFill = new();
    private readonly RadialGradientBrush rimFill = new();
    private Color shadedFor;
    // Reactions.
    private readonly bool[] keyWasDown = new bool[256];
    private readonly Queue<double> keyTimes = new();
    private double lastKeyAt = -10, nodAt = -10, celebrateAt = -10, ringUntil = -10, flinchAt = -10, stretchAt = -10, lastActive, activeSince = -1;
    private readonly Canvas happy, confetti;
    private readonly (Microsoft.UI.Xaml.Shapes.Rectangle Bit, double Vx, double Vy, double Spin)[] bits;
    private double danceUntil = -10, patAt = -10, feedAt = -10;
    private bool napForced;
    private readonly TextBlock[] hearts;
    private readonly Ellipse cookie;
    private readonly ScaleTransform cookieSize = new();
    private Color? ownColor;            // a colour picked in settings; null: the album's
    private PetAccessory wearing;
    private readonly Dictionary<PetAccessory, UIElement> wear;
    private readonly Native.RenderLoop loop = new();
    private readonly System.Diagnostics.Stopwatch clock = System.Diagnostics.Stopwatch.StartNew();
    private readonly Random random = new();

    private bool enabled = true, playing, hasSong;
    private string song = "";
    private double lastFrame, lastMusic, hopAt = -10, surpriseAt = -10, nextBlink = 2, blinkAt = -10;
    private double level, average, lookX, lookY, wanderX, wanderAt;

    private MMDeviceEnumerator? devices;
    private MMDevice? speakers;
    private double speakersAt = -10;

    /// <summary>The notch's middle and top on the screen (physical pixels), for following the mouse.</summary>
    public double ScreenCenterX { get; set; }
    public double ScreenTop { get; set; }

    public NotchPet()
    {
        Width = W;
        Height = H;
        IsHitTestVisible = false;
        HorizontalAlignment = HorizontalAlignment.Center;
        VerticalAlignment = VerticalAlignment.Center;

        var creature = new Canvas { Width = W, Height = H, RenderTransform = body, RenderTransformOrigin = new Point(0.5, 1) };
        // The floor under it: a faint glow in the album's colour, and on it a dark contact
        // shadow that shrinks and fades as it hops. Outside the creature, so it stays put.
        var floor = new Canvas();
        floorGlow = new Ellipse { Width = 30, Height = 6, Fill = glowFill };
        Put(floorGlow, 2, 23.5);
        contact = new Ellipse
        {
            Width = 20,
            Height = 3.6,
            Fill = Soft(Color.FromArgb(235, 0, 0, 0)),
            RenderTransform = contactScale,
            RenderTransformOrigin = new Point(0.5, 0.5),
        };
        Put(contact, 7, 24.6);
        floor.Children.Add(floorGlow);
        floor.Children.Add(contact);
        Children.Add(floor);

        // The body: lit from the top left, darker towards the bottom right, with a little
        // light bouncing back up from below along its bottom edge.
        var blob = new Ellipse { Width = 26, Height = 20, Fill = bodyFill };
        Put(blob, 4, 6);
        var rim = new Ellipse { Width = 18, Height = 5, Fill = rimFill };
        Put(rim, 8, 20);
        creature.Children.Add(blob);
        creature.Children.Add(rim);

        // The shine: a soft highlight and a sharp glint, sliding the opposite way to its look.
        var shine = new Canvas { RenderTransform = shineShift };
        var gloss = new Ellipse { Width = 12, Height = 7, Fill = Soft(Color.FromArgb(120, 255, 255, 255)) };
        Put(gloss, 6.5, 7.5);
        var glint = new Ellipse { Width = 3.4, Height = 2.2, Fill = new SolidColorBrush(Color.FromArgb(235, 255, 255, 255)) };
        Put(glint, 9.4, 9);
        shine.Children.Add(gloss);
        shine.Children.Add(glint);
        creature.Children.Add(shine);

        // The face (eyes, cheeks, mouth) turns a little towards where it looks.
        var face = new Canvas { RenderTransform = faceShift };

        // Cheeks: a soft blush.
        foreach (double x in new[] { 6.2, 22.6 })
        {
            var cheek = new Ellipse { Width = 5, Height = 2.8, Fill = Soft(Color.FromArgb(110, 255, 110, 150)) };
            Put(cheek, x, 16.4);
            face.Children.Add(cheek);
        }

        // Eyes: set into the face (a soft socket shadow), whites shaded top to bottom, and
        // pupils with a catchlight; they look about, and squash shut to blink.
        eyes = new Grid { Width = W, Height = H, RenderTransform = eyesOpen, RenderTransformOrigin = new Point(0.5, 0.43) };
        var eyeLayer = new Canvas();
        foreach (var (x, pupil) in new[] { (9.5, leftPupil), (17.5, rightPupil) })
        {
            var socket = new Ellipse { Width = 8, Height = 9, Fill = Soft(Color.FromArgb(90, 0, 0, 0)) };
            Put(socket, x - 0.5, 9);
            var whiteFill = new LinearGradientBrush { StartPoint = new Point(0.5, 0), EndPoint = new Point(0.5, 1) };
            whiteFill.GradientStops.Add(new GradientStop { Offset = 0, Color = Color.FromArgb(255, 214, 218, 228) });
            whiteFill.GradientStops.Add(new GradientStop { Offset = 0.45, Color = Color.FromArgb(255, 255, 255, 255) });
            whiteFill.GradientStops.Add(new GradientStop { Offset = 1, Color = Color.FromArgb(255, 238, 240, 246) });
            var white = new Ellipse { Width = 7, Height = 8, Fill = whiteFill };
            Put(white, x, 8.5);
            var pupilParts = new Canvas { RenderTransform = pupil };
            var dot = new Ellipse { Width = 3.8, Height = 4.4, Fill = new SolidColorBrush(Color.FromArgb(255, 12, 12, 16)) };
            Put(dot, x + 1.6, 10.3);
            var catchlight = new Ellipse { Width = 1.4, Height = 1.4, Fill = new SolidColorBrush(Color.FromArgb(255, 255, 255, 255)) };
            Put(catchlight, x + 2.1, 10.8);
            pupilParts.Children.Add(dot);
            pupilParts.Children.Add(catchlight);
            eyeLayer.Children.Add(socket);
            eyeLayer.Children.Add(white);
            eyeLayer.Children.Add(pupilParts);
        }
        eyes.Children.Add(eyeLayer);
        face.Children.Add(eyes);

        // Asleep: closed eyes, two little curves.
        shut = new Canvas { Visibility = Visibility.Collapsed };
        foreach (double x in new[] { 9.5, 17.5 })
        {
            var figure = new PathFigure { StartPoint = new Point(0, 0) };
            figure.Segments.Add(new QuadraticBezierSegment { Point1 = new Point(3.5, 2.6), Point2 = new Point(7, 0) });
            var geometry = new PathGeometry();
            geometry.Figures.Add(figure);
            var curve = new Microsoft.UI.Xaml.Shapes.Path { Data = geometry, Stroke = new SolidColorBrush(Color.FromArgb(255, 15, 15, 18)), StrokeThickness = 1.4, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round };
            Put(curve, x, 12.5);
            shut.Children.Add(curve);
        }
        face.Children.Add(shut);

        // The mouth: opens when it sings.
        var mouth = new Ellipse { Width = 4.4, Height = 2.4, Fill = new SolidColorBrush(Color.FromArgb(255, 40, 10, 22)), RenderTransform = mouthOpen, RenderTransformOrigin = new Point(0.5, 0.2) };
        Put(mouth, 14.8, 18.4);
        face.Children.Add(mouth);
        creature.Children.Add(face);

        // ----- things to wear (only the chosen one shows) -----
        var dark = new SolidColorBrush(Color.FromArgb(255, 78, 78, 88)); // graphite: still shows on the black notch
        var lime = new SolidColorBrush(Color.FromArgb(255, 200, 255, 62));

        // Headphones: a band over the top and two cups, lime pads.
        var phones = new Canvas();
        var bandFigure = new PathFigure { StartPoint = new Point(5.5, 13) };
        bandFigure.Segments.Add(new BezierSegment { Point1 = new Point(5.5, 0.5), Point2 = new Point(28.5, 0.5), Point3 = new Point(28.5, 13) });
        var bandGeometry = new PathGeometry();
        bandGeometry.Figures.Add(bandFigure);
        phones.Children.Add(new Microsoft.UI.Xaml.Shapes.Path { Data = bandGeometry, Stroke = dark, StrokeThickness = 2.2, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round });
        foreach (double x in new[] { 2.4, 26.8 })
        {
            var cup = new Ellipse { Width = 4.8, Height = 7.6, Fill = dark, Stroke = new SolidColorBrush(Color.FromArgb(255, 120, 120, 132)), StrokeThickness = 0.6 };
            Put(cup, x, 9.8);
            var pad = new Ellipse { Width = 1.8, Height = 4, Fill = lime };
            Put(pad, x + (x < 10 ? 2.4 : 0.6), 11.6);
            phones.Children.Add(cup);
            phones.Children.Add(pad);
        }

        // A party hat, a little tipped, with a pompom.
        var hat = new Canvas { RenderTransform = new RotateTransform { Angle = 12, CenterX = 17, CenterY = 7 } };
        var hatFill = new LinearGradientBrush { StartPoint = new Point(0, 1), EndPoint = new Point(1, 0) };
        hatFill.GradientStops.Add(new GradientStop { Offset = 0, Color = Color.FromArgb(255, 255, 95, 160) });
        hatFill.GradientStops.Add(new GradientStop { Offset = 1, Color = Color.FromArgb(255, 255, 190, 70) });
        hat.Children.Add(new Polygon { Points = new PointCollection { new Point(12.6, 7.4), new Point(21.4, 7.4), new Point(17, -4.2) }, Fill = hatFill });
        var stripe = new Polygon { Points = new PointCollection { new Point(14.2, 3.4), new Point(19.8, 3.4), new Point(19.1, 1.6), new Point(14.9, 1.6) }, Fill = new SolidColorBrush(Color.FromArgb(150, 255, 255, 255)) };
        hat.Children.Add(stripe);
        var pompom = new Ellipse { Width = 3.4, Height = 3.4, Fill = new SolidColorBrush(Color.FromArgb(255, 255, 255, 255)) };
        Put(pompom, 15.3, -5.8);
        hat.Children.Add(pompom);

        // A crown: gold, three points, a little red gem.
        var crown = new Canvas();
        var gold = new LinearGradientBrush { StartPoint = new Point(0.5, 0), EndPoint = new Point(0.5, 1) };
        gold.GradientStops.Add(new GradientStop { Offset = 0, Color = Color.FromArgb(255, 255, 233, 140) });
        gold.GradientStops.Add(new GradientStop { Offset = 1, Color = Color.FromArgb(255, 224, 166, 40) });
        crown.Children.Add(new Polygon
        {
            Points = new PointCollection { new Point(11, 7.4), new Point(11, 2.4), new Point(13.8, 4.8), new Point(17, 0.4), new Point(20.2, 4.8), new Point(23, 2.4), new Point(23, 7.4) },
            Fill = gold,
            Stroke = new SolidColorBrush(Color.FromArgb(255, 184, 134, 31)),
            StrokeThickness = 0.4,
        });
        var gem = new Ellipse { Width = 1.8, Height = 1.8, Fill = new SolidColorBrush(Color.FromArgb(255, 255, 77, 109)) };
        Put(gem, 16.1, 4);
        crown.Children.Add(gem);

        // A bow on top, to one side.
        var bow = new Canvas();
        var bowFill = new SolidColorBrush(Color.FromArgb(255, 255, 95, 143));
        bow.Children.Add(new Polygon { Points = new PointCollection { new Point(22, 5.4), new Point(18.4, 2.6), new Point(18.4, 8) }, Fill = bowFill });
        bow.Children.Add(new Polygon { Points = new PointCollection { new Point(22, 5.4), new Point(25.6, 2.6), new Point(25.6, 8) }, Fill = bowFill });
        var knot = new Ellipse { Width = 2.6, Height = 2.6, Fill = new SolidColorBrush(Color.FromArgb(255, 220, 60, 115)) };
        Put(knot, 20.7, 4.1);
        bow.Children.Add(knot);

        // Sunglasses: on the face, so they turn with it.
        var shades = new Canvas();
        var lens = new SolidColorBrush(Color.FromArgb(255, 8, 8, 10));
        foreach (double x in new[] { 8.6, 17 })
        {
            var glass = new Microsoft.UI.Xaml.Shapes.Rectangle { Width = 8.4, Height = 6.2, RadiusX = 2.4, RadiusY = 2.4, Fill = lens, Stroke = new SolidColorBrush(Color.FromArgb(255, 48, 48, 56)), StrokeThickness = 0.5 };
            Put(glass, x, 9.2);
            var glare = new Microsoft.UI.Xaml.Shapes.Rectangle { Width = 2.6, Height = 0.9, RadiusX = 0.45, RadiusY = 0.45, Fill = new SolidColorBrush(Color.FromArgb(170, 255, 255, 255)), RenderTransform = new RotateTransform { Angle = -20 } };
            Put(glare, x + 1.4, 10.6);
            shades.Children.Add(glass);
            shades.Children.Add(glare);
        }
        var bridge = new Microsoft.UI.Xaml.Shapes.Rectangle { Width = 1.4, Height = 0.9, Fill = lens };
        Put(bridge, 16.1, 11);
        shades.Children.Add(bridge);
        face.Children.Add(shades);

        foreach (var (kind, part) in new (PetAccessory, UIElement)[] { (PetAccessory.Headphones, phones), (PetAccessory.PartyHat, hat), (PetAccessory.Crown, crown), (PetAccessory.Bow, bow) })
            creature.Children.Add(part);
        wear = new Dictionary<PetAccessory, UIElement>
        {
            [PetAccessory.Headphones] = phones,
            [PetAccessory.PartyHat] = hat,
            [PetAccessory.Crown] = crown,
            [PetAccessory.Bow] = bow,
            [PetAccessory.Sunglasses] = shades,
        };
        Dress("album", PetAccessory.None);

        // Happy eyes, ^ ^, for celebrating and stretching.
        happy = new Canvas { Visibility = Visibility.Collapsed };
        foreach (double x in new[] { 9.5, 17.5 })
        {
            var figure = new PathFigure { StartPoint = new Point(0, 2.6) };
            figure.Segments.Add(new QuadraticBezierSegment { Point1 = new Point(3.5, -1.8), Point2 = new Point(7, 2.6) });
            var geometry = new PathGeometry();
            geometry.Figures.Add(figure);
            var arc = new Microsoft.UI.Xaml.Shapes.Path { Data = geometry, Stroke = new SolidColorBrush(Color.FromArgb(255, 15, 15, 18)), StrokeThickness = 1.5, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round };
            Put(arc, x, 10.5);
            happy.Children.Add(arc);
        }
        face.Children.Add(happy);
        Children.Add(creature);

        // Confetti for a timer that ends.
        confetti = new Canvas { IsHitTestVisible = false };
        var confettiColors = new[] { Color.FromArgb(255, 200, 255, 62), Color.FromArgb(255, 255, 95, 143), Color.FromArgb(255, 127, 178, 255), Color.FromArgb(255, 255, 209, 102), Color.FromArgb(255, 167, 139, 250) };
        bits = new (Microsoft.UI.Xaml.Shapes.Rectangle, double, double, double)[12];
        for (int i = 0; i < bits.Length; i++)
        {
            var bit = new Microsoft.UI.Xaml.Shapes.Rectangle { Width = 1.8, Height = 2.6, Fill = new SolidColorBrush(confettiColors[i % confettiColors.Length]), Opacity = 0, RenderTransform = new CompositeTransform() };
            confetti.Children.Add(bit);
            double angle = -Math.PI / 2 + (i - bits.Length / 2.0 + 0.5) / bits.Length * 2.4; // a fan, upwards
            double speed = 16 + random.NextDouble() * 10;
            bits[i] = (bit, Math.Cos(angle) * speed, Math.Sin(angle) * speed, random.NextDouble() * 720 - 360);
        }
        Children.Add(confetti);

        // Hearts when it's patted, floating up.
        hearts = new TextBlock[3];
        var heartLayer = new Canvas { IsHitTestVisible = false };
        for (int i = 0; i < hearts.Length; i++)
        {
            hearts[i] = new TextBlock { Text = "\u2665", FontSize = 6 + i, Foreground = new SolidColorBrush(Color.FromArgb(255, 255, 95, 143)), Opacity = 0, RenderTransform = new TranslateTransform() };
            Put(hearts[i], 22 + i * 2.5, 4);
            heartLayer.Children.Add(hearts[i]);
        }
        Children.Add(heartLayer);

        // A cookie at its mouth when it's fed, getting smaller bite by bite.
        var cookieFill = new RadialGradientBrush();
        cookieFill.GradientStops.Add(new GradientStop { Offset = 0, Color = Color.FromArgb(255, 230, 180, 110) });
        cookieFill.GradientStops.Add(new GradientStop { Offset = 1, Color = Color.FromArgb(255, 170, 110, 50) });
        cookie = new Ellipse { Width = 6, Height = 6, Fill = cookieFill, Opacity = 0, RenderTransform = cookieSize, RenderTransformOrigin = new Point(0.5, 0.5) };
        Put(cookie, 19.5, 16.5);
        creature.Children.Add(cookie);
        Shade(ownColor ?? Theme.Accent.Color);

        // Z's, floating up while it sleeps.
        var zLayer = new Canvas();
        zs = new TextBlock[2];
        for (int i = 0; i < zs.Length; i++)
        {
            zs[i] = new TextBlock { Text = "z", FontSize = 7 + i * 2, FontWeight = Microsoft.UI.Text.FontWeights.Bold, Foreground = Theme.White, RenderTransform = new TranslateTransform(), Opacity = 0 };
            Put(zs[i], 27, 6);
            zLayer.Children.Add(zs[i]);
        }
        Children.Add(zLayer);

        loop.Tick += Frame;
        Loaded += (_, _) => { if (enabled) loop.Start(); };
        Unloaded += (_, _) => loop.Stop();
    }

    private static void Put(UIElement e, double x, double y)
    {
        Canvas.SetLeft(e, x);
        Canvas.SetTop(e, y);
    }

    /// <summary>A colour in the middle fading to nothing at the edge.</summary>
    private static RadialGradientBrush Soft(Color c)
    {
        var b = new RadialGradientBrush();
        b.GradientStops.Add(new GradientStop { Offset = 0, Color = c });
        b.GradientStops.Add(new GradientStop { Offset = 0.55, Color = Color.FromArgb((byte)(c.A * 0.55), c.R, c.G, c.B) });
        b.GradientStops.Add(new GradientStop { Offset = 1, Color = Color.FromArgb(0, c.R, c.G, c.B) });
        return b;
    }

    private static Color Mix(Color a, Color b, double t, byte alpha = 255) => Color.FromArgb(alpha,
        (byte)(a.R + (b.R - a.R) * t), (byte)(a.G + (b.G - a.G) * t), (byte)(a.B + (b.B - a.B) * t));

    /// <summary>Shades the body for the album's colour (redone only when it changes).</summary>
    private void Shade(Color c)
    {
        if (c == shadedFor) return;
        shadedFor = c;
        var white = Color.FromArgb(255, 255, 255, 255);
        var black = Color.FromArgb(255, 0, 0, 0);
        bodyFill.GradientStops.Clear();
        bodyFill.GradientStops.Add(new GradientStop { Offset = 0, Color = Mix(c, white, 0.5) });
        bodyFill.GradientStops.Add(new GradientStop { Offset = 0.4, Color = c });
        bodyFill.GradientStops.Add(new GradientStop { Offset = 0.82, Color = Mix(c, black, 0.42) });
        bodyFill.GradientStops.Add(new GradientStop { Offset = 1, Color = Mix(c, black, 0.62) });
        rimFill.GradientStops.Clear();
        rimFill.GradientStops.Add(new GradientStop { Offset = 0, Color = Mix(c, white, 0.35, 110) });
        rimFill.GradientStops.Add(new GradientStop { Offset = 1, Color = Mix(c, white, 0.35, 0) });
        glowFill.GradientStops.Clear();
        glowFill.GradientStops.Add(new GradientStop { Offset = 0, Color = Mix(c, white, 0.2, 120) });
        glowFill.GradientStops.Add(new GradientStop { Offset = 0.6, Color = Mix(c, white, 0.2, 40) });
        glowFill.GradientStops.Add(new GradientStop { Offset = 1, Color = Mix(c, white, 0.2, 0) });
    }

    /// <summary>The "take a break" stretch every 50 minutes (the setting).</summary>
    public bool BreakReminders { get; set; } = true;

    /// <summary>Fifty minutes at the PC: it's stretching; the notch can say why.</summary>
    public event Action? BreakDue;

    /// <summary>A timer ended: a spin, two big hops and confetti.</summary>
    public void Celebrate() { Wake(); celebrateAt = clock.Elapsed.TotalSeconds; }

    /// <summary>What it's up to, in a few words (the Pet tab shows it).</summary>
    public string Mood { get; private set; } = "Hanging out";

    /// <summary>Put down for a nap (until woken, or something happens).</summary>
    public bool Napping => napForced;

    /// <summary>Dances for a while, music or not.</summary>
    public void Dance(double seconds = 5) { Wake(); danceUntil = clock.Elapsed.TotalSeconds + seconds; }

    /// <summary>Patted: happy eyes and hearts.</summary>
    public void Pat() { Wake(); patAt = clock.Elapsed.TotalSeconds; }

    /// <summary>Fed: it munches a cookie, then looks pleased.</summary>
    public void Feed() { Wake(); feedAt = clock.Elapsed.TotalSeconds; }

    /// <summary>Down for a nap: eyes shut, z's, until woken.</summary>
    public void Nap() => napForced = true;

    /// <summary>Awake again (a surprised little hop if it was napping).</summary>
    public void Wake()
    {
        double now = clock.Elapsed.TotalSeconds;
        if (napForced) surpriseAt = now;
        napForced = false;
        lastActive = now;
    }

    /// <summary>An alarm: it jumps awake and shakes for a few seconds.</summary>
    public void Ring(double seconds = 5)
    {
        double now = clock.Elapsed.TotalSeconds;
        ringUntil = now + seconds;
        surpriseAt = now;
        lastActive = now;
    }

    /// <summary>A stretch and a yawn (also what the break reminder does).</summary>
    public void Stretch() { Wake(); stretchAt = clock.Elapsed.TotalSeconds; }

    /// <summary>
    /// Its colour ("album", or a hex colour like "C8FF3E") and what it wears.
    /// </summary>
    public void Dress(string color, PetAccessory accessory)
    {
        ownColor = ParseColor(color);
        wearing = accessory;
        foreach (var (kind, part) in wear) part.Visibility = kind == accessory ? Visibility.Visible : Visibility.Collapsed;
        Shade(ownColor ?? Theme.Accent.Color);
    }

    private static Color? ParseColor(string text)
    {
        string hex = text.Trim().TrimStart('#');
        if (hex.Length != 6 || !uint.TryParse(hex, System.Globalization.NumberStyles.HexNumber, null, out uint v)) return null;
        return Color.FromArgb(255, (byte)(v >> 16), (byte)(v >> 8), (byte)v);
    }

    /// <summary>The Notch pet setting.</summary>
    public bool Enabled
    {
        get => enabled;
        set
        {
            enabled = value;
            Visibility = value ? Visibility.Visible : Visibility.Collapsed;
            if (value) loop.Start(); else loop.Stop();
        }
    }

    /// <summary>What's playing (null: nothing). A new song makes it jump.</summary>
    public void SetMusic(Media.NowPlaying? np)
    {
        double now = clock.Elapsed.TotalSeconds;
        string key = np == null ? "" : np.Artist + "\n" + np.Title;
        if (np != null && key != song && hasSong) surpriseAt = now;
        song = key;
        hasSong = np != null;
        playing = np?.IsPlaying == true;
        if (np != null) lastMusic = now;
    }

    [StructLayout(LayoutKind.Sequential)] private struct CursorPoint { public int X, Y; }
    [DllImport("user32.dll")] private static extern bool GetCursorPos(out CursorPoint point);
    [StructLayout(LayoutKind.Sequential)] private struct LastInput { public uint Size; public uint Time; }
    [DllImport("user32.dll")] private static extern bool GetLastInputInfo(ref LastInput info);
    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int key);

    /// <summary>How many keys went down since the last frame (counted, never which).</summary>
    private int NewKeyPresses()
    {
        int pressed = 0;
        for (int k = 0x08; k <= 0xFE; k++)
        {
            if (k is 0x10 or 0x11 or 0x12) continue; // Shift / Ctrl / Alt also report as left and right
            bool down = (GetAsyncKeyState(k) & 0x8000) != 0;
            if (down && !keyWasDown[k]) pressed++;
            keyWasDown[k] = down;
        }
        return pressed;
    }

    /// <summary>Fifty minutes of use without a five-minute pause: time for a stretch.</summary>
    private void CheckBreak(double now)
    {
        if (!BreakReminders) { activeSince = -1; return; }
        var info = new LastInput { Size = (uint)Marshal.SizeOf<LastInput>() };
        if (!GetLastInputInfo(ref info)) return;
        double idle = unchecked((uint)Environment.TickCount - info.Time) / 1000.0;
        if (activeSince < 0 || idle > PauseCounts.TotalSeconds) activeSince = now;
        else if (now - activeSince > BreakAfter.TotalSeconds)
        {
            activeSince = now;
            stretchAt = now;
            BreakDue?.Invoke();
        }
    }

    /// <summary>How loud the speakers are right now, 0…1 (the level only).</summary>
    private double Loudness(double now)
    {
        try
        {
            if (speakers == null || now - speakersAt > 5) // the default output can change
            {
                speakersAt = now;
                devices ??= new MMDeviceEnumerator();
                speakers?.Dispose();
                speakers = devices.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
            }
            return speakers.AudioMeterInformation.MasterPeakValue;
        }
        catch
        {
            speakers = null;
            return 0;
        }
    }

    private void Frame()
    {
        double now = clock.Elapsed.TotalSeconds;
        double dt = now - lastFrame;
        if (dt < 1 / 30.0) return; // about 30 frames a second is plenty
        lastFrame = now;
        Shade(ownColor ?? Theme.Accent.Color); // a new album, a new colour (unless it has its own)
        if (playing) lastMusic = now;

        // ----- you, typing: count key presses over the last two seconds -----
        int keys = NewKeyPresses();
        for (int i = 0; i < keys; i++) keyTimes.Enqueue(now);
        if (keys > 0) { lastKeyAt = now; nodAt = now; lastActive = now; }
        while (keyTimes.Count > 0 && now - keyTimes.Peek() > 2) keyTimes.Dequeue();
        bool typing = now - lastKeyAt < 1.0 && keyTimes.Count >= 5; // about 2.5 keys a second or faster
        CheckBreak(now);

        bool celebrating = now - celebrateAt < 1.4;
        bool dancing = now < danceUntil;
        bool patting = now - patAt < 1.2;
        bool feeding = now - feedAt < 1.4;
        bool ringing = now < ringUntil;
        bool stretching = now - stretchAt < 2.4;
        if (celebrating || ringing || stretching || dancing || patting || feeding) lastActive = now;
        if (ringing) napForced = false; // an alarm wakes it
        bool asleep = napForced || (!playing && !dancing && !typing && now - Math.Max(lastMusic, lastActive) > SleepAfter.TotalSeconds);
        Mood = asleep ? (napForced ? "Napping" : "Asleep") : celebrating ? "Celebrating!" : patting ? "Loves that" : feeding ? "Munching"
            : dancing ? "Dancing" : ringing ? "Up! Up!" : stretching ? "Stretching" : playing ? "Listening to the music" : typing ? "Watching you type" : "Hanging out";

        // ----- listening: hop on the beats, flinch at a sudden loud bit -----
        double sound = playing ? Loudness(now) : 0;
        level += (sound - level) * Math.Min(1, dt * 18);
        if (playing && level > 0.6 && level - average > 0.4 && now - flinchAt > 3) flinchAt = now;
        average += (level - average) * Math.Min(1, dt * 1.5);
        if (playing && level > average * 1.3 + 0.04 && now - hopAt > 0.3) hopAt = now;
        if (dancing && !playing && now - hopAt > 0.42) hopAt = now; // its own beat
        if (now - surpriseAt < 0.05) hopAt = now;
        bool flinching = now - flinchAt < 0.45;

        double hop = Math.Clamp((now - hopAt) / 0.3, 0, 1);
        bool surprised = now - surpriseAt < 0.6;
        double height = surprised ? 7 : 4.5;
        double lift = hop < 1 ? Math.Sin(hop * Math.PI) * height : 0;
        double land = hop is > 0.75 and < 1 ? Math.Sin((hop - 0.75) / 0.25 * Math.PI) : 0; // a little squash on landing
        double breathe = Math.Sin(now * (asleep ? 1.6 : 2.4)) * (asleep ? 0.045 : 0.02);

        // ----- the reactions, on top -----
        double spin = 0, jitter = 0, stretchY = 0, squash = 0;
        if (typing)
        {
            double nod = (now - nodAt) / 0.14;
            if (nod < 1) lift += Math.Sin(nod * Math.PI) * 1.6;
        }
        if (celebrating)
        {
            double c = (now - celebrateAt) / 1.4;
            lift = Math.Max(lift, Math.Sin(c * 2 % 1 * Math.PI) * 9);
            if (c < 0.5) { double e = c / 0.5; spin = (e < 0.5 ? 2 * e * e : 1 - Math.Pow(-2 * e + 2, 2) / 2) * 360; }
        }
        if (ringing)
        {
            jitter = Math.Sin(now * 55) * 1.2;
            lift = Math.Max(lift, Math.Abs(Math.Sin(now * 9)) * 3);
        }
        if (flinching)
        {
            double f = 1 - (now - flinchAt) / 0.45;
            squash = f;
            jitter += Math.Sin(now * 70) * 0.8 * f;
        }
        if (stretching) stretchY = Math.Sin((now - stretchAt) / 2.4 * Math.PI) * 0.32;

        body.TranslateY = -lift;
        body.TranslateX = jitter;
        // The contact shadow: smaller and lighter the higher it is; the glow stays.
        double up = Math.Clamp(lift / 7, 0, 1);
        contactScale.ScaleX = 1 - up * 0.45 + land * 0.12;
        contactScale.ScaleY = 1 - up * 0.35;
        contact.Opacity = 1 - up * 0.6;
        floorGlow.Opacity = 0.85 + level * 0.6;
        body.ScaleY = 1 + breathe - land * 0.14 + (hop < 0.75 && hop > 0 ? 0.06 : 0) + stretchY - squash * 0.18;
        body.ScaleX = 1 - breathe * 0.5 + land * 0.12 - stretchY * 0.35 + squash * 0.14;
        body.Rotation = spin + (playing && !celebrating ? Math.Sin(now * 3.1) * 5 * Math.Min(1, level * 2.5) : 0)
            + (dancing && !playing && !celebrating ? Math.Sin(now * 7.5) * 9 : 0);
        double yawn = stretching ? Math.Sin((now - stretchAt) / 2.4 * Math.PI) : 0;
        mouthOpen.ScaleY = feeding ? 0.6 + Math.Abs(Math.Sin(now * 14)) * 1.8 : ringing || surprised ? 1.8 : stretching ? 1 + yawn * 1.8 : celebrating ? 1.6 : playing ? 1 + Math.Min(1.6, level * 3) : 1;
        mouthOpen.ScaleX = surprised || ringing ? 0.8 : 1;

        // ----- eyes: asleep, happy, blinking, or looking about -----
        bool shaded = wearing == PetAccessory.Sunglasses; // the eyes are behind them
        bool joyful = (celebrating || stretching || patting || (feeding && now - feedAt > 0.9)) && !asleep;
        happy.Visibility = joyful && !shaded ? Visibility.Visible : Visibility.Collapsed;
        eyes.Visibility = asleep || shaded || joyful ? Visibility.Collapsed : Visibility.Visible;
        shut.Visibility = asleep && !shaded ? Visibility.Visible : Visibility.Collapsed;
        if (!asleep)
        {
            if (now > nextBlink) { blinkAt = now; nextBlink = now + 2.5 + random.NextDouble() * 4; }
            double blink = now - blinkAt;
            double open = blink < 0.14 ? 1 - Math.Sin(blink / 0.14 * Math.PI) * 0.9 : 1;
            bool wide = surprised || ringing;
            eyesOpen.ScaleY = open * (wide ? 1.2 : 1) * (flinching ? 0.3 : 1);
            eyesOpen.ScaleX = wide ? 1.15 : 1;

            // Typing: it watches the keyboard. Otherwise the mouse, or a glance around now and then.
            double tx, ty;
            if (typing)
            {
                tx = Math.Sin(now * 2.2) * 0.25;
                ty = 1;
            }
            else if (GetCursorPos(out var cursor) && ScreenCenterX > 0)
            {
                tx = Math.Clamp((cursor.X - ScreenCenterX) / 450.0, -1, 1);
                ty = Math.Clamp((cursor.Y - ScreenTop - 30) / 500.0, -0.3, 1);
            }
            else
            {
                if (now > wanderAt) { wanderX = random.NextDouble() * 2 - 1; wanderAt = now + 1.5 + random.NextDouble() * 2.5; }
                tx = wanderX;
                ty = 0.2;
            }
            lookX += (tx - lookX) * Math.Min(1, dt * 8);
            lookY += (ty - lookY) * Math.Min(1, dt * 8);
            leftPupil.X = rightPupil.X = lookX * 1.5;
            leftPupil.Y = rightPupil.Y = lookY * 1.3;
            // The head turns a little: the face moves with the look, the shine against it.
            faceShift.X = lookX * 1.6;
            faceShift.Y = lookY * 0.7;
            shineShift.X = -lookX * 0.9;
            shineShift.Y = -lookY * 0.4;
        }

        // ----- z's while asleep -----
        for (int i = 0; i < zs.Length; i++)
        {
            double phase = ((now * 0.5) + i * 0.5) % 1;
            var t = (TranslateTransform)zs[i].RenderTransform;
            t.X = phase * 4 + i * 2;
            t.Y = -phase * 9;
            zs[i].Opacity = asleep ? Math.Sin(phase * Math.PI) * 0.85 : 0;
        }

        // ----- hearts when patted, a cookie when fed -----
        for (int i = 0; i < hearts.Length; i++)
        {
            double phase = (now - patAt) / 1.2 - i * 0.15;
            var move = (TranslateTransform)hearts[i].RenderTransform;
            move.X = Math.Sin(phase * 6 + i) * 1.5;
            move.Y = -phase * 12;
            hearts[i].Opacity = phase is > 0 and < 1 ? Math.Sin(phase * Math.PI) : 0;
        }
        double bite = (now - feedAt) / 1.4;
        cookie.Opacity = feeding ? 1 : 0;
        cookieSize.ScaleX = cookieSize.ScaleY = feeding ? Math.Max(0.15, 1 - Math.Floor(bite * 4) * 0.25) : 1;

        // ----- confetti: a fan of bits, falling and fading -----
        double age = now - celebrateAt;
        foreach (var (bit, vx, vy, turn) in bits)
        {
            if (age >= 1.4) { bit.Opacity = 0; continue; }
            Canvas.SetLeft(bit, 16 + vx * age);
            Canvas.SetTop(bit, 6 + vy * age + 26 * age * age);
            ((CompositeTransform)bit.RenderTransform).Rotation = turn * age;
            bit.Opacity = 1 - age / 1.4;
        }
    }
}
