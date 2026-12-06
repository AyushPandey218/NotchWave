using Windows.UI;

namespace NotchWave.Desktop;

public enum LyricStyle { Poster, Lines, Typewriter, BigWords, Glow, Wave, Slot, Breath, Reveal, Slide, Bounce, Flip, Swing, Orbit, Elastic, Ripple, Converge, Lens, Fisheye, Stars }

/// <summary>Black, White, Cover (water flowing over the album), Aura (the album blurred like the lock screen).</summary>
public enum LyricBackground { Black, White, Cover, Aura }

/// <summary>What the desktop shows while music plays.</summary>
public enum DesktopStyle { Turntable, Sleeve, Aura, Lyrics }

/// <summary>Nine places on the screen, for the desktop clock and player.</summary>
public enum Spot { TopLeft, Top, TopRight, Left, Center, Right, BottomLeft, Bottom, BottomRight }

/// <summary>One lyric line and its timing.</summary>
internal sealed record LineInfo(string Text, TimeSpan Start, TimeSpan End, string? Next, int Seed, bool RevealAll = false, IReadOnlyList<string>? After = null, string? Previous = null, IReadOnlyList<double>? WordTimes = null)
{
    public double Length => Math.Max(0.6, (End - Start).TotalSeconds);
}

/// <summary>Everything a scene needs to know about how to look.</summary>
internal sealed record LyricsLook(
    LyricStyle Style,
    IReadOnlyList<Color> Colors, // [0] = strongest accent
    Color Ink,                   // plain text colour: white on dark backgrounds, near-black on white
    Color Soft,                  // not-yet-sung / secondary text
    double Scatter,              // 0..1
    double Tilt,                 // 0..1
    bool Pictures = false);      // little icons beside some words
