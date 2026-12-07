using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Windows.Foundation;
using Windows.UI;

namespace NotchWave.Desktop;

/// <summary>
/// Metro: the song as one long train route on a metro map. A track runs across the screen
/// from edge to edge, bending at 45° like a real map, with a station for every word and the
/// word's name beside it (below or above the line, in turn). A ringed dot — the train —
/// glides along it without stopping, reaching each station as its word is sung, and the
/// track fills behind it in the album's colour like a play bar. Passed stations go grey;
/// the ones ahead wait faintly. The map slides along with the train.
///
/// The route doesn't end with the line: the next line's stations are already on the map
/// ahead, waiting, while this one plays; when it starts they get their timing and the line
/// after it is added (see <see cref="Continue"/>). So the train carries on through the whole
/// song, with track ahead all the way, instead of the picture fading between lines. Every frame comes
/// from the playback position alone.
/// </summary>
internal sealed class MetroScene : LyricScene, IContinuousScene
{
    private sealed class Station
    {
        public required Ellipse Dot;
        public required TextBlock Label;
        public required ScaleTransform Grow;
        public required SolidColorBrush Fill;
        public Point At;
        public double Along;  // distance along the route
        public double Start;  // song time (s) its word is sung (∞ while not yet known)
        public double Known;  // song time (s) it was added to the map
        public bool Gone;     // slid off the left of the screen and removed
    }

    private const double MinGlide = 0.15;    // seconds: the shortest run between two stations
    private const double TrainSmooth = 0.6;  // seconds the train's path is averaged over
    private const double MapSmooth = 1.6;    // …and the map's, for a softer scroll

    private readonly List<Station> stations = new();
    private readonly List<Point> route = new();
    private readonly List<double> routeAlong = new();
    private readonly Canvas map = new() { IsHitTestVisible = false };
    private readonly TranslateTransform pan = new();
    private readonly Polyline track = new(), played = new();
    private readonly Ellipse train = new();
    private readonly Random random;
    private readonly LyricsLook look;
    private readonly double size, stationR, trainR, viewW, top, bottom, step;
    private readonly Color stationPassed, stationAhead;
    private Point at;
    private double lastLineStart;
    private int pendingFrom = -1;     // the next line's stations, on the map ahead of time
    private string[] pendingWords = Array.Empty<string>();

    public MetroScene(LineInfo line, Size area, LyricsLook look) : base(line, area, look)
    {
        this.look = look;
        random = new Random(line.Seed ^ 0x5e11);
        viewW = area.Width;
        size = area.Height * 0.045;               // the station names
        stationR = size * 0.36;
        trainR = size * 0.6;
        top = area.Height * 0.42;
        bottom = area.Height * 0.74;
        step = size * 1.7;                        // how much a bend climbs or drops
        double lineW = size * 0.3;
        stationPassed = look.Colors.Count > 1 ? look.Colors[1] : look.Colors[0];
        stationAhead = Typo.WithAlpha(look.Ink, 70);

        // The track: a wide, faint line; the play bar: the album's colour inside it.
        track.Stroke = new SolidColorBrush(Typo.WithAlpha(look.Ink, 46));
        track.StrokeThickness = lineW * 1.7;
        played.Stroke = new SolidColorBrush(look.Colors[0]);
        played.StrokeThickness = lineW * 0.75;
        foreach (var p in new[] { track, played })
        {
            p.StrokeLineJoin = PenLineJoin.Round;
            p.StrokeStartLineCap = PenLineCap.Round;
            p.StrokeEndLineCap = PenLineCap.Round;
            map.Children.Add(p);
        }

        // The train: a dark middle in a thick ring (light on the White background).
        bool lightInk = (look.Ink.R + look.Ink.G + look.Ink.B) / 3 > 128;
        train.Width = train.Height = trainR * 2;
        train.Fill = new SolidColorBrush(lightInk ? Color.FromArgb(255, 28, 28, 32) : Color.FromArgb(255, 250, 250, 250));
        train.Stroke = new SolidColorBrush(look.Ink);
        train.StrokeThickness = trainR * 0.38;

        map.RenderTransform = pan;
        Children.Add(map);
        at = new Point(area.Width * 0.08, area.Height * (0.58 + (random.NextDouble() - 0.5) * 0.1));
        AddLine(line);
        AddNext(line);
        map.Children.Add(train); // on top of everything
        Update(line.Start);
    }

    /// <summary>
    /// The next line, added on to the end of this route rather than shown as a new scene.
    /// Refuses (false) after a seek backwards, so the canvas starts afresh.
    /// </summary>
    public bool Continue(LineInfo line)
    {
        if (line.Start.TotalSeconds <= lastLineStart) return false;
        if (pendingFrom >= 0)
        {
            // The line waiting ahead: give its stations their timing.
            if (!Typo.Words(line.Text).SequenceEqual(pendingWords)) return false; // a jump: start afresh
            Time(line, pendingFrom);
            pendingFrom = -1;
        }
        else
        {
            AddLine(line);
        }
        AddNext(line);
        map.Children.Remove(train);
        map.Children.Add(train);
        return true;
    }

    private void AddLine(LineInfo line)
    {
        int from = stations.Count;
        AddStations(Typo.Words(line.Text), line.Start.TotalSeconds);
        Time(line, from);
    }

    /// <summary>The line after this one, on the map ahead, untimed until it starts.</summary>
    private void AddNext(LineInfo line)
    {
        // The following lines come with instrumental breaks already shown as "♪".
        string? next = line.After != null ? line.After.FirstOrDefault() : line.Next;
        if (string.IsNullOrWhiteSpace(next)) return; // the end of the song
        string[] tokens = Typo.Words(next);
        if (tokens.Length == 0) return;
        pendingFrom = stations.Count;
        pendingWords = tokens;
        AddStations(tokens, line.Start.TotalSeconds);
        // Its first word is sung when this line ends: the train runs on to it in the meantime.
        stations[pendingFrom].Start = line.End.TotalSeconds;
    }

    /// <summary>Gives the stations of <paramref name="line"/>, from <paramref name="from"/> on, their timing.</summary>
    private void Time(LineInfo line, int from)
    {
        lastLineStart = line.Start.TotalSeconds;
        string[] tokens = Typo.Words(line.Text);
        var timing = Typo.Timing(line, tokens);
        for (int i = 0; i < tokens.Length && from + i < stations.Count; i++)
            stations[from + i].Start = line.Start.TotalSeconds + (line.RevealAll ? 0 : timing.Start[i]);
    }

    private void AddStations(string[] tokens, double known)
    {
        if (tokens.Length == 0) return;
        var labels = tokens.Select(t => Typo.Block(t, size, Typo.Display, FontWeights.Bold, look.Ink)).ToList();
        double previousW = stations.Count > 0 ? stations[^1].Label.DesiredSize.Width : 0;

        for (int i = 0; i < tokens.Length; i++)
        {
            if (stations.Count > 0)
            {
                double half = (previousW + labels[i].DesiredSize.Width) / 2;
                double dx = Math.Max(size * 4.6, half + size * 1.4);
                double dy = 0;
                if (dx > step * 1.3 && random.NextDouble() < 0.35)
                {
                    dy = random.Next(2) == 0 ? -step : step;
                    if (at.Y + dy < top || at.Y + dy > bottom) dy = -dy;
                }
                var next = new Point(at.X + dx, at.Y + dy);
                if (dy != 0) AddRoute(new Point(at.X + Math.Abs(dy), next.Y)); // the diagonal, then level
                at = next;
            }
            AddRoute(at);
            previousW = labels[i].DesiredSize.Width;

            var grow = new ScaleTransform();
            var fill = new SolidColorBrush(stationAhead);
            var dot = new Ellipse
            {
                Width = stationR * 2,
                Height = stationR * 2,
                Fill = fill,
                Stroke = new SolidColorBrush(look.Ink),
                StrokeThickness = Math.Max(1, size * 0.08),
                RenderTransform = grow,
                RenderTransformOrigin = new Point(0.5, 0.5),
            };
            Canvas.SetLeft(dot, at.X - stationR);
            Canvas.SetTop(dot, at.Y - stationR);
            map.Children.Add(dot);

            var label = labels[i];
            bool below = stations.Count % 2 == 0;
            Canvas.SetLeft(label, at.X - label.DesiredSize.Width / 2);
            Canvas.SetTop(label, below ? at.Y + size * 0.9 : at.Y - size * 0.9 - label.DesiredSize.Height);
            map.Children.Add(label);

            stations.Add(new Station
            {
                Dot = dot,
                Label = label,
                Grow = grow,
                Fill = fill,
                At = at,
                Along = routeAlong[^1],
                Start = double.PositiveInfinity,
                Known = known,
            });
        }
    }

    private void AddRoute(Point p)
    {
        if (route.Count > 0 && route[^1].Equals(p)) return;
        routeAlong.Add(route.Count == 0 ? 0 : routeAlong[^1] + Distance(route[^1], p));
        route.Add(p);
    }

    private static double Distance(Point a, Point b) => Math.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y));

    private Point PointAlong(double along)
    {
        for (int k = 1; k < route.Count; k++)
        {
            if (routeAlong[k] < along) continue;
            double t = (along - routeAlong[k - 1]) / Math.Max(0.001, routeAlong[k] - routeAlong[k - 1]);
            return new Point(route[k - 1].X + (route[k].X - route[k - 1].X) * t, route[k - 1].Y + (route[k].Y - route[k - 1].Y) * t);
        }
        return route[^1];
    }

    /// <summary>
    /// When the train leaves station <paramref name="k"/> for the next, and when it gets
    /// there: it reaches each station as its word is sung, moving the whole time in between,
    /// but never faster than <see cref="MinGlide"/> per stop (a newly added line is reached
    /// with a glide rather than a jump).
    /// </summary>
    private (double Leave, double Arrive) Run(int k)
    {
        double leave = Math.Max(stations[k].Start, stations[k + 1].Known);
        double arrive = Math.Max(stations[k + 1].Start, leave + MinGlide);
        return (leave, arrive);
    }

    /// <summary>Where the train would be at <paramref name="time"/> going strictly station to station.</summary>
    private double Along(double time)
    {
        double along = stations[0].Along;
        for (int k = 0; k + 1 < stations.Count; k++)
        {
            var (leave, arrive) = Run(k);
            if (time < leave) break;
            if (time >= arrive)
            {
                along = stations[k + 1].Along;
                continue;
            }
            along = stations[k].Along + (stations[k + 1].Along - stations[k].Along) * (time - leave) / (arrive - leave);
            break;
        }
        return along;
    }

    /// <summary>
    /// <see cref="Along"/> averaged over a window centred on <paramref name="time"/>. The word
    /// timings are known ahead, so this looks a little into the future as well as the past:
    /// the sudden changes of speed at each station (and fast runs of words) smooth out into
    /// one flowing motion, without the train falling behind the singing.
    /// </summary>
    private double Smoothed(double time, double window, int samples)
    {
        double sum = 0;
        for (int k = 0; k < samples; k++) sum += Along(time + (k / (double)(samples - 1) - 0.5) * window);
        return sum / samples;
    }

    public override void Update(TimeSpan position)
    {
        if (stations.Count == 0) return;
        double now = position.TotalSeconds;

        // Where the train is, flowing smoothly along the route.
        double along = Smoothed(now, TrainSmooth, 9);
        int reached = -1;
        for (int i = 0; i < stations.Count; i++) if (stations[i].Along <= along + 0.5 && now >= stations[i].Start - TrainSmooth) reached = i;
        var trainAt = PointAlong(along);
        Canvas.SetLeft(train, trainAt.X - trainR);
        Canvas.SetTop(train, trainAt.Y - trainR);

        // The map follows the train more softly still; only what's on screen is drawn.
        double cameraX = PointAlong(Smoothed(now, MapSmooth, 13)).X;
        double offset = Math.Max(0, cameraX - viewW * 0.42);
        pan.X = -offset;
        double left = offset - viewW * 0.15, right = offset + viewW * 1.15;

        var near = new List<int>();
        for (int k = 0; k < route.Count; k++)
        {
            bool inView = route[k].X >= left && route[k].X <= right
                || (k + 1 < route.Count && route[k + 1].X >= left && route[k].X <= right)
                || (k > 0 && route[k - 1].X <= right && route[k].X >= left);
            if (inView) near.Add(k);
        }
        if (near.Count == 0) near.Add(route.Count - 1);
        // In level from beyond the left edge, and on level past the right.
        var entry = new Point(Math.Min(route[near[0]].X, left) - viewW, route[near[0]].Y);
        var exit = new Point(Math.Max(route[near[^1]].X, right) + viewW, route[near[^1]].Y);

        var trackPoints = new PointCollection { entry };
        var playedPoints = new PointCollection { entry };
        foreach (int k in near)
        {
            trackPoints.Add(route[k]);
            if (routeAlong[k] <= along) playedPoints.Add(route[k]);
        }
        playedPoints.Add(trainAt);
        trackPoints.Add(exit);
        track.Points = trackPoints;
        played.Points = playedPoints;

        for (int i = 0; i < stations.Count; i++)
        {
            var s = stations[i];
            if (s.Gone) continue;
            if (s.At.X < offset - viewW * 0.3)
            {
                // Well off the left of the screen: done with it.
                map.Children.Remove(s.Dot);
                map.Children.Remove(s.Label);
                s.Gone = true;
                continue;
            }
            bool current = i == reached;
            bool passed = i < reached;
            s.Fill.Color = passed ? stationPassed : stationAhead;
            s.Dot.Opacity = current ? 0 : 1; // the train covers it
            double p = Math.Clamp((now - s.Start) / 0.3, 0, 1);
            s.Grow.ScaleX = s.Grow.ScaleY = current ? 1 + 0.3 * Math.Sin(p * Math.PI) : passed ? 0.8 : 0.9;
            s.Label.Opacity = current ? 1 : passed ? 0.55 : 0.4;
        }
    }
}
