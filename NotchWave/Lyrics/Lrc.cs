using System.Globalization;
using System.Text.RegularExpressions;

namespace NotchWave.Lyrics;

/// <param name="WordTimes">When each word starts, if the lyrics give word timing
/// (one entry per space-separated word; null where a word has no tag).</param>
public sealed record LyricLine(TimeSpan At, string Text, IReadOnlyList<TimeSpan?>? WordTimes = null);

/// <summary>A song's time-synced lyrics, in order.</summary>
public sealed class SyncedLyrics
{
    public IReadOnlyList<LyricLine> Lines { get; }

    public SyncedLyrics(IReadOnlyList<LyricLine> lines) => Lines = lines;

    /// <summary>The index of the line being sung at <paramref name="position"/>, or -1 before the first line.</summary>
    public int IndexAt(TimeSpan position)
    {
        // Binary search for the last line that has started.
        int lo = 0, hi = Lines.Count - 1, found = -1;
        while (lo <= hi)
        {
            int mid = (lo + hi) / 2;
            if (Lines[mid].At <= position)
            {
                found = mid;
                lo = mid + 1;
            }
            else
            {
                hi = mid - 1;
            }
        }
        return found;
    }

    public string LineAt(int index) => index >= 0 && index < Lines.Count ? Lines[index].Text : "";
}

/// <summary>
/// Reads the LRC format: "[01:23.45] a line of the song". Also the word-timed kind
/// ("enhanced" LRC): "[01:23.45] <01:23.45>a <01:23.80>line <01:24.10>of…", where each
/// word carries the moment it's sung.
/// </summary>
public static partial class Lrc
{
    [GeneratedRegex(@"\[(\d{1,3}):(\d{1,2}(?:[.:]\d{1,3})?)\]")]
    private static partial Regex Stamp();

    [GeneratedRegex(@"<(\d{1,3}):(\d{1,2}(?:[.:]\d{1,3})?)>")]
    private static partial Regex WordStamp();

    private static TimeSpan Time(Match m) =>
        TimeSpan.FromMinutes(int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture))
        + TimeSpan.FromSeconds(double.Parse(m.Groups[2].Value.Replace(':', '.'), CultureInfo.InvariantCulture));

    /// <summary>Takes the word tags out of a line, noting when each word starts.</summary>
    private static (string Text, IReadOnlyList<TimeSpan?>? Times) Words(string text)
    {
        var tags = WordStamp().Matches(text);
        if (tags.Count == 0) return (text, null);
        var words = new List<string>();
        var times = new List<TimeSpan?>();
        TimeSpan? pending = null;
        int at = 0;
        void Take(string segment)
        {
            foreach (var w in segment.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            {
                words.Add(w);
                times.Add(pending);
                pending = null; // only the first word after a tag gets its time
            }
        }
        foreach (Match m in tags)
        {
            Take(text[at..m.Index]);
            pending = Time(m);
            at = m.Index + m.Length;
        }
        Take(text[at..]);
        return (string.Join(' ', words), times.Any(t => t != null) ? times : null);
    }

    public static SyncedLyrics? Parse(string? lrc)
    {
        if (string.IsNullOrWhiteSpace(lrc)) return null;

        var lines = new List<LyricLine>();
        foreach (string raw in lrc.Split('\n'))
        {
            var stamps = Stamp().Matches(raw);
            if (stamps.Count == 0) continue;

            // Text is whatever follows the last timestamp; one line can carry several stamps.
            var last = stamps[^1];
            var (text, times) = Words(raw[(last.Index + last.Length)..].Trim());
            foreach (Match m in stamps)
            {
                lines.Add(new LyricLine(Time(m), text, stamps.Count == 1 ? times : null));
            }
        }

        if (lines.Count == 0) return null;
        lines.Sort((a, b) => a.At.CompareTo(b.At));
        return new SyncedLyrics(lines);
    }
}
