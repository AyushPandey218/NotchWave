using Microsoft.UI;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;
using Windows.UI;

namespace NotchWave.Desktop;

/// <summary>
/// Fisheye, in 3D: the whole line is printed on a ball and seen through a fisheye lens.
/// The ball turns so the word being sung faces you, big and in the accent colour; the
/// rest of the line curves away around the ball in real perspective, shrinking and
/// tilting toward the edges, and fades out round the back.
///
/// Each word sits at a latitude and longitude on the ball, taken from where it would
/// be in ordinary rows of text. Each frame the ball's turn is set from the word in
/// focus, and every word gets a 3D tilt and depth from its place on the ball.
/// </summary>
internal sealed class FisheyeScene : LyricScene
{
    private sealed class Word
    {
        public required Grid Holder;
        public required SolidColorBrush Ink;
        public required PlaneProjection Turn;
        public required CompositeTransform Swell;
        public required Border Tag;
        public bool Boxed;
        public double X, Y;      // place in the flat rows, pixels from the middle
        public double Start;
    }

    private readonly List<Word> words = new();
    private readonly double radius;
    private readonly Color accent, onAccent;
    private const double Glide = 0.4; // seconds to turn to the next word

    public FisheyeScene(LineInfo line, Size area, LyricsLook look) : base(line, area, look)
    {
        accent = look.Colors.Count > 0 ? look.Colors[0] : look.Ink;
        double lum = (0.299 * accent.R + 0.587 * accent.G + 0.114 * accent.B) / 255;
        onAccent = lum > 0.55 ? Color.FromArgb(255, 14, 16, 22) : Color.FromArgb(255, 255, 255, 255);
        var rng = new Random(line.Seed);
        radius = area.Height * 0.30; // a tighter ball: words bend away sooner
        var tokens = Typo.Words(line.Text);
        if (tokens.Length == 0) return;

        double size = area.Height * 0.11;
        // Lettering like Lens: heavy, in the accent colour.
        var blocks = tokens.Select(t => Typo.Block(t, size, Typo.Display, FontWeights.Black, accent)).ToList();
        foreach (var b in blocks) b.IsColorFontEnabled = false;
        var rows = Typo.Pack(blocks, radius * 2.4, size * 0.34);

        var stage = new Grid { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        double lineHeight = size * 1.25, gap = size * 0.34;
        double top = -(rows.Count - 1) * lineHeight / 2;
        var timing = Typo.Timing(line, tokens);
        int index = 0;
        for (int r = 0; r < rows.Count; r++)
        {
            double width = rows[r].Sum(b => b.DesiredSize.Width) + gap * (rows[r].Count - 1);
            double x = -width / 2;
            foreach (var block in rows[r])
            {
                double w = block.DesiredSize.Width;
                block.HorizontalAlignment = HorizontalAlignment.Center;
                block.VerticalAlignment = VerticalAlignment.Center;
                var swell = new CompositeTransform();
                var tag = new Border
                {
                    Background = new SolidColorBrush(accent),
                    CornerRadius = new CornerRadius(size * 0.06),
                    Margin = new Thickness(-size * 0.10, -size * 0.02, -size * 0.10, -size * 0.04),
                };
                var holder = new Grid
                {
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                    RenderTransform = swell,
                    RenderTransformOrigin = new Point(0.5, 0.5),
                };
                var ink = new SolidColorBrush(accent);
                var letters = Bulge(block.Text, size, ink);
                tag.Width = letters.Width + size * 0.2;
                tag.Height = letters.Height;
                holder.Children.Add(tag);
                holder.Children.Add(letters);
                // Now and then a word in a tag, like Lens: about one in four, never two in a row.
                bool boxed = rng.NextDouble() < 0.25 && (words.Count == 0 || !words[^1].Boxed);
                tag.Opacity = boxed ? 1 : 0;
                var turn = new PlaneProjection();
                holder.Projection = turn;
                stage.Children.Add(holder);
                words.Add(new Word
                {
                    Holder = holder,
                    Ink = ink,
                    Turn = turn,
                    Swell = swell,
                    Tag = tag,
                    Boxed = boxed,
                    X = x + w / 2,
                    Y = top + r * lineHeight,
                    Start = timing.Start[index],
                });
                index++;
                x += w + gap;
            }
        }
        Children.Add(stage);
        Update(line.Start);
    }

    /// <summary>
    /// A word whose letters bulge like type behind a glass ball: the middle letters swell,
    /// the outer ones squeeze in, shrink and lean away, and the row arches slightly.
    /// </summary>
    private static Canvas Bulge(string word, double size, Brush ink)
    {
        int[] starts = LyricText.RevealBoundaries(word);
        var letters = new List<TextBlock>();
        for (int i = 0; i < starts.Length; i++)
        {
            int end = i + 1 < starts.Length ? starts[i + 1] : word.Length;
            var t = Typo.Block(word[starts[i]..end], size, Typo.Display, FontWeights.Black, Colors.White);
            t.Foreground = ink;
            t.IsColorFontEnabled = false;
            letters.Add(t);
        }
        double width = letters.Sum(l => l.DesiredSize.Width);
        double half = Math.Max(1, width / 2);

        // Each letter's bulge from where it sits in the word (-1 left edge … 1 right edge):
        // middle letters swell, outer ones shrink and squeeze. Then the letters are laid
        // side by side at their new widths, so they still touch like a normal word.
        var shapes = new List<(double U, double C, double Scale, double Wide)>();
        double x = -half;
        foreach (var l in letters)
        {
            double w = l.DesiredSize.Width;
            double u = Math.Clamp((x + w / 2) / half, -1, 1);
            double c = Math.Cos(u * Math.PI / 2);
            double scale = 0.66 + 0.52 * c;                 // ~1.18 in the middle, 0.66 at the ends
            double sx = scale * (0.82 + 0.18 * c);          // ends squeezed sideways a little more
            shapes.Add((u, c, scale, w * sx));
            x += w;
        }
        double total = shapes.Sum(sh => sh.Wide);
        var canvas = new Canvas { Width = total, Height = size * 1.3 };
        double at = 0;
        for (int i = 0; i < letters.Count; i++)
        {
            var l = letters[i];
            var (u, c, scale, wide) = shapes[i];
            double w = l.DesiredSize.Width;
            l.RenderTransformOrigin = new Point(0.5, 0.6);
            l.RenderTransform = new CompositeTransform
            {
                ScaleX = wide / Math.Max(1, w),
                ScaleY = scale,
                Rotation = u * 8,
                TranslateY = -(1 - u * u) * size * 0.10,   // a slight arch
            };
            Canvas.SetLeft(l, at + wide / 2 - w / 2);
            Canvas.SetTop(l, size * 0.15);
            canvas.Children.Add(l);
            at += wide;
        }
        return canvas;
    }

    public override void Update(TimeSpan position)
    {
        if (words.Count == 0) return;
        double time = Into(position);

        // Which point of the line faces us: the word being sung, turning between words.
        double fx, fy;
        double focusIndex = 0; // which word faces us, smoothly (2.5 = between words 2 and 3)
        int current = -1;
        for (int i = 0; i < words.Count; i++)
        {
            if (Line.RevealAll || time >= words[i].Start) current = i;
        }
        if (Line.RevealAll)
        {
            fx = 0;
            fy = 0;
        }
        else if (current <= 0)
        {
            fx = words[0].X;
            fy = words[0].Y;
        }
        else
        {
            double t = Typo.EaseOutCubic(Math.Clamp((time - words[current].Start) / Glide, 0, 1));
            fx = words[current - 1].X + (words[current].X - words[current - 1].X) * t;
            fy = words[current - 1].Y + (words[current].Y - words[current - 1].Y) * t;
            focusIndex = current - 1 + t;
        }

        for (int i = 0; i < words.Count; i++)
        {
            var w = words[i];
            // Longitude and latitude on the ball, relative to the point facing us.
            double lon = (w.X - fx) / radius;
            double lat = (w.Y - fy) / radius;
            double facing = Math.Cos(lon) * Math.Cos(lat); // 1 straight on, 0 at the rim

            var p = w.Turn;
            p.RotationY = -lon * 180 / Math.PI * 1.25; // a fisheye bends more than the eye would
            p.RotationX = lat * 180 / Math.PI;
            p.GlobalOffsetX = radius * Math.Sin(lon) * Math.Cos(lat);
            p.GlobalOffsetY = radius * Math.Sin(lat);
            p.GlobalOffsetZ = radius * (facing - 1) * 1.6;

            // The lens: what faces us swells; the rim crowds and fades.
            double near = Math.Exp(-(lon * lon + lat * lat) * 3.2);
            w.Swell.ScaleX = w.Swell.ScaleY = 0.8 + 1.0 * near;
            // Like Lens: words away from focus lean like italics; the focused one stands up.
            w.Swell.SkewX = -10 * (1 - Math.Clamp(near * 1.3, 0, 1));

            // Accent lettering; words not yet sung are fainter, the rim fades out.
            bool sung = Line.RevealAll || time >= w.Start;
            double rim = Math.Clamp((facing - 0.05) * 1.6, 0, 1);
            // One or two words at a time: the word in focus, and the next one waiting
            // faintly. A word fades out right after its turn; later words stay hidden.
            double d = i - focusIndex;
            double few = Line.RevealAll ? 1
                : d < 0 ? Math.Clamp(1 + d / 0.5, 0, 1)
                : d <= 1 ? 1 - 0.45 * d
                : Math.Clamp((1.5 - d) / 0.5, 0, 1) * 0.55;
            w.Holder.Opacity = rim * few * (sung || near > 0.6 ? 1 : 0.85);
            w.Ink.Color = w.Boxed ? onAccent : accent;
            Canvas.SetZIndex(w.Holder, (int)(facing * 1000));
        }
    }
}
