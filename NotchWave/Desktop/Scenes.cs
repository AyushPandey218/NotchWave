using System.Text.RegularExpressions;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;
using Windows.UI;

namespace NotchWave.Desktop;

/// <summary>A lyric line drawn in one of the styles. Scenes are created per line.</summary>
internal abstract class LyricScene : Grid
{
    protected readonly LineInfo Line;
    protected readonly Size Area;
    protected readonly LyricsLook Look;

    protected LyricScene(LineInfo line, Size area, LyricsLook look)
    {
        Line = line;
        Area = area;
        Look = look;
        IsHitTestVisible = false;
        HorizontalAlignment = HorizontalAlignment.Stretch;
        VerticalAlignment = VerticalAlignment.Stretch;
    }

    public static LyricScene Create(LineInfo line, Size area, LyricsLook look)
    {
        if (look.Pictures)
            line = line with { Text = Typo.Decorate(line.Text), Next = line.Next == null ? null : Typo.Decorate(line.Next), After = line.After?.Select(Typo.Decorate).ToList(), Previous = line.Previous == null ? null : Typo.Decorate(line.Previous) };
        Typo.UseFaceOf(look.Style);
        Typo.FitWidth = area.Width * 0.84; // no single word or phrase wider than the stage (rows can be nudged sideways)
        try
        {
            return Build(line, area, look);
        }
        finally
        {
            Typo.UseFaceOf(null);
            Typo.FitWidth = 0;
        }
    }

    private static LyricScene Build(LineInfo line, Size area, LyricsLook look)
    {
        return look.Style switch
        {
        LyricStyle.Lines => new LinesScene(line, area, look),
        LyricStyle.Typewriter => new TypewriterScene(line, area, look),
        LyricStyle.Wave => new WordsScene(line, area, look, WordsScene.Mode.Wave),
        LyricStyle.Slot => new WordsScene(line, area, look, WordsScene.Mode.Slot),
        LyricStyle.BigWords => new BigWordsScene(line, area, look),
        LyricStyle.Glow => new GlowScene(line, area, look),
        LyricStyle.Breath => new BreathScene(line, area, look),
        LyricStyle.Reveal => new RevealScene(line, area, look),
        LyricStyle.Poster => new WordsScene(line, area, look, WordsScene.Mode.Poster),
        LyricStyle.Lens => new LensScene(line, area, look),
        LyricStyle.Fisheye => new FisheyeScene(line, area, look),
        LyricStyle.Stars => new StarsScene(line, area, look),
        _ => new MotionWordsScene(line, area, look),
        };
    }

    /// <summary>Places everything for the playback position.</summary>
    public abstract void Update(TimeSpan position);

    /// <summary>The line leaving the stage; 0 = in place, 1 = gone.</summary>
    public virtual void Leave(double t)
    {
        Opacity = Math.Pow(1 - t, 2);
        RenderTransformOrigin = new Point(0.5, 0.5);
        RenderTransform = new CompositeTransform { ScaleX = 1 + 0.1 * t, ScaleY = 1 + 0.1 * t, TranslateY = -Area.Height * 0.05 * t };
    }

    /// <summary>Seconds since the line started.</summary>
    protected double Into(TimeSpan position) => (position - Line.Start).TotalSeconds;

    protected static SolidColorBrush Brush(Color c) => new(c);
}

/// <summary>When each word starts and ends, in seconds into its line.</summary>
internal sealed record WordTiming(double[] Start, double[] End);

internal static class Typo
{
    private static readonly FontFamily BaseDisplay = new("Segoe UI Variable Display, Segoe UI");

    // The face each style is set in, standing in for Display while that style's scene is
    // built (Poster keeps its own mix; Typewriter its typewriter face).
    [ThreadStatic] private static FontFamily? styleFace;

    /// <summary>The main lyric typeface: the current style's own, or Segoe UI Variable.</summary>
    public static FontFamily Display => styleFace ?? BaseDisplay;

    private static readonly Dictionary<LyricStyle, FontFamily> Faces = new()
    {
        [LyricStyle.BigWords] = new("Impact, Arial Black, Segoe UI"),                         // poster-loud
        [LyricStyle.Glow] = new("Bahnschrift SemiLight, Bahnschrift, Segoe UI"),             // thin, like neon tube
        [LyricStyle.Wave] = new("Candara, Segoe UI"),                                        // soft curves
        [LyricStyle.Slot] = new("Consolas, Cascadia Mono"),                                  // reels of fixed-width
        [LyricStyle.Breath] = new("Georgia, Cambria"),                                       // calm serif
        [LyricStyle.Reveal] = new("Constantia, Georgia"),
        [LyricStyle.Slide] = new("Bahnschrift SemiCondensed, Bahnschrift, Segoe UI"),
        [LyricStyle.Bounce] = new("Segoe Print, Segoe UI"),                                  // playful
        [LyricStyle.Swing] = new("Segoe Script, Segoe UI"),                                  // hanging script
        [LyricStyle.Orbit] = new("Bahnschrift Light, Bahnschrift, Segoe UI"),                // airy, spacey
        [LyricStyle.Elastic] = new("Arial Black, Segoe UI"),                                 // chunky rubber
        [LyricStyle.Ripple] = new("Corbel, Segoe UI"),
        [LyricStyle.Stars] = new("Bahnschrift SemiLight, Bahnschrift, Segoe UI"),            // night-sky light
        [LyricStyle.Lens] = new("Arial Black, Segoe UI"),                                    // heavy, like the reference
        [LyricStyle.Fisheye] = new("Arial Black, Segoe UI"),
    };
    public static readonly FontFamily Serif = new("Georgia, Cambria");
    public static readonly FontFamily Condensed = new("Bahnschrift, Segoe UI");
    public static readonly FontFamily Mono = new("Cascadia Mono, Consolas");

    private static readonly HashSet<string> SmallWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "a", "an", "the", "and", "or", "but", "so", "to", "of", "in", "on", "at", "by", "for", "with",
        "from", "up", "as", "is", "am", "are", "was", "be", "been", "it", "its", "it's", "i", "i'm", "i'll",
        "i've", "i'd", "me", "my", "you", "your", "you're", "we", "our", "us", "he", "she", "his", "her",
        "they", "them", "this", "that", "these", "those", "do", "did", "if", "oh", "ooh", "yeah", "na",
        "la", "just", "can", "will", "all", "no", "not", "don't", "into", "out", "when", "what",
    };

    /// <summary>Scenes built from here until the next call use this style's face.</summary>
    public static void UseFaceOf(LyricStyle? style) => styleFace = style is LyricStyle s && Faces.TryGetValue(s, out var f) ? f : null;

    /// <summary>
    /// When each word of a line is sung, in seconds into the line. Uses the lyrics'
    /// own word timing when they have it (word-perfect). Otherwise it's estimated: by
    /// syllables (how words are actually sung, not by letters), and only across the time
    /// the line takes to sing, so a line before a long instrumental gap doesn't crawl.
    /// </summary>
    public static WordTiming Timing(LineInfo line, IReadOnlyList<string> tokens)
    {
        int n = tokens.Count;
        var start = new double[n];
        var end = new double[n];
        if (n == 0) return new WordTiming(start, end);
        if (line.WordTimes is { } given && given.Count == n)
        {
            for (int i = 0; i < n; i++) start[i] = given[i];
            for (int i = 0; i < n; i++)
                end[i] = i + 1 < n ? Math.Max(start[i] + 0.05, start[i + 1]) : Math.Min(line.Length, start[i] + Syllables(tokens[i]) * 0.35 + 0.2);
            return new WordTiming(start, end);
        }
        double[] weight = tokens.Select(t => Syllables(t) + 0.25).ToArray();
        double total = weight.Sum();
        double span = Math.Max(0.6, Math.Min(line.Length * 0.88, total * 0.30 + 0.4));
        double at = 0;
        for (int i = 0; i < n; i++)
        {
            start[i] = at / total * span;
            at += weight[i];
            end[i] = at / total * span;
        }
        return new WordTiming(start, end);
    }

    /// <summary>How much of the line is sung at <paramref name="into"/>, 0…1, smoothly through each word.</summary>
    public static double Sung(WordTiming t, double into)
    {
        int n = t.Start.Length;
        if (n == 0) return 1;
        for (int i = n - 1; i >= 0; i--)
        {
            if (into < t.Start[i]) continue;
            double within = Math.Clamp((into - t.Start[i]) / Math.Max(0.05, t.End[i] - t.Start[i]), 0, 1);
            return (i + within) / n;
        }
        return 0;
    }

    /// <summary>Rough syllable count: vowel groups for Latin script; for others (Hindi), half the letters.</summary>
    private static double Syllables(string token)
    {
        string w = Clean(token).ToLowerInvariant();
        if (w.Length == 0) return 0.5;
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
            if (w.Length > 2 && w.EndsWith('e') && groups > 1) groups--; // silent e: "love", "time"
            return Math.Max(1, groups);
        }
        return Math.Max(1, LyricText.RevealBoundaries(w).Length / 2.0);
    }

    public static string[] Words(string text) => text.Split(' ', StringSplitOptions.RemoveEmptyEntries);

    // Little pictures for common lyric words (the "Pictures" option).
    private static readonly Dictionary<string, string> Pictures = new(StringComparer.OrdinalIgnoreCase)
    {
        ["love"] = "❤️", ["heart"] = "❤️", ["hearts"] = "❤️", ["fire"] = "🔥", ["burn"] = "🔥", ["burning"] = "🔥",
        ["night"] = "🌙", ["moon"] = "🌙", ["tonight"] = "🌙", ["sun"] = "☀️", ["sunshine"] = "☀️", ["rain"] = "🌧️",
        ["star"] = "⭐", ["stars"] = "⭐", ["dance"] = "💃", ["dancing"] = "💃", ["cry"] = "😢", ["crying"] = "😢",
        ["tears"] = "😢", ["kiss"] = "💋", ["party"] = "🎉", ["music"] = "🎵", ["song"] = "🎵", ["sing"] = "🎤",
        ["phone"] = "📱", ["call"] = "📞", ["eyes"] = "👀", ["time"] = "⏰", ["money"] = "💸", ["car"] = "🚗",
        ["drive"] = "🚗", ["ocean"] = "🌊", ["sea"] = "🌊", ["sky"] = "🌌", ["world"] = "🌍", ["home"] = "🏠",
        ["crown"] = "👑", ["king"] = "👑", ["queen"] = "👑", ["gold"] = "✨", ["light"] = "✨", ["lights"] = "✨",
        ["flower"] = "🌸", ["roses"] = "🌹", ["rose"] = "🌹", ["snow"] = "❄️", ["cold"] = "❄️", ["ghost"] = "👻",
        ["devil"] = "😈", ["angel"] = "😇", ["wine"] = "🍷", ["coffee"] = "☕", ["summer"] = "🌴", ["fly"] = "🕊️",
        // More English lyric imagery.
        ["loving"] = "❤️", ["lover"] = "❤️", ["heartbeat"] = "💓", ["broken"] = "💔", ["heartbreak"] = "💔",
        ["smile"] = "😊", ["smiling"] = "😊", ["happy"] = "😊", ["laugh"] = "😂", ["laughing"] = "😂",
        ["sad"] = "😢", ["lonely"] = "🥀", ["pain"] = "💔", ["dream"] = "💭", ["dreams"] = "💭",
        ["sleep"] = "💤", ["sleeping"] = "💤", ["forever"] = "♾️", ["hug"] = "🤗", ["hugs"] = "🤗",
        ["soul"] = "✨", ["magic"] = "🪄", ["wish"] = "🌠", ["wishes"] = "🌠",
        ["moonlight"] = "🌙", ["sunrise"] = "🌅", ["sunset"] = "🌇", ["morning"] = "🌅",
        ["cloud"] = "☁️", ["clouds"] = "☁️", ["storm"] = "⛈️", ["thunder"] = "⚡", ["lightning"] = "⚡",
        ["rainbow"] = "🌈", ["wind"] = "🍃", ["breeze"] = "🍃", ["rainy"] = "🌧️", ["raining"] = "🌧️",
        ["water"] = "💧", ["river"] = "🏞️", ["waves"] = "🌊", ["beach"] = "🏖️", ["mountain"] = "🏔️",
        ["flowers"] = "🌸", ["garden"] = "🌷", ["tree"] = "🌳", ["leaves"] = "🍃", ["butterfly"] = "🦋",
        ["bird"] = "🐦", ["birds"] = "🐦", ["wings"] = "🪽", ["flying"] = "🕊️",
        ["guitar"] = "🎸", ["piano"] = "🎹", ["drums"] = "🥁", ["melody"] = "🎶", ["rhythm"] = "🎶",
        ["singing"] = "🎤", ["dancer"] = "💃", ["headphones"] = "🎧",
        ["diamond"] = "💎", ["diamonds"] = "💎", ["ring"] = "💍", ["key"] = "🔑", ["keys"] = "🔑",
        ["door"] = "🚪", ["road"] = "🛣️", ["train"] = "🚆", ["plane"] = "✈️", ["city"] = "🏙️",
        ["letter"] = "💌", ["letters"] = "💌", ["lips"] = "💋", ["hands"] = "🤲", ["tea"] = "🍵",
        // Hindi / Hindustani, in Devanagari and common Roman spellings.
        ["दिल"] = "❤️", ["dil"] = "❤️", ["प्यार"] = "❤️", ["pyaar"] = "❤️", ["pyar"] = "❤️",
        ["इश्क"] = "❤️", ["इश्क़"] = "❤️", ["ishq"] = "❤️", ["मोहब्बत"] = "❤️", ["mohabbat"] = "❤️",
        ["धड़कन"] = "💓", ["dhadkan"] = "💓", ["चुम्मा"] = "💋", ["chumma"] = "💋",
        ["मुस्कान"] = "😊", ["muskaan"] = "😊", ["muskan"] = "😊", ["खुशी"] = "😊", ["khushi"] = "😊",
        ["आँसू"] = "😢", ["आंसू"] = "😢", ["aansu"] = "😢", ["दर्द"] = "💔", ["dard"] = "💔",
        ["तन्हा"] = "🥀", ["tanha"] = "🥀", ["उदास"] = "😢", ["udaas"] = "😢", ["udas"] = "😢",
        ["सपना"] = "💭", ["सपने"] = "💭", ["sapna"] = "💭", ["sapne"] = "💭",
        ["ख्वाब"] = "💭", ["ख़्वाब"] = "💭", ["khwab"] = "💭", ["khwaab"] = "💭",
        ["नींद"] = "💤", ["neend"] = "💤", ["रूह"] = "✨", ["rooh"] = "✨",
        ["चाँद"] = "🌙", ["चांद"] = "🌙", ["chaand"] = "🌙", ["chand"] = "🌙",
        ["चाँदनी"] = "🌙", ["चांदनी"] = "🌙", ["chandni"] = "🌙", ["रात"] = "🌙", ["raat"] = "🌙",
        ["रातें"] = "🌙", ["raatein"] = "🌙", ["सूरज"] = "☀️", ["suraj"] = "☀️", ["sooraj"] = "☀️",
        ["धूप"] = "☀️", ["dhoop"] = "☀️", ["सितारे"] = "⭐", ["sitaare"] = "⭐", ["sitare"] = "⭐",
        ["सितारा"] = "⭐", ["sitara"] = "⭐", ["तारे"] = "⭐", ["taare"] = "⭐",
        ["आसमान"] = "🌌", ["aasmaan"] = "🌌", ["aasman"] = "🌌", ["asmaan"] = "🌌",
        ["बारिश"] = "🌧️", ["baarish"] = "🌧️", ["barish"] = "🌧️", ["बरसात"] = "🌧️", ["barsaat"] = "🌧️",
        ["बादल"] = "☁️", ["baadal"] = "☁️", ["badal"] = "☁️", ["बिजली"] = "⚡", ["bijli"] = "⚡",
        ["हवा"] = "🍃", ["hawa"] = "🍃", ["तूफान"] = "⛈️", ["तूफ़ान"] = "⛈️", ["toofan"] = "⛈️",
        ["आग"] = "🔥", ["aag"] = "🔥", ["पानी"] = "💧", ["paani"] = "💧", ["pani"] = "💧",
        ["समंदर"] = "🌊", ["samandar"] = "🌊", ["सागर"] = "🌊", ["saagar"] = "🌊", ["sagar"] = "🌊",
        ["नदी"] = "🏞️", ["nadi"] = "🏞️", ["लहर"] = "🌊", ["lehar"] = "🌊",
        ["फूल"] = "🌸", ["phool"] = "🌸", ["गुलाब"] = "🌹", ["gulaab"] = "🌹", ["gulab"] = "🌹",
        ["तितली"] = "🦋", ["titli"] = "🦋", ["पंछी"] = "🐦", ["panchhi"] = "🐦", ["पंख"] = "🪽", ["pankh"] = "🪽",
        ["दुनिया"] = "🌍", ["duniya"] = "🌍", ["घर"] = "🏠", ["ghar"] = "🏠", ["शहर"] = "🏙️", ["shehar"] = "🏙️",
        ["आँखें"] = "👀", ["आंखें"] = "👀", ["aankhein"] = "👀", ["aankhen"] = "👀", ["नैन"] = "👀", ["nain"] = "👀",
        ["होंठ"] = "💋", ["honth"] = "💋", ["गीत"] = "🎵", ["geet"] = "🎵", ["संगीत"] = "🎶", ["sangeet"] = "🎶",
        ["नाच"] = "💃", ["naach"] = "💃", ["पैसा"] = "💸", ["paisa"] = "💸", ["पैसे"] = "💸", ["paise"] = "💸",
        ["राजा"] = "👑", ["raja"] = "👑", ["रानी"] = "👑", ["rani"] = "👑", ["ताज"] = "👑", ["taaj"] = "👑",
        ["चाय"] = "🍵", ["chai"] = "🍵", ["जादू"] = "🪄", ["jaadu"] = "🪄", ["jadoo"] = "🪄",
        // Directions are literal word matches ("right" can also mean "correct").
        ["up"] = "⬆️", ["upward"] = "⬆️", ["upwards"] = "⬆️", ["above"] = "⬆️",
        ["down"] = "⬇️", ["downward"] = "⬇️", ["downwards"] = "⬇️", ["below"] = "⬇️",
        ["left"] = "⬅️", ["right"] = "➡️", ["forward"] = "➡️", ["forwards"] = "➡️",
        ["back"] = "⬅️", ["backward"] = "⬅️", ["backwards"] = "⬅️", ["ahead"] = "➡️",
        ["north"] = "⬆️", ["south"] = "⬇️", ["east"] = "➡️", ["west"] = "⬅️",
        ["around"] = "🔄", ["round"] = "🔄",
        ["ऊपर"] = "⬆️", ["upar"] = "⬆️", ["ooper"] = "⬆️",
        ["नीचे"] = "⬇️", ["neeche"] = "⬇️", ["niche"] = "⬇️",
        ["बाएँ"] = "⬅️", ["बायें"] = "⬅️", ["बाएं"] = "⬅️", ["baayein"] = "⬅️", ["bayein"] = "⬅️",
        ["दाएँ"] = "➡️", ["दायें"] = "➡️", ["दाएं"] = "➡️", ["daayein"] = "➡️", ["dayein"] = "➡️",
        ["आगे"] = "➡️", ["aage"] = "➡️", ["पीछे"] = "⬅️", ["peeche"] = "⬅️", ["piche"] = "⬅️",
        ["उत्तर"] = "⬆️", ["दक्षिण"] = "⬇️", ["पूरब"] = "➡️", ["पूर्व"] = "➡️", ["पश्चिम"] = "⬅️",
    };

    // The pictures are drawn like type: one colour (the word's own), no colour-emoji
    // artwork. The emoji-style selector (U+FE0F) is dropped so the plain glyph is used,
    // and a thin space keeps the picture from touching the word.
    //
    // Used sparingly: at most one picture per line, and only on about one line in three,
    // so they stay a small surprise instead of decorating everything. Which line and
    // which word are fixed by the line's text, so a line always looks the same.
    public static string Decorate(string text)
    {
        var candidates = Regex.Matches(text, @"\S+").Where(m => Picture(m.Value) != null).ToList();
        if (candidates.Count == 0) return text;
        int hash = StableHash(text);
        if (hash % 3 != 0) return text;
        var pick = candidates[(hash / 3) % candidates.Count];
        string icon = Picture(pick.Value)!.Replace("\uFE0F", "");
        return text[..(pick.Index + pick.Length)] + "\u2009" + icon + text[(pick.Index + pick.Length)..];
    }

    // string.GetHashCode changes every run; this one doesn't.
    private static int StableHash(string s)
    {
        unchecked
        {
            int h = 23;
            foreach (char c in s) h = h * 31 + c;
            return h & 0x7FFFFFFF;
        }
    }

    public static string? Picture(string token) => Pictures.TryGetValue(Clean(token), out var p) ? p : null;

    public static string Clean(string token) => token.Trim().Trim(',', '.', '!', '?', '"', '\'', '(', ')', '-', '…', ';', ':', '।', '॥', '“', '”', '‘', '’', '[', ']', '{', '}', '—', '–');

    public static bool IsSmall(string token) => Clean(token).Length <= 2 || SmallWords.Contains(Clean(token));

    public static Color WithAlpha(Color c, byte a) => Color.FromArgb(a, c.R, c.G, c.B);

    public static double EaseOutBack(double t, double c1 = 1.5)
    {
        double c3 = c1 + 1;
        return 1 + c3 * Math.Pow(t - 1, 3) + c1 * Math.Pow(t - 1, 2);
    }

    public static double EaseOutCubic(double t) => 1 - Math.Pow(1 - t, 3);

    public static double EaseOutBounce(double t)
    {
        const double n = 7.5625, d = 2.75;
        if (t < 1 / d) return n * t * t;
        if (t < 2 / d) return n * (t -= 1.5 / d) * t + 0.75;
        if (t < 2.5 / d) return n * (t -= 2.25 / d) * t + 0.9375;
        return n * (t -= 2.625 / d) * t + 0.984375;
    }

    /// <summary>
    /// While a scene is being built: the stage's width. A block wider than this (a long
    /// word in a big style, a long line in Reveal) is set smaller so it fits instead of
    /// running off the screen. 0 = no limit.
    /// </summary>
    [ThreadStatic] public static double FitWidth;

    /// <summary>Sets <paramref name="b"/>'s text size to <paramref name="size"/>, or smaller so it's no wider than <paramref name="maxWidth"/>.</summary>
    public static void Fit(TextBlock b, double size, double maxWidth)
    {
        b.FontSize = size;
        b.LineHeight = size * 1.02;
        b.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        double width = b.DesiredSize.Width;
        if (maxWidth <= 0 || width <= maxWidth || width <= 0) return;
        double smaller = Math.Max(4, size * maxWidth / width * 0.98);
        b.FontSize = smaller;
        b.LineHeight = smaller * 1.02;
        b.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
    }

    public static TextBlock Block(string text, double size, FontFamily font, Windows.UI.Text.FontWeight weight, Color color)
    {
        var b = new TextBlock
        {
            Text = text,
            FontSize = size,
            FontFamily = font,
            FontWeight = weight,
            Foreground = new SolidColorBrush(color),
            TextWrapping = TextWrapping.NoWrap,
            VerticalAlignment = VerticalAlignment.Bottom,
            LineStackingStrategy = LineStackingStrategy.BlockLineHeight,
            LineHeight = size * 1.02,
            IsColorFontEnabled = false, // pictures in the text's colour, like the letters
        };
        b.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        if (FitWidth > 0 && b.DesiredSize.Width > FitWidth) Fit(b, size, FitWidth);
        return b;
    }

    /// <summary>Greedy rows: add words until the next one would overflow.</summary>
    public static List<List<TextBlock>> Pack(List<TextBlock> blocks, double maxWidth, double gap)
    {
        var rows = new List<List<TextBlock>> { new() };
        double width = 0;
        foreach (var b in blocks)
        {
            double w = b.DesiredSize.Width;
            if (rows[^1].Count > 0 && width + gap + w > maxWidth)
            {
                rows.Add(new List<TextBlock>());
                width = 0;
            }
            width += (rows[^1].Count > 0 ? gap : 0) + w;
            rows[^1].Add(b);
        }
        return rows;
    }
}

/// <summary>
/// Word-by-word styles sharing one layout: words packed into rows, rows nudged
/// sideways (scatter) and leaned (tilt). Only the entrance differs.
/// </summary>
internal sealed class WordsScene : LyricScene
{
    public enum Mode { Poster, Wave, Slot }

    private readonly Mode mode;
    private readonly List<(FrameworkElement Word, CompositeTransform Move, double At, double Spin)> words = new();
    private readonly double rise;

    public WordsScene(LineInfo line, Size area, LyricsLook look, Mode mode) : base(line, area, look)
    {
        this.mode = mode;
        string[] tokens = Typo.Words(line.Text);
        var timing = Typo.Timing(line, tokens);
        if (tokens.Length == 0) return;

        int hero = -1;
        if (mode == Mode.Poster)
        {
            for (int i = 0; i < tokens.Length; i++)
            {
                if (!Typo.IsSmall(tokens[i]) && (hero < 0 || Typo.Clean(tokens[i]).Length > Typo.Clean(tokens[hero]).Length)) hero = i;
            }
        }

        // Shrink until it fits: at most 4 rows, 80% of the width.
        double baseSize = area.Height * (mode == Mode.Poster ? 0.15 : 0.12);
        List<List<TextBlock>> rows;
        while (true)
        {
            var styleRandom = new Random(line.Seed);
            var blocks = new List<TextBlock>();
            for (int i = 0; i < tokens.Length; i++) blocks.Add(Word(tokens[i], i == hero, baseSize, styleRandom));
            rows = Typo.Pack(blocks, area.Width * 0.8, baseSize * 0.22);
            double height = rows.Sum(r => r.Max(b => b.DesiredSize.Height));
            if ((rows.Count <= 4 && height <= area.Height * 0.8) || baseSize < 24) break;
            baseSize *= 0.88;
        }
        rise = baseSize * 0.35;

        var random = new Random(line.Seed ^ 0x5bd1);
        var stack = new StackPanel
        {
            Spacing = baseSize * 0.02,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        int index = 0;
        foreach (var row in rows)
        {
            var rowPanel = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = baseSize * 0.22,
                HorizontalAlignment = HorizontalAlignment.Center,
                RenderTransformOrigin = new Point(0.5, 0.5),
                RenderTransform = new CompositeTransform
                {
                    TranslateX = (random.NextDouble() - 0.5) * area.Width * 0.3 * look.Scatter,
                    Rotation = (random.NextDouble() - 0.5) * 16 * look.Tilt,
                },
            };
            foreach (var block in row)
            {
                var move = new CompositeTransform();
                block.RenderTransform = move;
                block.RenderTransformOrigin = new Point(0.5, 0.75);
                double at = line.RevealAll ? -1 : timing.Start[index] / Line.Length;
                double spin = (random.NextDouble() - 0.5) * 2;

                if (mode == Mode.Slot)
                {
                    // Each word rolls up inside its own window, like a slot machine reel.
                    var reel = new Grid { VerticalAlignment = VerticalAlignment.Bottom, Height = block.DesiredSize.Height };
                    reel.Clip = new RectangleGeometry { Rect = new Rect(0, 0, block.DesiredSize.Width + 4, block.DesiredSize.Height) };
                    reel.Children.Add(block);
                    rowPanel.Children.Add(reel);
                }
                else
                {
                    rowPanel.Children.Add(block);
                }
                words.Add((block, move, at, spin));

                index++;
            }
            stack.Children.Add(rowPanel);
        }
        Children.Add(stack);
        Update(line.Start);
    }

    private TextBlock Word(string token, bool isHero, double baseSize, Random random)
    {
        var c = Look.Colors;
        if (isHero) return Typo.Block(token, baseSize * 1.35, Typo.Display, FontWeights.Black, c[0]);
        if (Typo.IsSmall(token))
        {
            return Typo.Block(token, baseSize * (mode == Mode.Poster ? 0.5 : 0.62), Typo.Display, FontWeights.SemiBold, Look.Ink);
        }

        double size = baseSize * (0.8 + random.NextDouble() * 0.2);
        Color color = random.NextDouble() < 0.4 ? Look.Ink : c[1 + random.Next(c.Count - 1)];
        if (mode != Mode.Poster) return Typo.Block(token, size, Typo.Display, FontWeights.ExtraBold, color);

        double pick = random.NextDouble();
        if (pick < 0.22)
        {
            var b = Typo.Block(token, size, Typo.Serif, FontWeights.Bold, color);
            b.FontStyle = Windows.UI.Text.FontStyle.Italic;
            b.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            return b;
        }
        if (pick < 0.4) return Typo.Block(token, size * 1.08, Typo.Condensed, FontWeights.Bold, color);
        return Typo.Block(token, size, Typo.Display, FontWeights.ExtraBold, color);
    }

    public override void Update(TimeSpan position)
    {
        double into = Into(position);
        int n = 0;
        foreach (var (word, move, at, spin) in words)
        {
            n++;
            double landing = mode == Mode.Slot ? 0.4 : 0.25;
            double p = at < 0 ? 1 : Math.Clamp((into - at * Line.Length) / landing, 0, 1);
            switch (mode)
            {
                case Mode.Wave:
                    // Lands, then keeps bobbing gently, each word a little behind the last.
                    word.Opacity = p;
                    move.ScaleX = move.ScaleY = 0.8 + 0.2 * Typo.EaseOutBack(p);
                    move.TranslateY = (1 - p) * rise + Math.Sin(into * 2.6 - n * 0.7) * rise * 0.22 * p;
                    move.Rotation = Math.Sin(into * 2.6 - n * 0.7) * 3 * Look.Tilt;
                    break;

                case Mode.Slot:
                    word.Opacity = p > 0 ? 1 : 0;
                    move.ScaleX = move.ScaleY = 1;
                    move.TranslateY = (1 - Typo.EaseOutBack(p, 1.2)) * word.DesiredSize.Height;
                    break;

                default:
                    word.Opacity = p;
                    double pop = 0.6 + 0.4 * Typo.EaseOutBack(p);
                    move.ScaleX = move.ScaleY = pop;
                    move.TranslateY = (1 - p) * rise;
                    break;
            }
        }
    }
}

/// <summary>Lines: a scrolling lyrics list; the sung line lights up word by word, the next lines fade below.</summary>
internal sealed class LinesScene : LyricScene
{
    // A scrolling lyrics list. The line being sung sits a little above the middle, in
    // colour: each word fills with the accent as it's sung and lifts a touch while it's
    // the word being sung. The line before waits faintly above; the next lines follow
    // below, tinted with the album's other colours and fading away. When the next line
    // comes the whole list glides up one line.
    private readonly List<(TextBlock Word, SolidColorBrush Ink, TranslateTransform Lift, double Start, double End)> words = new();
    private readonly TranslateTransform slide = new();
    private readonly double step, size;
    private readonly Color accent, dim;

    public LinesScene(LineInfo line, Size area, LyricsLook look) : base(line, area, look)
    {
        accent = look.Colors[0];
        dim = Typo.WithAlpha(look.Ink, 95);
        string[] tokens = Typo.Words(line.Text);
        size = area.Height * 0.078;
        double width = area.Width * 0.82;
        List<List<TextBlock>> rows;
        while (true)
        {
            var blocks = tokens.Select(t => Typo.Block(t, size, Typo.Display, FontWeights.Bold, dim)).ToList();
            rows = Typo.Pack(blocks, width, size * 0.27);
            if (rows.Count <= 2 || size < 24) break;
            size *= 0.92;
        }
        double gap = size * 0.55;
        double lineH = size * 1.14;
        step = rows.Count * lineH + gap;

        var list = new StackPanel
        {
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Top,
            Width = width,
            Spacing = gap,
            RenderTransform = slide,
        };

        // The line before, faint, above.
        TextBlock Faint(string text, Color c, double opacity) => new()
        {
            Text = text,
            FontSize = size,
            FontWeight = FontWeights.Bold,
            FontFamily = Typo.Display,
            Foreground = Brush(c),
            Opacity = opacity,
            TextAlignment = TextAlignment.Center,
            TextWrapping = TextWrapping.Wrap,
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxLines = 2,
            LineStackingStrategy = LineStackingStrategy.BlockLineHeight,
            LineHeight = lineH,
            IsColorFontEnabled = false,
        };
        double previousHeight = 0;
        if (!string.IsNullOrWhiteSpace(line.Previous))
        {
            var before = Faint(line.Previous!, look.Ink, 0.22);
            before.MaxLines = 1;
            list.Children.Add(before);
            previousHeight = lineH + gap;
        }
        // The current line sits at about 40% of the height.
        list.Margin = new Thickness(0, Math.Max(0, area.Height * 0.40 - previousHeight), 0, 0);

        // The line being sung, word by word.
        var current = new StackPanel();
        var timing = Typo.Timing(line, tokens);
        int index = 0;
        foreach (var row in rows)
        {
            var panel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = size * 0.27, HorizontalAlignment = HorizontalAlignment.Center };
            foreach (var b in row)
            {
                b.IsColorFontEnabled = false;
                var lift = new TranslateTransform();
                b.RenderTransform = lift;
                panel.Children.Add(b);
                words.Add((b, (SolidColorBrush)b.Foreground, lift, timing.Start[index], timing.End[index]));
                index++;
            }
            current.Children.Add(panel);
        }
        list.Children.Add(current);

        // What's coming: tinted with the album's other colours, fading line by line.
        // Three lines on screen at a time: the one before, the one being sung, the next one.
        double[] fade = { 0.5 };
        var coming = line.After ?? (line.Next != null ? new[] { line.Next } : Array.Empty<string>());
        for (int i = 0; i < coming.Count && i < fade.Length; i++)
        {
            var tint = look.Colors[(i % Math.Max(1, look.Colors.Count - 1)) + (look.Colors.Count > 1 ? 1 : 0)];
            list.Children.Add(Faint(coming[i], Mix(look.Ink, tint, 0.45), fade[i]));
        }
        Children.Add(list);
        Update(line.Start);
    }

    public override void Update(TimeSpan position)
    {
        double into = Into(position);
        double arrive = Line.RevealAll ? 1 : Typo.EaseOutCubic(Math.Clamp(into / 0.5, 0, 1));
        slide.Y = (1 - arrive) * step;
        foreach (var (word, ink, lift, start, end) in words)
        {
            double fill = Line.RevealAll ? 1 : Math.Clamp((into - start) / 0.18, 0, 1);
            bool now = !Line.RevealAll && into >= start && into < end + 0.1;
            ink.Color = Mix(dim, accent, fill);
            lift.Y = now ? -size * 0.06 * fill : 0;
        }
    }

    /// <summary>Leaving: the list carries on up and the old line fades.</summary>
    public override void Leave(double t)
    {
        slide.Y = -step * Typo.EaseOutCubic(t);
        Opacity = 1 - t;
    }

    private static Color Mix(Color a, Color b, double t) => Color.FromArgb(
        (byte)(a.A + (b.A - a.A) * t), (byte)(a.R + (b.R - a.R) * t), (byte)(a.G + (b.G - a.G) * t), (byte)(a.B + (b.B - a.B) * t));
}

/// <summary>Letters typed out one by one, with a blinking cursor.</summary>
internal sealed class TypewriterScene : LyricScene
{
    private readonly TextBlock text;
    private readonly TextBlock caret;
    private readonly WordTiming timing;
    private readonly int[] textElements;

    public TypewriterScene(LineInfo line, Size area, LyricsLook look) : base(line, area, look)
    {
        timing = Typo.Timing(line, Typo.Words(line.Text));
        textElements = LyricText.RevealBoundaries(line.Text);
        double size = area.Height * 0.075;
        text = new TextBlock
        {
            IsColorFontEnabled = false,
            FontFamily = Typo.Mono,
            FontSize = size,
            FontWeight = FontWeights.SemiBold,
            Foreground = Brush(look.Ink),
            TextWrapping = TextWrapping.Wrap,
            MaxWidth = area.Width * 0.75,
            VerticalAlignment = VerticalAlignment.Center,
        };
        caret = new TextBlock
        {
            IsColorFontEnabled = false,
            Text = "▌",
            FontFamily = Typo.Mono,
            FontSize = size,
            Foreground = Brush(look.Colors[0]),
            VerticalAlignment = VerticalAlignment.Bottom,
        };
        var prompt = new TextBlock
        {
            IsColorFontEnabled = false,
            Text = "> ",
            FontFamily = Typo.Mono,
            FontSize = size,
            Foreground = Brush(look.Colors[0]),
            VerticalAlignment = VerticalAlignment.Top,
        };
        var row = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        row.Children.Add(prompt);
        row.Children.Add(text);
        row.Children.Add(caret);
        Children.Add(row);
        Update(line.Start);
    }

    public override void Update(TimeSpan position)
    {
        double into = Into(position);
        string full = Line.Text;
        int shown = Line.RevealAll ? textElements.Length : (int)Math.Round(textElements.Length * Typo.Sung(timing, into));
        int end = shown >= textElements.Length ? full.Length : textElements[shown];
        text.Text = full[..end];
        // Solid while typing, blinking once the line is done.
        caret.Opacity = shown < textElements.Length ? 1 : (into * 2 % 1 < 0.5 ? 1 : 0);
    }
}

/// <summary>One word at a time, huge, with the words either side of it small.</summary>
internal sealed class BigWordsScene : LyricScene
{
    private readonly string[] tokens;
    private readonly WordTiming timing;
    private readonly TextBlock before, now, after;
    private readonly CompositeTransform pop = new();
    private readonly double smallSize, bigSize, maxWidth;
    private int shown = -2;

    public BigWordsScene(LineInfo line, Size area, LyricsLook look) : base(line, area, look)
    {
        tokens = Typo.Words(line.Text);
        timing = Typo.Timing(line, tokens);
        double h = area.Height;
        smallSize = h * 0.06;
        bigSize = h * 0.26;
        maxWidth = area.Width * 0.94;
        before = Typo.Block("", h * 0.06, Typo.Display, FontWeights.SemiBold, Typo.WithAlpha(look.Ink, 200));
        now = Typo.Block("", h * 0.26, Typo.Display, FontWeights.Black, look.Colors[0]);
        after = Typo.Block("", h * 0.06, Typo.Serif, FontWeights.Bold, Typo.WithAlpha(look.Ink, 200));
        after.FontStyle = Windows.UI.Text.FontStyle.Italic;
        now.RenderTransform = pop;
        now.RenderTransformOrigin = new Point(0.5, 0.5);
        var stack = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Spacing = -h * 0.03 };
        foreach (var t in new[] { before, now, after })
        {
            t.HorizontalAlignment = HorizontalAlignment.Center;
            stack.Children.Add(t);
        }
        Children.Add(stack);
        Update(line.Start);
    }

    public override void Update(TimeSpan position)
    {
        if (tokens.Length == 0) return;
        double into = Into(position);
        int i = 0;
        for (int k = 0; k < tokens.Length; k++) if (Line.RevealAll || into >= timing.Start[k]) i = k;
        if (i != shown)
        {
            shown = i;
            before.Text = i > 0 ? tokens[i - 1] : "";
            now.Text = tokens[i];
            after.Text = i + 1 < tokens.Length ? tokens[i + 1] : "";
            // A long word is set smaller rather than cut off.
            Typo.Fit(before, smallSize, maxWidth);
            Typo.Fit(now, bigSize, maxWidth);
            Typo.Fit(after, smallSize, maxWidth);
        }
        // Each new word pops in.
        double sinceWord = into - timing.Start[i];
        double p = Line.RevealAll ? 1 : Math.Clamp(sinceWord / 0.2, 0, 1);
        pop.ScaleX = pop.ScaleY = 0.7 + 0.3 * Typo.EaseOutBack(p);
        now.Opacity = Math.Min(1, p * 2);
    }
}

/// <summary>Neon: each word with a soft halo of colour that breathes.</summary>
internal sealed class GlowScene : LyricScene
{
    private readonly List<(Grid Word, double At, TextBlock[] Halo)> words = new();

    public GlowScene(LineInfo line, Size area, LyricsLook look) : base(line, area, look)
    {
        string[] tokens = Typo.Words(line.Text);
        var timing = Typo.Timing(line, tokens);
        double size = area.Height * 0.1;
        List<List<TextBlock>> rows;
        while (true)
        {
            rows = Typo.Pack(tokens.Select(t => Typo.Block(t, size, Typo.Display, FontWeights.Bold, look.Ink)).ToList(), area.Width * 0.8, size * 0.3);
            if (rows.Count <= 3 || size < 24) break;
            size *= 0.9;
        }
        var stack = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        int index = 0;
        foreach (var row in rows)
        {
            var panel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = size * 0.3, HorizontalAlignment = HorizontalAlignment.Center };
            foreach (var front in row)
            {
                // Behind the word: three larger, faint copies in the accent colour make the glow.
                var halo = new TextBlock[3];
                var cell = new Grid();
                for (int k = 0; k < 3; k++)
                {
                    halo[k] = Typo.Block(front.Text, size, Typo.Display, FontWeights.Bold, Typo.WithAlpha(look.Colors[0], 70));
                    double grow = 1.04 + k * 0.05;
                    halo[k].RenderTransform = new ScaleTransform { ScaleX = grow, ScaleY = grow };
                    halo[k].RenderTransformOrigin = new Point(0.5, 0.5);
                    cell.Children.Add(halo[k]);
                }
                cell.Children.Add(front);
                panel.Children.Add(cell);
                words.Add((cell, line.RevealAll ? -1 : timing.Start[index] / Line.Length, halo));
                index++;
            }
            stack.Children.Add(panel);
        }
        Children.Add(stack);
        Update(line.Start);
    }

    public override void Update(TimeSpan position)
    {
        double into = Into(position);
        double pulse = 0.75 + 0.25 * Math.Sin(into * 3);
        foreach (var (word, at, halo) in words)
        {
            double p = at < 0 ? 1 : Math.Clamp((into - at * Line.Length) / 0.35, 0, 1);
            word.Opacity = p;
            foreach (var h in halo) h.Opacity = pulse * p;
        }
    }
}

/// <summary>A calm serif line whose letters slowly spread apart, like a long breath out.</summary>
internal sealed class BreathScene : LyricScene
{
    private readonly TextBlock text;

    public BreathScene(LineInfo line, Size area, LyricsLook look) : base(line, area, look)
    {
        text = new TextBlock
        {
            IsColorFontEnabled = false,
            Text = line.Text,
            FontFamily = Typo.Serif,
            FontSize = area.Height * 0.075,
            FontWeight = FontWeights.Normal,
            FontStyle = Windows.UI.Text.FontStyle.Italic,
            Foreground = Brush(look.Ink),
            TextWrapping = TextWrapping.Wrap,
            TextAlignment = TextAlignment.Center,
            MaxWidth = area.Width * 0.8,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        Children.Add(text);
        Update(line.Start);
    }

    public override void Update(TimeSpan position)
    {
        double t = Math.Clamp(Into(position) / Line.Length, 0, 1);
        text.CharacterSpacing = (int)(40 + 220 * Typo.EaseOutCubic(t));
        text.Opacity = Math.Clamp(Into(position) / 0.6, 0, 1);
    }
}

/// <summary>Karaoke wipe: the line fills with colour from left to right as it's sung.</summary>
internal sealed class RevealScene : LyricScene
{
    private readonly WordTiming timing;
    private readonly GradientStop sungEdge, waitingEdge;

    public RevealScene(LineInfo line, Size area, LyricsLook look) : base(line, area, look)
    {
        timing = Typo.Timing(line, Typo.Words(line.Text));
        // One line only, shrunk until it fits, so the wipe runs straight across.
        double size = area.Height * 0.09;
        TextBlock block;
        while (true)
        {
            block = Typo.Block(line.Text, size, Typo.Display, FontWeights.ExtraBold, look.Ink);
            if (block.DesiredSize.Width <= area.Width * 0.9 || size < 20) break;
            size *= 0.92;
        }
        sungEdge = new GradientStop { Color = look.Colors[0], Offset = 0 };
        waitingEdge = new GradientStop { Color = look.Soft, Offset = 0 };
        block.Foreground = new LinearGradientBrush
        {
            StartPoint = new Point(0, 0),
            EndPoint = new Point(1, 0),
            GradientStops = { new GradientStop { Color = look.Colors[0], Offset = 0 }, sungEdge, waitingEdge, new GradientStop { Color = look.Soft, Offset = 1 } },
        };
        block.HorizontalAlignment = HorizontalAlignment.Center;
        block.VerticalAlignment = VerticalAlignment.Center;
        Children.Add(block);
        Update(line.Start);
    }

    public override void Update(TimeSpan position)
    {
        double p = Line.RevealAll ? 1 : Typo.Sung(timing, Into(position));
        sungEdge.Offset = p;
        waitingEdge.Offset = Math.Min(1, p + 0.03);
    }
}
