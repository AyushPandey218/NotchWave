using Microsoft.UI;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Windows.Foundation;
using Windows.UI;

namespace NotchWave.Desktop;

/// <summary>
/// Stars: every word is a star in a constellation. The word being sung shines —
/// a four-point sparkle with long rays, a soft glow and a ring — with the word
/// big beneath it. A thin line draws from the last star to the new one, and the path
/// doubles back across its own lines like a constellation figure. Older stars stay as
/// small sparkles with small names, so the whole line builds into one figure.
/// </summary>
internal sealed class StarsScene : LyricScene
{
    private sealed class Star
    {
        public required Canvas Group;
        public required CompositeTransform Body;   // sparkle, rays, glow
        public required Ellipse Ring;
        public required ScaleTransform RingScale;
        public required TextBlock Label;
        public required CompositeTransform LabelMove;
        public required Line Link;                // from the star before
        public Point At;
        public double Start;
    }

    private readonly List<Star> stars = new();
    private readonly TranslateTransform camera = new();
    private const double Pull = 0.35; // seconds to travel to the next star

    public StarsScene(LineInfo line, Size area, LyricsLook look) : base(line, area, look)
    {
        var tokens = Typo.Words(line.Text);
        if (tokens.Length == 0) return;
        var accent = look.Colors.Count > 0 ? look.Colors[0] : look.Ink;
        var rng = new Random(line.Seed);
        double textSize = area.Height * 0.09;
        var points = Constellation(tokens.Length, area, rng, look.Scatter);

        var world = new Canvas { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Width = 0, Height = 0, RenderTransform = camera };
        var links = new Canvas();   // lines go under the stars
        world.Children.Add(links);

        var timing = Typo.Timing(line, tokens);
        int index = 0;
        var line2 = new SolidColorBrush(Typo.WithAlpha(accent, 190));

        foreach (var token in tokens)
        {
            var here = points[index++];
            var group = new Canvas();
            Canvas.SetLeft(group, here.X);
            Canvas.SetTop(group, here.Y);

            // The sparkle: glow, two rays, the four-point star.
            var body = new CompositeTransform();
            var sparkle = new Canvas { RenderTransform = body };
            sparkle.Children.Add(At(new Ellipse
            {
                Width = 150,
                Height = 150,
                Fill = new RadialGradientBrush
                {
                    GradientStops =
                    {
                        new GradientStop { Color = Typo.WithAlpha(accent, 110), Offset = 0 },
                        new GradientStop { Color = Typo.WithAlpha(accent, 0), Offset = 1 },
                    },
                },
            }, -75, -75));
            sparkle.Children.Add(At(Ray(220, 2, accent, horizontal: true), -110, -1));
            sparkle.Children.Add(At(Ray(2, 220, accent, horizontal: false), -1, -110));
            const double s = 15, t = 3.6;
            sparkle.Children.Add(new Polygon
            {
                Points = new PointCollection { new Point(0, -s), new Point(t, -t), new Point(s, 0), new Point(t, t), new Point(0, s), new Point(-t, t), new Point(-s, 0), new Point(-t, -t) },
                Fill = new SolidColorBrush(Mix(accent, Colors.White, 0.35)),
            });
            group.Children.Add(sparkle);

            // The ring around the shining star.
            var ringScale = new ScaleTransform { CenterX = 48, CenterY = 48 };
            var ring = new Ellipse { Width = 96, Height = 96, Stroke = new SolidColorBrush(Typo.WithAlpha(accent, 170)), StrokeThickness = 2, RenderTransform = ringScale };
            group.Children.Add(At(ring, -48, -48));

            // The word, under its star.
            var label = Typo.Block(token, textSize, Typo.Display, FontWeights.Bold, accent);
            label.IsColorFontEnabled = false;
            var labelMove = new CompositeTransform();
            label.RenderTransform = labelMove;
            label.RenderTransformOrigin = new Point(0.5, 0);
            group.Children.Add(At(label, -label.DesiredSize.Width / 2, 34));

            // The line from the previous star.
            var link = new Line { Stroke = line2, StrokeThickness = 1.4, X1 = here.X, Y1 = here.Y, X2 = here.X, Y2 = here.Y };
            links.Children.Add(link);

            world.Children.Add(group);
            stars.Add(new Star
            {
                Group = group,
                Body = body,
                Ring = ring,
                RingScale = ringScale,
                Label = label,
                LabelMove = labelMove,
                Link = link,
                At = here,
                Start = timing.Start[index - 1], // index already moved on to the next star
            });

        }
        Children.Add(world);
        Update(line.Start);
    }

    public override void Update(TimeSpan position)
    {
        if (stars.Count == 0) return;
        double time = Into(position);
        double focus = Focus(time);
        double twinkle = Math.Sin(time * 5) * 0.06;

        // Pan so the shining star sits a little above the middle.
        int k = Math.Clamp((int)Math.Floor(focus), 0, stars.Count - 1);
        int n = Math.Min(stars.Count - 1, k + 1);
        double frac = Math.Clamp(focus - k, 0, 1);
        double cx = stars[k].At.X + (stars[n].At.X - stars[k].At.X) * frac;
        double cy = stars[k].At.Y + (stars[n].At.Y - stars[k].At.Y) * frac;
        camera.X = -cx * 0.18;
        camera.Y = -cy * 0.18;

        for (int i = 0; i < stars.Count; i++)
        {
            var st = stars[i];
            double d = i - focus; // 0 shining, <0 older, >0 not yet

            // Appear as it arrives, fade over the three stars after it.
            // Not yet: hidden. Shining: full. Older: they stay, dimmer, as the figure builds.
            double opacity = d > 0 ? Math.Clamp(1 - d * 2, 0, 1) : Math.Max(0.42, 1 + d / 5);
            st.Group.Opacity = opacity;
            if (opacity <= 0)
            {
                st.Link.Opacity = 0;
                continue;
            }

            double shine = Smooth(Math.Clamp(1 - Math.Abs(d), 0, 1)); // 1 at the shining star
            double size = 0.42 + 0.58 * shine;
            st.Body.ScaleX = st.Body.ScaleY = size * (1 + twinkle * shine);
            st.Body.Rotation = (1 - shine) * 20;
            st.RingScale.ScaleX = st.RingScale.ScaleY = 0.6 + 0.4 * shine;
            st.Ring.Opacity = shine;
            st.LabelMove.ScaleX = st.LabelMove.ScaleY = 0.3 + 0.7 * shine;
            st.LabelMove.TranslateY = -(1 - shine) * 22;
            st.Label.Opacity = 0.55 + 0.45 * shine;

            // The line draws itself from the star before as this one arrives.
            if (i > 0)
            {
                double draw = Math.Clamp(focus - (i - 1), 0, 1);
                var a = stars[i - 1].At;
                st.Link.X1 = a.X;
                st.Link.Y1 = a.Y;
                st.Link.X2 = a.X + (st.At.X - a.X) * draw;
                st.Link.Y2 = a.Y + (st.At.Y - a.Y) * draw;
                st.Link.Opacity = Math.Min(opacity, stars[i - 1].Group.Opacity) * (draw > 0 ? 1 : 0);
            }
            else
            {
                st.Link.Opacity = 0;
            }
        }
    }

    /// <summary>
    /// Where the stars go: scattered over the screen, each new one chosen (from a few
    /// tries) so its line crosses lines already drawn, the way constellation figures
    /// double back over themselves. Stars keep a little room between them.
    /// </summary>
    private static List<Point> Constellation(int count, Size area, Random rng, double scatter)
    {
        double ex = area.Width * (0.26 + scatter * 0.08), ey = area.Height * (0.22 + scatter * 0.06);
        double room = Math.Min(ex, ey) * 0.42;
        var pts = new List<Point>();
        Point Random() => new((rng.NextDouble() * 2 - 1) * ex, (rng.NextDouble() * 2 - 1) * ey - area.Height * 0.05);
        for (int n = 0; n < count; n++)
        {
            if (n == 0)
            {
                pts.Add(Random());
                continue;
            }
            Point best = default;
            double bestScore = double.MinValue;
            for (int tries = 0; tries < 24; tries++)
            {
                var p = Random();
                double nearest = pts.Min(q => Dist(p, q));
                double step = Dist(p, pts[^1]);
                if (nearest < room || step < room * 1.2) continue;
                int crossings = 0;
                for (int k = 0; k + 1 < pts.Count - 1; k++)
                {
                    if (Crosses(pts[^1], p, pts[k], pts[k + 1])) crossings++;
                }
                double score = Math.Min(crossings, 2) * 3 + rng.NextDouble() - step / (ex * 4);
                if (score > bestScore) { bestScore = score; best = p; }
            }
            if (bestScore == double.MinValue)
            {
                // Crowded: the try farthest from every star.
                best = Enumerable.Range(0, 24).Select(_ => Random()).MaxBy(p => pts.Min(q => Dist(p, q)));
            }
            pts.Add(best);
        }
        return pts;
    }

    private static double Dist(Point a, Point b) => Math.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y));

    /// <summary>Whether segment a–b crosses segment c–d.</summary>
    private static bool Crosses(Point a, Point b, Point c, Point d)
    {
        static double Side(Point p, Point q, Point r) => (q.X - p.X) * (r.Y - p.Y) - (q.Y - p.Y) * (r.X - p.X);
        double d1 = Side(c, d, a), d2 = Side(c, d, b), d3 = Side(a, b, c), d4 = Side(a, b, d);
        return d1 * d2 < 0 && d3 * d4 < 0;
    }

    private double Focus(double time)
    {
        if (Line.RevealAll) return stars.Count - 1;
        int k = -1;
        for (int i = 0; i < stars.Count; i++)
        {
            if (time >= stars[i].Start) k = i;
        }
        if (k < 0) return -0.6; // the first star is just appearing
        return k - 1 + Typo.EaseOutCubic(Math.Clamp((time - stars[k].Start) / Pull, 0, 1));
    }

    private static double Smooth(double t) => t * t * (3 - 2 * t);

    private static Rectangle Ray(double w, double h, Color c, bool horizontal) => new()
    {
        Width = w,
        Height = h,
        Fill = new LinearGradientBrush
        {
            StartPoint = horizontal ? new Point(0, 0.5) : new Point(0.5, 0),
            EndPoint = horizontal ? new Point(1, 0.5) : new Point(0.5, 1),
            GradientStops =
            {
                new GradientStop { Color = Typo.WithAlpha(c, 0), Offset = 0 },
                new GradientStop { Color = Typo.WithAlpha(c, 220), Offset = 0.5 },
                new GradientStop { Color = Typo.WithAlpha(c, 0), Offset = 1 },
            },
        },
    };

    private static T At<T>(T e, double x, double y) where T : UIElement
    {
        Canvas.SetLeft(e, x);
        Canvas.SetTop(e, y);
        return e;
    }

    private static Color Mix(Color a, Color b, double t) => Color.FromArgb(255,
        (byte)(a.R + (b.R - a.R) * t), (byte)(a.G + (b.G - a.G) * t), (byte)(a.B + (b.B - a.B) * t));
}
