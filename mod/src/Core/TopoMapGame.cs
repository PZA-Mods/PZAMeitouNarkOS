// PZA's NarkOS: 3D Holographic Terrain & Voxel Map ('map' / 'topo') — samples live Kenshi heightmap onto the 320x230 PSX CRT.
// Author: PZA. Licence: GPLv3 or later. Game-free: compiles cleanly in offline checks and fuzz harnesses.
using System.Numerics;

namespace PZA.NarkOS.Core;

/// <summary>What a map marker is: sets its icon, colour and when its name shows.</summary>
public enum TopoKind { Town, Village, Outpost, Ruins, Nest, Fort, Poi, Terminal, Squad }

public readonly record struct TopoBeacon(string Name, Vector2 WorldXz, TopoKind Kind);

/// <summary>The selected character: name and world position (x, y up, z), all in game units (1 unit = 0.1 m).</summary>
public readonly record struct TopoHero(string Name, Vector3 Pos);

/// <summary>One Dustlife war place for the 3D war layer (game-free; coordinates in world units, 10 units = 1 m).</summary>
public readonly record struct TopoWarPlace(
    string Town,
    string Node,
    string Name,
    string Kind,
    string HolderKey,
    string HolderName,
    bool Besieged,
    float X,
    float Z);

/// <summary>One marching Dustlife warband (single-player DustlifeView.Current or multiplayer snapshot extra).</summary>
public readonly record struct TopoWarBand(
    string FactionKey,
    string FactionName,
    float X,
    float Z,
    int Size,
    bool LiveSquad);

/// <summary>One known planned Dustlife attack (DustlifeView.Plans).</summary>
public readonly record struct TopoWarPlan(
    string FactionKey,
    string FactionName,
    string TargetName,
    float X,
    float Z,
    double InHours);

/// <summary>Snapshot of Dustlife's war state passed into TopoMapGame (game-free).</summary>
public readonly record struct TopoWarState(
    bool Available,
    bool Active,
    IReadOnlyList<TopoWarPlace> Places,
    IReadOnlyList<TopoWarBand>? Bands = null,
    IReadOnlyList<TopoWarPlan>? Plans = null)
{
    public static readonly TopoWarState Unavailable = new(false, false, []);
}

/// <summary>One live walking SupplyLines caravan (EconomyApi.Caravans with live X/Z).</summary>
public readonly record struct TopoCaravan(
    string Faction,
    string From,
    string To,
    string Good,
    int Amount,
    bool Smuggler,
    float X,
    float Z);

/// <summary>Snapshot of SupplyLines' live caravans passed into TopoMapGame (game-free).</summary>
public readonly record struct TopoCaravanState(bool Available, bool Active, IReadOnlyList<TopoCaravan> Caravans)
{
    public static readonly TopoCaravanState Unavailable = new(false, false, []);
}

public sealed class TopoMapGame : IRealtimeSession, IMapPick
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
    readonly Func<TopoWarState> _getWar;
    readonly Func<TopoCaravanState> _getCaravans;

    readonly float[,] _heights = new float[MaxN, MaxN];
    readonly bool[,] _off = new bool[MaxN, MaxN];   // cells outside the world: not drawn
    int _n = MeshN;       // grid size of the current mode
    readonly List<TopoBeacon> _beacons = [];
    TopoWarState _war = TopoWarState.Unavailable;
    TopoCaravanState _caravans = TopoCaravanState.Unavailable;
    readonly Dictionary<string, int> _factionSlot = new(StringComparer.Ordinal);
    readonly Dictionary<string, char> _factionTag = new(StringComparer.Ordinal);
    readonly HashSet<char> _usedTags = [];
    bool _warLayer;
    bool _caravanLayer;
    double _sinceWar, _sinceCaravans;
    const int MaxWarPlaces = 2048;
    const int MaxCaravans = 512;

    static readonly (byte R, byte G, byte B)[] s_factionPalette =
    [
        (245, 200, 65),  // gold
        (235, 75, 65),   // crimson
        (75, 225, 240),  // cyan
        (95, 225, 115),  // emerald
        (195, 125, 245), // violet
        (245, 145, 55),  // orange
        (115, 175, 250), // sky
        (190, 235, 75),  // lime
        (245, 105, 195), // magenta
        (220, 195, 145), // sand
        (245, 130, 120), // coral
        (115, 240, 195), // mint
    ];
    Vector2 _centerXz;     // the map's centre, world units (x, z)
    float _minH, _maxH;
    bool _liveTerrain;
    TopoHero? _hero;       // the selected character, refreshed twice a second
    float? _heroGround;    // the ground under them (the camera rig's GroundAt), units
    bool _dirty;           // the view moved: resample soon (throttled)
    double _sinceSample, _sinceHero, _sinceHoverLook;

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
        Func<IReadOnlyList<Vector2[]>>? getRoads = null,
        Func<TopoWarState>? getWar = null,
        bool warMode = false,
        Func<TopoCaravanState>? getCaravans = null,
        bool caravanMode = false)
    {
        _getHero = getHero ?? (() => null);
        _sampleHeight = sampleHeight ?? ((_, _) => null);
        _getBeacons = getBeacons ?? (() => []);
        _getRoads = getRoads ?? (() => []);
        _getWar = getWar ?? (() => TopoWarState.Unavailable);
        _getCaravans = getCaravans ?? (() => TopoCaravanState.Unavailable);
        _warLayer = warMode;
        _caravanLayer = caravanMode;
        RefreshHero();
        if (warMode)
        {
            _spanIdx = 4;               // world zoom (15 km radius, 29.5 km across)
            _centerXz = Vector2.Zero;
        }
        else if (_hero is { } h)
        {
            _centerXz = new Vector2(h.Pos.X, h.Pos.Z);
        }
        RefreshWar();
        if (caravanMode) RefreshCaravans();
        Resample();
        Render();
    }

    public bool WarLayer => _warLayer;
    public int WarHeldCount { get; private set; }
    public int WarSiegeCount { get; private set; }
    public string WarStatusLine { get; private set; } = "";
    /// <summary>Returns the stable palette colour assigned to a faction key for this session (for checks).</summary>
    public (byte R, byte G, byte B) FactionColourOf(string holderKey) => s_factionPalette[FactionSlot(holderKey, holderKey)];
    /// <summary>Returns the monochrome-readable 1-char badge assigned to a faction key for this session (for checks).</summary>
    public char FactionBadgeOf(string holderKey) => _factionTag.TryGetValue(holderKey, out char ch) ? ch : '?';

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

    public string Prompt => _warLayer ? "map3d> " : "map> ";
    public bool Done => _done;
    public bool LargeScreen => _large;
    public FrameBuffer? Frame => _rgba is null ? _fb : null;
    public RgbaBuffer? RgbaFrame => _rgba;

    string ModeLabel => _renderMode switch { 0 => "VOXEL", 1 => "MESH", _ => "WIRE" };

    public string HudLine => _bannerTimer > 0 && _banner.Length > 0
        ? _banner
        : _hovered is { } at ? $" {MapPick.Format(at)}   SHIFT+CLICK: COPY + STRIKE TARGET"
        : _warLayer && WarStatusLine.Length > 0 ? " " + WarStatusLine + " | T WAR  IJKL PAN  ZX ZOOM  Q"
        : " " + (HeroReadout() is { } r ? r.State + " " + r.Height : "NO CHARACTER") + " | T WAR IJKL PAN C HOME ZX ZOOM Q";

    public IEnumerable<Line> Start() => [];
    public IEnumerable<Line> Input(string line) => [];
    public void Close() => _done = true;

    void Flash(string msg) { _banner = msg; _bannerTimer = 1.6; }

    // ---- coordinates off the picture ------------------------------------------------------------------------------------------------------

    /// <summary>A Shift+clicked spot (world x, z): the game side copies it and sets the strike target, and answers with the banner's words.</summary>
    public Func<Vector2, string>? Picked;
    Vector2? _hovered;
    float _hoverU = -1f, _hoverV = -1f;

    public void Hover(float u, float v)
    {
        _hoverU = u;
        _hoverV = v;
        _hovered = WorldAt(u, v, out var at) ? at : null;
    }

    public void ShiftClick(float u, float v)
    {
        if (_done || !WorldAt(u, v, out var at)) return;
        _autoOrbit = false;
        Flash(Picked?.Invoke(at) ?? " " + MapPick.Format(at));
        _bannerTimer = 3.0;
    }

    /// <summary>Where a world point stands in the picture now (u, v 0..1), for the offline check. False off the map.</summary>
    public bool PlaceOf(Vector2 world, out float u, out float v)
    {
        u = v = -1f;
        if (_rot is null || !CellOf(world.X, world.Y, out float fx, out float fz)) return false;
        var p = _rot(new Vector3(fx * _cell - _half, LocalY(fx, fz), fz * _cell - _half));
        if (!_raster.ProjectPoint(p, out float px, out float py, out _)) return false;
        u = px / (_rgba?.Width ?? FrameBuffer.Width);
        v = py / (_rgba?.Height ?? FrameBuffer.Height);
        return true;
    }

    /// <summary>The ground under a place of the picture (u, v 0..1): the front-most triangle of the terrain mesh drawn there. False over the
    /// header or footer, the sky, or ground outside the world.</summary>
    public bool WorldAt(float u, float v, out Vector2 world)
    {
        world = default;
        if (!(u >= 0f && u < 1f && v >= 0f && v < 1f) || _rot is null) return false;
        float w = _rgba?.Width ?? FrameBuffer.Width, h = _rgba?.Height ?? FrameBuffer.Height;
        float px = u * w, py = v * h;
        if (_rgba is not null && (py < 24f || py >= 196f)) return false;   // the header and the legend lie over the land
        int n = _n;
        var at = new (float X, float Y, float Depth, bool Ok)[n * n];
        for (int gz = 0; gz < n; gz++)
            for (int gx = 0; gx < n; gx++)
            {
                var p = _rot(new Vector3(gx * _cell - _half, NormH(gx, gz) * HeightScale, gz * _cell - _half));
                bool ok = _raster.ProjectPoint(p, out float x, out float y, out float depth) && depth > 0f;
                at[gz * n + gx] = (x, y, depth, ok && !_off[gx, gz]);
            }
        float best = float.MaxValue, bestX = 0f, bestZ = 0f;
        void Try(int ax, int az, int bx, int bz, int cx, int cz)
        {
            var a = at[az * n + ax]; var b = at[bz * n + bx]; var c = at[cz * n + cx];
            if (!a.Ok || !b.Ok || !c.Ok) return;
            float area = (b.X - a.X) * (c.Y - a.Y) - (c.X - a.X) * (b.Y - a.Y);
            if (MathF.Abs(area) < 1e-6f) return;
            float wb = ((px - a.X) * (c.Y - a.Y) - (c.X - a.X) * (py - a.Y)) / area;
            float wc = ((b.X - a.X) * (py - a.Y) - (px - a.X) * (b.Y - a.Y)) / area;
            float wa = 1f - wb - wc;
            if (wa < -1e-4f || wb < -1e-4f || wc < -1e-4f) return;
            // perspective: what is straight on the ground is not straight on the screen
            float ia = wa / a.Depth, ib = wb / b.Depth, ic = wc / c.Depth, sum = ia + ib + ic;
            float depth = 1f / sum;
            if (!(depth < best)) return;
            best = depth;
            bestX = (ax * ia + bx * ib + cx * ic) / sum;
            bestZ = (az * ia + bz * ib + cz * ic) / sum;
        }
        for (int gz = 0; gz < n - 1; gz++)
            for (int gx = 0; gx < n - 1; gx++)
            {
                Try(gx, gz, gx + 1, gz, gx + 1, gz + 1);
                Try(gx, gz, gx + 1, gz + 1, gx, gz + 1);
            }
        if (best == float.MaxValue) return false;
        float span = SpanUnits;
        world = new Vector2(_centerXz.X + (bestX / (n - 1) * 2f - 1f) * span, _centerXz.Y - (bestZ / (n - 1) * 2f - 1f) * span);
        return MathF.Abs(world.X) <= WorldEdge && MathF.Abs(world.Y) <= WorldEdge;
    }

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
            case 't':
                _warLayer = !_warLayer;
                if (_warLayer) RefreshWar();
                Flash(_warLayer ? " WAR LAYER: ON" : " WAR LAYER: OFF");
                break;
            case 'g':
                _caravanLayer = !_caravanLayer;
                if (_caravanLayer) RefreshCaravans();
                Flash(_caravanLayer ? " CARAVAN LAYER: ON" : " CARAVAN LAYER: OFF");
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
        if (_warLayer && (_sinceWar += dt) >= 1.0) { _sinceWar = 0; RefreshWar(); }
        if (_caravanLayer && (_sinceCaravans += dt) >= 1.0) { _sinceCaravans = 0; RefreshCaravans(); }
        if (_dirty && _sinceSample >= 0.12) Resample();   // a held pan key resamples a few times a second, not on every repeat
        Render();
        if (_hoverU >= 0f && (_sinceHoverLook += dt) >= 0.15) { _sinceHoverLook = 0; Hover(_hoverU, _hoverV); }   // the land moved under the pointer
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
        if (_warLayer && _rgba is null) DrawWar3DFallback(Rot, cell, half);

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
            if (_warLayer) DrawWarOverlay();
            if (_caravanLayer) DrawCaravanOverlay();
            DrawCompass();
            DrawHud(heroOnMap);
            _rgba.Commit();
        }
        else _fb.Commit();
    }

    // ---- Dustlife 3D war layer & SupplyLines live caravans --------------------------------------------------------------------------------

    public bool CaravanLayer => _caravanLayer;
    public int CaravanCount { get; private set; }
    public int WarBandCount { get; private set; }
    public int WarPlanCount { get; private set; }

    void RefreshWar()
    {
        try { _war = _getWar(); }
        catch (Exception e) when (e is not OutOfMemoryException) { _war = TopoWarState.Unavailable; }
    }

    void RefreshCaravans()
    {
        try { _caravans = _getCaravans(); }
        catch (Exception e) when (e is not OutOfMemoryException) { _caravans = TopoCaravanState.Unavailable; }
    }

    static string CleanLabel(string? raw, int maxLen)
    {
        if (string.IsNullOrWhiteSpace(raw)) return "";
        Span<char> buf = stackalloc char[Math.Min(maxLen, raw.Length)];
        int n = 0;
        for (int i = 0; i < raw.Length && n < buf.Length; i++)
        {
            char ch = raw[i];
            if (ch < ' ' || ch > '~') continue;
            buf[n++] = char.ToUpperInvariant(ch);
        }
        return new string(buf[..n]).Trim();
    }

    int FactionSlot(string key, string displayName)
    {
        if (_factionSlot.TryGetValue(key, out int slot)) return slot;
        // Stable deterministic hash into palette; prefer an unused slot if one exists so top holders stay distinct
        uint h = 2166136261u;
        for (int i = 0; i < key.Length; i++) h = (h ^ key[i]) * 16777619u;
        int start = (int)(h % (uint)s_factionPalette.Length);
        slot = start;
        for (int k = 0; k < s_factionPalette.Length; k++)
        {
            int cand = (start + k) % s_factionPalette.Length;
            if (!_factionSlot.ContainsValue(cand)) { slot = cand; break; }
        }
        _factionSlot[key] = slot;

        // Assign a distinct 1-char monochrome-readable badge from the faction's display name (or key)
        string clean = CleanLabel(displayName, 24);
        if (clean.Length == 0) clean = CleanLabel(key, 24);
        char tag = '?';
        for (int i = 0; i < clean.Length; i++)
        {
            char c = clean[i];
            if (char.IsAsciiLetterOrDigit(c) && _usedTags.Add(c)) { tag = c; break; }
        }
        if (tag == '?')
        {
            const string fallback = "0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZ";
            for (int i = 0; i < fallback.Length; i++)
                if (_usedTags.Add(fallback[i])) { tag = fallback[i]; break; }
        }
        _factionTag[key] = tag;
        return slot;
    }

    /// <summary>3D columns in the 160x115 fallback framebuffer when RgbaBuffer is unavailable.</summary>
    void DrawWar3DFallback(Func<Vector3, Vector3> Rot, float cell, float half)
    {
        if (!_war.Available || !_war.Active || _war.Places is null) return;
        int count = Math.Min(_war.Places.Count, MaxWarPlaces);
        for (int i = 0; i < count; i++)
        {
            var p = _war.Places[i];
            if (string.IsNullOrWhiteSpace(p.HolderKey) || !float.IsFinite(p.X) || !float.IsFinite(p.Z)) continue;
            if (MathF.Abs(p.X) > WorldEdge || MathF.Abs(p.Z) > WorldEdge) continue;
            if (!CellOf(p.X, p.Z, out float fx, out float fz)) continue;
            int gx = Math.Clamp((int)MathF.Round(fx), 0, _n - 1), gz = Math.Clamp((int)MathF.Round(fz), 0, _n - 1);
            if (_off[gx, gz]) continue;
            float baseY = LocalY(fx, fz);
            float h = string.Equals(p.Kind, "base", StringComparison.OrdinalIgnoreCase) ? 0.55f : 0.35f;
            var ramp = p.Besieged ? MatRamp.Crimson : (MatRamp)(FactionSlot(p.HolderKey, p.HolderName) % 4);
            _raster.Box(_fb, Rot(new Vector3(fx * cell - half, baseY + h * 0.5f, fz * cell - half)),
                new Vector3(0.05f, h * 0.5f, 0.05f), albedo: 1f, emissive: p.Besieged ? 0.95f : 0.55f, ramp: ramp);
        }
    }

    static void DrawRing(RgbaBuffer g, int cx, int cy, int radius, byte r, byte gr, byte b)
    {
        const int segs = 20;
        int px = cx + radius, py = cy;
        for (int i = 1; i <= segs; i++)
        {
            float a = i * (MathF.PI * 2f / segs);
            int nx = cx + (int)MathF.Round(MathF.Cos(a) * radius);
            int ny = cy + (int)MathF.Round(MathF.Sin(a) * radius);
            Line(g, px, py, nx, ny, r, gr, b);
            px = nx; py = ny;
        }
    }

    /// <summary>Draws held-place flags/columns, pulsing siege rings, and the top-holders legend (readable in both colour and monochrome).</summary>
    void DrawWarOverlay()
    {
        var g = _rgba!;
        WarHeldCount = 0;
        WarSiegeCount = 0;
        WarBandCount = 0;
        WarPlanCount = 0;
        if (!_war.Available)
        {
            WarStatusLine = "WAR LAYER: DUSTLIFE NOT LOADED";
            UltimaAtlas.FillRect(g, 4, 27, 196, 13, 10, 16, 20);
            UltimaAtlas.DrawText(g, 7, 30, WarStatusLine, 240, 195, 110);
            return;
        }
        var places = _war.Places;
        var bands = _war.Bands;
        var plans = _war.Plans;
        bool anyData = (places is { Count: > 0 }) || (bands is { Count: > 0 }) || (plans is { Count: > 0 });
        if (!_war.Active || !anyData)
        {
            WarStatusLine = "WAR LAYER: NO ACTIVE WAR";
            UltimaAtlas.FillRect(g, 4, 27, 160, 13, 10, 16, 20);
            UltimaAtlas.DrawText(g, 7, 30, WarStatusLine, 240, 195, 110);
            return;
        }

        int limit = places is null ? 0 : Math.Min(places.Count, MaxWarPlaces);
        var counts = new Dictionary<string, (string Name, int Held, int Sieges)>(StringComparer.Ordinal);
        var valid = new List<TopoWarPlace>();

        for (int i = 0; i < limit; i++)
        {
            var p = places![i];
            if (!float.IsFinite(p.X) || !float.IsFinite(p.Z) || MathF.Abs(p.X) > WorldEdge || MathF.Abs(p.Z) > WorldEdge) continue;
            string hk = p.HolderKey ?? "";
            bool hasHolder = !string.IsNullOrWhiteSpace(hk);
            if (hasHolder)
            {
                WarHeldCount++;
                string disp = string.IsNullOrWhiteSpace(p.HolderName) ? hk : p.HolderName;
                if (counts.TryGetValue(hk, out var cur))
                    counts[hk] = (cur.Name, cur.Held + 1, cur.Sieges + (p.Besieged ? 1 : 0));
                else
                    counts[hk] = (disp, 1, p.Besieged ? 1 : 0);
                if (p.Besieged) WarSiegeCount++;
                valid.Add(p);
            }
            else if (p.Besieged)
            {
                WarSiegeCount++;
                valid.Add(p);
            }
        }

        if (WarHeldCount == 0 && WarSiegeCount == 0 && (bands is null || bands.Count == 0) && (plans is null || plans.Count == 0))
        {
            WarStatusLine = "WAR LAYER: NO HELD PLACES";
            UltimaAtlas.FillRect(g, 4, 27, 166, 13, 10, 16, 20);
            UltimaAtlas.DrawText(g, 7, 30, WarStatusLine, 240, 195, 110);
            return;
        }

        // Assign palette slots & monochrome tags biggest holders first so top factions never exhaust A-Z/0-9
        var ranked = counts
            .OrderByDescending(kv => kv.Value.Held)
            .ThenBy(kv => kv.Key, StringComparer.Ordinal)
            .ToList();
        foreach (var kv in ranked) FactionSlot(kv.Key, kv.Value.Name);

        var visible = new List<(TopoWarPlace P, int X, int Y, int Slot)>();
        foreach (var p in valid)
        {
            if (!ScreenOf(p.X, p.Z, 0.14f, out int sx, out int sy)) continue;
            int slot = string.IsNullOrWhiteSpace(p.HolderKey) ? -1 : FactionSlot(p.HolderKey, p.HolderName);
            visible.Add((p, sx, sy, slot));
        }

        WarStatusLine = $"WAR: {WarHeldCount} HELD, {WarSiegeCount} SIEGE{(WarSiegeCount == 1 ? "" : "S")}";

        // Draw columns / flags per held place (sort by Y so closer markers draw in front)
        visible.Sort((a, b) => a.Y.CompareTo(b.Y));
        bool wide = Span > 5000f;   // at world zoom, slim columns + compact flags keep terrain readable
        float pulse = 0.5f + 0.5f * MathF.Sin((float)_time * 6f);
        int siegeR = 6 + (int)MathF.Round(pulse * 5f);

        foreach (var (p, sx, sy, slot) in visible)
        {
            if (slot >= 0)
            {
                var (cr, cg, cb) = s_factionPalette[slot];
                bool isBase = string.Equals(p.Kind, "base", StringComparison.OrdinalIgnoreCase);
                bool isRes = string.Equals(p.Kind, "resource", StringComparison.OrdinalIgnoreCase);

                if (wide && !isBase && !p.Besieged)
                {
                    // Slim coloured column for minor territory/resource/lair at world zoom so terrain shows through
                    int ch = isRes ? 6 : 4;
                    int ty = Math.Max(26, sy - ch);
                    UltimaAtlas.FillRect(g, sx - 1, ty, 3, sy - ty + 1, 0, 0, 0);
                    UltimaAtlas.FillRect(g, sx, ty, 1, sy - ty + 1, cr, cg, cb);
                }
                else
                {
                    int poleH = wide ? (isBase ? 9 : 7) : (isBase ? 13 : isRes ? 10 : 8);
                    int topY = Math.Max(26, sy - poleH);

                    // Dark shadow + vertical flagpole + bright base pip
                    UltimaAtlas.FillRect(g, sx - 1, topY, 3, sy - topY + 1, 0, 0, 0);
                    UltimaAtlas.FillRect(g, sx, topY, 1, sy - topY + 1, 235, 235, 235);
                    UltimaAtlas.FillRect(g, sx - 1, sy - 1, 3, 2, cr, cg, cb);

                    // Pennant flag in faction colour with dark border + monochrome-readable pattern/tag
                    int fw = wide ? 5 : (isBase ? 9 : 7);
                    int fh = wide ? 4 : (isBase ? 7 : 5);
                    UltimaAtlas.FillRect(g, sx + 1, topY - 1, fw + 2, fh + 2, 0, 0, 0);
                    UltimaAtlas.FillRect(g, sx + 1, topY, fw, fh, cr, cg, cb);
                    if ((slot & 1) == 1) UltimaAtlas.FillRect(g, sx + 1, topY + fh / 2, fw, 1, 15, 15, 15);
                    if ((slot & 2) == 2) UltimaAtlas.FillRect(g, sx + 1 + fw / 2, topY, 1, fh, 250, 250, 250);
                    if (!wide && isBase && _factionTag.TryGetValue(p.HolderKey, out char tag))
                    {
                        int tx = sx + fw + 3, ty = topY;
                        if (tx + 6 < 316)
                        {
                            UltimaAtlas.DrawText(g, tx + 1, ty + 1, tag.ToString(), 0, 0, 0);
                            UltimaAtlas.DrawText(g, tx, ty, tag.ToString(), cr, cg, cb);
                        }
                    }
                }
            }

            if (p.Besieged)
            {
                // Pulsing siege ring (double ring + '!' marker so monochrome mode clearly distinguishes sieges)
                DrawRing(g, sx, sy, siegeR + 1, 0, 0, 0);
                DrawRing(g, sx, sy, siegeR, 255, (byte)(70 + (int)(pulse * 120)), 50);
                if (siegeR >= 8) DrawRing(g, sx, sy, Math.Max(3, siegeR - 3), 255, 240, 210);
                UltimaAtlas.DrawText(g, sx - 2, sy - 19, "!", 0, 0, 0);
                UltimaAtlas.DrawText(g, sx - 3, sy - 20, "!", 255, 245, 120);
            }
        }

        // Marching Dustlife war bands (chevrons in faction colour; bright white core if live squad)
        if (bands is { Count: > 0 })
        {
            int blim = Math.Min(bands.Count, MaxWarPlaces);
            for (int i = 0; i < blim; i++)
            {
                var b = bands[i];
                if (!float.IsFinite(b.X) || !float.IsFinite(b.Z) || MathF.Abs(b.X) > WorldEdge || MathF.Abs(b.Z) > WorldEdge) continue;
                WarBandCount++;
                if (!ScreenOf(b.X, b.Z, 0.16f, out int bx, out int by)) continue;
                int slot = string.IsNullOrWhiteSpace(b.FactionKey) ? 0 : FactionSlot(b.FactionKey, b.FactionName);
                var (cr, cg, cb) = s_factionPalette[slot];
                UltimaAtlas.FillRect(g, bx - 3, by - 2, 7, 5, 0, 0, 0);
                UltimaAtlas.FillRect(g, bx - 2, by - 1, 5, 3, cr, cg, cb);
                if (b.LiveSquad) UltimaAtlas.FillRect(g, bx - 1, by, 3, 1, 255, 255, 255);
            }
        }

        // Planned attacks (pulsing target crosshair)
        if (plans is { Count: > 0 })
        {
            int plim = Math.Min(plans.Count, 128);
            byte pb = (byte)(130 + (int)(pulse * 125));
            for (int i = 0; i < plim; i++)
            {
                var pl = plans[i];
                if (!float.IsFinite(pl.X) || !float.IsFinite(pl.Z) || MathF.Abs(pl.X) > WorldEdge || MathF.Abs(pl.Z) > WorldEdge) continue;
                WarPlanCount++;
                if (!ScreenOf(pl.X, pl.Z, 0.18f, out int px, out int py)) continue;
                Line(g, px - 4, py, px + 4, py, 255, pb, 70);
                Line(g, px, py - 4, px, py + 4, 255, pb, 70);
            }
        }

        // Short legend of the biggest holders (top 5)
        var top = ranked.Take(5).ToList();

        int extraRows = (WarSiegeCount > 0 ? 1 : 0) + (WarBandCount > 0 ? 1 : 0) + (WarPlanCount > 0 ? 1 : 0);
        int rows = top.Count + extraRows;
        int boxW = 114, boxH = 14 + rows * 10;
        UltimaAtlas.FillRect(g, 3, 26, boxW, boxH, 8, 13, 17);
        UltimaAtlas.FillRect(g, 3, 26, boxW, 1, 90, 135, 120);
        UltimaAtlas.DrawText(g, 6, 29, "WAR HOLDERS", 150, 225, 200);

        int ly = 39;
        foreach (var kv in top)
        {
            int slot = FactionSlot(kv.Key, kv.Value.Name);
            var (cr, cg, cb) = s_factionPalette[slot];
            char tag = _factionTag.GetValueOrDefault(kv.Key, '?');
            string nm = CleanLabel(kv.Value.Name, 9);
            if (nm.Length == 0) nm = CleanLabel(kv.Key, 9);

            UltimaAtlas.FillRect(g, 6, ly, 7, 7, cr, cg, cb);
            if ((slot & 1) == 1) UltimaAtlas.FillRect(g, 6, ly + 3, 7, 1, 15, 15, 15);
            UltimaAtlas.DrawText(g, 15, ly, $"{tag} {nm,-9} {kv.Value.Held,2}", 225, 235, 225);
            ly += 10;
        }
        if (WarSiegeCount > 0)
        {
            byte sb = (byte)(150 + (int)(pulse * 105));
            UltimaAtlas.DrawText(g, 6, ly, $"[!] {WarSiegeCount} BESIEGED", 255, sb, 90);
            ly += 10;
        }
        if (WarBandCount > 0)
        {
            UltimaAtlas.DrawText(g, 6, ly, $"[^] {WarBandCount} MARCHING", 170, 235, 255);
            ly += 10;
        }
        if (WarPlanCount > 0)
        {
            UltimaAtlas.DrawText(g, 6, ly, $"[+] {WarPlanCount} PLANNED", 255, 200, 110);
        }
    }

    /// <summary>Draws live walking SupplyLines caravans (gold diamonds; magenta/cyan for smugglers) when [G] is toggled on.</summary>
    void DrawCaravanOverlay()
    {
        var g = _rgba!;
        CaravanCount = 0;
        if (!_caravans.Available)
        {
            UltimaAtlas.FillRect(g, 122, 27, 150, 13, 10, 16, 20);
            UltimaAtlas.DrawText(g, 125, 30, "CARAVANS: NO SUPPLY", 240, 195, 110);
            return;
        }
        var list = _caravans.Caravans;
        if (!_caravans.Active || list is null || list.Count == 0)
        {
            UltimaAtlas.FillRect(g, 122, 27, 116, 13, 10, 16, 20);
            UltimaAtlas.DrawText(g, 125, 30, "CARAVANS: NONE", 180, 205, 185);
            return;
        }
        int lim = Math.Min(list.Count, MaxCaravans);
        for (int i = 0; i < lim; i++)
        {
            var c = list[i];
            if (!float.IsFinite(c.X) || !float.IsFinite(c.Z) || MathF.Abs(c.X) > WorldEdge || MathF.Abs(c.Z) > WorldEdge) continue;
            CaravanCount++;
            if (!ScreenOf(c.X, c.Z, 0.16f, out int cx, out int cy)) continue;
            byte cr = c.Smuggler ? (byte)255 : (byte)250;
            byte cg = c.Smuggler ? (byte)110 : (byte)220;
            byte cb = c.Smuggler ? (byte)230 : (byte)70;
            // Crisp diamond icon with dark border
            for (int dy = -2; dy <= 2; dy++)
            {
                int w = 2 - Math.Abs(dy);
                UltimaAtlas.FillRect(g, cx - w - 1, cy + dy, 2 * w + 3, 1, 0, 0, 0);
                UltimaAtlas.FillRect(g, cx - w, cy + dy, 2 * w + 1, 1, cr, cg, cb);
            }
        }
        UltimaAtlas.FillRect(g, 122, 27, 94, 13, 10, 16, 20);
        UltimaAtlas.DrawText(g, 125, 30, $"CARAVANS: {CaravanCount}", 250, 225, 100);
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

        UltimaAtlas.DrawText(rgba, 4, 219, $"{ModeLabel} {Dist(Span)}  T WAR{(_warLayer ? "*" : "")} G CAR{(_caravanLayer ? "*" : "")}  IJKL PAN  ZX ZOOM", 120, 170, 140);
    }
}
