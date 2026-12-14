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
    static (string Name, Vector3 Pos)? s_hero;
    static TopoBeacon[] s_mapSites = [];
    static Vector2[][] s_roads = [];
    static Vector3[] s_players = [];
    static string? s_terminalSiteId;
    static long s_nextSample;
    static bool s_loadedFromSave;

    public static int SiteCount => s_sites.Length;
    /// <summary>The selected player character (else the best-skilled one) and where they stand, refreshed about once a game second. For the map.</summary>
    /// <summary>Every named place of the world the map draws (towns, villages, outposts, ruins, forts, nests), read once at Initialize.</summary>
    public static IReadOnlyList<TopoBeacon> MapSites => s_mapSites;
    /// <summary>The game's own road routes between neighbouring settlements (X/Z points), worked out once at Initialize.</summary>
    public static IReadOnlyList<Vector2[]> MapRoads => s_roads;
    /// <summary>Where each of the player's characters stands (refreshed about once a game second).</summary>
    public static IReadOnlyList<Vector3> Players { get { lock (s_lock) return s_players; } }

    static TopoKind? MapKind(TownType t) => t switch
    {
        TownType.Town => TopoKind.Town,
        TownType.Village => TopoKind.Village,
        TownType.Outpost => TopoKind.Outpost,
        TownType.Ruins => TopoKind.Ruins,
        TownType.Nest or TownType.NestMarker => TopoKind.Nest,
        TownType.Military or TownType.Prison or TownType.SlaveCamp => TopoKind.Fort,
        TownType.PointOfInterest => TopoKind.Poi,
        _ => null,
    };

    public static (string Name, Vector3 Pos)? Hero { get { lock (s_lock) return s_hero; } }
    public static Vector2? AnchorXz { get { lock (s_lock) return s_terminalPos is { } tp ? new Vector2(tp.X, tp.Z) : (s_operator.Name != "Unknown" ? new Vector2(s_operator.X, s_operator.Z) : null); } }

    /// <summary>Collect all placed Ruins / Ancient Labs from the merged game population data.</summary>
    public static void Init(ModContext context, Action<string> log)
    {
        var list = new List<LabSite>();
        var mapSites = new List<TopoBeacon>();
        try
        {
            foreach (var site in context.Population.Sites)
            {
                var town = site.Town;
                string name = town.ShownName();
                if (string.IsNullOrWhiteSpace(name)) name = town.Name;
                if (MapKind(town.Type) is { } mk)
                    mapSites.Add(new TopoBeacon(string.IsNullOrWhiteSpace(name) ? "" : name, new Vector2(site.Position.X, site.Position.Z), mk));
                if (town.Type != TownType.Ruins) continue;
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
        s_mapSites = mapSites.ToArray();
        try { s_roads = BuildRoads(context, mapSites, log); }
        catch (Exception e) when (e is not OutOfMemoryException) { log("map: roads failed (" + e.GetType().Name + ")"); }
        log($"map: {s_mapSites.Length} places indexed for the holographic map, {s_roads.Length} road routes");
        log($"labs: {s_sites.Length} ruin/lab sites indexed for scan/ping/probe");
    }

    /// <summary>The game's road route (RoadNetwork.Route at full road preference) from each settlement to its nearest few, once per pair; trips under the game's walk-straight limit have none.</summary>
    static Vector2[][] BuildRoads(ModContext context, List<TopoBeacon> places, Action<string> log)
    {
        var net = context.Population.Roads;
        if (net is null) return [];
        var hubs = places.Where(b => b.Kind is TopoKind.Town or TopoKind.Village or TopoKind.Outpost or TopoKind.Fort).ToArray();
        var done = new HashSet<(int, int)>();
        var roads = new List<Vector2[]>();
        long t0 = System.Diagnostics.Stopwatch.GetTimestamp();
        for (int i = 0; i < hubs.Length && roads.Count < 1500; i++)
        {
            if (System.Diagnostics.Stopwatch.GetElapsedTime(t0).TotalSeconds > 4) { log("map: road routing stopped at its time cap"); break; }
            foreach (int j in Enumerable.Range(0, hubs.Length).Where(j => j != i)
                         .OrderBy(j => Vector2.DistanceSquared(hubs[i].WorldXz, hubs[j].WorldXz)).Take(4))
            {
                if (!done.Add((Math.Min(i, j), Math.Max(i, j)))) continue;
                if (Vector2.Distance(hubs[i].WorldXz, hubs[j].WorldXz) <= global::Meitou.Simulation.Towns.RoadNetwork.MinTrip) continue;
                if (net.Route(hubs[i].WorldXz, hubs[j].WorldXz, 1f) is not { Count: > 0 } via) continue;
                var line = new Vector2[via.Count + 2];
                line[0] = hubs[i].WorldXz; via.CopyTo(line, 1); line[^1] = hubs[j].WorldXz;
                roads.Add(line);
            }
        }
        return roads.ToArray();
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

    /// <summary>A joined player's characters, from the server's view: the map's squad and centre, and the scanner's operator (the selected
    /// character, else the best scientist), as SampleWorld does with a world of its own.</summary>
    public static void TakeRemote(PlayerView[] players)
    {
        var selected = new HashSet<int>();
        try { foreach (var id in PzaUi.SelectedCharacters()) selected.Add(id.Slot); }
        catch (Exception e) when (e is not OutOfMemoryException) { }
        var best = players.OrderByDescending(p => selected.Contains(p.Slot)).ThenByDescending(p => p.Science).FirstOrDefault();
        lock (s_lock)
        {
            s_players = [.. players.Select(p => p.Position)];
            if (best is null) { s_hero = null; return; }
            s_hero = (best.Name, best.Position);
            var origin = s_terminalPos ?? best.Position;
            s_operator = new OperatorSnapshot(best.Name, best.Science, origin.X, origin.Z);
        }
    }

    // ---------------------------------------------------------------- multiplayer: the server pays a breach once per lab per world

    /// <summary>A known lab that is neither drained nor locked out.</summary>
    public static bool CanBreach(string labId)
    {
        lock (s_lock)
        {
            EnsureSaveLoaded();
            return s_sites.Any(x => x.Id == labId) && s_scanner.StatusOf(labId) is not (LabStatus.Hacked or LabStatus.LockedOut);
        }
    }

    /// <summary>Mark a lab drained on the server (saved with the game); false if it already was. isLab chooses the reward.</summary>
    public static bool TakeBreach(string labId, out bool isLab, out string name)
    {
        lock (s_lock)
        {
            isLab = false;
            name = "";
            if (!CanBreach(labId)) return false;
            name = s_sites.First(x => x.Id == labId).Name;
            isLab = IsLabName(name);
            s_scanner.CompleteHack(labId, true);
            NarkSave.Current.Set(LabScanner.SaveKey, s_scanner.SaveBytes());
            return true;
        }
    }

    public static string[] Drained() { lock (s_lock) { EnsureSaveLoaded(); return [.. s_scanner.Drained.Order(StringComparer.Ordinal)]; } }

    /// <summary>A joined player's scanner learns what the world already drained.</summary>
    public static void MarkBreached(string[] labIds)
    {
        lock (s_lock)
        {
            EnsureSaveLoaded();
            foreach (var id in labIds)
                if (s_scanner.StatusOf(id) != LabStatus.Hacked) s_scanner.CompleteHack(id, true);
        }
    }

    /// <summary>The first lab that can still be breached (the headless test's way to send one).</summary>
    public static string? FirstOpenLab() => s_sites.FirstOrDefault(x => CanBreach(x.Id))?.Id;

    static bool IsLabName(string name) => name.Contains("lab", StringComparison.OrdinalIgnoreCase);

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
            var players = new List<Vector3>();

            for (int s = 0; s < table.HighWater; s++)
            {
                if (!table.Next[s].Alive || table.Cold(s) is not { IsPlayer: true } cold) continue;
                players.Add(table.Next[s].Position);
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

            lock (s_lock) s_players = players.ToArray();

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
                    s_hero = (bestName, bestPos);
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
                bool isLab = IsLabName(site.Name);
                shell.Out.Add(isLab
                    ? $"BREACH COMPLETE: {site.Name} — AI CORE DATA EXTRACTED!"
                    : $"BREACH COMPLETE: {site.Name} — ARCHIVE RESEARCH EXTRACTED!", Ink.Bright);
                if (NetLink.Remote) shell.Out.Add(NarkOSMod.SendBreach(site.Id, termSite ?? ""), Ink.Bright);
                else if (NarkOSMod.HasTerminalApi())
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
