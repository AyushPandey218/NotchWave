using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace NotchWave.Lyrics;

/// <summary>A version of a song's lyrics on lrclib (for "Wrong lyrics? Pick another").</summary>
public sealed record LyricsChoice(string Track, string Artist, string Album, double Seconds, string? Synced, string? Plain);

/// <summary>
/// Lyrics you've given NotchWave yourself: chosen from lrclib's other versions, pasted and
/// synced, or dropped in as a file. They live in %LOCALAPPDATA%\NotchWave\my lyrics as plain
/// .lrc files and always win over lrclib. A file you put there yourself is found too, if it's
/// named "Artist - Title.lrc".
/// </summary>
public static partial class LyricsService
{
    public static readonly string MyFolder =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "NotchWave", "my lyrics");

    /// <summary>Your own lyrics for a song (already tidied names), or null.</summary>
    private static string? Mine(string artist, string title)
    {
        try
        {
            foreach (var name in new[] { Key(artist, title) + ".lrc", Safe($"{artist} - {title}") + ".lrc", Safe(title) + ".lrc" })
            {
                string path = Path.Combine(MyFolder, name);
                if (File.Exists(path)) return File.ReadAllText(path);
            }
        }
        catch (IOException) { }
        return null;
    }

    private static string Safe(string name)
    {
        foreach (char c in Path.GetInvalidFileNameChars()) name = name.Replace(c, ' ');
        return name.Trim();
    }

    public static bool HasMine(string artist, string title, string appId)
    {
        (artist, title) = Clean(artist, title, IsBrowser(appId));
        return Mine(artist, title) != null;
    }

    /// <summary>Keeps <paramref name="lrc"/> as your lyrics for this song.</summary>
    public static void SaveMine(string artist, string title, string appId, string lrc)
    {
        (artist, title) = Clean(artist, title, IsBrowser(appId));
        Directory.CreateDirectory(MyFolder);
        File.WriteAllText(Path.Combine(MyFolder, Key(artist, title) + ".lrc"), lrc, Encoding.UTF8);
    }

    /// <summary>Forgets your lyrics for this song (lrclib's come back).</summary>
    public static void RemoveMine(string artist, string title, string appId)
    {
        (artist, title) = Clean(artist, title, IsBrowser(appId));
        foreach (var name in new[] { Key(artist, title) + ".lrc", Safe($"{artist} - {title}") + ".lrc", Safe(title) + ".lrc" })
        {
            try { File.Delete(Path.Combine(MyFolder, name)); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    /// <summary>Every version lrclib has of this song, closest in length first.</summary>
    public static async Task<List<LyricsChoice>> ChoicesAsync(string artist, string title, string appId, TimeSpan duration, CancellationToken cancel = default)
    {
        (artist, title) = Clean(artist, title, IsBrowser(appId));
        var url = $"api/search?track_name={Uri.EscapeDataString(title)}";
        if (artist.Length > 0) url += $"&artist_name={Uri.EscapeDataString(artist)}";
        using var response = await http.GetAsync(url, cancel);
        if (response.StatusCode == HttpStatusCode.NotFound) return new();
        response.EnsureSuccessStatusCode();
        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancel));
        var list = new List<LyricsChoice>();
        if (doc.RootElement.ValueKind != JsonValueKind.Array) return list;
        foreach (var item in doc.RootElement.EnumerateArray())
        {
            string? synced = Text(item, "syncedLyrics"), plain = Text(item, "plainLyrics");
            if (synced == null && plain == null) continue;
            double seconds = item.TryGetProperty("duration", out var d) && d.ValueKind == JsonValueKind.Number ? d.GetDouble() : 0;
            list.Add(new LyricsChoice(Text(item, "trackName") ?? title, Text(item, "artistName") ?? artist, Text(item, "albumName") ?? "", seconds, synced, plain));
        }
        double target = duration.TotalSeconds;
        return list.OrderBy(c => c.Synced == null)                                  // synced ones first
                   .ThenBy(c => target > 1 && c.Seconds > 0 ? Math.Abs(c.Seconds - target) : 999)
                   .Take(25).ToList();
    }
}

/// <summary>
/// Turning plain lyrics (from Notepad, a website…) into synced ones.
///   • Tidy: drops "[Chorus]"-style labels and "(x2)", keeps blank lines as breaks between verses.
///   • Quick sync: spreads the lines over the song by how long each takes to sing (syllables),
///     leaving room for the intro, the ending and the breaks.
///   • Listening: from how loud the song is over time (never the sound itself), finds where the
///     singing starts and ends and the quiet breaks, and fits the lines and verses to them.
///   • Tap sync is done by the editor; <see cref="ToLrc"/> writes any of them as an .lrc file.
/// </summary>
public static partial class LyricsMaker
{
    [GeneratedRegex(@"^\s*[\[\(][^\]\)]*(chorus|verse|bridge|intro|outro|hook|pre-chorus|refrain|x\d+|\d+x)[^\]\)]*[\]\)]\s*$", RegexOptions.IgnoreCase)]
    private static partial Regex Label();

    [GeneratedRegex(@"\s*[\(\[]\s*(x\s*\d+|\d+\s*x)\s*[\)\]]\s*$", RegexOptions.IgnoreCase)]
    private static partial Regex Repeat();

    [GeneratedRegex(@"\[\d{1,2}:\d{2}")]
    private static partial Regex Timed();

    /// <summary>True when the text is already an .lrc file (has [mm:ss] times).</summary>
    public static bool IsLrc(string text) => Timed().Matches(text).Count >= 2;

    /// <summary>The lines to sing, in order; null marks a break between verses.</summary>
    public static List<string?> Tidy(string text)
    {
        var lines = new List<string?>();
        foreach (var raw in text.Replace("\r", "").Split('\n'))
        {
            string line = Repeat().Replace(raw, "").Trim();
            if (Label().IsMatch(line)) line = "";
            if (line.Length == 0)
            {
                if (lines.Count > 0 && lines[^1] != null) lines.Add(null);
                continue;
            }
            lines.Add(line);
        }
        while (lines.Count > 0 && lines[^1] == null) lines.RemoveAt(lines.Count - 1);
        return lines;
    }

    /// <summary>
    /// Times for the lines: between where the singing starts and ends, each line gets time by
    /// how long it is to sing, and each break a pause. With listening results, the breaks
    /// land on the song's quiet moments.
    /// </summary>
    public static List<(double Time, string Text)> QuickSync(List<string?> lines, double songSeconds, Heard? heard = null)
    {
        double start = heard?.VocalStart ?? Math.Min(12, songSeconds * 0.07);
        double end = heard?.VocalEnd ?? songSeconds - Math.Min(14, songSeconds * 0.08);
        if (end <= start + 5) { start = 0; end = Math.Max(5, songSeconds); }

        // Split into verses at the breaks.
        var verses = new List<List<string>> { new() };
        foreach (var line in lines)
        {
            if (line == null) { if (verses[^1].Count > 0) verses.Add(new()); }
            else verses[^1].Add(line);
        }
        if (verses[^1].Count == 0) verses.RemoveAt(verses.Count - 1);

        // Where each verse starts: on a quiet moment when listening found enough of them,
        // otherwise in proportion to how much there is to sing.
        double Weight(List<string> verse) => verse.Sum(l => Syllables(l) + 1.5);
        double total = verses.Sum(Weight) + Math.Max(0, verses.Count - 1) * 6; // a break ≈ 6 syllables' pause
        var bounds = new List<(double From, double To)>();
        var quiet = heard?.Gaps.Where(g => g.From > start + 5 && g.To < end - 5).ToList() ?? new();
        if (verses.Count > 1 && quiet.Count >= verses.Count - 1)
        {
            // The longest quiet moments, in time order, become the verse breaks.
            var breaks = quiet.OrderByDescending(g => g.To - g.From).Take(verses.Count - 1).OrderBy(g => g.From).ToList();
            double from = start;
            for (int v = 0; v < verses.Count; v++)
            {
                double to = v < breaks.Count ? breaks[v].From : end;
                bounds.Add((from, to));
                if (v < breaks.Count) from = breaks[v].To;
            }
        }
        else
        {
            double at = start, span = end - start;
            foreach (var verse in verses)
            {
                double length = Weight(verse) / total * span;
                bounds.Add((at, at + length));
                at += length + 6 / total * span;
            }
        }

        var result = new List<(double, string)>();
        for (int v = 0; v < verses.Count; v++)
        {
            var (from, to) = bounds[v];
            double weight = Weight(verses[v]), at = from;
            foreach (var line in verses[v])
            {
                result.Add((at, line));
                at += (Syllables(line) + 1.5) / weight * (to - from);
            }
        }
        return result;
    }

    /// <summary>Rough syllable count: vowel groups for Latin script; for others (Hindi), half the letters.</summary>
    public static double Syllables(string line)
    {
        double count = 0;
        foreach (var word in line.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            string w = word.ToLowerInvariant();
            if (w.All(c => c < 0x250))
            {
                int groups = 0;
                bool inVowel = false;
                foreach (char c in w)
                {
                    bool v = "aeiouy".IndexOf(c) >= 0;
                    if (v && !inVowel) groups++;
                    inVowel = v;
                }
                if (w.Length > 2 && w.EndsWith('e') && groups > 1) groups--;
                count += Math.Max(1, groups);
            }
            else
            {
                count += Math.Max(1, w.Length / 2.0);
            }
        }
        return Math.Max(1, count);
    }

    /// <summary>The lines as an .lrc file.</summary>
    public static string ToLrc(IEnumerable<(double Time, string Text)> lines, string artist, string title)
    {
        var sb = new StringBuilder();
        if (artist.Length > 0) sb.AppendLine($"[ar:{artist}]");
        if (title.Length > 0) sb.AppendLine($"[ti:{title}]");
        sb.AppendLine("[by:NotchWave]");
        foreach (var (time, text) in lines.OrderBy(l => l.Time))
        {
            var t = TimeSpan.FromSeconds(Math.Max(0, time));
            sb.AppendLine($"[{(int)t.TotalMinutes:00}:{t.Seconds:00}.{t.Milliseconds / 10:00}]{text}");
        }
        return sb.ToString();
    }

    /// <summary>What listening found: where the singing starts and ends, and the quiet moments between.</summary>
    public sealed record Heard(double VocalStart, double VocalEnd, List<(double From, double To)> Gaps);

    /// <summary>
    /// From (song time, loudness) readings taken while the song played: the first and last
    /// stretch that's clearly loud, and the quiet stretches (1.5 s or longer) in between.
    /// </summary>
    public static Heard? Analyse(List<(double Time, double Level)> readings)
    {
        if (readings.Count < 50) return null;
        var sorted = readings.Select(r => r.Level).OrderBy(l => l).ToList();
        double loud = sorted[(int)(sorted.Count * 0.9)];
        if (loud < 0.02) return null;
        double on = loud * 0.35, off = loud * 0.18;

        // Smooth over half a second so single beats don't count.
        var smooth = new List<(double Time, double Level)>();
        for (int i = 0; i < readings.Count; i++)
        {
            double sum = 0; int n = 0;
            for (int j = Math.Max(0, i - 2); j <= Math.Min(readings.Count - 1, i + 2); j++) { sum += readings[j].Level; n++; }
            smooth.Add((readings[i].Time, sum / n));
        }
        double start = smooth.FirstOrDefault(r => r.Level > on).Time;
        double end = smooth.LastOrDefault(r => r.Level > on).Time;
        var gaps = new List<(double, double)>();
        double? quietFrom = null;
        foreach (var r in smooth)
        {
            if (r.Time < start || r.Time > end) continue;
            if (r.Level < off) quietFrom ??= r.Time;
            else if (quietFrom != null)
            {
                if (r.Time - quietFrom.Value >= 1.5) gaps.Add((quietFrom.Value, r.Time));
                quietFrom = null;
            }
        }
        return end > start + 10 ? new Heard(start, end, gaps) : null;
    }
}
