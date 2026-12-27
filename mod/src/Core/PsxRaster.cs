// PZA's NarkOS: PSX-style software 3D rasterizer, game-free. Author: PZA. Licence: GPLv3 or later.
// Renders flat/Gouraud-shaded triangles into a 160 x 115 16-shade phosphor FrameBuffer with:
//   - Near-plane clipping (no explosion when walking up to walls)
//   - PSX-style integer vertex snapping (authentic subtle geometry wobble)
//   - Backface culling + per-pixel Z-buffer
//   - Directional lighting + PSX depth fog into dark phosphor
//   - 4 x 4 ordered Bayer dithering into 16 phosphor shades (0..15)
//   - Optional diagnostic wireframe overlay
using System.Numerics;

namespace PZA.NarkOS.Core;

public enum MatRamp : byte
{
    /// <summary>Warm Kenshi rust / ochre / sand stone (palette 1..4).</summary>
    Stone = 0,
    /// <summary>Second Empire slate / weathered steel (palette 5..8).</summary>
    Steel = 1,
    /// <summary>Glowing AI Core cyan (palette 9..11).</summary>
    Cyan = 2,
    /// <summary>Security Spider crimson / warning amber (palette 12..14).</summary>
    Crimson = 3,
}

public readonly record struct Vertex3D(Vector3 Pos, Vector3 Normal, float Albedo = 1f, float Emissive = 0f, MatRamp Ramp = MatRamp.Stone, Vector2 Uv = default);

/// <summary>Compact nearest-neighbour surface texture (0..255 brightness multiplier) for PSX affine texture mapping.</summary>
public sealed class PsxTexture
{
    public int Width { get; }
    public int Height { get; }
    readonly byte[] _texels;

    public PsxTexture(int width, int height, byte[] texels)
    {
        if (width < 1 || height < 1 || texels.Length != width * height)
            throw new ArgumentException("Invalid texture dimensions.");
        Width = width;
        Height = height;
        _texels = texels;
    }

    public float Sample(float u, float v)
    {
        int x = (int)MathF.Floor(u * Width) % Width;
        int y = (int)MathF.Floor(v * Height) % Height;
        if (x < 0) x += Width;
        if (y < 0) y += Height;
        return _texels[y * Width + x] * (1f / 255f);
    }

    /// <summary>Procedural 16x16 cracked masonry brick pattern.</summary>
    public static PsxTexture MakeBrick()
    {
        var b = new byte[16 * 16];
        for (int y = 0; y < 16; y++)
            for (int x = 0; x < 16; x++)
            {
                bool mortarH = y == 0 || y == 8;
                bool mortarV = (y < 8 ? x == 0 : x == 8);
                int grain = ((x * 37 + y * 17) ^ (x * 13)) & 31;
                b[y * 16 + x] = (byte)(mortarH || mortarV ? 95 : 205 + grain);
            }
        return new PsxTexture(16, 16, b);
    }

    /// <summary>Procedural 16x16 riveted Second Empire steel plate.</summary>
    public static PsxTexture MakePlate()
    {
        var b = new byte[16 * 16];
        for (int y = 0; y < 16; y++)
            for (int x = 0; x < 16; x++)
            {
                bool seam = x == 0 || y == 0;
                bool rivet = (x is 2 or 13) && (y is 2 or 13);
                int brushed = ((y * 19 + x * 3) & 15) * 2;
                b[y * 16 + x] = (byte)(seam ? 85 : rivet ? 250 : 185 + brushed);
            }
        return new PsxTexture(16, 16, b);
    }

    /// <summary>Procedural 16x16 weathered stone flagstone.</summary>
    public static PsxTexture MakeFlagstone()
    {
        var b = new byte[16 * 16];
        for (int y = 0; y < 16; y++)
            for (int x = 0; x < 16; x++)
            {
                bool edge = x == 0 || y == 0 || x == 15 || y == 15;
                int speck = ((x * 29 ^ y * 53) & 31);
                b[y * 16 + x] = (byte)(edge ? 115 : 195 + speck);
            }
        return new PsxTexture(16, 16, b);
    }

    /// <summary>Procedural 16x16 corrugated Second Empire steel bulkhead with horizontal ribs and rivets.</summary>
    public static PsxTexture MakeBulkhead()
    {
        var b = new byte[16 * 16];
        for (int y = 0; y < 16; y++)
            for (int x = 0; x < 16; x++)
            {
                bool seam = y == 0 || y == 15 || x == 0;
                bool rib = y == 4 || y == 11;
                bool bolt = (y is 2 or 13) && (x is 3 or 12);
                int corrug = (x & 1) == 0 ? 18 : -14;
                int rust = ((x * 23 ^ y * 41) & 15) - 7;
                int v = seam ? 75 : bolt ? 248 : rib ? 225 : 172 + corrug + rust;
                b[y * 16 + x] = (byte)Math.Clamp(v, 55, 255);
            }
        return new PsxTexture(16, 16, b);
    }

    /// <summary>Procedural 16x16 industrial Second Empire floor grate.</summary>
    public static PsxTexture MakeGrate()
    {
        var b = new byte[16 * 16];
        for (int y = 0; y < 16; y++)
            for (int x = 0; x < 16; x++)
            {
                bool frame = x == 0 || y == 0 || x == 15 || y == 15 || x == 8 || y == 8;
                bool slot = !frame && ((x & 3) == 1 || (x & 3) == 2) && ((y & 3) == 1 || (y & 3) == 2);
                int grain = ((x * 13 + y * 31) & 15);
                b[y * 16 + x] = (byte)(frame ? 215 + grain : slot ? 72 : 165 + grain);
            }
        return new PsxTexture(16, 16, b);
    }
}

public sealed class PsxRaster
{
    public const int W = FrameBuffer.Width, H = FrameBuffer.Height;
    const float NearZ = 0.22f;

    // 4x4 Bayer threshold matrix (0..15) / 16 - 0.5
    static readonly float[] s_bayer =
    [
         0 / 16f - 0.5f,  8 / 16f - 0.5f,  2 / 16f - 0.5f, 10 / 16f - 0.5f,
        12 / 16f - 0.5f,  4 / 16f - 0.5f, 14 / 16f - 0.5f,  6 / 16f - 0.5f,
         3 / 16f - 0.5f, 11 / 16f - 0.5f,  1 / 16f - 0.5f,  9 / 16f - 0.5f,
        15 / 16f - 0.5f,  7 / 16f - 0.5f, 13 / 16f - 0.5f,  5 / 16f - 0.5f,
    ];

    float[] _zbuf = new float[W * H];
    int _w = W, _h = H;
    RgbaBuffer? _rgba;
    Vector3 _camPos;
    Vector3 _right, _up, _forward;
    float _focal;

    public Vector3 SunDir { get; set; } = Vector3.Normalize(new Vector3(0.45f, 0.8f, 0.38f));
    public float Ambient { get; set; } = 0.16f;
    public float FogStart { get; set; } = 5.5f;
    public float FogEnd { get; set; } = 19.0f;
    public bool Wireframe { get; set; }
    public bool VertexSnap { get; set; } = true;
    public bool TexturesEnabled { get; set; } = true;
    public int TrianglesDrawn { get; private set; }

    public void Begin(FrameBuffer fb, Vector3 camPos, float yaw, float pitch = 0f, float fovY = 1.05f, byte skyShade = 0, RgbaBuffer? rgba = null)
    {
        _rgba = rgba;
        _w = rgba?.Width ?? W;
        _h = rgba?.Height ?? H;
        if (_zbuf.Length != _w * _h) _zbuf = new float[_w * _h];
        if (rgba is not null) rgba.Clear(5, 5, 8);
        else fb.Clear(skyShade);
        Array.Fill(_zbuf, float.PositiveInfinity);
        TrianglesDrawn = 0;

        _camPos = camPos;
        float cy = MathF.Cos(yaw), sy = MathF.Sin(yaw);
        float cp = MathF.Cos(pitch), sp = MathF.Sin(pitch);
        _forward = new Vector3(sy * cp, sp, cy * cp);
        _right = new Vector3(cy, 0f, -sy);
        _up = Vector3.Cross(_forward, _right);
        _focal = (_h * 0.5f) / MathF.Tan(fovY * 0.5f);
    }

    Vector3 ToView(Vector3 world)
    {
        var d = world - _camPos;
        return new Vector3(Vector3.Dot(d, _right), Vector3.Dot(d, _up), Vector3.Dot(d, _forward));
    }

    float ShadeVertex(Vector3 normal, float albedo, float emissive, float viewZ)
    {
        float ndl = MathF.Max(0f, Vector3.Dot(normal, SunDir));
        float lit = Math.Clamp(albedo * (Ambient + (1f - Ambient) * ndl) + emissive, 0f, 1f);
        if (emissive < 0.75f)
        {
            float fog = Math.Clamp((viewZ - FogStart) / MathF.Max(0.1f, FogEnd - FogStart), 0f, 1f);
            lit *= 1f - fog * 0.92f;
        }
        return lit;
    }

    /// <summary>Draw a single triangle (CCW front-facing in world space) with Gouraud shading, optional PSX affine texture, and near-plane clipping.</summary>
    public void Triangle(FrameBuffer fb, in Vertex3D a, in Vertex3D b, in Vertex3D c, PsxTexture? tex = null, bool doubleSided = false)
    {
        var va = ToView(a.Pos);
        var vb = ToView(b.Pos);
        var vc = ToView(c.Pos);

        // Quick reject if all behind near plane or beyond far fog
        if (va.Z < NearZ && vb.Z < NearZ && vc.Z < NearZ) return;
        if (va.Z > FogEnd + 2f && vb.Z > FogEnd + 2f && vc.Z > FogEnd + 2f) return;

        float la = ShadeVertex(a.Normal, a.Albedo, a.Emissive, MathF.Max(NearZ, va.Z));
        float lb = ShadeVertex(b.Normal, b.Albedo, b.Emissive, MathF.Max(NearZ, vb.Z));
        float lc = ShadeVertex(c.Normal, c.Albedo, c.Emissive, MathF.Max(NearZ, vc.Z));

        // Clip against z = NearZ (produces 0, 1, or 2 triangles)
        Span<Vector3> pts = stackalloc Vector3[4];
        Span<float> lits = stackalloc float[4];
        Span<Vector2> uvs = stackalloc Vector2[4];
        int n = ClipNear(va, la, a.Uv, vb, lb, b.Uv, vc, lc, c.Uv, pts, lits, uvs);
        if (n < 3) return;

        var activeTex = TexturesEnabled ? tex : null;
        RasterProjected(fb, pts[0], lits[0], uvs[0], pts[1], lits[1], uvs[1], pts[2], lits[2], uvs[2], a.Ramp, activeTex, doubleSided);
        if (n == 4)
            RasterProjected(fb, pts[0], lits[0], uvs[0], pts[2], lits[2], uvs[2], pts[3], lits[3], uvs[3], a.Ramp, activeTex, doubleSided);
    }

    /// <summary>Draw a flat-shaded quad (a-b-c-d CCW) sharing its geometric normal and optional affine texture.</summary>
    public void Quad(FrameBuffer fb, Vector3 a, Vector3 b, Vector3 c, Vector3 d, float albedo = 0.85f, float emissive = 0f, MatRamp ramp = MatRamp.Stone, PsxTexture? tex = null, float uvScale = 1f, bool doubleSided = false)
    {
        var n = Vector3.Cross(b - a, c - a);
        float len = n.Length();
        if (len < 1e-6f) return;
        n /= len;
        var va = new Vertex3D(a, n, albedo, emissive, ramp, new Vector2(0, 0));
        var vb = new Vertex3D(b, n, albedo, emissive, ramp, new Vector2(uvScale, 0));
        var vc = new Vertex3D(c, n, albedo, emissive, ramp, new Vector2(uvScale, uvScale));
        var vd = new Vertex3D(d, n, albedo, emissive, ramp, new Vector2(0, uvScale));
        Triangle(fb, va, vb, vc, tex, doubleSided);
        Triangle(fb, va, vc, vd, tex, doubleSided);
    }

    /// <summary>Draw an axis-aligned box (centre, half-extents) with flat shaded faces.</summary>
    public void Box(FrameBuffer fb, Vector3 c, Vector3 h, float albedo = 0.85f, float emissive = 0f, MatRamp ramp = MatRamp.Stone, PsxTexture? tex = null)
    {
        float x0 = c.X - h.X, x1 = c.X + h.X;
        float y0 = c.Y - h.Y, y1 = c.Y + h.Y;
        float z0 = c.Z - h.Z, z1 = c.Z + h.Z;
        var p000 = new Vector3(x0, y0, z0); var p100 = new Vector3(x1, y0, z0);
        var p010 = new Vector3(x0, y1, z0); var p110 = new Vector3(x1, y1, z0);
        var p001 = new Vector3(x0, y0, z1); var p101 = new Vector3(x1, y0, z1);
        var p011 = new Vector3(x0, y1, z1); var p111 = new Vector3(x1, y1, z1);

        // +Z, -Z, +X, -X, +Y, -Y (CCW viewed from outside)
        Quad(fb, p101, p001, p011, p111, albedo, emissive, ramp, tex);
        Quad(fb, p000, p100, p110, p010, albedo, emissive, ramp, tex);
        Quad(fb, p100, p101, p111, p110, albedo, emissive, ramp, tex);
        Quad(fb, p001, p000, p010, p011, albedo, emissive, ramp, tex);
        Quad(fb, p010, p110, p111, p011, albedo, emissive, ramp, tex);
        Quad(fb, p001, p101, p100, p000, albedo, emissive, ramp, tex);
    }

    /// <summary>Draw a yaw-rotated box (centre, half-extents, yaw radians around +Y) for articulated PSX-3D figures.</summary>
    public void OrientedBox(FrameBuffer fb, Vector3 c, Vector3 h, float yaw, float albedo = 0.85f, float emissive = 0f, MatRamp ramp = MatRamp.Stone, PsxTexture? tex = null)
    {
        float cy = MathF.Cos(yaw), sy = MathF.Sin(yaw);
        var rx = new Vector3(cy, 0f, -sy) * h.X;
        var ry = new Vector3(0f, h.Y, 0f);
        var rz = new Vector3(sy, 0f, cy) * h.Z;
        BoxBasis(fb, c, rx, ry, rz, albedo, emissive, ramp, tex);
    }

    /// <summary>Draw a solid 3D bone/strut box connecting world point <paramref name="a"/> to <paramref name="b"/>.</summary>
    public void Limb(FrameBuffer fb, Vector3 a, Vector3 b, float radius, float albedo = 0.82f, float emissive = 0f, MatRamp ramp = MatRamp.Steel)
    {
        var d = b - a;
        float len = d.Length();
        if (len < 1e-4f) return;
        var dir = d / len;
        var up = MathF.Abs(dir.Y) > 0.92f ? Vector3.UnitX : Vector3.UnitY;
        var side = Vector3.Normalize(Vector3.Cross(up, dir)) * radius;
        var ortho = Vector3.Cross(dir, side);
        BoxBasis(fb, (a + b) * 0.5f, side, ortho, d * 0.5f, albedo, emissive, ramp, null);
    }

    void BoxBasis(FrameBuffer fb, Vector3 c, Vector3 rx, Vector3 ry, Vector3 rz, float albedo, float emissive, MatRamp ramp, PsxTexture? tex)
    {
        var p000 = c - rx - ry - rz; var p100 = c + rx - ry - rz;
        var p010 = c - rx + ry - rz; var p110 = c + rx + ry - rz;
        var p001 = c - rx - ry + rz; var p101 = c + rx - ry + rz;
        var p011 = c - rx + ry + rz; var p111 = c + rx + ry + rz;

        Quad(fb, p101, p001, p011, p111, albedo, emissive, ramp, tex);
        Quad(fb, p000, p100, p110, p010, albedo, emissive, ramp, tex);
        Quad(fb, p100, p101, p111, p110, albedo, emissive, ramp, tex);
        Quad(fb, p001, p000, p010, p011, albedo, emissive, ramp, tex);
        Quad(fb, p010, p110, p111, p011, albedo, emissive, ramp, tex);
        Quad(fb, p001, p101, p100, p000, albedo, emissive, ramp, tex);
    }

    /// <summary>Draw a rotated spinning octahedron (AI Core / beacon).</summary>
    public void Octahedron(FrameBuffer fb, Vector3 c, float r, float angle, float albedo = 1f, float emissive = 0.65f, MatRamp ramp = MatRamp.Cyan)
    {
        float ca = MathF.Cos(angle), sa = MathF.Sin(angle);
        var top = c + new Vector3(0, r * 1.35f, 0);
        var bot = c + new Vector3(0, -r * 1.35f, 0);
        var e0 = c + new Vector3(ca * r, 0, sa * r);
        var e1 = c + new Vector3(-sa * r, 0, ca * r);
        var e2 = c + new Vector3(-ca * r, 0, -sa * r);
        var e3 = c + new Vector3(sa * r, 0, -ca * r);

        FlatTri(fb, e0, e1, top, albedo, emissive, ramp);
        FlatTri(fb, e1, e2, top, albedo, emissive, ramp);
        FlatTri(fb, e2, e3, top, albedo, emissive, ramp);
        FlatTri(fb, e3, e0, top, albedo, emissive, ramp);
        FlatTri(fb, e1, e0, bot, albedo * 0.8f, emissive * 0.8f, ramp);
        FlatTri(fb, e2, e1, bot, albedo * 0.8f, emissive * 0.8f, ramp);
        FlatTri(fb, e3, e2, bot, albedo * 0.8f, emissive * 0.8f, ramp);
        FlatTri(fb, e0, e3, bot, albedo * 0.8f, emissive * 0.8f, ramp);
    }

    public void FlatTri(FrameBuffer fb, Vector3 a, Vector3 b, Vector3 c, float albedo = 0.9f, float emissive = 0f, MatRamp ramp = MatRamp.Stone, bool doubleSided = false)
    {
        var n = Vector3.Cross(b - a, c - a);
        float len = n.Length();
        if (len < 1e-6f) return;
        n /= len;
        Triangle(fb, new(a, n, albedo, emissive, ramp), new(b, n, albedo, emissive, ramp), new(c, n, albedo, emissive, ramp), null, doubleSided);
    }

    static int ClipNear(Vector3 v0, float l0, Vector2 uv0, Vector3 v1, float l1, Vector2 uv1, Vector3 v2, float l2, Vector2 uv2,
        Span<Vector3> outP, Span<float> outL, Span<Vector2> outUv)
    {
        Span<Vector3> inp = [v0, v1, v2];
        Span<float> inl = [l0, l1, l2];
        Span<Vector2> inu = [uv0, uv1, uv2];
        int count = 0;
        for (int i = 0; i < 3; i++)
        {
            int j = (i + 1) % 3;
            var a = inp[i]; var b = inp[j];
            float la = inl[i], lb = inl[j];
            var ua = inu[i]; var ub = inu[j];
            bool aIn = a.Z >= NearZ, bIn = b.Z >= NearZ;
            if (aIn)
            {
                outP[count] = a;
                outL[count] = la;
                outUv[count] = ua;
                count++;
            }
            if (aIn != bIn)
            {
                float t = (NearZ - a.Z) / (b.Z - a.Z);
                outP[count] = Vector3.Lerp(a, b, t);
                outL[count] = la + (lb - la) * t;
                outUv[count] = Vector2.Lerp(ua, ub, t);
                count++;
            }
        }
        return count;
    }

    /// <summary>Where a world point lands on the current frame (pixels), and its distance along the view; false when it is behind the camera. For labels and icons drawn over the picture.</summary>
    public bool ProjectPoint(Vector3 world, out float sx, out float sy, out float depth)
    {
        var v = ToView(world);
        depth = v.Z;
        sx = sy = 0f;
        if (v.Z < NearZ) return false;
        float invZ = _focal / v.Z;
        sx = _w * 0.5f + v.X * invZ;
        sy = _h * 0.5f - v.Y * invZ;
        return true;
    }

    Vector2 Project(Vector3 v)
    {
        float invZ = _focal / v.Z;
        float sx = _w * 0.5f + v.X * invZ;
        float sy = _h * 0.5f - v.Y * invZ;
        if (VertexSnap) { sx = MathF.Round(sx); sy = MathF.Round(sy); }
        return new Vector2(sx, sy);
    }

    /// <summary>True 15-bit PSX RGB555 shading with 4x4 Bayer dithering for 320x230 PostTexture output.</summary>
    static void ShadeRgb555(float lit, float dither, MatRamp ramp, out byte r, out byte g, out byte b)
    {
        float t = Math.Clamp(lit, 0f, 1f);
        float rf, gf, bf;
        switch (ramp)
        {
            case MatRamp.Stone:   rf = 0.04f + t * 0.88f; gf = 0.03f + t * 0.72f; bf = 0.03f + t * 0.48f; break;
            case MatRamp.Steel:   rf = 0.03f + t * 0.75f; gf = 0.04f + t * 0.80f; bf = 0.05f + t * 0.84f; break;
            case MatRamp.Cyan:    rf = 0.04f + t * 0.76f; gf = 0.14f + t * 0.86f; bf = 0.18f + t * 0.82f; break;
            case MatRamp.Crimson: rf = 0.12f + t * 0.88f; gf = 0.03f + t * 0.55f * t; bf = 0.03f + t * 0.22f * t; break;
            default:              rf = gf = bf = t; break;
        }
        // 5-bit per channel (32 levels) with ordered Bayer dither = authentic PlayStation 1 RGB555
        float d = dither * (1f / 31f);
        r = (byte)(Math.Clamp((int)MathF.Floor((rf + d) * 31f + 0.5f), 0, 31) << 3);
        g = (byte)(Math.Clamp((int)MathF.Floor((gf + d) * 31f + 0.5f), 0, 31) << 3);
        b = (byte)(Math.Clamp((int)MathF.Floor((bf + d) * 31f + 0.5f), 0, 31) << 3);
    }

    static byte Quantize(float lit, float dither, MatRamp ramp, bool colorMode)
    {
        if (!colorMode)
            return (byte)Math.Clamp((int)MathF.Floor(lit * 15f + 0.5f + dither), 0, 15);
        // 16-color Kenshi-PSX palette: 0 void, 1..4 stone/rust, 5..8 steel/slate, 9..11 cyan core, 12..14 crimson eye, 15 white highlight
        if (lit + dither * 0.08f < 0.06f) return 0;
        return ramp switch
        {
            MatRamp.Stone => (byte)(1 + Math.Clamp((int)MathF.Floor(lit * 3.2f + dither), 0, 3)),
            MatRamp.Steel => (byte)(5 + Math.Clamp((int)MathF.Floor(lit * 3.2f + dither), 0, 3)),
            MatRamp.Cyan => lit > 0.96f ? (byte)15 : (byte)(9 + Math.Clamp((int)MathF.Floor(lit * 2.4f + dither), 0, 2)),
            MatRamp.Crimson => lit > 0.97f ? (byte)15 : (byte)(12 + Math.Clamp((int)MathF.Floor(lit * 2.4f + dither), 0, 2)),
            _ => 1,
        };
    }

    void RasterProjected(FrameBuffer fb, Vector3 va, float la, Vector2 ua, Vector3 vb, float lb, Vector2 ub, Vector3 vc, float lc, Vector2 uc,
        MatRamp ramp, PsxTexture? tex, bool doubleSided)
    {
        var p0 = Project(va);
        var p1 = Project(vb);
        var p2 = Project(vc);

        float area = Edge(p0, p1, p2);
        if (MathF.Abs(area) < 0.25f) return;
        if (area < 0f)
        {
            if (!doubleSided) return;
            (p1, p2) = (p2, p1);
            (vb, vc) = (vc, vb);
            (lb, lc) = (lc, lb);
            (ub, uc) = (uc, ub);
            area = -area;
        }

        int minX = Math.Clamp((int)MathF.Floor(MathF.Min(p0.X, MathF.Min(p1.X, p2.X))), 0, _w - 1);
        int maxX = Math.Clamp((int)MathF.Ceiling(MathF.Max(p0.X, MathF.Max(p1.X, p2.X))), 0, _w - 1);
        int minY = Math.Clamp((int)MathF.Floor(MathF.Min(p0.Y, MathF.Min(p1.Y, p2.Y))), 0, _h - 1);
        int maxY = Math.Clamp((int)MathF.Ceiling(MathF.Max(p0.Y, MathF.Max(p1.Y, p2.Y))), 0, _h - 1);
        if (minX > maxX || minY > maxY) return;

        TrianglesDrawn++;
        bool color = fb.ColorMode;
        if (Wireframe)
        {
            byte shade = Quantize(Math.Clamp((la + lb + lc) / 3f, 0.25f, 1f), 0f, ramp, color);
            Line(fb, (int)p0.X, (int)p0.Y, va.Z, (int)p1.X, (int)p1.Y, vb.Z, shade, ramp);
            Line(fb, (int)p1.X, (int)p1.Y, vb.Z, (int)p2.X, (int)p2.Y, vc.Z, shade, ramp);
            Line(fb, (int)p2.X, (int)p2.Y, vc.Z, (int)p0.X, (int)p0.Y, va.Z, shade, ramp);
            return;
        }

        float invArea = 1f / area;
        float iz0 = 1f / va.Z, iz1 = 1f / vb.Z, iz2 = 1f / vc.Z;
        var rgba = _rgba;
        for (int y = minY; y <= maxY; y++)
        {
            float py = y + 0.5f;
            int rowOff = y * _w;
            int bayerRow = (y & 3) << 2;
            for (int x = minX; x <= maxX; x++)
            {
                var p = new Vector2(x + 0.5f, py);
                float w0 = Edge(p1, p2, p);
                float w1 = Edge(p2, p0, p);
                float w2 = Edge(p0, p1, p);
                if (w0 < 0f || w1 < 0f || w2 < 0f) continue;

                w0 *= invArea; w1 *= invArea; w2 *= invArea;
                float iz = w0 * iz0 + w1 * iz1 + w2 * iz2;
                float z = 1f / iz;
                int idx = rowOff + x;
                if (z >= _zbuf[idx]) continue;
                _zbuf[idx] = z;

                float lit = w0 * la + w1 * lb + w2 * lc;
                if (tex is not null)
                {
                    // True PSX affine texture mapping: linear screen-space UV interpolation (no 1/z perspective divide)
                    float u = w0 * ua.X + w1 * ub.X + w2 * uc.X;
                    float v = w0 * ua.Y + w1 * ub.Y + w2 * uc.Y;
                    lit *= tex.Sample(u, v);
                }
                float dither = s_bayer[bayerRow + (x & 3)];
                if (rgba is not null)
                {
                    ShadeRgb555(lit, dither, ramp, out byte r, out byte g, out byte b);
                    rgba.SetPixel(x, y, r, g, b);
                }
                else
                {
                    fb[x, y] = Quantize(lit, dither, ramp, color);
                }
            }
        }
    }

    static float Edge(Vector2 a, Vector2 b, Vector2 c) => (c.X - a.X) * (b.Y - a.Y) - (c.Y - a.Y) * (b.X - a.X);

    void Line(FrameBuffer fb, int x0, int y0, float z0, int x1, int y1, float z1, byte shade, MatRamp ramp)
    {
        int dx = Math.Abs(x1 - x0), sx = x0 < x1 ? 1 : -1;
        int dy = -Math.Abs(y1 - y0), sy = y0 < y1 ? 1 : -1;
        int err = dx + dy;
        int steps = Math.Max(dx, -dy);
        int step = 0;
        var rgba = _rgba;
        ShadeRgb555(0.85f, 0f, ramp, out byte lr, out byte lg, out byte lb);
        while (true)
        {
            if ((uint)x0 < (uint)_w && (uint)y0 < (uint)_h)
            {
                float t = steps > 0 ? (float)step / steps : 0f;
                float z = z0 + (z1 - z0) * t - 0.05f;
                int idx = y0 * _w + x0;
                if (z < _zbuf[idx])
                {
                    _zbuf[idx] = z;
                    if (rgba is not null) rgba.SetPixel(x0, y0, lr, lg, lb);
                    else fb[x0, y0] = shade;
                }
            }
            if (x0 == x1 && y0 == y1) break;
            int e2 = 2 * err;
            if (e2 >= dy) { err += dy; x0 += sx; }
            if (e2 <= dx) { err += dx; y0 += sy; }
            step++;
        }
    }
}
