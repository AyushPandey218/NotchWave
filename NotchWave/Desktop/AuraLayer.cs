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
using Windows.UI;

namespace NotchWave.Desktop;

/// <summary>
/// The Aura background: a slow, flowing glow made only of the album's colours — big soft
/// clouds of colour that drift, swirl and melt into each other over a deep shade of the
/// album, with no picture of the album at all. The colours are the album's own, kept rich
/// and brought to an even brightness so white words always read on them; a grey album gives
/// a grey aura. Drawn by the graphics card (the same device as the silk Cover), so the
/// gradients are smooth, with a whisper of grain so dark areas never band; half the screen's
/// resolution, 30 frames a second. If the graphics card can't, <see cref="Working"/> is false
/// and the canvas uses its simpler glows instead.
/// </summary>
internal sealed class AuraLayer : Grid
{
    [StructLayout(LayoutKind.Sequential)]
    private struct Constants
    {
        public Vector4 Screen;               // width, height, aspect, time
        public Vector4 Base;                 // the deep shade underneath
        public Vector4 C0, C1, C2, C3;       // the clouds' colours
    }

    [StructLayout(LayoutKind.Sequential)] private struct Rect32 { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] private struct Point32 { public int X, Y; }

    private static readonly Guid SurfaceImageSourceNative = new("e4cecd6c-f14b-4f46-83c3-8bbda27c6504"); // WinUI 3
    private const double FrameTime = 1 / 30.0, Resolution = 0.5;

    private static ID3D11VertexShader? vertexShader;
    private static ID3D11PixelShader? pixelShader;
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
    private Vector4 baseColour = new(0.06f, 0.05f, 0.09f, 1);
    private readonly Vector4[] colours = { new(0.35f, 0.25f, 0.6f, 1), new(0.6f, 0.3f, 0.5f, 1), new(0.2f, 0.4f, 0.6f, 1), new(0.5f, 0.45f, 0.3f, 1) };
    private double lastFrame = -1;
    private bool failed, dirty = true;

    public event Action? Broke;

    public bool Working => !failed && !shadersFailed && Chrome3D.Ready && !Chrome3D.Failed;

    public AuraLayer()
    {
        IsHitTestVisible = false;
        Children.Add(image);
        loop.Tick += Frame;
        Loaded += (_, _) => Start();
        Unloaded += (_, _) => Stop();
        SizeChanged += (_, _) => { Stop(); Start(); };
        RegisterPropertyChangedCallback(VisibilityProperty, (_, _) => { if (Visibility == Visibility.Visible) Start(); else Stop(); });
    }

    /// <summary>
    /// The album's colours (strongest first). Each is kept in its own hue and richness but
    /// brought to an even, glowing brightness; greys stay grey.
    /// </summary>
    public void SetColours(IReadOnlyList<Color> palette)
    {
        if (palette.Count == 0) return;
        for (int i = 0; i < colours.Length; i++) colours[i] = Glow(palette[i % palette.Count], i);
        var first = Hsv(palette[0]);
        baseColour = FromHsv(first.H, Math.Min(first.S, 0.8) * 0.9, 0.12, 1);
        dirty = true;
    }

    /// <summary>An album colour as the aura uses it (for the simpler glows too).</summary>
    public static Color Enrich(Color c, int i)
    {
        var g = Glow(c, i);
        return Color.FromArgb(255, (byte)(g.X * 255), (byte)(g.Y * 255), (byte)(g.Z * 255));
    }

    private static Vector4 Glow(Color c, int i)
    {
        var (h, s, v) = Hsv(c);
        double sat = s < 0.12 ? s : Math.Clamp(s * 1.15, 0.35, 0.85);       // greys stay grey
        double value = Math.Clamp(Math.Max(v, 0.5) * 1.1, 0.5, 0.78) - i * 0.04; // even glow, white words still read
        return FromHsv(h, sat, value, 1);
    }

    private static (double H, double S, double V) Hsv(Color c)
    {
        double r = c.R / 255.0, g = c.G / 255.0, b = c.B / 255.0;
        double max = Math.Max(r, Math.Max(g, b)), min = Math.Min(r, Math.Min(g, b)), d = max - min;
        double h = d == 0 ? 0 : max == r ? ((g - b) / d % 6) : max == g ? (b - r) / d + 2 : (r - g) / d + 4;
        h = (h * 60 + 360) % 360;
        return (h, max == 0 ? 0 : d / max, max);
    }

    private static Vector4 FromHsv(double h, double s, double v, float a)
    {
        double c = v * s, x = c * (1 - Math.Abs(h / 60 % 2 - 1)), m = v - c;
        var (r, g, b) = h < 60 ? (c, x, 0.0) : h < 120 ? (x, c, 0.0) : h < 180 ? (0.0, c, x) : h < 240 ? (0.0, x, c) : h < 300 ? (x, 0.0, c) : (c, 0.0, x);
        return new Vector4((float)(r + m), (float)(g + m), (float)(b + m), a);
    }

    // ---------- drawing (as the silk Cover) ----------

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
        CrashLog.Write("aura: drawing failed, using the simple glows", ex);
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
            ReadOnlyMemory<byte> vs = Compiler.Compile(Hlsl, "VSMain", "aura", "vs_4_0");
            ReadOnlyMemory<byte> ps = Compiler.Compile(Hlsl, "PSMain", "aura", "ps_4_0");
            vertexShader = device.CreateVertexShader(vs.Span);
            pixelShader = device.CreatePixelShader(ps.Span);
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
        bool still = Native.Motion.Calm; // Effects: Light — the aura holds still
        if (still && !dirty) return;
        if (!still && now - lastFrame < FrameTime && !dirty) return;
        lastFrame = now;
        dirty = false;
        try
        {
            Draw(still ? 20 : now);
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
            Base = baseColour,
            C0 = colours[0],
            C1 = colours[1],
            C2 = colours[2],
            C3 = colours[3],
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
        c.Draw(3, 0);
        Hand(target!);
    }

    private unsafe void SetDevice(nint dxgiDevice)
    {
        var call = (delegate* unmanaged[Stdcall]<nint, nint, int>)(*(void***)native)[3];
        Marshal.ThrowExceptionForHR(call(native, dxgiDevice));
    }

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
cbuffer Aura : register(b0)
{
    float4 Screen;   // width, height, aspect, time
    float4 Base;
    float4 C0, C1, C2, C3;
};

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

// One cloud of colour: where it is (wandering slowly) and how strongly it covers this point.
float Cloud(float2 p, float t, float speed, float phase, float size)
{
    float2 centre = float2(0.5 * Screen.z, 0.5) + float2(sin(t * speed + phase) * 0.42 * Screen.z, cos(t * speed * 0.8 + phase * 1.7) * 0.36);
    float2 d = p - centre;
    return exp(-dot(d, d) / (size * size));
}

float4 PSMain(VO i) : SV_Target
{
    float t = Screen.w * 0.12;
    float2 p = float2(i.uv.x * Screen.z, i.uv.y);

    // Swirl the space a little, so the clouds billow instead of sliding.
    float2 warp = float2(Fbm(p * 1.3 + t * 0.6), Fbm(p * 1.3 + float2(5.2, 1.3) - t * 0.5)) - 0.5;
    float2 q = p + warp * 0.35;

    float3 c = Base.rgb;
    c = lerp(c, C1.rgb, saturate(Cloud(q, t, 0.70, 1.1, 0.55) * 1.1));
    c = lerp(c, C2.rgb, saturate(Cloud(q, t, 0.55, 3.7, 0.50) * 1.1));
    c = lerp(c, C3.rgb, saturate(Cloud(q, t, 0.85, 5.3, 0.38) * 0.9));
    c = lerp(c, C0.rgb, saturate(Cloud(q, t, 0.62, 0.0, 0.48) * 1.15)); // the album's strongest colour, on top

    // Gentle darkening towards the corners, and a whisper of grain so nothing bands.
    float2 v = i.uv - 0.5;
    c *= 1 - dot(v, v) * 0.55;
    c += (Hash(i.uv * Screen.xy + frac(Screen.w)) - 0.5) / 255.0 * 3;
    return float4(saturate(c), 1);
}
";
}
