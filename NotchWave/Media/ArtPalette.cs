using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;
using Windows.UI;

namespace NotchWave.Media;

/// <summary>
/// Everything the desktop lyrics need from a cover: a few bright colours
/// for the words, and a very soft, blurred version for the background.
/// </summary>
internal sealed record ArtLook(IReadOnlyList<Color> Colors, ImageSource? Backdrop);

internal static class ArtPalette
{
    // Pinks and violets, used when there's no cover or it's grey.
    public static readonly IReadOnlyList<Color> Fallback = new[]
    {
        Color.FromArgb(255, 255, 122, 220),
        Color.FromArgb(255, 196, 150, 255),
        Color.FromArgb(255, 255, 196, 236),
    };

    public static async Task<ArtLook> FromAsync(byte[]? art)
    {
        if (art == null) return new ArtLook(Fallback, null);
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

            var colors = Pick(await Pixels(decoder, 24));
            var backdrop = await Backdrop(await Pixels(decoder, 28), 28);
            return new ArtLook(colors.Count > 0 ? colors : Fallback, backdrop);
        }
        catch
        {
            return new ArtLook(Fallback, null);
        }
    }

    private static async Task<byte[]> Pixels(BitmapDecoder decoder, uint size)
    {
        var t = new BitmapTransform { ScaledWidth = size, ScaledHeight = size, InterpolationMode = BitmapInterpolationMode.Fant };
        var data = await decoder.GetPixelDataAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied, t,
            ExifOrientationMode.RespectExifOrientation, ColorManagementMode.DoNotColorManage);
        return data.DetachPixelData();
    }

    /// <summary>
    /// Groups colourful pixels by hue and returns up to three of the strongest
    /// distinct hues, brightened so they read well on a dark background.
    /// </summary>
    private static List<Color> Pick(byte[] px)
    {
        const int bins = 12;
        var weight = new double[bins];
        var r = new double[bins];
        var g = new double[bins];
        var b = new double[bins];

        for (int i = 0; i + 3 < px.Length; i += 4)
        {
            double B = px[i] / 255.0, G = px[i + 1] / 255.0, R = px[i + 2] / 255.0;
            double max = Math.Max(R, Math.Max(G, B)), min = Math.Min(R, Math.Min(G, B));
            double sat = max == 0 ? 0 : (max - min) / max;
            if (sat < 0.25 || max < 0.25) continue;
            int bin = (int)(Hue(R, G, B, max, min) / 360.0 * bins) % bins;
            double w = sat * max;
            weight[bin] += w;
            r[bin] += R * w;
            g[bin] += G * w;
            b[bin] += B * w;
        }

        var result = new List<Color>();
        foreach (int bin in Enumerable.Range(0, bins).OrderByDescending(i => weight[i]))
        {
            if (weight[bin] < 0.5 || result.Count == 3) break;
            // Skip hues right next to one we already have.
            if (result.Count > 0 && result.Any(c => HueGap(c, bin, bins) < 2)) continue;
            var c = Color.FromArgb(255, (byte)(r[bin] / weight[bin] * 255), (byte)(g[bin] / weight[bin] * 255), (byte)(b[bin] / weight[bin] * 255));
            result.Add(Bright(c));
        }

        // One colour is enough to work with: add lighter tints of it.
        if (result.Count == 1)
        {
            result.Add(Tint(result[0], 0.45));
            result.Add(Tint(result[0], 0.75));
        }
        else if (result.Count == 2)
        {
            result.Add(Tint(result[0], 0.6));
        }
        return result;
    }

    private static double Hue(double r, double g, double b, double max, double min)
    {
        double d = max - min;
        if (d == 0) return 0;
        double h = max == r ? (g - b) / d % 6 : max == g ? (b - r) / d + 2 : (r - g) / d + 4;
        return (h * 60 + 360) % 360;
    }

    private static int HueGap(Color c, int bin, int bins)
    {
        double max = Math.Max(c.R, Math.Max(c.G, c.B)) / 255.0, min = Math.Min(c.R, Math.Min(c.G, c.B)) / 255.0;
        int other = (int)(Hue(c.R / 255.0, c.G / 255.0, c.B / 255.0, max, min) / 360.0 * bins) % bins;
        int gap = Math.Abs(other - bin);
        return Math.Min(gap, bins - gap);
    }

    private static Color Bright(Color c)
    {
        double max = Math.Max(c.R, Math.Max(c.G, c.B));
        double k = max < 215 ? 215 / Math.Max(1, max) : 1;
        return Color.FromArgb(255, (byte)Math.Min(255, c.R * k), (byte)Math.Min(255, c.G * k), (byte)Math.Min(255, c.B * k));
    }

    private static Color Tint(Color c, double toWhite) => Color.FromArgb(255,
        (byte)(c.R + (255 - c.R) * toWhite), (byte)(c.G + (255 - c.G) * toWhite), (byte)(c.B + (255 - c.B) * toWhite));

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
