// PZA's NarkOS: SECOND EMPIRE ARCHIVE (ruin) — playable PSX 3D dungeon explorer, game-free. Author: PZA. Licence: GPLv3 or later.
// Built on PsxRaster + RgbaBuffer (320 x 230 RGB555 with 4x4 Bayer dither, PSX vertex snap, Z-buffer, depth fog; falls back to 160x115 FrameBuffer).
// Features Second Empire industrial vault architecture, articulated PSX-3D Kenshi NPCs (Security Spider II with 6 hydraulic legs + scanner beam,
// patrolling Second Empire Skeleton Legionnaire with Falling Sun greatsword, slumped broken Skeleton), glowing ruin terminals, and a live vault minimap.
// Launched from the shell via 'ruin' (or 'ruin demo' for an auto-orbiting tour) or 'hack <n>' for timed Ancient Lab ICE breaches.
using System.Numerics;

namespace PZA.NarkOS.Core;

public sealed class RuinGame : IRealtimeSession
{
    const float CellSize = 2.6f;
    const float WallHeight = 2.9f;
    const float EyeHeight = 1.18f;
    const float PlayerRadius = 0.48f;

    // 9x9 Second Empire Archive Vault: # wall, P pillar, C AI core, S spider patrol centre, L skeleton legionnaire patrol, @ start
    static readonly string[] s_map =
    [
        "#########",
        "#C..#..C#",
        "#...L...#",
        "#.P...P.#",
        "##.....##",
        "#.P.S.P.#",
        "#.......#",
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
    readonly PsxTexture _texBulkhead = PsxTexture.MakeBulkhead();
    readonly PsxTexture _texPlate = PsxTexture.MakePlate();
    readonly PsxTexture _texGrate = PsxTexture.MakeGrate();
    readonly List<CoreItem> _cores = [];
    readonly bool _demo;
    readonly string? _breachName;
    readonly Action<bool>? _onBreachEnd;
    double _breachTimer;
    double _breachTotal;
    bool _breachReported;

    Vector3 _pos;
    float _yaw;
    float _velFwd, _velStrafe, _velYaw;
    float _bobPhase;
    double _time;
    Vector3 _spiderCentre;
    Vector3 _legionCentre;
    Vector3 _spiderPos;
    Vector3 _legionPos;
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
        _breachTotal = _breachTimer;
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
        _legionCentre = CellCenter(4, 2);
        for (int z = 0; z < s_map.Length; z++)
        {
            for (int x = 0; x < s_map[z].Length; x++)
            {
                char ch = s_map[z][x];
                if (ch == '@') _pos = CellCenter(x, z);
                else if (ch == 'C') _cores.Add(new CoreItem(CellCenter(x, z)));
                else if (ch == 'S') _spiderCentre = CellCenter(x, z);
                else if (ch == 'L') _legionCentre = CellCenter(x, z);
            }
        }
        _spiderPos = _spiderCentre;
        _legionPos = _legionCentre;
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
            float t = (float)_time * 0.45f;
            _pos = new Vector3(4.5f * CellSize + MathF.Sin(t) * 1.1f, EyeHeight + MathF.Sin(t * 2f) * 0.08f,
                6.2f * CellSize + MathF.Cos(t * 0.7f) * 1.4f);
            _yaw = MathF.PI + MathF.Sin(t * 0.6f) * 0.45f;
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

            float damp = MathF.Exp(-7.5f * fdt);
            _velFwd *= damp;
            _velStrafe *= damp;
            _velYaw *= MathF.Exp(-9.0f * fdt);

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

        float t = (float)_time;
        float flicker = 0.72f + 0.18f * MathF.Sin(t * 7.3f) + 0.10f * MathF.Sin(t * 19.1f);

        // Draw Second Empire industrial vault: grated floor, riveted ceiling, corrugated steel bulkheads, overhead girders, wall consoles
        for (int gz = 0; gz < s_map.Length; gz++)
        {
            for (int gx = 0; gx < s_map[gz].Length; gx++)
            {
                float x0 = gx * CellSize, x1 = x0 + CellSize;
                float z0 = gz * CellSize, z1 = z0 + CellSize;
                if (IsSolid(gx, gz)) continue;

                // Industrial catwalk floor grating (alternating dark steel & weathered ochre-rust plates)
                bool catwalk = gx == 4 || gz == 4 || gz == 2 || gz == 6;
                _raster.Quad(_fb,
                    new Vector3(x0, 0, z0), new Vector3(x1, 0, z0),
                    new Vector3(x1, 0, z1), new Vector3(x0, 0, z1),
                    albedo: catwalk ? 0.56f : 0.44f,
                    ramp: catwalk ? MatRamp.Steel : MatRamp.Stone,
                    tex: _texGrate, uvScale: 2f);

                // Dark riveted ceiling + overhead structural I-beam girders every other row
                _raster.Quad(_fb,
                    new Vector3(x0, WallHeight, z1), new Vector3(x1, WallHeight, z1),
                    new Vector3(x1, WallHeight, z0), new Vector3(x0, WallHeight, z0),
                    albedo: 0.36f, ramp: MatRamp.Steel, tex: _texPlate, uvScale: 2f);
                if ((gz & 1) == 1)
                {
                    float cz = z0 + CellSize * 0.5f;
                    _raster.Box(_fb, new(x0 + CellSize * 0.5f, WallHeight - 0.12f, cz), new(CellSize * 0.5f, 0.12f, 0.11f),
                        albedo: 0.55f, ramp: MatRamp.Steel, tex: _texPlate);
                }

                // Corrugated Second Empire steel bulkhead walls (rusted ochre-steel)
                if (IsSolid(gx, gz - 1))
                {
                    _raster.Quad(_fb, new(x0, 0, z0), new(x0, WallHeight, z0), new(x1, WallHeight, z0), new(x1, 0, z0),
                        albedo: 0.82f, ramp: MatRamp.Stone, tex: _texBulkhead, uvScale: 2f);
                    // Glowing Second Empire ruin computer bank on select north-facing bulkheads
                    if ((gx + gz) % 3 == 0)
                        DrawWallConsole(new Vector3(x0 + CellSize * 0.5f, 1.25f, z0 + 0.08f), 0f, flicker);
                }
                if (IsSolid(gx, gz + 1))
                    _raster.Quad(_fb, new(x1, 0, z1), new(x1, WallHeight, z1), new(x0, WallHeight, z1), new(x0, 0, z1),
                        albedo: 0.74f, ramp: MatRamp.Stone, tex: _texBulkhead, uvScale: 2f);
                if (IsSolid(gx - 1, gz))
                    _raster.Quad(_fb, new(x0, 0, z1), new(x0, WallHeight, z1), new(x0, WallHeight, z0), new(x0, 0, z0),
                        albedo: 0.88f, ramp: MatRamp.Steel, tex: _texBulkhead, uvScale: 2f);
                if (IsSolid(gx + 1, gz))
                    _raster.Quad(_fb, new(x1, 0, z0), new(x1, WallHeight, z0), new(x1, WallHeight, z1), new(x1, 0, z1),
                        albedo: 0.68f, ramp: MatRamp.Steel, tex: _texBulkhead, uvScale: 2f);

                // Heavy riveted Second Empire support pillar with warning light strip
                if (IsPillar(gx, gz))
                {
                    float cx = x0 + CellSize * 0.5f, cz = z0 + CellSize * 0.5f;
                    _raster.Box(_fb, new(cx, 0.24f, cz), new(0.52f, 0.24f, 0.52f), albedo: 0.72f, ramp: MatRamp.Steel, tex: _texPlate);
                    _raster.Box(_fb, new(cx, WallHeight * 0.5f, cz), new(0.32f, WallHeight * 0.5f, 0.32f), albedo: 0.86f, ramp: MatRamp.Stone, tex: _texBulkhead);
                    _raster.Box(_fb, new(cx, WallHeight - 0.22f, cz), new(0.52f, 0.22f, 0.52f), albedo: 0.72f, ramp: MatRamp.Steel, tex: _texPlate);
                    // Glowing cyan industrial strip near top of pillar
                    _raster.Box(_fb, new(cx, 2.25f, cz), new(0.35f, 0.05f, 0.35f), albedo: 0.9f, emissive: 0.65f * flicker, ramp: MatRamp.Cyan);
                }
            }
        }

        // Pedestals & spinning glowing AI Cores
        foreach (var c in _cores)
        {
            _raster.Box(_fb, new(c.Pos.X, 0.32f, c.Pos.Z), new(0.46f, 0.32f, 0.46f), albedo: 0.70f, ramp: MatRamp.Steel, tex: _texPlate);
            _raster.Box(_fb, new(c.Pos.X, 0.66f, c.Pos.Z), new(0.30f, 0.04f, 0.30f), albedo: 0.95f, emissive: c.Taken ? 0.1f : 0.75f, ramp: MatRamp.Cyan);
            if (!c.Taken)
            {
                float hover = 1.12f + MathF.Sin(t * 2.8f + c.Pos.X) * 0.12f;
                _raster.Octahedron(_fb, new(c.Pos.X, hover, c.Pos.Z), 0.28f, t * 1.9f, albedo: 1.0f, emissive: 0.82f, ramp: MatRamp.Cyan);
            }
        }

        // Articulated PSX-3D Kenshi NPCs & props
        DrawSecuritySpider(t);
        DrawSkeletonLegionnaire(t);
        DrawBrokenSkeleton(new Vector3(2.5f * CellSize + 0.52f, 0f, 5.5f * CellSize + 0.38f), flicker);

        if (_rgba is not null)
        {
            DrawVaultHud();
            _rgba.Commit();
        }
        else _fb.Commit();
    }

    void DrawWallConsole(Vector3 pos, float yaw, float flicker)
    {
        // Riveted ancient terminal cabinet + glowing cyan screen + crimson status LED
        _raster.OrientedBox(_fb, pos, new(0.56f, 0.44f, 0.14f), yaw, albedo: 0.62f, ramp: MatRamp.Steel, tex: _texPlate);
        _raster.OrientedBox(_fb, pos + new Vector3(0f, 0.06f, 0.14f), new(0.42f, 0.24f, 0.02f), yaw, albedo: 0.95f, emissive: 0.78f * flicker, ramp: MatRamp.Cyan);
        _raster.OrientedBox(_fb, pos + new Vector3(0.34f, -0.26f, 0.14f), new(0.05f, 0.04f, 0.02f), yaw, albedo: 1f, emissive: 0.9f, ramp: MatRamp.Crimson);
    }

    /// <summary>Kenshi Security Spider II: sloped armoured carapace, reactor pack, twin crimson optics, scanner sweep, and 6 articulated hydraulic legs.</summary>
    void DrawSecuritySpider(float t)
    {
        float orbit = t * 0.58f;
        float vx = MathF.Cos(orbit) * 1.35f;
        float vz = -MathF.Sin(orbit) * 0.78f;
        float yaw = MathF.Atan2(vx, vz);
        var sp = new Vector3(
            _spiderCentre.X + MathF.Sin(orbit) * 1.35f,
            0.78f + MathF.Sin(t * 7f) * 0.045f,
            _spiderCentre.Z + MathF.Cos(orbit) * 0.78f);
        _spiderPos = sp;

        float cy = MathF.Cos(yaw), sy = MathF.Sin(yaw);
        Vector3 Local(float x, float y, float z) => sp + new Vector3(x * cy + z * sy, y, -x * sy + z * cy);

        // Sloped armoured carapace + dorsal reactor housing + glowing cyan power cell
        _raster.OrientedBox(_fb, sp, new(0.44f, 0.20f, 0.54f), yaw, albedo: 0.84f, ramp: MatRamp.Steel, tex: _texPlate);
        _raster.OrientedBox(_fb, Local(0f, 0.22f, -0.14f), new(0.30f, 0.14f, 0.32f), yaw, albedo: 0.76f, ramp: MatRamp.Stone, tex: _texBulkhead);
        _raster.OrientedBox(_fb, Local(0f, 0.28f, -0.34f), new(0.18f, 0.06f, 0.08f), yaw, albedo: 1f, emissive: 0.75f, ramp: MatRamp.Cyan);

        // Head visor + twin glowing crimson optic lenses + sweeping red scanner laser
        _raster.OrientedBox(_fb, Local(0f, -0.02f, 0.54f), new(0.28f, 0.12f, 0.12f), yaw, albedo: 0.55f, ramp: MatRamp.Steel);
        _raster.OrientedBox(_fb, Local(-0.12f, 0.02f, 0.64f), new(0.06f, 0.05f, 0.04f), yaw, albedo: 1f, emissive: 0.98f, ramp: MatRamp.Crimson);
        _raster.OrientedBox(_fb, Local(0.12f, 0.02f, 0.64f), new(0.06f, 0.05f, 0.04f), yaw, albedo: 1f, emissive: 0.98f, ramp: MatRamp.Crimson);
        float sweep = MathF.Sin(t * 2.8f) * 0.65f;
        var beamStart = Local(0f, 0.01f, 0.66f);
        var beamEnd = Local(sweep, -0.58f, 2.15f);
        _raster.Limb(_fb, beamStart, beamEnd, 0.025f, albedo: 1f, emissive: 0.92f, ramp: MatRamp.Crimson);

        // 6 articulated 2-segment hydraulic legs with alternating tripod gait
        float[] zOffsets = [0.34f, 0.0f, -0.34f];
        float[] zSpread = [0.85f, 0.05f, -0.82f];
        for (int i = 0; i < 6; i++)
        {
            float side = (i & 1) == 0 ? -1f : 1f;
            int row = i / 2;
            float phase = t * 7.0f + ((row + (i & 1)) % 2 == 0 ? 0f : MathF.PI);
            float stride = MathF.Cos(phase) * 0.18f;
            float lift = MathF.Max(0f, MathF.Sin(phase)) * 0.18f;

            var hip = Local(side * 0.40f, -0.04f, zOffsets[row]);
            var knee = Local(side * 0.86f, 0.34f + lift * 0.6f, zSpread[row] * 0.65f + stride * 0.5f);
            var foot = Local(side * 1.12f, -sp.Y + 0.03f + lift, zSpread[row] + stride);
            _raster.Limb(_fb, hip, knee, 0.055f, albedo: 0.80f, ramp: MatRamp.Steel);
            _raster.Limb(_fb, knee, foot, 0.042f, albedo: 0.68f, ramp: MatRamp.Stone);
        }
    }

    /// <summary>Patrolling Second Empire Skeleton Legionnaire: iconic blocky Skeleton frame, visor slit, striding legs, and shouldered Falling Sun greatsword.</summary>
    void DrawSkeletonLegionnaire(float t)
    {
        float walk = t * 0.42f;
        float span = 2.1f;
        float px = MathF.Sin(walk) * span;
        float dir = MathF.Cos(walk) >= 0f ? MathF.PI * 0.5f : -MathF.PI * 0.5f;
        var root = new Vector3(_legionCentre.X + px, 0f, _legionCentre.Z);
        _legionPos = root;

        float cy = MathF.Cos(dir), sy = MathF.Sin(dir);
        float gait = t * 5.2f;
        float bob = MathF.Abs(MathF.Sin(gait)) * 0.05f;
        Vector3 Local(float x, float y, float z) => root + new Vector3(x * cy + z * sy, y + bob, -x * sy + z * cy);

        // Pelvis & armoured Second Empire chestplate + shoulder pauldrons
        _raster.OrientedBox(_fb, Local(0f, 0.92f, 0f), new(0.20f, 0.11f, 0.14f), dir, albedo: 0.65f, ramp: MatRamp.Steel);
        _raster.OrientedBox(_fb, Local(0f, 1.32f, 0.02f), new(0.28f, 0.28f, 0.17f), dir, albedo: 0.84f, ramp: MatRamp.Stone, tex: _texPlate);
        _raster.OrientedBox(_fb, Local(-0.34f, 1.50f, 0f), new(0.11f, 0.11f, 0.14f), dir, albedo: 0.80f, ramp: MatRamp.Steel);
        _raster.OrientedBox(_fb, Local(0.34f, 1.50f, 0f), new(0.11f, 0.11f, 0.14f), dir, albedo: 0.80f, ramp: MatRamp.Steel);

        // Iconic Skeleton head (angled metallic cranium + glowing cyan optic visor)
        _raster.OrientedBox(_fb, Local(0f, 1.76f, 0.05f), new(0.14f, 0.16f, 0.16f), dir, albedo: 0.88f, ramp: MatRamp.Steel);
        _raster.OrientedBox(_fb, Local(0f, 1.78f, 0.20f), new(0.11f, 0.035f, 0.02f), dir, albedo: 1f, emissive: 0.95f, ramp: MatRamp.Cyan);

        // Striding articulated legs (hip -> knee -> ankle)
        for (int i = 0; i < 2; i++)
        {
            float sx = i == 0 ? -0.14f : 0.14f;
            float p = gait + i * MathF.PI;
            float swing = MathF.Sin(p) * 0.28f;
            float lift = MathF.Max(0f, MathF.Cos(p)) * 0.12f;
            var hip = Local(sx, 0.86f, 0f);
            var knee = Local(sx, 0.45f + lift * 0.5f, swing * 0.65f + 0.06f);
            var foot = Local(sx, 0.04f + lift, swing);
            _raster.Limb(_fb, hip, knee, 0.065f, albedo: 0.76f, ramp: MatRamp.Steel);
            _raster.Limb(_fb, knee, foot, 0.055f, albedo: 0.68f, ramp: MatRamp.Steel);
        }

        // Left arm swinging naturally
        float lSwing = -MathF.Sin(gait) * 0.22f;
        var lSh = Local(-0.34f, 1.46f, 0f);
        var lEl = Local(-0.38f, 1.12f, lSwing * 0.5f);
        var lHn = Local(-0.34f, 0.82f, lSwing);
        _raster.Limb(_fb, lSh, lEl, 0.055f, albedo: 0.74f, ramp: MatRamp.Steel);
        _raster.Limb(_fb, lEl, lHn, 0.048f, albedo: 0.70f, ramp: MatRamp.Steel);

        // Right arm raised holding a massive Kenshi Falling Sun / Plank greatsword over the shoulder
        var rSh = Local(0.34f, 1.46f, 0f);
        var rEl = Local(0.42f, 1.24f, 0.18f);
        var rHn = Local(0.34f, 1.44f, 0.34f);
        _raster.Limb(_fb, rSh, rEl, 0.055f, albedo: 0.74f, ramp: MatRamp.Steel);
        _raster.Limb(_fb, rEl, rHn, 0.048f, albedo: 0.70f, ramp: MatRamp.Steel);

        // Falling Sun blade resting back over the shoulder
        var hilt = Local(0.34f, 1.32f, 0.48f);
        var tip = Local(0.28f, 2.02f, -0.92f);
        _raster.Limb(_fb, hilt, tip, 0.075f, albedo: 0.92f, emissive: 0.12f, ramp: MatRamp.Steel);
        _raster.Limb(_fb, Local(0.32f, 1.72f, -0.32f), tip, 0.032f, albedo: 1f, emissive: 0.45f, ramp: MatRamp.Stone);
    }

    /// <summary>Slumped deactivated Skeleton leaning against a vault pillar.</summary>
    void DrawBrokenSkeleton(Vector3 basePos, float flicker)
    {
        _raster.OrientedBox(_fb, basePos + new Vector3(0f, 0.32f, 0f), new(0.22f, 0.24f, 0.16f), 0.45f, albedo: 0.62f, ramp: MatRamp.Steel);
        _raster.OrientedBox(_fb, basePos + new Vector3(-0.08f, 0.64f, 0.08f), new(0.12f, 0.13f, 0.13f), 0.85f, albedo: 0.70f, ramp: MatRamp.Steel);
        _raster.OrientedBox(_fb, basePos + new Vector3(-0.04f, 0.64f, 0.20f), new(0.06f, 0.025f, 0.02f), 0.85f, albedo: 0.8f, emissive: 0.35f * flicker, ramp: MatRamp.Cyan);
        _raster.Limb(_fb, basePos + new Vector3(-0.12f, 0.14f, 0.12f), basePos + new Vector3(-0.28f, 0.05f, 0.68f), 0.05f, albedo: 0.56f, ramp: MatRamp.Steel);
        _raster.Limb(_fb, basePos + new Vector3(0.12f, 0.14f, 0.10f), basePos + new Vector3(0.34f, 0.05f, 0.58f), 0.05f, albedo: 0.56f, ramp: MatRamp.Steel);
    }

    /// <summary>320x230 RGBA8 tactical vault minimap + status overlay.</summary>
    void DrawVaultHud()
    {
        var g = _rgba!;
        const int cellPx = 5;
        int mapW = s_map[0].Length * cellPx;
        int mapH = s_map.Length * cellPx;
        const int ox = 6, oy = 6;

        // Compact dark-framed vault minimap (top-left)
        UltimaAtlas.FillRect(g, ox - 2, oy - 2, mapW + 4, mapH + 4, 8, 13, 17);
        UltimaAtlas.FillRect(g, ox - 2, oy - 2, mapW + 4, 1, 70, 155, 165);
        for (int gz = 0; gz < s_map.Length; gz++)
        {
            for (int gx = 0; gx < s_map[gz].Length; gx++)
            {
                char ch = s_map[gz][gx];
                int px = ox + gx * cellPx, py = oy + gz * cellPx;
                if (ch == '#') UltimaAtlas.FillRect(g, px, py, cellPx, cellPx, 58, 48, 38);
                else if (ch == 'P') UltimaAtlas.FillRect(g, px + 1, py + 1, cellPx - 2, cellPx - 2, 115, 105, 92);
                else UltimaAtlas.FillRect(g, px, py, cellPx, cellPx, 16, 22, 26);
            }
        }

        static (int X, int Y) ToMap(Vector3 p) =>
            (ox + Math.Clamp((int)(p.X / CellSize * cellPx), 0, 9 * cellPx - 1),
             oy + Math.Clamp((int)(p.Z / CellSize * cellPx), 0, 9 * cellPx - 1));

        // AI Core pips (bright cyan)
        foreach (var c in _cores)
        {
            if (c.Taken) continue;
            var (cx, cy) = ToMap(c.Pos);
            UltimaAtlas.FillRect(g, cx - 1, cy - 1, 3, 3, 80, 240, 255);
        }

        // Security Spider & Legionnaire blips (crimson)
        var (sx, sy) = ToMap(_spiderPos);
        UltimaAtlas.FillRect(g, sx - 1, sy - 1, 3, 3, 245, 70, 60);
        var (lx, ly) = ToMap(_legionPos);
        UltimaAtlas.FillRect(g, lx - 1, ly - 1, 3, 3, 250, 140, 60);

        // Player dot + facing pip (bright white/cyan)
        var (ux, uy) = ToMap(_pos);
        UltimaAtlas.FillRect(g, ux - 1, uy - 1, 3, 3, 245, 255, 245);
        int fx = ux + (int)MathF.Round(MathF.Sin(_yaw) * 3f);
        int fy = uy + (int)MathF.Round(MathF.Cos(_yaw) * 3f);
        UltimaAtlas.FillRect(g, fx, fy, 2, 2, 110, 255, 235);

        // Top-right HUD badge: cores + compass + ICE trace timer bar when breaching
        int got = _cores.Count(c => c.Taken);
        string status = _breachName is not null
            ? $"ICE {_breachTimer:0}S  CORES {got}/{_cores.Count}"
            : $"SECTOR 04  CORES {got}/{_cores.Count}";
        int bw = Math.Max(118, status.Length * 6 + 10);
        int bx = 314 - bw;
        UltimaAtlas.FillRect(g, bx, 6, bw, _breachName is not null ? 20 : 13, 8, 13, 17);
        UltimaAtlas.FillRect(g, bx, 6, bw, 1, 70, 155, 165);
        UltimaAtlas.DrawText(g, bx + 5, 9, status, _breachName is not null && _breachTimer < 15 ? (byte)255 : (byte)120,
            _breachName is not null && _breachTimer < 15 ? (byte)95 : (byte)235, 225);
        if (_breachName is not null && _breachTotal > 0)
        {
            float frac = Math.Clamp((float)(_breachTimer / _breachTotal), 0f, 1f);
            int barW = bw - 10;
            UltimaAtlas.FillRect(g, bx + 5, 19, barW, 4, 28, 34, 38);
            UltimaAtlas.FillRect(g, bx + 5, 19, Math.Max(1, (int)(barW * frac)), 4,
                frac < 0.25f ? (byte)245 : (byte)90, frac < 0.25f ? (byte)75 : (byte)225, frac < 0.25f ? (byte)60 : (byte)235);
        }
    }

    public void Close() => _done = true;
}
