using System.Diagnostics;

namespace NotchWave.Media;

/// <summary>
/// Where in the song the lyrics should be, for every lyric display (desktop, notch, lock
/// screen, preview) — one clock, so they all agree.
///
///   • Smooth: the player's position only arrives now and then, and each report can be a
///     little off from the last. Small differences are eased in over about a third of a
///     second instead of jumping the lyrics; a real seek (over a second off) snaps at once.
///   • A little early: lines appear 0.15 s before they're sung, which reads as in time.
///   • Adjustable: <see cref="Offset"/> for everything (Bluetooth headphones delay the sound,
///     so lyrics look early), and a fix per song for lyrics that are simply timed wrong.
///     Positive = the lyrics come later.
/// </summary>
public static class LyricClock
{
    private static readonly TimeSpan Lead = TimeSpan.FromMilliseconds(150);
    private const double SnapAfter = 1.0;   // seconds off: a seek, not drift
    private const double EaseTime = 0.35;   // seconds to ease a small difference in

    private static readonly Stopwatch clock = Stopwatch.StartNew();
    private static string song = "";
    private static double shown, shownAt;
    private static bool wasPlaying;

    /// <summary>The lyrics, later (+) or earlier (−) for every song, in seconds (the Lyrics sync setting).</summary>
    public static double Offset { get; set; }

    /// <summary>Per-song fixes (seconds, + later), keyed by <see cref="Key"/>.</summary>
    public static IDictionary<string, double> SongOffsets { get; set; } = new Dictionary<string, double>();

    public static string Key(NowPlaying np) => $"{np.Artist}\n{np.Title}".ToLowerInvariant();

    public static double SongOffset(NowPlaying np) => SongOffsets.TryGetValue(Key(np), out var o) ? o : 0;

    /// <summary>The position the lyrics should show for <paramref name="np"/> right now.</summary>
    public static TimeSpan Now(NowPlaying np)
    {
        double now = clock.Elapsed.TotalSeconds;
        double raw = np.EstimatedPosition.TotalSeconds;
        string key = Key(np);

        if (key != song || !np.IsPlaying || !wasPlaying)
        {
            // A new song, paused, or just resumed: take the player's word for it.
            shown = raw;
        }
        else
        {
            double predicted = shown + (now - shownAt) * np.Rate;
            double error = raw - predicted;
            shown = Math.Abs(error) > SnapAfter
                ? raw                                                            // a seek: go straight there
                : predicted + error * Math.Clamp((now - shownAt) / EaseTime, 0, 1); // drift: ease it in
        }
        song = key;
        shownAt = now;
        wasPlaying = np.IsPlaying;

        double fix = Offset + SongOffset(np);
        var t = TimeSpan.FromSeconds(shown - fix) + Lead;
        return t < TimeSpan.Zero ? TimeSpan.Zero : t;
    }
}
