using System.Numerics;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Media;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;

namespace NotchWave.Desktop;

/// <summary>
/// Water flowing over the album: the album is sharp underneath, and where the water
/// passes it smears into a soft blur, in big slow patches that drift across, like
/// looking at the cover through running water. This layer is the blurred album, shown
/// only where the water is (a soft moving mask). The water is a pool-light (caustic) pattern used as a
/// mask over the cover, and it slides slowly across the screen.
///
/// Built on the composition layer (a mask brush), so the flow runs smoothly on the
/// GPU by itself, without redrawing every frame.
/// </summary>
internal sealed class WaterLayer : Grid
{
    private SpriteVisual? sprite;
    private CompositionSurfaceBrush? coverBrush, waterBrush;
    private LoadedImageSurface? coverSurface, waterSurface;
    private byte[]? pendingArt;
    private bool hasPendingArt;

    private static Task<byte[]>? waterPng;

    public WaterLayer()
    {
        IsHitTestVisible = false;
        Loaded += (_, _) =>
        {
            Native.Motion.Changed += Flow;
            _ = SetupAsync();
        };
        Unloaded += (_, _) => Native.Motion.Changed -= Flow;
        SizeChanged += (_, e) =>
        {
            if (sprite != null) sprite.Size = new Vector2((float)e.NewSize.Width, (float)e.NewSize.Height);
            Flow();
        };
    }

    private int artVersion;

    /// <summary>The album picture the water reveals.</summary>
    public async void SetArt(byte[]? art)
    {
        try { await SetArtAsync(art); }
        catch (Exception ex) { CrashLog.Write("water: new album art", ex); }
    }

    private async Task SetArtAsync(byte[]? art)
    {
        if (coverBrush == null)
        {
            pendingArt = art;
            hasPendingArt = true;
            return;
        }
        int version = ++artVersion;
        // Loaded tiny and stretched up: a smooth smear of the album.
        var surface = art == null ? null : LoadedImageSurface.StartLoadFromStream(await ToStreamAsync(art), new Windows.Foundation.Size(28, 28));
        if (version != artVersion)
        {
            surface?.Dispose();
            return; // a newer song arrived meanwhile
        }
        var old = coverSurface;
        coverSurface = surface;
        coverBrush.Surface = surface;
        old?.Dispose();
    }

    private async Task SetupAsync()
    {
        if (sprite != null) return;
        var compositor = ElementCompositionPreview.GetElementVisual(this).Compositor;
        sprite = compositor.CreateSpriteVisual();
        sprite.Size = new Vector2((float)ActualWidth, (float)ActualHeight);

        coverBrush = compositor.CreateSurfaceBrush();
        coverBrush.Stretch = CompositionStretch.UniformToFill;
        waterBrush = compositor.CreateSurfaceBrush();
        waterBrush.Stretch = CompositionStretch.None;
        waterBrush.HorizontalAlignmentRatio = 0;
        waterBrush.VerticalAlignmentRatio = 0;

        var mask = compositor.CreateMaskBrush();
        mask.Source = coverBrush;
        mask.Mask = waterBrush;
        sprite.Brush = mask;
        ElementCompositionPreview.SetElementChildVisual(this, sprite);

        if (hasPendingArt) SetArt(pendingArt);

        var png = await (waterPng ??= MakeWaterPngAsync());
        waterSurface = LoadedImageSurface.StartLoadFromStream(await ToStreamAsync(png));
        waterBrush.Surface = waterSurface;
        Flow();
    }

    /// <summary>
    /// The flow: the water drifts slowly across the screen and back, forever. The water
    /// picture is scaled so it always covers the screen wherever it is in its drift.
    /// </summary>
    private void Flow()
    {
        if (waterBrush == null || ActualWidth <= 0) return;
        float w = (float)ActualWidth, h = (float)ActualHeight;
        var travel = new Vector2(w * 0.45f, h * 0.45f);
        // One repeat of the pattern spans more than the screen: big patches.
        float scale = Math.Max(w + travel.X, h + travel.Y) / 512f * 1.05f;
        waterBrush.Scale = new Vector2(scale);
        if (Native.Motion.Calm)
        {
            waterBrush.StopAnimation("Offset"); // Effects: Light — the water holds still
            return;
        }
        var flow = waterBrush.Compositor.CreateVector2KeyFrameAnimation();
        flow.InsertKeyFrame(0, Vector2.Zero);
        flow.InsertKeyFrame(1, -travel, waterBrush.Compositor.CreateLinearEasingFunction());
        flow.Duration = TimeSpan.FromSeconds(40);
        flow.IterationBehavior = AnimationIterationBehavior.Forever;
        flow.Direction = Microsoft.UI.Composition.AnimationDirection.Alternate;
        waterBrush.StartAnimation("Offset", flow);
    }

    private static async Task<IRandomAccessStream> ToStreamAsync(byte[] data)
    {
        var stream = new InMemoryRandomAccessStream();
        using (var writer = new DataWriter(stream))
        {
            writer.WriteBytes(data);
            await writer.StoreAsync();
            writer.DetachStream();
        }
        stream.Seek(0);
        return stream;
    }

    /// <summary>
    /// The water: a tileable pool-light pattern (after Dave Hoskins' "tileable water
    /// caustic"), softened into wide rippling patches. Only its alpha matters: it's
    /// where the cover shows through.
    /// </summary>
    private static async Task<byte[]> MakeWaterPngAsync()
    {
        const int n = 512;
        byte[] px = await Task.Run(() =>
        {
            var data = new byte[n * n * 4];
            const double tau = Math.PI * 2;
            for (int y = 0; y < n; y++)
            {
                for (int x = 0; x < n; x++)
                {
                    double u = x / (double)n * tau, v = y / (double)n * tau;
                    // A few overlapping slow waves (whole numbers of cycles, so it tiles):
                    // big rounded patches of water with soft edges.
                    double f = Math.Sin(u + 0.7) * Math.Cos(v * 1 - 0.3)
                             + 0.6 * Math.Sin(u * 2 + v + 2.1)
                             + 0.45 * Math.Cos(u * 1 - v * 2 + 0.9)
                             + 0.3 * Math.Sin(u * 3 + v * 2 + 4.0);
                    double t = Math.Clamp((f - 0.05) / 1.1, 0, 1);
                    double alpha = t * t * (3 - 2 * t); // smooth edge
                    byte a8 = (byte)(alpha * 245);
                    int o = (y * n + x) * 4;
                    data[o] = data[o + 1] = data[o + 2] = a8; // premultiplied white
                    data[o + 3] = a8;
                }
            }
            return data;
        });

        using var output = new InMemoryRandomAccessStream();
        var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, output);
        encoder.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied, n, n, 96, 96, px);
        await encoder.FlushAsync();
        var bytes = new byte[output.Size];
        output.Seek(0);
        using (var reader = new DataReader(output.GetInputStreamAt(0)))
        {
            await reader.LoadAsync((uint)output.Size);
            reader.ReadBytes(bytes);
        }
        return bytes;
    }
}
