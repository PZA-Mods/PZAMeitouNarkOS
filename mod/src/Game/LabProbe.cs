// PZA's NarkOS: Meitou world bridge for Ancient Lab 'scan' and 'ping'. Author: PZA. Licence: GPLv3 or later.
// Reads placed Ruins / Ancient Labs from ModContext.Population.Sites once at Initialize, snapshots the active player operator's Science
// skill and position on ClockSystem.SlowWorld, and persists pinged / permanently locked-out nodes inside NarkSave.Current.
using System.Numerics;
using Meitou.Data.Gameplay;
using Meitou.Data.Gameplay.Bodies;
using Meitou.Modding;
using Meitou.Simulation;
using PZA.NarkOS.Core;

namespace PZA.NarkOS.Meitou;

public static class LabProbe
{
    static readonly object s_lock = new();
    static readonly LabScanner s_scanner = new();
    static readonly MailBox s_mail = new();
    static LabSite[] s_sites = [];
    static Dictionary<string, int> s_liveCounts = new(StringComparer.Ordinal);
    static OperatorSnapshot s_operator = new("Unknown", 0f, 0f, 0f);
    static bool s_operatorIsSkeleton;
    static string[] s_operatorTokens = [];
    static Vector3? s_terminalPos;
    static (string Name, Vector3 Pos)? s_hero;
    static TopoBeacon[] s_mapSites = [];
    static Vector2[][] s_roads = [];
    static Vector3[] s_players = [];
    static (CharacterId Id, string Name)[] s_squadMembers = [];
    static TacSquadUnit[] s_squadUnits = [];
    static readonly List<TacThreat> s_threats = [];
    static TacThreatView[] s_threatViews = [];
    static ThermalEmitter[] s_thermalEmitters = [];
    static readonly Dictionary<int, long> s_lastThreatTick = [];
    static double s_gameHour;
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
    /// <summary>Player squad units with live position, movement target, selection, and combat state for 'tacmap'.</summary>
    public static IReadOnlyList<TacSquadUnit> SquadUnits { get { lock (s_lock) return s_squadUnits; } }
    /// <summary>Living player squad members (CharacterId + Name) for 'roster' and 'flak'.</summary>
    public static IReadOnlyList<(CharacterId Id, string Name)> SquadMembers { get { lock (s_lock) return s_squadMembers; } }
    /// <summary>Persisted combat/KO threat sectors for 'tacmap'.</summary>
    public static IReadOnlyList<TacThreatView> Threats { get { lock (s_lock) return s_threatViews; } }
    /// <summary>Live 3D FLIR heat signatures for all living characters in the world (organics warm, Skeletons cool+CPU core).</summary>
    public static IReadOnlyList<ThermalEmitter> ThermalEmitters { get { lock (s_lock) return s_thermalEmitters; } }
    /// <summary>Latest sampled in-game hour for threat decay calculations.</summary>
    public static double GameHour { get { lock (s_lock) return s_gameHour; } }
    /// <summary>Active operator name, Skeleton race flag, and carried hardware tokens for Tier 1 / Tier 2 auth.</summary>
    public static string OperatorName { get { lock (s_lock) return s_operator.Name; } }
    public static bool OperatorIsSkeleton { get { lock (s_lock) return s_operatorIsSkeleton; } }
    public static IReadOnlyList<string> OperatorTokens { get { lock (s_lock) return s_operatorTokens; } }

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

    /// <summary>Reset per-save scanner and tacmap threat state when a new world starts.</summary>
    public static void ResetForNewWorld()
    {
        lock (s_lock)
        {
            s_scanner.Clear();
            s_mail.ClearSent();
            s_catwire.Clear();
            s_plc.Clear();
            s_vfs.LoadBytes(null);
            s_threats.Clear();
            s_threatViews = [];
            s_lastThreatTick.Clear();
            s_squadUnits = [];
            s_squadMembers = [];
            s_operatorIsSkeleton = false;
            s_operatorTokens = [];
            s_loadedFromSave = false;
            s_nextSample = 0;
        }
    }

    /// <summary>Restore saved lab and tacmap threat states after NarkSave.Read finishes.</summary>
    public static void LoadFromSave()
    {
        lock (s_lock)
        {
            s_scanner.Clear();
            if (NarkSave.Current.Get(LabScanner.SaveKey) is { } bytes)
                s_scanner.LoadBytes(bytes);
            s_mail.ClearSent();
            if (NarkSave.Current.Get(MailBox.SaveKey) is { } mbytes)
                s_mail.LoadBytes(mbytes);
            s_catwire.LoadBytes(NarkSave.Current.Get(CatWireLedger.SaveKey));
            s_plc.LoadBytes(NarkSave.Current.Get(OutpostPlc.SaveKey));
            s_vfs.LoadBytes(NarkSave.Current.Get(NarkVfs.SaveKey));
            s_threats.Clear();
            if (NarkSave.Current.Get(TacMapData.SaveKey) is { } tbytes)
                s_threats.AddRange(TacMapData.LoadBytes(tbytes));
            s_threatViews = [.. s_threats.Select(t => new TacThreatView(t.X, t.Z, t.Intensity, t.Skirmishes, t.LastGameHour, t.Label))];
            s_loadedFromSave = true;
        }
    }

    /// <summary>A joined player's characters, from the server's view: the map's squad and centre, and the scanner's operator (the selected
    /// character, else the best scientist), as SampleWorld does with a world of its own.</summary>
    public static void TakeRemote(PlayerView[] players)
    {
        var selected = new HashSet<int>();
        try { foreach (var id in HostAccess.SelectedCharacters()) selected.Add(id.Slot); }
        catch (Exception e) when (e is not OutOfMemoryException) { }
        var best = players.OrderByDescending(p => selected.Contains(p.Slot)).ThenByDescending(p => p.Science).FirstOrDefault();
        lock (s_lock)
        {
            s_players = [.. players.Select(p => p.Position)];
            if (best is null) { s_hero = null; return; }
            s_hero = (best.Name, best.Position);
            var origin = s_terminalPos ?? best.Position;
            s_operator = new OperatorSnapshot(best.Name, best.Science, origin.X, origin.Z);
            s_operatorIsSkeleton = best.IsSkeleton;
            s_operatorTokens = best.Tokens ?? [];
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

    public static int DrainedCount() => Drained().Length;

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
            var selected = HostAccess.SelectedCharacters().ToHashSet();
            var table = world.Characters;
            string bestName = "Unknown";
            float bestSci = -1f;
            Vector3 bestPos = Vector3.Zero;
            bool bestIsSkeleton = false;
            string[] bestTokens = [];
            bool foundSelected = false;
            var players = new List<Vector3>();
            var members = new List<(CharacterId Id, string Name)>();
            var units = new List<TacSquadUnit>();
            var thermals = new List<ThermalEmitter>(64);
            double gameHour = world.GameHours;
            bool threatsChanged = false;

            for (int s = 0; s < table.HighWater; s++)
            {
                if (!table.Next[s].Alive || table.Cold(s) is not { } cold) continue;
                var pos = table.Next[s].Position;

                // Record combat / KO threat sectors for NarkOS 'tacmap'
                bool ko = cold.Medical is { Unconscious: true };
                bool isRobo = cold.Race is { IsRobot: true };
                if (isRobo)
                {
                    thermals.Add(new ThermalEmitter(
                        pos + new Vector3(0f, 11f, 0f), 5.5f, 16f,
                        cold.InCombat ? 0.42f : 0.28f, Kind: 1));
                }
                else if (ko)
                {
                    thermals.Add(new ThermalEmitter(
                        pos + new Vector3(0f, 3f, 0f), 7.5f, 6.5f, 0.62f, Kind: 2));
                }
                else
                {
                    thermals.Add(new ThermalEmitter(
                        pos + new Vector3(0f, 10.5f, 0f), 6.5f, 17.5f,
                        cold.InCombat ? 0.96f : 0.86f, Kind: 0));
                }
                if ((cold.InCombat || ko) && (!s_lastThreatTick.TryGetValue(s, out long prevT) || world.Tick - prevT >= 300))
                {
                    s_lastThreatTick[s] = world.Tick;
                    float w = ko ? 1.8f : (cold.IsPlayer ? 1.2f : 0.7f);
                    string lbl = cold.IsPlayer ? "SQUAD CLASH" : "HOSTILE CLASH";
                    lock (s_lock) TacMapData.RecordThreat(s_threats, pos.X, pos.Z, w, gameHour, lbl);
                    threatsChanged = true;
                }

                if (!cold.IsPlayer) continue;
                players.Add(pos);
                var cid = table.IdOf(s);
                string cname = string.IsNullOrWhiteSpace(cold.Name) ? "SQD" : cold.Name;
                members.Add((cid, cname));
                bool isSel = selected.Contains(cid);
                Vector2? tgt = table.Next[s].Velocity.LengthSquared() > 1f
                    ? new Vector2(pos.X + table.Next[s].Velocity.X * 6f, pos.Z + table.Next[s].Velocity.Z * 6f)
                    : null;
                units.Add(new TacSquadUnit(
                    cname,
                    new Vector2(pos.X, pos.Z),
                    tgt,
                    isSel,
                    cold.InCombat));

                if (foundSelected && !isSel) continue;
                float sci = cold.Stats?[StatsEnumerated.Science] ?? 0f;
                if ((isSel && !foundSelected) || sci > bestSci)
                {
                    foundSelected = isSel;
                    bestSci = sci;
                    bestName = string.IsNullOrWhiteSpace(cold.Name) ? "Operator" : cold.Name;
                    bestPos = pos;
                    bestIsSkeleton = cold.Race is { IsRobot: true };
                    var toks = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    if (cold.Inventory is { } inv)
                    {
                        foreach (var it in inv.Items)
                            if (LoreArchive.MatchToken(it.Record, it.Name) is { } tid)
                                toks.Add(tid);
                    }
                    bestTokens = toks.Count > 0 ? [.. toks] : [];
                }
            }

            lock (s_lock)
            {
                s_players = players.ToArray();
                s_squadMembers = members.ToArray();
                s_squadUnits = units.ToArray();
                s_thermalEmitters = thermals.ToArray();
                s_gameHour = gameHour;
                int before = s_threats.Count;
                TacMapData.DecayThreats(s_threats, gameHour);
                if (threatsChanged || s_threats.Count != before)
                {
                    s_threatViews = [.. s_threats.Select(t => new TacThreatView(t.X, t.Z, t.Intensity, t.Skirmishes, t.LastGameHour, t.Label))];
                    NarkSave.Current.Set(TacMapData.SaveKey, TacMapData.SaveBytes(s_threats));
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
                    s_hero = (bestName, bestPos);
                    var origin = s_terminalPos ?? bestPos;
                    s_operator = new OperatorSnapshot(bestName, bestSci, origin.X, origin.Z);
                    s_operatorIsSkeleton = bestIsSkeleton;
                    s_operatorTokens = bestTokens;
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
        if (NetRules.SwitchedOff) return null;   // the row then says why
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

    static readonly NarkoNetHub s_narkonet = new();
    static readonly CatWireLedger s_catwire = new();
    static readonly OutpostPlc s_plc = new();
    static readonly NarkVfs s_vfs = new();

    public static IEnumerable<Line> RunCatWire(OperatorAuth auth, IReadOnlyList<string> args)
    {
        lock (s_lock)
        {
            EnsureSaveLoaded();
            return s_catwire.Run(
                auth,
                args,
                getBalance: () => null,
                executeTransfer: null,
                onChanged: () => NarkSave.Current.Set(CatWireLedger.SaveKey, s_catwire.SaveBytes()),
                onGurglerScam: (from, amt) =>
                {
                    s_mail.IngestRemote("PRINCE_GURGLER", from, $"GLURK! RECEIVED YOUR {amt}c WIRE! SEND 500 MORE FOR HARBOR TAX!");
                    NarkSave.Current.Set(MailBox.SaveKey, s_mail.SaveBytes());
                });
        }
    }

    public static IEnumerable<Line> RunPlc(IReadOnlyList<string> args)
    {
        lock (s_lock)
        {
            EnsureSaveLoaded();
            return s_plc.RunCommand(args, () => NarkSave.Current.Set(OutpostPlc.SaveKey, s_plc.SaveBytes()));
        }
    }

    /// <summary>Evaluate Outpost Redstone (PLC) rules at ~1 Hz against live BaseControl alerts and in-game clock.</summary>
    public static void TickPlc(double nowSec, Action<PlcAction, string> onFire)
    {
        var alerts = BaseControl.Alerts;
        float? nearestM = null;
        int total = 0;
        for (int i = 0; i < alerts.Count; i++)
        {
            float m = alerts[i].Distance / 10f;
            if (nearestM is null || m < nearestM.Value) nearestM = m;
            total += alerts[i].Count;
        }
        lock (s_lock)
        {
            EnsureSaveLoaded();
            s_plc.Evaluate(nowSec, s_gameHour, nearestM, total, onFire);
        }
    }

    public static IEnumerable<Line> RunPwd() { lock (s_lock) { EnsureSaveLoaded(); return s_vfs.RunPwd(); } }
    public static IEnumerable<Line> RunCd(IReadOnlyList<string> args) { lock (s_lock) { EnsureSaveLoaded(); return s_vfs.RunCd(args); } }
    public static IEnumerable<Line> RunDir(IReadOnlyList<string> args) { lock (s_lock) { EnsureSaveLoaded(); return s_vfs.RunDir(args); } }
    public static IEnumerable<Line> RunWrite(IReadOnlyList<string> args)
    {
        lock (s_lock) { EnsureSaveLoaded(); return s_vfs.RunWrite(args, () => NarkSave.Current.Set(NarkVfs.SaveKey, s_vfs.SaveBytes())); }
    }
    public static IEnumerable<Line> RunRm(IReadOnlyList<string> args)
    {
        lock (s_lock) { EnsureSaveLoaded(); return s_vfs.RunRm(args, () => NarkSave.Current.Set(NarkVfs.SaveKey, s_vfs.SaveBytes())); }
    }
    public static IEnumerable<Line> RunCat(OperatorAuth auth, string host, IReadOnlyList<string> args)
    {
        lock (s_lock)
        {
            EnsureSaveLoaded();
            return s_vfs.RunCat(args, path => ReadVirtualFile(path, auth, host));
        }
    }

    static string? ReadVirtualFile(string path, OperatorAuth auth, string host) => path.ToLowerInvariant() switch
    {
        "/etc/version"  => "NarkOS 0.7.0 (Narko-Tek Systems / Meitou)",
        "/etc/hostname" => host,
        "/etc/motd"     => "Narko-Tek BIOS v6.66 -- Salvaged Second Empire CRT OS",
        "/var/log/plc.log" => s_plc.LogLines.Count == 0 ? "(no PLC events logged yet)" : string.Join("\n", s_plc.LogLines),
        "/dev/auth"     => $"OPERATOR={auth.OperatorName}\nTIER={auth.Tier}\nSKELETON={auth.IsSkeleton}\nTOKENS={string.Join(",", auth.Tokens)}",
        "/dev/gates"    => BaseControl.Gates.Count == 0
            ? "(no player outpost gates detected)"
            : string.Join("\n", BaseControl.Gates.Select((g, i) => $"#{i + 1} {g.Label}: {(g.Open ? "OPEN" : "CLOSED")} {(g.Locked ? "[LOCKED]" : "")}")),
        "/dev/alerts"   => BaseControl.Alerts.Count == 0
            ? "(perimeter clear)"
            : string.Join("\n", BaseControl.Alerts.Select(a => $"{a.NodeName}: {a.Count} contacts {a.Bearing} @ {a.Distance / 10f:0}m")),
        _ => null,
    };

    public static IEnumerable<Line> RunMail(OperatorAuth auth, IReadOnlyList<string> args)
    {
        lock (s_lock)
        {
            EnsureSaveLoaded();
            Action<string, string, string>? sendRemote = NetLink.Remote
                ? (to, from, body) => NarkOSMod.SendNarkoNet(1, to, from, body)
                : null;
            return s_mail.Run(
                auth,
                args,
                () => NarkSave.Current.Set(MailBox.SaveKey, s_mail.SaveBytes()),
                sendRemote);
        }
    }

    public static IEnumerable<Line> RunNarkoNet(OperatorAuth auth, IReadOnlyList<string> args)
    {
        lock (s_lock)
        {
            Action<string, string, string>? sendRemote = NetLink.Remote
                ? (ch, from, text) => NarkOSMod.SendNarkoNet(0, ch, from, text)
                : null;
            return s_narkonet.RunCommand(
                auth,
                args,
                sendRemote,
                isMultiplayer: NetLink.Remote || NetLink.Registered);
        }
    }

    public static void TakeRemoteChat(NarkoChatLine[]? lines)
    {
        if (lines is null || lines.Length == 0) return;
        lock (s_lock) s_narkonet.IngestRemote(lines);
    }

    public static NarkoChatLine[] SnapshotChat()
    {
        lock (s_lock) return [.. s_narkonet.AllLines];
    }

    public static void ServerIngestNarkoNet(NarkNetSend cmd)
    {
        lock (s_lock)
        {
            if (cmd.Kind == 0) s_narkonet.AddLocal(cmd.Target, cmd.From, cmd.Text);
            else if (cmd.Kind == 1)
            {
                EnsureSaveLoaded();
                s_mail.IngestRemote(cmd.From, cmd.Target, cmd.Text);
                NarkSave.Current.Set(MailBox.SaveKey, s_mail.SaveBytes());
            }
        }
    }

    static void EnsureSaveLoaded()
    {
        if (s_loadedFromSave) return;
        s_loadedFromSave = true;
        if (NarkSave.Current.Get(LabScanner.SaveKey) is { } bytes)
            s_scanner.LoadBytes(bytes);
        if (NarkSave.Current.Get(MailBox.SaveKey) is { } mbytes)
            s_mail.LoadBytes(mbytes);
    }
}
