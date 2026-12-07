using Windows.UI;

namespace NotchWave.Desktop;

public enum LyricStyle { Lines, Typewriter, BigWords, Glow, Slot, Bounce, Flip, Lens, Fisheye, Stars, Collage, Block, Tiles, Swirl, Metro, Chrome, String, Rush, Globe, Origami }

/// <summary>Black, White, Cover (water flowing over the album), Aura (the album blurred like the lock screen).</summary>
public enum LyricBackground { Black, White, Cover, Aura }

/// <summary>What the desktop shows while music plays.</summary>
public enum DesktopStyle { Turntable, Sleeve, Aura, Lyrics }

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
