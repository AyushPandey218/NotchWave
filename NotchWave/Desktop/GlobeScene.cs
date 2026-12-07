using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Windows.Foundation;
using Windows.UI;

namespace NotchWave.Desktop;

/// <summary>
/// Globe: a glass globe in the middle of the screen that turns in 3D, with the lyrics printed
/// on it. The lines run round it like one long spiral — each line carries on just after the
/// one before ends, one band lower — and every word has its own fixed place on the surface.
///
/// The globe itself turns to bring each word to the front as it's sung (spinning sideways,
/// with a gentle sway), and as each line starts the bands roll up so the new line is round
/// the middle. The far side shows through the glass: letters round the back are faint and
/// mirrored. The word being
/// sung is brighter and a little bigger.
///
/// It carries on through the song like Metro and String: the next line is already printed on
/// the globe, and the turning is smoothed (the word timings are known ahead), so it glides.
/// Everything is placed with real 3D sums and drawn flat. Every frame comes from the
/// playback position alone.
/// </summary>
internal sealed class GlobeScene : LyricScene, IContinuousScene
{
    private sealed class Word
    {
        public double U;      // its middle, along the spiral (base pixels)
        public double Start;  // song time (s) it's sung (∞ while not yet known)
        public double Known;  // song time (s) it was printed
    }

    private sealed class Letter
    {
        public required TextBlock Text;
        public required CompositeTransform Move;
        public required Word Word;
        public double U;      // its middle, along the spiral
        public double W, H;
    }

    private sealed class Band
    {
        public readonly List<Letter> Letters = new();
        public readonly List<Word> Words = new();
        public double Start;  // song time (s) the line starts (∞ while not yet known)
        public bool Gone;
    }

    private const double BandAngle = 0.4;    // radians between the lines' bands (about 23°)
    private const double Tilt = 0.3;         // the globe is seen from this far above (radians)
    private const double Roll = 0.7;         // seconds for the globe to tip to the next line
    private const double Smooth = 0.5, MinGlide = 0.15;

    private readonly List<Band> bands = new();
    private readonly List<Word> words = new();
    private readonly Canvas stage = new() { IsHitTestVisible = false };
    private readonly LyricsLook look;
    private readonly double radius, size, focal, space;
    private readonly Point centre;
    private double nextU, lastLineStart;
    private int pendingFrom = -1;
    private string pendingText = "";

    public GlobeScene(LineInfo line, Size area, LyricsLook look) : base(line, area, look)
    {
        this.look = look;
        centre = new Point(area.Width / 2, area.Height * 0.52);
        radius = Math.Min(area.Width, area.Height) * 0.42;
        size = radius * 0.13;
        focal = radius * 3.5;
        space = size * 0.32;

        // ----- the glass: lit from the upper left, brighter at the rim, a soft halo -----
        var glass = new RadialGradientBrush { GradientOrigin = new Point(0.32, 0.28), Center = new Point(0.45, 0.42), RadiusX = 0.62, RadiusY = 0.62 };
        glass.GradientStops.Add(new GradientStop { Offset = 0.0, Color = Typo.WithAlpha(look.Ink, 34) });
        glass.GradientStops.Add(new GradientStop { Offset = 0.55, Color = Typo.WithAlpha(look.Ink, 8) });
        glass.GradientStops.Add(new GradientStop { Offset = 0.88, Color = Typo.WithAlpha(look.Ink, 14) });
        glass.GradientStops.Add(new GradientStop { Offset = 1.0, Color = Typo.WithAlpha(look.Ink, 46) });
        var halo = new Ellipse
        {
            Width = radius * 2 + size * 0.6,
            Height = radius * 2 + size * 0.6,
            Stroke = new SolidColorBrush(Typo.WithAlpha(look.Colors[0], 55)),
            StrokeThickness = size * 0.35,
        };
        var ball = new Ellipse
        {
            Width = radius * 2,
            Height = radius * 2,
            Fill = glass,
            Stroke = new SolidColorBrush(Typo.WithAlpha(look.Ink, 120)),
            StrokeThickness = Math.Max(1.5, size * 0.04),
        };
        Place(halo, centre.X, centre.Y);
        Place(ball, centre.X, centre.Y);
        stage.Children.Add(halo);
        stage.Children.Add(ball);
        Children.Add(stage);

        AddLine(line);
        AddNext(line);
        Update(line.Start);
    }

    private static void Place(FrameworkElement e, double x, double y)
    {
        Canvas.SetLeft(e, x - e.Width / 2);
        Canvas.SetTop(e, y - e.Height / 2);
    }

    public bool Continue(LineInfo line)
    {
        if (line.Start.TotalSeconds <= lastLineStart) return false;
        if (pendingFrom >= 0)
        {
            if (line.Text != pendingText) return false; // a jump: start afresh
            Time(line, bands[pendingFrom]);
            pendingFrom = -1;
        }
        else
        {
            AddLine(line);
        }
        AddNext(line);
        return true;
    }

    private void AddLine(LineInfo line)
    {
        var band = Print(line.Text, line.Start.TotalSeconds);
        Time(line, band);
    }

    /// <summary>The next line, printed on the band below, untimed until it starts.</summary>
    private void AddNext(LineInfo line)
    {
        string? next = line.After != null ? line.After.FirstOrDefault() : line.Next;
        if (string.IsNullOrWhiteSpace(next)) return; // the end of the song
        pendingFrom = bands.Count;
        pendingText = next;
        var band = Print(next, line.Start.TotalSeconds);
        band.Start = line.End.TotalSeconds;
        if (band.Words.Count > 0) band.Words[0].Start = line.End.TotalSeconds; // the globe turns to it as this line ends
    }

    private void Time(LineInfo line, Band band)
    {
        lastLineStart = line.Start.TotalSeconds;
        band.Start = line.Start.TotalSeconds;
        string[] tokens = Typo.Words(line.Text);
        var timing = Typo.Timing(line, tokens);
        for (int i = 0; i < band.Words.Count && i < tokens.Length; i++)
            band.Words[i].Start = line.Start.TotalSeconds + (line.RevealAll ? 0 : timing.Start[i]);
    }

    /// <summary>Prints a line on the next band, carrying on round the globe from the last one.</summary>
    private Band Print(string text, double known)
    {
        var band = new Band { Start = double.PositiveInfinity };
        var face = new FontFamily("Bahnschrift SemiCondensed, Bahnschrift, Segoe UI");
        if (words.Count > 0) nextU += space * 4; // a little gap before a new line
        string[] tokens = Typo.Words(text);
        for (int i = 0; i < tokens.Length; i++)
        {
            if (i > 0) nextU += space;
            double wordStart = nextU;
            var word = new Word { Start = double.PositiveInfinity, Known = known };
            foreach (var glyph in Split(tokens[i]))
            {
                var t = Typo.Block(glyph, size, face, FontWeights.Bold, look.Ink);
                var move = new CompositeTransform();
                t.RenderTransform = move;
                t.RenderTransformOrigin = new Point(0.5, 0.5);
                double w = t.DesiredSize.Width;
                band.Letters.Add(new Letter { Text = t, Move = move, Word = word, U = nextU + w / 2, W = w, H = t.DesiredSize.Height });
                stage.Children.Add(t);
                nextU += w;
            }
            word.U = (wordStart + nextU) / 2;
            band.Words.Add(word);
            words.Add(word);
        }
        bands.Add(band);
        return band;
    }

    /// <summary>The word's letters, keeping Hindi syllables and emoji whole.</summary>
    private static string[] Split(string word)
    {
        var cuts = LyricText.RevealBoundaries(word);
        var parts = new string[cuts.Length];
        for (int i = 0; i < cuts.Length; i++)
        {
            int end = i + 1 < cuts.Length ? cuts[i + 1] : word.Length;
            parts[i] = word[cuts[i]..end];
        }
        return parts;
    }

    /// <summary>Which point of the spiral faces you at <paramref name="time"/>, word to word as they're sung.</summary>
    private double Front(double time)
    {
        double front = words[0].U;
        for (int k = 0; k + 1 < words.Count; k++)
        {
            double leave = Math.Max(words[k].Start, words[k + 1].Known);
            double arrive = Math.Max(words[k + 1].Start, leave + MinGlide);
            if (time < leave) break;
            if (time >= arrive) { front = words[k + 1].U; continue; }
            front = words[k].U + (words[k + 1].U - words[k].U) * (time - leave) / (arrive - leave);
            break;
        }
        return front;
    }

    // The globe's turn this frame: spun sideways, then tipped to bring a band to the middle.
    private double spinCos, spinSin, tipCos, tipSin;

    /// <summary>
    /// A point on the globe (longitude, latitude in its own frame), turned as the globe is
    /// now and seen from a little above in gentle perspective: screen position, scale, and how
    /// much it faces you (above 0 on the near side).
    /// </summary>
    private (double X, double Y, double Scale, double Facing) Project(double longitude, double latitude)
    {
        double x = Math.Cos(latitude) * Math.Sin(longitude);
        double y = Math.Sin(latitude);
        double z = Math.Cos(latitude) * Math.Cos(longitude);
        // Spin about the vertical axis…
        double x1 = x * spinCos - z * spinSin, z1 = x * spinSin + z * spinCos;
        // …tip about the horizontal one…
        double y2 = y * tipCos - z1 * tipSin, z2 = y * tipSin + z1 * tipCos;
        // …and look from a little above, so the bands curve.
        double y3 = y2 * Math.Cos(Tilt) + z2 * Math.Sin(Tilt), z3 = -y2 * Math.Sin(Tilt) + z2 * Math.Cos(Tilt);
        double scale = focal / (focal - z3 * radius);
        return (centre.X + x1 * radius * scale, centre.Y + y3 * radius * scale, scale, z3);
    }

    public override void Update(TimeSpan position)
    {
        if (words.Count == 0) return;
        double now = position.TotalSeconds;

        // How far the globe has spun: the word being sung comes to the front.
        double front = 0;
        for (int k = 0; k < 9; k++) front += Front(now + (k / 8.0 - 0.5) * Smooth);
        front /= 9;
        double spin = front / radius;
        spinCos = Math.Cos(spin);
        spinSin = Math.Sin(spin);

        // Which line is round the middle (the bands roll up to it), and a gentle sway of the globe.
        // (Tipping the whole globe a band per line would carry the words over the pole and
        // turn them backwards, so the bands move instead.)
        int current = 0;
        for (int j = 0; j < bands.Count; j++) if (now >= bands[j].Start) current = j;
        double rolled = current == 0 ? 0 : current - 1 + Typo.EaseOutCubic(Math.Clamp((now - bands[current].Start) / Roll, 0, 1));
        double tip = Math.Sin(now * 0.35) * 0.06;
        tipCos = Math.Cos(tip);
        tipSin = Math.Sin(tip);

        int singingWord = -1;
        for (int k = 0; k < words.Count; k++) if (now >= words[k].Start) singingWord = k;
        var singing = singingWord >= 0 ? words[singingWord] : null;

        for (int j = 0; j < bands.Count; j++)
        {
            var band = bands[j];
            if (band.Gone) continue;
            double slot = j - rolled; // 0 in the middle, -1 the line above, +1 below
            if (slot < -2.5)
            {
                foreach (var l in band.Letters) stage.Children.Remove(l.Text);
                band.Gone = true;
                continue;
            }
            double latitude = slot * BandAngle;
            double bandFade = Math.Abs(slot) <= 1 ? 1 - 0.5 * Math.Abs(slot) : Math.Max(0, 0.5 * (2.3 - Math.Abs(slot)) / 1.3);

            foreach (var l in band.Letters)
            {
                double longitude = l.U / radius;
                var p = Project(longitude, latitude);
                var q = Project(longitude + 0.01, latitude);
                var r = Project(longitude, latitude - 0.01);
                bool back = p.Facing < 0;
                double along = Math.Atan2(q.Y - p.Y, q.X - p.X) * 180 / Math.PI;
                // Squashed the way the surface is seen just there.
                double wide = Math.Sqrt((q.X - p.X) * (q.X - p.X) + (q.Y - p.Y) * (q.Y - p.Y)) / (0.01 * radius * Math.Cos(latitude));
                double tall = Math.Sqrt((r.X - p.X) * (r.X - p.X) + (r.Y - p.Y) * (r.Y - p.Y)) / (0.01 * radius);

                bool sung = l.Word == singing && j == current;
                double grow = sung ? 1.18 : 1;
                Canvas.SetLeft(l.Text, p.X - l.W / 2);
                Canvas.SetTop(l.Text, p.Y - l.H / 2);
                l.Move.ScaleX = Math.Max(0.05, wide) * grow * (back ? -1 : 1); // round the back: mirrored, as through glass
                l.Move.ScaleY = Math.Max(0.3, tall) * grow;
                l.Move.Rotation = back ? along - 180 : along;
                l.Move.TranslateY = sung ? -size * 0.12 : 0;

                double wordFade = j != current ? 1 : sung ? 1 : l.Word.Start <= now ? 0.75 : 0.55;
                double depthFade = back ? 0.14 * Math.Clamp(-p.Facing / 0.3, 0, 1) : Math.Clamp(p.Facing / 0.35, 0.15, 1);
                l.Text.Opacity = bandFade * wordFade * depthFade;
            }
        }
    }

}
