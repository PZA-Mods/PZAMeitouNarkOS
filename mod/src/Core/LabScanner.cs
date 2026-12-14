// PZA's NarkOS: Ancient Lab frequency scanner and Science-checked ping ('scan', 'ping'), game-free. Author: PZA. Licence: GPLv3 or later.
// Jorin + PZA idea (2026-12-07): scan for nearby Ancient Labs / Ruins (range scales with AI Cores), then 'ping <n>' checked against the
// operator's Science skill. Success reveals the site's name, exact coordinates and bearing; failure triggers a permanent per-save Second
// Empire ICE lockout (you can still find the ruin the old-fashioned way). OkranOS blocks the frequency via the Inquisition filter.
using System.Text;

namespace PZA.NarkOS.Core;

public enum LabStatus : byte { Unknown = 0, Pinged = 1, LockedOut = 2, Hacked = 3 }

public sealed record LabSite(string Id, string Name, float X, float Z, int Difficulty, int GuardCount = 0);

public sealed record OperatorSnapshot(string Name, float Science, float X, float Z);

public sealed class LabScanner
{
    public const string SaveKey = "_labs";
    public const int MaxScanRows = 16;

    readonly Dictionary<string, LabStatus> _state = new(StringComparer.Ordinal);
    readonly HashSet<string> _probed = new(StringComparer.Ordinal);
    readonly List<LabSite> _lastScan = [];
    public int IceTrips { get; private set; }

    public int TrackedCount => _state.Count;

    public LabStatus StatusOf(string id) => _state.TryGetValue(id, out var st) ? st : LabStatus.Unknown;
    public bool IsProbed(string id) => _probed.Contains(id);
    /// <summary>The labs already breached and drained.</summary>
    public IEnumerable<string> Drained => _state.Where(s => s.Value == LabStatus.Hacked).Select(s => s.Key);

    public void Clear()
    {
        _state.Clear();
        _probed.Clear();
        _lastScan.Clear();
        IceTrips = 0;
    }

    /// <summary>Antenna range in Kenshi world units: 1 core = 18,000 (~1.8 km), 8 cores = 102,000 (continent-wide).</summary>
    public static float RangeForCores(int cores) => 6_000f + 12_000f * Compute.Used(cores);

    /// <summary>Deterministic difficulty (25..80) based on site name keywords (Ancient Labs / Armouries are hardened).</summary>
    public static int DifficultyFor(string name)
    {
        string n = (name ?? "").ToLowerInvariant();
        if (n.Contains("ancient") || n.Contains("armoury") || n.Contains("armory") || n.Contains("ashland") || n.Contains("dome")) return 65;
        if (n.Contains("lab") || n.Contains("workshop") || n.Contains("library") || n.Contains("vault")) return 52;
        if (n.Contains("tower") || n.Contains("post") || n.Contains("outpost")) return 40;
        return 30;
    }

    /// <summary>Success probability (0.10 .. 0.95) from operator Science + AI Core assist vs site difficulty.</summary>
    public static float PingChance(float science, int cores, int difficulty)
    {
        float effective = Math.Clamp(science, 0f, 100f) + Compute.Used(cores) * 4f;
        return Math.Clamp(0.20f + (effective - difficulty) * 0.014f, 0.10f, 0.95f);
    }

    /// <summary>Run 'scan': find nearby Ancient Labs / Ruins within AI Core range and cache numbered signal IDs.</summary>
    public List<Line> Scan(Flavour flavour, IReadOnlyList<LabSite> allSites, OperatorSnapshot op, int cores)
    {
        if (flavour == Flavour.OkranOS) return BlockedByInquisition();

        float range = RangeForCores(cores);
        _lastScan.Clear();
        var nearby = allSites
            .Select(s => (Site: s, Dist: Dist(op.X, op.Z, s.X, s.Z)))
            .Where(x => x.Dist <= range)
            .OrderBy(x => x.Dist)
            .Take(MaxScanRows)
            .ToList();

        var outp = new List<Line>
        {
            new($"ANCIENT FREQ SCAN  ({Compute.Used(cores)} core, range {range / 1000f:0.0} km)", Ink.Bright),
            new($"Operator: {op.Name} (Science {op.Science:0})  Pos: ({op.X:0}, {op.Z:0})", Ink.Dim),
            new(new string('-', Screen.Cols), Ink.Dim),
        };

        if (nearby.Count == 0)
        {
            outp.Add(new("No Second Empire beacons detected within antenna range.", Ink.Normal));
            outp.Add(new("Install more AI Cores to widen scan range.", Ink.Dim));
            return outp;
        }

        for (int i = 0; i < nearby.Count; i++)
        {
            var (site, dist) = nearby[i];
            _lastScan.Add(site);
            string tag = $"SIG-{i + 1:00}";
            string dir = Bearing(op.X, op.Z, site.X, site.Z);
            var st = StatusOf(site.Id);
            if (st == LabStatus.Hacked)
            {
                string name = Cut(site.Name, 18);
                outp.Add(new($"{tag} {dist / 1000f,4:0.0}km {dir,-2} {name,-18} [BREACHED]", Ink.Dim));
            }
            else if (st == LabStatus.Pinged)
            {
                string name = Cut(site.Name, 18);
                outp.Add(new($"{tag} {dist / 1000f,4:0.0}km {dir,-2} {name,-18} ({site.X:0},{site.Z:0})", Ink.Bright));
            }
            else if (st == LabStatus.LockedOut)
            {
                outp.Add(new($"{tag} ~{dist / 1000f,3:0.0}km {dir,-2} [ICE LOCKOUT - NO CARRIER]", Ink.Dim));
            }
            else
            {
                int pct = (int)MathF.Round(PingChance(op.Science, cores, site.Difficulty) * 100f);
                outp.Add(new($"{tag} ~{dist / 1000f,3:0.0}km {dir,-2} [ENCRYPTED]  sec:{site.Difficulty}  est:{pct}%", Ink.Normal));
            }
        }
        int firstUnknown = -1, firstPinged = -1;
        for (int i = 0; i < _lastScan.Count; i++)
        {
            var st = StatusOf(_lastScan[i].Id);
            if (firstUnknown < 0 && st == LabStatus.Unknown) firstUnknown = i + 1;
            if (firstPinged < 0 && st == LabStatus.Pinged) firstPinged = i + 1;
        }
        if (firstUnknown > 0)
            outp.Add(new($"Next: type 'ping {firstUnknown}' to decode SIG-{firstUnknown:00} (Science check).", Ink.Dim));
        if (firstPinged > 0)
            outp.Add(new($"Decoded SIG-{firstPinged:00}: 'probe {firstPinged}' | 'logs {firstPinged}' | 'hack {firstPinged}'", Ink.Dim));
        else if (firstUnknown < 0)
            outp.Add(new("Commands: 'ping 1' | 'probe 1' | 'logs 1' | 'hack 1'", Ink.Dim));
        return outp;
    }

    /// <summary>Run 'ping <n|sig-nn>': attempt a Science-checked handshake with a scanned signal.</summary>
    public List<Line> Ping(Flavour flavour, string? target, OperatorSnapshot op, int cores, double roll01, out bool stateChanged)
    {
        stateChanged = false;
        if (flavour == Flavour.OkranOS) return BlockedByInquisition();

        if (_lastScan.Count == 0)
            return [new("ping: run 'scan' first to acquire nearby signals.", Ink.Inverse)];

        int idx = ParseSignalIndex(target);
        if (idx < 0 || idx >= _lastScan.Count)
            return [new($"ping: pick a signal 1..{_lastScan.Count} (e.g. 'ping 1').", Ink.Inverse)];

        var site = _lastScan[idx];
        string tag = $"SIG-{idx + 1:00}";
        float dist = Dist(op.X, op.Z, site.X, site.Z);
        string dir = Bearing(op.X, op.Z, site.X, site.Z);
        var st = StatusOf(site.Id);

        if (st == LabStatus.LockedOut)
        {
            return
            [
                new($"{tag}: CONNECTION REFUSED (PERMANENT ICE LOCKOUT).", Ink.Inverse),
                new("This facility blacklisted your terminal. Hunt it down on foot.", Ink.Dim),
            ];
        }
        if (st == LabStatus.Hacked)
        {
            return
            [
                new($"{tag} ALREADY BREACHED: {site.Name}", Ink.Dim),
                new($"  Coordinates : X {site.X:0}  Z {site.Z:0}  ({dist / 1000f:0.00} km {dir})", Ink.Normal),
            ];
        }
        if (st == LabStatus.Pinged)
        {
            return
            [
                new($"{tag} ALREADY DECODED: {site.Name}", Ink.Bright),
                new($"  Coordinates : X {site.X:0}  Z {site.Z:0}", Ink.Normal),
                new($"  Vector      : {dist / 1000f:0.00} km {dir} from current position", Ink.Normal),
                new($"  Ready for remote intrusion: type 'hack {idx + 1}'.", Ink.Dim),
            ];
        }

        float chance = PingChance(op.Science, cores, site.Difficulty);
        double r = double.IsFinite(roll01) ? Math.Clamp(roll01, 0.0, 0.999999) : 0.999999;
        bool ok = r < chance;
        _state[site.Id] = ok ? LabStatus.Pinged : LabStatus.LockedOut;
        stateChanged = true;

        if (ok)
        {
            return
            [
                new($"PING {tag} ... HANDSHAKE ACCEPTED ({(int)(chance * 100)}% chance)", Ink.Bright),
                new($"  FACILITY    : {site.Name}", Ink.Bright),
                new($"  COORDINATES : X {site.X:0}  Z {site.Z:0}", Ink.Normal),
                new($"  BEARING     : {dist / 1000f:0.00} km {dir}  (Science {op.Science:0})", Ink.Normal),
                new($"Next: 'probe {idx + 1}' (guards) | 'logs {idx + 1}' (lore) | 'hack {idx + 1}' (breach)", Ink.Dim),
            ];
        }
        IceTrips++;
        var fail = new List<Line>
        {
            new($"PING {tag} ... HANDSHAKE REJECTED ({(int)(chance * 100)}% chance)", Ink.Inverse),
            new("SECOND EMPIRE ICE ENGAGED: terminal signature blacklisted.", Ink.Inverse),
            new("Node permanently locked out on NarkOS. Find it the old way.", Ink.Dim),
        };
        if (IceTrips >= 2)
            fail.Add(new($"WARNING: {IceTrips} ICE TRIPS LOGGED — HOSTILE TRACE ACTIVE.", Ink.Inverse));
        return fail;
    }

    /// <summary>Bucket guard count into Jorin's presence tiers: NONE, LOW (1-3), MODERATE (4-7), HIGH (8+).</summary>
    public static (string Protocol, string Presence) GuardTier(int count) => count switch
    {
        <= 0 => ("DORMANT", "NONE (0)"),
        <= 3 => ("ACTIVE", "LOW (1-3)"),
        <= 7 => ("ACTIVE", "MODERATE (4-7)"),
        _ => ("ACTIVE", "HIGH (8+)"),
    };

    /// <summary>Run 'probe <n>': second Science check on a decoded lab to read interior guard presence (includes modded entities).</summary>
    public List<Line> Probe(Flavour flavour, string? target, OperatorSnapshot op, int cores, double roll01, Func<LabSite, int>? liveGuards, out bool stateChanged)
    {
        stateChanged = false;
        if (flavour == Flavour.OkranOS) return BlockedByInquisition();
        if (_lastScan.Count == 0) return [new("probe: run 'scan' and 'ping <n>' first.", Ink.Inverse)];

        int idx = ParseSignalIndex(target);
        if (idx < 0 || idx >= _lastScan.Count)
            return [new($"probe: pick a decoded signal 1..{_lastScan.Count}.", Ink.Inverse)];

        var site = _lastScan[idx];
        string tag = $"SIG-{idx + 1:00}";
        var st = StatusOf(site.Id);
        if (st == LabStatus.Unknown) return [new($"{tag}: encrypted. Run 'ping {idx + 1}' before probing.", Ink.Inverse)];
        if (st == LabStatus.LockedOut) return [new($"{tag}: CONNECTION REFUSED (PERMANENT ICE LOCKOUT).", Ink.Inverse)];

        int count = liveGuards is not null ? liveGuards(site) : site.GuardCount;
        var (proto, pres) = GuardTier(count);

        if (_probed.Contains(site.Id))
        {
            return
            [
                new($"TELEMETRY {tag} ({site.Name}):", Ink.Bright),
                new($"  SECURITY_PROTOCOL: {proto}", Ink.Normal),
                new($"  - PRESENCE: {pres}", count >= 8 ? Ink.Inverse : Ink.Bright),
            ];
        }

        int probeDiff = Math.Min(90, site.Difficulty + 8);
        float chance = PingChance(op.Science, cores, probeDiff);
        double r = double.IsFinite(roll01) ? Math.Clamp(roll01, 0.0, 0.999999) : 0.999999;
        stateChanged = true;

        if (r < chance)
        {
            _probed.Add(site.Id);
            return
            [
                new($"PROBE {tag} ... BIOSCAN COMPLETE ({(int)(chance * 100)}% chance)", Ink.Bright),
                new($"  FACILITY: {site.Name}", Ink.Normal),
                new($"  SECURITY_PROTOCOL: {proto}", Ink.Normal),
                new($"  - PRESENCE: {pres}", count >= 8 ? Ink.Inverse : Ink.Bright),
            ];
        }

        _state[site.Id] = LabStatus.LockedOut;
        IceTrips++;
        var fail = new List<Line>
        {
            new($"PROBE {tag} ... COUNTERMEASURE TRIGGERED ({(int)(chance * 100)}% chance)", Ink.Inverse),
            new("SECOND EMPIRE ICE ENGAGED: terminal blacklisted permanently.", Ink.Inverse),
            new("Probe failed — you'll have to scout it on foot.", Ink.Dim),
        };
        if (IceTrips >= 2)
            fail.Add(new($"WARNING: {IceTrips} ICE TRIPS LOGGED — HOSTILE TRACE ACTIVE.", Ink.Inverse));
        return fail;
    }

    static readonly (string Code, string Title, string Body)[] s_archives =
    [
        ("LOG-2E-014", "HYDRAULIC KNIGHT DISPATCH", "Maintenance bay sealed. Three Spider units left on autonomous patrol; recall key corrupted during the Fall."),
        ("LOG-2E-089", "OBEDIENCE TELEMETRY", "Do not query the northern pits. All Behemoth transponders went silent on cycle 4412. Purge local memory."),
        ("LOG-2E-203", "CORE SYNTHESIS MANIFEST", "AI Core fabrication halted — insufficient refined CPU cores. Reserve unit sealed inside vault sub-level."),
        ("LOG-2E-317", "EXILE DIRECTIVE // CAT-LON", "The humans grow restless again. Reinforce the Ashlands perimeter and lock all outer archive uplinks."),
        ("LOG-2E-402", "SECURITY SPIDER FIRMWARE v9", "Friend-or-foe tables degraded. Units now treat all biological signatures as unauthorized trespassers."),
        ("LOG-2E-519", "RESEARCH ARCHIVE BACKUP", "Ancient Science volumes moved to upper-tier safes before floodwater breached the lower generator room."),
        ("LOG-2E-640", "SKELETON REPAIR LOG", "CPU drift detected in garrison units. Reset recommended before thrall-protocol override engages."),
        ("LOG-2E-771", "ORBITAL EYE WATCH", "Venge relay still cycling at 40% output. Keep daytime caravans under rock cover until beam drifts east."),
    ];

    /// <summary>Run 'logs <n>': read decoded Second Empire archive logs from a pinged or breached facility.</summary>
    public List<Line> Logs(Flavour flavour, string? target, IReadOnlyList<LabSite> allSites, OperatorSnapshot op)
    {
        if (flavour == Flavour.OkranOS) return BlockedByInquisition();
        if (_lastScan.Count == 0) return [new("logs: run 'scan' and 'ping <n>' first.", Ink.Inverse)];
        int idx = ParseSignalIndex(target);
        if (idx < 0 || idx >= _lastScan.Count)
            return [new($"logs: pick a decoded signal 1..{_lastScan.Count}.", Ink.Inverse)];

        var site = _lastScan[idx];
        var st = StatusOf(site.Id);
        if (st == LabStatus.Unknown) return [new($"SIG-{idx + 1:00}: encrypted. Run 'ping {idx + 1}' first.", Ink.Inverse)];
        if (st == LabStatus.LockedOut) return [new($"SIG-{idx + 1:00}: PERMANENT ICE LOCKOUT. Archive unreachable.", Ink.Inverse)];

        uint hash = 2166136261u;
        foreach (char c in site.Id) hash = (hash ^ c) * 16777619u;
        var entry = s_archives[hash % (uint)s_archives.Length];

        var outp = new List<Line>
        {
            new($"ARCHIVE {entry.Code} // {site.Name.ToUpperInvariant()}", Ink.Bright),
            new($"SUBJECT: {entry.Title}", Ink.Bright),
            new(new string('-', Screen.Cols), Ink.Dim),
            new(entry.Body, Ink.Normal),
        };

        // Cross-reference hint to the nearest other undecoded Ancient Lab
        LabSite? hint = null;
        float best = float.PositiveInfinity;
        foreach (var other in allSites)
        {
            if (other.Id == site.Id || StatusOf(other.Id) != LabStatus.Unknown) continue;
            float d = Dist(site.X, site.Z, other.X, other.Z);
            if (d < best) { best = d; hint = other; }
        }
        if (hint is not null)
        {
            string dir = Bearing(site.X, site.Z, hint.X, hint.Z);
            outp.Add(new($"[XREF] Secondary relay detected ~{best / 1000f:0.0} km {dir} of this lab.", Ink.Dim));
        }
        return outp;
    }

    /// <summary>ICE countdown seconds for a cyberspace breach: scales with Science + AI Cores vs facility difficulty.</summary>
    public static double BreachSeconds(float science, int cores, int difficulty) =>
        Math.Clamp(48.0 + Math.Clamp(science, 0f, 100f) * 0.45 + Compute.Used(cores) * 4.0 - difficulty * 0.25, 28.0, 110.0);

    /// <summary>Validate 'hack <n>': returns null error lines + site/timeLimit when ready to launch cyberspace breach.</summary>
    public List<Line>? PrepareHack(Flavour flavour, string? target, OperatorSnapshot op, int cores, out LabSite? site, out double timeLimit)
    {
        site = null;
        timeLimit = 0;
        if (flavour == Flavour.OkranOS) return BlockedByInquisition();
        if (_lastScan.Count == 0) return [new("hack: run 'scan' and 'ping <n>' first.", Ink.Inverse)];
        int idx = ParseSignalIndex(target);
        if (idx < 0 || idx >= _lastScan.Count) return [new($"hack: pick a decoded signal 1..{_lastScan.Count}.", Ink.Inverse)];

        var s = _lastScan[idx];
        var st = StatusOf(s.Id);
        if (st == LabStatus.Unknown) return [new($"SIG-{idx + 1:00}: encrypted. Run 'ping {idx + 1}' before hacking.", Ink.Inverse)];
        if (st == LabStatus.LockedOut) return [new($"SIG-{idx + 1:00}: PERMANENT ICE LOCKOUT. Cannot breach.", Ink.Inverse)];
        if (st == LabStatus.Hacked) return [new($"SIG-{idx + 1:00} ({s.Name}): already breached and drained.", Ink.Dim)];

        site = s;
        timeLimit = BreachSeconds(op.Science, cores, s.Difficulty);
        return null;
    }

    /// <summary>Record the outcome of a cyberspace breach: success -> Hacked, ICE timeout -> LockedOut.</summary>
    public void CompleteHack(string siteId, bool success)
    {
        _state[siteId] = success ? LabStatus.Hacked : LabStatus.LockedOut;
        if (!success) IceTrips++;
    }

    static List<Line> BlockedByInquisition() =>
    [
        new("HERETICAL SECOND EMPIRE FREQUENCY DETECTED.", Ink.Inverse),
        new("Blocked by Phoenix Inquisition Filter (OkranOS).", Ink.Dim),
    ];

    public static int ParseSignalIndex(string? arg)
    {
        if (string.IsNullOrWhiteSpace(arg)) return -1;
        string s = arg.Trim().ToLowerInvariant();
        if (s.StartsWith("sig-", StringComparison.Ordinal)) s = s[4..];
        else if (s.StartsWith("sig", StringComparison.Ordinal)) s = s[3..];
        return int.TryParse(s, out int n) && n >= 1 ? n - 1 : -1;
    }

    static float Dist(float x0, float z0, float x1, float z1)
    {
        float dx = x1 - x0, dz = z1 - z0;
        return MathF.Sqrt(dx * dx + dz * dz);
    }

    /// <summary>8-way compass bearing in Kenshi world coords (+X east, -Z north).</summary>
    public static string Bearing(float x0, float z0, float x1, float z1)
    {
        float dx = x1 - x0, dz = z1 - z0;
        if (dx * dx + dz * dz < 1f) return "--";
        // Kenshi map: +X is East, -Z is North (atan2(dx, -dz) gives 0 = N, 90 = E)
        double deg = Math.Atan2(dx, -dz) * (180.0 / Math.PI);
        if (deg < 0) deg += 360.0;
        int sector = (int)Math.Floor((deg + 22.5) / 45.0) & 7;
        return sector switch { 0 => "N", 1 => "NE", 2 => "E", 3 => "SE", 4 => "S", 5 => "SW", 6 => "W", _ => "NW" };
    }

    static string Cut(string s, int n) => s.Length <= n ? s : s[..n];

    /// <summary>Serialize pinged/locked-out lab states for NarkSave.</summary>
    public byte[] SaveBytes()
    {
        using var ms = new MemoryStream();
        using var w = new BinaryWriter(ms, Encoding.UTF8, leaveOpen: true);
        w.Write((byte)'N'); w.Write((byte)'L'); w.Write((byte)'A'); w.Write((byte)'B');
        w.Write((byte)2);
        w.Write(_state.Count);
        foreach (var (id, st) in _state)
        {
            w.Write(id);
            w.Write((byte)st);
        }
        w.Write(_probed.Count);
        foreach (var id in _probed) w.Write(id);
        w.Write(IceTrips);
        return ms.ToArray();
    }

    /// <summary>Restore pinged/locked-out/probed lab states from NarkSave (supports v1 & v2; ignores corrupt streams safely).</summary>
    public bool LoadBytes(ReadOnlySpan<byte> data)
    {
        if (data.Length < 9 || data[0] != 'N' || data[1] != 'L' || data[2] != 'A' || data[3] != 'B' || (data[4] != 1 && data[4] != 2))
            return false;
        try
        {
            using var ms = new MemoryStream(data.ToArray());
            using var r = new BinaryReader(ms, Encoding.UTF8);
            r.ReadBytes(4);
            byte ver = r.ReadByte();
            int count = r.ReadInt32();
            if (count < 0 || count > 2048) return false;
            var loaded = new Dictionary<string, LabStatus>(StringComparer.Ordinal);
            for (int i = 0; i < count; i++)
            {
                string id = r.ReadString();
                byte st = r.ReadByte();
                if (id.Length > 0 && id.Length <= 128 && st <= (byte)LabStatus.Hacked)
                    loaded[id] = (LabStatus)st;
            }
            var probed = new HashSet<string>(StringComparer.Ordinal);
            if (ver >= 2 && ms.Position + 4 <= ms.Length)
            {
                int pCount = r.ReadInt32();
                if (pCount < 0 || pCount > 2048) return false;
                for (int i = 0; i < pCount; i++)
                {
                    string id = r.ReadString();
                    if (id.Length > 0 && id.Length <= 128) probed.Add(id);
                }
            }
            int trips = 0;
            if (ver >= 2 && ms.Position + 4 <= ms.Length) trips = Math.Clamp(r.ReadInt32(), 0, 1000);
            _state.Clear();
            foreach (var (k, v) in loaded) _state[k] = v;
            _probed.Clear();
            foreach (var p in probed) _probed.Add(p);
            IceTrips = trips;
            return true;
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            return false;
        }
    }
}
