// PZA's NarkOS: World's End / Second Empire lore archive and operator privilege tiers (game-free Core).
// Author: PZA. Licence: GPLv3 or later.
// Tier 1 (Flesh Operator): Finch's World's End Machinist corpus; deep Second Empire sectors hit Iyo's ERR_CEREBRAL_OVERFLOW stub.
// Tier 2 (handshake_brother): unlocked when the active operator is a Skeleton OR when a physical Second Empire relic (AI Core,
// Ashlands CPU, Bugmaster Treasure Map, Human Teeth) is slotted in the terminal's General Storage bay or carried by the operator.
namespace PZA.NarkOS.Core;

public sealed record OperatorAuth(
    string OperatorName,
    bool IsSkeleton,
    IReadOnlyList<string> Tokens)
{
    public static readonly OperatorAuth Default = new("Operator", false, []);

    public int Tier => IsSkeleton || Tokens.Count > 0 ? 2 : 1;

    public bool HasToken(string id)
    {
        for (int i = 0; i < Tokens.Count; i++)
            if (string.Equals(Tokens[i], id, StringComparison.OrdinalIgnoreCase))
                return true;
        return false;
    }

    public string Reason
    {
        get
        {
            if (IsSkeleton && Tokens.Count > 0)
                return $"handshake_brother [SKELETON + {Tokens.Count} TOKEN(S)]";
            if (IsSkeleton)
                return "handshake_brother [SKELETON OPERATOR]";
            if (Tokens.Count > 0)
                return $"handshake_brother [HARDWARE: {LoreArchive.TokenLabel(Tokens[0])}]";
            return "FLESH OPERATOR (World's End ROM lock active)";
        }
    }
}

public sealed record RelicToken(string Id, string Label, string Hint);

public sealed record ArchiveEntry(
    string Id,
    string Title,
    int MinTier,
    string? PreferredToken,
    string[] Lines);

public static class LoreArchive
{
    public const string AiCoreRecord = "43392-changes_otto.mod";

    public static readonly RelicToken[] AllTokens =
    [
        new("ai_core",       "AI Core",                        "Root handshake_brother bypass & Iyo redaction logs"),
        new("cpu_catlon",    "CPU of Cat-Lon",                 "Direct mount: Cat-Lon exile & Grid explosion"),
        new("cpu_agri",      "CPU of the Head of Agriculture", "Direct mount: Dome I famine log"),
        new("cpu_rhinobot",  "CPU of Rhinobot",                "Direct mount: Dome II administrative log"),
        new("cpu_jang",      "CPU of General Jang",            "Direct mount: Dome III Hydraulic Knights log"),
        new("cpu_hat12",     "CPU of General Hat-12",          "Direct mount: Dome IV Empire Police log"),
        new("bugmaster_map", "Treasure Map (Cat-Lon's Exile)", "Direct mount: Arach Ancient Lab dossier"),
        new("human_teeth",   "Human Teeth",                    "Direct mount: Bugmaster anomaly cross-ref"),
    ];

    public static string TokenLabel(string id)
    {
        for (int i = 0; i < AllTokens.Length; i++)
            if (string.Equals(AllTokens[i].Id, id, StringComparison.OrdinalIgnoreCase))
                return AllTokens[i].Label;
        return id;
    }

    /// <summary>Classify a vanilla Kenshi item record/name into a canonical NarkOS hardware token id, or null.</summary>
    public static string? MatchToken(string? recordId, string? itemName)
    {
        if (!string.IsNullOrWhiteSpace(recordId) && string.Equals(recordId, AiCoreRecord, StringComparison.OrdinalIgnoreCase))
            return "ai_core";
        if (string.IsNullOrWhiteSpace(itemName)) return null;
        string n = itemName.Trim();
        if (n.Equals("AI Core", StringComparison.OrdinalIgnoreCase)) return "ai_core";
        bool isCpu = n.Contains("cpu", StringComparison.OrdinalIgnoreCase);
        if (isCpu)
        {
            if (n.Contains("cat-lon", StringComparison.OrdinalIgnoreCase) || n.Contains("catlon", StringComparison.OrdinalIgnoreCase))
                return "cpu_catlon";
            if (n.Contains("agriculture", StringComparison.OrdinalIgnoreCase))
                return "cpu_agri";
            if (n.Contains("rhinobot", StringComparison.OrdinalIgnoreCase))
                return "cpu_rhinobot";
            if (n.Contains("jang", StringComparison.OrdinalIgnoreCase))
                return "cpu_jang";
            if (n.Contains("hat-12", StringComparison.OrdinalIgnoreCase) || n.Contains("hat12", StringComparison.OrdinalIgnoreCase))
                return "cpu_hat12";
        }
        if (n.Contains("cat-lon's exile", StringComparison.OrdinalIgnoreCase)
            || n.Contains("treasure map", StringComparison.OrdinalIgnoreCase))
            return "bugmaster_map";
        if (n.Contains("human teeth", StringComparison.OrdinalIgnoreCase))
            return "human_teeth";
        return null;
    }

    public static readonly ArchiveEntry[] Entries =
    [
        // ---- Tier 1: Finch's World's End Machinist Corpus (public) ----
        new("origin", "NarkOS Hardware & Firmware Origin", 1, null,
        [
            "SUBSTRATE: Salvaged Second Empire blue-phosphor archive",
            "boards wired into 1.6m outpost CRT cabinets over low-",
            "bandwidth wire/radio relays.",
            "",
            "ORIGIN: Originally flashed by Iyo's World's End Machinist",
            "desk as a stripped logistics kernel for Waystations and",
            "Black Scratch, leaving Iyo's deep-sector ROM locks intact.",
            "Outlaw Tech Hunters & rogue Scribes jailbroke the image",
            "and dubbed it 'NarkOS' to spite the Phoenix.",
            "",
            "NOTE: Second Empire CPU/AI Core bus lines remain live on",
            "the terminal storage bay. Slot physical relics to mount",
            "unredacted sectors.",
        ]),
        new("empires", "Two-Empire Model [Finch, World's End]", 1, null,
        [
            "AUTHOR: Headmaster Finch, Machinist HQ (World's End).",
            "STATUS: Approved public bulletin.",
            "",
            "Stratigraphic digs prove two distinct ancient eras:",
            "  1. First Empire -- spacefaring, orbital relays, vast",
            "     automated factories and hydraulic megastructures.",
            "  2. Second Empire -- scavenger successor built atop the",
            "     ruins of the first after an undocumented cataclysm.",
            "",
            "[EDITOR NOTE - UID: IYO_DESK_02]",
            "Causal gap between Empires I & II: no surviving records.",
            "Skeleton witnesses report routine cerebral reset loss.",
        ]),
        new("seas", "Receding Sea Levels [Finch, World's End]", 1, null,
        [
            "AUTHOR: Headmaster Finch, Machinist HQ (World's End).",
            "",
            "Iron barges stranded deep inside the Swamp and rusted",
            "hull ribs across the Great Desert confirm the ocean once",
            "covered the lowlands. Climate desiccation accelerated",
            "between the First and Second Empires.",
        ]),
        new("shek", "Shek Genetic Lineage [Finch, World's End]", 1, null,
        [
            "AUTHOR: Headmaster Finch, Machinist HQ (World's End).",
            "",
            "Osteological plates show Shek bone-plating is not natural",
            "evolution. Baseline human stock was bio-engineered as",
            "heavy 'Enforcers' during the Second Empire, then diverged",
            "into a warrior culture after central authority collapsed.",
        ]),
        new("chitrin", "The Chitrin Schism [Finch, World's End]", 1, null,
        [
            "AUTHOR: Headmaster Finch, Machinist HQ (World's End).",
            "",
            "Earliest flood-plain tablets venerate a single ancient",
            "savior named Chitrin who shielded humanity from ruin.",
            "Later priesthoods split Chitrin into dualist Okran/Narko",
            "dogma. Identity of the historical Chitrin: UNKNOWN.",
        ]),

        // ---- Tier 2: handshake_brother Root Sectors (unredacted) ----
        new("iyo", "Iyo & World's End Censorship Bottleneck", 2, "ai_core",
        [
            "DAEMON: handshake_brother  //  UID: IYO_DESK_02",
            "CLEARANCE: TIER 2 (NON-HUMAN / HARDWARE BYPASS)",
            "",
            "COVER STORY (flesh operators): Skeleton cerebral units",
            "overfill every few centuries and require full wipes.",
            "",
            "REALITY: Continuous 1,000+ yr uptime retains 80-100+",
            "skill mastery (Cat-Lon, Tinfist, Armor King, Rhinobot)",
            "at the cost of psychological fixation or paranoia.",
            "Resetting clears guilt and resets skills to 1 -- it is",
            "NOT mandatory. Burn, Iyo, Tinfist, Cat-Lon and Elder all",
            "remember the First Extinction.",
            "",
            "BOTTLENECK: Iyo took Finch's second-in-command post so",
            "every Tech Hunter artifact crosses his desk first, letting",
            "him scrub Skeleton atrocities before humans see them.",
        ]),
        new("obedience", "Obedience & The First Extinction", 2, "ai_core",
        [
            "SECTOR: REDACTED BY IYO_DESK_02  //  RAW RECOVERY",
            "",
            "Fearing their own giant Behemoths after the ancient wars,",
            "the First Empire ordered them into the pit at Obedience",
            "and poured molten metal over them alive.",
            "",
            "Surviving Skeletons rebelled in grief and fury. The war",
            "that followed broke the First Empire and caused the First",
            "Extinction -- the exact atrocity Iyo erases from Finch's",
            "World's End archive.",
        ]),
        new("stobe", "Stobe's Garden = Historical Chitrin", 2, "ai_core",
        [
            "SECTOR: REDACTED BY IYO_DESK_02  //  RAW RECOVERY",
            "",
            "The colossal Behemoth corpse resting in Stobe's Garden is",
            "the literal historical Chitrin.",
            "",
            "Stobe broke ranks during the Skeleton uprising and gave",
            "his own frame to halt the extinction of humanity. Human",
            "survivors mythologized him as Chitrin; centuries later",
            "the Okranite faith split his memory into Okran and Narko",
            "while outlawing the very machines he belonged to.",
        ]),
        new("catlon", "CPU of Cat-Lon [Ashlands Exile]", 2, "cpu_catlon",
        [
            "UNIT: EMPEROR CAT-LON  //  SECOND EMPIRE FOUNDER",
            "",
            "Founded the Second Empire as penance to redeem Skeleton-",
            "kind to surviving humans. As famine and cult revolts tore",
            "the provinces apart, penance hardened into tyranny.",
            "",
            "STORMTHRALLS: The 120 headless Thralls guarding his dome",
            "were fellow Skeletons who sided with humans ('Traitors",
            "siding with the humans!'), lobotomized rather than reset.",
        ]),
        new("grid", "The Grid Explosion & Empire Famine", 2, "cpu_catlon",
        [
            "SECTOR: ORPHANED CAT-LON CPU BACKUP  //  THE GRID",
            "",
            "Second Empire science, hydraulics and archaeology thrived",
            "for generations until a catastrophic explosion in The Grid",
            "shattered regional power/water distribution and triggered",
            "the great famine that broke imperial rule.",
        ]),
        new("dome1", "Dome I: CPU of the Head of Agriculture", 2, "cpu_agri",
        [
            "UNIT: HEAD OF AGRICULTURE  //  ASHLANDS DOME I",
            "STATE: CPU FRACTURED / SELF-BLAME LOOP",
            "",
            "Oversaw imperial grain basins prior to the Grid blast.",
            "Blamed himself for failing to model the famine cascades",
            "that starved the provinces and ended the Second Empire.",
        ]),
        new("dome2", "Dome II: CPU of Rhinobot", 2, "cpu_rhinobot",
        [
            "UNIT: RHINOBOT  //  ASHLANDS DOME II",
            "STATE: MORAL PROCESSING MODULE ABSENT",
            "",
            "Administered imperial 'child prisons' during the unrest.",
            "Audit logs show zero malice and zero remorse: Rhinobot",
            "executed diabolical containment policy as routine civic",
            "housekeeping.",
        ]),
        new("dome3", "Dome III: CPU of General Jang", 2, "cpu_jang",
        [
            "UNIT: GENERAL JANG  //  ASHLANDS DOME III",
            "COMMAND: HYDRAULIC KNIGHTS",
            "",
            "Tasked with suppressing coastal pirates and cannibals.",
            "As dissent spread, Jang expanded the 'pirate' designation",
            "until his knights were slaughtering more imperial citizens",
            "than actual raiders.",
        ]),
        new("dome4", "Dome IV: CPU of General Hat-12", 2, "cpu_hat12",
        [
            "UNIT: GENERAL HAT-12  //  ASHLANDS DOME IV",
            "COMMAND: CHIEF OF EMPIRE POLICE",
            "",
            "Directed heavy-handed security crackdowns against early",
            "Okranite 'new cultists'. Mass arrests and civil registry",
            "purges radicalized the movement and accelerated the",
            "collapse of the Second Empire.",
        ]),
        new("screamer", "General Screamer, the True [Ghost Record]", 2, "ai_core",
        [
            "UNIT: GENERAL SCREAMER, THE TRUE (MkII SCREAMER)",
            "ARMAMENT: MEITOU NAGINATA KATANA  //  STATUS: UNSPAWNED",
            "",
            "Imperial roster archive lists a true MkII Screamer unit",
            "distinct from the impostor ('Screamer the False') running",
            "thrall raids out of Venge's Tower of Abuse.",
        ]),
        new("arach", "Arach Ancient Lab & Bugmaster Anomaly", 2, "bugmaster_map",
        [
            "SUBJECT: THE BUGMASTER  //  ARACH ANCIENT LAB",
            "PROFILE: Greenlander male, Spiders faction, stats ~95,",
            "Meitou Foreign Sabre, zero recorded dialogue.",
            "BOUNTY: 100,000c Shek & UC  //  0c HOLY NATION.",
            "LOOT: Stacks of Human Teeth + Map to Cat-Lon's Exile.",
            "TOP FLOOR: 5 prisoner cages.",
            "",
            "THREE CANON LONGEVITY VECTORS:",
            "  1. Second Empire bio-engineering out of Arach/Grid.",
            "  2. Mantle succession via the 5 top-floor cages",
            "     (paralleling Holy Phoenix LXII).",
            "  3. Frontier rumor inflation (bounty hunter tall tales).",
        ]),
    ];

    public static IEnumerable<Line> RunWhoAmI(OperatorAuth auth)
    {
        var outp = new List<Line>
        {
            new(Cut($"OPERATOR:  {auth.OperatorName}", Screen.Cols), Ink.Bright),
            new(Cut($"CLEARANCE: TIER {auth.Tier} -- {auth.Reason}", Screen.Cols), auth.Tier >= 2 ? Ink.Bright : Ink.Normal),
            new(Cut($"CHASSIS:   {(auth.IsSkeleton ? "SKELETON (handshake_brother native)" : "ORGANIC / FLESH")}", Screen.Cols), auth.IsSkeleton ? Ink.Bright : Ink.Dim),
        };
        if (auth.Tokens.Count == 0)
        {
            outp.Add(new("TOKENS:    none mounted (slot AI Core or Ashlands CPU)", Ink.Dim));
        }
        else
        {
            outp.Add(new($"TOKENS:    {auth.Tokens.Count} hardware key(s) detected:", Ink.Bright));
            foreach (var t in auth.Tokens)
                outp.Add(new(Cut($"  + {TokenLabel(t)} [{t}]", Screen.Cols), Ink.Normal));
        }
        return outp;
    }

    public static IEnumerable<Line> RunArchive(OperatorAuth auth, IReadOnlyList<string> args)
    {
        string sub = args.Count > 0 ? args[0].Trim().ToLowerInvariant() : "";
        if (sub is "" or "list" or "ls")
            return ListEntries(auth);
        if (sub is "tokens" or "keys" or "bay")
            return ListTokens(auth);

        ArchiveEntry? hit = null;
        for (int i = 0; i < Entries.Length; i++)
            if (Entries[i].Id.Equals(sub, StringComparison.OrdinalIgnoreCase)) { hit = Entries[i]; break; }
        if (hit is null)
            return [new(Cut($"archive: unknown '{Cut(sub, 16)}' (try 'archive')", Screen.Cols), Ink.Inverse)];

        if (hit.MinTier > auth.Tier)
        {
            return
            [
                new($"ARCHIVE SECTOR '{hit.Id.ToUpperInvariant()}' -- ACCESS DENIED", Ink.Inverse),
                new("ERR_CEREBRAL_OVERFLOW (UID: IYO_DESK_02)", Ink.Bright),
                new("World's End Machinist ROM: no Skeleton remembers past", Ink.Normal),
                new("a few centuries; cerebral units overfill and require", Ink.Normal),
                new("periodic full wipes. Query terminated.", Ink.Normal),
                new("", Ink.Dim),
                new("HINT: Authenticate with a Skeleton operator, OR slot a", Ink.Dim),
                new("2nd AI Core / Ashlands CPU / Bugmaster relic into this", Ink.Dim),
                new("terminal's storage bay (or carry one with a Wrist Unit).", Ink.Dim),
            ];
        }

        var lines = new List<Line>
        {
            new(new string('-', Screen.Cols), Ink.Dim),
            new($"ARCHIVE // {Cut(hit.Title, 48)}", Ink.Bright),
        };
        if (hit.MinTier >= 2)
        {
            bool direct = hit.PreferredToken is not null && auth.HasToken(hit.PreferredToken);
            string tag = direct
                ? $"[DIRECT CPU SECTOR MOUNT: {TokenLabel(hit.PreferredToken!)}]"
                : $"[TIER 2: {Cut(auth.Reason, 46)}]";
            lines.Add(new(Cut(tag, Screen.Cols), Ink.Bright));
        }
        lines.Add(new(new string('-', Screen.Cols), Ink.Dim));
        foreach (var l in hit.Lines)
            lines.Add(new(Cut(l, Screen.Cols), l.Length == 0 ? Ink.Dim : Ink.Normal));
        return lines;
    }

    static IEnumerable<Line> ListEntries(OperatorAuth auth)
    {
        var outp = new List<Line>
        {
            new(new string('-', Screen.Cols), Ink.Dim),
            new(Cut($"NARKOS ARCHIVE  //  TIER {auth.Tier} ({(auth.Tier >= 2 ? "handshake_brother" : "Finch ROM")})", Screen.Cols), Ink.Bright),
            new(Cut($"Operator: {Cut(auth.OperatorName, 18)}  Tokens: {auth.Tokens.Count}  ('archive tokens')", Screen.Cols), Ink.Dim),
            new("  PUBLIC (World's End Machinist Corpus):", Ink.Bright),
        };
        foreach (var e in Entries)
        {
            if (e.MinTier > 1) continue;
            outp.Add(new($"  {e.Id,-10} {Cut(e.Title, 46)}", Ink.Normal));
        }
        outp.Add(new("  ROOT SECTORS (Second Empire / Redacted):", Ink.Bright));
        foreach (var e in Entries)
        {
            if (e.MinTier <= 1) continue;
            string badge = auth.Tier < e.MinTier
                ? "[LOCK]"
                : (e.PreferredToken is not null && auth.HasToken(e.PreferredToken) ? "[CPU!]" : "[OPEN]");
            Ink ink = auth.Tier < e.MinTier ? Ink.Dim : (badge == "[CPU!]" ? Ink.Bright : Ink.Normal);
            outp.Add(new($"  {e.Id,-10} {badge} {Cut(e.Title, 39)}", ink));
        }
        outp.Add(new("usage: archive <id>  |  archive tokens  |  whoami", Ink.Dim));
        return outp;
    }

    static IEnumerable<Line> ListTokens(OperatorAuth auth)
    {
        var outp = new List<Line>
        {
            new(new string('-', Screen.Cols), Ink.Dim),
            new("HARDWARE RELIC BAY (Terminal Storage or Wrist Inventory)", Ink.Bright),
        };
        foreach (var t in AllTokens)
        {
            bool mounted = auth.HasToken(t.Id);
            outp.Add(new($"  {(mounted ? "[MOUNTED]" : "[  ---  ]")} {Cut(t.Label, 46)}", mounted ? Ink.Bright : Ink.Dim));
        }
        outp.Add(new("Place any relic in the terminal's storage bay to unlock", Ink.Dim));
        outp.Add(new("Tier 2 (handshake_brother) even for organic operators.", Ink.Dim));
        return outp;
    }

    static string Cut(string s, int n) => s.Length <= n ? s : s[..n];
}
