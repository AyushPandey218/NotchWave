using System.Globalization;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;
using Windows.UI;

namespace NotchWave.Desktop;

/// <summary>
/// Collage: the line set like a magazine cut-out, every word in its own treatment —
///  - the line's strongest word in heavy capitals on a block of the album's colour;
///  - a word on a pale paper label, set a little crooked;
///  - heavy white capitals with nothing behind them;
///  - a big, loose italic serif in lower case;
///  - little words ("a", "the", "of") as small serif, raised like a superscript.
/// Rows are staggered left and right (Scatter) and labels lean (Tilt). Words appear
/// as they're sung: the labels are slapped on, the plain words rise into place.
/// Every frame comes from the playback position alone, so seeking gives the same picture.
/// </summary>
internal sealed class CollageScene : LyricScene
{
    private enum Kind { Heavy, Accent, Paper, Italic, Small }

    private sealed class Piece
    {
        public required FrameworkElement View;
        public required CompositeTransform Move;
        public required Kind Kind;
        public double At;   // seconds into the line when it's sung (-1 = shown from the start)
        public double Lean; // resting angle, degrees
    }

    private static readonly FontFamily HeavyFace = new("Arial Black, Segoe UI Black, Segoe UI");
    private static readonly FontFamily LabelFace = new("Bahnschrift SemiBold, Bahnschrift, Segoe UI");
    private static readonly Size Unbounded = new(double.PositiveInfinity, double.PositiveInfinity);
    private const double Landing = 0.28; // seconds for a word to settle

    private readonly List<Piece> pieces = new();
    private readonly double rise;

    public CollageScene(LineInfo line, Size area, LyricsLook look) : base(line, area, look)
    {
        string[] tokens = Typo.Words(line.Text);
        if (tokens.Length == 0) return;
        var timing = Typo.Timing(line, tokens);
        var kinds = Kinds(tokens, line.Seed);

        // Shrink until it fits: at most 4 rows, within the stage.
        double baseSize = area.Height * 0.14;
        double maxWidth = area.Width * 0.8;
        List<List<(FrameworkElement View, Kind Kind)>> rows;
        while (true)
        {
            var views = new List<(FrameworkElement View, Kind Kind)>();
            for (int i = 0; i < tokens.Length; i++) views.Add((Make(tokens[i], kinds[i], baseSize), kinds[i]));
            rows = Pack(views, maxWidth, baseSize * 0.2);
            double height = rows.Sum(r => r.Max(v => v.View.DesiredSize.Height));
            if ((rows.Count <= 4 && height <= area.Height * 0.78) || baseSize < 22) break;
            baseSize *= 0.88;
        }
        rise = baseSize * 0.3;

        var random = new Random(line.Seed ^ 0x61c3);
        var stack = new StackPanel
        {
            Spacing = baseSize * 0.12,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        int index = 0;
        int startSide = random.Next(2) == 0 ? -1 : 1;
        for (int r = 0; r < rows.Count; r++)
        {
            var row = rows[r];
            double gap = baseSize * 0.2;
            double rowWidth = row.Sum(v => v.View.DesiredSize.Width) + gap * (row.Count - 1);

            // Rows alternate left and right, but never off the stage.
            double side = (r % 2 == 0 ? startSide : -startSide) * (0.5 + random.NextDouble() * 0.5);
            double room = Math.Max(0, (area.Width * 0.94 - rowWidth) / 2);
            double shift = rows.Count == 1 ? 0 : Math.Clamp(side * area.Width * 0.14 * (0.3 + look.Scatter), -room, room);

            var rowPanel = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = gap,
                HorizontalAlignment = HorizontalAlignment.Center,
                RenderTransform = new TranslateTransform { X = shift },
            };
            foreach (var (view, kind) in row)
            {
                var move = new CompositeTransform();
                view.RenderTransform = move;
                view.RenderTransformOrigin = new Point(0.5, 0.5);

                double sign = random.Next(2) == 0 ? -1 : 1;
                double lean = kind is Kind.Paper or Kind.Accent
                    ? sign * (1 + random.NextDouble()) * (1 + 6 * look.Tilt)  // labels sit crooked
                    : sign * random.NextDouble() * 2 * look.Tilt;             // plain words almost straight

                pieces.Add(new Piece
                {
                    View = view,
                    Move = move,
                    Kind = kind,
                    At = line.RevealAll ? -1 : timing.Start[index],
                    Lean = lean,
                });
                rowPanel.Children.Add(view);
                index++;
            }
            stack.Children.Add(rowPanel);
        }
        Children.Add(stack);
        Update(line.Start);
    }

    /// <summary>
    /// Which treatment each word gets. Fixed by the line's text (its seed), so a line
    /// always looks the same. The strongest word takes the colour block; neighbours never
    /// share a treatment; at most one paper label every few words.
    /// </summary>
    private static Kind[] Kinds(string[] tokens, int seed)
    {
        var kinds = new Kind[tokens.Length];
        int hero = -1;
        for (int i = 0; i < tokens.Length; i++)
        {
            if (!Typo.IsSmall(tokens[i]) && (hero < 0 || Typo.Clean(tokens[i]).Length > Typo.Clean(tokens[hero]).Length)) hero = i;
        }
        if (hero < 0)
        {
            // Only little words ("oh oh oh"): the longest one still gets the block.
            hero = 0;
            for (int i = 1; i < tokens.Length; i++) if (Typo.Clean(tokens[i]).Length > Typo.Clean(tokens[hero]).Length) hero = i;
        }

        var random = new Random(seed ^ 0x2c1a);
        Kind last = Kind.Small;
        int sincePaper = 3;
        for (int i = 0; i < tokens.Length; i++)
        {
            Kind kind;
            if (i == hero) kind = Kind.Accent;
            else if (Typo.IsSmall(tokens[i]) && Typo.Clean(tokens[i]).Length <= 4) kind = Kind.Small;
            else
            {
                var options = new List<Kind> { Kind.Heavy, Kind.Heavy, Kind.Italic };
                if (sincePaper >= 3) options.Add(Kind.Paper);
                options.RemoveAll(k => k == last);
                if (options.Count == 0) options.Add(Kind.Heavy);
                kind = options[random.Next(options.Count)];
            }
            if (kind == Kind.Paper) sincePaper = 0; else sincePaper++;
            if (kind != Kind.Small) last = kind;
            kinds[i] = kind;
        }
        return kinds;
    }

    private FrameworkElement Make(string token, Kind kind, double size)
    {
        var culture = CultureInfo.CurrentCulture;
        switch (kind)
        {
            case Kind.Accent:
                {
                    var fill = Look.Colors[0];
                    return Label(token.ToUpper(culture), size * 1.2, HeavyFace, FontWeights.Black, fill, InkOn(fill));
                }
            case Kind.Paper:
                {
                    // Paper is the ink colour: a pale label on dark backgrounds, a dark one on White.
                    var paper = Look.Ink;
                    return Label(token.ToUpper(culture), size * 0.88, LabelFace, FontWeights.SemiBold, paper, InkOn(paper));
                }
            case Kind.Italic:
                {
                    var b = Typo.Block(token.ToLower(culture), size * 1.08, Typo.Serif, FontWeights.Normal, Look.Ink);
                    b.FontStyle = Windows.UI.Text.FontStyle.Italic;
                    b.Measure(Unbounded);
                    return b;
                }
            case Kind.Small:
                {
                    var b = Typo.Block(token.ToLower(culture), size * 0.42, Typo.Serif, FontWeights.SemiBold, Look.Ink);
                    b.VerticalAlignment = VerticalAlignment.Top; // raised, like a superscript
                    return b;
                }
            default:
                return Typo.Block(token.ToUpper(culture), size, HeavyFace, FontWeights.Black, Look.Ink);
        }
    }

    /// <summary>A word on a solid block, trimmed to its capitals so the padding is even.</summary>
    private static Border Label(string text, double size, FontFamily face, Windows.UI.Text.FontWeight weight, Color fill, Color ink)
    {
        double padX = size * 0.26, padY = size * 0.16;
        var t = Typo.Block(text, size, face, weight, ink);
        if (Typo.FitWidth > 0) Typo.Fit(t, t.FontSize, Typo.FitWidth - padX * 2);
        t.LineStackingStrategy = LineStackingStrategy.MaxHeight;
        t.TextLineBounds = TextLineBounds.Tight;
        t.VerticalAlignment = VerticalAlignment.Center;
        t.HorizontalAlignment = HorizontalAlignment.Center;
        t.Measure(Unbounded);

        var box = new Border
        {
            Background = new SolidColorBrush(fill),
            Padding = new Thickness(padX, padY, padX, padY),
            CornerRadius = new CornerRadius(Math.Max(2, size * 0.03)),
            VerticalAlignment = VerticalAlignment.Bottom,
            Child = t,
        };
        box.Measure(Unbounded);
        return box;
    }

    /// <summary>Dark text on a light block, white text on a dark one.</summary>
    private static Color InkOn(Color fill)
    {
        double luminance = (0.2126 * fill.R + 0.7152 * fill.G + 0.0722 * fill.B) / 255;
        return luminance > 0.6 ? Color.FromArgb(255, 34, 34, 34) : Color.FromArgb(255, 255, 255, 255);
    }

    /// <summary>Greedy rows: add words until the next one would overflow.</summary>
    private static List<List<(FrameworkElement View, Kind Kind)>> Pack(List<(FrameworkElement View, Kind Kind)> views, double maxWidth, double gap)
    {
        var rows = new List<List<(FrameworkElement View, Kind Kind)>> { new() };
        double width = 0;
        foreach (var v in views)
        {
            double w = v.View.DesiredSize.Width;
            if (rows[^1].Count > 0 && width + gap + w > maxWidth)
            {
                rows.Add(new List<(FrameworkElement View, Kind Kind)>());
                width = 0;
            }
            width += (rows[^1].Count > 0 ? gap : 0) + w;
            rows[^1].Add(v);
        }
        return rows;
    }

    public override void Update(TimeSpan position)
    {
        double into = Into(position);
        foreach (var p in pieces)
        {
            double t = p.At < 0 ? 1 : Math.Clamp((into - p.At) / Landing, 0, 1);
            p.View.Opacity = Math.Min(1, t * 2.5);
            if (p.Kind is Kind.Accent or Kind.Paper)
            {
                // Slapped on: comes in big and turned, lands with a small squash.
                double e = Typo.EaseOutBack(t, 1.8);
                p.Move.ScaleX = p.Move.ScaleY = 1.35 - 0.35 * e;
                p.Move.Rotation = p.Lean + (1 - e) * 9 * Math.Sign(p.Lean);
                p.Move.TranslateY = 0;
            }
            else
            {
                // Rises into place.
                double e = Typo.EaseOutCubic(t);
                p.Move.ScaleX = p.Move.ScaleY = 0.92 + 0.08 * e;
                p.Move.Rotation = p.Lean;
                p.Move.TranslateY = (1 - e) * rise;
            }
        }
    }
}
