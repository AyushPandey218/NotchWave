using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Windows.Foundation;
using Windows.UI;

namespace NotchWave.Desktop;

/// <summary>
/// Origami: every word is printed on a little card of paper that unfolds as it's sung. The
/// card arrives folded: its middle panel flips up flat, then the side panels swing open on
/// their creases one after another, shading as they turn, with a soft shadow underneath. The
/// back of a panel is blank paper, so the word only shows once it's open. The word being sung
/// lifts a little. When the line ends the cards tip back and fold away.
/// Every frame comes from the playback position alone.
/// </summary>
internal sealed class OrigamiScene : LyricScene
{
    private sealed class Panel
    {
        public required Grid View;
        public required PlaneProjection Hinge;
        public required UIElement Print;      // the word on this panel (hidden from behind)
        public required Rectangle Shade;
        public double From;                   // degrees it starts folded at
        public bool AroundX;                  // the middle panel flips up; the sides swing on their creases
        public double Delay;                  // seconds after the word starts
    }

    private sealed class Card
    {
        public readonly List<Panel> Panels = new();
        public required Grid View;
        public required TranslateTransform Lift;
        public required Border Shadow;
        public double Start, End;
    }

    private const double Unfold = 0.3; // seconds for each panel

    private readonly List<Card> cards = new();
    private readonly PlaneProjection tipBack = new();

    public OrigamiScene(LineInfo line, Size area, LyricsLook look) : base(line, area, look)
    {
        string[] tokens = Typo.Words(line.Text);
        if (tokens.Length == 0) return;
        var timing = Typo.Timing(line, tokens);
        bool light = (look.Ink.R + look.Ink.G + look.Ink.B) / 3 < 128; // the White background
        Color paper = light ? Color.FromArgb(255, 236, 231, 220) : Color.FromArgb(255, 245, 241, 232);
        Color printInk = Color.FromArgb(255, 30, 28, 26);

        // Find the size that fits: at most 3 rows of cards.
        double fontSize = area.Height * 0.1;
        List<List<TextBlock>> rows;
        while (true)
        {
            rows = Typo.Pack(tokens.Select(t => Typo.Block(t, fontSize, Typo.Serif, FontWeights.Bold, printInk)).ToList(), area.Width * 0.78, fontSize * 0.9);
            double h = rows.Count * fontSize * 1.9;
            if ((rows.Count <= 3 && h <= area.Height * 0.75) || fontSize < 18) break;
            fontSize *= 0.9;
        }

        var stack = new StackPanel { Spacing = fontSize * 0.45, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        int index = 0;
        foreach (var row in rows)
        {
            var rowPanel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = fontSize * 0.4, HorizontalAlignment = HorizontalAlignment.Center };
            foreach (var measured in row)
            {
                double padX = fontSize * 0.4, padY = fontSize * 0.22;
                double cw = measured.DesiredSize.Width + padX * 2, ch = measured.DesiredSize.Height + padY * 2;
                Color tint = Mix(paper, look.Colors[index % look.Colors.Count], 0.1); // each card a touch of the album's colours
                int count = cw > ch * 2.2 ? 3 : 2;
                double pw = cw / count;

                var lift = new TranslateTransform();
                var cardView = new Grid { Width = cw, Height = ch, RenderTransform = lift };
                var shadow = new Border
                {
                    Width = cw,
                    Height = ch,
                    CornerRadius = new CornerRadius(3),
                    Background = new SolidColorBrush(Color.FromArgb(70, 0, 0, 0)),
                    RenderTransform = new TranslateTransform { X = fontSize * 0.06, Y = fontSize * 0.12 },
                };
                cardView.Children.Add(shadow);
                var panels = new StackPanel { Orientation = Orientation.Horizontal };
                var card = new Card { View = cardView, Lift = lift, Shadow = shadow, Start = line.RevealAll ? -1 : timing.Start[index], End = timing.End[index] };
                for (int k = 0; k < count; k++)
                {
                    // The whole card printed once per panel, each panel showing its own slice.
                    var print = new Grid { Width = cw, Height = ch, RenderTransform = new TranslateTransform { X = -k * pw } };
                    var word = Typo.Block(measured.Text, measured.FontSize, Typo.Serif, FontWeights.Bold, printInk);
                    word.HorizontalAlignment = HorizontalAlignment.Center;
                    word.VerticalAlignment = VerticalAlignment.Center;
                    print.Children.Add(word);
                    var shade = new Rectangle { Fill = new SolidColorBrush(Color.FromArgb(255, 0, 0, 0)), Opacity = 0 };
                    var view = new Grid
                    {
                        Width = pw,
                        Height = ch,
                        Background = new SolidColorBrush(tint),
                        Clip = new RectangleGeometry { Rect = new Rect(0, 0, pw, ch) },
                    };
                    view.Children.Add(print);
                    view.Children.Add(shade);
                    // A faint crease line between panels.
                    if (k > 0) view.Children.Add(new Rectangle { Width = 1, HorizontalAlignment = HorizontalAlignment.Left, Fill = new SolidColorBrush(Color.FromArgb(40, 0, 0, 0)) });

                    bool middle = count == 3 ? k == 1 : k == 0;
                    var hinge = new PlaneProjection
                    {
                        CenterOfRotationX = middle ? 0.5 : k < (count == 3 ? 1 : 0) ? 1 : 0, // side panels turn on the crease next to the middle
                        CenterOfRotationY = 0.5,
                    };
                    view.Projection = hinge;
                    panels.Children.Add(view);
                    card.Panels.Add(new Panel
                    {
                        View = view,
                        Hinge = hinge,
                        Print = print,
                        Shade = shade,
                        From = middle ? 90 : k == 0 ? -170 : 170,
                        AroundX = middle,
                        Delay = middle ? 0 : (k == 0 ? 0.14 : 0.26),
                    });
                }
                cardView.Children.Add(panels);
                rowPanel.Children.Add(cardView);
                cards.Add(card);
                index++;
            }
            stack.Children.Add(rowPanel);
        }
        stack.Projection = tipBack;
        Children.Add(stack);
        Update(line.Start);
    }

    public override void Update(TimeSpan position)
    {
        double into = Into(position);
        foreach (var card in cards)
        {
            bool started = card.Start < 0 || into >= card.Start;
            card.View.Opacity = started ? 1 : 0;
            if (!started) continue;
            double opened = 0;
            foreach (var p in card.Panels)
            {
                double t = card.Start < 0 ? 1 : Math.Clamp((into - card.Start - p.Delay) / Unfold, 0, 1);
                double angle = p.From * (1 - Typo.EaseOutBack(t, 1.2));
                if (p.AroundX) p.Hinge.RotationX = angle; else p.Hinge.RotationY = angle;
                // From behind it's blank paper; turning, it shades.
                p.Print.Opacity = Math.Abs(angle) > 90 ? 0 : 1;
                p.Shade.Opacity = 0.4 * Math.Abs(Math.Sin(angle * Math.PI / 180));
                p.View.Opacity = t > 0 ? 1 : 0;
                opened += t;
            }
            opened /= card.Panels.Count;
            card.Shadow.Opacity = opened;
            bool singing = card.Start >= 0 && into >= card.Start && into < card.End;
            card.Lift.Y = singing ? -card.View.Height * 0.08 : 0; // the word being sung lifts a little
        }
    }

    /// <summary>The cards tip back and fold away.</summary>
    public override void Leave(double t)
    {
        Opacity = Math.Pow(1 - t, 1.5);
        tipBack.RotationX = 75 * t * t;
    }

    private static Color Mix(Color a, Color b, double t) => Color.FromArgb(
        (byte)(a.A + (b.A - a.A) * t), (byte)(a.R + (b.R - a.R) * t),
        (byte)(a.G + (b.G - a.G) * t), (byte)(a.B + (b.B - a.B) * t));
}
