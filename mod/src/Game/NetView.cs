// PZA's NarkOS in multiplayer (Meitou 0.27.1-nightly.20261212 and newer). Author: PZA. Licence: GPLv3 or later.
// The world lives on the server; a joined player (the host's own game too) has only a picture of it. TerminalSystem publishes what the
// screens need (NetView, a snapshot extra) and the joined player's frame puts it where the screens already read it. What a player asks
// the server to do is in NetCommands.cs; door orders need nothing: Meitou takes them from a seat. Nothing here names a multiplayer type.
using System.Numerics;
using System.Reflection;
using System.Runtime.Loader;
using Meitou.Modding;
using PZA.NarkOS.Core;

namespace PZA.NarkOS.Meitou;

/// <summary>A player character as the map, the wrist unit, the scanner, and Tier 2 auth need it.</summary>
public sealed record PlayerView(int Slot, string Name, Vector3 Position, float Science, int Faction, bool IsSkeleton = false, string[]? Tokens = null);

/// <summary>A player character sitting on the casino computer's stool.</summary>
public sealed record SitterView(int Slot, string Site, Vector3 Position, int Faction);

/// <summary>What the server tells every player once a second or so (immutable).</summary>
public sealed record NetView(TerminalView[] Terminals, CameraView[] Cameras, BaseControl.GateView[] Gates,
    BaseControl.ContactGroup[] Alerts, WristWearer[] Wearers, PlayerView[] Players, SitterView[] Sitters)
{
    /// <summary>Lab ids already drained in this world, so a joined player's scanner says so.</summary>
    public string[] Breached { get; init; } = [];
    /// <summary>A server admin switched NarkOS's world features off.</summary>
    public bool Off { get; init; }
    /// <summary>Recent NarkoNet multiplayer chat lines broadcast across all seated players.</summary>
    public NarkoChatLine[] Chat { get; init; } = [];

    const int MaxRows = 4096;
    const byte Format = 4;

    public void Write(BinaryWriter w)
    {
        w.Write(Format);
        List(w, Terminals, t => { w.Write(t.Site); w.Write(t.Name); w.Write(t.Cores); Vec(w, t.Position); w.Write(t.Faction); List(w, t.Tokens ?? [], w.Write); });
        List(w, Cameras, c => { w.Write(c.Site); w.Write(c.Name); Vec(w, c.Position); Rot(w, c.Rotation); w.Write(c.Offline); w.Write(c.Faction); });
        List(w, Gates, g => { w.Write(g.BuildingId); w.Write(g.Label); w.Write(g.Open); w.Write(g.Locked); Vec(w, g.Position); Rot(w, g.Rotation); w.Write(g.IsGate); w.Write(g.Faction); });
        List(w, Alerts, a => { w.Write(a.NodeName); w.Write(a.Bearing); w.Write(a.Distance); w.Write(a.Count); w.Write(a.Faction); });
        List(w, Wearers, x => { w.Write(x.Slot); w.Write(x.Name); Vec(w, x.Position); w.Write(x.Faction); });
        List(w, Players, p => { w.Write(p.Slot); w.Write(p.Name); Vec(w, p.Position); w.Write(p.Science); w.Write(p.Faction); w.Write(p.IsSkeleton); List(w, p.Tokens ?? [], w.Write); });
        List(w, Sitters, s => { w.Write(s.Slot); w.Write(s.Site); Vec(w, s.Position); w.Write(s.Faction); });
        List(w, Breached, w.Write);
        w.Write(Off);
        List(w, Chat ?? [], c => { w.Write(c.Channel); w.Write(c.From); w.Write(c.Text); w.Write(c.Seq); });
    }

    public static NetView Read(BinaryReader r)
    {
        byte format = r.ReadByte();
        if (format != Format) throw new InvalidDataException($"NarkOS view format {format}, this build reads {Format}");
        return new(
            Rows(r, () => new TerminalView(r.ReadString(), r.ReadString(), r.ReadInt32(), Vec(r), r.ReadInt32()) { Tokens = Rows(r, r.ReadString) }),
            Rows(r, () => new CameraView(r.ReadString(), r.ReadString(), Vec(r), Rot(r), r.ReadBoolean(), r.ReadInt32())),
            Rows(r, () => new BaseControl.GateView(r.ReadString(), r.ReadString(), r.ReadBoolean(), r.ReadBoolean(), Vec(r), Rot(r), r.ReadBoolean(), r.ReadInt32())),
            Rows(r, () => new BaseControl.ContactGroup(r.ReadString(), r.ReadString(), r.ReadSingle(), r.ReadInt32(), r.ReadInt32())),
            Rows(r, () => new WristWearer(r.ReadInt32(), r.ReadString(), Vec(r), r.ReadInt32())),
            Rows(r, () => new PlayerView(r.ReadInt32(), r.ReadString(), Vec(r), r.ReadSingle(), r.ReadInt32(), r.ReadBoolean(), Rows(r, r.ReadString) is { Length: > 0 } pt ? pt : null)),
            Rows(r, () => new SitterView(r.ReadInt32(), r.ReadString(), Vec(r), r.ReadInt32())))
        {
            Breached = Rows(r, r.ReadString),
            Off = r.ReadBoolean(),
            Chat = Rows(r, () => new NarkoChatLine(r.ReadString(), r.ReadString(), r.ReadString(), r.ReadInt64())),
        };
    }

    /// <summary>Only one faction's things: in a clans game a player sees their own (in coop everyone shares one faction).</summary>
    public NetView For(int faction) => faction < 0 ? this : new(
        [.. Terminals.Where(x => x.Faction == faction)], [.. Cameras.Where(x => x.Faction == faction)], [.. Gates.Where(x => x.Faction == faction)],
        [.. Alerts.Where(x => x.Faction == faction || x.Faction < 0)], [.. Wearers.Where(x => x.Faction == faction)],
        [.. Players.Where(x => x.Faction == faction)], [.. Sitters.Where(x => x.Faction == faction)]) { Breached = Breached, Off = Off, Chat = Chat };

    static void List<T>(BinaryWriter w, T[] rows, Action<T> one)
    {
        int n = Math.Min(rows.Length, MaxRows);
        w.Write(n);
        for (int i = 0; i < n; i++) one(rows[i]);
    }

    static T[] Rows<T>(BinaryReader r, Func<T> one)
    {
        int n = r.ReadInt32();
        if (n is < 0 or > MaxRows) throw new InvalidDataException("NarkOS view: bad row count " + n);
        if (n == 0) return [];
        var rows = new T[n];
        for (int i = 0; i < n; i++) rows[i] = one();
        return rows;
    }

    static void Vec(BinaryWriter w, Vector3 v) { w.Write(v.X); w.Write(v.Y); w.Write(v.Z); }
    static Vector3 Vec(BinaryReader r) => new(r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
    static void Rot(BinaryWriter w, Quaternion q) { w.Write(q.X); w.Write(q.Y); w.Write(q.Z); w.Write(q.W); }
    static Quaternion Rot(BinaryReader r) => new(r.ReadSingle(), r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
}

public static class NetLink
{
    static bool s_remote;
    static long s_next;
    static object? s_seen;
    static readonly HashSet<int> s_sitting = [];

    /// <summary>Whether this game is a joined player with the server's view in hand.</summary>
    public static bool Remote => s_remote;

    /// <summary>Whether this Meitou took the multiplayer registrations (PZANarkOS.Net.dll).</summary>
    public static bool Registered { get; private set; }

    /// <summary>A joined player with nothing from the server to show: no multiplayer registrations here, or no view yet.</summary>
    public static bool Waiting => s_remote && s_seen is null;

    /// <summary>What a row says instead of an empty list while there is nothing to show in a joined game.</summary>
    public static string WaitingText => Registered
        ? "No data from the server yet (it needs the same NarkOS)."
        : NotAvailable;

    public const string NotAvailable = "Not available in multiplayer (joined game).";

    /// <summary>Said once on the terminal in a joined game: what stays on this machine.</summary>
    public const string JoinNote = "MULTIPLAYER: 'strike', 'drone', 'maint' and 'con' are off; lab pings and program progress are not saved.";

    /// <summary>Register the view and the commands (in Initialize). False on a Meitou without the networked mod API.</summary>
    public static bool Register(ModContext context)
    {
        if (typeof(ModContext).GetMethod("RegisterCommand") is null) return false;
        try
        {
            // by name: the net DLL references this one, so this one cannot reference it; Meitou's mod load context finds it in the mod folder
            var net = AssemblyLoadContext.GetLoadContext(typeof(NetLink).Assembly)!.LoadFromAssemblyName(new AssemblyName("PZANarkOS.Net"));
            net.GetType("PZA.NarkOS.Net.Hook", throwOnError: true)!.GetMethod("Register")!.Invoke(null, [context]);
            return Registered = true;
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            NarkOSMod.Log($"multiplayer not registered: {(e.InnerException ?? e).GetType().Name}: {(e.InnerException ?? e).Message}");
            return false;
        }
    }

    /// <summary>Every frame: on a joined player, take the newest view from the server.</summary>
    public static void Frame()
    {
        if (Environment.TickCount64 < s_next) return;
        s_next = Environment.TickCount64 + 250;
        try
        {
            if (!HostAccess.ReplicaSnapshot(out var extras, out int faction))
            {
                if (s_remote) Forget();
                return;
            }
            if (!s_remote)
            {
                // joining: there is no world on this machine, so what the last game left here (scanner, program progress, open session) goes
                Forget();
                s_remote = true;
                NarkSave.Current.Clear();
                LabProbe.ResetForNewWorld();
                NarkOSMod.WorldStarted();
                NarkOSMod.Log("multiplayer: joined player, the terminal reads the server's view");
            }
            NarkOrgBridge.TakeRemoteExtras(extras);
            foreach (var extra in extras)
                if (extra is NetView view)
                {
                    bool fresh = !ReferenceEquals(view, s_seen);
                    s_seen = view;
                    var mine = view.For(faction);
                    Note(view, mine, faction);
                    Take(mine, fresh);
                    return;
                }
        }
        catch (Exception e) when (e is not OutOfMemoryException) { NarkOSMod.Log("multiplayer view: " + e.GetType().Name + ": " + e.Message); s_next += 10_000; }
    }

    static string s_noted = "";

    /// <summary>One log line when what arrived changes: what the server sent, and what is this faction's.</summary>
    static void Note(NetView all, NetView mine, int faction)
    {
        static string Counts(NetView v) => $"{v.Terminals.Length} terminals, {v.Cameras.Length} cameras, {v.Gates.Length} doors, {v.Wearers.Length} wrist units, {v.Players.Length} characters";
        string line = $"multiplayer view (faction {faction}): {Counts(mine)}; from the server: {Counts(all)}, owners [{string.Join(",", all.Terminals.Select(t => t.Faction).Concat(all.Cameras.Select(c => c.Faction)).Distinct())}]";
        if (line == s_noted) return;
        s_noted = line;
        NarkOSMod.Log(line);
    }

    static void Take(NetView v, bool fresh)
    {
        LabProbe.TakeRemote(v.Players);          // every time: the selection is this player's own and changes between views
        if (!fresh) return;
        LabProbe.MarkBreached(v.Breached);
        LabProbe.TakeRemoteChat(v.Chat);
        NetRules.SwitchedOff = v.Off;
        TerminalSystem.TakeRemote(v.Terminals, v.Cameras, v.Wearers);
        BaseControl.TakeRemote(v.Gates, v.Alerts);
        foreach (var s in v.Sitters)
            if (!s_sitting.Contains(s.Slot))
            {
                NarkOSMod.Log($"casino stool: your character (slot {s.Slot}) sat down: the house terminal boots");
                TerminalSystem.StoolAsk = new TerminalView(s.Site, TerminalSystem.CasinoName, TerminalSystem.HouseCores, s.Position);
            }
        if (s_sitting.Count > 0 && v.Sitters.Length == 0) TerminalSystem.StoolAsk = TerminalSystem.Off;
        s_sitting.Clear();
        foreach (var s in v.Sitters) s_sitting.Add(s.Slot);
    }

    /// <summary>Joining or leaving a server: what the last game showed is not this one's.</summary>
    static void Forget()
    {
        s_remote = false;
        s_seen = null;
        s_sitting.Clear();
        NetRules.SwitchedOff = false;
        TerminalSystem.TakeRemote([], [], []);
        BaseControl.TakeRemote([], []);
    }
}
