// PZA's NarkOS. Author: PZA. Licence: GPLv3 or later.
// The buildable machine (its records are in the data mod, built by the kmod tool's "narkos" command): this tick system finds the player's
// finished terminals once a game second and counts the AI Cores in each one's store (the General storage functionality, so the game's own
// storage window takes the cores); TerminalMenu shows "Switch on" on a terminal's right-click menu. Meitou 0.23+ (building menu rows,
// PlaceSites): NarkOSMod registers both only where those exist. It changes nothing in the world (the test placement aside), holds nothing the
// world needs: not saved, not hashed.
using System.Collections.Concurrent;
using System.Numerics;
using Meitou.Game.Ui;
using Meitou.Modding;
using Meitou.Simulation;
using Meitou.Simulation.Construction;
using Meitou.Simulation.Items;
using PZA.NarkOS.Core;

namespace PZA.NarkOS.Meitou;

/// <summary>One finished terminal as the menu and the boot read it.</summary>
public sealed record TerminalView(string Site, string Name, int Cores, Vector3 Position);

/// <summary>One NarkOS Security Camera snapped to a gate, wall or building light mount (Offline if damaged or unfinished).</summary>
public sealed record CameraView(string Site, string Name, Vector3 Position, Quaternion Rotation, bool Offline = false);

/// <summary>One player character wearing a NarkOS Wrist Unit in their Belt slot.</summary>
public sealed record WristWearer(int Slot, string Name, Vector3 Position);

public sealed class TerminalSystem(SystemBuildContext build) : ITickSystem
{
    public const string TerminalRecord = "3-PZANarkOS.mod", CameraRecord = "5-PZANarkOS.mod", WristUnitRecord = "18-PZANarkOS.mod", AiCore = "43392-changes_otto.mod";
    static readonly HashSet<string> s_cameraRecords = new(StringComparer.OrdinalIgnoreCase)
    {
        "5-PZANarkOS.mod",   // NarkOS Security Camera
        "9-PZANarkOS.mod",   // NarkOS Quad-Lens Camera
        "13-PZANarkOS.mod",  // NarkOS Dome Camera
        "4-PZASecurityCameras.mod", "8-PZASecurityCameras.mod", "12-PZASecurityCameras.mod",
    };
    public static bool IsCameraRecord(string record) => s_cameraRecords.Contains(record);
    /// <summary>The old computer in PZA's Cat Crawlers' casino (the Minigames mod: its own plain furniture, no reference to NarkOS). With both mods
    /// installed it switches on as a NarkOS terminal; the house's machine, so its compute is the house's (HouseCores), not a store's.</summary>
    public const string CasinoTerminalRecord = "57-PZACatCrawlers.mod", CasinoName = "flats-lagoon-casino";
    /// <summary>The stool in front of the casino's computer (the Minigames session, 2026-12-05: Meitou gives mods right-click rows only on the
    /// player's own sites, so a town's furniture can never show "Switch on NarkOS"; sitting on this stool, Meitou's own Sit, boots it).</summary>
    public const string CasinoStoolRecord = "60-PZACatCrawlers.mod";
    // the stool's sitter, the slot machines' recipe (PZA's Cat Crawlers, CrawlSystem.SlotStools): OperateSite is read by name so an older
    // Meitou still loads (the stool then does nothing)
    static readonly System.Reflection.PropertyInfo? s_operateSite = typeof(CharacterCold).GetProperty("OperateSite");
    readonly HashSet<int> _stoolSitters = [];
    long _nextStoolLook;
    /// <summary>Set on the serial step, taken on the interface thread (NarkOSMod.Frame): switch the house machine on (a view) or off (Off).</summary>
    public static volatile object? StoolAsk;
    public static readonly object Off = new();
    public static long StoolSat;
    public const int HouseCores = 2;
    static volatile TerminalView[] s_view = [];
    static volatile CameraView[] s_cameras = [];
    static volatile WristWearer[] s_wristWearers = [];
    static readonly ConcurrentQueue<Action<World, TerminalSystem>> s_asks = new();
    public static IReadOnlyList<TerminalView> View => s_view;
    public static IReadOnlyList<CameraView> Cameras => s_cameras;
    public static IReadOnlyList<WristWearer> WristWearers => s_wristWearers;
    public static long Scans, Placed;

    readonly ConstructionSystem? _construction = build.Find<ConstructionSystem>();
    readonly ItemFactory _items = new(build.Data.Db, global::Meitou.Data.Gameplay.GameConstants.FromDatabase(build.Data.Db));
    readonly string? _ancientBookRecord = FindItemByName(build.Data.Db, "Ancient Science Book") ?? FindItemByName(build.Data.Db, "Engineering Research") ?? "18155-gamedata.base";
    long _next;

    static string? FindItemByName(object? db, string name)
    {
        if (db is null) return null;
        try
        {
            var prop = db.GetType().GetProperty("All") ?? db.GetType().GetProperty("Records");
            if (prop?.GetValue(db) is System.Collections.IEnumerable seq)
            {
                foreach (var entry in seq)
                {
                    var rec = entry?.GetType().GetProperty("Value")?.GetValue(entry) ?? entry;
                    if (rec is null) continue;
                    var rName = rec.GetType().GetProperty("Name")?.GetValue(rec) as string;
                    if (string.Equals(rName, name, StringComparison.OrdinalIgnoreCase))
                        return rec.GetType().GetProperty("StringId")?.GetValue(rec) as string;
                }
            }
        }
        catch (Exception e) when (e is not OutOfMemoryException) { }
        return null;
    }

    /// <summary>Run on the next serial step (the test placement, a forced scan).</summary>
    public static void Ask(Action<World, TerminalSystem> a) => s_asks.Enqueue(a);

    public void SlowWorld(World world)
    {
        while (s_asks.TryDequeue(out var a))
        {
            try { a(world, this); }
            catch (Exception e) when (e is not OutOfMemoryException) { NarkOSMod.Log($"terminal: an ask failed ({e.GetType().Name}: {e.Message})"); }
            _next = 0;
        }
        CasinoStool(world);
        if (world.Tick < _next) return;
        _next = world.Tick + (long)MathF.Max(1, MathF.Round(1 / world.TickSeconds));
        Scan(world);
        BaseControl.Sample(world, _construction, NarkOSMod.Cores);
    }

    /// <summary>Every half second: a player character sitting on the casino computer's stool switches it on (once per sitting down); the
    /// last one standing up switches it off.</summary>
    void CasinoStool(World world)
    {
        if (s_operateSite is null || world.Tick < _nextStoolLook) return;
        _nextStoolLook = world.Tick + (long)MathF.Max(1, MathF.Round(0.5f / Math.Max(1e-3f, world.TickSeconds)));
        try { StoolStep(world); }
        catch (Exception e) when (e is MissingMemberException or TypeLoadException) { NarkOSMod.Log("casino stool off: " + e.GetType().Name); s_off = true; }
    }

    static bool s_off;

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    void StoolStep(World world)
    {
        if (s_off) return;
        var table = world.Characters;
        var seated = new HashSet<int>();
        foreach (var seat in world.Fixtures.SeatSpots)
        {
            if (seat.Record != CasinoStoolRecord) continue;
            for (int s = 0; s < table.HighWater; s++)
            {
                if (!table.Next[s].Alive || table.Cold(s) is not { IsPlayer: true } cold) continue;
                if (s_operateSite!.GetValue(cold) as string != seat.Id || Vector3.DistanceSquared(table.Next[s].Position, seat.Position) > 4f) continue;
                seated.Add(s);
                if (_stoolSitters.Contains(s)) continue;
                StoolSat++;
                NarkOSMod.Log($"casino stool: player slot {s} sat at {seat.Id}: the house terminal boots");
                StoolAsk = new TerminalView(seat.Id, CasinoName, HouseCores, seat.Position);
            }
        }
        if (_stoolSitters.Count > 0 && seated.Count == 0)
        {
            NarkOSMod.Log("casino stool: the sitter stood up: the house terminal switches off");
            StoolAsk = Off;
        }
        _stoolSitters.Clear();
        _stoolSitters.UnionWith(seated);
    }

    void Scan(World world)
    {
        Scans++;
        var list = new List<TerminalView>();
        var cams = new List<CameraView>();
        foreach (var site in world.Buildings.All)
        {
            if (IsCameraRecord(site.Record))
            {
                bool offline = !site.Complete || site.Destroyed || site.Ruined;
                string fallback = !string.IsNullOrWhiteSpace(site.Name) ? site.Name : "SECURITY CAM";
                string cname = !string.IsNullOrWhiteSpace(site.CustomName) ? site.CustomName! : fallback;
                cams.Add(new CameraView(site.Id, cname, site.Position, site.Rotation, offline));
                continue;
            }
            if (!site.Complete || site.Destroyed || site.Ruined) continue;
            if (site.Record == TerminalRecord)
            {
                int cores = 0;
                if (world.Machines.Find(site.Id)?.Storage is { } store)
                    foreach (var item in store.Items)
                        if (item.Record == AiCore) cores += Math.Max(1, item.Quantity);
                string name = !string.IsNullOrWhiteSpace(site.CustomName) ? site.CustomName! : "outpost";
                list.Add(new TerminalView(site.Id, name, cores, site.Position));
            }
        }
        s_view = [.. list];
        s_cameras = [.. cams];

        // Scan player squad members wearing a NarkOS Wrist Unit in their Belt slot for wireless uplink
        var wearers = new List<WristWearer>();
        var chars = world.Characters;
        for (int s = 0; s < chars.HighWater; s++)
        {
            if (!chars.Next[s].Alive || chars.Cold(s) is not { IsPlayer: true } cold) continue;
            var inv = cold.Inventory;
            if (inv is null) continue;
            bool wearing = false;
            foreach (var it in inv.Items)
            {
                if (it.Record == WristUnitRecord && string.Equals(it.Section, "belt", StringComparison.OrdinalIgnoreCase))
                {
                    wearing = true;
                    break;
                }
            }
            if (wearing)
                wearers.Add(new WristWearer(s, string.IsNullOrWhiteSpace(cold.Name) ? "operator" : cold.Name, chars.Next[s].Position));
        }
        s_wristWearers = [.. wearers];
    }

    /// <summary>Test (F10 row, headless proof): a finished terminal beside the selected character, with that many AI Cores in its store.</summary>
    public void PlaceForTest(World world, Vector3 fallback, IReadOnlyList<CharacterId> selected, int cores)
    {
        if (_construction is null) { NarkOSMod.Log("terminal: no construction system"); return; }
        var near = fallback;
        foreach (var id in selected)
            if (world.Characters.TryResolveNext(id, out int slot)) { near = world.Characters.Next[slot].Position; break; }
        var at = near + new Vector3(25, 0, 0);
        at = at with { Y = world.Walkability.GroundHeight(at.X, at.Z, at.Y) };
        var sites = _construction.PlaceSites(world, [new PlannedBuilding(TerminalRecord, at, Quaternion.Identity)], complete: true);
        var site = sites.Length > 0 ? sites[0] : null;
        if (site is null) { NarkOSMod.Log($"terminal: placement refused at {at} (too close to a town you do not own?)"); return; }
        Placed++;
        int put = 0;
        if (world.Machines.Find(site.Id)?.Storage is { } store)
            for (int i = 0; i < cores; i++)
                if (_items.Create(AiCore, 1) is { } core && store.Add(core)) put++;
        NarkOSMod.Log($"terminal: placed {site.Id} at {site.Position}, {put} of {cores} AI Core(s) in its store{(world.Machines.Find(site.Id) is null ? " (NO STORE: the record has no storage functionality?)" : "")}");
        Scan(world);
    }

    /// <summary>Deposit breach loot (AI Core ONLY for Ruined/Ancient Labs; Ancient Science Book for other ruins) into the active
    /// operator's or squad's inventory first (so a full 8-core terminal never swallows it), falling back to terminal storage only if free.</summary>
    public bool GrantBreachReward(World world, bool isRuinedLab, string? terminalSiteId, Action<string>? report = null)
    {
        string? record = isRuinedLab ? AiCore : _ancientBookRecord;
        string label = isRuinedLab ? "AI Core" : "Ancient Science Book";
        if (string.IsNullOrEmpty(record))
        {
            report?.Invoke($"Archive data decrypted (no physical {label} record found).");
            return false;
        }
        var item = _items.Create(record, 1);
        if (item is null) return false;

        // 1. Try selected player character(s) first
        var chars = world.Characters;
        try
        {
            foreach (var sel in PZA.MeitouUi.PzaUi.SelectedCharacters())
            {
                if (sel.Slot >= 0 && sel.Slot < chars.HighWater && chars.Next[sel.Slot].Alive
                    && chars.Cold(sel.Slot) is { IsPlayer: true, Inventory: { } inv } cold && inv.Add(item))
                {
                    string who = string.IsNullOrWhiteSpace(cold.Name) ? "operator" : cold.Name;
                    NarkOSMod.Log($"terminal: breach delivered 1x {label} to '{who}'");
                    report?.Invoke($"1x {label} added to {who}'s inventory.");
                    return true;
                }
            }
        }
        catch (Exception e) when (e is not OutOfMemoryException) { }

        // 2. Try any living player squad member with free bag space
        for (int s = 0; s < chars.HighWater; s++)
        {
            if (!chars.Next[s].Alive || chars.Cold(s) is not { IsPlayer: true, Inventory: { } inv } cold) continue;
            if (inv.Add(item))
            {
                string who = string.IsNullOrWhiteSpace(cold.Name) ? "squad member" : cold.Name;
                NarkOSMod.Log($"terminal: breach delivered 1x {label} to '{who}'");
                report?.Invoke($"1x {label} added to {who}'s inventory.");
                return true;
            }
        }

        // 3. Last resort: active terminal storage (only if it has room)
        var targetId = terminalSiteId ?? s_view.FirstOrDefault()?.Site;
        if (!string.IsNullOrEmpty(targetId) && world.Machines.Find(targetId)?.Storage is { } store && store.Add(item))
        {
            NarkOSMod.Log($"terminal: breach deposited 1x {label} into terminal '{targetId}'");
            report?.Invoke($"Squad bags full — 1x {label} deposited into terminal storage.");
            Scan(world);
            return true;
        }

        NarkOSMod.Log($"terminal: breach reward ({label}) could not fit in squad inventories or terminal storage");
        report?.Invoke($"WARNING: Squad inventories & terminal storage full — {label} could not be stored!");
        return false;
    }

    public bool GrantAiCore(World world, string? terminalSiteId) => GrantBreachReward(world, isRuinedLab: true, terminalSiteId);
}

/// <summary>The terminal's right-click row: "Switch on" with its cores and compute, or why it cannot start.</summary>
public sealed class TerminalMenu : IUiExtension
{
    public string Id => "pza-narkos";
    public static long Asked;

    public void Register(UiRegistration r) => r.AddMenuVerbs(Rows);

    static IEnumerable<UiMenuVerb> Rows(UiMenuTargetContext c)
    {
        if (c.Target.Kind != UiMenuTargetKind.Building || c.Target.Id is not { } site) return [];
        if (c.Target.Record == TerminalSystem.CasinoTerminalRecord)
        {
            Asked++;
            var house = new TerminalView(site, TerminalSystem.CasinoName, TerminalSystem.HouseCores, default);
            string hl = Strings.T("menu.on").Replace("{0}", house.Cores.ToString(System.Globalization.CultureInfo.InvariantCulture)).Replace("{1}", Compute.Ops(house.Cores));
            return [new UiMenuVerb(hl, () => NarkOSMod.UseTerminal(house)) { Colour = new Vector4(0.4f, 1f, 0.55f, 1f) }];
        }
        if (c.Target.Record != TerminalSystem.TerminalRecord) return [];
        Asked++;
        var view = TerminalSystem.View.FirstOrDefault(v => v.Site == site);
        if (view is null) return [];
        if (!Compute.CanBoot(view.Cores))
            return [new UiMenuVerb(Strings.T("menu.no_core"), () => { }) { Unavailable = true }];
        string label = Strings.T("menu.on").Replace("{0}", view.Cores.ToString(System.Globalization.CultureInfo.InvariantCulture)).Replace("{1}", Compute.Ops(view.Cores));
        return [new UiMenuVerb(label, () => NarkOSMod.UseTerminal(view)) { Colour = new Vector4(0.4f, 1f, 0.55f, 1f) }];
    }
}
