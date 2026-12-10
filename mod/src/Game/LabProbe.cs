// PZA's NarkOS: Meitou world bridge for Ancient Lab 'scan' and 'ping'. Author: PZA. Licence: GPLv3 or later.
// Reads placed Ruins / Ancient Labs from ModContext.Population.Sites once at Initialize, snapshots the active player operator's Science
// skill and position on ClockSystem.SlowWorld, and persists pinged / permanently locked-out nodes inside NarkSave.Current.
using System.Numerics;
using Meitou.Data.Gameplay;
using Meitou.Data.Gameplay.Bodies;
using Meitou.Modding;
using Meitou.Simulation;
using PZA.MeitouUi;
using PZA.NarkOS.Core;

namespace PZA.NarkOS.Meitou;

public static class LabProbe
{
    static readonly object s_lock = new();
    static readonly LabScanner s_scanner = new();
    static LabSite[] s_sites = [];
    static Dictionary<string, int> s_liveCounts = new(StringComparer.Ordinal);
    static OperatorSnapshot s_operator = new("Unknown", 0f, 0f, 0f);
    static Vector3? s_terminalPos;
    static string? s_terminalSiteId;
    static long s_nextSample;
    static bool s_loadedFromSave;

    public static int SiteCount => s_sites.Length;
    public static Vector2? AnchorXz { get { lock (s_lock) return s_terminalPos is { } tp ? new Vector2(tp.X, tp.Z) : (s_operator.Name != "Unknown" ? new Vector2(s_operator.X, s_operator.Z) : null); } }

    /// <summary>Collect all placed Ruins / Ancient Labs from the merged game population data.</summary>
    public static void Init(ModContext context, Action<string> log)
    {
        var list = new List<LabSite>();
        try
        {
            foreach (var site in context.Population.Sites)
            {
                var town = site.Town;
                if (town.Type != TownType.Ruins) continue;
                string name = town.ShownName();
                if (string.IsNullOrWhiteSpace(name)) name = town.Name;
                if (string.IsNullOrWhiteSpace(name)) continue;
                int guards = EstimateGuards(context, town);
                list.Add(new LabSite(town.Id, name, site.Position.X, site.Position.Z, LabScanner.DifficultyFor(name), guards));
            }
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            log("labs: failed to read Population.Sites (" + e.GetType().Name + ")");
        }
        s_sites = list.ToArray();
        log($"labs: {s_sites.Length} ruin/lab sites indexed for scan/ping/probe");
    }

    /// <summary>Estimate interior guard count from merged FCS resident squads (automatically includes modded lab overhauls).</summary>
    static int EstimateGuards(ModContext context, TownData town)
    {
        var squads = town.Residents.Count > 0 ? town.Residents : town.DefaultResident;
        if (squads.Count == 0) return 0;
        int total = 0;
        foreach (var link in squads)
        {
            int copies = link.V1 > 0 ? Math.Max(1, (link.V0 + link.V1) / 2) : Math.Max(1, link.V0);
            int perSquad = 0;
            try
            {
                if (context.Data.Find(link.Id) is { } rec)
                {
                    foreach (var listName in new[] { "leader", "squad", "squad2" })
                    {
                        foreach (var r in rec.GetReferences(listName))
                        {
                            int n = r.Values.Value1 > 0 ? Math.Max(1, (r.Values.Value0 + r.Values.Value1) / 2) : Math.Max(1, r.Values.Value0);
                            perSquad += n;
                        }
                    }
                }
            }
            catch (Exception e) when (e is not OutOfMemoryException) { }
            total += copies * Math.Max(1, perSquad);
        }
        return total;
    }

    /// <summary>Remember the active built terminal's site id and world position (or clear when using the quick button).</summary>
    public static void SetTerminal(string? siteId, Vector3? pos) { lock (s_lock) { s_terminalSiteId = siteId; s_terminalPos = pos; } }

    /// <summary>Reset per-save scanner state when a new world starts.</summary>
    public static void ResetForNewWorld()
    {
        lock (s_lock)
        {
            s_scanner.Clear();
            s_loadedFromSave = false;
            s_nextSample = 0;
        }
    }

    /// <summary>Restore saved lab states after NarkSave.Read finishes.</summary>
    public static void LoadFromSave()
    {
        lock (s_lock)
        {
            s_scanner.Clear();
            if (NarkSave.Current.Get(LabScanner.SaveKey) is { } bytes)
                s_scanner.LoadBytes(bytes);
            s_loadedFromSave = true;
        }
    }

    /// <summary>Every ~1 game second on ClockSystem.SlowWorld: snapshot the operator's Science skill and position.</summary>
    public static void SampleWorld(World world)
    {
        if (world.Tick < s_nextSample) return;
        s_nextSample = world.Tick + (long)MathF.Max(1, MathF.Round(1f / MathF.Max(1e-3f, world.TickSeconds)));

        try
        {
            var selected = PzaUi.SelectedCharacters().ToHashSet();
            var table = world.Characters;
            string bestName = "Unknown";
            float bestSci = -1f;
            Vector3 bestPos = Vector3.Zero;
            bool foundSelected = false;

            for (int s = 0; s < table.HighWater; s++)
            {
                if (!table.Next[s].Alive || table.Cold(s) is not { IsPlayer: true } cold) continue;
                bool isSel = selected.Contains(table.IdOf(s));
                if (foundSelected && !isSel) continue;
                float sci = cold.Stats?[StatsEnumerated.Science] ?? 0f;
                if ((isSel && !foundSelected) || sci > bestSci)
                {
                    foundSelected = isSel;
                    bestSci = sci;
                    bestName = string.IsNullOrWhiteSpace(cold.Name) ? "Operator" : cold.Name;
                    bestPos = table.Next[s].Position;
                }
            }

            // Also count live non-player entities inside loaded ruin sites (takes precedence over template estimate when loaded)
            var live = new Dictionary<string, int>(StringComparer.Ordinal);
            const float radiusSq = 650f * 650f;
            for (int s = 0; s < table.HighWater; s++)
            {
                if (!table.Next[s].Alive || table.Cold(s) is { IsPlayer: true }) continue;
                var p = table.Next[s].Position;
                for (int i = 0; i < s_sites.Length; i++)
                {
                    float dx = p.X - s_sites[i].X, dz = p.Z - s_sites[i].Z;
                    if (dx * dx + dz * dz <= radiusSq)
                    {
                        live[s_sites[i].Id] = live.GetValueOrDefault(s_sites[i].Id) + 1;
                        break;
                    }
                }
            }
            lock (s_lock) s_liveCounts = live;

            if (bestSci >= 0f)
            {
                lock (s_lock)
                {
                    var origin = s_terminalPos ?? bestPos;
                    s_operator = new OperatorSnapshot(bestName, bestSci, origin.X, origin.Z);
                }
            }
        }
        catch (Exception e) when (e is not OutOfMemoryException) { }
    }

    public static IEnumerable<Line> RunScan(Flavour flavour, int cores)
    {
        lock (s_lock)
        {
            EnsureSaveLoaded();
            return s_scanner.Scan(flavour, s_sites, s_operator, cores);
        }
    }

    public static IEnumerable<Line> RunPing(Flavour flavour, int cores, IReadOnlyList<string> args)
    {
        lock (s_lock)
        {
            EnsureSaveLoaded();
            string? target = args.Count > 0 ? args[0] : null;
            double roll = Random.Shared.NextDouble();
            var lines = s_scanner.Ping(flavour, target, s_operator, cores, roll, out bool changed);
            if (changed) NarkSave.Current.Set(LabScanner.SaveKey, s_scanner.SaveBytes());
            return lines;
        }
    }

    public static IEnumerable<Line> RunProbe(Flavour flavour, int cores, IReadOnlyList<string> args)
    {
        lock (s_lock)
        {
            EnsureSaveLoaded();
            string? target = args.Count > 0 ? args[0] : null;
            double roll = Random.Shared.NextDouble();
            var lines = s_scanner.Probe(flavour, target, s_operator, cores, roll,
                site => s_liveCounts.TryGetValue(site.Id, out int live) && live > 0 ? live : site.GuardCount,
                out bool changed);
            if (changed) NarkSave.Current.Set(LabScanner.SaveKey, s_scanner.SaveBytes());
            return lines;
        }
    }

    public static IEnumerable<Line> RunLogs(Flavour flavour, IReadOnlyList<string> args)
    {
        lock (s_lock)
        {
            EnsureSaveLoaded();
            return s_scanner.Logs(flavour, args.Count > 0 ? args[0] : null, s_sites, s_operator);
        }
    }

    public static IEnumerable<Line> RunHackError(Flavour flavour, int cores, IReadOnlyList<string> args)
    {
        lock (s_lock)
        {
            EnsureSaveLoaded();
            return s_scanner.PrepareHack(flavour, args.Count > 0 ? args[0] : null, s_operator, cores, out _, out _)
                ?? [new("hack: unable to open cyberspace session.", Ink.Inverse)];
        }
    }

    public static IShellSession? OpenHackSession(Flavour flavour, int cores, IReadOnlyList<string> args, Shell shell)
    {
        LabSite? site;
        double limit;
        string? termSite;
        lock (s_lock)
        {
            EnsureSaveLoaded();
            if (s_scanner.PrepareHack(flavour, args.Count > 0 ? args[0] : null, s_operator, cores, out site, out limit) is not null || site is null)
                return null;
            termSite = s_terminalSiteId;
        }
        return new RuinGame(site.Name, limit, ok =>
        {
            lock (s_lock)
            {
                s_scanner.CompleteHack(site.Id, ok);
                NarkSave.Current.Set(LabScanner.SaveKey, s_scanner.SaveBytes());
            }
            if (ok)
            {
                bool isLab = site.Name.Contains("lab", StringComparison.OrdinalIgnoreCase);
                shell.Out.Add(isLab
                    ? $"BREACH COMPLETE: {site.Name} — AI CORE DATA EXTRACTED!"
                    : $"BREACH COMPLETE: {site.Name} — ARCHIVE RESEARCH EXTRACTED!", Ink.Bright);
                if (NarkOSMod.HasTerminalApi())
                {
                    TerminalSystem.Ask((w, t) => t.GrantBreachReward(w, isLab, termSite, msg => shell.Out.Add(msg, Ink.Bright)));
                }
                else
                {
                    shell.Out.Add("Build a NarkOS terminal or equip a Wrist Unit to receive extracted data.", Ink.Dim);
                }
            }
            else
            {
                shell.Out.Add($"ICE TRACE COMPLETE ON {site.Name} — PERMANENT LOCKOUT.", Ink.Inverse);
                shell.Out.Add("Facility blacklisted your terminal. Hunt it down on foot.", Ink.Dim);
            }
        });
    }

    static void EnsureSaveLoaded()
    {
        if (s_loadedFromSave) return;
        s_loadedFromSave = true;
        if (NarkSave.Current.Get(LabScanner.SaveKey) is { } bytes)
            s_scanner.LoadBytes(bytes);
    }
}
