using System.Globalization;
using System.Net.Http;
using System.Text;
using System.Text.Json;

namespace NotchWave.Media;

/// <summary>
/// Finds a song's real album cover online (Apple's public iTunes search, no account),
/// for music playing in a browser that sends no picture, and for music videos, whose
/// picture is a frame of the video rather than the album. Only a confident match is
/// used: both the artist and the song have to agree, so an ordinary video keeps its own
/// picture. Answers, found or not, are remembered for the rest of the session.
/// </summary>
internal static class ArtLookup
{
    private static readonly HttpClient Http = CreateClient();
    private static readonly Dictionary<string, byte[]?> Found = new();

    private static HttpClient CreateClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromSeconds(8) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd(AppVersion.UserAgent);
        return client;
    }

    /// <summary>The cover as image bytes, or null when there's no confident match.</summary>
    public static async Task<byte[]?> FindAsync(string artist, string title, bool video)
    {
        var (a, t) = Lyrics.LyricsService.Clean(artist, title, video);
        if (a.Length == 0 || t.Length == 0) return null;
        string key = (a + "\n" + t).ToLowerInvariant();
        lock (Found)
        {
            if (Found.TryGetValue(key, out var known)) return known;
        }

        byte[]? bytes = null;
        try
        {
            string url = "https://itunes.apple.com/search?media=music&entity=song&limit=8&term=" + Uri.EscapeDataString(a + " " + t);
            using var doc = JsonDocument.Parse(await Http.GetStringAsync(url));
            if (doc.RootElement.TryGetProperty("results", out var results))
            {
                foreach (var r in results.EnumerateArray())
                {
                    string? name = Text(r, "trackName"), by = Text(r, "artistName"), cover = Text(r, "artworkUrl100");
                    if (name == null || by == null || cover == null) continue;
                    if (!Same(a, by) || !Same(t, name)) continue;
                    // The search hands out a 100 px picture; the same address serves bigger ones.
                    bytes = await Http.GetByteArrayAsync(cover.Replace("100x100bb", "600x600bb"));
                    break;
                }
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"art lookup: {ex.Message}");
            return null; // offline or a hiccup: try again next time, don't remember "nothing"
        }

        lock (Found) Found[key] = bytes;
        return bytes;
    }

    private static string? Text(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    /// <summary>The same name, give or take case, accents, punctuation and extra words on one side.</summary>
    private static bool Same(string ours, string theirs)
    {
        string x = Plain(ours), y = Plain(theirs);
        if (x.Length == 0 || y.Length == 0) return false;
        return x == y || (x.Length >= 3 && y.Contains(x)) || (y.Length >= 3 && x.Contains(y));
    }

    private static string Plain(string s)
    {
        var sb = new StringBuilder(s.Length);
        foreach (char c in s.Normalize(NormalizationForm.FormD))
        {
            var kind = CharUnicodeInfo.GetUnicodeCategory(c);
            if (kind == UnicodeCategory.NonSpacingMark) continue;
            if (char.IsLetterOrDigit(c)) sb.Append(char.ToLowerInvariant(c));
        }
        return sb.ToString();
    }
}
