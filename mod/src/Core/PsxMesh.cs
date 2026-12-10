// PZA's NarkOS: Wavefront OBJ mesh loader for PsxRaster, game-free. Author: PZA. Licence: GPLv3 or later.
// Supports v, vt, vn, f (v, v/vt, v//vn, v/vt/vn, negative relative indices, and fan triangulation for quads/N-gons).
// Missing normals are computed per face. Bounded (MaxVertices / MaxTriangles / MaxFileBytes) and never throws on malformed input.
using System.Globalization;
using System.Numerics;

namespace PZA.NarkOS.Core;

public readonly record struct PsxTri(
    Vector3 A, Vector3 B, Vector3 C,
    Vector3 Na, Vector3 Nb, Vector3 Nc,
    Vector2 UvA, Vector2 UvB, Vector2 UvC);

public sealed class PsxMesh
{
    public const int MaxVertices = 8192;
    public const int MaxTriangles = 8192;
    public const int MaxFileBytes = 2 * 1024 * 1024;
    public const int MaxName = 32;

    readonly PsxTri[] _tris;

    public string Name { get; }
    public IReadOnlyList<PsxTri> Triangles => _tris;
    public int TriangleCount => _tris.Length;
    public Vector3 BoundsMin { get; }
    public Vector3 BoundsMax { get; }
    public Vector3 Center => (BoundsMin + BoundsMax) * 0.5f;
    public float Radius { get; }

    public PsxMesh(string name, PsxTri[] tris)
    {
        Name = name.Length > MaxName ? name[..MaxName] : name;
        _tris = tris;
        if (tris.Length == 0)
        {
            BoundsMin = BoundsMax = Vector3.Zero;
            Radius = 1f;
            return;
        }
        var min = new Vector3(float.PositiveInfinity);
        var max = new Vector3(float.NegativeInfinity);
        foreach (var t in tris)
        {
            min = Vector3.Min(min, Vector3.Min(t.A, Vector3.Min(t.B, t.C)));
            max = Vector3.Max(max, Vector3.Max(t.A, Vector3.Max(t.B, t.C)));
        }
        BoundsMin = min;
        BoundsMax = max;
        var c = (min + max) * 0.5f;
        float r2 = 0f;
        foreach (var t in tris)
        {
            r2 = MathF.Max(r2, Vector3.DistanceSquared(c, t.A));
            r2 = MathF.Max(r2, Vector3.DistanceSquared(c, t.B));
            r2 = MathF.Max(r2, Vector3.DistanceSquared(c, t.C));
        }
        Radius = MathF.Max(1e-4f, MathF.Sqrt(r2));
    }

    /// <summary>Return a copy centred at the origin and scaled to fit a unit sphere (radius = 1).</summary>
    public PsxMesh Normalized()
    {
        if (_tris.Length == 0) return this;
        var c = Center;
        float inv = 1f / Radius;
        var norm = new PsxTri[_tris.Length];
        for (int i = 0; i < _tris.Length; i++)
        {
            var t = _tris[i];
            norm[i] = new PsxTri(
                (t.A - c) * inv, (t.B - c) * inv, (t.C - c) * inv,
                t.Na, t.Nb, t.Nc,
                t.UvA, t.UvB, t.UvC);
        }
        return new PsxMesh(Name, norm);
    }

    /// <summary>Draw this mesh through PsxRaster at world position with Y-axis rotation and uniform scale.</summary>
    public void Draw(PsxRaster raster, FrameBuffer fb, Vector3 pos, float yaw, float scale = 1f,
        float albedo = 0.92f, float emissive = 0f, MatRamp ramp = MatRamp.Steel, PsxTexture? tex = null, bool doubleSided = false)
    {
        float cy = MathF.Cos(yaw), sy = MathF.Sin(yaw);
        for (int i = 0; i < _tris.Length; i++)
        {
            var t = _tris[i];
            var pa = RotY(t.A * scale, cy, sy) + pos;
            var pb = RotY(t.B * scale, cy, sy) + pos;
            var pc = RotY(t.C * scale, cy, sy) + pos;
            var na = RotY(t.Na, cy, sy);
            var nb = RotY(t.Nb, cy, sy);
            var nc = RotY(t.Nc, cy, sy);
            raster.Triangle(fb,
                new Vertex3D(pa, na, albedo, emissive, ramp, t.UvA),
                new Vertex3D(pb, nb, albedo, emissive, ramp, t.UvB),
                new Vertex3D(pc, nc, albedo, emissive, ramp, t.UvC),
                tex, doubleSided);
        }
    }

    static Vector3 RotY(Vector3 v, float c, float s) => new(v.X * c + v.Z * s, v.Y, -v.X * s + v.Z * c);

    /// <summary>Parse a Wavefront .obj text string. Returns null on empty/invalid input; never throws.</summary>
    public static PsxMesh? ParseObj(string name, string? text)
    {
        if (string.IsNullOrEmpty(text) || text.Length > MaxFileBytes) return null;

        var pos = new List<Vector3>(256);
        var uvs = new List<Vector2>(256);
        var nrm = new List<Vector3>(256);
        var tris = new List<PsxTri>(256);
        var face = new List<(int V, int Vt, int Vn)>(8);

        int lineStart = 0;
        while (lineStart < text.Length)
        {
            int nl = text.IndexOf('\n', lineStart);
            int lineEnd = nl < 0 ? text.Length : nl;
            var span = text.AsSpan(lineStart, lineEnd - lineStart).Trim();
            lineStart = nl < 0 ? text.Length : nl + 1;

            if (span.Length < 3 || span[0] == '#') continue;

            if (span[0] == 'v' && span[1] == ' ')
            {
                if (pos.Count >= MaxVertices) continue;
                if (TryParse3(span[2..], out float x, out float y, out float z))
                    pos.Add(new Vector3(x, y, z));
            }
            else if (span[0] == 'v' && span[1] == 't' && span[2] == ' ')
            {
                if (uvs.Count >= MaxVertices) continue;
                if (TryParse2(span[3..], out float u, out float v))
                    uvs.Add(new Vector2(u, v));
            }
            else if (span[0] == 'v' && span[1] == 'n' && span[2] == ' ')
            {
                if (nrm.Count >= MaxVertices) continue;
                if (TryParse3(span[3..], out float nx, out float ny, out float nz))
                {
                    var n = new Vector3(nx, ny, nz);
                    float len = n.Length();
                    nrm.Add(len > 1e-6f ? n / len : Vector3.UnitY);
                }
            }
            else if (span[0] == 'f' && span[1] == ' ')
            {
                if (tris.Count >= MaxTriangles) continue;
                face.Clear();
                ParseFace(span[2..], pos.Count, uvs.Count, nrm.Count, face);
                if (face.Count < 3) continue;

                // Fan triangulation (works for triangles, quads, and convex N-gons)
                for (int k = 1; k + 1 < face.Count && tris.Count < MaxTriangles; k++)
                {
                    var f0 = face[0]; var f1 = face[k]; var f2 = face[k + 1];
                    var a = pos[f0.V]; var b = pos[f1.V]; var c = pos[f2.V];
                    Vector3 flat = Vector3.Cross(b - a, c - a);
                    float flen = flat.Length();
                    flat = flen > 1e-6f ? flat / flen : Vector3.UnitY;

                    var na = f0.Vn >= 0 ? nrm[f0.Vn] : flat;
                    var nb = f1.Vn >= 0 ? nrm[f1.Vn] : flat;
                    var nc = f2.Vn >= 0 ? nrm[f2.Vn] : flat;
                    var ua = f0.Vt >= 0 ? uvs[f0.Vt] : Vector2.Zero;
                    var ub = f1.Vt >= 0 ? uvs[f1.Vt] : Vector2.Zero;
                    var uc = f2.Vt >= 0 ? uvs[f2.Vt] : Vector2.Zero;
                    tris.Add(new PsxTri(a, b, c, na, nb, nc, ua, ub, uc));
                }
            }
        }

        return tris.Count > 0 ? new PsxMesh(name, tris.ToArray()) : null;
    }

    static bool TryParse2(ReadOnlySpan<char> s, out float a, out float b)
    {
        a = b = 0;
        if (!NextToken(ref s, out var t0) || !NextToken(ref s, out var t1)) return false;
        return float.TryParse(t0, NumberStyles.Float, CultureInfo.InvariantCulture, out a)
            && float.TryParse(t1, NumberStyles.Float, CultureInfo.InvariantCulture, out b)
            && float.IsFinite(a) && float.IsFinite(b);
    }

    static bool TryParse3(ReadOnlySpan<char> s, out float a, out float b, out float c)
    {
        a = b = c = 0;
        if (!NextToken(ref s, out var t0) || !NextToken(ref s, out var t1) || !NextToken(ref s, out var t2)) return false;
        return float.TryParse(t0, NumberStyles.Float, CultureInfo.InvariantCulture, out a)
            && float.TryParse(t1, NumberStyles.Float, CultureInfo.InvariantCulture, out b)
            && float.TryParse(t2, NumberStyles.Float, CultureInfo.InvariantCulture, out c)
            && float.IsFinite(a) && float.IsFinite(b) && float.IsFinite(c);
    }

    static bool NextToken(ref ReadOnlySpan<char> s, out ReadOnlySpan<char> tok)
    {
        int i = 0;
        while (i < s.Length && (s[i] == ' ' || s[i] == '\t')) i++;
        if (i >= s.Length) { tok = default; s = default; return false; }
        int j = i;
        while (j < s.Length && s[j] != ' ' && s[j] != '\t' && s[j] != '#') j++;
        if (j == i) { tok = default; s = default; return false; }
        tok = s[i..j];
        s = s[j..];
        return true;
    }

    static void ParseFace(ReadOnlySpan<char> s, int vCount, int vtCount, int vnCount, List<(int V, int Vt, int Vn)> dst)
    {
        while (NextToken(ref s, out var tok))
        {
            if (dst.Count >= 32) break;
            int s1 = tok.IndexOf('/');
            int vi = ResolveIndex(s1 < 0 ? tok : tok[..s1], vCount);
            if (vi < 0) return;   // malformed vertex index: reject face
            int vti = -1, vni = -1;
            if (s1 >= 0)
            {
                var rest = tok[(s1 + 1)..];
                int s2 = rest.IndexOf('/');
                vti = ResolveIndex(s2 < 0 ? rest : rest[..s2], vtCount);
                if (s2 >= 0) vni = ResolveIndex(rest[(s2 + 1)..], vnCount);
            }
            dst.Add((vi, vti, vni));
        }
    }

    static int ResolveIndex(ReadOnlySpan<char> s, int count)
    {
        if (s.IsEmpty || count <= 0) return -1;
        if (!int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out int idx) || idx == 0) return -1;
        int resolved = idx > 0 ? idx - 1 : count + idx;
        return (uint)resolved < (uint)count ? resolved : -1;
    }
}
