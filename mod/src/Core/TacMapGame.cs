// PZA's NarkOS: 2D CRT Phosphor Tactical War-Room Map ('tacmap' / 'radar').
// Author: PZA. Licence: GPLv3 or later. Game-free: compiles cleanly in offline checks and fuzz harnesses.
// Renders live squad movement vectors, persisted combat threat sectors, faction territory rings,
// Kenshi road corridors, a rotating radar sweep, and an interactive click-to-measure rangefinder
// onto the 320x230 RGBA CRT (with automatic 160x115 monochrome FrameBuffer fallback).
using System.Numerics;
using System.Text;

namespace PZA.NarkOS.Core;

/// <summary>One player character's live position and active path destination for the tactical radar.</summary>
public readonly record struct TacSquadUnit(string Name, Vector2 Pos, Vector2? Target, bool Selected, bool InCombat);

/// <summary>One recorded combat/KO threat sector persisted in NarkSave.</summary>
public sealed class TacThreat
{
    public float X;
    public float Z;
    public float Intensity;
    public int Skirmishes;
    public double LastGameHour;
    public string Label = "";
}

/// <summary>Immutable threat snapshot passed to TacMapGame.</summary>
public readonly record struct TacThreatView(float X, float Z, float Intensity, int Skirmishes, double LastGameHour, string Label);

/// <summary>
/// Pure, deterministic threat clustering, decay, serialization, and distance/ETA helpers for NarkOS 'tacmap'.
/// </summary>
public static class TacMapData
{
    public const string SaveKey = "tacmap";
    const uint Magic = 0x4E544D31; // "NTM1"
    const int Version = 1;

    public const float UnitsPerMetre = 10f;
    public const float ClusterRadius = 420f;
    public const double DecayHours = 72.0;
    public const int MaxThreats = 64;

    public const float WalkUnitsPerSec = 26f;
    public const float JogUnitsPerSec = 52f;
    public const float SprintUnitsPerSec = 88f;

    public static void RecordThreat(List<TacThreat> list, float x, float z, float weight, double gameHour, string label)
    {
        if (!float.IsFinite(x) || !float.IsFinite(z) || !float.IsFinite(weight) || weight <= 0f) return;
        float r2 = ClusterRadius * ClusterRadius;
        TacThreat? best = null;
        float bestD2 = r2;
        for (int i = 0; i < list.Count; i++)
        {
            var s = list[i];
            float dx = s.X - x, dz = s.Z - z;
            float d2 = dx * dx + dz * dz;
            if (d2 <= bestD2) { bestD2 = d2; best = s; }
        }
        if (best is not null)
        {
            float blend = Math.Clamp(weight / (best.Intensity + weight + 0.01f), 0.05f, 0.35f);
            best.X += (x - best.X) * blend;
            best.Z += (z - best.Z) * blend;
            best.Intensity = MathF.Min(10f, best.Intensity + weight);
            best.Skirmishes++;
            if (gameHour > best.LastGameHour) best.LastGameHour = gameHour;
            if (!string.IsNullOrWhiteSpace(label)) best.Label = label;
            return;
        }
        list.Add(new TacThreat { X = x, Z = z, Intensity = MathF.Min(10f, weight), Skirmishes = 1, LastGameHour = gameHour, Label = label ?? "" });
        if (list.Count > MaxThreats)
        {
            int oldest = 0;
            for (int i = 1; i < list.Count; i++)
                if (list[i].LastGameHour < list[oldest].LastGameHour) oldest = i;
            list.RemoveAt(oldest);
        }
    }

    public static void DecayThreats(List<TacThreat> list, double currentGameHour)
    {
        for (int i = list.Count - 1; i >= 0; i--)
        {
            double age = Math.Max(0.0, currentGameHour - list[i].LastGameHour);
            if (age >= DecayHours || list[i].Intensity * (1.0 - age / DecayHours) < 0.15)
                list.RemoveAt(i);
        }
    }

    public static float ThreatStrength(in TacThreatView t, double currentGameHour)
    {
        double age = Math.Max(0.0, currentGameHour - t.LastGameHour);
        if (age >= DecayHours) return 0f;
        float decay = (float)(1.0 - age / DecayHours);
        return Math.Clamp(Math.Clamp(t.Intensity / 4.5f, 0.25f, 1f) * decay, 0f, 1f);
    }

    public static byte[] SaveBytes(IReadOnlyList<TacThreat> list)
    {
        using var ms = new MemoryStream();
        using (var w = new BinaryWriter(ms, Encoding.UTF8, leaveOpen: true))
        {
            w.Write(Magic);
            w.Write(Version);
            w.Write(list.Count);
            for (int i = 0; i < list.Count; i++)
            {
                var t = list[i];
                w.Write(t.X); w.Write(t.Z); w.Write(t.Intensity); w.Write(t.Skirmishes); w.Write(t.LastGameHour); w.Write(t.Label ?? "");
            }
        }
        return ms.ToArray();
    }

    public static List<TacThreat> LoadBytes(byte[]? data)
    {
        var result = new List<TacThreat>();
        if (data is null || data.Length < 12) return result;
        try
        {
            using var r = new BinaryReader(new MemoryStream(data), Encoding.UTF8);
            if (r.ReadUInt32() != Magic || r.ReadInt32() != Version) return result;
            int n = Math.Clamp(r.ReadInt32(), 0, MaxThreats);
            for (int i = 0; i < n; i++)
            {
                float x = r.ReadSingle(), z = r.ReadSingle(), intensity = r.ReadSingle();
                int sk = r.ReadInt32();
                double hr = r.ReadDouble();
                string lbl = r.ReadString();
                if (float.IsFinite(x) && float.IsFinite(z) && float.IsFinite(intensity))
                    result.Add(new TacThreat { X = x, Z = z, Intensity = Math.Clamp(intensity, 0.1f, 10f), Skirmishes = Math.Max(1, sk), LastGameHour = hr, Label = lbl });
            }
        }
        catch (Exception e) when (e is IOException or EndOfStreamException or FormatException) { }
        return result;
    }

    public static string FormatDist(float worldUnits)
    {
        if (!float.IsFinite(worldUnits) || worldUnits < 0f) worldUnits = 0f;
        float m = worldUnits / UnitsPerMetre;
        return m >= 1000f ? $"{m / 1000f:0.00}km" : $"{MathF.Round(m):0}m";
    }

    public static string FormatEta(float worldUnits, float unitsPerSec)
    {
        if (!float.IsFinite(worldUnits) || worldUnits <= 0f || unitsPerSec <= 0.1f) return "<1m";
        float mins = worldUnits / unitsPerSec;
        if (mins < 1f) return "<1m";
        if (mins < 60f) return $"{MathF.Round(mins):0}m";
        int h = (int)(mins / 60f), m = (int)MathF.Round(mins - h * 60f);
        if (m >= 60) { h++; m -= 60; }
        return m == 0 ? $"{h}h" : $"{h}h{m:00}m";
    }

    public static int BearingDeg(Vector2 from, Vector2 to)
    {
        // Kenshi map: +X is East, -Z is North
        float dx = to.X - from.X;
        float dz = to.Y - from.Y;
        float rad = MathF.Atan2(dx, -dz);
        int deg = (int)MathF.Round(rad * (180f / MathF.PI));
        return ((deg % 360) + 360) % 360;
    }
}

public sealed class TacMapGame : IRealtimeSession
{
    const int W = 320, H = 230;
    const float WorldEdge = 147456f;
    static readonly float[] s_spansM = [250f, 750f, 2000f, 6000f, 15000f, 30000f];

    readonly FrameBuffer _fb = new();
    readonly RgbaBuffer? _rgba = RgbaBuffer.Enabled ? new(W, H) : null;

    readonly Func<TopoHero?> _getHero;
    readonly Func<IReadOnlyList<TopoBeacon>> _getBeacons;
    readonly Func<IReadOnlyList<Vector2[]>> _getRoads;
    readonly Func<IReadOnlyList<TacSquadUnit>> _getUnits;
    readonly Func<IReadOnlyList<TacThreatView>> _getThreats;
    readonly Func<double> _getGameHour;

    Vector2 _centerXz;
    int _spanIdx = 3; // default 6 km tactical sector
    bool _showSquads = true;
    bool _showThreats = true;
    bool _showTerritory = true;
    bool _showSweep = true;
    bool _rulerMode;
    int _palette; // 0 = Military Green, 1 = Amber, 2 = Ice Cyan
    bool _large = true;
    bool _done;
    double _time;
    double _sinceRefresh;

    TopoHero? _hero;
    IReadOnlyList<TopoBeacon> _beacons = [];
    IReadOnlyList<Vector2[]> _roads = [];
    IReadOnlyList<TacSquadUnit> _units = [];
    IReadOnlyList<TacThreatView> _threats = [];
    double _gameHour;

    Vector2? _rulerA;
    Vector2? _rulerB;

    public TacMapGame(
        Func<TopoHero?>? getHero = null,
        Func<IReadOnlyList<TopoBeacon>>? getBeacons = null,
        Func<IReadOnlyList<Vector2[]>>? getRoads = null,
        Func<IReadOnlyList<TacSquadUnit>>? getUnits = null,
        Func<IReadOnlyList<TacThreatView>>? getThreats = null,
        Func<double>? getGameHour = null)
    {
        _getHero = getHero ?? (() => null);
        _getBeacons = getBeacons ?? (() => []);
        _getRoads = getRoads ?? (() => []);
        _getUnits = getUnits ?? (() => []);
        _getThreats = getThreats ?? (() => []);
        _getGameHour = getGameHour ?? (() => 0.0);
        RefreshData();
        if (_hero is { } h) _centerXz = new Vector2(h.Pos.X, h.Pos.Z);
        Render();
    }

    public float SpanM => s_spansM[_spanIdx];
    public bool ShowSquads => _showSquads;
    public bool ShowThreats => _showThreats;
    public bool ShowTerritory => _showTerritory;
    public bool RulerActive => _rulerMode;

    public string Prompt => "tacmap> ";
    public bool Done => _done;
    public FrameBuffer? Frame => _rgba is null ? _fb : null;
    public RgbaBuffer? RgbaFrame => _rgba;
    public bool LargeScreen => _large;

    public string TopBar
    {
        get
        {
            string l1 = _showSquads ? "[1]SQD*" : "[1]SQD ";
            string l2 = _showThreats ? "[2]THR*" : "[2]THR ";
            string l3 = _showTerritory ? "[3]TER*" : "[3]TER ";
            string l4 = _rulerMode ? "[4]RUL*" : "[4]RUL ";
            return $" NARKOS TACMAP  {SpanM,5:0}m  {l1} {l2} {l3} {l4}  [+/-]ZOOM [Q]EXIT";
        }
    }

    public string HudLine
    {
        get
        {
            if (_rulerA is { } a && _rulerB is { } b)
            {
                float d = Vector2.Distance(a, b);
                int brg = TacMapData.BearingDeg(a, b);
                return $"RNG {TacMapData.FormatDist(d)} BRG {brg:000}d | W:{TacMapData.FormatEta(d, TacMapData.WalkUnitsPerSec)} J:{TacMapData.FormatEta(d, TacMapData.JogUnitsPerSec)} R:{TacMapData.FormatEta(d, TacMapData.SprintUnitsPerSec)}";
            }
            foreach (var u in _units)
            {
                if (u.Selected && u.Target is { } tgt)
                {
                    float d = Vector2.Distance(u.Pos, tgt);
                    return $"LEAD {u.Name}: {TacMapData.FormatDist(d)} ETA {TacMapData.FormatEta(d, TacMapData.JogUnitsPerSec)} | THR:{_threats.Count}  WASD:PAN C:HERO P:COL";
                }
            }
            return $"CTR ({_centerXz.X:0},{_centerXz.Y:0}) | SQD:{_units.Count} THR:{_threats.Count} | CLICK:RULER WASD:PAN C:HERO P:COL";
        }
    }

    public IEnumerable<Line> Start() => [new("NARKOS TACTICAL WAR-ROOM ONLINE — 1-4:LAYERS +/-:ZOOM CLICK:RULER Q:EXIT", Ink.Normal)];
    public IEnumerable<Line> Input(string line) => [];
    public void Close() => _done = true;

    public void Tick(double dt)
    {
        _time += Math.Clamp(dt, 0.0, 0.1);
        _sinceRefresh += dt;
        if (_sinceRefresh >= 0.45)
        {
            _sinceRefresh = 0;
            RefreshData();
        }
        Render();
    }

    public bool OnKey(char key)
    {
        float pan = SpanM * TacMapData.UnitsPerMetre * 0.22f;
        switch (char.ToLowerInvariant(key))
        {
            case 'q': case '\x1b': _done = true; return true;
            case 'w': _centerXz.Y = Math.Clamp(_centerXz.Y - pan, -WorldEdge, WorldEdge); break;
            case 's': _centerXz.Y = Math.Clamp(_centerXz.Y + pan, -WorldEdge, WorldEdge); break;
            case 'a': _centerXz.X = Math.Clamp(_centerXz.X - pan, -WorldEdge, WorldEdge); break;
            case 'd': _centerXz.X = Math.Clamp(_centerXz.X + pan, -WorldEdge, WorldEdge); break;
            case '+': case '=': case 'z': _spanIdx = Math.Max(0, _spanIdx - 1); break;
            case '-': case '_': case 'x': _spanIdx = Math.Min(s_spansM.Length - 1, _spanIdx + 1); break;
            case '1': _showSquads = !_showSquads; break;
            case '2': _showThreats = !_showThreats; break;
            case '3': _showTerritory = !_showTerritory; break;
            case '4':
                _rulerMode = !_rulerMode;
                if (!_rulerMode) { _rulerA = null; _rulerB = null; }
                break;
            case 'c':
                RefreshData();
                if (_hero is { } h) _centerXz = new Vector2(h.Pos.X, h.Pos.Z);
                break;
            case 'r': _showSweep = !_showSweep; break;
            case 'p': _palette = (_palette + 1) % 3; break;
            case 'f': _large = !_large; break;
        }
        Render();
        return false;
    }

    public void OnMouseClick(float nx, float ny)
    {
        var world = ScreenNormToWorld(nx, ny);
        if (!_rulerMode)
        {
            _rulerMode = true;
            _rulerA = world;
            _rulerB = null;
        }
        else if (_rulerA is null)
        {
            _rulerA = world;
        }
        else if (_rulerB is null)
        {
            _rulerB = world;
        }
        else
        {
            _rulerA = world;
            _rulerB = null;
        }
        Render();
    }

    public void OnMouseMove(float dx, float dy, bool dragging)
    {
        if (!dragging) return;
        float spanUnits = SpanM * TacMapData.UnitsPerMetre;
        _centerXz.X = Math.Clamp(_centerXz.X - dx * spanUnits, -WorldEdge, WorldEdge);
        _centerXz.Y = Math.Clamp(_centerXz.Y - dy * spanUnits, -WorldEdge, WorldEdge);
        Render();
    }

    void RefreshData()
    {
        _hero = _getHero();
        _beacons = _getBeacons();
        _roads = _getRoads();
        _units = _getUnits();
        _threats = _getThreats();
        _gameHour = _getGameHour();
    }

    Vector2 ScreenNormToWorld(float nx, float ny)
    {
        float spanUnits = SpanM * TacMapData.UnitsPerMetre;
        float aspect = (float)W / H;
        return new Vector2(_centerXz.X + nx * spanUnits * aspect, _centerXz.Y + ny * spanUnits);
    }

    (int X, int Y) WorldToPx(Vector2 world)
    {
        float spanUnits = SpanM * TacMapData.UnitsPerMetre;
        float aspect = (float)W / H;
        float nx = (world.X - _centerXz.X) / (spanUnits * aspect);
        float ny = (world.Y - _centerXz.Y) / spanUnits;
        int px = (int)MathF.Round((nx * 0.5f + 0.5f) * (W - 1));
        int py = (int)MathF.Round((ny * 0.5f + 0.5f) * (H - 1));
        return (px, py);
    }

    void Render()
    {
        if (_rgba is null)
        {
            RenderMono();
            return;
        }

        // Theme base colours: Military Green / Amber / Ice Cyan
        (byte bgR, byte bgG, byte bgB, byte priR, byte priG, byte priB, byte dimR, byte dimG, byte dimB) = _palette switch
        {
            1 => ((byte)12, (byte)8, (byte)4, (byte)255, (byte)184, (byte)64, (byte)84, (byte)54, (byte)18),
            2 => ((byte)5, (byte)11, (byte)16, (byte)96, (byte)228, (byte)255, (byte)24, (byte)70, (byte)88),
            _ => ((byte)5, (byte)14, (byte)8, (byte)76, (byte)238, (byte)118, (byte)20, (byte)68, (byte)34),
        };

        _rgba.Clear(bgR, bgG, bgB);

        // 1. Tactical coordinate grid
        int cx = W / 2, cy = H / 2;
        for (int x = 20; x < W; x += 32)
            for (int y = 0; y < H; y += 2) _rgba.SetPixel(x, y, dimR, dimG, dimB);
        for (int y = 20; y < H; y += 32)
            for (int x = 0; x < W; x += 2) _rgba.SetPixel(x, y, dimR, dimG, dimB);

        // Concentric radar range rings
        DrawCircle(cx, cy, 44, dimR, dimG, dimB);
        DrawCircle(cx, cy, 88, dimR, dimG, dimB);

        // Rotating phosphor radar sweep arm
        if (_showSweep)
        {
            float ang = (float)(_time * 0.85 % MathF.Tau);
            int sx = cx + (int)(MathF.Cos(ang) * 115f);
            int sy = cy + (int)(MathF.Sin(ang) * 115f);
            DrawLine(cx, cy, sx, sy, (byte)(priR / 2), (byte)(priG / 2), (byte)(priB / 2));
        }

        // 2. Roads & Faction Territory layer
        if (_showTerritory)
        {
            for (int i = 0; i < _roads.Count; i++)
            {
                var road = _roads[i];
                for (int k = 1; k < road.Length; k++)
                {
                    var a = WorldToPx(road[k - 1]);
                    var b = WorldToPx(road[k]);
                    if ((a.X < -20 && b.X < -20) || (a.X > W + 20 && b.X > W + 20) || (a.Y < -20 && b.Y < -20) || (a.Y > H + 20 && b.Y > H + 20))
                        continue;
                    DrawLine(a.X, a.Y, b.X, b.Y, (byte)(dimR + 18), (byte)(dimG + 26), (byte)(dimB + 14));
                }
            }

            float pxPerWorld = (H * 0.5f) / (SpanM * TacMapData.UnitsPerMetre);
            for (int i = 0; i < _beacons.Count; i++)
            {
                var b = _beacons[i];
                if (b.Kind == TopoKind.Squad) continue;
                var p = WorldToPx(b.WorldXz);
                if (p.X < -16 || p.X >= W + 16 || p.Y < -16 || p.Y >= H + 16) continue;

                (byte r, byte g, byte bl, int worldRad) = b.Kind switch
                {
                    TopoKind.Town => (priR, priG, priB, 6800),
                    TopoKind.Village => ((byte)180, (byte)220, (byte)120, 4400),
                    TopoKind.Outpost => ((byte)120, (byte)220, (byte)255, 3800),
                    TopoKind.Fort => ((byte)245, (byte)150, (byte)70, 3600),
                    TopoKind.Ruins => ((byte)220, (byte)170, (byte)255, 2200),
                    TopoKind.Terminal => ((byte)255, (byte)245, (byte)120, 1800),
                    _ => (dimR, dimG, dimB, 1800)
                };

                int rad = Math.Clamp((int)(worldRad * pxPerWorld), 4, 32);
                if (b.Kind is TopoKind.Town or TopoKind.Village or TopoKind.Outpost or TopoKind.Fort)
                    DrawCircle(p.X, p.Y, rad, (byte)(r / 2), (byte)(g / 2), (byte)(bl / 2));

                DrawDot(p.X, p.Y, b.Kind == TopoKind.Town ? 2 : 1, r, g, bl);
            }
        }

        // 3. Combat / Threat Heatmap layer
        if (_showThreats)
        {
            float pulse = 0.72f + 0.28f * MathF.Sin((float)_time * 4.5f);
            for (int i = 0; i < _threats.Count; i++)
            {
                var t = _threats[i];
                float str = TacMapData.ThreatStrength(t, _gameHour);
                if (str <= 0.05f) continue;
                var p = WorldToPx(new Vector2(t.X, t.Z));
                if (p.X < -18 || p.X >= W + 18 || p.Y < -18 || p.Y >= H + 18) continue;

                int rad = Math.Clamp((int)(6 + t.Intensity * 2.2f), 6, 22);
                byte rr = (byte)Math.Clamp(255 * str * pulse, 90, 255);
                byte gg = (byte)Math.Clamp(72 * str, 18, 95);
                DrawCircle(p.X, p.Y, rad, rr, gg, 24);
                if (rad > 8) DrawCircle(p.X, p.Y, rad / 2, rr, (byte)(gg + 25), 32);
                DrawCross(p.X, p.Y, 3, 255, 90, 60);
            }
        }

        // 4. Live Squad Units & Route Vectors
        if (_showSquads)
        {
            for (int i = 0; i < _units.Count; i++)
            {
                var u = _units[i];
                var p = WorldToPx(u.Pos);
                byte ur = u.InCombat ? (byte)255 : (u.Selected ? (byte)255 : (byte)110);
                byte ug = u.InCombat ? (byte)80 : (u.Selected ? (byte)230 : (byte)245);
                byte ub = u.InCombat ? (byte)60 : (u.Selected ? (byte)95 : (byte)255);

                if (u.Target is { } tgt)
                {
                    var q = WorldToPx(tgt);
                    DrawDashedLine(p.X, p.Y, q.X, q.Y, 4, 3, ur, ug, ub);
                    DrawCross(q.X, q.Y, 2, ur, ug, ub);
                }
                DrawDot(p.X, p.Y, u.Selected ? 2 : 1, ur, ug, ub);
            }
        }

        // 5. Interactive CRT Rangefinder Ruler
        if (_rulerA is { } ra)
        {
            var pa = WorldToPx(ra);
            DrawCross(pa.X, pa.Y, 4, 255, 224, 96);
            if (_rulerB is { } rb)
            {
                var pb = WorldToPx(rb);
                DrawDashedLine(pa.X, pa.Y, pb.X, pb.Y, 5, 3, 255, 224, 96);
                DrawCross(pb.X, pb.Y, 4, 255, 224, 96);
            }
        }

        // Center reticle & North indicator
        DrawCross(cx, cy, 3, priR, priG, priB);
        DrawLine(W - 14, 18, W - 14, 8, priR, priG, priB);
        DrawLine(W - 14, 8, W - 17, 12, priR, priG, priB);
        DrawLine(W - 14, 8, W - 11, 12, priR, priG, priB);

        _rgba.Commit();
    }

    void RenderMono()
    {
        _fb.Clear(0);
        int cx = FrameBuffer.Width / 2, cy = FrameBuffer.Height / 2;
        _fb[cx, cy] = 15;
        for (int i = 0; i < _units.Count; i++)
        {
            var p = WorldToPx(_units[i].Pos);
            _fb[p.X / 2, p.Y / 2] = 15;
        }
        _fb.Commit();
    }

    void DrawDot(int cx, int cy, int r, byte red, byte grn, byte blu)
    {
        for (int dy = -r; dy <= r; dy++)
            for (int dx = -r; dx <= r; dx++)
                if (dx * dx + dy * dy <= r * r)
                    _rgba!.SetPixel(cx + dx, cy + dy, red, grn, blu);
    }

    void DrawCross(int cx, int cy, int r, byte red, byte grn, byte blu)
    {
        for (int d = -r; d <= r; d++)
        {
            _rgba!.SetPixel(cx + d, cy, red, grn, blu);
            _rgba.SetPixel(cx, cy + d, red, grn, blu);
        }
    }

    void DrawCircle(int cx, int cy, int radius, byte red, byte grn, byte blu)
    {
        int x = radius, y = 0, err = 1 - radius;
        while (x >= y)
        {
            _rgba!.SetPixel(cx + x, cy + y, red, grn, blu);
            _rgba.SetPixel(cx + y, cy + x, red, grn, blu);
            _rgba.SetPixel(cx - y, cy + x, red, grn, blu);
            _rgba.SetPixel(cx - x, cy + y, red, grn, blu);
            _rgba.SetPixel(cx - x, cy - y, red, grn, blu);
            _rgba.SetPixel(cx - y, cy - x, red, grn, blu);
            _rgba.SetPixel(cx + y, cy - x, red, grn, blu);
            _rgba.SetPixel(cx + x, cy - y, red, grn, blu);
            y++;
            if (err < 0) err += 2 * y + 1;
            else { x--; err += 2 * (y - x) + 1; }
        }
    }

    void DrawLine(int x0, int y0, int x1, int y1, byte red, byte grn, byte blu)
    {
        int dx = Math.Abs(x1 - x0), sx = x0 < x1 ? 1 : -1;
        int dy = -Math.Abs(y1 - y0), sy = y0 < y1 ? 1 : -1;
        int err = dx + dy;
        int steps = 0;
        while (steps++ < 640)
        {
            _rgba!.SetPixel(x0, y0, red, grn, blu);
            if (x0 == x1 && y0 == y1) break;
            int e2 = 2 * err;
            if (e2 >= dy) { err += dy; x0 += sx; }
            if (e2 <= dx) { err += dx; y0 += sy; }
        }
    }

    void DrawDashedLine(int x0, int y0, int x1, int y1, int dash, int gap, byte red, byte grn, byte blu)
    {
        int dx = Math.Abs(x1 - x0), sx = x0 < x1 ? 1 : -1;
        int dy = -Math.Abs(y1 - y0), sy = y0 < y1 ? 1 : -1;
        int err = dx + dy;
        int period = Math.Max(1, dash + gap);
        int steps = 0;
        while (steps < 640)
        {
            if (steps % period < dash)
                _rgba!.SetPixel(x0, y0, red, grn, blu);
            if (x0 == x1 && y0 == y1) break;
            int e2 = 2 * err;
            if (e2 >= dy) { err += dy; x0 += sx; }
            if (e2 <= dx) { err += dx; y0 += sy; }
            steps++;
        }
    }
}
