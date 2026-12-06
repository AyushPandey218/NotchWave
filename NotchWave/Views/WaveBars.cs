using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Shapes;

namespace NotchWave.Views;

/// <summary>The little moving sound wave shown while music plays.</summary>
internal sealed class WaveBars : StackPanel
{
    private static readonly double[] Speeds = { 7.1, 9.3, 6.2, 8.4 };
    private static readonly double[] Phases = { 0.0, 1.7, 3.1, 4.6 };
    private const double MinH = 3, MaxH = 14;

    private readonly Rectangle[] bars;

    public bool Playing { get; set; }

    public WaveBars()
    {
        Orientation = Orientation.Horizontal;
        Spacing = 2.5;
        VerticalAlignment = VerticalAlignment.Center;
        Height = MaxH;
        bars = new Rectangle[Speeds.Length];
        for (int i = 0; i < bars.Length; i++)
        {
            bars[i] = new Rectangle
            {
                Width = 3,
                Height = MinH,
                RadiusX = 1.5,
                RadiusY = 1.5,
                Fill = Theme.Accent,
                VerticalAlignment = VerticalAlignment.Center,
            };
            Children.Add(bars[i]);
        }
    }

    /// <summary>Called about 30 times a second with the time in seconds.</summary>
    public void Tick(double t, double dt)
    {
        for (int i = 0; i < bars.Length; i++)
        {
            double target = Playing
                ? MinH + (MaxH - MinH) * (0.5 + 0.5 * Math.Sin(t * Speeds[i] + Phases[i]) * Math.Sin(t * 1.3 + i))
                : MinH;
            // Ease toward the target so pausing settles smoothly instead of snapping.
            // (the same feel as 35% a frame at 30 frames a second, at any frame rate)
            double k = 1 - Math.Pow(0.65, dt * 30);
            bars[i].Height += (Math.Clamp(target, MinH, MaxH) - bars[i].Height) * k;
        }
    }
}
