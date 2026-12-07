using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Windows.Foundation;
using Windows.UI;

namespace NotchWave.Desktop;

/// <summary>
/// A style that carries on from line to line instead of being replaced: the canvas hands it
/// the next line, and it returns false when it would rather start afresh (after a seek).
/// </summary>
internal interface IContinuousScene
{
    bool Continue(LineInfo line);
}

/// <summary>
/// String: one glowing line across the screen from edge to edge, gently rising and dipping
/// like a plucked string, and the lyrics riding along it like beads — each word tilted to
/// the curve where it sits. The words flow from right to left with the song: the one being
/// sung swells, brightens and lifts off the string at the singing point; sung words shrink
/// and fade away to the left; the words to come wait dimmer on the right.
///
/// Like Metro it's one string for the whole song: the next line is already on it ahead
/// while this one plays, so nothing fades between lines. The flow is smoothed over a short
/// window (the word timings are known ahead), so fast lyrics glide instead of jumping.
/// Every frame comes from the playback position alone.
/// </summary>
internal sealed class StringScene : LyricScene, IContinuousScene
{
    private sealed class Word
    {
        public required TextBlock Text;
        public required CompositeTransform Move;
        public required SolidColorBrush Paint;
        public double U;      // where the word's middle sits along the string (base pixels)
        public double W, H;   // its size at the base size
        public double Start;  // song time (s) it's sung (∞ while not yet known)
        public double Known;  // song time (s) it was added
        public bool Gone;
    }

    private const double MinGlide = 0.15, Smooth = 0.6;
    private const double Grow = 0.65;    // how much bigger the sung word is
    private const int LinePoints = 90;

    private readonly List<Word> words = new();
    private readonly Canvas stage = new() { IsHitTestVisible = false };
    private readonly Polyline glow = new(), core = new();
    private readonly LyricsLook look;
    private readonly double size, gap, viewW, viewH, headX;
    private double nextU, lastLineStart;
    private int pendingFrom = -1;
    private string[] pendingWords = Array.Empty<string>();

    public StringScene(LineInfo line, Size area, LyricsLook look) : base(line, area, look)
    {
        this.look = look;
        viewW = area.Width;
        viewH = area.Height;
        size = area.Height * 0.06;
        gap = size * 0.55;
        headX = area.Width * 0.45;

        // The string: a soft glow in the album's colour round a thin bright core.
        glow.Stroke = new SolidColorBrush(Typo.WithAlpha(look.Colors[0], 70));
        glow.StrokeThickness = size * 0.28;
        core.Stroke = new SolidColorBrush(Typo.WithAlpha(look.Ink, 230));
        core.StrokeThickness = Math.Max(1.5, size * 0.05);
        foreach (var p in new[] { glow, core })
        {
            p.StrokeLineJoin = PenLineJoin.Round;
            stage.Children.Add(p);
        }
        Children.Add(stage);

        AddLine(line);
        AddNext(line);
        Update(line.Start);
    }

    public bool Continue(LineInfo line)
    {
        if (line.Start.TotalSeconds <= lastLineStart) return false;
        if (pendingFrom >= 0)
        {
            if (!Typo.Words(line.Text).SequenceEqual(pendingWords)) return false; // a jump: start afresh
            Time(line, pendingFrom);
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
        int from = words.Count;
        AddWords(Typo.Words(line.Text), line.Start.TotalSeconds);
        Time(line, from);
    }

    /// <summary>The line after this one, on the string ahead, untimed until it starts.</summary>
    private void AddNext(LineInfo line)
    {
        string? next = line.After != null ? line.After.FirstOrDefault() : line.Next;
        if (string.IsNullOrWhiteSpace(next)) return; // the end of the song
        string[] tokens = Typo.Words(next);
        if (tokens.Length == 0) return;
        pendingFrom = words.Count;
        pendingWords = tokens;
        AddWords(tokens, line.Start.TotalSeconds);
        words[pendingFrom].Start = line.End.TotalSeconds; // its first word comes as this line ends
    }

    private void Time(LineInfo line, int from)
    {
        lastLineStart = line.Start.TotalSeconds;
        string[] tokens = Typo.Words(line.Text);
        var timing = Typo.Timing(line, tokens);
        for (int i = 0; i < tokens.Length && from + i < words.Count; i++)
            words[from + i].Start = line.Start.TotalSeconds + (line.RevealAll ? 0 : timing.Start[i]);
    }

    private void AddWords(string[] tokens, double known)
    {
        foreach (var token in tokens)
        {
            var paint = new SolidColorBrush(look.Ink);
            var text = Typo.Block(token, size, Typo.Display, FontWeights.Bold, look.Ink);
            text.Foreground = paint;
            var move = new CompositeTransform();
            text.RenderTransform = move;
            text.RenderTransformOrigin = new Point(0.5, 0.9); // turns and grows from where it sits on the string
            double w = text.DesiredSize.Width;
            if (words.Count > 0) nextU += gap + w / 2; else nextU = w / 2;
            stage.Children.Add(text);
            words.Add(new Word
            {
                Text = text,
                Move = move,
                Paint = paint,
                U = nextU,
                W = w,
                H = text.DesiredSize.Height,
                Start = double.PositiveInfinity,
                Known = known,
            });
            nextU += w / 2;
        }
    }

    /// <summary>The string's height at <paramref name="x"/>: two slow waves and a long sweep down to the right.</summary>
    private double Wave(double x, double t)
    {
        double u = x / viewW;
        return viewH * 0.55
            + viewH * 0.045 * Math.Sin(u * Math.PI * 2.2 + t * 0.5)
            + viewH * 0.02 * Math.Sin(u * Math.PI * 5.4 - t * 0.8 + 1.3)
            + viewH * 0.16 * Math.Pow(u - 0.45, 3) * 4;
    }

    private (double Leave, double Arrive) Run(int k)
    {
        double leave = Math.Max(words[k].Start, words[k + 1].Known);
        double arrive = Math.Max(words[k + 1].Start, leave + MinGlide);
        return (leave, arrive);
    }

    /// <summary>Where the singing point is along the string at <paramref name="time"/>, word to word.</summary>
    private double Head(double time)
    {
        double head = words[0].U;
        for (int k = 0; k + 1 < words.Count; k++)
        {
            var (leave, arrive) = Run(k);
            if (time < leave) break;
            if (time >= arrive) { head = words[k + 1].U; continue; }
            head = words[k].U + (words[k + 1].U - words[k].U) * (time - leave) / (arrive - leave);
            break;
        }
        return head;
    }

    public override void Update(TimeSpan position)
    {
        if (words.Count == 0) return;
        double now = position.TotalSeconds;

        // The singing point, smoothed over a short window round now.
        double head = 0;
        for (int k = 0; k < 9; k++) head += Head(now + (k / 8.0 - 0.5) * Smooth);
        head /= 9;

        // The string.
        var glowPoints = new PointCollection();
        var corePoints = new PointCollection();
        for (int k = 0; k <= LinePoints; k++)
        {
            double x = -viewW * 0.05 + viewW * 1.1 * k / LinePoints;
            var p = new Point(x, Wave(x, now));
            glowPoints.Add(p);
            corePoints.Add(p);
        }
        glow.Points = glowPoints;
        core.Points = corePoints;

        // How big each word is: largest at the singing point.
        var scale = new double[words.Count];
        int anchor = 0;
        double best = double.MaxValue;
        for (int i = 0; i < words.Count; i++)
        {
            double d = (words[i].U - head) / (words[i].W * 0.6 + size * 1.5);
            scale[i] = 1 + Grow * Math.Exp(-d * d);
            if (!words[i].Gone && Math.Abs(words[i].U - head) < best) { best = Math.Abs(words[i].U - head); anchor = i; }
        }

        // Lay the words along the string from the one nearest the singing point outwards,
        // so a swelling word pushes its neighbours aside instead of overlapping them.
        var centre = new double[words.Count];
        centre[anchor] = headX + (words[anchor].U - head) * scale[anchor];
        for (int i = anchor + 1; i < words.Count; i++)
            centre[i] = centre[i - 1] + words[i - 1].W * scale[i - 1] / 2 + gap + words[i].W * scale[i] / 2;
        for (int i = anchor - 1; i >= 0; i--)
            centre[i] = centre[i + 1] - words[i + 1].W * scale[i + 1] / 2 - gap - words[i].W * scale[i] / 2;

        for (int i = 0; i < words.Count; i++)
        {
            var w = words[i];
            if (w.Gone) continue;
            double x = centre[i];
            if (x < -viewW * 0.25)
            {
                // Well off the left: done with it.
                stage.Children.Remove(w.Text);
                w.Gone = true;
                continue;
            }
            bool onScreen = x - w.W * scale[i] / 2 < viewW * 1.05;
            w.Text.Visibility = onScreen ? Visibility.Visible : Visibility.Collapsed;
            if (!onScreen) continue;

            double y = Wave(x, now);
            double slope = (Wave(x + 4, now) - Wave(x - 4, now)) / 8;
            double lift = (scale[i] - 1) / Grow * w.H * 0.55; // the sung word rises off the string

            Canvas.SetLeft(w.Text, x - w.W / 2);
            Canvas.SetTop(w.Text, y - w.H * 0.9 - size * 0.12);
            w.Move.ScaleX = w.Move.ScaleY = scale[i];
            w.Move.Rotation = Math.Atan(slope) * 180 / Math.PI;
            w.Move.TranslateY = -lift;

            // Bright at the singing point; sung words fade away to the left, the rest wait dimmer.
            double near = (scale[i] - 1) / Grow;
            double sungFade = x < headX ? Math.Clamp(1 - (headX - x) / (viewW * 0.45), 0, 1) : 1;
            double alpha = (0.5 + 0.5 * near) * sungFade;
            w.Paint.Color = Typo.WithAlpha(look.Ink, (byte)(255 * alpha));
        }
    }
}
