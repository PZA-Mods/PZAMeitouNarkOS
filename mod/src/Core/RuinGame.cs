// PZA's NarkOS: SECOND EMPIRE ARCHIVE (ruin) — playable PSX 3D dungeon explorer, game-free. Author: PZA. Licence: GPLv3 or later.
// Built on PsxRaster + FrameBuffer (160 x 115, 16 phosphor shades, 4x4 Bayer dither, PSX vertex snap, Z-buffer, depth fog).
// Launched from the shell via 'ruin' (or 'ruin demo' for an auto-orbiting tour). Controls: W/A/S/D move, J/L turn, F wireframe, V snap, Q quit.
using System.Numerics;

namespace PZA.NarkOS.Core;

public sealed class RuinGame : IRealtimeSession
{
    const float CellSize = 2.6f;
    const float WallHeight = 2.8f;
    const float EyeHeight = 1.15f;
    const float PlayerRadius = 0.48f;

    // 9x9 Second Empire Archive Vault: # wall, P pillar, C AI core, S spider patrol centre, @ start
    static readonly string[] s_map =
    [
        "#########",
        "#C..#..C#",
        "#.......#",
        "#.P...P.#",
        "##.....##",
        "#.P...P.#",
        "#...S...#",
        "#...@..C#",
        "#########",
    ];

    sealed class CoreItem(Vector3 pos)
    {
        public readonly Vector3 Pos = pos;
        public bool Taken;
    }

    readonly FrameBuffer _fb = new();
    readonly RgbaBuffer? _rgba = RgbaBuffer.Enabled ? new(320, 230) : null;
    readonly PsxRaster _raster = new();
    readonly PsxTexture _texBrick = PsxTexture.MakeBrick();
    readonly PsxTexture _texPlate = PsxTexture.MakePlate();
    readonly PsxTexture _texFloor = PsxTexture.MakeFlagstone();
    readonly List<CoreItem> _cores = [];
    readonly bool _demo;
    readonly string? _breachName;
    readonly Action<bool>? _onBreachEnd;
    double _breachTimer;
    bool _breachReported;

    Vector3 _pos;
    float _yaw;
    float _velFwd, _velStrafe, _velYaw;
    float _bobPhase;
    double _time;
    Vector3 _spiderCentre;
    bool _done;
    string _banner = "";
    double _bannerTimer;

    public RuinGame(bool demo = false)
    {
        _demo = demo;
        InitWorld();
        Render();
    }

    /// <summary>Timed cyberspace breach of a pinged Ancient Lab: recover all 3 AI Cores before ICE trace finishes.</summary>
    public RuinGame(string facilityName, double timeLimitSeconds, Action<bool> onComplete)
    {
        _breachName = facilityName;
        _breachTimer = Math.Max(10.0, timeLimitSeconds);
        _onBreachEnd = onComplete;
        InitWorld();
        Render();
    }

    void InitWorld()
    {
        _cores.Clear();
        _pos = CellCenter(4, 7);
        _yaw = MathF.PI;   // facing north (-Z) into the vault
        _spiderCentre = CellCenter(4, 6);
        for (int z = 0; z < s_map.Length; z++)
        {
            for (int x = 0; x < s_map[z].Length; x++)
            {
                char ch = s_map[z][x];
                if (ch == '@') _pos = CellCenter(x, z);
                else if (ch == 'C') _cores.Add(new CoreItem(CellCenter(x, z)));
                else if (ch == 'S') _spiderCentre = CellCenter(x, z);
            }
        }
    }

    static Vector3 CellCenter(int gx, int gz) => new((gx + 0.5f) * CellSize, EyeHeight, (gz + 0.5f) * CellSize);

    static bool IsSolid(int gx, int gz)
    {
        if (gz < 0 || gz >= s_map.Length || gx < 0 || gx >= s_map[gz].Length) return true;
        return s_map[gz][gx] == '#';
    }

    static bool IsPillar(int gx, int gz) =>
        gz >= 0 && gz < s_map.Length && gx >= 0 && gx < s_map[gz].Length && s_map[gz][gx] == 'P';

    bool Collides(float wx, float wz)
    {
        int minX = (int)MathF.Floor((wx - PlayerRadius) / CellSize);
        int maxX = (int)MathF.Floor((wx + PlayerRadius) / CellSize);
        int minZ = (int)MathF.Floor((wz - PlayerRadius) / CellSize);
        int maxZ = (int)MathF.Floor((wz + PlayerRadius) / CellSize);
        for (int gz = minZ; gz <= maxZ; gz++)
        {
            for (int gx = minX; gx <= maxX; gx++)
            {
                if (IsSolid(gx, gz)) return true;
                if (IsPillar(gx, gz))
                {
                    float cx = (gx + 0.5f) * CellSize, cz = (gz + 0.5f) * CellSize;
                    float half = 0.42f + PlayerRadius;
                    if (MathF.Abs(wx - cx) < half && MathF.Abs(wz - cz) < half) return true;
                }
            }
        }
        return false;
    }

    public string Prompt => "ruin> ";
    public bool Done => _done;
    public FrameBuffer? Frame => _done ? null : _fb;
    public RgbaBuffer? RgbaFrame => _done ? null : _rgba;

    public string HudLine
    {
        get
        {
            int got = _cores.Count(c => c.Taken);
            if (_bannerTimer > 0 && _banner.Length > 0) return _banner;
            if (_breachName is not null)
                return $" ICE {_breachTimer:0}s | CORES {got}/{_cores.Count} | WASD+Mouse | C {(_fb.ColorMode ? "mono" : "col")} Q abort";
            return $" CORES {got}/{_cores.Count} | WASD JL | C {(_fb.ColorMode ? "mono" : "col")} F wire Q quit | {_raster.TrianglesDrawn}tri";
        }
    }

    public IEnumerable<Line> Start() => _breachName is not null
        ? [new Line($"BREACHING {_breachName.ToUpperInvariant()} // ICE TRACE {_breachTimer:0}s", Ink.Bright)]
        : [new Line("SECOND EMPIRE ARCHIVE // SECTOR 04 (PSX-3D)", Ink.Bright)];

    public IEnumerable<Line> Input(string line)
    {
        foreach (char c in line ?? "")
        {
            if (OnKey(c)) { _done = true; break; }
        }
        return [];
    }

    public bool OnKey(char key)
    {
        switch (char.ToLowerInvariant(key))
        {
            case 'q': _done = true; return true;
            case 'w': _velFwd = Math.Clamp(_velFwd + 4.2f, -5f, 5.2f); break;
            case 's': _velFwd = Math.Clamp(_velFwd - 4.2f, -5.2f, 5f); break;
            case 'a': _velStrafe = Math.Clamp(_velStrafe - 3.6f, -4.5f, 4.5f); break;
            case 'd': _velStrafe = Math.Clamp(_velStrafe + 3.6f, -4.5f, 4.5f); break;
            case 'j' or ',': _velYaw = Math.Clamp(_velYaw - 2.6f, -3.5f, 3.5f); break;
            case 'l' or '.': _velYaw = Math.Clamp(_velYaw + 2.6f, -3.5f, 3.5f); break;
            case 'c':
                _fb.ColorMode = !_fb.ColorMode;
                if (_rgba is not null) _rgba.ColorMode = _fb.ColorMode;
                Flash(_fb.ColorMode ? " CRT: COLOR RGB SHADOW MASK" : " CRT: PHOSPHOR MONOCHROME");
                Render();
                break;
            case 'f':
                _raster.Wireframe = !_raster.Wireframe;
                Flash(_raster.Wireframe ? " MODE: WIREFRAME DIAGNOSTIC" : " MODE: PSX BAYER SHADED");
                Render();
                break;
            case 'v':
                _raster.VertexSnap = !_raster.VertexSnap;
                Flash(_raster.VertexSnap ? " PSX VERTEX SNAP: ON" : " PSX VERTEX SNAP: OFF");
                Render();
                break;
            case 't':
                _raster.TexturesEnabled = !_raster.TexturesEnabled;
                Flash(_raster.TexturesEnabled ? " AFFINE TEXTURES: ON" : " AFFINE TEXTURES: OFF");
                Render();
                break;
        }
        return false;
    }

    void Flash(string text) { _banner = text; _bannerTimer = 1.6; }

    public void OnMouseMove(float dx, float dy, bool dragging)
    {
        if (_done || _demo) return;
        _yaw += dx * 2.4f;
        Render();
    }

    public void OnMouseClick(float nx, float ny)
    {
        if (_done || _demo) return;
        float nearest = float.PositiveInfinity;
        foreach (var c in _cores)
            if (!c.Taken) nearest = MathF.Min(nearest, Vector2.Distance(new Vector2(_pos.X, _pos.Z), new Vector2(c.Pos.X, c.Pos.Z)));
        Flash(float.IsFinite(nearest) ? $" SCANNER: NEAREST AI CORE {nearest:0.0}m" : " SCANNER: ALL AI CORES RECOVERED");
    }

    public void Tick(double dt)
    {
        if (_done || !double.IsFinite(dt) || dt <= 0) return;
        float fdt = (float)Math.Min(dt, 0.05);
        _time += fdt;
        if (_bannerTimer > 0) _bannerTimer = Math.Max(0, _bannerTimer - fdt);

        if (_breachName is not null)
        {
            _breachTimer -= fdt;
            if (_breachTimer <= 0 && !_breachReported)
            {
                _breachReported = true;
                _done = true;
                _onBreachEnd?.Invoke(false);
                return;
            }
        }

        if (_demo)
        {
            // Smooth tour camera sweeping the vault
            float t = (float)_time * 0.45f;
            _pos = new Vector3(4.5f * CellSize + MathF.Sin(t) * 1.1f, EyeHeight + MathF.Sin(t * 2f) * 0.08f,
                5.8f * CellSize + MathF.Cos(t * 0.7f) * 1.6f);
            _yaw = MathF.PI + MathF.Sin(t * 0.6f) * 0.55f;
        }
        else
        {
            _yaw += _velYaw * fdt;
            float sy = MathF.Sin(_yaw), cy = MathF.Cos(_yaw);
            float dx = (sy * _velFwd + cy * _velStrafe) * fdt;
            float dz = (cy * _velFwd - sy * _velStrafe) * fdt;
            if (!Collides(_pos.X + dx, _pos.Z)) _pos.X += dx;
            if (!Collides(_pos.X, _pos.Z + dz)) _pos.Z += dz;

            float speed = MathF.Sqrt(_velFwd * _velFwd + _velStrafe * _velStrafe);
            if (speed > 0.1f) _bobPhase += speed * fdt * 3.8f;

            // Exponential damping so single-key taps glide smoothly and stop cleanly
            float damp = MathF.Exp(-7.5f * fdt);
            _velFwd *= damp;
            _velStrafe *= damp;
            _velYaw *= MathF.Exp(-9.0f * fdt);

            // Collect nearby AI Cores
            foreach (var c in _cores)
            {
                if (c.Taken) continue;
                float dist = Vector2.Distance(new Vector2(_pos.X, _pos.Z), new Vector2(c.Pos.X, c.Pos.Z));
                if (dist < 1.15f)
                {
                    c.Taken = true;
                    int got = _cores.Count(x => x.Taken);
                    if (_breachName is not null && got == _cores.Count && !_breachReported)
                    {
                        _breachReported = true;
                        _done = true;
                        _onBreachEnd?.Invoke(true);
                        return;
                    }
                    Flash(got == _cores.Count ? " ALL AI CORES RECOVERED! ARCHIVE CLEAR." : $" RECOVERED AI CORE ({got}/{_cores.Count})");
                }
            }
        }

        Render();
    }

    public void Render()
    {
        float bob = _demo ? 0f : MathF.Sin(_bobPhase) * 0.045f * MathF.Min(1f, MathF.Abs(_velFwd) + MathF.Abs(_velStrafe));
        var eye = new Vector3(_pos.X, EyeHeight + bob, _pos.Z);
        _raster.Begin(_fb, eye, _yaw, pitch: -0.04f, fovY: 1.08f, skyShade: 0, rgba: _rgba);

        // Draw dungeon tiles, walls, pillars, and vaulted ribs
        for (int gz = 0; gz < s_map.Length; gz++)
        {
            for (int gx = 0; gx < s_map[gz].Length; gx++)
            {
                float x0 = gx * CellSize, x1 = x0 + CellSize;
                float z0 = gz * CellSize, z1 = z0 + CellSize;
                if (IsSolid(gx, gz)) continue;

                // Checkerboard stone floor with affine flagstone texture
                float tileAlb = ((gx + gz) & 1) == 0 ? 0.62f : 0.42f;
                _raster.Quad(_fb,
                    new Vector3(x0, 0, z0), new Vector3(x1, 0, z0),
                    new Vector3(x1, 0, z1), new Vector3(x0, 0, z1),
                    albedo: tileAlb, tex: _texFloor, uvScale: 2f);

                // Dark vaulted steel ceiling with riveted plate texture
                _raster.Quad(_fb,
                    new Vector3(x0, WallHeight, z1), new Vector3(x1, WallHeight, z1),
                    new Vector3(x1, WallHeight, z0), new Vector3(x0, WallHeight, z0),
                    albedo: 0.42f, ramp: MatRamp.Steel, tex: _texPlate, uvScale: 2f);

                // Walls bordering solid cells (masonry brick)
                if (IsSolid(gx, gz - 1))
                    _raster.Quad(_fb, new(x0, 0, z0), new(x0, WallHeight, z0), new(x1, WallHeight, z0), new(x1, 0, z0), albedo: 0.85f, tex: _texBrick, uvScale: 2f);
                if (IsSolid(gx, gz + 1))
                    _raster.Quad(_fb, new(x1, 0, z1), new(x1, WallHeight, z1), new(x0, WallHeight, z1), new(x0, 0, z1), albedo: 0.78f, tex: _texBrick, uvScale: 2f);
                if (IsSolid(gx - 1, gz))
                    _raster.Quad(_fb, new(x0, 0, z1), new(x0, WallHeight, z1), new(x0, WallHeight, z0), new(x0, 0, z0), albedo: 0.92f, tex: _texBrick, uvScale: 2f);
                if (IsSolid(gx + 1, gz))
                    _raster.Quad(_fb, new(x1, 0, z0), new(x1, WallHeight, z0), new(x1, WallHeight, z1), new(x1, 0, z1), albedo: 0.70f, tex: _texBrick, uvScale: 2f);

                // Brutalist pillar with base and capital
                if (IsPillar(gx, gz))
                {
                    float cx = x0 + CellSize * 0.5f, cz = z0 + CellSize * 0.5f;
                    _raster.Box(_fb, new(cx, 0.22f, cz), new(0.50f, 0.22f, 0.50f), albedo: 0.85f, tex: _texPlate);
                    _raster.Box(_fb, new(cx, WallHeight * 0.5f, cz), new(0.34f, WallHeight * 0.5f, 0.34f), albedo: 0.95f, tex: _texBrick);
                    _raster.Box(_fb, new(cx, WallHeight - 0.20f, cz), new(0.50f, 0.20f, 0.50f), albedo: 0.85f, tex: _texPlate);
                }
            }
        }

        // Pedestals & spinning glowing AI Cores
        float t = (float)_time;
        foreach (var c in _cores)
        {
            _raster.Box(_fb, new(c.Pos.X, 0.35f, c.Pos.Z), new(0.45f, 0.35f, 0.45f), albedo: 0.78f, ramp: MatRamp.Steel);
            if (!c.Taken)
            {
                float hover = 1.05f + MathF.Sin(t * 2.8f + c.Pos.X) * 0.12f;
                _raster.Octahedron(_fb, new(c.Pos.X, hover, c.Pos.Z), 0.28f, t * 1.9f, albedo: 1.0f, emissive: 0.78f, ramp: MatRamp.Cyan);
            }
        }

        // Security Spider sentinel patrolling the central chamber
        DrawSpider(t);

        if (_rgba is not null) _rgba.Commit();
        else _fb.Commit();
    }

    void DrawSpider(float t)
    {
        float orbit = t * 0.65f;
        var sp = new Vector3(
            _spiderCentre.X + MathF.Sin(orbit) * 1.15f,
            0.72f + MathF.Sin(t * 6f) * 0.04f,
            _spiderCentre.Z + MathF.Cos(orbit) * 0.65f);

        // Chitin-steel carapace
        _raster.Box(_fb, sp, new(0.44f, 0.22f, 0.52f), albedo: 0.88f, ramp: MatRamp.Steel);
        // Glowing crimson eye-slit
        _raster.Box(_fb, sp + new Vector3(0f, 0.04f, 0.52f), new(0.24f, 0.07f, 0.06f), albedo: 1f, emissive: 0.95f, ramp: MatRamp.Crimson);

        // Four angled PSX spider legs
        for (int i = 0; i < 4; i++)
        {
            float sx = (i & 1) == 0 ? -1f : 1f;
            float sz = i < 2 ? 0.32f : -0.32f;
            float lift = MathF.Max(0f, MathF.Sin(t * 6f + i * 1.6f)) * 0.14f;
            var knee = sp + new Vector3(sx * 0.72f, 0.22f + lift, sz * 1.25f);
            var foot = new Vector3(sp.X + sx * 0.95f, 0.02f + lift, sp.Z + sz * 1.55f);
            var hip = sp + new Vector3(sx * 0.38f, -0.05f, sz);
            _raster.FlatTri(_fb, hip, knee, knee + new Vector3(0, -0.10f, 0), albedo: 0.72f, ramp: MatRamp.Steel, doubleSided: true);
            _raster.FlatTri(_fb, knee, foot, knee + new Vector3(0, -0.10f, 0), albedo: 0.65f, ramp: MatRamp.Steel, doubleSided: true);
        }
    }

    public void Close() => _done = true;
}
