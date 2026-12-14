// PZA's NarkOS in multiplayer: what a joined player asks the server to do. Author: PZA. Licence: GPLv3 or later.
// The two actions that change the world (a breach's reward, the test placement) cross as commands; the server decides. The codecs and the
// registration live in PZANarkOS.Net.dll (mod/net), built against a Meitou with multiplayer; nothing here names a multiplayer type.
using System.Numerics;
using Meitou.Simulation;

namespace PZA.NarkOS.Meitou;

/// <summary>"My operator breached this lab": the server pays the reward once per lab per world.</summary>
public sealed record NarkBreach(string LabId, string TerminalSite) : SimCommand
{
    public const int MaxId = 128;

    public void Write(BinaryWriter w) { w.Write((byte)1); w.Write(LabId); w.Write(TerminalSite); }

    public static NarkBreach Read(BinaryReader r, long tick)
    {
        if (r.ReadByte() != 1) throw new InvalidDataException("NarkOS breach: unknown format");
        string lab = r.ReadString(), site = r.ReadString();
        if (lab.Length is 0 or > MaxId || site.Length > MaxId) throw new InvalidDataException("NarkOS breach: bad id");
        return new NarkBreach(lab, site) { Tick = tick };
    }
}

/// <summary>The test row "place a terminal" (the host's seat only).</summary>
public sealed record NarkPlace(Vector3 At, int Cores) : SimCommand
{
    public const int MaxCores = 8;

    public void Write(BinaryWriter w) { w.Write((byte)1); w.Write(At.X); w.Write(At.Y); w.Write(At.Z); w.Write(Cores); }

    public static NarkPlace Read(BinaryReader r, long tick)
    {
        if (r.ReadByte() != 1) throw new InvalidDataException("NarkOS place: unknown format");
        var at = new Vector3(r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
        int cores = r.ReadInt32();
        if (!float.IsFinite(at.X) || !float.IsFinite(at.Y) || !float.IsFinite(at.Z) || cores is < 0 or > MaxCores)
            throw new InvalidDataException("NarkOS place: bad values");
        return new NarkPlace(at, cores) { Tick = tick };
    }
}

/// <summary>The seat a command came over: its number (0 is the host), its faction and what it has selected.</summary>
public sealed record SeatInfo(int Id, int Faction, CharacterId[] Selected);

public static class NetRules
{
    /// <summary>Set by PZANarkOS.Net.dll (seats exist only on a Meitou with multiplayer).</summary>
    public static Func<World, SimCommand, SeatInfo?>? SeatOf;

    /// <summary>A breach: a known lab not yet drained or locked, from a faction that has a terminal or a wrist unit.</summary>
    public static bool Allow(World world, NarkBreach c) =>
        SeatOf?.Invoke(world, c) is { } seat && LabProbe.CanBreach(c.LabId) && HasUplink(seat.Faction);

    /// <summary>The test placement is a cheat: the host's own seat only.</summary>
    public static bool Allow(World world, NarkPlace c) => SeatOf?.Invoke(world, c) is { Id: 0 };

    public static bool HasUplink(int faction) =>
        TerminalSystem.View.Any(t => t.Faction == faction) || TerminalSystem.WristWearers.Any(x => x.Faction == faction);
}
