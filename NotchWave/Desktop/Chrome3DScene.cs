using System.Numerics;
using System.Runtime.InteropServices;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Vortice.Direct3D11;
using Vortice.DXGI;
using Windows.Foundation;

namespace NotchWave.Desktop;

/// <summary>
/// Chrome, in real 3D: every word a puffy solid of polished metal (see <see cref="Chrome3D"/>),
/// drawn by the graphics card. The words sit on a drum: the one being sung faces you in the
/// middle, the one before is tipped back above it, the next one waits tipped below, faint
/// and blurred. As each word is sung the drum rolls forward. The words sway a little all the
/// time and the studio light circles slowly, so the reflections keep sliding over the metal.
///
/// Each frame is drawn with 4× anti-aliasing into a texture of our own and copied into a
/// XAML SurfaceImageSource shown by an Image, so it blends with the lyrics background like
/// any other picture. (A SwapChainPanel was tried first: on the desktop layer its see-through
/// parts showed the Windows wallpaper instead of NotchWave's background.)
/// Every frame comes from the playback position alone.
/// </summary>
internal sealed class Chrome3DScene : LyricScene
{
    private sealed class Word
    {
        public required string Text;
        public ChromeMesh? Mesh;
        public bool Built;
        public double Start;
    }

    private const double Roll = 0.42;          // seconds for the drum to roll on to the next word
    private const double SlotAngle = 0.62;     // radians between words on the drum
    private static readonly Guid SurfaceImageSourceNative = new("e4cecd6c-f14b-4f46-83c3-8bbda27c6504"); // WinUI 3 (microsoft.ui.xaml.media.dxinterop.h), not the UWP one

    [StructLayout(LayoutKind.Sequential)] private struct Rect32 { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] private struct Point32 { public int X, Y; }

    private readonly List<Word> words = new();
    private readonly Image panel;
    private readonly Size area;
    private readonly Vector4 tint;
    private readonly float sizePx, drum;
    private SurfaceImageSource? surface;
    private nint native;                      // the surface's ISurfaceImageSourceNative
    private int pixelW, pixelH;
    private ID3D11Texture2D? colour, depthTexture, finished; // drawn (anti-aliased), its depth, resolved
    private ID3D11RenderTargetView? target;
    private ID3D11DepthStencilView? depth;
    private TimeSpan lastPosition;

    public Chrome3DScene(LineInfo line, Size area, LyricsLook look) : base(line, area, look)
    {
        this.area = area;
        var c = look.Colors[0];
        tint = new Vector4(c.R / 255f, c.G / 255f, c.B / 255f, 1);
        sizePx = (float)(area.Height * 0.22);
        drum = (float)(area.Height * 0.2 / Math.Sin(SlotAngle)); // so neighbours sit about a fifth of the screen away

        string[] tokens = Typo.Words(line.Text);
        var timing = Typo.Timing(line, tokens);
        for (int i = 0; i < tokens.Length; i++)
            words.Add(new Word { Text = tokens[i].ToLowerInvariant(), Start = line.RevealAll ? -1 : timing.Start[i] });

        panel = new Image { Width = area.Width, Height = area.Height, Stretch = Stretch.Fill, IsHitTestVisible = false };
        panel.Loaded += (_, _) => Setup();
        panel.Unloaded += (_, _) => Release();
        Children.Add(panel);
        lastPosition = line.Start;
    }

    private void Setup()
    {
        if (surface != null || !Chrome3D.Ready) return;
        try
        {
            double scale = panel.XamlRoot?.RasterizationScale ?? 1;
            pixelW = Math.Max(1, (int)Math.Ceiling(area.Width * scale));
            pixelH = Math.Max(1, (int)Math.Ceiling(area.Height * scale));
            var device = Chrome3D.Device!;

            // Our own targets: 4× anti-aliased colour and depth, and a plain copy to hand over.
            uint samples = device.CheckMultisampleQualityLevels(Format.B8G8R8A8_UNorm, 4) > 0 ? 4u : 1u;
            Texture2DDescription Texture(Format format, uint count, BindFlags bind) => new()
            {
                Width = (uint)pixelW,
                Height = (uint)pixelH,
                MipLevels = 1,
                ArraySize = 1,
                Format = format,
                SampleDescription = new SampleDescription(count, 0),
                Usage = ResourceUsage.Default,
                BindFlags = bind,
            };
            colour = device.CreateTexture2D(Texture(Format.B8G8R8A8_UNorm, samples, BindFlags.RenderTarget));
            depthTexture = device.CreateTexture2D(Texture(Format.D24_UNorm_S8_UInt, samples, BindFlags.DepthStencil));
            finished = samples > 1 ? device.CreateTexture2D(Texture(Format.B8G8R8A8_UNorm, 1, BindFlags.None)) : null;
            target = device.CreateRenderTargetView(colour);
            depth = device.CreateDepthStencilView(depthTexture);

            // The picture XAML shows, and its native side for drawing into.
            surface = new SurfaceImageSource(pixelW, pixelH, false);
            nint unknown = WinRT.MarshalInspectable<SurfaceImageSource>.FromManaged(surface);
            try
            {
                Guid iid = SurfaceImageSourceNative;
                Marshal.ThrowExceptionForHR(Marshal.QueryInterface(unknown, ref iid, out native));
            }
            finally
            {
                Marshal.Release(unknown);
            }
            using (var dxgi = device.QueryInterface<IDXGIDevice>())
                Native(3, dxgi.NativePointer); // SetDevice
            panel.Source = surface;
            Render(lastPosition);
        }
        catch (Exception ex)
        {
            Chrome3D.Fail(ex);
            Release();
        }
    }

    /// <summary>Calls ISurfaceImageSourceNative::SetDevice (slot 3) on the surface.</summary>
    private unsafe void Native(int slot, nint argument)
    {
        var call = (delegate* unmanaged[Stdcall]<nint, nint, int>)(*(void***)native)[slot];
        Marshal.ThrowExceptionForHR(call(native, argument));
    }

    /// <summary>Copies the finished frame into the surface (BeginDraw, copy, EndDraw).</summary>
    private unsafe void Hand(ID3D11Texture2D frame)
    {
        var begin = (delegate* unmanaged[Stdcall]<nint, Rect32, nint*, Point32*, int>)(*(void***)native)[4];
        var end = (delegate* unmanaged[Stdcall]<nint, int>)(*(void***)native)[5];
        nint dxgiSurface = 0;
        Point32 offset;
        Marshal.ThrowExceptionForHR(begin(native, new Rect32 { Right = pixelW, Bottom = pixelH }, &dxgiSurface, &offset));
        try
        {
            Guid iid = typeof(ID3D11Texture2D).GUID;
            Marshal.ThrowExceptionForHR(Marshal.QueryInterface(dxgiSurface, ref iid, out nint texture));
            using var destination = new ID3D11Texture2D(texture);
            Chrome3D.Context!.CopySubresourceRegion(destination, 0, (uint)offset.X, (uint)offset.Y, 0, frame, 0, null);
        }
        finally
        {
            Marshal.Release(dxgiSurface);
            Marshal.ThrowExceptionForHR(end(native));
        }
    }

    private void Release()
    {
        panel.Source = null;
        if (native != 0) Marshal.Release(native);
        native = 0;
        surface = null;
        foreach (var w in words)
        {
            w.Mesh?.Dispose();
            w.Mesh = null;
            w.Built = false;
        }
        depth?.Dispose();
        target?.Dispose();
        depthTexture?.Dispose();
        colour?.Dispose();
        finished?.Dispose();
        depth = null;
        target = null;
        depthTexture = colour = finished = null;
    }

    public override void Update(TimeSpan position)
    {
        lastPosition = position;
        if (surface == null || Chrome3D.Failed) return;
        try
        {
            Render(position);
        }
        catch (Exception ex)
        {
            Chrome3D.Fail(ex);
            Release();
        }
    }

    private void Render(TimeSpan position)
    {
        if (surface == null || target == null || depth == null || colour == null || words.Count == 0) return;
        double into = Into(position);
        double t = position.TotalSeconds;

        // How far the drum has rolled: 2.4 = rolling from the third word to the fourth.
        int current = 0;
        for (int i = 0; i < words.Count; i++) if (words[i].Start < 0 || into >= words[i].Start) current = i;
        bool begun = words[0].Start < 0 || into >= words[0].Start;
        double since = words[current].Start < 0 ? Roll : into - words[current].Start;
        double rolled = begun ? current - 1 + Typo.EaseOutCubic(Math.Clamp(since / Roll, 0, 1)) : -1;

        // The viewer, looking at the middle of the screen; units are the panel's pixels.
        float w = (float)area.Width, h = (float)area.Height;
        float fov = MathF.PI / 6; // 30°
        float distance = h / 2 / MathF.Tan(fov / 2);
        var eye = new Vector3(0, 0, distance);
        var viewProj = Matrix4x4.CreateLookAt(eye, Vector3.Zero, Vector3.UnitY)
                     * Matrix4x4.CreatePerspectiveFieldOfView(fov, w / h, distance * 0.05f, distance * 4);
        var light = Vector3.Normalize(new Vector3(MathF.Cos((float)t * 0.35f) * 0.8f, 0.7f, 0.6f + MathF.Sin((float)t * 0.35f) * 0.4f));

        Chrome3D.Begin(target, depth, pixelW, pixelH);

        // Back to front: the far words first, so see-through ones blend over them properly.
        var order = Enumerable.Range(0, words.Count).OrderByDescending(i => Math.Abs(i - rolled));
        foreach (int i in order)
        {
            double rel = i - rolled; // 0 facing you, -1 above, +1 below
            if (rel <= -2 || rel >= 2) continue;
            var word = words[i];
            if (!word.Built)
            {
                word.Built = true; // built when first needed, so a line never stalls all at once
                word.Mesh = Chrome3D.BuildMesh(word.Text);
            }
            if (word.Mesh == null) continue;

            // On the drum: tipped back above, tipped forward below, smaller away from the middle.
            float angle = (float)(-rel * SlotAngle);
            float size = sizePx * (float)(rel < 0 ? 1 - 0.5 * Math.Min(1, -rel) : 1 - 0.45 * Math.Min(1, rel));
            size = Math.Min(size, w * 0.88f / word.Mesh.Width); // a long word is set smaller to fit
            float fade = (float)(rel < -1 ? 2 + rel : rel > 1 ? 2 - rel : 1) * (rel < 0 ? 0.85f : 1);
            float sway = MathF.Sin((float)t * 0.8f + i) * 0.1f;      // keeps the reflections moving
            float nod = MathF.Sin((float)t * 0.55f + i * 1.7f) * 0.04f;
            var place = new Vector3(0, drum * MathF.Sin(angle), drum * (MathF.Cos(angle) - 1));
            var world = Matrix4x4.CreateScale(size)
                      * Matrix4x4.CreateRotationX(-angle + nod)
                      * Matrix4x4.CreateRotationY(sway)
                      * Matrix4x4.CreateTranslation(place);

            var values = new ChromeConstants
            {
                World = world,
                ViewProj = viewProj,
                Camera = new Vector4(eye, 1),
                Tint = tint,
                Light = new Vector4(light, 0),
            };

            double blur = Math.Clamp(rel, 0, 1);
            if (blur < 0.05)
            {
                values.Params = new Vector4(fade, 0, 0, 0);
                Chrome3D.Draw(word.Mesh, values, solid: fade > 0.99f);
            }
            else
            {
                // Blurred: the word drawn several times, slightly apart, each faint.
                const int copies = 6;
                float spread = (float)(blur * size * 0.05);
                for (int k = 0; k < copies; k++)
                {
                    float a = k * MathF.PI * 2 / copies;
                    values.World = world * Matrix4x4.CreateTranslation(MathF.Cos(a) * spread, MathF.Sin(a) * spread, 0);
                    values.Params = new Vector4(fade * (float)(1 - 0.7 * blur) / copies * 1.6f, 0, 0, 0);
                    Chrome3D.Draw(word.Mesh, values, solid: false);
                }
            }
        }
        // Smooth the edges (resolve the anti-aliasing) and hand the frame to XAML.
        if (finished != null)
        {
            Chrome3D.Context!.ResolveSubresource(finished, 0, colour, 0, Format.B8G8R8A8_UNorm);
            Hand(finished);
        }
        else
        {
            Hand(colour);
        }
    }
}
