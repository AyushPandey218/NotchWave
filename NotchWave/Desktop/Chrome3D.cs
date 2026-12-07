using System.Numerics;
using System.Runtime.InteropServices;
using Vortice.D3DCompiler;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;
using Vortice.Mathematics;
using SD = System.Drawing;
using SDD = System.Drawing.Drawing2D;
using SDI = System.Drawing.Imaging;

namespace NotchWave.Desktop;

/// <summary>One point of a chrome word's surface.</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct ChromeVertex
{
    public Vector3 Position;
    public Vector3 Normal;
    public const uint Size = 24;
}

/// <summary>What the shaders get for each word they draw (sizes match the HLSL cbuffer).</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct ChromeConstants
{
    public Matrix4x4 World;
    public Matrix4x4 ViewProj;
    public Vector4 Camera;  // xyz: where the viewer is
    public Vector4 Tint;    // the album's colour, reflected from the "floor"
    public Vector4 Light;   // xyz: the main studio light's direction
    public Vector4 Params;  // x: opacity
}

/// <summary>A word as a 3D solid on the graphics card. Sizes are in ems (the font's height).</summary>
internal sealed class ChromeMesh : IDisposable
{
    public required ID3D11Buffer Vertices;
    public required ID3D11Buffer Indices;
    public uint IndexCount;
    public float Width, Height;

    public void Dispose()
    {
        Vertices.Dispose();
        Indices.Dispose();
    }
}

/// <summary>
/// The 3D side of the Chrome style: one Direct3D 11 device shared by every Chrome scene,
/// the chrome shaders, and the builder that turns a word into a puffy solid.
///
/// How a word becomes 3D: its outline is drawn into a picture and blurred a little; the
/// blur becomes a height for every point inside the letters (the edge stays exactly on the
/// letter's outline), so the edges round off and the middle of each stroke swells — like a
/// chrome balloon letter, still clearly the letter. A grid
/// over that height field gives the front surface; a shallower mirror of it the back, the
/// two meeting at the letters' edge. The shader then makes it metal: every point reflects a
/// soft studio around it (a bright sky, a dark horizon, a floor in the album's colour, and
/// moving lights), so the reflections slide over the curves as the word moves.
///
/// If anything here can't start (an old graphics card, a missing system part), <see cref="Ready"/>
/// stays false and the flat Chrome style is used instead.
/// </summary>
internal static class Chrome3D
{
    private const float Em = 240f;        // the size words are drawn at to make their shape (pixels)
    private const int Cell = 2;           // grid spacing over that drawing (pixels): fine, for clean edges
    private const float FrontDepth = 0.24f, BackDepth = 0.06f; // how far the surfaces swell (ems)

    private static bool failed;
    public static ID3D11Device? Device { get; private set; }
    public static ID3D11DeviceContext? Context { get; private set; }
    private static IDXGIFactory2? factory;
    private static ID3D11VertexShader? vertexShader;
    private static ID3D11PixelShader? pixelShader;
    private static ID3D11InputLayout? layout;
    private static ID3D11Buffer? constants;
    private static ID3D11BlendState? blend;
    private static ID3D11DepthStencilState? depthWrite, depthRead;
    private static ID3D11RasterizerState? raster;

    /// <summary>True once the graphics card is set up for chrome (tried once).</summary>
    public static bool Ready
    {
        get
        {
            if (Device != null) return true;
            if (failed) return false;
            try
            {
                Start();
                return true;
            }
            catch (Exception ex)
            {
                CrashLog.Write("chrome 3D: couldn't start, using the flat style", ex);
                failed = true;
                return false;
            }
        }
    }

    /// <summary>Something went wrong while drawing: stop using 3D for the rest of this run.</summary>
    public static void Fail(Exception ex)
    {
        CrashLog.Write("chrome 3D: drawing failed, using the flat style", ex);
        failed = true;
    }

    public static bool Failed => failed;

    private static void Start()
    {
        var levels = new[] { FeatureLevel.Level_11_0, FeatureLevel.Level_10_1, FeatureLevel.Level_10_0 };
        var result = D3D11.D3D11CreateDevice(null, DriverType.Hardware, DeviceCreationFlags.BgraSupport, levels,
            out ID3D11Device device, out FeatureLevel _, out ID3D11DeviceContext context);
        if (result.Failure) throw new InvalidOperationException($"Direct3D 11 device: {result}");
        Device = device;
        Context = context;
        factory = DXGI.CreateDXGIFactory1<IDXGIFactory2>();

        ReadOnlyMemory<byte> vs = Compiler.Compile(Hlsl, "VSMain", "chrome", "vs_4_0");
        ReadOnlyMemory<byte> ps = Compiler.Compile(Hlsl, "PSMain", "chrome", "ps_4_0");
        vertexShader = device.CreateVertexShader(vs.Span);
        pixelShader = device.CreatePixelShader(ps.Span);
        layout = device.CreateInputLayout(new[]
        {
            new InputElementDescription("POSITION", 0, Format.R32G32B32_Float, 0, 0),
            new InputElementDescription("NORMAL", 0, Format.R32G32B32_Float, 12, 0),
        }, vs.Span);
        constants = device.CreateConstantBuffer<ChromeConstants>();
        blend = device.CreateBlendState(BlendDescription.AlphaBlend);       // premultiplied alpha
        depthWrite = device.CreateDepthStencilState(DepthStencilDescription.Default);
        depthRead = device.CreateDepthStencilState(DepthStencilDescription.DepthRead);
        raster = device.CreateRasterizerState(RasterizerDescription.CullNone);
    }

    /// <summary>A see-through swap chain for a SwapChainPanel, <paramref name="width"/> × <paramref name="height"/> pixels.</summary>
    public static IDXGISwapChain1 CreateSwapChain(int width, int height)
    {
        var description = new SwapChainDescription1
        {
            Width = (uint)width,
            Height = (uint)height,
            Format = Format.B8G8R8A8_UNorm,
            BufferCount = 2,
            BufferUsage = Usage.RenderTargetOutput,
            SampleDescription = new SampleDescription(1, 0),
            Scaling = Scaling.Stretch,
            SwapEffect = SwapEffect.FlipSequential,
            AlphaMode = AlphaMode.Premultiplied,
        };
        return factory!.CreateSwapChainForComposition(Device!, description, null);
    }

    /// <summary>Starts a frame: the shared pipeline, pointed at these targets.</summary>
    public static void Begin(ID3D11RenderTargetView target, ID3D11DepthStencilView depth, float width, float height)
    {
        var c = Context!;
        c.OMSetRenderTargets(target, depth);
        c.ClearRenderTargetView(target, new Color4(0, 0, 0, 0));
        c.ClearDepthStencilView(depth, DepthStencilClearFlags.Depth, 1f, 0);
        c.RSSetViewport(new Viewport(width, height));
        c.RSSetState(raster);
        c.OMSetBlendState(blend);
        c.IASetPrimitiveTopology(PrimitiveTopology.TriangleList);
        c.IASetInputLayout(layout);
        c.VSSetShader(vertexShader);
        c.PSSetShader(pixelShader);
        c.VSSetConstantBuffer(0, constants);
        c.PSSetConstantBuffer(0, constants);
    }

    /// <summary>Draws one word. See-through words don't hide what's behind them.</summary>
    public static unsafe void Draw(ChromeMesh mesh, ChromeConstants values, bool solid)
    {
        var c = Context!;
        MappedSubresource mapped = c.Map(constants!, MapMode.WriteDiscard);
        *(ChromeConstants*)mapped.DataPointer = values;
        c.Unmap(constants!, 0);
        c.OMSetDepthStencilState(solid ? depthWrite : depthRead, 0);
        c.IASetVertexBuffer(0, mesh.Vertices, ChromeVertex.Size, 0);
        c.IASetIndexBuffer(mesh.Indices, Format.R32_UInt, 0);
        c.DrawIndexed(mesh.IndexCount, 0, 0);
    }

    // ---------- turning a word into a solid ----------

    private static SD.FontFamily? face;

    private static SD.FontFamily Face()
    {
        if (face != null) return face;
        foreach (var name in new[] { "Arial Rounded MT Bold", "Segoe UI Variable Display", "Segoe UI" })
        {
            try
            {
                return face = new SD.FontFamily(name);
            }
            catch (ArgumentException) { } // not installed
        }
        return face = SD.FontFamily.GenericSansSerif;
    }

    /// <summary>The word as a puffy solid, centred on (0, 0) and measured in ems; null if it has no shape.</summary>
    public static ChromeMesh? BuildMesh(string text)
    {
        // 1. The word's outline, only a hair thicker than the font, so letters never merge.
        using var path = new SDD.GraphicsPath();
        path.AddString(text, Face(), (int)SD.FontStyle.Bold, Em, new SD.PointF(0, 0), SD.StringFormat.GenericTypographic);
        var bounds = path.GetBounds();
        if (bounds.Width <= 1 || bounds.Height <= 1) return null;
        float pad = Em * 0.14f;
        int w = (int)Math.Ceiling(bounds.Width + pad * 2), h = (int)Math.Ceiling(bounds.Height + pad * 2);
        byte[] pixels;
        int stride;
        using (var picture = new SD.Bitmap(w, h, SDI.PixelFormat.Format32bppArgb))
        {
            using (var g = SD.Graphics.FromImage(picture))
            {
                g.SmoothingMode = SDD.SmoothingMode.AntiAlias;
                g.Clear(SD.Color.Transparent);
                g.TranslateTransform(pad - bounds.X, pad - bounds.Y);
                g.FillPath(SD.Brushes.White, path);
                using var pen = new SD.Pen(SD.Color.White, Em * 0.02f) { LineJoin = SDD.LineJoin.Round };
                g.DrawPath(pen, path);
            }
            var data = picture.LockBits(new SD.Rectangle(0, 0, w, h), SDI.ImageLockMode.ReadOnly, SDI.PixelFormat.Format32bppArgb);
            stride = data.Stride;
            pixels = new byte[stride * h];
            Marshal.Copy(data.Scan0, pixels, 0, pixels.Length);
            picture.UnlockBits(data);
        }

        // 2. Coverage on a grid, blurred: the blur is the height.
        int gw = w / Cell + 1, gh = h / Cell + 1;
        var cover = new float[gw * gh];
        for (int y = 0; y < gh; y++)
            for (int x = 0; x < gw; x++)
            {
                int px = Math.Min(w - 1, x * Cell), py = Math.Min(h - 1, y * Cell);
                cover[y * gw + x] = pixels[py * stride + px * 4 + 3] / 255f;
            }
        int radius = Math.Max(1, (int)(Em * 0.035f / Cell)); // small: rounds the strokes without joining letters
        BoxBlur(cover, gw, gh, radius);
        BoxBlur(cover, gw, gh, radius);
        var height = new float[gw * gh];
        for (int i = 0; i < height.Length; i++)
        {
            // Half coverage is the letter's own edge: the surface starts exactly there.
            float v = Math.Clamp((cover[i] - 0.5f) / 0.45f, 0, 1);
            height[i] = MathF.Sqrt(v * (2 - v)); // a rounded profile: steep at the edge, full in the middle
        }

        // 3. A grid of points over the letters (and just round them, where the height is 0).
        float H(int x, int y) => height[Math.Clamp(y, 0, gh - 1) * gw + Math.Clamp(x, 0, gw - 1)];
        float C(int x, int y) => cover[Math.Clamp(y, 0, gh - 1) * gw + Math.Clamp(x, 0, gw - 1)];
        var index = new int[gw * gh];
        Array.Fill(index, -1);
        var front = new List<ChromeVertex>();
        float step = Cell / Em;
        for (int y = 0; y < gh; y++)
            for (int x = 0; x < gw; x++)
            {
                bool near = false;
                for (int dy = -1; dy <= 1 && !near; dy++)
                    for (int dx = -1; dx <= 1 && !near; dx++)
                        near = H(x + dx, y + dy) > 0;
                if (!near) continue;
                float hx = (H(x + 1, y) - H(x - 1, y)) / (2 * step);
                float hy = -(H(x, y + 1) - H(x, y - 1)) / (2 * step); // the picture's y runs down; 3D's runs up

                // Points just outside the letter move onto its exact outline (where coverage
                // is one half), so the edge is smooth instead of stepping along the grid.
                float px = x, py = y;
                float c0 = C(x, y);
                if (c0 < 0.5f)
                {
                    float gx = (C(x + 1, y) - C(x - 1, y)) / 2, gy = (C(x, y + 1) - C(x, y - 1)) / 2;
                    float length = MathF.Sqrt(gx * gx + gy * gy);
                    if (length > 1e-4f)
                    {
                        float move = Math.Clamp((0.5f - c0) / length, 0, 1.2f);
                        px += gx / length * move;
                        py += gy / length * move;
                    }
                }
                index[y * gw + x] = front.Count;
                front.Add(new ChromeVertex
                {
                    Position = new Vector3((px * Cell - w / 2f) / Em, -(py * Cell - h / 2f) / Em, H(x, y) * FrontDepth),
                    Normal = Vector3.Normalize(new Vector3(-hx * FrontDepth, -hy * FrontDepth, 1)),
                });
            }
        int n = front.Count;
        if (n == 0) return null;

        // The back: the same points, swelling less the other way.
        var vertices = new ChromeVertex[n * 2];
        for (int i = 0; i < n; i++)
        {
            var f = front[i];
            vertices[i] = f;
            var normal = new Vector3(-f.Normal.X / FrontDepth * BackDepth, -f.Normal.Y / FrontDepth * BackDepth, -f.Normal.Z);
            vertices[n + i] = new ChromeVertex
            {
                Position = new Vector3(f.Position.X, f.Position.Y, -f.Position.Z / FrontDepth * BackDepth),
                Normal = Vector3.Normalize(normal),
            };
        }

        var indices = new List<uint>();
        for (int y = 0; y + 1 < gh; y++)
            for (int x = 0; x + 1 < gw; x++)
            {
                int a = index[y * gw + x], b = index[y * gw + x + 1], c = index[(y + 1) * gw + x], d = index[(y + 1) * gw + x + 1];
                if (a < 0 || b < 0 || c < 0 || d < 0) continue;
                if (H(x, y) <= 0 && H(x + 1, y) <= 0 && H(x, y + 1) <= 0 && H(x + 1, y + 1) <= 0) continue;
                foreach (int o in new[] { 0, n })
                {
                    indices.Add((uint)(a + o)); indices.Add((uint)(b + o)); indices.Add((uint)(c + o));
                    indices.Add((uint)(b + o)); indices.Add((uint)(d + o)); indices.Add((uint)(c + o));
                }
            }
        if (indices.Count == 0) return null;

        var device = Device!;
        return new ChromeMesh
        {
            Vertices = device.CreateBuffer(vertices, BindFlags.VertexBuffer),
            Indices = device.CreateBuffer(indices.ToArray(), BindFlags.IndexBuffer),
            IndexCount = (uint)indices.Count,
            Width = w / Em,
            Height = h / Em,
        };
    }

    private static void BoxBlur(float[] v, int w, int h, int r)
    {
        var tmp = new float[v.Length];
        for (int y = 0; y < h; y++)
        {
            float sum = 0;
            for (int x = -r; x <= r; x++) sum += v[y * w + Math.Clamp(x, 0, w - 1)];
            for (int x = 0; x < w; x++)
            {
                tmp[y * w + x] = sum / (2 * r + 1);
                sum += v[y * w + Math.Clamp(x + r + 1, 0, w - 1)] - v[y * w + Math.Clamp(x - r, 0, w - 1)];
            }
        }
        for (int x = 0; x < w; x++)
        {
            float sum = 0;
            for (int y = -r; y <= r; y++) sum += tmp[Math.Clamp(y, 0, h - 1) * w + x];
            for (int y = 0; y < h; y++)
            {
                v[y * w + x] = sum / (2 * r + 1);
                sum += tmp[Math.Clamp(y + r + 1, 0, h - 1) * w + x] - tmp[Math.Clamp(y - r, 0, h - 1) * w + x];
            }
        }
    }

    // ---------- the chrome itself ----------

    private const string Hlsl = @"
cbuffer Word : register(b0)
{
    row_major float4x4 World;
    row_major float4x4 ViewProj;
    float4 Camera;
    float4 Tint;
    float4 Light;
    float4 Params;
};

struct VSIn  { float3 pos : POSITION; float3 nrm : NORMAL; };
struct PSIn  { float4 pos : SV_POSITION; float3 wpos : TEXCOORD0; float3 nrm : TEXCOORD1; };

PSIn VSMain(VSIn i)
{
    PSIn o;
    float4 w = mul(float4(i.pos, 1), World);
    o.wpos = w.xyz;
    o.pos = mul(w, ViewProj);
    o.nrm = mul(float4(i.nrm, 0), World).xyz;
    return o;
}

// The studio the metal reflects: bright above, a dark horizon a little below eye level,
// a floor in the album's colour, and two soft lights.
float3 Studio(float3 r)
{
    float y = r.y + 0.12;
    float3 sky = lerp(float3(0.88, 0.88, 0.92), float3(1.15, 1.15, 1.15), saturate(y * 2.0));
    float3 ground = lerp(float3(0.30, 0.30, 0.36), lerp(float3(0.92, 0.92, 0.96), Tint.rgb, 0.55), saturate(-y * 1.6));
    float3 c = y > 0 ? sky : ground;
    c = lerp(c, float3(0.04, 0.04, 0.06), exp(-y * y * 140) * 0.95);   // a crisp dark horizon
    c += pow(saturate(dot(r, normalize(Light.xyz))), 60) * 2.0;        // the main studio light
    c += pow(saturate(dot(r, normalize(float3(-Light.x, 0.35, Light.z)))), 14) * 0.35;
    return c;
}

float4 PSMain(PSIn i) : SV_Target
{
    float3 n = normalize(i.nrm);
    float3 v = normalize(Camera.xyz - i.wpos);
    float3 c = Studio(reflect(-v, n));
    float rim = pow(1 - saturate(dot(n, v)), 2.5);
    c += Tint.rgb * rim * 0.2;                                          // the room's colour at the edges
    float3 hl = normalize(normalize(Light.xyz) + v);
    c += pow(saturate(dot(n, hl)), 120) * 1.5;                          // a sharp sparkle where the light catches
    float a = Params.x;
    return float4(saturate(c) * a, a);
}
";
}
