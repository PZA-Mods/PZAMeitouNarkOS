// PZA's NarkOS in multiplayer: what a joined player asks the server to do. Author: PZA. Licence: GPLv3 or later.
// The two actions that change the world (a breach's reward, the test placement) cross as commands; the server decides. The codecs and the
// registration live in PZANarkOS.Net.dll (mod/net), built against a Meitou with multiplayer; nothing here names a multiplayer type.
using System.Numerics;
using Meitou.Simulation;
using PZA.NarkOS.Core;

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

/// <summary>The test row "place a terminal" (admins only).</summary>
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

/// <summary>A joined admin's "narkos ..." console command (Admin.cs).</summary>
public sealed record PzaAdminCommand(string[] Words) : SimCommand
{
    public void Write(BinaryWriter w)
    {
        w.Write((byte)1);
        w.Write(AdminText.Key);
        w.Write((byte)Words.Length);
        foreach (var word in Words) w.Write(word);
    }

    public static PzaAdminCommand Read(BinaryReader r, long tick)
    {
        if (r.ReadByte() != 1 || r.ReadString() != AdminText.Key) throw new InvalidDataException("NarkOS admin: unknown format");
        int n = r.ReadByte();
        if (n is < 1 or > AdminText.MaxWords) throw new InvalidDataException("NarkOS admin: bad word count");
        var words = new string[n];
        for (int i = 0; i < n; i++) words[i] = r.ReadString();
        var parsed = AdminText.Parse(words) ?? throw new InvalidDataException("NarkOS admin: not a command");
        return new PzaAdminCommand(parsed) { Tick = tick };
    }
}

/// <summary>A NarkoNet multiplayer chat broadcast (Kind=0) or player-to-player mail packet (Kind=1).</summary>
public sealed record NarkNetSend(byte Kind, string Target, string From, string Text) : SimCommand
{
    public const int MaxField = 32, MaxText = 220;

    public void Write(BinaryWriter w) { w.Write((byte)1); w.Write(Kind); w.Write(Target); w.Write(From); w.Write(Text); }

    public static NarkNetSend Read(BinaryReader r, long tick)
    {
        if (r.ReadByte() != 1) throw new InvalidDataException("NarkoNet send: unknown format");
        byte kind = r.ReadByte();
        string target = r.ReadString(), from = r.ReadString(), text = r.ReadString();
        if (kind > 1 || target.Length is 0 or > MaxField || from.Length is 0 or > MaxField || text.Length is 0 or > MaxText)
            throw new InvalidDataException("NarkoNet send: bad payload");
        return new NarkNetSend(kind, target, from, text) { Tick = tick };
    }
}

/// <summary>The seat a command came over: its number (0 is the host), its faction, its verified identity and what it has selected.</summary>
public sealed record SeatInfo(int Id, int Faction, CharacterId[] Selected, string Identity = "");

public static class NetRules
{
    /// <summary>Set by PZANarkOS.Net.dll (seats exist only on a Meitou with multiplayer).</summary>
    public static Func<World, SimCommand, SeatInfo?>? SeatOf;
    /// <summary>Set by PZANarkOS.Net.dll: a message to the faction of the seat that gave the command.</summary>
    public static Action<World, SimCommand, string>? Reply;
    /// <summary>'narkos off': the world's NarkOS features are switched off (the server's, or in a joined game what the server says).</summary>
    public static volatile bool SwitchedOff;

    /// <summary>An admin command: the host's seat, or an identity in the server's pza-admins.txt. A refusal is logged and answered.</summary>
    public static bool Allow(World world, PzaAdminCommand c)
    {
        if (SeatOf?.Invoke(world, c) is not { } seat) return false;
        if (IsAdmin(seat)) return true;
        NarkOSMod.Log($"admin: refused \"narkos {string.Join(' ', c.Words)}\" from {seat.Identity} (not on pza-admins.txt)");
        Reply?.Invoke(world, c, "admin command: you are not on this server's PZA admin list");
        return false;
    }

    /// <summary>A breach: a known lab not yet drained or locked, from a faction that has a terminal or a wrist unit.</summary>
    public static bool Allow(World world, NarkBreach c) =>
        !SwitchedOff && SeatOf?.Invoke(world, c) is { } seat && LabProbe.CanBreach(c.LabId) && HasUplink(seat.Faction);

    /// <summary>The test placement is a cheat: admins only (seat 0, or an identity in pza-admins.txt).</summary>
    public static bool Allow(World world, NarkPlace c) => SeatOf?.Invoke(world, c) is { } seat && IsAdmin(seat);

    /// <summary>NarkoNet chat / MP mail: any faction with a terminal or wrist unit may transmit.</summary>
    public static bool Allow(World world, NarkNetSend c) =>
        !SwitchedOff && SeatOf?.Invoke(world, c) is { } seat && HasUplink(seat.Faction);

    static bool IsAdmin(SeatInfo seat) => seat.Id == 0 || (seat.Identity.Length > 0 && Admin.Admins().Contains(seat.Identity));

    public static bool HasUplink(int faction) =>
        TerminalSystem.View.Any(t => t.Faction == faction) || TerminalSystem.WristWearers.Any(x => x.Faction == faction);
}
