// PZA's NarkOS: outpost remote gate control ('gate') and perimeter sensor early-warning radar ('alerts'). Author: PZA. Licence: GPLv3 or later.
// Idea by aaallleeeccc (2026-12-07): remotely open/close/lock your outpost's gates via Meitou's deterministic ToggleDoorsOrder /
// ToggleDoorLocksOrder commands, and scan around built NarkOS terminals for approaching non-player groups / raids.
using System.Numerics;
using Meitou.Modding;
using Meitou.Simulation;
using Meitou.Simulation.Construction;
using Meitou.Simulation.Locks;
using PZA.NarkOS.Core;

namespace PZA.NarkOS.Meitou;

public static class BaseControl
{
    public sealed record GateView(string BuildingId, string Label, bool Open, bool Locked, Vector3 Position, Quaternion Rotation, bool IsGate, int Faction = -1);
    public sealed record ContactGroup(string NodeName, string Bearing, float Distance, int Count, int Faction = -1);

    static readonly object s_lock = new();
    static GateView[] s_gates = [];
    static ContactGroup[] s_alerts = [];
    static long s_nextSample;

    public static IReadOnlyList<GateView> Gates { get { lock (s_lock) return s_gates; } }

    public static IReadOnlyList<ContactGroup> Alerts { get { lock (s_lock) return s_alerts; } }

    /// <summary>A joined player's copy of the server's lists (NetLink).</summary>
    public static void TakeRemote(GateView[] gates, ContactGroup[] alerts)
    {
        lock (s_lock) { s_gates = gates; s_alerts = alerts; }
    }

    public static void Reset()
    {
        lock (s_lock) { s_gates = []; s_alerts = []; s_nextSample = 0; }
    }

    /// <summary>Snapshot player outpost doors/gates and nearby non-player clusters around terminals (~1 Hz on SlowWorld).</summary>
    public static void Sample(World world, ConstructionSystem? construction, int cores)
    {
        if (world.Tick < s_nextSample) return;
        s_nextSample = world.Tick + (long)MathF.Max(1, MathF.Round(1.5f / MathF.Max(1e-3f, world.TickSeconds)));

        try
        {
            var gates = new List<GateView>();
            foreach (var site in world.Buildings.All)
            {
                if (!site.Complete || site.Destroyed || site.Ruined) continue;
                if (site.LevelTown is not null) continue;   // player-built outpost structures only (skip NPC town doors)
                var fixtures = world.Fixtures.OfBuilding(site.Id);
                bool hasDoor = false, anyOpen = false, anyLocked = false;
                foreach (var f in fixtures)
                {
                    if (f.Kind != FixtureKind.Door) continue;
                    hasDoor = true;
                    if (f.OpenAmount > 0.5f) anyOpen = true;
                    if (f.Lock?.Locked == true) anyLocked = true;
                }
                if (!hasDoor) continue;
                string rawName = !string.IsNullOrWhiteSpace(site.Name) ? site.Name : site.Record;
                string label = !string.IsNullOrWhiteSpace(site.CustomName) ? site.CustomName! : rawName;
                bool isGate = rawName.Contains("gate", StringComparison.OrdinalIgnoreCase)
                    || label.Contains("gate", StringComparison.OrdinalIgnoreCase);
                gates.Add(new GateView(site.Id, label, anyOpen, anyLocked, site.Position, site.Rotation, isGate, site.Owner));
            }
            // Put real defensive gates first so 'gate 1' and CCTV channels always hit gates before interior building doors
            gates.Sort((a, b) => b.IsGate.CompareTo(a.IsGate));

            // Perimeter sensor radar around every built terminal (or operator fallback)
            var nodes = new List<(string Name, Vector3 Pos, int Faction)>();
            foreach (var t in TerminalSystem.View) nodes.Add((t.Name, t.Position, t.Faction));
            if (nodes.Count == 0 && LabProbe.AnchorXz is { } axz) nodes.Add(("local", new Vector3(axz.X, 0f, axz.Y), -1));

            float range = 1200f + 400f * Compute.Used(cores);
            float rangeSq = range * range;
            var alerts = new List<ContactGroup>();
            var table = world.Characters;

            foreach (var (name, npos, owner) in nodes)
            {
                var buckets = new Dictionary<string, (int Count, float MinDist)>(StringComparer.Ordinal);
                for (int s = 0; s < table.HighWater; s++)
                {
                    if (!table.Next[s].Alive || table.Cold(s) is { IsPlayer: true }) continue;
                    var p = table.Next[s].Position;
                    float dx = p.X - npos.X, dz = p.Z - npos.Z;
                    float d2 = dx * dx + dz * dz;
                    if (d2 > rangeSq || d2 < 25f) continue;
                    float dist = MathF.Sqrt(d2);
                    string dir = LabScanner.Bearing(npos.X, npos.Z, p.X, p.Z);
                    if (buckets.TryGetValue(dir, out var b)) buckets[dir] = (b.Count + 1, MathF.Min(b.MinDist, dist));
                    else buckets[dir] = (1, dist);
                }
                foreach (var (dir, b) in buckets)
                {
                    if (b.Count >= 3) alerts.Add(new ContactGroup(name, dir, b.MinDist, b.Count, owner));
                }
            }

            lock (s_lock)
            {
                s_gates = gates.ToArray();
                s_alerts = alerts.OrderBy(a => a.Distance).Take(12).ToArray();
            }
        }
        catch (Exception e) when (e is not OutOfMemoryException) { }
    }

    /// <summary>Run 'gate [status|toggle|open|close|lock] [n]'.</summary>
    public static IEnumerable<Line> RunGate(ModContext? ctx, IReadOnlyList<string> args)
    {
        GateView[] gates;
        lock (s_lock) gates = s_gates;
        if (gates.Length == 0)
            return [new("gate: no player outpost gates or doors detected.", Ink.Dim)];

        string verb = args.Count > 0 ? args[0].ToLowerInvariant() : "status";
        if (verb is "status" or "list")
        {
            var outp = new List<Line> { new($"OUTPOST GATES & DOORS ({gates.Length})", Ink.Bright) };
            for (int i = 0; i < Math.Min(gates.Length, 14); i++)
            {
                var g = gates[i];
                string st = g.Locked ? "LOCKED" : g.Open ? "OPEN" : "CLOSED";
                outp.Add(new($" {i + 1,2}  {Cut(g.Label, 28),-28}  [{st}]", g.Open ? Ink.Bright : Ink.Normal));
            }
            outp.Add(new("Usage: gate toggle [n] | gate open [n] | gate close [n] | gate lock [n]", Ink.Dim));
            return outp;
        }

        if (ctx is null) return [new("gate: no world link.", Ink.Inverse)];

        int pick = args.Count > 1 && int.TryParse(args[1], out int idx) ? idx - 1 : -1;
        IEnumerable<GateView> targets = pick >= 0 && pick < gates.Length ? [gates[pick]] : gates;

        int sent = 0;
        foreach (var g in targets)
        {
            if (verb == "lock")
            {
                ctx.Enqueue(new ToggleDoorLocksOrder(g.BuildingId) { Tick = ctx.Tick });
                sent++;
            }
            else if (verb == "open")
            {
                if (!g.Open) { ctx.Enqueue(new ToggleDoorsOrder(g.BuildingId) { Tick = ctx.Tick }); sent++; }
            }
            else if (verb == "close")
            {
                if (g.Open) { ctx.Enqueue(new ToggleDoorsOrder(g.BuildingId) { Tick = ctx.Tick }); sent++; }
            }
            else if (verb == "toggle")
            {
                ctx.Enqueue(new ToggleDoorsOrder(g.BuildingId) { Tick = ctx.Tick });
                sent++;
            }
            else
            {
                return [new($"gate: unknown action '{verb}' (use status, toggle, open, close, lock).", Ink.Inverse)];
            }
        }
        return [new($"gate {verb}: signal sent to {sent} gate/door(s).", Ink.Bright)];
    }

    /// <summary>Run 'alerts': perimeter sensor readout around built NarkOS terminals.</summary>
    public static IEnumerable<Line> RunAlerts(int cores)
    {
        ContactGroup[] alerts;
        lock (s_lock) alerts = s_alerts;
        float range = 1200f + 400f * Compute.Used(cores);
        int camTotal = TerminalSystem.Cameras.Count;
        int camOnline = TerminalSystem.Cameras.Count(c => !c.Offline);
        int camOffline = camTotal - camOnline;
        var outp = new List<Line>
        {
            new($"PERIMETER NET ({range:0}m | {TerminalSystem.View.Count} term | {camOnline}/{camTotal} cam online)", Ink.Bright),
            new(new string('-', Screen.Cols), Ink.Dim),
        };
        if (camOffline > 0)
            outp.Add(new($"WARNING: {camOffline} security camera(s) OFFLINE (damaged or unfinished).", Ink.Inverse));
        if (alerts.Length == 0)
        {
            outp.Add(new("PERIMETER CLEAR — no groups (3+ contacts) within sensor net.", Ink.Normal));
            return outp;
        }
        foreach (var a in alerts)
            outp.Add(new($"ALERT: {a.Count,2} contacts ~{a.Distance,4:0}m {a.Bearing,-2} of {Cut(a.NodeName, 16)}", a.Count >= 8 ? Ink.Inverse : Ink.Bright));
        return outp;
    }

    static string Cut(string s, int n) => s.Length <= n ? s : s[..n];
}
