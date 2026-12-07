using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Windows.Foundation;
using Windows.UI;

namespace NotchWave.Desktop;

/// <summary>
/// Swirl: every word has a ring of its own, in 3D, leaning out of the screen towards you
/// like a hoop: its near edge low and big, its far edge high and small. The word is written
/// round the ring's face, like the writing round a record, with the tops of the letters
/// towards its middle, so the word at the front stands upright. As the word is sung its ring
/// flies in from far behind, almost facing you and rolled to its own angle; it spins and
/// tips back as it comes forward, and settles with the word at the front, in the middle of
/// the screen. When the next word comes, the ring rushes on past you and fades while the
/// next one flies in.
///
/// Letters are squashed the way the ring's face is seen at that point, and the far side is
/// dimmer. The words take the album's colours, each a gradient from one of its colours to
/// the next. Each ring is a very thin line, blurred almost away: mostly a faint haze of
/// another album colour, with only a hint of a line at its heart.
/// Every frame comes from the playback position alone.
/// </summary>
internal sealed class SwirlScene : LyricScene
{
    private sealed class Letter
    {
        public required TextBlock Text;
        public required CompositeTransform Move;
        public double Angle; // where it sits around the ring, radians (0 = facing you)
        public double W, H;
    }

    private sealed class Ring
    {
        public readonly List<Letter> Letters = new();
        public required Polyline[] Lines; // the ring: wide faint strokes round a barely-there core
        public double Radius;
        public double Start, Next;       // when its word is sung, and when the next word comes
        public double SpinFrom;          // radians it spins through on the way in
        public double RollFrom, PitchFrom;
    }

    private const double Arrive = 0.7;   // seconds for a ring to fly in and settle
    private const double Depart = 0.45;  // seconds for it to rush past
    private const int LinePoints = 72;
    private const double PitchRest = 1.2; // how far the settled ring leans towards you, radians (about 69°; 90° would face you)

    private readonly List<Ring> rings = new();
    private readonly double focal;
    private readonly Point centre;

    public SwirlScene(LineInfo line, Size area, LyricsLook look) : base(line, area, look)
    {
        string[] tokens = Typo.Words(line.Text);
        if (tokens.Length == 0) return;
        var timing = Typo.Timing(line, tokens);
        focal = area.Width;
        centre = new Point(area.Width / 2, area.Height / 2);
        var random = new Random(line.Seed ^ 0x47d3);
        double size = area.Height * 0.13;
        var stage = new Canvas { IsHitTestVisible = false };

        for (int i = 0; i < tokens.Length; i++)
        {
            var glyphs = Split(tokens[i]);
            // The album's colours: each word a gradient from one of them to the next.
            var palette = look.Colors;
            Color from = palette[i % palette.Count], to = palette[(i + 1) % palette.Count];
            var blocks = glyphs.Select((g, k) => Typo.Block(g, size, Typo.Display, FontWeights.Bold,
                Mix(from, to, glyphs.Length > 1 ? k / (double)(glyphs.Length - 1) : 0))).ToList();
            double wordW = blocks.Sum(b => b.DesiredSize.Width);
            // Big enough that the settled word reads nearly flat, never past half the screen.
            double radius = Math.Max(wordW * 0.85, area.Width * 0.2);
            if (wordW / radius > Math.PI * 1.3) radius = wordW / (Math.PI * 1.3);


            // The ring: very thin and blurred almost away — wide, very faint strokes round a
            // hairline core, widest first.
            Color ringColor = palette[(i + 2) % palette.Count];
            double hair = Math.Max(0.8, size * 0.008);
            var ringLines = new[] { (16.0, 5), (9.0, 8), (4.5, 12), (2.0, 18), (1.0, 34) }.Select(w => new Polyline
            {
                Stroke = new SolidColorBrush(Typo.WithAlpha(ringColor, (byte)w.Item2)),
                StrokeThickness = hair * w.Item1,
                StrokeLineJoin = PenLineJoin.Round,
                IsHitTestVisible = false,
            }).ToArray();
            foreach (var stroke in ringLines) stage.Children.Add(stroke);

            var ring = new Ring
            {
                Lines = ringLines,
                Radius = radius,
                Start = line.RevealAll ? -1 : timing.Start[i],
                Next = i + 1 < tokens.Length && !line.RevealAll ? timing.Start[i + 1] : double.PositiveInfinity,
                SpinFrom = Math.PI * (1.1 + random.NextDouble() * 0.8) * (random.Next(2) == 0 ? 1 : -1),
                RollFrom = (random.NextDouble() - 0.5) * 2 * 1.1,       // up to about ±63°
                PitchFrom = 1.42 + random.NextDouble() * 0.12,          // arrives almost facing you (81–88°)
            };
            double at = -wordW / 2;
            foreach (var b in blocks)
            {
                double w = b.DesiredSize.Width;
                var move = new CompositeTransform();
                b.RenderTransform = move;
                b.RenderTransformOrigin = new Point(0.5, 0.5);
                stage.Children.Add(b);
                ring.Letters.Add(new Letter { Text = b, Move = move, Angle = (at + w / 2) / radius, W = w, H = b.DesiredSize.Height });
                at += w;
            }
            rings.Add(ring);
        }
        Children.Add(stage);
        Update(line.Start);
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

    /// <summary>
    /// A point on a ring, <paramref name="a"/> radians round from the front, after the ring
    /// is spun, tipped and rolled and set <paramref name="depth"/> from the viewer: screen
    /// position, scale, and how much it faces you (1 front, -1 back).
    /// </summary>
    private (double X, double Y, double Scale, double Facing) Project(double a, double radius, double pitch, double roll, double depth)
    {
        double x = radius * Math.Sin(a);
        double z = radius * Math.Cos(a);           // towards the viewer
        double y = z * Math.Sin(pitch);            // tipped: the front dips, so you see it from above
        z *= Math.Cos(pitch);
        double rx = x * Math.Cos(roll) - y * Math.Sin(roll);
        double ry = x * Math.Sin(roll) + y * Math.Cos(roll);
        double distance = Math.Max(focal * 0.2, depth - z);
        double scale = focal / distance;
        return (centre.X + rx * scale, centre.Y + ry * scale - radius * Math.Sin(pitch) * scale * 0.5, scale, Math.Cos(a));
    }

    public override void Update(TimeSpan position)
    {
        double into = Into(position);
        foreach (var ring in rings)
        {
            double a = ring.Start < 0 ? 1 : Math.Clamp((into - ring.Start) / Arrive, 0, 1);
            double l = Math.Clamp((into - ring.Next) / Depart, 0, 1);
            bool visible = (ring.Start < 0 || into >= ring.Start) && l < 1;
            var shown = visible ? Visibility.Visible : Visibility.Collapsed;
            foreach (var letter in ring.Letters) letter.Text.Visibility = shown;
            foreach (var stroke in ring.Lines) stroke.Visibility = shown;
            if (!visible) continue;

            double ea = Typo.EaseOutCubic(a);
            double el = l * l; // speeds up as it goes
            // Settled, the front of the ring is at the normal size; it starts far behind and ends past you.
            double rest = focal + ring.Radius * Math.Cos(PitchRest);
            double depth = rest + focal * 5 * (1 - ea) - rest * 0.55 * el;
            double spin = ring.SpinFrom * (1 - ea) - 0.9 * el;
            double roll = ring.RollFrom * (1 - ea);
            double pitch = PitchRest + (ring.PitchFrom - PitchRest) * (1 - ea);
            double fade = Math.Min(1, ea * 1.6) * (1 - el);

            // The ring itself.
            var outline = new Point[LinePoints + 1];
            for (int k = 0; k <= LinePoints; k++)
            {
                var o = Project(k * 2 * Math.PI / LinePoints, ring.Radius, pitch, roll, depth);
                outline[k] = new Point(o.X, o.Y);
            }
            foreach (var stroke in ring.Lines)
            {
                var points = new PointCollection(); // each line needs its own
                foreach (var pt in outline) points.Add(pt);
                stroke.Points = points;
                stroke.Opacity = fade;
            }

            // Its letters, lying on the ring's face: the baseline on the ring, the tops
            // towards the middle, each squashed the way the face is seen just there.
            foreach (var letter in ring.Letters)
            {
                double at = letter.Angle + spin;
                double inner = ring.Radius - letter.H * 0.45;            // the letter's middle
                double step = 0.01;
                var p = Project(at, inner, pitch, roll, depth);
                var q = Project(at + step, inner, pitch, roll, depth);    // along the ring
                var r = Project(at, inner - letter.H * 0.2, pitch, roll, depth); // towards its middle
                double along = Math.Atan2(q.Y - p.Y, q.X - p.X) * 180 / Math.PI;
                double wide = Math.Sqrt((q.X - p.X) * (q.X - p.X) + (q.Y - p.Y) * (q.Y - p.Y)) / (inner * step);
                double tall = Math.Sqrt((r.X - p.X) * (r.X - p.X) + (r.Y - p.Y) * (r.Y - p.Y)) / (letter.H * 0.2);

                Canvas.SetLeft(letter.Text, p.X - letter.W / 2);
                Canvas.SetTop(letter.Text, p.Y - letter.H / 2);
                letter.Move.ScaleX = Math.Max(0.05, wide);
                letter.Move.ScaleY = Math.Max(0.3, tall);               // never too flat to read
                letter.Move.Rotation = along;
                letter.Text.Opacity = fade * (p.Facing < 0 ? 0.5 : 1);  // the far side, dimmer
            }
        }
    }

    private static Color Mix(Color a, Color b, double t) => Color.FromArgb(
        (byte)(a.A + (b.A - a.A) * t), (byte)(a.R + (b.R - a.R) * t),
        (byte)(a.G + (b.G - a.G) * t), (byte)(a.B + (b.B - a.B) * t));
}
