using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;
using Windows.UI;

namespace NotchWave.Desktop;

/// <summary>
/// Chrome: the words as polished liquid metal — bubbly lower case cast in silver, with a
/// white highlight along the top, a dark reflected horizon across the middle, a bevelled
/// edge, and a hint of the album's colour in the reflections. A glint of light sweeps across
/// the word being sung.
///
/// The words stack in three places down the middle: the one being sung big in the centre,
/// the one before it small above, and the next one waiting below, blurred and faint. As each
/// word is sung the stack rolls up: the next word rises into the middle, sharpening and
/// growing into chrome, while the old one shrinks away upwards. Every frame comes from the
/// playback position alone.
/// </summary>
internal sealed class ChromeScene : LyricScene
{
    private sealed class Word
    {
        public required Grid View;
        public required CompositeTransform Move;
        public required Grid Metal;            // the sharp chrome layers
        public required Grid Haze;             // soft copies: the blur
        public required TextBlock[] HazeCopies;
        public required GradientStop[] Glint;  // the sweeping light: before, peak, after
        public double Start;
        public double Height;
    }

    private static readonly FontFamily Face = new("Arial Rounded MT Bold, Segoe UI Variable Display, Segoe UI");
    private const double Roll = 0.38; // seconds for the stack to roll on to the next word

    private readonly List<Word> words = new();
    private readonly double gapAbove, gapBelow;

    public ChromeScene(LineInfo line, Size area, LyricsLook look) : base(line, area, look)
    {
        string[] tokens = Typo.Words(line.Text);
        if (tokens.Length == 0) return;
        var timing = Typo.Timing(line, tokens);
        double size = area.Height * 0.2;
        gapAbove = area.Height * 0.2;
        gapBelow = area.Height * 0.2;
        Color tint = look.Colors[0];

        for (int i = 0; i < tokens.Length; i++)
        {
            string text = tokens[i].ToLowerInvariant();
            var probe = Typo.Block(text, size, Face, FontWeights.Bold, look.Ink);
            double wordSize = probe.FontSize; // set smaller if the word is too wide
            words.Add(Build(text, wordSize, tint, line.RevealAll ? -1 : timing.Start[i], probe.DesiredSize.Height));
            Children.Add(words[^1].View);
        }
        Update(line.Start);
    }

    private Word Build(string text, double size, Color tint, double start, double height)
    {
        TextBlock Copy(Brush brush, double dx, double dy)
        {
            var b = Typo.Block(text, size, Face, FontWeights.Bold, Blank);
            b.Foreground = brush;
            b.HorizontalAlignment = HorizontalAlignment.Center;
            b.VerticalAlignment = VerticalAlignment.Center;
            b.RenderTransform = new TranslateTransform { X = dx, Y = dy };
            return b;
        }

        // ----- the metal: shadow, bevel, rim light, the chrome itself, and the glint -----
        var metal = new Grid();
        metal.Children.Add(Copy(new SolidColorBrush(Color.FromArgb(120, 20, 20, 30)), size * 0.01, size * 0.06));   // soft drop shadow
        metal.Children.Add(Copy(new SolidColorBrush(Color.FromArgb(255, 70, 70, 82)), size * 0.012, size * 0.024)); // the bevel's dark lower edge
        metal.Children.Add(Copy(new SolidColorBrush(Color.FromArgb(230, 255, 255, 255)), -size * 0.01, -size * 0.016)); // the rim light, top left

        var chrome = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(0, 1) };
        chrome.GradientStops.Add(new GradientStop { Offset = 0.0, Color = Color.FromArgb(255, 255, 255, 255) });
        chrome.GradientStops.Add(new GradientStop { Offset = 0.28, Color = Mix(Color.FromArgb(255, 228, 228, 236), tint, 0.18) });
        chrome.GradientStops.Add(new GradientStop { Offset = 0.47, Color = Color.FromArgb(255, 140, 140, 152) });
        chrome.GradientStops.Add(new GradientStop { Offset = 0.53, Color = Color.FromArgb(255, 62, 62, 74) });   // the dark horizon
        chrome.GradientStops.Add(new GradientStop { Offset = 0.64, Color = Color.FromArgb(255, 176, 176, 188) });
        chrome.GradientStops.Add(new GradientStop { Offset = 0.84, Color = Color.FromArgb(255, 244, 244, 250) });
        chrome.GradientStops.Add(new GradientStop { Offset = 1.0, Color = Mix(Color.FromArgb(255, 235, 235, 242), tint, 0.35) }); // the room's colour, reflected
        metal.Children.Add(Copy(chrome, 0, 0));

        var glint = new GradientStop[]
        {
            new() { Offset = -0.4, Color = Color.FromArgb(0, 255, 255, 255) },
            new() { Offset = -0.3, Color = Color.FromArgb(200, 255, 255, 255) },
            new() { Offset = -0.2, Color = Color.FromArgb(0, 255, 255, 255) },
        };
        var sweep = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(1, 0.35) };
        foreach (var g in glint) sweep.GradientStops.Add(g);
        metal.Children.Add(Copy(sweep, 0, 0));

        // ----- the haze: soft pale copies spread in a ring, for the blurred next word -----
        var haze = new Grid();
        var hazeCopies = new TextBlock[8];
        for (int k = 0; k < hazeCopies.Length; k++)
        {
            hazeCopies[k] = Copy(new SolidColorBrush(Color.FromArgb(255, 200, 200, 210)), 0, 0);
            haze.Children.Add(hazeCopies[k]);
        }

        var view = new Grid
        {
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            RenderTransformOrigin = new Point(0.5, 0.5),
            IsHitTestVisible = false,
        };
        var move = new CompositeTransform();
        view.RenderTransform = move;
        view.Children.Add(haze);
        view.Children.Add(metal);
        return new Word { View = view, Move = move, Metal = metal, Haze = haze, HazeCopies = hazeCopies, Glint = glint, Start = start, Height = height };
    }

    private static readonly Color Blank = Color.FromArgb(0, 255, 255, 255); // replaced by each copy's own brush

    public override void Update(TimeSpan position)
    {
        if (words.Count == 0) return;
        double into = Into(position);

        // How far the stack has rolled: 2.4 = rolling from the third word to the fourth.
        int current = 0;
        for (int i = 0; i < words.Count; i++) if (words[i].Start < 0 || into >= words[i].Start) current = i;
        bool begun = words[0].Start < 0 || into >= words[0].Start;
        double since = words[current].Start < 0 ? Roll : into - words[current].Start;
        double rolled = current - 1 + Typo.EaseOutCubic(Math.Clamp(since / Roll, 0, 1));
        if (!begun) rolled = -1; // before the first word: it waits below

        // The glint sweeps across every couple of seconds.
        double c = ((position.TotalSeconds * 0.45) % 1.0) * 1.8 - 0.4;

        foreach (var (w, i) in words.Select((w, i) => (w, i)))
        {
            double rel = i - rolled; // 0 centre, -1 above, +1 below
            if (rel <= -2 || rel >= 2)
            {
                w.View.Visibility = Visibility.Collapsed;
                continue;
            }
            w.View.Visibility = Visibility.Visible;

            // Place: rising through the slots, small above, big in the middle, smaller below.
            double y = rel < 0 ? rel * gapAbove : rel * gapBelow;
            double scale = rel < 0 ? 1 - 0.58 * Math.Min(1, -rel) : 1 - 0.5 * Math.Min(1, rel);
            double fade = rel < -1 ? 2 + rel : rel > 1 ? 2 - rel : 1;
            w.Move.TranslateY = y;
            w.Move.ScaleX = w.Move.ScaleY = scale;
            w.View.Opacity = fade * (rel < 0 ? 0.8 : 1);

            // Below the middle it's blurred: the chrome gives way to soft haze.
            double blur = Math.Clamp(rel, 0, 1);
            w.Metal.Opacity = 1 - 0.9 * blur;
            w.Haze.Visibility = blur > 0.02 ? Visibility.Visible : Visibility.Collapsed;
            if (blur > 0.02)
            {
                double spread = blur * w.Height * 0.09;
                for (int k = 0; k < w.HazeCopies.Length; k++)
                {
                    double a = k * Math.PI * 2 / w.HazeCopies.Length;
                    var t = (TranslateTransform)w.HazeCopies[k].RenderTransform;
                    t.X = Math.Cos(a) * spread;
                    t.Y = Math.Sin(a) * spread;
                    w.HazeCopies[k].Opacity = 0.16 * blur;
                }
            }

            // Only the word in the middle catches the light.
            bool lit = Math.Abs(rel) < 0.5;
            w.Glint[0].Offset = c - 0.12;
            w.Glint[1].Offset = c;
            w.Glint[2].Offset = c + 0.12;
            w.Glint[1].Color = Color.FromArgb((byte)(lit ? 200 : 0), 255, 255, 255);
        }
    }

    private static Color Mix(Color a, Color b, double t) => Color.FromArgb(
        (byte)(a.A + (b.A - a.A) * t), (byte)(a.R + (b.R - a.R) * t),
        (byte)(a.G + (b.G - a.G) * t), (byte)(a.B + (b.B - a.B) * t));
}
