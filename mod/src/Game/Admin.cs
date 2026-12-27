// PZA's NarkOS: the "narkos" admin console command (multiplayer-howto.md section 9). Author: PZA. Licence: GPLv3 or later.
// Typed in single player or on the server it runs here (seat 0). Typed by a joined player, help and status answer from the server's view
// and the rest cross as PzaAdminCommand: the server runs it only for an identity in its multiplayer\pza-admins.txt, and answers in that
// player's faction messages. Every admin command and every refusal is logged.
using System.Globalization;
using System.Runtime.CompilerServices;
using Meitou.Modding;
using PZA.NarkOS.Core;

namespace PZA.NarkOS.Meitou;

public static class Admin
{
    /// <summary>NarkSave's key for "switched off in this world" (one byte, 1 = off).</summary>
    public const string OffKey = "_off";
    const int Rows = 20;

    public static void Register(ModContext context)
    {
        if (typeof(ModContext).GetMethod("AddConsoleCommand") is null) { NarkOSMod.Log("admin command: this Meitou has no mod console commands"); return; }
        Add(context);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static void Add(ModContext context) => context.AddConsoleCommand(AdminText.Key, AdminText.Usage, Strings.T("admin.about"), Console);

    static string Console(ConsoleCommandContext c)
    {
        var words = AdminText.Parse(c.Arguments);
        if (words is null) return $"{AdminText.Key} {AdminText.Usage}";
        if (words[0] == "help") return Strings.T("admin.help");
        if (c.Snapshot is null) return "narkos: no world is loaded";
        if (words[0] == "status") return Status(NetLink.Remote);
        if (NetLink.Remote)
        {
            if (!NetLink.Registered) return NetLink.NotAvailable;
            c.Enqueue(new PzaAdminCommand(words) { Tick = c.Tick });
            return "narkos: sent to the server; its answer comes in your faction's messages";
        }
        if (words[0] is "terminals" or "cameras" or "gates")
        {
            var rows = List(words[0]);
            NarkOSMod.Log($"admin: {Local} ran \"narkos {words[0]}\" -> {rows.Count - 1} row(s)");
            return string.Join("\n", rows);
        }
        TerminalSystem.Ask((_, t) => t.RunAdmin(words, Local));
        return words[0] == "reset" && words.Length == 1 ? Clears() : $"narkos {words[0]}: done on the next tick";
    }

    /// <summary>Who typed it where the world is: a dedicated server's console, else single player.</summary>
    static string Local => Environment.GetCommandLineArgs().Contains("--server") ? "server" : "single player";

    public static string Status(bool joined)
    {
        int cams = TerminalSystem.Cameras.Count, offline = TerminalSystem.Cameras.Count(x => x.Offline);
        return $"PZA's NarkOS {NarkOSMod.Version}: {(NetRules.SwitchedOff ? "OFF (switched off for this world)" : "on")}"
            + (joined ? NetLink.Waiting ? "; no data from the server yet" : "; your faction, from the server" : "")
            + $"\nterminals {TerminalSystem.View.Count}, cameras {cams} ({offline} offline), gates and doors {BaseControl.Gates.Count}, "
            + $"wrist units {TerminalSystem.WristWearers.Count}, perimeter alerts {BaseControl.Alerts.Count}, labs drained {(joined ? LabProbe.Drained().Length : LabProbe.DrainedCount())}";
    }

    /// <summary>The terminals, cameras or gates of every faction: a header, then up to 20 rows.</summary>
    public static List<string> List(string what)
    {
        static string At(System.Numerics.Vector3 p) => string.Create(CultureInfo.InvariantCulture, $"({p.X:0}, {p.Z:0})");
        IReadOnlyList<string> rows = what switch
        {
            "terminals" => [.. TerminalSystem.View.Select(t => $"{t.Name} [{t.Site}] faction {t.Faction}, {t.Cores} core(s), at {At(t.Position)}")],
            "cameras" => [.. TerminalSystem.Cameras.Select(x => $"{x.Name} [{x.Site}] faction {x.Faction}{(x.Offline ? ", OFFLINE" : "")}, at {At(x.Position)}")],
            _ => [.. BaseControl.Gates.Select(g => $"{g.Label} [{g.BuildingId}] faction {g.Faction}, {(g.Locked ? "locked" : g.Open ? "open" : "closed")}, at {At(g.Position)}")],
        };
        var outp = new List<string> { $"narkos {what}: {rows.Count}" };
        outp.AddRange(rows.Take(Rows));
        if (rows.Count > Rows) outp.Add($"... and {rows.Count - Rows} more");
        return outp;
    }

    public static string Clears() =>
        "narkos reset would clear this world's lab pings, lockouts and drained labs, and the programs' saved progress. Run 'narkos reset --yes'.";

    /// <summary>The server's admin list (re-read every time; a missing or unreadable file means no remote admins).</summary>
    public static HashSet<string> Admins()
    {
        try
        {
            var file = new FileInfo(global::Meitou.Content.DataFolder.Folder("multiplayer", "pza-admins.txt"));
            return file.Exists && file.Length <= AdminText.MaxAdminsFile ? AdminText.Admins(File.ReadAllText(file.FullName)) : [];
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            NarkOSMod.Log("admin: pza-admins.txt not read (" + e.GetType().Name + ")");
            return [];
        }
    }
}
