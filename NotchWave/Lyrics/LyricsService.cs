using System.Diagnostics;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace NotchWave.Lyrics;

/// <summary>
/// Finds synced lyrics on lrclib.net (free, no account) and keeps them in
/// %LOCALAPPDATA%\NotchWave\lyrics so each song is only fetched once.
/// </summary>
public static partial class LyricsService
{
    private static readonly HttpClient http = CreateHttp();
    private static readonly string CacheDir =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "NotchWave", "lyrics");

    // A song that wasn't found is asked about again after this long.
    private static readonly TimeSpan RetryMissingAfter = TimeSpan.FromDays(3);

    private static HttpClient CreateHttp()
    {
        var client = new HttpClient { BaseAddress = new Uri("https://lrclib.net/"), Timeout = TimeSpan.FromSeconds(10) };
        // lrclib asks apps to identify themselves.
        client.DefaultRequestHeaders.UserAgent.ParseAdd(AppVersion.UserAgent);
        return client;
    }

    public static async Task<SyncedLyrics?> FindAsync(string artist, string title, TimeSpan duration, bool video, CancellationToken cancel)
    {
        (artist, title) = Clean(artist, title, video);
        if (title.Length == 0) return null;

        string cacheFile = Path.Combine(CacheDir, Key(artist, title) + ".lrc");
        if (File.Exists(cacheFile))
        {
            string cached = await File.ReadAllTextAsync(cacheFile, cancel);
            if (cached.Length > 0) return Lrc.Parse(cached);
            if (DateTime.Now - File.GetLastWriteTime(cacheFile) < RetryMissingAfter) return null;
        }

        string? lrc;
        try
        {
            lrc = await Fetch(artist, title, duration, cancel);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException && !cancel.IsCancellationRequested)
        {
            Debug.WriteLine($"lyrics: lrclib unreachable: {ex.Message}");
            return null; // offline: don't remember this as "not found"
        }

        try
        {
            Directory.CreateDirectory(CacheDir);
            await File.WriteAllTextAsync(cacheFile, lrc ?? "", cancel); // empty file = not found
        }
        catch (IOException) { }

        return Lrc.Parse(lrc);
    }

    private static async Task<string?> Fetch(string artist, string title, TimeSpan duration, CancellationToken cancel)
    {
        // 1. Exact lookup (best when artist, title and length all match).
        var url = $"api/get?artist_name={Uri.EscapeDataString(artist)}&track_name={Uri.EscapeDataString(title)}";
        if (duration > TimeSpan.FromSeconds(1)) url += $"&duration={(int)Math.Round(duration.TotalSeconds)}";
        using (var response = await http.GetAsync(url, cancel))
        {
            if (response.IsSuccessStatusCode)
            {
                using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancel));
                string? synced = Text(doc.RootElement, "syncedLyrics");
                if (synced != null) return synced;
            }
            else if (response.StatusCode != HttpStatusCode.NotFound)
            {
                throw new HttpRequestException($"lrclib answered {(int)response.StatusCode}");
            }
        }

        // 2. Search, then prefer the result whose length is closest to ours.
        url = $"api/search?track_name={Uri.EscapeDataString(title)}";
        if (artist.Length > 0) url += $"&artist_name={Uri.EscapeDataString(artist)}";
        using (var response = await http.GetAsync(url, cancel))
        {
            if (!response.IsSuccessStatusCode) return null;
            using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancel));
            if (doc.RootElement.ValueKind != JsonValueKind.Array) return null;

            string? best = null;
            double bestGap = double.MaxValue;
            foreach (var item in doc.RootElement.EnumerateArray())
            {
                string? synced = Text(item, "syncedLyrics");
                if (synced == null) continue;
                double length = item.TryGetProperty("duration", out var d) && d.ValueKind == JsonValueKind.Number ? d.GetDouble() : 0;
                double gap = duration > TimeSpan.Zero && length > 0 ? Math.Abs(length - duration.TotalSeconds) : 1000;
                if (gap < bestGap)
                {
                    bestGap = gap;
                    best = synced;
                }
            }
            // A version more than 15 s longer or shorter is probably a different cut.
            return duration > TimeSpan.FromSeconds(1) && bestGap > 15 && bestGap < 1000 ? null : best;
        }
    }

    private static string? Text(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(v.GetString())
            ? v.GetString()
            : null;

    // ---------- tidying YouTube-style titles ----------

    [GeneratedRegex(@"\s*[\(\[][^\)\]]*(official|video|audio|lyric|lyrics|visualizer|hd|4k|mv|m/v|remaster(ed)?)[^\)\]]*[\)\]]", RegexOptions.IgnoreCase)]
    private static partial Regex Noise();

    [GeneratedRegex(@"\s*[|｜].*$")]
    private static partial Regex AfterBar();

    // Squared-off extras some channels add: 【MV】, 「Official」.
    [GeneratedRegex(@"\s*[【「『][^】」』]*[】」』]")]
    private static partial Regex Brackets();

    // "Song - Remastered 2011", "Song - Live at Wembley", "Song - Radio Edit" (music sites and apps).
    [GeneratedRegex(@"\s+[-–—]\s+(\d{4}\s+)?(remaster(ed)?|live|radio edit|single version|album version|mono|stereo|acoustic|edit|version|from\s).*$", RegexOptions.IgnoreCase)]
    private static partial Regex VersionTail();

    [GeneratedRegex(@"\s*\b(ft\.?|feat\.?)\s.*$", RegexOptions.IgnoreCase)]
    private static partial Regex Featuring();

    /// <summary>
    /// Turns "Artist - Song (Official Video) | Label" with channel "ArtistVEVO"
    /// into ("Artist", "Song"), which is what lrclib knows it as.
    /// </summary>
    public static (string Artist, string Title) Clean(string artist, string title, bool fromBrowser)
    {
        artist = artist.Trim();
        title = Noise().Replace(title, "");
        title = Brackets().Replace(title, "");
        title = AfterBar().Replace(title, "").Trim();
        // YouTube Music and others sometimes send "Artist • Album" or "Artist · 2019" as the artist.
        foreach (string sep in new[] { " • ", " · " })
        {
            int cut = artist.IndexOf(sep, StringComparison.Ordinal);
            if (cut > 0) artist = artist[..cut];
        }
        // Videos also use – and — between the artist and the song.
        if (fromBrowser) title = title.Replace(" – ", " - ").Replace(" — ", " - ");

        if (artist.EndsWith(" - Topic", StringComparison.OrdinalIgnoreCase)) artist = artist[..^8];
        if (artist.EndsWith("VEVO", StringComparison.OrdinalIgnoreCase)) artist = artist[..^4];

        int dash = title.IndexOf(" - ", StringComparison.Ordinal);
        if (dash > 0 && fromBrowser)
        {
            // Videos put the artist in the title and the channel name in "artist".
            artist = title[..dash].Trim();
            title = title[(dash + 3)..].Trim();
        }
        else if (dash > 0)
        {
            // Music apps and sites use " - " for versions: "Song - Remastered 2011", "Song - Live".
            // Only a known version word is cut, so a song really called "Love - Me" survives.
            string trimmed = VersionTail().Replace(title, "").Trim();
            title = trimmed.Length > 0 ? trimmed : title[..dash].Trim();
        }

        title = Featuring().Replace(title, "").Trim().Trim('"', '\'', '“', '”');
        artist = Featuring().Replace(artist, "").Trim();
        return (artist, title);
    }

    private static string Key(string artist, string title)
    {
        byte[] hash = SHA1.HashData(Encoding.UTF8.GetBytes($"{artist.ToLowerInvariant()}\n{title.ToLowerInvariant()}"));
        return Convert.ToHexString(hash)[..20].ToLowerInvariant();
    }
}
