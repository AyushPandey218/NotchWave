using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;
using Windows.UI;

namespace NotchWave.Media;

/// <summary>
/// Everything the lyrics need from a cover:
///   • Colors: up to three distinct, vivid colours of the album, made light enough to read
///     on a dark background (the words, the glows);
///   • OnLight: the same hues made dark enough to read on white;
///   • Deep: the album's dominant colours, rich and dark, for the Aura gradient;
///   • Backdrop: a very soft, blurred copy for washes.
/// </summary>
internal sealed record ArtLook(IReadOnlyList<Color> Colors, ImageSource? Backdrop, IReadOnlyList<Color> Deep, IReadOnlyList<Color> OnLight);

internal static class ArtPalette
{
    // Pinks and violets, used when there's no cover.
    public static readonly IReadOnlyList<Color> Fallback = new[]
    {
        Color.FromArgb(255, 255, 122, 220),
        Color.FromArgb(255, 196, 150, 255),
        Color.FromArgb(255, 255, 196, 236),
    };

    public static readonly IReadOnlyList<Color> FallbackDeep = new[]
    {
        Color.FromArgb(255, 92, 28, 84),
        Color.FromArgb(255, 58, 36, 110),
        Color.FromArgb(255, 34, 18, 52),
    };

    public static readonly IReadOnlyList<Color> FallbackOnLight = new[]
    {
        Color.FromArgb(255, 176, 30, 140),
        Color.FromArgb(255, 110, 60, 190),
        Color.FromArgb(255, 150, 70, 150),
    };

    private static ArtLook Plain => new(Fallback, null, FallbackDeep, FallbackOnLight);

    public static async Task<ArtLook> FromAsync(byte[]? art)
    {
        if (art == null) return Plain;
        try
        {
            using var stream = new InMemoryRandomAccessStream();
            using (var writer = new DataWriter(stream))
            {
                writer.WriteBytes(art);
                await writer.StoreAsync();
                writer.DetachStream();
            }
            stream.Seek(0);
            var decoder = await BitmapDecoder.CreateAsync(stream);

            var (colors, deep, onLight) = Pick(await Pixels(decoder, 64));
            var backdrop = await Backdrop(await Pixels(decoder, 28), 28);
            return new ArtLook(colors, backdrop, deep, onLight);
        }
        catch
        {
            return Plain;
        }
    }

    private static async Task<byte[]> Pixels(BitmapDecoder decoder, uint size)
    {
        var t = new BitmapTransform { ScaledWidth = size, ScaledHeight = size, InterpolationMode = BitmapInterpolationMode.Fant };
        var data = await decoder.GetPixelDataAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied, t,
            ExifOrientationMode.RespectExifOrientation, ColorManagementMode.DoNotColorManage);
        return data.DetachPixelData();
    }

    // =====================================================================
    //  Finding the album's colours
    // =====================================================================

    /// <summary>A colour in OKLab (perceptual: equal steps look equally different).</summary>
    private readonly record struct Lab(double L, double A, double B)
    {
        public double Chroma => Math.Sqrt(A * A + B * B);
        public double Hue => (Math.Atan2(B, A) * 180 / Math.PI + 360) % 360;
    }

    private sealed class Cluster
    {
        public Lab Center;
        public double Weight;
    }

    /// <summary>
    /// Groups the cover's pixels into its main colours (k-means in OKLab), then picks:
    /// for the words, the most vivid distinct hues (weighted by how much of the cover
    /// they cover); for Aura, the most dominant ones. Grey covers get soft neutrals,
    /// tinted with whatever little colour they have, never a made-up pink.
    /// </summary>
    private static (List<Color> Text, List<Color> Deep, List<Color> OnLight) Pick(byte[] px)
    {
        var points = new List<Lab>(px.Length / 4);
        for (int i = 0; i + 3 < px.Length; i += 4)
        {
            if (px[i + 3] < 128) continue; // transparent edges
            points.Add(ToLab(px[i + 2], px[i + 1], px[i]));
        }
        if (points.Count == 0) return (Fallback.ToList(), FallbackDeep.ToList(), FallbackOnLight.ToList());

        var clusters = KMeans(points, 8);
        double total = clusters.Sum(c => c.Weight);

        // ----- the words: vivid and distinct -----
        // A colour counts when it covers a bit of the cover, or is strong and covers a little
        // (the red stripe on a black sleeve).
        var colourful = clusters.Where(c =>
            (c.Center.Chroma > 0.045 && c.Weight / total > 0.012) || (c.Center.Chroma > 0.09 && c.Weight / total > 0.003)).ToList();
        var text = new List<Lab>();
        foreach (var c in colourful.OrderByDescending(c => Math.Pow(c.Weight / total, 0.45) * (c.Center.Chroma + 0.02) * (0.4 + c.Center.L)))
        {
            if (text.Count == 3) break;
            if (text.Any(t => HueGap(t.Hue, c.Center.Hue) < 28)) continue;
            text.Add(c.Center);
        }

        // ----- Aura: what the cover is mostly made of -----
        var deep = new List<Lab>();
        foreach (var c in clusters.OrderByDescending(c => c.Weight * (0.35 + Math.Min(0.25, c.Center.Chroma) * 3)))
        {
            if (deep.Count == 3) break;
            if (deep.Any(d => Distance(d, c.Center) < 0.08)) continue;
            deep.Add(c.Center);
        }

        if (text.Count == 0)
        {
            // A grey (or black-and-white) cover: near-white words with a hint of its tone.
            var tone = clusters.OrderByDescending(c => c.Weight).First().Center;
            double h = tone.Hue * Math.PI / 180, ch = Math.Min(0.02, tone.Chroma);
            text.Add(new Lab(0.95, ch * Math.Cos(h), ch * Math.Sin(h)));
            text.Add(new Lab(0.82, ch * Math.Cos(h), ch * Math.Sin(h)));
            text.Add(new Lab(0.70, ch * Math.Cos(h), ch * Math.Sin(h)));
        }
        while (deep.Count < 3) deep.Add(deep[^1] with { L = deep[^1].L * 0.7 });

        // Lightness for words on dark (light enough to read) and on white (dark enough),
        // keeping each hue and as much colour as fits. Same-looking neighbours are spread
        // apart so the three never come out identical.
        var darkL = text.Select(t => Math.Clamp(t.L, 0.78, 0.93)).ToList();
        var lightL = text.Select(t => Math.Clamp(t.L, 0.36, 0.5)).ToList();
        for (int i = 1; i < text.Count; i++)
        {
            for (int j = 0; j < i; j++)
            {
                bool alike = HueGap(text[i].Hue, text[j].Hue) < 28 || (text[i].Chroma < 0.03 && text[j].Chroma < 0.03);
                if (!alike) continue;
                if (Math.Abs(darkL[i] - darkL[j]) < 0.04) darkL[i] = Math.Max(0.72, darkL[j] - 0.06);
                if (Math.Abs(lightL[i] - lightL[j]) < 0.04) lightL[i] = Math.Max(0.24, lightL[j] - 0.08);
            }
        }
        var onDark = text.Select((t, i) => Fit(darkL[i], t.Chroma * 1.08, t.Hue)).ToList();
        var onLight = text.Select((t, i) => Fit(lightL[i], t.Chroma * 1.1, t.Hue)).ToList();
        // Fewer than three hues: lighter, softer (and on white, darker) shades of the first.
        for (int k = 1; onDark.Count < 3; k++)
        {
            onDark.Add(Fit(Math.Min(0.96, darkL[0] + 0.06 * k), text[0].Chroma * Math.Pow(0.72, k), text[0].Hue));
            onLight.Add(Fit(Math.Max(0.28, lightL[0] - 0.07 * k), text[0].Chroma * Math.Pow(0.85, k), text[0].Hue));
        }
        // Aura: deep and rich, darkest last (the gradient runs light → dark).
        var aura = deep.Select((d, i) => Fit(Math.Clamp(d.L, 0.30, 0.56) - i * 0.04, Math.Min(0.2, d.Chroma * 1.25), d.Hue)).ToList();
        return (onDark, aura, onLight);
    }

    /// <summary>k-means with a fixed, spread-out start (the same cover always gives the same colours).</summary>
    private static List<Cluster> KMeans(List<Lab> points, int k)
    {
        // Start: the first point, then repeatedly the point farthest from all chosen ones.
        var centers = new List<Lab> { points[points.Count / 2] };
        var nearest = points.Select(p => Distance(p, centers[0])).ToArray();
        while (centers.Count < k)
        {
            int far = 0;
            for (int i = 1; i < points.Count; i++) if (nearest[i] > nearest[far]) far = i;
            if (nearest[far] < 0.02) break; // fewer real colours than k
            centers.Add(points[far]);
            for (int i = 0; i < points.Count; i++) nearest[i] = Math.Min(nearest[i], Distance(points[i], points[far]));
        }

        var assign = new int[points.Count];
        for (int round = 0; round < 12; round++)
        {
            for (int i = 0; i < points.Count; i++)
            {
                int best = 0;
                double bestD = double.MaxValue;
                for (int c = 0; c < centers.Count; c++)
                {
                    double d = Distance(points[i], centers[c]);
                    if (d < bestD) { bestD = d; best = c; }
                }
                assign[i] = best;
            }
            var sum = new (double L, double A, double B, int N)[centers.Count];
            for (int i = 0; i < points.Count; i++)
            {
                var s = sum[assign[i]];
                sum[assign[i]] = (s.L + points[i].L, s.A + points[i].A, s.B + points[i].B, s.N + 1);
            }
            for (int c = 0; c < centers.Count; c++)
            {
                if (sum[c].N > 0) centers[c] = new Lab(sum[c].L / sum[c].N, sum[c].A / sum[c].N, sum[c].B / sum[c].N);
            }
        }

        var clusters = centers.Select(c => new Cluster { Center = c }).ToList();
        foreach (int a in assign) clusters[a].Weight++;
        return clusters.Where(c => c.Weight > 0).ToList();
    }

    private static double Distance(Lab x, Lab y)
    {
        double dl = x.L - y.L, da = x.A - y.A, db = x.B - y.B;
        return Math.Sqrt(dl * dl + da * da + db * db);
    }

    private static double HueGap(double a, double b)
    {
        double d = Math.Abs(a - b) % 360;
        return Math.Min(d, 360 - d);
    }

    // ----- OKLab ⇄ sRGB -----

    private static double ToLinear(double c) => c <= 0.04045 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4);
    private static double ToGamma(double c) => c <= 0.0031308 ? c * 12.92 : 1.055 * Math.Pow(c, 1 / 2.4) - 0.055;

    private static Lab ToLab(byte r8, byte g8, byte b8)
    {
        double r = ToLinear(r8 / 255.0), g = ToLinear(g8 / 255.0), b = ToLinear(b8 / 255.0);
        double l = Math.Cbrt(0.4122214708 * r + 0.5363325363 * g + 0.0514459929 * b);
        double m = Math.Cbrt(0.2119034982 * r + 0.6806995451 * g + 0.1073969566 * b);
        double s = Math.Cbrt(0.0883024619 * r + 0.2817188376 * g + 0.6299787005 * b);
        return new Lab(
            0.2104542553 * l + 0.7936177850 * m - 0.0040720468 * s,
            1.9779984951 * l - 2.4285922050 * m + 0.4505937099 * s,
            0.0259040371 * l + 0.7827717662 * m - 0.8086757660 * s);
    }

    /// <summary>Linear sRGB of an OKLab colour (may fall outside 0…1 when out of gamut).</summary>
    private static (double R, double G, double B) ToLinearRgb(double L, double a, double b)
    {
        double l = Math.Pow(L + 0.3963377774 * a + 0.2158037573 * b, 3);
        double m = Math.Pow(L - 0.1055613458 * a - 0.0638541728 * b, 3);
        double s = Math.Pow(L - 0.0894841775 * a - 1.2914855480 * b, 3);
        return (
            4.0767416621 * l - 3.3077115913 * m + 0.2309699292 * s,
            -1.2684380046 * l + 2.6097574011 * m - 0.3413193965 * s,
            -0.0041960863 * l - 0.7034186147 * m + 1.7076147010 * s);
    }

    /// <summary>
    /// The colour with this lightness and hue and as much of <paramref name="chroma"/> as
    /// sRGB can show (lowered until it fits, so the hue never shifts).
    /// </summary>
    private static Color Fit(double L, double chroma, double hue)
    {
        double h = hue * Math.PI / 180;
        for (int step = 0; step < 24; step++)
        {
            var (r, g, b) = ToLinearRgb(L, chroma * Math.Cos(h), chroma * Math.Sin(h));
            if ((r >= -0.001 && r <= 1.001 && g >= -0.001 && g <= 1.001 && b >= -0.001 && b <= 1.001) || chroma < 0.002)
            {
                return Color.FromArgb(255, To8(r), To8(g), To8(b));
            }
            chroma *= 0.88;
        }
        var (r2, g2, b2) = ToLinearRgb(L, 0, 0);
        return Color.FromArgb(255, To8(r2), To8(g2), To8(b2));
    }

    private static byte To8(double linear) => (byte)Math.Round(Math.Clamp(ToGamma(Math.Clamp(linear, 0, 1)), 0, 1) * 255);

    /// <summary>
    /// A tiny, blurred copy of the cover. Stretched to full screen it becomes a
    /// smooth colour wash, with no visible pixels.
    /// </summary>
    private static async Task<ImageSource> Backdrop(byte[] px, int size)
    {
        for (int pass = 0; pass < 3; pass++) px = BoxBlur(px, size, radius: 2);

        using var stream = new InMemoryRandomAccessStream();
        var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, stream);
        encoder.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied, (uint)size, (uint)size, 96, 96, px);
        await encoder.FlushAsync();
        stream.Seek(0);
        var image = new BitmapImage();
        await image.SetSourceAsync(stream);
        return image;
    }

    private static byte[] BoxBlur(byte[] src, int size, int radius)
    {
        var dst = new byte[src.Length];
        for (int y = 0; y < size; y++)
        {
            for (int x = 0; x < size; x++)
            {
                int b = 0, g = 0, r = 0, n = 0;
                for (int dy = -radius; dy <= radius; dy++)
                {
                    int yy = Math.Clamp(y + dy, 0, size - 1);
                    for (int dx = -radius; dx <= radius; dx++)
                    {
                        int xx = Math.Clamp(x + dx, 0, size - 1);
                        int i = (yy * size + xx) * 4;
                        b += src[i];
                        g += src[i + 1];
                        r += src[i + 2];
                        n++;
                    }
                }
                int o = (y * size + x) * 4;
                dst[o] = (byte)(b / n);
                dst[o + 1] = (byte)(g / n);
                dst[o + 2] = (byte)(r / n);
                dst[o + 3] = 255;
            }
        }
        return dst;
    }
}
