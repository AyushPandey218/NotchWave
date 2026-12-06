using System.Drawing;
using System.Drawing.Imaging;

namespace NotchWave.Audio;

/// <summary>An app's own icon, taken from its .exe, as PNG bytes (cached).</summary>
internal static class AppIcons
{
    private static readonly Dictionary<string, byte[]?> cache = new(StringComparer.OrdinalIgnoreCase);

    public static byte[]? Png(string exe)
    {
        lock (cache)
        {
            if (cache.TryGetValue(exe, out var hit)) return hit;
        }
        byte[]? png = null;
        try
        {
            using var icon = Icon.ExtractAssociatedIcon(exe);
            if (icon != null)
            {
                using var bmp = icon.ToBitmap();
                using var ms = new MemoryStream();
                bmp.Save(ms, ImageFormat.Png);
                png = ms.ToArray();
            }
        }
        catch
        {
            // No icon: a speaker shows instead.
        }
        lock (cache) cache[exe] = png;
        return png;
    }
}
