using System.Diagnostics;
using System.Numerics;
using System.Runtime.InteropServices;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Vortice.D3DCompiler;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;
using SD = System.Drawing;
using SDI = System.Drawing.Imaging;

namespace NotchWave.Desktop;

/// <summary>
/// The Cover background's silk: the album drawn full screen and bent by slow, flowing folds,
/// like the cover printed on satin moving in a breeze. The middle stays clear enough to see
/// the album; towards the sides it stretches into long curving folds, catches soft satin
/// light, blurs, and goes milky white, like frosted glass. The Cover blur setting softens it.
///
/// Drawn by the graphics card with a pixel shader (the same Direct3D device as the 3D Chrome
/// style), into a XAML picture so it sits behind the words like any other background, at
/// half the screen's resolution (it's soft anyway) and 30 frames a second. If the graphics
/// card can't, <see cref="Working"/> is false and the old water effect is used instead.
/// </summary>
internal sealed class SilkLayer : Grid
{
    [StructLayout(LayoutKind.Sequential)]
    private struct Constants
    {
        public Vector4 Screen; // width, height, aspect, time (s)
        public Vector4 Art;    // album aspect, strength, has album (1/0), 0
        public Vector4 Milk;   // the frost's colour
        public Vector4 Deep;   // shown while there's no album
    }

    [StructLayout(LayoutKind.Sequential)] private struct Rect32 { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] private struct Point32 { public int X, Y; }

    // WinUI 3's ISurfaceImageSourceNative (microsoft.ui.xaml.media.dxinterop.h).
    private static readonly Guid SurfaceImageSourceNative = new("e4cecd6c-f14b-4f46-83c3-8bbda27c6504");
    private const double FrameTime = 1 / 30.0;
    private const double Resolution = 0.5;

    private static ID3D11VertexShader? vertexShader;
    private static ID3D11PixelShader? pixelShader;
    private static ID3D11SamplerState? sampler;
    private static ID3D11Buffer? constantBuffer;
    private static bool shadersFailed;

    private readonly Image image = new() { Stretch = Stretch.Fill, IsHitTestVisible = false };
    private readonly Native.RenderLoop loop = new();
    private readonly Stopwatch clock = Stopwatch.StartNew();
    private SurfaceImageSource? surface;
    private nint native;
    private int pixelW, pixelH;
    private ID3D11Texture2D? target;
    private ID3D11RenderTargetView? targetView;
    private ID3D11Texture2D? album;
    private ID3D11ShaderResourceView? albumView;
    private float albumAspect = 1;
    private Vector4 milk = new(0.93f, 0.93f, 0.95f, 1), deep = new(0.08f, 0.07f, 0.1f, 1);
    private double lastFrame = -1;
    private bool failed, dirty = true;
    private int artVersion;

    /// <summary>Something went wrong while drawing: the canvas goes back to the water effect.</summary>
    public event Action? Broke;

    /// <summary>How strongly the silk folds and blurs (the Cover blur setting): 0 gentle … 1 strong.</summary>
    public double Strength { get; set; } = 0.5;

    public bool Working => !failed && !shadersFailed && Chrome3D.Ready && !Chrome3D.Failed;

    public SilkLayer()
    {
        IsHitTestVisible = false;
        Children.Add(image);
        loop.Tick += Frame;
        Loaded += (_, _) => Start();
        Unloaded += (_, _) => Stop();
        SizeChanged += (_, _) => { Stop(); Start(); };
        RegisterPropertyChangedCallback(VisibilityProperty, (_, _) => { if (Visibility == Visibility.Visible) Start(); else Stop(); });
    }

    /// <summary>The album to drape (already softened by the Cover blur setting), or null.</summary>
    public async void SetArt(byte[]? bytes)
    {
        int version = ++artVersion;
        try
        {
            var decoded = bytes == null ? null : await Task.Run(() => Decode(bytes));
            if (version != artVersion) return; // a newer song arrived meanwhile
            albumView?.Dispose();
            album?.Dispose();
            albumView = null;
            album = null;
            if (decoded != null && Working) Upload(decoded.Value);
            dirty = true;
        }
        catch (Exception ex)
        {
            CrashLog.Write("silk: new album art", ex);
        }
    }

    // ---------- the album, on the graphics card ----------

    private readonly record struct Picture(int Width, int Height, byte[] Pixels, Vector3 Average);

    /// <summary>The album as plain BGRA pixels (at most 1024 px across) and its average colour.</summary>
    private static Picture? Decode(byte[] bytes)
    {
        using var stream = new MemoryStream(bytes);
        using var original = new SD.Bitmap(stream);
        double shrink = Math.Min(1, 1024.0 / Math.Max(original.Width, original.Height));
        int w = Math.Max(1, (int)(original.Width * shrink)), h = Math.Max(1, (int)(original.Height * shrink));
        using var bitmap = new SD.Bitmap(original, new SD.Size(w, h));
        var data = bitmap.LockBits(new SD.Rectangle(0, 0, w, h), SDI.ImageLockMode.ReadOnly, SDI.PixelFormat.Format32bppArgb);
        var pixels = new byte[w * h * 4];
        for (int y = 0; y < h; y++) Marshal.Copy(data.Scan0 + y * data.Stride, pixels, y * w * 4, w * 4);
        bitmap.UnlockBits(data);
        double r = 0, g = 0, b = 0;
        for (int i = 0; i < pixels.Length; i += 16) { b += pixels[i]; g += pixels[i + 1]; r += pixels[i + 2]; }
        double n = pixels.Length / 16.0 * 255;
        return new Picture(w, h, pixels, new Vector3((float)(r / n), (float)(g / n), (float)(b / n)));
    }

    private unsafe void Upload(Picture picture)
    {
        var device = Chrome3D.Device!;
        album = device.CreateTexture2D(new Texture2DDescription
        {
            Width = (uint)picture.Width,
            Height = (uint)picture.Height,
            MipLevels = 0, // a full chain of smaller copies: the shader reads them for blur
            ArraySize = 1,
            Format = Format.B8G8R8A8_UNorm,
            SampleDescription = new SampleDescription(1, 0),
            Usage = ResourceUsage.Default,
            BindFlags = BindFlags.ShaderResource | BindFlags.RenderTarget,
            MiscFlags = ResourceOptionFlags.GenerateMips,
        });
        fixed (byte* p = picture.Pixels)
            Chrome3D.Context!.UpdateSubresource(album, 0, null, (nint)p, (uint)(picture.Width * 4), 0);
        albumView = device.CreateShaderResourceView(album);
        Chrome3D.Context!.GenerateMips(albumView);
        albumAspect = picture.Width / (float)picture.Height;

        // The frost takes a little of the album's colour; the empty background a deep shade of it.
        var a = picture.Average;
        milk = new Vector4(Vector3.Lerp(new Vector3(0.94f, 0.94f, 0.96f), a, 0.22f), 1);
        deep = new Vector4(a * 0.35f, 1);
    }

    // ---------- drawing ----------

    private void Start()
    {
        if (surface != null || Visibility != Visibility.Visible || ActualWidth <= 0 || !Working) return;
        try
        {
            EnsureShaders();
            double scale = (XamlRoot?.RasterizationScale ?? 1) * Resolution;
            pixelW = Math.Max(1, (int)Math.Ceiling(ActualWidth * scale));
            pixelH = Math.Max(1, (int)Math.Ceiling(ActualHeight * scale));
            var device = Chrome3D.Device!;
            target = device.CreateTexture2D(new Texture2DDescription
            {
                Width = (uint)pixelW,
                Height = (uint)pixelH,
                MipLevels = 1,
                ArraySize = 1,
                Format = Format.B8G8R8A8_UNorm,
                SampleDescription = new SampleDescription(1, 0),
                Usage = ResourceUsage.Default,
                BindFlags = BindFlags.RenderTarget,
            });
            targetView = device.CreateRenderTargetView(target);

            surface = new SurfaceImageSource(pixelW, pixelH, true);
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
            using (var dxgi = device.QueryInterface<IDXGIDevice>()) SetDevice(dxgi.NativePointer);
            image.Source = surface;
            dirty = true;
            lastFrame = -1;
            loop.Start();
        }
        catch (Exception ex)
        {
            Fail(ex);
        }
    }

    private void Stop()
    {
        loop.Stop();
        image.Source = null;
        if (native != 0) Marshal.Release(native);
        native = 0;
        surface = null;
        targetView?.Dispose();
        target?.Dispose();
        targetView = null;
        target = null;
    }

    private void Fail(Exception ex)
    {
        CrashLog.Write("silk: drawing failed, using the water effect", ex);
        failed = true;
        Stop();
        Broke?.Invoke();
    }

    private static void EnsureShaders()
    {
        if (pixelShader != null) return;
        try
        {
            var device = Chrome3D.Device!;
            ReadOnlyMemory<byte> vs = Compiler.Compile(Hlsl, "VSMain", "silk", "vs_4_0");
            ReadOnlyMemory<byte> ps = Compiler.Compile(Hlsl, "PSMain", "silk", "ps_4_0");
            vertexShader = device.CreateVertexShader(vs.Span);
            pixelShader = device.CreatePixelShader(ps.Span);
            sampler = device.CreateSamplerState(SamplerDescription.LinearClamp);
            constantBuffer = device.CreateConstantBuffer<Constants>();
        }
        catch
        {
            shadersFailed = true;
            throw;
        }
    }

    private void Frame()
    {
        if (surface == null || targetView == null || target == null) return;
        double now = clock.Elapsed.TotalSeconds;
        bool still = Native.Motion.Calm; // Effects: Light — the silk holds still
        if (still && !dirty) return;
        if (!still && now - lastFrame < FrameTime && !dirty) return;
        lastFrame = now;
        dirty = false;
        try
        {
            Draw(still ? 0 : now);
        }
        catch (Exception ex)
        {
            Fail(ex);
        }
    }

    private unsafe void Draw(double time)
    {
        var c = Chrome3D.Context!;
        var values = new Constants
        {
            Screen = new Vector4(pixelW, pixelH, pixelW / (float)pixelH, (float)time),
            Art = new Vector4(albumAspect, (float)Math.Clamp(Strength, 0, 1), albumView != null ? 1 : 0, 0),
            Milk = milk,
            Deep = deep,
        };
        MappedSubresource mapped = c.Map(constantBuffer!, MapMode.WriteDiscard);
        *(Constants*)mapped.DataPointer = values;
        c.Unmap(constantBuffer!, 0);

        c.OMSetRenderTargets(targetView!);
        c.OMSetBlendState(null);
        c.OMSetDepthStencilState(null, 0);
        c.RSSetState(null);
        c.RSSetViewport(new Vortice.Mathematics.Viewport(pixelW, pixelH));
        c.IASetInputLayout(null);
        c.IASetPrimitiveTopology(PrimitiveTopology.TriangleList);
        c.VSSetShader(vertexShader);
        c.PSSetShader(pixelShader);
        c.PSSetConstantBuffer(0, constantBuffer);
        c.PSSetSampler(0, sampler);
        if (albumView != null) c.PSSetShaderResource(0, albumView); // (without an album the shader doesn't read it)
        c.Draw(3, 0); // one triangle that covers the screen
        Hand(target!);
    }

    private unsafe void SetDevice(nint dxgiDevice)
    {
        var call = (delegate* unmanaged[Stdcall]<nint, nint, int>)(*(void***)native)[3];
        Marshal.ThrowExceptionForHR(call(native, dxgiDevice));
    }

    /// <summary>Copies the finished frame into the XAML picture (BeginDraw, copy, EndDraw).</summary>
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

    private const string Hlsl = @"
cbuffer Silk : register(b0)
{
    float4 Screen;  // width, height, aspect, time
    float4 Art;     // album aspect, strength, has album
    float4 Milk;
    float4 Deep;
};
Texture2D Album : register(t0);
SamplerState Smooth : register(s0);

struct VO { float4 pos : SV_POSITION; float2 uv : TEXCOORD0; };

VO VSMain(uint id : SV_VertexID)
{
    VO o;
    float2 uv = float2((id << 1) & 2, id & 2);
    o.uv = uv;
    o.pos = float4(uv * float2(2, -2) + float2(-1, 1), 0, 1);
    return o;
}

float Hash(float2 p) { return frac(sin(dot(p, float2(127.1, 311.7))) * 43758.5453); }
float Noise(float2 p)
{
    float2 i = floor(p), f = frac(p);
    float2 u = f * f * (3 - 2 * f);
    return lerp(lerp(Hash(i), Hash(i + float2(1, 0)), u.x), lerp(Hash(i + float2(0, 1)), Hash(i + float2(1, 1)), u.x), u.y);
}
float Fbm(float2 p)
{
    float v = 0, a = 0.5;
    for (int k = 0; k < 4; k++) { v += a * Noise(p); p = p * 2.03 + 17.1; a *= 0.5; }
    return v;
}

// The album filling the screen (cropped to fill, like UniformToFill).
float2 Fill(float2 uv)
{
    float sa = Screen.z, aa = Art.x;
    float2 s = sa > aa ? float2(1, aa / sa) : float2(sa / aa, 1);
    return (uv - 0.5) * s + 0.5;
}

// The folds: big soft curtains, mostly running up and down, swaying slowly.
float Folds(float2 p, float t)
{
    float2 q = float2(Fbm(p * 0.9 + float2(0, t * 0.05)), Fbm(p * 0.9 + float2(4.1, -t * 0.04)));
    return sin(p.x * 3.2 + q.x * 4.0 + t * 0.15) * 0.5
         + sin(p.x * 1.7 - q.y * 3.0 - t * 0.1) * 0.35
         + (q.y - 0.5) * 0.6;
}

float4 PSMain(VO i) : SV_Target
{
    float t = Screen.w;
    float strength = Art.y;
    float2 uv = i.uv;
    float2 p = float2(uv.x * Screen.z, uv.y) * 1.6;

    // 0 in the middle, 1 at the sides (with a wandering edge).
    float side = abs(uv.x - 0.5) * 2;
    float edge = smoothstep(0.2, 0.95, side + (Fbm(p * 0.7 + t * 0.02) - 0.5) * 0.5);

    float h = Folds(p, t);
    float e = 0.004;
    float2 grad = float2(Folds(p + float2(e, 0), t) - h, Folds(p + float2(0, e), t) - h) / e;

    // The album stretched along the folds: gently in the middle, a lot towards the sides,
    // and softer (a smaller copy of it) where it's stretched most.
    float amount = lerp(0.08, 0.6, edge) * (0.5 + strength);
    float2 warp = float2(grad.x * 0.05, h * 0.45 + grad.y * 0.02) * amount;
    float lod = lerp(0.5, 4.5, edge) * (0.6 + strength * 0.8);
    float3 c = Art.z > 0.5 ? Album.SampleLevel(Smooth, Fill(uv + warp), lod).rgb : Deep.rgb;

    // Satin: the folds catch a soft light from the upper left, with a sheen on their crests.
    float3 n = normalize(float3(-grad * 0.08, 1));
    float3 light = normalize(float3(-0.5, -0.6, 0.6));
    float diffuse = saturate(dot(n, light));
    float sheen = pow(saturate(dot(reflect(-light, n), float3(0, 0, 1))), 18);
    c *= lerp(1.0, 0.72 + 0.5 * diffuse, edge);
    c += sheen * 0.35 * edge;

    // Milky frost towards the sides, following the folds.
    float frost = smoothstep(0.45, 1.05, side + h * 0.12);
    c = lerp(c, Milk.rgb, frost * 0.72);
    return float4(saturate(c), 1);
}
";
}
