using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;
using Windows.UI;

namespace NotchWave.Desktop;

/// <summary>
/// The motion styles (Slide, Bounce, Flip, Swing, Orbit, Elastic, Ripple, Converge). Every frame is computed from the playback position
/// alone, so seeking backwards gives the same picture.
///
/// What they share:
///  - words land when they're sung (the lyrics' own word timing, or estimated by syllables);
///  - a type hierarchy: the strongest word of the line is set larger, little words smaller;
///  - karaoke colour: the word being sung now takes the accent, sung words the ink;
///  - after landing, each style keeps a small motion of its own so the line feels alive;
///  - each style leaves the stage in its own way.
/// </summary>
internal sealed class MotionWordsScene : LyricScene
{
    private sealed class Word
    {
        public required TextBlock Text;
        public required SolidColorBrush Paint;
        public required CompositeTransform Move;
        public double Start;   // seconds into the line when it is sung
        public double End;     // when the next word starts
        public double Row;     // row index, for row-based effects
        public double Column;  // -1..1 across the screen, for spread effects
        public double Random;  // 0..1, stable per word
    }

    private readonly List<Word> words = new();
    private readonly double distance;
    private readonly double size;
    private readonly CompositeTransform stage = new();
    private readonly Color accent, ink, soft;

    public MotionWordsScene(LineInfo line, Size area, LyricsLook look) : base(line, area, look)
    {
        accent = look.Colors.Count > 0 ? look.Colors[0] : look.Ink;
        ink = look.Ink;
        soft = look.Soft;
        var tokens = Typo.Words(line.Text);
        if (tokens.Length == 0) return;
        var rng = new Random(line.Seed);

        // The line's strongest word: the longest one that isn't a little word.
        int hero = -1;
        for (int i = 0; i < tokens.Length; i++)
        {
            if (Typo.IsSmall(tokens[i])) continue;
            if (hero < 0 || Typo.Clean(tokens[i]).Length > Typo.Clean(tokens[hero]).Length) hero = i;
        }
        double Scale(int i) => i == hero && tokens.Length > 2 ? 1.35 : Typo.IsSmall(tokens[i]) ? 0.72 : 1.0;
        FontFamily font = look.Style is LyricStyle.Flip or LyricStyle.Converge ? Typo.Condensed : Typo.Display;

        // Shrink until the line fits in four rows and about two thirds of the height.
        size = area.Height * 0.105;
        List<List<TextBlock>> rows;
        List<TextBlock> blocks;
        while (true)
        {
            blocks = tokens.Select((t, i) => Typo.Block(t, size * Scale(i), font, i == hero ? FontWeights.Black : FontWeights.Bold, ink)).ToList();
            rows = Typo.Pack(blocks, area.Width * 0.8, size * 0.28);
            double height = rows.Sum(r => r.Max(b => b.DesiredSize.Height));
            if ((rows.Count <= 4 && height < area.Height * 0.66) || size <= 18) break;
            size *= 0.9;
        }
        distance = size * 1.6;

        // Timing: when each word is sung (word-perfect when the lyrics say so).
        var timing = Typo.Timing(line, tokens);

        var stack = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Spacing = size * 0.12 };
        int index = 0;
        for (int r = 0; r < rows.Count; r++)
        {
            var panel = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, Spacing = size * 0.28 };
            // Scatter nudges whole rows sideways, like a hand-set poster.
            panel.Margin = new Thickness((rng.NextDouble() - 0.5) * area.Width * 0.12 * look.Scatter * 2, 0, 0, 0);
            double rowWidth = row(r).Sum(b => b.DesiredSize.Width) + (row(r).Count - 1) * size * 0.28;
            double x = -rowWidth / 2;
            foreach (var block in row(r))
            {
                var move = new CompositeTransform();
                block.RenderTransform = move;
                block.RenderTransformOrigin = new Point(0.5, 0.75);
                panel.Children.Add(block);
                words.Add(new Word
                {
                    Text = block,
                    Paint = (SolidColorBrush)block.Foreground,
                    Move = move,
                    Start = timing.Start[index],
                    End = timing.End[index],
                    Row = r,
                    Column = Math.Clamp((x + block.DesiredSize.Width / 2) / (area.Width * 0.4), -1, 1),
                    Random = rng.NextDouble(),
                });
                x += block.DesiredSize.Width + size * 0.28;
                index++;
            }
            stack.Children.Add(panel);
        }
        List<TextBlock> row(int r) => rows[r];

        // Tilt leans the whole block.
        stack.RenderTransform = stage;
        stack.RenderTransformOrigin = new Point(0.5, 0.5);
        stage.Rotation = (rng.NextDouble() < 0.5 ? -1 : 1) * 5 * look.Tilt;
        Children.Add(stack);
        Update(line.Start);
    }

    /// <summary>How long a word takes to land: quick for quick singing, never sluggish.</summary>
    private static double EntryTime(Word w) => Math.Clamp((w.End - w.Start) * 2.2, 0.28, 0.65);

    public override void Update(TimeSpan position)
    {
        double time = Into(position);
        int count = words.Count;
        for (int i = 0; i < count; i++)
        {
            var w = words[i];
            var move = w.Move;
            double p = Line.RevealAll ? 1 : Math.Clamp((time - w.Start) / EntryTime(w), 0, 1);
            double after = Math.Max(0, time - w.Start - EntryTime(w)); // seconds since it landed
            double ease = Typo.EaseOutCubic(p), rest = 1 - ease;

            // Reset every property so the frame depends on the position only.
            move.TranslateX = move.TranslateY = move.Rotation = move.SkewX = move.SkewY = 0;
            move.ScaleX = move.ScaleY = 1;
            double opacity = Math.Min(1, p * 1.6);

            // Karaoke: the word being sung glows in the accent, then settles to ink.
            bool singingNow = !Line.RevealAll && time >= w.Start && time < w.End + 0.12;
            double glow = singingNow ? 1 : Math.Clamp(1 - (time - w.End - 0.12) / 0.35, 0, 1) * (time >= w.Start ? 1 : 0);
            if (Line.RevealAll) glow = 0;
            w.Paint.Color = Mix(ink, accent, glow);
            double pop = glow * 0.06; // the sung word grows a touch

            switch (Look.Style)
            {
                case LyricStyle.Slide:
                    // Words glide in from the side they sit on, then drift a little.
                    double side = w.Column >= 0 ? 1 : -1;
                    move.TranslateX = side * distance * 1.2 * rest + Math.Sin(after * 0.9 + w.Random * 6) * size * 0.03;
                    move.SkewX = -side * 14 * rest;
                    move.ScaleX = move.ScaleY = 1 + pop;
                    break;

                case LyricStyle.Bounce:
                    // Drop in, bounce, and keep a tiny bounce on the beat of the word.
                    double b = Typo.EaseOutBounce(p);
                    move.TranslateY = -distance * (1 - b);
                    double squash = p < 1 ? Math.Max(0, Math.Sin(p * Math.PI * 3.2)) * 0.12 * rest : 0;
                    move.ScaleY = 1 - squash + pop;
                    move.ScaleX = 1 + squash * 0.7 + pop;
                    if (singingNow) move.TranslateY -= Math.Abs(Math.Sin((time - w.Start) * 7)) * size * 0.06;
                    break;

                case LyricStyle.Flip:
                    // Flip over like a split-flap board, top edge first.
                    move.ScaleY = Math.Max(0.02, Math.Cos((1 - ease) * Math.PI / 2));
                    move.SkewX = 10 * rest;
                    move.TranslateY = -size * 0.25 * rest;
                    move.ScaleX = 1 + pop;
                    opacity = p > 0 ? Math.Min(1, 0.4 + p) : 0;
                    break;

                case LyricStyle.Swing:
                    // Hang from the top and swing to rest, then sway gently.
                    double swing = Math.Sin(p * Math.PI * 2.5) * 28 * Math.Pow(1 - p, 1.5);
                    move.Rotation = swing + Math.Sin(after * 1.4 + w.Random * 6) * 1.6;
                    move.TranslateY = -size * 0.5 * rest;
                    move.ScaleX = move.ScaleY = 1 + pop;
                    break;

                case LyricStyle.Orbit:
                    // Spiral in from a wide circle, then float in a small loop.
                    double angle = (1 - ease) * Math.PI * 1.5 + w.Random * Math.PI * 2;
                    double radius = distance * 1.4 * rest;
                    move.TranslateX = Math.Cos(angle) * radius + Math.Cos(after * 0.8 + w.Random * 6) * size * 0.04;
                    move.TranslateY = Math.Sin(angle) * radius + Math.Sin(after * 0.8 + w.Random * 6) * size * 0.04;
                    move.ScaleX = move.ScaleY = 0.6 + 0.4 * ease + pop;
                    break;

                case LyricStyle.Elastic:
                    // Snap open like a rubber band.
                    double spring = p <= 0 ? 0 : p >= 1 ? 1 : 1 - Math.Pow(2, -9 * p) * Math.Cos(p * Math.PI * 5);
                    move.ScaleX = 0.2 + 0.8 * spring + pop;
                    move.ScaleY = 0.2 + 0.8 * (p <= 0 ? 0 : 1 - Math.Pow(2, -9 * p) * Math.Cos(p * Math.PI * 5 + 0.6)) + pop;
                    break;

                case LyricStyle.Ripple:
                    // Each landing sends a ripple through the words already there.
                    move.ScaleX = move.ScaleY = 0.85 + 0.15 * ease + pop;
                    move.TranslateY = size * 0.4 * rest;
                    for (int j = i + 1; j < count; j++)
                    {
                        double since = time - words[j].Start;
                        if (since < 0 || since > 0.8 || Line.RevealAll) continue;
                        double d = Math.Abs(j - i);
                        double wave = Math.Sin(Math.Clamp(since * 6 - d * 0.9, 0, Math.PI)) * Math.Exp(-d * 0.6) * (1 - since / 0.8);
                        move.TranslateY -= wave * size * 0.18;
                    }
                    break;

                case LyricStyle.Converge:
                    // Words fly together from the edges of the screen.
                    double from = (w.Column == 0 ? (w.Random - 0.5) : w.Column) * Area.Width * 0.45;
                    move.TranslateX = from * rest;
                    move.TranslateY = (w.Random - 0.5) * Area.Height * 0.3 * rest;
                    move.ScaleX = move.ScaleY = 1.6 - 0.6 * ease + pop;
                    opacity = Math.Min(1, p * 2.5);
                    break;
            }
            w.Text.Opacity = opacity;
        }
    }

    /// <summary>Each style exits in its own direction.</summary>
    public override void Leave(double t)
    {
        double e = t * t;
        Opacity = Math.Pow(1 - t, 1.6);
        var exit = new CompositeTransform();
        switch (Look.Style)
        {
            case LyricStyle.Bounce:
                exit.TranslateY = -Area.Height * 0.12 * e;
                break;
            case LyricStyle.Slide:
                exit.TranslateX = -Area.Width * 0.12 * e;
                break;
            case LyricStyle.Swing:
                exit.TranslateY = Area.Height * 0.15 * e;
                exit.Rotation = 4 * e;
                break;
            case LyricStyle.Flip:
                exit.ScaleY = 1 - 0.9 * e;
                break;
            case LyricStyle.Converge:
            case LyricStyle.Orbit:
                exit.ScaleX = exit.ScaleY = 1 + 0.5 * e;
                break;
            default:
                exit.ScaleX = exit.ScaleY = 1 - 0.08 * e;
                break;
        }
        RenderTransformOrigin = new Point(0.5, 0.5);
        RenderTransform = exit;
    }

    private static Color Mix(Color a, Color b, double t)
    {
        t = Math.Clamp(t, 0, 1);
        return Color.FromArgb((byte)(a.A + (b.A - a.A) * t), (byte)(a.R + (b.R - a.R) * t), (byte)(a.G + (b.G - a.G) * t), (byte)(a.B + (b.B - a.B) * t));
    }
}
