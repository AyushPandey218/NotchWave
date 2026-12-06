using System.Runtime.InteropServices;
using System.Text;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;

namespace NotchWave.Media;

/// <summary>
/// Pictures for the lock screen, sharp or softened. Softening works by shrinking
/// the picture and blurring the small copy; stretched back to full screen it
/// turns into a smooth wash. More blur = a smaller copy.
/// </summary>
internal static class ImageBlur
{
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool SystemParametersInfoW(uint action, uint param, StringBuilder value, uint winIni);
    private const uint SPI_GETDESKWALLPAPER = 0x0073;

    /// <summary>The current desktop wallpaper's file, if there is one.</summary>
    public static string? WallpaperPath()
    {
        var sb = new StringBuilder(520);
        return SystemParametersInfoW(SPI_GETDESKWALLPAPER, (uint)sb.Capacity, sb, 0) && File.Exists(sb.ToString()) ? sb.ToString() : null;
    }

    public static async Task<ImageSource?> FromFileAsync(string? path, double blur, bool gray = false)
    {
        if (string.IsNullOrEmpty(path) || !File.Exists(path)) return null;
        try
        {
            return await FromBytesAsync(await File.ReadAllBytesAsync(path), blur, gray);
        }
        catch
        {
            return null;
        }
    }

    /// <summary>The picture in black and white, as PNG bytes (up to 800 px wide).</summary>
    public static Task<byte[]?> GrayBytesAsync(byte[]? data) => BytesAsync(data, 0, gray: true);

    /// <summary>
    /// The picture blurred (same scale as <see cref="FromBytesAsync"/>) and/or in black and
    /// white, as PNG bytes, for things that take raw image data (the Cover water).
    /// </summary>
    public static async Task<byte[]?> BytesAsync(byte[]? data, double blur, bool gray = false)
    {
        if (data == null || data.Length == 0) return null;
        if (blur < 0.02 && !gray) return data;
        try
        {
            using var stream = new InMemoryRandomAccessStream();
            using (var writer = new DataWriter(stream))
            {
                writer.WriteBytes(data);
                await writer.StoreAsync();
                writer.DetachStream();
            }
            stream.Seek(0);
            var decoder = await BitmapDecoder.CreateAsync(stream);
            uint width = blur < 0.02 ? Math.Min(decoder.PixelWidth, 800u) : (uint)Math.Round(300 - 282 * Math.Sqrt(blur));
            uint height = (uint)Math.Max(1, Math.Round(width * (double)decoder.PixelHeight / Math.Max(1, decoder.PixelWidth)));
            var t = new BitmapTransform { ScaledWidth = width, ScaledHeight = height, InterpolationMode = BitmapInterpolationMode.Fant };
            var pixels = (await decoder.GetPixelDataAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied, t,
                ExifOrientationMode.RespectExifOrientation, ColorManagementMode.DoNotColorManage)).DetachPixelData();
            if (blur >= 0.02)
            {
                int passes = blur > 0.5 ? 3 : 2;
                for (int i = 0; i < passes; i++) pixels = BoxBlur(pixels, (int)width, (int)height, 1);
            }
            if (gray)
            {
                for (int i = 0; i + 3 < pixels.Length; i += 4)
                {
                    byte l = (byte)Math.Round(pixels[i] * 0.114 + pixels[i + 1] * 0.587 + pixels[i + 2] * 0.299);
                    pixels[i] = pixels[i + 1] = pixels[i + 2] = l;
                }
            }
            using var output = new InMemoryRandomAccessStream();
            var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, output);
            encoder.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied, width, height, 96, 96, pixels);
            await encoder.FlushAsync();
            var bytes = new byte[output.Size];
            output.Seek(0);
            using var reader = new DataReader(output);
            await reader.LoadAsync((uint)output.Size);
            reader.ReadBytes(bytes);
            return bytes;
        }
        catch
        {
            return null;
        }
    }

    /// <param name="gray">Black and white: the picture's colours taken out.</param>
    public static async Task<ImageSource?> FromBytesAsync(byte[]? data, double blur, bool gray = false)
    {
        if (data == null || data.Length == 0) return null;
        try
        {
            using var stream = new InMemoryRandomAccessStream();
            using (var writer = new DataWriter(stream))
            {
                writer.WriteBytes(data);
                await writer.StoreAsync();
                writer.DetachStream();
            }
            stream.Seek(0);

            if (blur < 0.02 && !gray)
            {
                var sharp = new BitmapImage();
                await sharp.SetSourceAsync(stream);
                return sharp;
            }

            var decoder = await BitmapDecoder.CreateAsync(stream);
            // 0.02 → ~300 px wide (barely soft); 1 → 18 px (a pure colour wash).
            uint width = blur < 0.02
                ? Math.Min(decoder.PixelWidth, 1600u)                       // sharp (black and white only)
                : (uint)Math.Round(300 - 282 * Math.Sqrt(blur));
            uint height = (uint)Math.Max(1, Math.Round(width * (double)decoder.PixelHeight / Math.Max(1, decoder.PixelWidth)));
            var t = new BitmapTransform { ScaledWidth = width, ScaledHeight = height, InterpolationMode = BitmapInterpolationMode.Fant };
            var pixels = (await decoder.GetPixelDataAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied, t,
                ExifOrientationMode.RespectExifOrientation, ColorManagementMode.DoNotColorManage)).DetachPixelData();

            if (blur >= 0.02)
            {
                int passes = blur > 0.5 ? 3 : 2;
                for (int i = 0; i < passes; i++) pixels = BoxBlur(pixels, (int)width, (int)height, 1);
            }
            if (gray)
            {
                for (int i = 0; i + 3 < pixels.Length; i += 4)
                {
                    byte l = (byte)Math.Round(pixels[i] * 0.114 + pixels[i + 1] * 0.587 + pixels[i + 2] * 0.299);
                    pixels[i] = pixels[i + 1] = pixels[i + 2] = l;
                }
            }

            using var output = new InMemoryRandomAccessStream();
            var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, output);
            encoder.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied, width, height, 96, 96, pixels);
            await encoder.FlushAsync();
            output.Seek(0);
            var image = new BitmapImage();
            await image.SetSourceAsync(output);
            return image;
        }
        catch
        {
            return null;
        }
    }

    private static byte[] BoxBlur(byte[] src, int w, int h, int radius)
    {
        var dst = new byte[src.Length];
        for (int y = 0; y < h; y++)
        {
            for (int x = 0; x < w; x++)
            {
                int b = 0, g = 0, r = 0, n = 0;
                for (int dy = -radius; dy <= radius; dy++)
                {
                    int yy = Math.Clamp(y + dy, 0, h - 1);
                    for (int dx = -radius; dx <= radius; dx++)
                    {
                        int i = (yy * w + Math.Clamp(x + dx, 0, w - 1)) * 4;
                        b += src[i];
                        g += src[i + 1];
                        r += src[i + 2];
                        n++;
                    }
                }
                int o = (y * w + x) * 4;
                dst[o] = (byte)(b / n);
                dst[o + 1] = (byte)(g / n);
                dst[o + 2] = (byte)(r / n);
                dst[o + 3] = 255;
            }
        }
        return dst;
    }
}
