using System.Runtime.InteropServices;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using NAudio.CoreAudioApi;
using Windows.Foundation;
using Windows.UI;

namespace NotchWave.Views;

/// <summary>
/// A little friend who lives in the middle of the closed notch: a round blob in the album's
/// colour (so it changes with every song), with big eyes and a tiny mouth.
///   • Music playing: it listens to how loud the sound is and hops on the beats, swaying,
///     its mouth opening on the loud parts as if singing along.
///   • Paused: it sits, breathing, and looks around — its eyes follow your mouse.
///   • Nothing for a while: it falls asleep, eyes shut, little z's floating up.
///   • A new song: a surprised hop, eyes wide. It blinks every few seconds.
/// It runs its own light animation (about 30 frames a second) and reads only the speakers'
/// level, never the sound itself.
/// </summary>
internal sealed class NotchPet : Grid
{
    private const double W = 34, H = 28;
    private static readonly TimeSpan SleepAfter = TimeSpan.FromSeconds(25);

    private readonly CompositeTransform body = new();
    private readonly ScaleTransform eyesOpen = new(), mouthOpen = new();
    private readonly TranslateTransform leftPupil = new(), rightPupil = new();
    private readonly Grid eyes;
    private readonly Canvas shut;
    private readonly TextBlock[] zs;
    private readonly Native.RenderLoop loop = new();
    private readonly System.Diagnostics.Stopwatch clock = System.Diagnostics.Stopwatch.StartNew();
    private readonly Random random = new();

    private bool enabled = true, playing, hasSong;
    private string song = "";
    private double lastFrame, lastMusic, hopAt = -10, surpriseAt = -10, nextBlink = 2, blinkAt = -10;
    private double level, average, lookX, lookY, wanderX, wanderAt;

    private MMDeviceEnumerator? devices;
    private MMDevice? speakers;
    private double speakersAt = -10;

    /// <summary>The notch's middle and top on the screen (physical pixels), for following the mouse.</summary>
    public double ScreenCenterX { get; set; }
    public double ScreenTop { get; set; }

    public NotchPet()
    {
        Width = W;
        Height = H;
        IsHitTestVisible = false;
        HorizontalAlignment = HorizontalAlignment.Center;
        VerticalAlignment = VerticalAlignment.Center;

        var creature = new Canvas { Width = W, Height = H, RenderTransform = body, RenderTransformOrigin = new Point(0.5, 1) };
        // The body, and a soft shine on it.
        var blob = new Ellipse { Width = 26, Height = 20, Fill = Theme.Accent };
        Put(blob, 4, 7);
        var shine = new Ellipse { Width = 8, Height = 5, Fill = new SolidColorBrush(Color.FromArgb(90, 255, 255, 255)) };
        Put(shine, 8, 9);
        creature.Children.Add(blob);
        creature.Children.Add(shine);

        // Eyes: whites and pupils (they look about), squashed shut to blink.
        eyes = new Grid { Width = W, Height = H, RenderTransform = eyesOpen, RenderTransformOrigin = new Point(0.5, 0.48) };
        var eyeLayer = new Canvas();
        foreach (var (x, pupil) in new[] { (9.5, leftPupil), (17.5, rightPupil) })
        {
            var white = new Ellipse { Width = 7, Height = 8, Fill = new SolidColorBrush(Color.FromArgb(255, 255, 255, 255)) };
            Put(white, x, 9.5);
            var dot = new Ellipse { Width = 3.6, Height = 4.2, Fill = new SolidColorBrush(Color.FromArgb(255, 15, 15, 18)), RenderTransform = pupil };
            Put(dot, x + 1.7, 11.4);
            eyeLayer.Children.Add(white);
            eyeLayer.Children.Add(dot);
        }
        eyes.Children.Add(eyeLayer);
        creature.Children.Add(eyes);

        // Asleep: closed eyes, two little curves.
        shut = new Canvas { Visibility = Visibility.Collapsed };
        foreach (double x in new[] { 9.5, 17.5 })
        {
            var figure = new PathFigure { StartPoint = new Point(0, 0) };
            figure.Segments.Add(new QuadraticBezierSegment { Point1 = new Point(3.5, 2.6), Point2 = new Point(7, 0) });
            var geometry = new PathGeometry();
            geometry.Figures.Add(figure);
            var curve = new Microsoft.UI.Xaml.Shapes.Path { Data = geometry, Stroke = new SolidColorBrush(Color.FromArgb(255, 15, 15, 18)), StrokeThickness = 1.4 };
            Put(curve, x, 13.5);
            shut.Children.Add(curve);
        }
        creature.Children.Add(shut);

        // The mouth: opens when it sings.
        var mouth = new Ellipse { Width = 4.4, Height = 2.4, Fill = new SolidColorBrush(Color.FromArgb(255, 15, 15, 18)), RenderTransform = mouthOpen, RenderTransformOrigin = new Point(0.5, 0.2) };
        Put(mouth, 14.8, 19.4);
        creature.Children.Add(mouth);
        Children.Add(creature);

        // Z's, floating up while it sleeps.
        var zLayer = new Canvas();
        zs = new TextBlock[2];
        for (int i = 0; i < zs.Length; i++)
        {
            zs[i] = new TextBlock { Text = "z", FontSize = 7 + i * 2, FontWeight = Microsoft.UI.Text.FontWeights.Bold, Foreground = Theme.White, RenderTransform = new TranslateTransform(), Opacity = 0 };
            Put(zs[i], 27, 6);
            zLayer.Children.Add(zs[i]);
        }
        Children.Add(zLayer);

        loop.Tick += Frame;
        Loaded += (_, _) => { if (enabled) loop.Start(); };
        Unloaded += (_, _) => loop.Stop();
    }

    private static void Put(UIElement e, double x, double y)
    {
        Canvas.SetLeft(e, x);
        Canvas.SetTop(e, y);
    }

    /// <summary>The Notch pet setting.</summary>
    public bool Enabled
    {
        get => enabled;
        set
        {
            enabled = value;
            Visibility = value ? Visibility.Visible : Visibility.Collapsed;
            if (value) loop.Start(); else loop.Stop();
        }
    }

    /// <summary>What's playing (null: nothing). A new song makes it jump.</summary>
    public void SetMusic(Media.NowPlaying? np)
    {
        double now = clock.Elapsed.TotalSeconds;
        string key = np == null ? "" : np.Artist + "\n" + np.Title;
        if (np != null && key != song && hasSong) surpriseAt = now;
        song = key;
        hasSong = np != null;
        playing = np?.IsPlaying == true;
        if (np != null) lastMusic = now;
    }

    [StructLayout(LayoutKind.Sequential)] private struct CursorPoint { public int X, Y; }
    [DllImport("user32.dll")] private static extern bool GetCursorPos(out CursorPoint point);

    /// <summary>How loud the speakers are right now, 0…1 (the level only).</summary>
    private double Loudness(double now)
    {
        try
        {
            if (speakers == null || now - speakersAt > 5) // the default output can change
            {
                speakersAt = now;
                devices ??= new MMDeviceEnumerator();
                speakers?.Dispose();
                speakers = devices.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
            }
            return speakers.AudioMeterInformation.MasterPeakValue;
        }
        catch
        {
            speakers = null;
            return 0;
        }
    }

    private void Frame()
    {
        double now = clock.Elapsed.TotalSeconds;
        double dt = now - lastFrame;
        if (dt < 1 / 30.0) return; // about 30 frames a second is plenty
        lastFrame = now;
        if (playing) lastMusic = now;
        bool asleep = !playing && now - lastMusic > SleepAfter.TotalSeconds;

        // ----- listening: hop on the beats -----
        double sound = playing ? Loudness(now) : 0;
        level += (sound - level) * Math.Min(1, dt * 18);
        average += (level - average) * Math.Min(1, dt * 1.5);
        if (playing && level > average * 1.3 + 0.04 && now - hopAt > 0.3) hopAt = now;
        if (now - surpriseAt < 0.05) hopAt = now;

        double hop = Math.Clamp((now - hopAt) / 0.3, 0, 1);
        bool surprised = now - surpriseAt < 0.6;
        double height = surprised ? 7 : 4.5;
        double lift = hop < 1 ? Math.Sin(hop * Math.PI) * height : 0;
        double land = hop is > 0.75 and < 1 ? Math.Sin((hop - 0.75) / 0.25 * Math.PI) : 0; // a little squash on landing
        double breathe = Math.Sin(now * (asleep ? 1.6 : 2.4)) * (asleep ? 0.045 : 0.02);

        body.TranslateY = -lift;
        body.ScaleY = 1 + breathe - land * 0.14 + (hop < 0.75 && hop > 0 ? 0.06 : 0);
        body.ScaleX = 1 - breathe * 0.5 + land * 0.12;
        body.Rotation = playing ? Math.Sin(now * 3.1) * 5 * Math.Min(1, level * 2.5) : 0;
        mouthOpen.ScaleY = playing ? 1 + Math.Min(1.6, level * 3) : surprised ? 1.8 : 1;
        mouthOpen.ScaleX = surprised ? 0.8 : 1;

        // ----- eyes: asleep, blinking, or looking about -----
        eyes.Visibility = asleep ? Visibility.Collapsed : Visibility.Visible;
        shut.Visibility = asleep ? Visibility.Visible : Visibility.Collapsed;
        if (!asleep)
        {
            if (now > nextBlink) { blinkAt = now; nextBlink = now + 2.5 + random.NextDouble() * 4; }
            double blink = now - blinkAt;
            double open = blink < 0.14 ? 1 - Math.Sin(blink / 0.14 * Math.PI) * 0.9 : 1;
            eyesOpen.ScaleY = open * (surprised ? 1.2 : 1);
            eyesOpen.ScaleX = surprised ? 1.15 : 1;

            // Look at the mouse when it's about; otherwise glance around now and then.
            double tx, ty;
            if (GetCursorPos(out var cursor) && ScreenCenterX > 0)
            {
                tx = Math.Clamp((cursor.X - ScreenCenterX) / 450.0, -1, 1);
                ty = Math.Clamp((cursor.Y - ScreenTop - 30) / 500.0, -0.3, 1);
            }
            else
            {
                if (now > wanderAt) { wanderX = random.NextDouble() * 2 - 1; wanderAt = now + 1.5 + random.NextDouble() * 2.5; }
                tx = wanderX;
                ty = 0.2;
            }
            lookX += (tx - lookX) * Math.Min(1, dt * 8);
            lookY += (ty - lookY) * Math.Min(1, dt * 8);
            leftPupil.X = rightPupil.X = lookX * 1.5;
            leftPupil.Y = rightPupil.Y = lookY * 1.3;
        }

        // ----- z's while asleep -----
        for (int i = 0; i < zs.Length; i++)
        {
            double phase = ((now * 0.5) + i * 0.5) % 1;
            var t = (TranslateTransform)zs[i].RenderTransform;
            t.X = phase * 4 + i * 2;
            t.Y = -phase * 9;
            zs[i].Opacity = asleep ? Math.Sin(phase * Math.PI) * 0.85 : 0;
        }
    }
}
