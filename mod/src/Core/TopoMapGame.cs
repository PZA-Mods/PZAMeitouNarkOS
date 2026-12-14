// PZA's NarkOS: 3D Holographic Terrain & Voxel Map ('map' / 'topo') — samples live Kenshi heightmap onto the 320x230 PSX CRT.
// Author: PZA. Licence: GPLv3 or later. Game-free: compiles cleanly in offline checks and fuzz harnesses.
using System.Numerics;

namespace PZA.NarkOS.Core;

/// <summary>What a map marker is: sets its icon, colour and when its name shows.</summary>
public enum TopoKind { Town, Village, Outpost, Ruins, Nest, Fort, Poi, Terminal, Squad }

public readonly record struct TopoBeacon(string Name, Vector2 WorldXz, TopoKind Kind);

/// <summary>The selected character: name and world position (x, y up, z), all in game units (1 unit = 0.1 m).</summary>
public readonly record struct TopoHero(string Name, Vector3 Pos);

public sealed class TopoMapGame : IRealtimeSession
{
    const int MaxN = 64;           // heightfield size limit
    const int VoxelN = 26;         // columns a side in VOXEL mode (676 columns)
    const int MeshN = 52;          // vertices a side in MESH / WIRE mode, smooth-shaded (about 5,200 triangles)
    /// <summary>One game unit is a decimetre (docs/formats/terrain.md); the map speaks metres.</summary>
    public const float UnitsPerMetre = 10f;
    /// <summary>The sea: the water plane of the world sits at height 100 units (water rootY100).</summary>
    public const float SeaUnits = 100f;
    const float WorldEdge = 147456f;   // the world is +-147456 units on each axis
    /// <summary>View radii in metres, from a town square to the whole continent: the world is 29.5 km across, so 15 km already shows it all and 30 km shows it with room to spare.</summary>
    static readonly float[] s_spansM = [150f, 500f, 1500f, 5000f, 15000f, 30000f];
    // height bands, metres above sea level: below 0 water, then these edges
    const float BandLow = 30f, BandHigh = 100f;

    readonly FrameBuffer _fb = new();
    readonly RgbaBuffer? _rgba = RgbaBuffer.Enabled ? new(320, 230) : null;
    readonly PsxRaster _raster = new() { FogStart = 8.5f, FogEnd = 22f };

    readonly Func<TopoHero?> _getHero;
    readonly Func<float, float, float?> _sampleHeight;
    readonly Func<IReadOnlyList<TopoBeacon>> _getBeacons;
    readonly Func<IReadOnlyList<Vector2[]>> _getRoads;

    readonly float[,] _heights = new float[MaxN, MaxN];
    readonly bool[,] _off = new bool[MaxN, MaxN];   // cells outside the world: not drawn
    int _n = MeshN;       // grid size of the current mode
    readonly List<TopoBeacon> _beacons = [];
    Vector2 _centerXz;     // the map's centre, world units (x, z)
    float _minH, _maxH;
    bool _liveTerrain;
    TopoHero? _hero;       // the selected character, refreshed twice a second
    float? _heroGround;    // the ground under them (the camera rig's GroundAt), units
    bool _dirty;           // the view moved: resample soon (throttled)
    double _sinceSample, _sinceHero;

    int _spanIdx = 2; // default 1.5 km radius: a town and its neighbours
    int _renderMode = 1;  // 0 = VOXEL, 1 = MESH (smooth, the default), 2 = WIRE
    float _yaw = 0f;       // 0 = north up the screen
    float _pitch = 0.78f;
    float _dist = 9.2f;
    bool _autoOrbit;
    bool _large = true;
    bool _done;
    double _time;
    string _banner = "";
    double _bannerTimer;

    public TopoMapGame(
        Func<TopoHero?>? getHero = null,
        Func<float, float, float?>? sampleHeight = null,
        Func<IReadOnlyList<TopoBeacon>>? getBeacons = null,
        Func<IReadOnlyList<Vector2[]>>? getRoads = null)
    {
        _getHero = getHero ?? (() => null);
        _sampleHeight = sampleHeight ?? ((_, _) => null);
        _getBeacons = getBeacons ?? (() => []);
        _getRoads = getRoads ?? (() => []);
        RefreshHero();
        if (_hero is { } h) _centerXz = new Vector2(h.Pos.X, h.Pos.Z);
        Resample();
        Render();
    }

    public int RenderMode => _renderMode;
    /// <summary>The view radius in metres.</summary>
    public float Span => s_spansM[_spanIdx];
    float SpanUnits => Span * UnitsPerMetre;
    public Vector2 Centre => _centerXz;
    public bool HasHero => _hero is not null;
    public int GridSize => _n;
    /// <summary>Raw height (units) of a grid cell, for the offline check.</summary>
    public float HeightCell(int gx, int gz) => _heights[gx, gz];
    /// <summary>For the offline check: after a resample, the top (north) row is higher than the bottom row of the test land, and the east column higher than the west.</summary>
    public bool NorthEdgeHigher => _heights[_n / 2, _n - 1] > _heights[_n / 2, 0];
    public bool EastEdgeHigher => _heights[_n - 1, _n / 2] > _heights[0, _n / 2];
    public bool LiveTerrain => _liveTerrain;

    public string Prompt => "map> ";
    public bool Done => _done;
    public bool LargeScreen => _large;
    public FrameBuffer? Frame => _rgba is null ? _fb : null;
    public RgbaBuffer? RgbaFrame => _rgba;

    string ModeLabel => _renderMode switch { 0 => "VOXEL", 1 => "MESH", _ => "WIRE" };

    public string HudLine => _bannerTimer > 0 && _banner.Length > 0
        ? _banner
        : " " + (HeroReadout() is { } r ? r.State + " " + r.Height : "NO CHARACTER") + " | IJKL PAN C HOME ZX ZOOM Q";

    public IEnumerable<Line> Start() => [];
    public IEnumerable<Line> Input(string line) => [];
    public void Close() => _done = true;

    void Flash(string msg) { _banner = msg; _bannerTimer = 1.6; }

    // ---- the selected character ---------------------------------------------------------------------------------------------------------

    void RefreshHero()
    {
        TopoHero? h = null;
        try { h = _getHero(); }
        catch (Exception e) when (e is not OutOfMemoryException) { }
        if (h is { } hh && float.IsFinite(hh.Pos.X) && float.IsFinite(hh.Pos.Y) && float.IsFinite(hh.Pos.Z))
        {
            _hero = hh;
            float? g = null;
            try { g = _sampleHeight(hh.Pos.X, hh.Pos.Z); }
            catch (Exception e) when (e is not OutOfMemoryException) { }
            _heroGround = g is { } gy && float.IsFinite(gy) ? gy : null;
        }
        else { _hero = null; _heroGround = null; }
    }

    /// <summary>What the header says about the character's height, in plain words: State (where they are) and Height (the two numbers).</summary>
    public readonly record struct Readout(string State, string Height, float AboveGroundM, float AboveSeaM, bool HasGround);

    public Readout? HeroReadout()
    {
        if (_hero is not { } h) return null;
        float seaM = (h.Pos.Y - SeaUnits) / UnitsPerMetre;
        string name = h.Name.ToUpperInvariant();
        if (name.Length > 14) name = name[..14];
        if (_heroGround is not { } g)
            return new Readout(name + ": GROUND UNKNOWN", $"{Signed(seaM)} m ABOVE SEA LEVEL", 0f, seaM, false);
        float gndM = (h.Pos.Y - g) / UnitsPerMetre;
        string where =
            seaM < -0.5f && gndM > -1.5f ? "IN THE WATER" :
            gndM < -2f ? "UNDERGROUND" :
            gndM > 3f ? "ABOVE THE GROUND" :
            "ON THE SURFACE";
        return new Readout(name + ": " + where, $"{Signed(gndM)} m ABOVE GROUND  {Signed(seaM)} m ABOVE SEA", gndM, seaM, true);
    }

    static string Signed(float v) => (v >= 0 ? "+" : "-") + MathF.Abs(v).ToString(v is > -100f and < 100f ? "0.0" : "0", System.Globalization.CultureInfo.InvariantCulture);

    static string Dist(float m) => m >= 1000f ? (m / 1000f).ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) + " km" : m.ToString("0", System.Globalization.CultureInfo.InvariantCulture) + " m";

    /// <summary>8-way bearing of world offset (dx east, dz south) with north = -Z, east = +X.</summary>
    static string Compass(float dx, float dz)
    {
        float deg = MathF.Atan2(dx, -dz) * 180f / MathF.PI;
        if (deg < 0) deg += 360f;
        string[] n = ["N", "NE", "E", "SE", "S", "SW", "W", "NW"];
        return n[(int)((deg + 22.5f) / 45f) % 8];
    }

    // ---- sampling -------------------------------------------------------------------------------------------------------------------------

    public void Resample()
    {
        _dirty = false;
        _sinceSample = 0;
        _n = _renderMode == 0 ? VoxelN : MeshN;
        _beacons.Clear();
        try { _beacons.AddRange(_getBeacons()); }
        catch (Exception e) when (e is not OutOfMemoryException) { }

        float span = SpanUnits;
        float cellUnits = 2f * span / (_n - 1);
        int k = cellUnits <= 600f ? 1 : cellUnits <= 3000f ? 2 : 3;   // 60 m, 300 m: samples per axis in a cell
        var real = new bool[_n, _n];
        int liveHits = 0, onWorld = 0;
        double sum = 0;
        for (int gz = 0; gz < _n; gz++)
        {
            // row 0 is the southern edge and rows rise northwards: world z falls as the row rises (north = -Z)
            float nz = (gz / (float)(_n - 1)) * 2f - 1f;
            float wz = _centerXz.Y - nz * span;
            for (int gx = 0; gx < _n; gx++)
            {
                float nx = (gx / (float)(_n - 1)) * 2f - 1f;
                float wx = _centerXz.X + nx * span;
                bool off = MathF.Abs(wx) > WorldEdge || MathF.Abs(wz) > WorldEdge;   // past the edge of the world
                _off[gx, gz] = off;
                if (off) continue;
                onWorld++;
                // a cell wider than the ground's own detail averages a k x k spread of samples across it, so a wide view is smooth
                // and not a field of needles (point samples would alias the hills)
                float acc = 0f; int got = 0;
                for (int sz = 0; sz < k; sz++)
                    for (int sx = 0; sx < k; sx++)
                    {
                        float ox = k == 1 ? 0f : ((sx + 0.5f) / k - 0.5f) * cellUnits, oz = k == 1 ? 0f : ((sz + 0.5f) / k - 0.5f) * cellUnits;
                        float? sampled = null;
                        try { sampled = _sampleHeight(wx + ox, wz + oz); }
                        catch (Exception e) when (e is not OutOfMemoryException) { }
                        if (sampled is { } sy && float.IsFinite(sy)) { acc += sy; got++; }
                    }
                if (got > 0)
                {
                    float mean = acc / got;
                    _heights[gx, gz] = mean;
                    real[gx, gz] = true;
                    liveHits++;
                    sum += mean;
                }
            }
        }

        _liveTerrain = liveHits > Math.Max(1, onWorld) / 4;
        if (_liveTerrain)
        {
            // a cell with no sample takes the average of those that have one: flat, never invented; off the world it sits at the sea
            float mean = (float)(sum / liveHits);
            for (int gz = 0; gz < _n; gz++)
                for (int gx = 0; gx < _n; gx++)
                    if (_off[gx, gz]) _heights[gx, gz] = SeaUnits;
                    else if (!real[gx, gz]) _heights[gx, gz] = mean;
        }
        else
        {
            // no terrain at all (offline check, no world): a plain test ridge, labelled SIM on screen
            for (int gz = 0; gz < _n; gz++)
            {
                float nz = (gz / (float)(_n - 1)) * 2f - 1f;
                for (int gx = 0; gx < _n; gx++)
                {
                    float nx = (gx / (float)(_n - 1)) * 2f - 1f;
                    _heights[gx, gz] = _off[gx, gz] ? SeaUnits : SeaUnits + 180f + MathF.Sin(nx * 2.7f + 0.4f) * MathF.Cos(nz * 2.3f) * 340f
                        + MathF.Max(0f, 1f - (nx * nx + nz * nz)) * 220f;
                }
            }
        }

        float minH = float.MaxValue, maxH = float.MinValue;
        for (int gz = 0; gz < _n; gz++)
            for (int gx = 0; gx < _n; gx++)
            {
                if (_off[gx, gz]) continue;
                float h = _heights[gx, gz];
                if (h < minH) minH = h;
                if (h > maxH) maxH = h;
            }
        if (minH > maxH) { minH = SeaUnits; maxH = SeaUnits + 10f; }
        _minH = minH;
        _maxH = MathF.Max(minH + 10f, maxH);   // at least a metre of relief, so a flat plain does not blow up
    }

    // ---- keys -----------------------------------------------------------------------------------------------------------------------------

    void Pan(float dx, float dz)
    {
        float step = SpanUnits * 0.4f;
        _centerXz = new Vector2(
            Math.Clamp(_centerXz.X + dx * step, -WorldEdge, WorldEdge),
            Math.Clamp(_centerXz.Y + dz * step, -WorldEdge, WorldEdge));
        _dirty = true;
    }

    void Home()
    {
        RefreshHero();
        if (_hero is { } h)
        {
            _centerXz = new Vector2(h.Pos.X, h.Pos.Z);
            Resample();
            Flash(" CENTRED ON " + h.Name.ToUpperInvariant());
        }
        else Flash(" NO CHARACTER SELECTED");
    }

    public bool OnKey(char key)
    {
        switch (char.ToLowerInvariant(key))
        {
            case 'q': _done = true; return true;
            case 'v':
                {
                    int old = _renderMode;
                    _renderMode = (_renderMode + 1) % 3;
                    if ((old == 0) != (_renderMode == 0)) Resample();   // the voxel grid is coarser than the mesh grid
                    Flash($" MODE: {ModeLabel}");
                }
                break;
            case 'o' or ' ':
                _autoOrbit = !_autoOrbit;
                Flash(_autoOrbit ? " AUTO-ORBIT: ON" : " AUTO-ORBIT: OFF");
                break;
            case 'n': _autoOrbit = false; _yaw = 0f; Flash(" NORTH UP"); break;
            case 'a': _autoOrbit = false; _yaw -= 0.18f; break;
            case 'd': _autoOrbit = false; _yaw += 0.18f; break;
            case 'w': _pitch = Math.Clamp(_pitch + 0.08f, 0.20f, 1.25f); break;
            case 's': _pitch = Math.Clamp(_pitch - 0.08f, 0.20f, 1.25f); break;
            // pan across the continent: I north, K south, J west, L east (north = -Z, east = +X)
            case 'i': Pan(0, -1); break;
            case 'k': Pan(0, 1); break;
            case 'j': Pan(-1, 0); break;
            case 'l': Pan(1, 0); break;
            case 'c' or 'h' or 'r': Home(); break;
            case 'm':
                _spanIdx = 4;               // 15 km radius: the world is 14.7 km each way, so it fills the map
                _centerXz = Vector2.Zero;   // the world is centred on the origin
                Resample();
                Flash(" THE WHOLE WORLD: 29.5 KM ACROSS");
                break;
            case 'z':
                if (_spanIdx > 0) { _spanIdx--; Resample(); Flash($" VIEW RADIUS: {Dist(Span)}"); }
                break;
            case 'x':
                if (_spanIdx < s_spansM.Length - 1) { _spanIdx++; Resample(); Flash($" VIEW RADIUS: {Dist(Span)}"); }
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
        _pitch = Math.Clamp(_pitch + dy * 2.0f, 0.20f, 1.25f);
        Render();
    }

    public void OnMouseClick(float nx, float ny)
    {
        if (_done) return;
        _autoOrbit = !_autoOrbit;
        Flash(_autoOrbit ? " AUTO-ORBIT: ON" : " AUTO-ORBIT: OFF (DRAG TO TURN)");
    }

    public void Tick(double dt)
    {
        if (_done || !double.IsFinite(dt) || dt <= 0) return;
        float fdt = (float)Math.Min(dt, 0.05);
        _time += fdt;
        _sinceHero += dt;
        _sinceSample += dt;
        if (_bannerTimer > 0) _bannerTimer = Math.Max(0, _bannerTimer - fdt);
        if (_autoOrbit) _yaw += fdt * 0.42f;
        if (_sinceHero >= 0.5) { _sinceHero = 0; RefreshHero(); }
        if (_dirty && _sinceSample >= 0.12) Resample();   // a held pan key resamples a few times a second, not on every repeat
        Render();
    }

    // ---- drawing --------------------------------------------------------------------------------------------------------------------------

    float NormH(int gx, int gz) => (_heights[gx, gz] - _minH) / (_maxH - _minH);

    /// <summary>Colour by real height above sea level, not by this view's own range: the same colour means the same height everywhere.</summary>
    static MatRamp RampAt(float heightUnits)
    {
        float m = (heightUnits - SeaUnits) / UnitsPerMetre;
        return m < 0f ? MatRamp.Cyan : m < BandLow ? MatRamp.Stone : m < BandHigh ? MatRamp.Steel : MatRamp.Crimson;
    }

    /// <summary>The grid cell (fractional) of a world point, or false when it is off the map. Row index rises northwards.</summary>
    bool CellOf(float wx, float wz, out float gx, out float gz)
    {
        float span = SpanUnits;
        float nx = (wx - _centerXz.X) / span;
        float nz = -(wz - _centerXz.Y) / span;
        gx = (nx * 0.5f + 0.5f) * (_n - 1);
        gz = (nz * 0.5f + 0.5f) * (_n - 1);
        return MathF.Abs(nx) <= 0.98f && MathF.Abs(nz) <= 0.98f;
    }

    const float WorldSize = 7.4f;     // the pedestal, local units
    const float HeightScale = 2.6f;   // the tallest ground in view stands this high

    /// <summary>Local height (0..HeightScale) of the ground at a fractional cell, bilinear.</summary>
    float LocalY(float fx, float fz)
    {
        int x0 = Math.Clamp((int)MathF.Floor(fx), 0, _n - 2), z0 = Math.Clamp((int)MathF.Floor(fz), 0, _n - 2);
        float tx = Math.Clamp(fx - x0, 0f, 1f), tz = Math.Clamp(fz - z0, 0f, 1f);
        float a = NormH(x0, z0), b = NormH(x0 + 1, z0), c = NormH(x0, z0 + 1), d = NormH(x0 + 1, z0 + 1);
        return (a * (1 - tx) * (1 - tz) + b * tx * (1 - tz) + c * (1 - tx) * tz + d * tx * tz) * HeightScale;
    }

    static (byte R, byte G, byte B) IconColour(TopoKind k) => k switch
    {
        TopoKind.Town => (245, 205, 70),
        TopoKind.Village => (205, 165, 70),
        TopoKind.Outpost => (110, 230, 110),
        TopoKind.Ruins => (80, 230, 245),
        TopoKind.Nest => (190, 80, 70),
        TopoKind.Fort => (245, 70, 60),
        TopoKind.Poi => (175, 175, 190),
        TopoKind.Terminal => (240, 240, 240),
        _ => (120, 255, 255),
    };

    /// <summary>Which markers show at this view radius (metres): the big places always, the small ones only when close.</summary>
    static bool IconShown(TopoKind k, float spanM) => k switch
    {
        TopoKind.Town or TopoKind.Fort or TopoKind.Squad => true,
        TopoKind.Ruins => spanM <= 15000f,
        TopoKind.Outpost or TopoKind.Village => spanM <= 5000f,
        TopoKind.Poi or TopoKind.Terminal => spanM <= 1500f,
        TopoKind.Nest => spanM <= 500f,
        _ => false,
    };

    static bool NameShown(TopoKind k, float spanM) => k switch
    {
        TopoKind.Town or TopoKind.Fort => true,
        TopoKind.Ruins or TopoKind.Outpost => spanM <= 5000f,
        TopoKind.Village or TopoKind.Terminal => spanM <= 1500f,
        TopoKind.Poi => spanM <= 500f,
        _ => false,
    };

    static int LabelPriority(TopoKind k) => k switch { TopoKind.Town => 0, TopoKind.Fort => 1, TopoKind.Ruins => 2, TopoKind.Outpost => 3, TopoKind.Village => 4, _ => 5 };

    /// <summary>One marker's icon, centred on a pixel, over a black shadow so it reads on any ground.</summary>
    static void DrawIcon(RgbaBuffer g, TopoKind k, int x, int y)
    {
        var (r, gr, b) = IconColour(k);
        switch (k)
        {
            case TopoKind.Town:
                UltimaAtlas.FillRect(g, x - 3, y - 3, 7, 7, 0, 0, 0);
                UltimaAtlas.FillRect(g, x - 2, y - 2, 5, 5, r, gr, b);
                break;
            case TopoKind.Village:
                UltimaAtlas.FillRect(g, x - 2, y - 2, 5, 5, 0, 0, 0);
                UltimaAtlas.FillRect(g, x - 1, y - 1, 3, 3, r, gr, b);
                break;
            case TopoKind.Outpost:
            case TopoKind.Terminal:
                UltimaAtlas.FillRect(g, x - 3, y - 3, 7, 7, 0, 0, 0);
                UltimaAtlas.FillRect(g, x - 2, y - 2, 5, 5, r, gr, b);
                UltimaAtlas.FillRect(g, x - 1, y - 1, 3, 3, 0, 0, 0);
                break;
            case TopoKind.Ruins:
                for (int dy = -3; dy <= 3; dy++)
                {
                    int w = 3 - Math.Abs(dy);
                    UltimaAtlas.FillRect(g, x - w - 1, y + dy, 2 * w + 3, 1, 0, 0, 0);
                }
                for (int dy = -2; dy <= 2; dy++)
                {
                    int w = 2 - Math.Abs(dy);
                    UltimaAtlas.FillRect(g, x - w, y + dy, 2 * w + 1, 1, r, gr, b);
                }
                break;
            case TopoKind.Nest:
                UltimaAtlas.FillRect(g, x - 1, y - 1, 4, 4, 0, 0, 0);
                UltimaAtlas.FillRect(g, x, y, 2, 2, r, gr, b);
                break;
            case TopoKind.Fort:
                UltimaAtlas.FillRect(g, x - 3, y - 2, 7, 5, 0, 0, 0);
                UltimaAtlas.FillRect(g, x - 2, y - 3, 5, 7, 0, 0, 0);
                UltimaAtlas.FillRect(g, x - 2, y - 1, 5, 3, r, gr, b);
                UltimaAtlas.FillRect(g, x - 1, y - 2, 3, 5, r, gr, b);
                break;
            case TopoKind.Squad:
                UltimaAtlas.FillRect(g, x - 2, y - 2, 5, 5, 0, 0, 0);
                UltimaAtlas.FillRect(g, x - 1, y - 1, 3, 3, r, gr, b);
                break;
            default:
                UltimaAtlas.FillRect(g, x - 2, y - 2, 5, 5, 0, 0, 0);
                UltimaAtlas.FillRect(g, x - 1, y - 1, 3, 3, r, gr, b);
                break;
        }
    }

    static void Line(RgbaBuffer g, int x0, int y0, int x1, int y1, byte r, byte gr, byte b)
    {
        int dx = Math.Abs(x1 - x0), dy = -Math.Abs(y1 - y0), sx = x0 < x1 ? 1 : -1, sy = y0 < y1 ? 1 : -1, err = dx + dy;
        for (int i = 0; i < 64; i++)
        {
            g.SetPixel(x0, y0, r, gr, b);
            if (x0 == x1 && y0 == y1) break;
            int e2 = 2 * err;
            if (e2 >= dy) { err += dy; x0 += sx; }
            if (e2 <= dx) { err += dx; y0 += sy; }
        }
    }

    // what Render found for the overlay (set each frame)
    Func<Vector3, Vector3> _rot = v => v;
    float _cell, _half;

    public void Render()
    {
        _raster.Wireframe = (_renderMode == 2);
        _raster.TexturesEnabled = false;
        _raster.VertexSnap = true;

        float cosY = MathF.Cos(_yaw), sinY = MathF.Sin(_yaw);
        Vector3 Rot(Vector3 p) => new(p.X * cosY - p.Z * sinY, p.Y, p.X * sinY + p.Z * cosY);
        _rot = Rot;

        var camPos = new Vector3(0f, MathF.Sin(_pitch) * _dist + 1.2f, -MathF.Cos(_pitch) * _dist);
        _raster.Begin(_fb, camPos, yaw: 0f, pitch: -_pitch * 0.85f, fovY: 0.92f, skyShade: 0, rgba: _rgba);

        float cell = WorldSize / (_n - 1);
        float half = WorldSize * 0.5f;
        _cell = cell;
        _half = half;

        // Glowing holographic pedestal frame under terrain
        _raster.Box(_fb, new Vector3(0, -0.22f, 0), new Vector3(half + 0.18f, 0.06f, half + 0.18f), albedo: 0.35f, emissive: 0.18f, ramp: MatRamp.Cyan);
        // the red post at the middle of the north edge: the map is north-up until you turn it
        _raster.Box(_fb, Rot(new Vector3(0, 0.55f, half + 0.12f)), new Vector3(0.09f, 0.62f, 0.09f), albedo: 1f, emissive: 0.85f, ramp: MatRamp.Crimson);

        if (_renderMode == 0)
        {
            // VOXEL HOLOGRAM: stepped 3D columns
            float hx = cell * 0.46f;
            for (int gz = 0; gz < _n; gz++)
            {
                float lz = gz * cell - half;
                for (int gx = 0; gx < _n; gx++)
                {
                    if (_off[gx, gz]) continue;
                    float lx = gx * cell - half;
                    float nh = NormH(gx, gz);
                    float colH = MathF.Max(0.10f, nh * HeightScale);
                    var center = Rot(new Vector3(lx, colH * 0.5f, lz));
                    var ramp = RampAt(_heights[gx, gz]);
                    float em = ramp == MatRamp.Cyan ? 0.30f : ramp == MatRamp.Crimson ? 0.30f : 0.08f;
                    _raster.Box(_fb, center, new Vector3(hx, colH * 0.5f, hx), albedo: 0.55f + nh * 0.45f, emissive: em, ramp: ramp);
                }
            }
        }
        else
        {
            // SMOOTH TOPO MESH or HOLOGRAPHIC WIREFRAME: one vertex per grid point, each with its own slope normal, shaded across the face
            var pos = new Vector3[_n, _n];
            var nrm = new Vector3[_n, _n];
            for (int gz = 0; gz < _n; gz++)
                for (int gx = 0; gx < _n; gx++)
                    pos[gx, gz] = new Vector3(gx * cell - half, NormH(gx, gz) * HeightScale, gz * cell - half);
            for (int gz = 0; gz < _n; gz++)
                for (int gx = 0; gx < _n; gx++)
                {
                    int xa = Math.Max(gx - 1, 0), xb = Math.Min(gx + 1, _n - 1), za = Math.Max(gz - 1, 0), zb = Math.Min(gz + 1, _n - 1);
                    float dydx = (pos[xb, gz].Y - pos[xa, gz].Y) / ((xb - xa) * cell);
                    float dydz = (pos[gx, zb].Y - pos[gx, za].Y) / ((zb - za) * cell);
                    nrm[gx, gz] = Rot(Vector3.Normalize(new Vector3(-dydx, 1f, -dydz)));
                }
            for (int gz = 0; gz < _n - 1; gz++)
                for (int gx = 0; gx < _n - 1; gx++)
                {
                    if (_off[gx, gz] || _off[gx + 1, gz] || _off[gx, gz + 1] || _off[gx + 1, gz + 1]) continue;
                    float avgUnits = (_heights[gx, gz] + _heights[gx + 1, gz] + _heights[gx, gz + 1] + _heights[gx + 1, gz + 1]) * 0.25f;
                    var ramp = _renderMode == 2 ? MatRamp.Cyan : RampAt(avgUnits);
                    float em = _renderMode == 2 ? 0.80f : (ramp == MatRamp.Cyan ? 0.30f : 0.10f);
                    Vertex3D V(int x, int z) { float nh = NormH(x, z); return new Vertex3D(Rot(pos[x, z]), nrm[x, z], 0.62f + nh * 0.38f, em, ramp); }
                    var v00 = V(gx, gz); var v10 = V(gx + 1, gz); var v01 = V(gx, gz + 1); var v11 = V(gx + 1, gz + 1);
                    _raster.Triangle(_fb, v00, v01, v10, null, true);
                    _raster.Triangle(_fb, v10, v01, v11, null, true);
                }
        }

        DrawStandIns(Rot, cell, half);

        // the selected character: a pulsing cyan pillar and a spinning diamond, exactly where they stand
        bool heroOnMap = false;
        if (_hero is { } hero && CellOf(hero.Pos.X, hero.Pos.Z, out float hfx, out float hfz))
        {
            heroOnMap = true;
            float cy = LocalY(hfx, hfz);
            float pulse = 0.75f + MathF.Sin((float)_time * 5f) * 0.25f;
            float lx = hfx * cell - half, lz = hfz * cell - half;
            _raster.Box(_fb, Rot(new Vector3(lx, cy + 0.75f, lz)), new Vector3(0.06f, 0.75f, 0.06f), albedo: 1f, emissive: pulse, ramp: MatRamp.Cyan);
            _raster.Octahedron(_fb, Rot(new Vector3(lx, cy + 1.65f + MathF.Sin((float)_time * 3f) * 0.12f, lz)), 0.24f, (float)_time * 2.4f, albedo: 1f, emissive: 0.95f, ramp: MatRamp.Cyan);
        }

        if (_rgba is not null)
        {
            DrawMarkers();
            DrawCompass();
            DrawHud(heroOnMap);
            _rgba.Commit();
        }
        else _fb.Commit();
    }

    /// <summary>Real size of a place in metres (radius), from the game's town sizes (town 250 m, village 94 m, ruins 88 m, outpost ~60 m, fort ~110 m).</summary>
    static float PlaceRadiusM(TopoKind k) => k switch { TopoKind.Town => 250f, TopoKind.Village => 94f, TopoKind.Ruins => 88f, TopoKind.Fort => 110f, TopoKind.Outpost => 60f, _ => 0f };

    /// <summary>Little models standing on the ground where the game has a place: a walled town of houses round a tower, a village, an outpost, a fort with corner towers,
    /// and a ruined lab with a cyan core. Real size when the view is close enough, never smaller than a few pixels. Not the real buildings: stand-ins.</summary>
    void DrawStandIns(Func<Vector3, Vector3> Rot, float cell, float half)
    {
        float spanM = Span;
        if (spanM > 5000f) return;   // beyond this the icons do the work
        float localPerMetre = WorldSize / (2f * spanM);
        foreach (var b in _beacons)
        {
            float rM = PlaceRadiusM(b.Kind);
            if (rM <= 0f) continue;
            if (!CellOf(b.WorldXz.X, b.WorldXz.Y, out float fx, out float fz)) continue;
            int gx = Math.Clamp((int)MathF.Round(fx), 0, _n - 1), gz = Math.Clamp((int)MathF.Round(fz), 0, _n - 1);
            if (_off[gx, gz]) continue;
            float minS = b.Kind switch { TopoKind.Town => 0.2f, TopoKind.Fort => 0.16f, TopoKind.Ruins => 0.14f, TopoKind.Village => 0.11f, _ => 0.09f };
            float r = MathF.Max(rM * localPerMetre * 0.35f, minS);        // radius of the model, local units
            float baseY = LocalY(fx, fz);
            var c = new Vector3(fx * cell - half, baseY, fz * cell - half);
            uint seed = (uint)(b.WorldXz.X * 13f + b.WorldXz.Y * 7f) * 2654435761u + 12345u;
            float Rnd() { seed = seed * 1664525u + 1013904223u; return ((seed >> 8) & 0xFFFF) / 65535f; }
            void Block(float ox, float oz, float w, float h, float d, MatRamp ramp, float alb = 0.85f, float em = 0.1f) =>
                _raster.Box(_fb, Rot(c + new Vector3(ox, h * 0.5f, oz)), new Vector3(w, h * 0.5f, d), alb, em, ramp);
            switch (b.Kind)
            {
                case TopoKind.Town:
                {
                    // a ringed wall: posts round a circle, one keep in the middle
                    const int posts = 24;
                    for (int i = 0; i < posts; i++)
                    {
                        float a = i * (MathF.PI * 2f / posts);
                        Block(MathF.Cos(a) * r, MathF.Sin(a) * r, r * 0.13f, r * 0.2f, r * 0.13f, MatRamp.Steel, 1f, 0.15f);
                    }
                    Block(0, 0, r * 0.2f, r * 0.42f, r * 0.2f, MatRamp.Stone, 1f, 0.2f);
                    break;
                }
                case TopoKind.Village:
                    for (int i = 0; i < 5; i++)
                    {
                        float a = i * 1.2566f + Rnd() * 0.5f, rad = r * (0.2f + Rnd() * 0.6f);
                        Block(MathF.Cos(a) * rad, MathF.Sin(a) * rad, r * 0.15f, r * (0.2f + Rnd() * 0.15f), r * 0.15f, MatRamp.Stone, 0.7f);
                    }
                    break;
                case TopoKind.Outpost:
                    Block(0, 0, r * 0.2f, r * 0.5f, r * 0.2f, MatRamp.Steel);
                    Block(r * 0.6f, 0, r * 0.14f, r * 0.2f, r * 0.14f, MatRamp.Stone, 0.7f);
                    Block(-r * 0.6f, r * 0.3f, r * 0.14f, r * 0.16f, r * 0.14f, MatRamp.Stone, 0.7f);
                    break;
                case TopoKind.Fort:
                    for (int i = 0; i < 4; i++)
                    {
                        bool ns = (i & 1) == 0;
                        float sgn = i < 2 ? -1f : 1f;
                        Block(ns ? 0 : sgn * r, ns ? sgn * r : 0, ns ? r : r * 0.06f, r * 0.2f, ns ? r * 0.06f : r, MatRamp.Steel, 0.8f);   // the four walls
                    }
                    Block(0, 0, r * 0.22f, r * 0.3f, r * 0.22f, MatRamp.Steel);
                    break;
                case TopoKind.Ruins:
                    for (int i = 0; i < 16; i++)                                                             // a broken ring: stumps with gaps
                    {
                        if (i % 5 == 3 || i % 7 == 6) continue;
                        float a = i * (MathF.PI * 2f / 16);
                        Block(MathF.Cos(a) * r, MathF.Sin(a) * r, r * 0.16f, r * (0.06f + Rnd() * 0.2f), r * 0.16f, MatRamp.Steel, 0.75f);
                    }
                    Block(0, 0, r * 0.14f, r * 0.24f, r * 0.14f, MatRamp.Cyan, 1f, 0.7f);                    // the lab's core, glowing
                    break;
            }
        }
    }

    /// <summary>Where a world point lands on the screen now, standing on the ground (plus a lift), or false when it is off the map or off the picture.</summary>
    bool ScreenOf(float wx, float wz, float lift, out int sx, out int sy)
    {
        sx = sy = 0;
        if (!CellOf(wx, wz, out float fx, out float fz)) return false;
        int gx = Math.Clamp((int)MathF.Round(fx), 0, _n - 1), gz = Math.Clamp((int)MathF.Round(fz), 0, _n - 1);
        if (_off[gx, gz]) return false;
        var p = _rot(new Vector3(fx * _cell - _half, LocalY(fx, fz) + lift, fz * _cell - _half));
        if (!_raster.ProjectPoint(p, out float px, out float py, out _)) return false;
        sx = (int)MathF.Round(px);
        sy = (int)MathF.Round(py);
        return sx >= 3 && sx < 317 && sy >= 27 && sy < 196;
    }

    /// <summary>Towns, outposts, ruins, nests, forts, terminals and your squad, as icons with names where they fit.</summary>
    void DrawMarkers()
    {
        var g = _rgba!;
        float spanM = Span;
        // roads first, under the icons: the game's own road routes between places, in a dusty tan
        try
        {
            foreach (var road in _getRoads())
            {
                int px = 0, py = 0; bool have = false;
                foreach (var pt in road)
                {
                    bool ok = ScreenOf(pt.X, pt.Y, 0.04f, out int x, out int y);
                    if (ok && have) { Line(g, px, py, x, y, 214, 176, 108); }
                    have = ok; px = x; py = y;
                }
            }
        }
        catch (Exception e) when (e is not OutOfMemoryException) { }
        var shown = new List<(TopoBeacon B, int X, int Y)>();
        foreach (var b in _beacons)
            if (IconShown(b.Kind, spanM) && ScreenOf(b.WorldXz.X, b.WorldXz.Y, 0.12f, out int x, out int y)) shown.Add((b, x, y));
        // big places last, so they sit on top of the small ones
        shown.Sort((l, r) => LabelPriority(r.B.Kind).CompareTo(LabelPriority(l.B.Kind)));
        foreach (var (b, x, y) in shown) DrawIcon(g, b.Kind, x, y);

        // names: most important first; a name that would land on another is left out
        var placed = new List<(int X0, int Y0, int X1, int Y1)>();
        for (int i = shown.Count - 1; i >= 0; i--)
        {
            var (b, x, y) = shown[i];
            if (!NameShown(b.Kind, spanM) || string.IsNullOrWhiteSpace(b.Name)) continue;
            string t = b.Name.ToUpperInvariant();
            if (t.Length > 14) t = t[..14];
            int w = 6 * t.Length;
            int x0 = x + 6, y0 = y - 4;
            if (x0 + w > 316) x0 = x - 6 - w;
            var r = (x0 - 1, y0 - 1, x0 + w + 1, y0 + 9);
            bool clash = false;
            foreach (var q in placed)
                if (r.Item1 < q.X1 && r.Item3 > q.X0 && r.Item2 < q.Y1 && r.Item4 > q.Y0) { clash = true; break; }
            if (clash) continue;
            placed.Add(r);
            var (cr, cg, cb) = IconColour(b.Kind);
            UltimaAtlas.DrawText(g, x0 + 1, y0 + 1, t, 0, 0, 0);
            UltimaAtlas.DrawText(g, x0, y0, t, cr, cg, cb);
        }

        // the selected character, named, over everything
        if (_hero is { } h && ScreenOf(h.Pos.X, h.Pos.Z, 2.6f, out int hx, out int hy))
        {
            string n = h.Name.ToUpperInvariant();
            if (n.Length > 12) n = n[..12];
            int tx = Math.Clamp(hx - 3 * n.Length, 2, 318 - 6 * n.Length);
            UltimaAtlas.DrawText(g, tx + 1, hy - 13, n, 0, 0, 0);
            UltimaAtlas.DrawText(g, tx, hy - 14, n, 120, 255, 255);
        }
    }

    /// <summary>A compass rose that turns with the map: N, E, S, W where those directions point on the picture.</summary>
    void DrawCompass()
    {
        var g = _rgba!;
        const int cx = 296, cy = 46;
        UltimaAtlas.FillRect(g, cx - 18, cy - 18, 36, 36, 8, 14, 18);
        bool Dir(Vector3 d, out float ux, out float uy)
        {
            ux = uy = 0;
            if (!_raster.ProjectPoint(_rot(new Vector3(0, 0.3f, 0)), out float x0, out float y0, out _)) return false;
            if (!_raster.ProjectPoint(_rot(d * (_half * 0.5f) + new Vector3(0, 0.3f, 0)), out float x1, out float y1, out _)) return false;
            float dx = x1 - x0, dy = y1 - y0, len = MathF.Sqrt(dx * dx + dy * dy);
            if (len < 0.5f) return false;
            ux = dx / len; uy = dy / len;
            return true;
        }
        if (Dir(new Vector3(0, 0, 1), out float nx, out float ny))
        {
            Line(g, cx, cy, cx + (int)(nx * 11), cy + (int)(ny * 11), 245, 120, 90);
            UltimaAtlas.DrawText(g, cx + (int)(nx * 14) - 2, cy + (int)(ny * 14) - 3, "N", 255, 150, 110);
            UltimaAtlas.DrawText(g, cx - (int)(nx * 14) - 2, cy - (int)(ny * 14) - 3, "S", 140, 160, 150);
        }
        if (Dir(new Vector3(1, 0, 0), out float ex, out float ey))
        {
            Line(g, cx, cy, cx + (int)(ex * 9), cy + (int)(ey * 9), 120, 150, 140);
            UltimaAtlas.DrawText(g, cx + (int)(ex * 13) - 2, cy + (int)(ey * 13) - 3, "E", 170, 200, 185);
            UltimaAtlas.DrawText(g, cx - (int)(ex * 13) - 2, cy - (int)(ey * 13) - 3, "W", 140, 160, 150);
        }
    }

    void DrawHud(bool heroOnMap)
    {
        var rgba = _rgba!;
        // header: who and where they are, in words, then the two heights in metres
        UltimaAtlas.FillRect(rgba, 0, 0, 320, 24, 8, 16, 20);
        var r = HeroReadout();
        UltimaAtlas.DrawText(rgba, 4, 3, r?.State ?? "NO CHARACTER SELECTED", 110, 235, 225);
        UltimaAtlas.DrawText(rgba, 4, 13, r?.Height ?? "SELECT A CHARACTER, THEN PRESS C", 170, 215, 185);
        string right = "N = RED POST";
        if (!_liveTerrain) right = "SIM: NOT REAL TERRAIN";
        else if (_hero is { } hh && !heroOnMap)
        {
            float dx = (hh.Pos.X - _centerXz.X) / UnitsPerMetre, dz = (hh.Pos.Z - _centerXz.Y) / UnitsPerMetre;
            right = $"YOU: {Dist(MathF.Sqrt(dx * dx + dz * dz))} {Compass(dx, dz)} [C]";
        }
        UltimaAtlas.DrawText(rgba, 320 - 4 - 6 * right.Length, 3, right, 230, 150, 120);

        // footer, three lines: the colour key (height above sea level), the icon key, the keys
        UltimaAtlas.FillRect(rgba, 0, 196, 320, 34, 8, 14, 18);
        UltimaAtlas.DrawText(rgba, 4, 199, "HEIGHT ABOVE SEA:", 170, 215, 185);
        int x = 4 + 6 * 18;
        void Swatch(byte cr, byte cg, byte cb, string label)
        {
            UltimaAtlas.FillRect(rgba, x, 199, 8, 8, cr, cg, cb);
            UltimaAtlas.DrawText(rgba, x + 11, 199, label, 200, 220, 200);
            x += 11 + 6 * label.Length + 6;
        }
        Swatch(50, 220, 235, "SEA");
        Swatch(178, 122, 69, $"0-{BandLow:0}M");
        Swatch(128, 145, 160, $"{BandLow:0}-{BandHigh:0}M");
        Swatch(235, 46, 36, $"{BandHigh:0}M+");

        x = 4;
        void Key(TopoKind k, string label)
        {
            DrawIcon(rgba, k, x + 3, 213);
            UltimaAtlas.DrawText(rgba, x + 10, 209, label, 200, 220, 200);
            x += 10 + 6 * label.Length + 7;
        }
        Key(TopoKind.Town, "TOWN");
        Key(TopoKind.Village, "VILL");
        Key(TopoKind.Outpost, "OUTP");
        Key(TopoKind.Ruins, "RUIN");
        Key(TopoKind.Nest, "NEST");
        Key(TopoKind.Fort, "FORT");
        Key(TopoKind.Squad, "YOU");

        UltimaAtlas.DrawText(rgba, 4, 219, $"{ModeLabel} {Dist(Span)}  IJKL PAN  C HOME  ZX ZOOM  M WORLD", 120, 170, 140);
    }
}
