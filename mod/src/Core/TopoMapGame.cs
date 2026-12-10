// PZA's NarkOS: 3D Holographic Terrain & Voxel Map ('map' / 'topo') — samples live Kenshi heightmap onto the 320x230 PSX CRT.
// Author: PZA. Licence: GPLv3 or later. Game-free: compiles cleanly in offline checks and fuzz harnesses.
using System.Numerics;

namespace PZA.NarkOS.Core;

public readonly record struct TopoBeacon(string Name, Vector2 WorldXz, bool IsLab);

public sealed class TopoMapGame : IRealtimeSession
{
    const int GridN = 20; // 20x20 heightfield (400 voxels or 722 tris — silky smooth in software PSX raster)
    static readonly float[] s_spans = [600f, 1500f, 3500f];

    readonly FrameBuffer _fb = new();
    readonly RgbaBuffer? _rgba = RgbaBuffer.Enabled ? new(320, 230) : null;
    readonly PsxRaster _raster = new() { FogStart = 8.5f, FogEnd = 22f };

    readonly Func<Vector2> _getCenter;
    readonly Func<float, float, float?> _sampleHeight;
    readonly Func<IReadOnlyList<TopoBeacon>> _getBeacons;

    readonly float[,] _heights = new float[GridN, GridN];
    readonly List<TopoBeacon> _beacons = [];
    Vector2 _centerXz;
    float _centerY;
    float _minH, _maxH;
    bool _liveTerrain;

    int _spanIdx = 1; // default ±1500
    int _renderMode;  // 0 = VOXEL, 1 = MESH, 2 = WIRE
    float _yaw = 0.65f;
    float _pitch = 0.52f;
    float _dist = 9.2f;
    bool _autoOrbit = true;
    bool _large = true;
    bool _done;
    double _time;
    string _banner = "";
    double _bannerTimer;

    public TopoMapGame(
        Func<Vector2>? getCenter = null,
        Func<float, float, float?>? sampleHeight = null,
        Func<IReadOnlyList<TopoBeacon>>? getBeacons = null)
    {
        _getCenter = getCenter ?? (() => Vector2.Zero);
        _sampleHeight = sampleHeight ?? ((_, _) => null);
        _getBeacons = getBeacons ?? (() => []);
        Resample();
        Render();
    }

    public int RenderMode => _renderMode;
    public float Span => s_spans[_spanIdx];
    public bool LiveTerrain => _liveTerrain;

    public string Prompt => "map> ";
    public bool Done => _done;
    public bool LargeScreen => _large;
    public FrameBuffer? Frame => _rgba is null ? _fb : null;
    public RgbaBuffer? RgbaFrame => _rgba;

    string ModeLabel => _renderMode switch { 0 => "VOXEL", 1 => "MESH", _ => "WIRE" };

    public string HudLine => _bannerTimer > 0 && _banner.Length > 0
        ? _banner
        : $" 3D HOLO-MAP [{ModeLabel}] ±{Span:0}m | V mode  ZX span  WASD/DRAG orbit  R scan  F size  Q quit";

    public IEnumerable<Line> Start() => [];
    public IEnumerable<Line> Input(string line) => [];
    public void Close() => _done = true;

    void Flash(string msg) { _banner = msg; _bannerTimer = 1.6; }

    public void Resample()
    {
        _centerXz = _getCenter();
        _beacons.Clear();
        try { _beacons.AddRange(_getBeacons()); }
        catch (Exception e) when (e is not OutOfMemoryException) { }

        float span = s_spans[_spanIdx];
        int liveHits = 0;
        float minH = float.MaxValue, maxH = float.MinValue;

        for (int gz = 0; gz < GridN; gz++)
        {
            float nz = (gz / (float)(GridN - 1)) * 2f - 1f;
            float wz = _centerXz.Y + nz * span;
            for (int gx = 0; gx < GridN; gx++)
            {
                float nx = (gx / (float)(GridN - 1)) * 2f - 1f;
                float wx = _centerXz.X + nx * span;
                float? sampled = null;
                try { sampled = _sampleHeight(wx, wz); }
                catch (Exception e) when (e is not OutOfMemoryException) { }

                float h;
                if (sampled is { } sy && float.IsFinite(sy))
                {
                    h = sy;
                    liveHits++;
                }
                else
                {
                    // Clean procedural Kenshi ridge/basin fallback when offline or outside loaded terrain
                    h = 18f
                        + MathF.Sin(nx * 2.7f + 0.4f) * MathF.Cos(nz * 2.3f) * 34f
                        + MathF.Sin((nx + nz) * 4.2f) * 14f
                        + MathF.Max(0f, 1f - (nx * nx + nz * nz)) * 22f;
                }
                _heights[gx, gz] = h;
                if (h < minH) minH = h;
                if (h > maxH) maxH = h;
            }
        }

        _liveTerrain = liveHits > (GridN * GridN) / 4;
        _minH = minH;
        _maxH = MathF.Max(minH + 10f, maxH);
        _centerY = _heights[GridN / 2, GridN / 2];
    }

    public bool OnKey(char key)
    {
        switch (char.ToLowerInvariant(key))
        {
            case 'q': _done = true; return true;
            case 'v':
                _renderMode = (_renderMode + 1) % 3;
                Flash($" MODE: {ModeLabel}");
                break;
            case 'o' or ' ':
                _autoOrbit = !_autoOrbit;
                Flash(_autoOrbit ? " AUTO-ORBIT: ON" : " AUTO-ORBIT: OFF");
                break;
            case 'a': _autoOrbit = false; _yaw -= 0.18f; break;
            case 'd': _autoOrbit = false; _yaw += 0.18f; break;
            case 'w': _pitch = Math.Clamp(_pitch + 0.08f, 0.20f, 1.15f); break;
            case 's': _pitch = Math.Clamp(_pitch - 0.08f, 0.20f, 1.15f); break;
            case 'z':
                if (_spanIdx > 0) { _spanIdx--; Resample(); Flash($" SCAN RADIUS: ±{Span:0}m"); }
                break;
            case 'x':
                if (_spanIdx < s_spans.Length - 1) { _spanIdx++; Resample(); Flash($" SCAN RADIUS: ±{Span:0}m"); }
                break;
            case 'r':
                Resample();
                Flash($" RESAMPLED AT ({_centerXz.X:0}, {_centerXz.Y:0}) ALT {_centerY:0}m");
                break;
            case 'f':
                _large = !_large;
                Flash(_large ? " CRT: LARGE (85%)" : " CRT: COMPACT BEZEL");
                break;
        }
        Render();
        return false;
    }

    public void OnMouseMove(float dx, float dy, bool dragging)
    {
        if (_done || !dragging) return;
        _autoOrbit = false;
        _yaw += dx * 3.2f;
        _pitch = Math.Clamp(_pitch + dy * 2.0f, 0.20f, 1.15f);
        Render();
    }

    public void OnMouseClick(float nx, float ny)
    {
        if (_done) return;
        _autoOrbit = !_autoOrbit;
        Flash(_autoOrbit ? " AUTO-ORBIT: ON" : " AUTO-ORBIT: OFF (DRAG TO ORBIT)");
    }

    public void Tick(double dt)
    {
        if (_done || !double.IsFinite(dt) || dt <= 0) return;
        float fdt = (float)Math.Min(dt, 0.05);
        _time += fdt;
        if (_bannerTimer > 0) _bannerTimer = Math.Max(0, _bannerTimer - fdt);
        if (_autoOrbit) _yaw += fdt * 0.42f;
        Render();
    }

    float NormH(int gx, int gz) => (_heights[gx, gz] - _minH) / (_maxH - _minH);

    static MatRamp RampFor(float nh) =>
        nh < 0.16f ? MatRamp.Cyan :
        nh < 0.58f ? MatRamp.Stone :
        nh < 0.84f ? MatRamp.Steel : MatRamp.Cyan;

    public void Render()
    {
        _raster.Wireframe = (_renderMode == 2);
        _raster.TexturesEnabled = false;
        _raster.VertexSnap = true;

        float cosY = MathF.Cos(_yaw), sinY = MathF.Sin(_yaw);
        Vector3 Rot(Vector3 p) => new(p.X * cosY - p.Z * sinY, p.Y, p.X * sinY + p.Z * cosY);

        var camPos = new Vector3(0f, MathF.Sin(_pitch) * _dist + 1.2f, -MathF.Cos(_pitch) * _dist);
        _raster.Begin(_fb, camPos, yaw: 0f, pitch: -_pitch * 0.85f, fovY: 0.92f, skyShade: 0, rgba: _rgba);

        const float worldSize = 7.4f;
        const float heightScale = 2.6f;
        float cell = worldSize / (GridN - 1);
        float half = worldSize * 0.5f;

        // Glowing holographic pedestal frame under terrain
        _raster.Box(_fb, new Vector3(0, -0.22f, 0), new Vector3(half + 0.18f, 0.06f, half + 0.18f), albedo: 0.35f, emissive: 0.18f, ramp: MatRamp.Cyan);

        if (_renderMode == 0)
        {
            // VOXEL HOLOGRAM: stepped 3D columns
            float hx = cell * 0.46f;
            for (int gz = 0; gz < GridN; gz++)
            {
                float lz = gz * cell - half;
                for (int gx = 0; gx < GridN; gx++)
                {
                    float lx = gx * cell - half;
                    float nh = NormH(gx, gz);
                    float colH = MathF.Max(0.10f, nh * heightScale);
                    var center = Rot(new Vector3(lx, colH * 0.5f, lz));
                    float em = nh > 0.84f ? 0.45f : nh < 0.16f ? 0.30f : 0.08f;
                    _raster.Box(_fb, center, new Vector3(hx, colH * 0.5f, hx), albedo: 0.55f + nh * 0.45f, emissive: em, ramp: RampFor(nh));
                }
            }
        }
        else
        {
            // SHADED TOPO MESH or HOLOGRAPHIC WIREFRAME
            for (int gz = 0; gz < GridN - 1; gz++)
            {
                float z0 = gz * cell - half, z1 = (gz + 1) * cell - half;
                for (int gx = 0; gx < GridN - 1; gx++)
                {
                    float x0 = gx * cell - half, x1 = (gx + 1) * cell - half;
                    float h00 = NormH(gx, gz), h10 = NormH(gx + 1, gz), h01 = NormH(gx, gz + 1), h11 = NormH(gx + 1, gz + 1);
                    var p00 = Rot(new Vector3(x0, h00 * heightScale, z0));
                    var p10 = Rot(new Vector3(x1, h10 * heightScale, z0));
                    var p01 = Rot(new Vector3(x0, h01 * heightScale, z1));
                    var p11 = Rot(new Vector3(x1, h11 * heightScale, z1));
                    float avg = (h00 + h10 + h01 + h11) * 0.25f;
                    var ramp = _renderMode == 2 ? MatRamp.Cyan : RampFor(avg);
                    float em = _renderMode == 2 ? 0.80f : (avg < 0.16f ? 0.30f : 0.10f);
                    _raster.FlatTri(_fb, p00, p01, p10, albedo: 0.65f + avg * 0.35f, emissive: em, ramp: ramp, doubleSided: true);
                    _raster.FlatTri(_fb, p10, p01, p11, albedo: 0.65f + avg * 0.35f, emissive: em, ramp: ramp, doubleSided: true);
                }
            }
        }

        // Player / Zeppelin / Terminal pulsing center beacon
        float cy = NormH(GridN / 2, GridN / 2) * heightScale;
        float pulse = 0.75f + MathF.Sin((float)_time * 5f) * 0.25f;
        _raster.Box(_fb, new Vector3(0, cy + 0.75f, 0), new Vector3(0.06f, 0.75f, 0.06f), albedo: 1f, emissive: pulse, ramp: MatRamp.Cyan);
        _raster.Octahedron(_fb, new Vector3(0, cy + 1.65f + MathF.Sin((float)_time * 3f) * 0.12f, 0), 0.24f, (float)_time * 2.4f, albedo: 1f, emissive: 0.95f, ramp: MatRamp.Cyan);

        // Nearby Landmarks / Labs / Terminals as glowing crimson/amber vertical beacons
        float span = s_spans[_spanIdx];
        foreach (var b in _beacons)
        {
            float nx = (b.WorldXz.X - _centerXz.X) / span;
            float nz = (b.WorldXz.Y - _centerXz.Y) / span;
            if (MathF.Abs(nx) > 0.95f || MathF.Abs(nz) > 0.95f) continue;
            int gx = Math.Clamp((int)((nx * 0.5f + 0.5f) * (GridN - 1)), 0, GridN - 1);
            int gz = Math.Clamp((int)((nz * 0.5f + 0.5f) * (GridN - 1)), 0, GridN - 1);
            float by = NormH(gx, gz) * heightScale;
            var bp = Rot(new Vector3(nx * half, by + 0.55f, nz * half));
            _raster.Box(_fb, bp, new Vector3(0.07f, 0.55f, 0.07f), albedo: 1f, emissive: 0.9f, ramp: b.IsLab ? MatRamp.Crimson : MatRamp.Stone);
        }

        // Crisp HUD overlay directly onto the 320x230 RGBA8 framebuffer
        if (_rgba is not null)
        {
            UltimaAtlas.FillRect(_rgba, 0, 0, 320, 14, 8, 16, 20);
            UltimaAtlas.DrawText(_rgba, 4, 3, $"HOLO-TOPO [{ModeLabel}] {(_liveTerrain ? "LIVE" : "SIM")}  ±{Span:0}m  ALT {_centerY:0}m", 110, 235, 225);
            UltimaAtlas.FillRect(_rgba, 0, 214, 320, 16, 8, 14, 18);
            UltimaAtlas.DrawText(_rgba, 4, 218, $"POS ({_centerXz.X:0},{_centerXz.Y:0})  [V] MODE  [ZX] SPAN  [R] SCAN  [Q] QUIT", 170, 215, 185);
            _rgba.Commit();
        }
        else
        {
            _fb.Commit();
        }
    }
}
