using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;
using Windows.UI;

namespace NotchWave.Desktop;

/// <summary>
/// Tiles: the line as a row of frosted, rounded tiles across the middle of the screen,
/// one per word, each sized to fit its word. Every tile is there from the start and waits
/// empty until its word is sung; then it spins like a slot machine reel — a couple of the
/// line's other words roll down through it — and the word drops in from above and settles
/// with a little bounce. The tile lights up while its word is sung. Long lines wrap onto
/// more rows.
/// Every frame comes from the playback position alone.
/// </summary>
internal sealed class TilesScene : LyricScene
{
    private sealed class Tile
    {
        public required Grid View;
        public required ScaleTransform Pop;
        public required TextBlock Text;
        public required TextBlock[] Reel;   // the words that spin past before it lands
        public required SolidColorBrush Fill;
        public double Height;
        public double Start, End;
    }

    private const double Spin = 0.45; // seconds for the reel to spin and land

    private readonly List<Tile> tiles = new();
    private readonly Color fillRest, fillNow;

    public TilesScene(LineInfo line, Size area, LyricsLook look) : base(line, area, look)
    {
        string[] tokens = Typo.Words(line.Text);
        if (tokens.Length == 0) return;
        var timing = Typo.Timing(line, tokens);

        fillRest = Typo.WithAlpha(look.Ink, 24);
        fillNow = Typo.WithAlpha(look.Ink, 46);
        var edge = new SolidColorBrush(Typo.WithAlpha(look.Ink, 36));

        // Find the size that fits: at most 3 rows across most of the screen.
        double font = area.Height * 0.12;
        List<List<int>> rows;
        double[] widths;
        while (true)
        {
            double pad = font * 0.5, tileH = font * 1.7;
            widths = tokens.Select(t => Math.Max(tileH * 0.95, Word(t, font, look.Ink).DesiredSize.Width + pad * 2)).ToArray();
            rows = Rows(widths, area.Width * 0.86, font * 0.28);
            double height = rows.Count * tileH + (rows.Count - 1) * font * 0.28;
            if ((rows.Count <= 3 && height <= area.Height * 0.7) || font < 18) break;
            font *= 0.9;
        }
        double h = font * 1.7, gap = font * 0.28;

        var stack = new StackPanel
        {
            Spacing = gap,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        foreach (var row in rows)
        {
            var rowPanel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = gap, HorizontalAlignment = HorizontalAlignment.Center };
            foreach (int i in row)
            {
                var text = Word(tokens[i], font, look.Ink);
                // The reel: two of the line's other words (the same ones every time).
                var reel = new[]
                {
                    Word(tokens[(i + 1) % tokens.Length], font, look.Ink),
                    Word(tokens[(i + tokens.Length / 2 + 2) % tokens.Length], font, look.Ink),
                };
                var fill = new SolidColorBrush(fillRest);
                var pop = new ScaleTransform();
                var view = new Grid
                {
                    Width = widths[i],
                    Height = h,
                    CornerRadius = new CornerRadius(h * 0.17),
                    Background = fill,
                    BorderBrush = edge,
                    BorderThickness = new Thickness(Math.Max(1, font * 0.02)),
                    RenderTransform = pop,
                    RenderTransformOrigin = new Point(0.5, 0.5),
                    // The reel spins inside the tile, never outside it.
                    Clip = new RectangleGeometry { Rect = new Rect(0, 0, widths[i], h) },
                };
                foreach (var r in reel) view.Children.Add(r);
                view.Children.Add(text);
                rowPanel.Children.Add(view);
                tiles.Add(new Tile
                {
                    View = view,
                    Pop = pop,
                    Text = text,
                    Reel = reel,
                    Fill = fill,
                    Height = h,
                    Start = line.RevealAll ? -1 : timing.Start[i],
                    End = timing.End[i],
                });
            }
            stack.Children.Add(rowPanel);
        }
        Children.Add(stack);
        Update(line.Start);
    }

    private static TextBlock Word(string token, double size, Color color)
    {
        var b = Typo.Block(token, size, Typo.Display, FontWeights.Bold, color);
        b.HorizontalAlignment = HorizontalAlignment.Center;
        b.VerticalAlignment = VerticalAlignment.Center;
        b.RenderTransform = new TranslateTransform();
        return b;
    }

    /// <summary>Greedy rows of tiles.</summary>
    private static List<List<int>> Rows(double[] widths, double maxWidth, double gap)
    {
        var rows = new List<List<int>> { new() };
        double w = 0;
        for (int i = 0; i < widths.Length; i++)
        {
            if (rows[^1].Count > 0 && w + gap + widths[i] > maxWidth)
            {
                rows.Add(new List<int>());
                w = 0;
            }
            w += (rows[^1].Count > 0 ? gap : 0) + widths[i];
            rows[^1].Add(i);
        }
        return rows;
    }

    public override void Update(TimeSpan position)
    {
        double into = Into(position);
        for (int i = 0; i < tiles.Count; i++)
        {
            var t = tiles[i];

            // The reel rolls down: the passing words go through first, then the word itself
            // drops in from above and settles with a small bounce.
            double p = t.Start < 0 ? 1 : Math.Clamp((into - t.Start) / Spin, 0, 1);
            double e = Typo.EaseOutBack(p, 1.3);
            int count = t.Reel.Length;
            double drop = -(count + 1) * t.Height * (1 - e); // where the word is now, above its place
            t.Text.Opacity = p <= 0 ? 0 : 1;
            ((TranslateTransform)t.Text.RenderTransform).Y = drop;
            for (int r = 0; r < count; r++)
            {
                // Below the word on the reel, so they pass through the tile before it.
                t.Reel[r].Opacity = p <= 0 || p >= 1 ? 0 : 0.55;
                ((TranslateTransform)t.Reel[r].RenderTransform).Y = drop + (r + 1) * t.Height;
            }

            // The tile being sung is brighter, with a small bump as its word lands.
            bool singing = t.Start >= 0 && into >= t.Start && into < t.End;
            t.Fill.Color = singing ? fillNow : fillRest;
            double bump = t.Start < 0 ? 0 : Math.Sin(Math.Clamp((into - t.Start) / 0.3, 0, 1) * Math.PI) * 0.04;
            t.Pop.ScaleX = t.Pop.ScaleY = 1 + bump;
        }
    }
}
