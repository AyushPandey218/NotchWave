using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;
using Windows.UI;

namespace NotchWave.Media;

/// <summary>Turns album-art bytes into an image, and picks an accent colour from it.</summary>
internal static class ArtLoader
{
    public static async Task<(ImageSource? Image, Color? Accent)> LoadAsync(byte[] bytes)
    {
        try
        {
            using var stream = new InMemoryRandomAccessStream();
            using (var writer = new DataWriter(stream))
            {
                writer.WriteBytes(bytes);
                await writer.StoreAsync();
                writer.DetachStream();
            }

            stream.Seek(0);
            var image = new BitmapImage();
            await image.SetSourceAsync(stream);

            stream.Seek(0);
            Color? accent = await AccentOf(stream);
            return (image, accent);
        }
        catch
        {
            return (null, null);
        }
    }

    /// <summary>
    /// Shrinks the art to 12×12 and picks the most colourful bright pixel,
    /// so the accent matches the cover instead of being a muddy average.
    /// </summary>
    private static async Task<Color?> AccentOf(IRandomAccessStream stream)
    {
        var decoder = await BitmapDecoder.CreateAsync(stream);
        var transform = new BitmapTransform { ScaledWidth = 12, ScaledHeight = 12, InterpolationMode = BitmapInterpolationMode.Fant };
        var pixels = await decoder.GetPixelDataAsync(
            BitmapPixelFormat.Bgra8, BitmapAlphaMode.Ignore, transform,
            ExifOrientationMode.IgnoreExifOrientation, ColorManagementMode.DoNotColorManage);
        byte[] px = pixels.DetachPixelData();

        double bestScore = -1;
        Color best = default;
        for (int i = 0; i + 3 < px.Length; i += 4)
        {
            double b = px[i] / 255.0, g = px[i + 1] / 255.0, r = px[i + 2] / 255.0;
            double max = Math.Max(r, Math.Max(g, b)), min = Math.Min(r, Math.Min(g, b));
            double sat = max == 0 ? 0 : (max - min) / max;
            double score = sat * 0.7 + max * 0.3;
            if (max < 0.25) score -= 1; // near-black is never a good accent
            if (score > bestScore)
            {
                bestScore = score;
                best = Color.FromArgb(255, px[i + 2], px[i + 1], px[i]);
            }
        }
        if (bestScore < 0.2) return null; // grey or dark cover: keep the default blue
        return Brighten(best);
    }

    // Lifts dark colours so text and bars stay readable on black.
    private static Color Brighten(Color c)
    {
        double max = Math.Max(c.R, Math.Max(c.G, c.B));
        if (max >= 170) return c;
        double k = 170 / Math.Max(1, max);
        return Color.FromArgb(255, (byte)Math.Min(255, c.R * k), (byte)Math.Min(255, c.G * k), (byte)Math.Min(255, c.B * k));
    }
}
