using System.Globalization;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;
using Windows.UI;

namespace NotchWave.Desktop;

/// <summary>
/// Block: the line as a piece of modern art, every word in a block of its own. The
/// block's shape suits its word —
///  - the line's strongest word: a big slab, the word set in one corner;
///  - a short word: a square;
///  - a little word ("a", "the", "of"): a thin, long bar;
///  - now and then a word standing up sideways in a tall, slim upright;
///  - the rest: plain blocks, some with room to spare.
/// The blocks sit in staggered rows, each at its own height, in the album's colours and a
/// pale "paper"; the text on each is whatever reads on it (dark on light, white on dark).
/// Each block wipes in from one side as its word is sung. The composition is fixed by the
/// line's text, so a line always looks the same, and every frame comes from the playback
/// position alone.
/// </summary>
internal sealed class BlockScene : LyricScene
{
    private enum Shape { Slab, Square, Bar, Upright, Plain }

    private sealed class Piece
    {
        public required Grid View;
        public required RectangleGeometry Window; // the wipe: how much of the block shows
        public required int From;                 // wipes in from: 0 left, 1 right, 2 top, 3 bottom
        public double At;                         // seconds into the line when its word is sung
    }

    private sealed class Draft
    {
        public required string Token;
        public required Shape Shape;
        public required Color Fill;
        public double TextSize, Width, Height;
        public int Anchor; // where the word sits in its block: 0 top-left, 1 bottom-left, 2 bottom-right, 3 centre-left
    }

    private static readonly FontFamily Face = new("Bahnschrift SemiCondensed, Bahnschrift, Segoe UI");
    private static readonly HashSet<string> Little = new(StringComparer.OrdinalIgnoreCase)
    {
        "a", "an", "the", "of", "to", "in", "on", "at", "by", "&", "and", "or", "is", "it",
    };
    private static readonly Size Unbounded = new(double.PositiveInfinity, double.PositiveInfinity);
    private const double Wipe = 0.32; // seconds for a block to wipe in

    private readonly List<Piece> pieces = new();

    public BlockScene(LineInfo line, Size area, LyricsLook look) : base(line, area, look)
    {
        string[] tokens = Typo.Words(line.Text);
        if (tokens.Length == 0) return;
        var timing = Typo.Timing(line, tokens);
        var shapes = Shapes(tokens, line.Seed);
        var fills = Fills(look, new Random(line.Seed ^ 0x1f05), tokens.Length);

        // Find the size that fits: at most 4 rows, within the stage.
        double size = area.Height * 0.15;
        List<Draft> drafts;
        List<List<int>> rows;
        double gap;
        while (true)
        {
            var random = new Random(line.Seed ^ 0x3b7e); // same choices on every attempt
            drafts = tokens.Select((t, i) => Measure(new Draft { Token = t, Shape = shapes[i], Fill = fills[i] }, size, random)).ToList();
            gap = size * 0.09;
            rows = Rows(drafts, area.Width * 0.82, gap);
            double h = rows.Sum(r => r.Max(i => drafts[i].Height)) + (rows.Count - 1) * gap;
            if ((rows.Count <= 4 && h <= area.Height * 0.78) || size < 20) break;
            size *= 0.88;
        }

        // Lay the rows out: each block at its own height within its row, rows nudged sideways.
        var layout = new Random(line.Seed ^ 0x6a21);
        double[] rowW = rows.Select(r => r.Sum(i => drafts[i].Width) + gap * (r.Count - 1)).ToArray();
        double[] rowH = rows.Select(r => r.Max(i => drafts[i].Height)).ToArray();
        double width = rowW.Max();
        double height = rowH.Sum() + gap * (rows.Count - 1);
        var stage = new Canvas
        {
            Width = width,
            Height = height,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };

        double y = 0;
        for (int r = 0; r < rows.Count; r++)
        {
            double room = width - rowW[r];
            double nudge = (layout.NextDouble() - 0.5) * size * 1.2 * (0.3 + look.Scatter);
            double x = Math.Clamp(room / 2 + nudge, Math.Min(0, room / 2) - size * 0.4, room + size * 0.4);
            foreach (int i in rows[r])
            {
                var d = drafts[i];
                double drop = layout.Next(3) switch
                {
                    0 => 0,                                  // hangs from the top of the row
                    1 => rowH[r] - d.Height,                 // stands on its bottom
                    _ => (rowH[r] - d.Height) * layout.NextDouble(),
                };
                var view = Build(d);
                Canvas.SetLeft(view, x);
                Canvas.SetTop(view, y + drop);
                var window = new RectangleGeometry();
                view.Clip = window;
                stage.Children.Add(view);

                pieces.Add(new Piece
                {
                    View = view,
                    Window = window,
                    From = d.Shape == Shape.Upright ? 2 + layout.Next(2) : d.Shape == Shape.Bar ? layout.Next(2) : layout.Next(4),
                    At = line.RevealAll ? -1 : timing.Start[i],
                });
                x += d.Width + gap;
            }
            y += rowH[r] + gap;
        }

        Children.Add(stage);
        Update(line.Start);
    }

    /// <summary>Which shape each word gets. The strongest word is the slab; at most one upright a line.</summary>
    private static Shape[] Shapes(string[] tokens, int seed)
    {
        var shapes = new Shape[tokens.Length];
        int hero = -1;
        for (int i = 0; i < tokens.Length; i++)
        {
            if (!IsLittle(tokens[i]) && (hero < 0 || Typo.Clean(tokens[i]).Length > Typo.Clean(tokens[hero]).Length)) hero = i;
        }
        if (hero < 0) hero = 0;

        var random = new Random(seed ^ 0x2c1a);
        bool upright = false;
        Shape last = Shape.Bar;
        for (int i = 0; i < tokens.Length; i++)
        {
            int letters = Typo.Clean(tokens[i]).Length;
            Shape s;
            if (i == hero) s = Shape.Slab;
            else if (IsLittle(tokens[i])) s = Shape.Bar;
            else if (!upright && letters is >= 3 and <= 9 && tokens.Length >= 3 && random.NextDouble() < 0.3) { s = Shape.Upright; upright = true; }
            else if (letters <= 4 && last != Shape.Square && random.NextDouble() < 0.6) s = Shape.Square;
            else s = Shape.Plain;
            shapes[i] = s;
            last = s;
        }
        return shapes;
    }

    /// <summary>Sizes a block for its word: the text, the padding, and any room to spare.</summary>
    private static Draft Measure(Draft d, double size, Random random)
    {
        double R(double a, double b) => a + random.NextDouble() * (b - a);
        double textSize = d.Shape switch
        {
            Shape.Slab => size * 1.3,
            Shape.Square => size * 1.0,
            Shape.Bar => size * 0.4,
            Shape.Upright => size * 0.78,
            _ => size * 0.92,
        };
        var probe = Text(d.Token, textSize, Color.FromArgb(255, 255, 255, 255));
        if (Typo.FitWidth > 0 && probe.DesiredSize.Width > Typo.FitWidth * 0.8)
        {
            Typo.Fit(probe, textSize, Typo.FitWidth * 0.8);
            textSize = probe.FontSize;
        }
        // The full text box (accents, descenders, Hindi marks, pictures), plus a little spare.
        double tw = probe.DesiredSize.Width + textSize * 0.06, th = probe.DesiredSize.Height + textSize * 0.04;
        double pad = PadX(textSize), padY = PadY(textSize);
        d.TextSize = textSize;
        d.Anchor = random.Next(4);
        switch (d.Shape)
        {
            case Shape.Slab:
                d.Width = tw + pad * 2 + tw * R(0.05, 0.4);
                d.Height = th + padY * 2 + th * R(0.2, 0.9);
                break;
            case Shape.Square:
                {
                    double side = Math.Max(tw + pad * 2, th + padY * 2);
                    d.Width = side * R(1.0, 1.15);
                    d.Height = side * R(1.0, 1.1);
                    break;
                }
            case Shape.Bar:
                d.Width = tw + pad * 2 + size * R(0.6, 1.8); // long and slim
                d.Height = th + padY * 2;
                d.Anchor = random.Next(2) == 0 ? 3 : 2;
                break;
            case Shape.Upright:
                d.Width = th + padY * 2;                      // the word stands up: its height is the width
                d.Height = tw + pad * 2 + th * R(0.3, 1.2);
                break;
            default:
                d.Width = tw + pad * 2 + tw * R(0, 0.25);
                d.Height = th + padY * 2 + th * R(0, 0.35);
                break;
        }
        // Spare room never makes a block wider than the stage (the word itself always fits).
        if (Typo.FitWidth > 0) d.Width = Math.Max(tw + pad * 2, Math.Min(d.Width, Typo.FitWidth));
        return d;
    }

    /// <summary>The block itself, with its word in place.</summary>
    private static Grid Build(Draft d)
    {
        var grid = new Grid
        {
            Width = d.Width,
            Height = d.Height,
            Background = new SolidColorBrush(d.Fill),
            IsHitTestVisible = false,
        };
        var t = Text(d.Token, d.TextSize, InkOn(d.Fill));
        double pad = PadX(d.TextSize), padY = PadY(d.TextSize);
        if (d.Shape == Shape.Upright)
        {
            // Turned to read upwards, sitting at the bottom of the upright.
            double tw = t.DesiredSize.Width, th = t.DesiredSize.Height;
            t.RenderTransform = new CompositeTransform { Rotation = -90, TranslateY = tw };
            var holder = new Canvas
            {
                Width = th,
                Height = tw,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Bottom,
                Margin = new Thickness(0, 0, 0, pad),
            };
            holder.Children.Add(t);
            grid.Children.Add(holder);
            return grid;
        }
        t.Margin = new Thickness(pad, padY, pad, padY);
        (t.HorizontalAlignment, t.VerticalAlignment) = d.Anchor switch
        {
            0 => (HorizontalAlignment.Left, VerticalAlignment.Top),
            1 => (HorizontalAlignment.Left, VerticalAlignment.Bottom),
            2 => (HorizontalAlignment.Right, VerticalAlignment.Bottom),
            _ => (HorizontalAlignment.Left, VerticalAlignment.Center),
        };
        grid.Children.Add(t);
        return grid;
    }

    private static TextBlock Text(string token, double size, Color color)
    {
        var b = Typo.Block(token.ToUpper(CultureInfo.CurrentCulture), size, Face, FontWeights.Bold, color);
        // The full line box, so nothing that reaches above the capitals or below the
        // baseline (accents, Q, J, Hindi marks, pictures) is ever cut by the block's edge.
        b.LineStackingStrategy = LineStackingStrategy.MaxHeight;
        b.TextLineBounds = TextLineBounds.Full;
        b.Measure(Unbounded);
        return b;
    }

    // The line box already has room above and below the capitals, so less padding there.
    private static double PadX(double textSize) => textSize * 0.22;
    private static double PadY(double textSize) => textSize * 0.1;

    private static bool IsLittle(string token) => Little.Contains(Typo.Clean(token));

    /// <summary>The blocks' colours: the album's strongest first, then its others and a pale "paper".</summary>
    private static List<Color> Fills(LyricsLook look, Random random, int count)
    {
        var palette = new List<Color> { look.Colors[0] };
        for (int i = 1; i < look.Colors.Count && palette.Count < 3; i++) palette.Add(look.Colors[i]);
        palette.Add(look.Ink); // paper: pale on dark backgrounds, dark on White
        var fills = new List<Color> { palette[random.Next(palette.Count)] };
        while (fills.Count < count)
        {
            // Neighbours differ when the palette allows (a grey album may give one colour).
            var c = palette[random.Next(palette.Count)];
            for (int tries = 0; tries < 8 && c.Equals(fills[^1]); tries++) c = palette[random.Next(palette.Count)];
            fills.Add(c);
        }
        return fills;
    }

    /// <summary>Greedy rows of blocks.</summary>
    private static List<List<int>> Rows(List<Draft> drafts, double maxWidth, double gap)
    {
        var rows = new List<List<int>> { new() };
        double w = 0;
        for (int i = 0; i < drafts.Count; i++)
        {
            double need = drafts[i].Width;
            if (rows[^1].Count > 0 && w + gap + need > maxWidth)
            {
                rows.Add(new List<int>());
                w = 0;
            }
            w += (rows[^1].Count > 0 ? gap : 0) + need;
            rows[^1].Add(i);
        }
        return rows;
    }

    /// <summary>Dark text on a light block, white text on a dark one.</summary>
    private static Color InkOn(Color fill)
    {
        double luminance = (0.2126 * fill.R + 0.7152 * fill.G + 0.0722 * fill.B) / 255;
        return luminance > 0.6 ? Color.FromArgb(255, 18, 18, 18) : Color.FromArgb(255, 255, 255, 255);
    }

    public override void Update(TimeSpan position)
    {
        double into = Into(position);
        foreach (var p in pieces)
        {
            double t = p.At < 0 ? 1 : Typo.EaseOutCubic(Math.Clamp((into - p.At) / Wipe, 0, 1));
            double w = p.View.Width, h = p.View.Height;
            p.Window.Rect = p.From switch
            {
                0 => new Rect(0, 0, w * t, h),                  // from the left
                1 => new Rect(w * (1 - t), 0, w * t, h),        // from the right
                2 => new Rect(0, 0, w, h * t),                  // from the top
                _ => new Rect(0, h * (1 - t), w, h * t),        // from the bottom
            };
            p.View.Opacity = t > 0 ? 1 : 0;
        }
    }
}
