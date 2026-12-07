using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;
using Windows.UI;

namespace NotchWave.Desktop;

/// <summary>
/// Rush: the words fly straight out of the screen at you. Each one starts as a tiny speck in
/// the middle, far away, and comes straight towards you, growing; it's sharp and bright in
/// the centre just as it's sung — then it keeps coming, swells past the edges of the screen
/// with a zoom blur, and is gone. Each word has a path of its own, a little off the middle
/// (like things that fly past you in real life): the next words wait spread round the centre
/// in the distance and drift in to it as they arrive, the sung word is exactly in the centre,
/// and once sung it carries on along its path and veers away to one side as it passes — so the
/// words never pile up on top of each other. Bold italic, so they lean into the speed.
///
/// Like Metro and String it carries on through the song: the next line is already queued in
/// the distance while this one plays, and the flow is smoothed over a short window (the word
/// timings are known ahead), so fast lyrics fly rather than jump. Every frame comes from the
/// playback position alone.
/// </summary>
internal sealed class RushScene : LyricScene, IContinuousScene
{
    private sealed class Word
    {
        public required Grid View;
        public required TextBlock Text;
        public required TextBlock[] Streaks; // the motion blur: copies trailing back along its path
        public double W, H;
        public double Start;  // song time (s) it's sung (∞ while not yet known)
        public double Known;  // song time (s) it was added
        public bool Gone;
    }

    private const double MinGlide = 0.15, Smooth = 0.5;
    private const double Behind = -1.1, Ahead = 3.5; // how many words either side of the focus are on screen
    private const double GoldenAngle = 2.39996;      // each word's path turns this far from the last one's

    private readonly List<Word> words = new();
    private readonly Canvas stage = new() { IsHitTestVisible = false };
    private readonly LyricsLook look;
    private readonly double size, viewW, viewH;
    private readonly Point focus;
    private double lastLineStart;
    private int pendingFrom = -1;
    private string[] pendingWords = Array.Empty<string>();

    public RushScene(LineInfo line, Size area, LyricsLook look) : base(line, area, look)
    {
        this.look = look;
        viewW = area.Width;
        viewH = area.Height;
        size = area.Height * 0.11;
        focus = new Point(area.Width / 2, area.Height / 2); // where everything comes from, and where it's read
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

    /// <summary>The line after this one, queued in the distance, untimed until it starts.</summary>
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

    private TextBlock Text(string token)
    {
        var b = Typo.Block(token, size, Typo.Display, FontWeights.Black, look.Ink);
        b.FontStyle = Windows.UI.Text.FontStyle.Italic;
        b.HorizontalAlignment = HorizontalAlignment.Center;
        b.VerticalAlignment = VerticalAlignment.Center;
        b.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        return b;
    }

    private void AddWords(string[] tokens, double known)
    {
        foreach (var token in tokens)
        {
            var text = Text(token);
            var streaks = new TextBlock[6];
            var view = new Grid { RenderTransformOrigin = new Point(0.5, 0.5), RenderTransform = new ScaleTransform() };
            for (int k = 0; k < streaks.Length; k++)
            {
                streaks[k] = Text(token);
                streaks[k].RenderTransform = new ScaleTransform();
                streaks[k].RenderTransformOrigin = new Point(0.5, 0.5);
                view.Children.Add(streaks[k]);
            }
            view.Children.Add(text);
            view.Visibility = Visibility.Collapsed;
            words.Add(new Word
            {
                View = view,
                Text = text,
                Streaks = streaks,
                W = text.DesiredSize.Width,
                H = text.DesiredSize.Height,
                Start = double.PositiveInfinity,
                Known = known,
            });
            // Far words first in the drawing order, so nearer ones pass in front of them.
            stage.Children.Insert(0, view);
        }
    }

    private (double Leave, double Arrive) Run(int k)
    {
        double leave = Math.Max(words[k].Start, words[k + 1].Known);
        double arrive = Math.Max(words[k + 1].Start, leave + MinGlide);
        return (leave, arrive);
    }

    /// <summary>Which word is at the focus at <paramref name="time"/>: 3.5 = halfway from the fourth word to the fifth.</summary>
    private double Head(double time)
    {
        double head = 0;
        for (int k = 0; k + 1 < words.Count; k++)
        {
            var (leave, arrive) = Run(k);
            if (time < leave) break;
            if (time >= arrive) { head = k + 1; continue; }
            head = k + (time - leave) / (arrive - leave);
            break;
        }
        return head;
    }

    public override void Update(TimeSpan position)
    {
        if (words.Count == 0) return;
        double now = position.TotalSeconds;
        double head = 0;
        for (int k = 0; k < 9; k++) head += Head(now + (k / 8.0 - 0.5) * Smooth);
        head /= 9;

        for (int i = 0; i < words.Count; i++)
        {
            var w = words[i];
            if (w.Gone) continue;
            double rel = i - head; // 0 at the focus, above 0 still to come, below 0 rushing past
            if (rel < Behind)
            {
                stage.Children.Remove(w.View); // flown past: done with it
                w.Gone = true;
                continue;
            }
            bool shown = rel <= Ahead;
            w.View.Visibility = shown ? Visibility.Visible : Visibility.Collapsed;
            if (!shown) continue;

            // Straight towards you: a speck in the distance, normal size in the centre, huge as it passes.
            double scale = rel >= 0 ? Math.Exp(-rel * 0.95) : Math.Exp(-rel * 1.7);

            // Its own path: off to one side in the distance, the centre when sung, away to that
            // side again as it passes (so the words never stack up on each other).
            double turn = i * GoldenAngle;
            double dirX = Math.Cos(turn), dirY = Math.Sin(turn) * 0.65;
            double shortSide = Math.Min(viewW, viewH);
            double off = rel >= 0 ? shortSide * 0.3 * (1 - scale) : shortSide * 0.16 * (scale - 1);
            double x = focus.X + dirX * off, y = focus.Y + dirY * off;

            Canvas.SetLeft(w.View, x - w.W / 2);
            Canvas.SetTop(w.View, y - w.H / 2);
            var s = (ScaleTransform)w.View.RenderTransform;
            s.ScaleX = s.ScaleY = scale;

            // Faint in the distance, full at the focus, fading as it rushes off.
            double opacity = rel >= 0
                ? Math.Max(0, Math.Exp(-rel * 1.1) * (rel > Ahead - 1 ? Ahead - rel : 1)) * (rel > 0.4 ? 0.5 : 1)
                : Math.Pow(Math.Clamp(1 + rel / -Behind, 0, 1), 1.6); // passing words fade fast
            w.View.Opacity = opacity;

            // Zoom blur once it's past the focus: smaller copies trailing back towards the
            // centre it came from, longer the faster it goes.
            double blur = Math.Clamp(-rel * 1.2, 0, 1.4);
            w.Text.Opacity = 1 - Math.Min(0.7, blur * 0.5);
            for (int k = 0; k < w.Streaks.Length; k++)
            {
                double f = (k + 1) / (double)w.Streaks.Length;
                var t = (ScaleTransform)w.Streaks[k].RenderTransform;
                t.ScaleX = t.ScaleY = 1 - blur * 0.16 * f;
                w.Streaks[k].Opacity = blur > 0.02 ? 0.24 * (1 - f * 0.55) : 0;
            }
        }
    }
}
