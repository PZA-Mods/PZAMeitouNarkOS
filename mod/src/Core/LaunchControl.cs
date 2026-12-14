// PZA's NarkOS: the 'strike' program, launch control for a ballistic missile, game-free. Author: PZA. Licence: GPLv3 or later.
// The user, 2026-12-13: a module to launch a ballistic missile across the map, usable with the map later. The missile, its silo, flight,
// blast and kill cam belong to PZA's Stobe's Foundry (found by type name, IMissiles is its door); this is the console side: pick a
// target (typed "X, Z" as PZA's Map Coordinates copies them, or a town), confirm, count down in game time, launch, report.
// The map (or anything else) plugs in through SetTarget.
using System.Globalization;
using System.Numerics;

namespace PZA.NarkOS.Core;

public readonly record struct SiloInfo(int Id, Vector3 Position, bool Ready, float SecondsToReady);

/// <summary>State as the launch system gives it: 1 preparing, 2 in flight, 3 impact, 4 failed.</summary>
public readonly record struct MissileState(int State, Vector3 Position, float SecondsToImpact, Vector3 Target);

public interface IMissiles
{
    /// <summary>The launch system is installed.</summary>
    bool Present { get; }
    IReadOnlyList<SiloInfo> Silos();
    bool CanLaunch(int silo, Vector3 target, out string why);
    /// <summary>The missile's id, or 0 when refused.</summary>
    int Launch(int silo, Vector3 target);
    MissileState? Status(int missile);
}

public sealed class LaunchControl(IMissiles missiles, Func<IReadOnlyList<TopoBeacon>> places)
{
    public const int CountdownTicks = 300, ConfirmTicks = 900, LostTicks = 300;     // 10 s, 30 s and 10 s of game time at 30 ticks a second
    const float WorldEdge = 147456f, UnitsPerMetre = 10f;
    const int ListRows = 14;

    enum Phase { Idle, Armed, Countdown, Flying }
    Phase _phase;
    long _tick, _until, _seenAt;
    int _silo;                     // 0: the first ready one
    int _launchSilo, _missile, _secondsSaid;
    Vector3? _target;
    string _targetName = "";
    TopoBeacon[] _listed = [];
    MissileState? _last;
    readonly Queue<Line> _notices = new();

    /// <summary>The game log: every command, target and launch (a strike that lands wrong must be traceable).</summary>
    public Action<string>? Log { get; set; }

    public bool HasTarget => _target is not null;
    public Vector3 Target => _target ?? default;
    public bool CountingDown => _phase == Phase.Countdown;
    public bool Flying => _phase == Phase.Flying;

    /// <summary>A new world: nothing armed, nothing in flight.</summary>
    public void Reset()
    {
        _phase = Phase.Idle;
        _target = null;
        _targetName = "";
        _silo = 0;
        _missile = 0;
        _last = null;
        _listed = [];
        _notices.Clear();
    }

    /// <summary>Set the target (the map's door). False for a point outside the world or while a launch is under way.</summary>
    public bool SetTarget(float x, float z, string name = "")
    {
        if (_phase is Phase.Countdown or Phase.Flying) return false;
        if (!float.IsFinite(x) || !float.IsFinite(z) || MathF.Abs(x) > WorldEdge || MathF.Abs(z) > WorldEdge) return false;
        _target = new Vector3(x, 0, z);
        _targetName = name;
        _phase = Phase.Idle;
        Log?.Invoke($"strike: target set to {At(Target)} ({Where(x, z)})");
        return true;
    }

    /// <summary>Lines the terminal should show on its own (countdown, launch, impact).</summary>
    public bool TryNotice(out Line line) => _notices.TryDequeue(out line);

    /// <summary>Every frame with the world's tick: the countdown and the missile's status. A paused game holds both.</summary>
    public void Tick(long tick)
    {
        _tick = tick;
        if (_phase == Phase.Armed && tick > _until) { _phase = Phase.Idle; Say("strike: not confirmed in time, disarmed.", Ink.Dim); }
        else if (_phase == Phase.Countdown)
        {
            int left = (int)Math.Ceiling((_until - tick) / 30.0);
            if (left > 0)
            {
                if (left != _secondsSaid && (left <= 3 || left == 5)) Say($"strike: launch in {left}...", Ink.Bright);
                _secondsSaid = left;
                return;
            }
            Fire();
        }
        else if (_phase == Phase.Flying && tick >= _until)
        {
            _until = tick + 15;
            var s = missiles.Status(_missile);
            if (s is null)
            {
                if (tick - _seenAt > LostTicks) { _phase = Phase.Idle; _last = null; Say("strike: telemetry lost.", Ink.Inverse); }
                return;
            }
            _seenAt = tick;
            _last = s;
            if (s.Value.State == 3) { _phase = Phase.Idle; Say($"strike: IMPACT at {At(s.Value.Target)}.", Ink.Inverse); }
            else if (s.Value.State == 4) { _phase = Phase.Idle; Say("strike: MISSILE FAILED.", Ink.Inverse); }
        }
    }

    void Fire()
    {
        _phase = Phase.Idle;
        if (_target is not { } t) return;
        if (!missiles.CanLaunch(_launchSilo, t, out string why)) { Say("strike: launch aborted: " + why, Ink.Inverse); return; }
        int id = missiles.Launch(_launchSilo, t);
        Log?.Invoke($"strike: silo {_launchSilo} launch at {At(t)} ({Where(t.X, t.Z)}): missile {id}");
        if (id <= 0) { Say("strike: launch refused by the silo.", Ink.Inverse); return; }
        _missile = id;
        _last = null;
        _until = _seenAt = _tick;
        _phase = Phase.Flying;
        Say($"strike: MISSILE AWAY. 'watch strike status' follows it.", Ink.Inverse);
    }

    void Say(string text, Ink ink)
    {
        if (_notices.Count < 32) _notices.Enqueue(new Line(text, ink));
    }

    /// <summary>'strike [silos | towns [name] | silo n | target ... | launch | confirm | abort | status]'.</summary>
    public IEnumerable<Line> Run(IReadOnlyList<string> args)
    {
        if (!missiles.Present)
            return [new("strike: no launch system on this network.", Ink.Inverse),
                    new("(PZA's Stobe's Foundry with a missile silo provides one.)", Ink.Dim)];
        string verb = args.Count > 0 ? args[0].ToLowerInvariant() : "status";
        if (verb != "status") Log?.Invoke("strike: typed '" + string.Join(' ', args) + "'");
        var rest = args.Skip(1).ToArray();
        return verb switch
        {
            "silos" => Silos(),
            "towns" => Towns(string.Join(' ', rest)),
            "silo" => PickSilo(rest),
            "target" => PickTarget(rest),
            "launch" => Arm(),
            "confirm" => Confirm(),
            "abort" => Abort(),
            "status" => Status(),
            _ => Help(),
        };
    }

    static IEnumerable<Line> Help() =>
    [
        new("STRIKE: ballistic missile launch control", Ink.Bright),
        new(" strike silos              your built silos", Ink.Normal),
        new(" strike silo <n>           use silo n", Ink.Normal),
        new(" strike towns [name]       numbered places", Ink.Normal),
        new(" strike target X, Z        map coordinates", Ink.Normal),
        new(" strike target <town|#n>   a town, or a number from 'towns'", Ink.Normal),
        new(" strike launch             arm, then 'strike confirm'", Ink.Normal),
        new(" strike abort | status", Ink.Normal),
    ];

    IEnumerable<Line> Silos()
    {
        var silos = missiles.Silos();
        if (silos.Count == 0) return [new("strike: no silo built.", Ink.Dim)];
        var outp = new List<Line> { new($"SILOS ({silos.Count})", Ink.Bright) };
        for (int i = 0; i < Math.Min(silos.Count, ListRows); i++)
        {
            var s = silos[i];
            string state = s.Ready ? "READY" : s.SecondsToReady >= 0 ? $"ready in {s.SecondsToReady:0}s" : "needs a missile";
            outp.Add(new($" {i + 1,2}{(i + 1 == _silo ? "*" : " ")} at {At(s.Position),-18} {state}", s.Ready ? Ink.Bright : Ink.Dim));
        }
        return outp;
    }

    IEnumerable<Line> PickSilo(string[] rest)
    {
        var silos = missiles.Silos();
        if (rest.Length == 0 || !int.TryParse(rest[0], out int n) || n < 1 || n > silos.Count)
            return [new($"strike: silo 1 to {silos.Count} ('strike silos').", Ink.Inverse)];
        _silo = n;
        return [new($"strike: silo {n} selected.", Ink.Bright)];
    }

    IEnumerable<Line> Towns(string filter)
    {
        _listed = [.. places()
            .Where(p => p.Kind is TopoKind.Town or TopoKind.Village or TopoKind.Outpost or TopoKind.Fort or TopoKind.Ruins && p.Name.Length > 0)
            .Where(p => p.Name.Contains(filter, StringComparison.OrdinalIgnoreCase))
            .OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase)
            .Take(ListRows)];
        if (_listed.Length == 0) return [new("strike: no place by that name.", Ink.Dim)];
        var outp = new List<Line>();
        for (int i = 0; i < _listed.Length; i++)
            outp.Add(new($" #{i + 1,-2} {Cut(_listed[i].Name, 28),-28} {At(_listed[i].WorldXz)}", Ink.Normal));
        if (_listed.Length == ListRows) outp.Add(new(" (more: 'strike towns <part of a name>')", Ink.Dim));
        return outp;
    }

    IEnumerable<Line> PickTarget(string[] rest)
    {
        if (_phase is Phase.Countdown or Phase.Flying) return [new("strike: a launch is under way ('strike status').", Ink.Inverse)];
        if (rest.Length == 0) return [new("strike: target X, Z  |  target <town>  |  target #n", Ink.Inverse)];
        string text = string.Join(' ', rest);
        if (Coordinates(text, out float x, out float z))
            return SetTarget(x, z) ? Targeted() : [new("strike: that point is off the world.", Ink.Inverse)];
        if (rest.Length == 1 && rest[0].StartsWith('#'))
        {
            if (!int.TryParse(rest[0].AsSpan(1), out int n) || n < 1 || n > _listed.Length) return [new("strike: no such number ('strike towns').", Ink.Inverse)];
            SetTarget(_listed[n - 1].WorldXz.X, _listed[n - 1].WorldXz.Y, _listed[n - 1].Name);
            return Targeted();
        }
        var named = places().Where(p => p.Name.Length > 0 && p.Name.Contains(text, StringComparison.OrdinalIgnoreCase)).ToArray();
        var exact = named.Where(p => p.Name.Equals(text, StringComparison.OrdinalIgnoreCase)).ToArray();
        if (exact.Length > 0) named = exact;
        if (named.Length == 0) return [new($"strike: no place called '{Cut(text, 30)}'.", Ink.Inverse)];
        if (named.Select(p => p.Name).Distinct().Count() > 1 || named.Length > 1)
            return [new($"strike: {named.Length} places match; 'strike towns {Cut(text, 30)}' and pick a #.", Ink.Inverse)];
        SetTarget(named[0].WorldXz.X, named[0].WorldXz.Y, named[0].Name);
        return Targeted();
    }

    /// <summary>"X, Z", "X,Z" or "X Z": two numbers.</summary>
    public static bool Coordinates(string text, out float x, out float z)
    {
        x = z = 0;
        var parts = text.Split([',', ' '], StringSplitOptions.RemoveEmptyEntries);
        return parts.Length == 2
            && float.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out x)
            && float.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out z)
            && float.IsFinite(x) && float.IsFinite(z);
    }

    IEnumerable<Line> Targeted()
    {
        var outp = new List<Line>
        {
            new($"TARGET: {(_targetName.Length > 0 ? _targetName + " " : "")}{At(Target)}", Ink.Bright),
            new($"TARGET: {Where(Target.X, Target.Z)}", Ink.Bright),
        };
        // north is negative Z: a lost minus sign puts a strike on the far side of the map, so say when the mirrored point is a town
        if (Nearest(Target.X, Target.Z) is { Metres: > 300 } && Nearest(Target.X, -Target.Z) is { Metres: <= 300 } mirrored)
            outp.Add(new($"CHECK THE SIGN: {At(new Vector2(Target.X, -Target.Z))} would be {Cut(mirrored.Name, 24)}.", Ink.Inverse));
        outp.Add(new("'strike launch' to arm.", Ink.Dim));
        return outp;
    }

    (string Name, float Metres, Vector2 At)? Nearest(float x, float z)
    {
        (string, float, Vector2)? best = null;
        float bestSq = float.MaxValue;
        foreach (var p in places())
        {
            if (p.Kind is not (TopoKind.Town or TopoKind.Village or TopoKind.Outpost or TopoKind.Fort or TopoKind.Ruins) || p.Name.Length == 0) continue;
            float d = Vector2.DistanceSquared(p.WorldXz, new Vector2(x, z));
            if (d < bestSq) { bestSq = d; best = (p.Name, MathF.Sqrt(d) / UnitsPerMetre, p.WorldXz); }
        }
        return best;
    }

    /// <summary>A point in words: "at Stack", or "1.2 km NE of Stack" (north is negative Z).</summary>
    public string Where(float x, float z)
    {
        if (Nearest(x, z) is not { } n) return "open country";
        if (n.Metres <= 150) return "at " + Cut(n.Name, 28);
        string far = n.Metres < 1000 ? string.Create(CultureInfo.InvariantCulture, $"{n.Metres:0} m")
            : string.Create(CultureInfo.InvariantCulture, $"{n.Metres / 1000f:0.0} km");
        return $"{far} {LabScanner.Bearing(n.At.X, n.At.Y, x, z)} of {Cut(n.Name, 28)}";
    }

    /// <summary>The chosen silo, else the first ready one (0 when there is none).</summary>
    int SiloId(IReadOnlyList<SiloInfo> silos)
    {
        if (_silo >= 1 && _silo <= silos.Count) return silos[_silo - 1].Id;
        foreach (var s in silos) if (s.Ready) return s.Id;
        return silos.Count > 0 ? silos[0].Id : 0;
    }

    IEnumerable<Line> Arm()
    {
        if (_phase is Phase.Countdown or Phase.Flying) return [new("strike: a launch is under way.", Ink.Inverse)];
        if (_target is not { } t) return [new("strike: no target ('strike target ...').", Ink.Inverse)];
        var silos = missiles.Silos();
        if (silos.Count == 0) return [new("strike: no silo built.", Ink.Inverse)];
        int id = SiloId(silos);
        if (!missiles.CanLaunch(id, t, out string why)) return [new("strike: cannot launch: " + why, Ink.Inverse)];
        var from = silos.First(s => s.Id == id).Position;
        float km = Vector2.Distance(new(from.X, from.Z), new(t.X, t.Z)) / UnitsPerMetre / 1000f;
        _launchSilo = id;
        _phase = Phase.Armed;
        _until = _tick + ConfirmTicks;
        return [new($"ARMED. Target {(_targetName.Length > 0 ? _targetName + " " : "")}{At(t)}, {km.ToString("0.0", CultureInfo.InvariantCulture)} km.", Ink.Inverse),
                new("'strike confirm' launches. 'strike abort' stands down. (30 s)", Ink.Bright)];
    }

    IEnumerable<Line> Confirm()
    {
        if (_phase != Phase.Armed) return [new("strike: nothing armed ('strike launch').", Ink.Dim)];
        _phase = Phase.Countdown;
        _until = _tick + CountdownTicks;
        _secondsSaid = 0;
        return [new("LAUNCH SEQUENCE STARTED: 10 seconds. 'strike abort' stops it.", Ink.Inverse)];
    }

    IEnumerable<Line> Abort()
    {
        if (_phase == Phase.Flying) return [new("strike: it has left the silo. There is no recall.", Ink.Inverse)];
        if (_phase == Phase.Idle) return [new("strike: nothing to abort.", Ink.Dim)];
        _phase = Phase.Idle;
        return [new("strike: stood down.", Ink.Bright)];
    }

    IEnumerable<Line> Status()
    {
        var outp = new List<Line>();
        if (_phase == Phase.Flying && _last is { } m)
            outp.Add(new(m.State == 1 ? "SILO OPENING..." : $"IN FLIGHT  now {At(m.Position)}  impact in {Math.Max(0, m.SecondsToImpact):0}s", Ink.Inverse));
        else if (_phase == Phase.Flying) outp.Add(new("LAUNCHING...", Ink.Inverse));
        else if (_phase == Phase.Countdown) outp.Add(new($"COUNTDOWN: {Math.Max(0, (int)Math.Ceiling((_until - _tick) / 30.0))}s", Ink.Inverse));
        else if (_phase == Phase.Armed) outp.Add(new("ARMED: 'strike confirm'", Ink.Inverse));
        else if (_last is { State: 3 } done) outp.Add(new($"LAST STRIKE: impact at {At(done.Target)}.", Ink.Bright));
        outp.Add(new(_target is { } t ? $"Target: {(_targetName.Length > 0 ? _targetName + " " : "")}{At(t)}" : "Target: none ('strike target')", Ink.Normal));
        var silos = missiles.Silos();
        outp.Add(new($"Silos: {silos.Count}, ready {silos.Count(s => s.Ready)}    'strike help'", Ink.Dim));
        return outp;
    }

    static string At(Vector3 v) => At(new Vector2(v.X, v.Z));
    static string At(Vector2 v) => string.Create(CultureInfo.InvariantCulture, $"{MathF.Round(v.X):0}, {MathF.Round(v.Y):0}");
    static string Cut(string s, int n) => s.Length <= n ? s : s[..n];
}
