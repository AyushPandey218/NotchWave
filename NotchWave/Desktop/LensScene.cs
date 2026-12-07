using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;
using Windows.UI;

namespace NotchWave.Desktop;

/// <summary>
/// Lens: one word at a time, big and in focus in the middle, set in a tag of the
/// accent colour. The word just sung shrinks away up and to the side, losing its tag;
/// the next one waits below in a small tag. When its moment comes it zooms into
/// focus, like a lens pulling focus from word to word.
///
/// Each word's place is worked out from its distance <c>d</c> to the word in focus:
/// d = -1 just sung, 0 in focus, +1 next. Positions, sizes and the tag blend between
/// those keyframes, so seeking always gives the same frame.
/// </summary>
internal sealed class LensScene : LyricScene
{
    private sealed class Word
    {
        public required Grid Holder;
        public required Border Tag;
        public required TextBlock Text;
        public required SolidColorBrush Ink;
        public required CompositeTransform Move;
        public double Start;
        public double Fit;      // shrink for long words so they fit across the screen
        public double JitterX, JitterY, Lean;
        public bool Boxed;      // one of the few words that gets the tag
    }

    private readonly List<Word> words = new();
    private readonly Color accent, onAccent;
    private const double FocusPull = 0.24; // seconds for focus to move to the next word

    public LensScene(LineInfo line, Size area, LyricsLook look) : base(line, area, look)
    {
        accent = look.Colors.Count > 0 ? look.Colors[0] : look.Ink;
        // Text inside the tag: near-black on a bright accent, white on a dark one.
        double lum = (0.299 * accent.R + 0.587 * accent.G + 0.114 * accent.B) / 255;
        onAccent = lum > 0.55 ? Color.FromArgb(255, 14, 16, 22) : Color.FromArgb(255, 255, 255, 255);

        var tokens = Typo.Words(line.Text);
        if (tokens.Length == 0) return;
        var rng = new Random(line.Seed);
        double size = area.Height * 0.30;
        var timing = Typo.Timing(line, tokens);
        int index = 0;

        var stage = new Grid { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        foreach (var token in tokens)
        {
            var ink = new SolidColorBrush(accent);
            var text = new TextBlock
            {
                Text = token,
                FontSize = size,
                FontWeight = FontWeights.Black,
                FontFamily = Typo.Display,
                Foreground = ink,
                IsColorFontEnabled = false,
                TextWrapping = TextWrapping.NoWrap,
                LineStackingStrategy = LineStackingStrategy.BlockLineHeight,
                LineHeight = size * 1.3, // room for the heavy face's capitals and tails, so nothing is clipped
            };
            text.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            double textWidth = text.DesiredSize.Width;
            var tag = new Border
            {
                Background = new SolidColorBrush(accent),
                CornerRadius = new CornerRadius(size * 0.06),
                Margin = new Thickness(-size * 0.10, -size * 0.02, -size * 0.10, -size * 0.04),
                Opacity = 0,
            };
            var holder = new Grid
            {
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                RenderTransformOrigin = new Point(0.5, 0.5),
            };
            holder.Children.Add(tag);
            holder.Children.Add(text);
            var move = new CompositeTransform();
            holder.RenderTransform = move;
            stage.Children.Add(holder);

            words.Add(new Word
            {
                Holder = holder,
                Tag = tag,
                Text = text,
                Ink = ink,
                Move = move,
                Start = timing.Start[index],
                Fit = Math.Min(1, area.Width * 0.78 / Math.Max(1, textWidth)),
                JitterX = rng.NextDouble() * 2 - 1,
                JitterY = rng.NextDouble() * 2 - 1,
                Lean = (rng.NextDouble() < 0.5 ? -1 : 1) * (2 + rng.NextDouble() * 4) * (0.5 + look.Tilt),
                // Only now and then: about one word in four, never two in a row.
                Boxed = rng.NextDouble() < 0.25 && (words.Count == 0 || !words[^1].Boxed),
            });
            index++;
        }
        Children.Add(stage);
        Update(line.Start);
    }

    public override void Update(TimeSpan position)
    {
        if (words.Count == 0) return;
        double time = Into(position);
        double focus = Focus(time);
        double w = Area.Width, h = Area.Height;
        double spread = 0.6 + Look.Scatter * 0.8;

        foreach (var (word, i) in words.Select((x, i) => (x, i)))
        {
            double d = i - focus;
            if (d < -2 || d > 2)
            {
                word.Holder.Opacity = 0;
                continue;
            }

            // Keyframes at d = -2, -1, 0, +1, +2.
            double x = Key(d, -0.26, -0.12 + word.JitterX * 0.05 * spread, word.JitterX * 0.02, 0.16 + word.JitterX * 0.05 * spread, 0.28) * w;
            double y = Key(d, -0.44, -0.27, 0.02 + word.JitterY * 0.02, 0.25, 0.42) * h;
            double scale = Key(d, 0.22, 0.40, 1.0, 0.26, 0.18) * word.Fit;
            double opacity = Key(d, 0, 0.72, 1, 1, 0);
            double lean = Key(d, word.Lean * 1.4, word.Lean, word.Lean * 0.25, -word.Lean, -word.Lean);
            double skew = Key(d, -10, -9, 0, -10, -10); // small words lean like italics

            var m = word.Move;
            m.TranslateX = x;
            m.TranslateY = y;
            m.ScaleX = m.ScaleY = scale;
            m.Rotation = lean;
            m.SkewX = skew;
            word.Holder.Opacity = opacity;

            // The tag (only on the few Boxed words): while it's next and while in focus; it fades off a word
            // as it leaves focus. Text inside it takes the dark (or white) ink.
            double tagged = !word.Boxed ? 0 : d < 0 ? Math.Clamp(1 + d, 0, 1) : d <= 1 ? 1 : Math.Clamp(2 - d, 0, 1);
            word.Tag.Opacity = tagged;
            word.Ink.Color = Mix(accent, onAccent, tagged);
        }
    }

    /// <summary>Which word is in focus, as a smooth number: 2.5 = halfway from word 2 to 3.</summary>
    private double Focus(double time)
    {
        if (Line.RevealAll) return words.Count - 1;
        int k = -1;
        for (int i = 0; i < words.Count; i++)
        {
            if (time >= words[i].Start) k = i;
        }
        if (k < 0) return -1; // before the first word: it waits as "next"
        double pull = Math.Clamp((time - words[k].Start) / FocusPull, 0, 1);
        return k - 1 + EaseOutBack(pull);
    }

    private static double EaseOutBack(double t)
    {
        const double c1 = 1.2, c3 = c1 + 1;
        return 1 + c3 * Math.Pow(t - 1, 3) + c1 * Math.Pow(t - 1, 2);
    }

    /// <summary>Blends the five keyframe values for d in -2..2.</summary>
    private static double Key(double d, double m2, double m1, double zero, double p1, double p2)
    {
        double[] k = { m2, m1, zero, p1, p2 };
        double at = Math.Clamp(d + 2, 0, 4);
        int i = Math.Min(3, (int)Math.Floor(at));
        double t = at - i;
        t = t * t * (3 - 2 * t); // smoothstep between keyframes
        return k[i] + (k[i + 1] - k[i]) * t;
    }

    private static Color Mix(Color a, Color b, double t) => Color.FromArgb(255,
        (byte)(a.R + (b.R - a.R) * t), (byte)(a.G + (b.G - a.G) * t), (byte)(a.B + (b.B - a.B) * t));
}
