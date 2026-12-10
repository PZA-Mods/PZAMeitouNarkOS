// PZA's NarkOS: Cat-Lon Is Coming ('ultima' / 'hecomes') — items, tag-set synergies, enemies, Act bosses & minibosses.
// Author: PZA. Licence: GPLv3 or later. Game-free: compiles cleanly in offline checks and fuzz harnesses.
namespace PZA.NarkOS.Core;

[Flags]
public enum ItemTag
{
    None         = 0,
    SecondEmpire = 1 << 0,
    Ninja        = 1 << 1,
    CrabRaider   = 1 << 2,
    HolyNation   = 1 << 3,
    Swamper      = 1 << 4,
    Cybernetic   = 1 << 5,
    MartialArts  = 1 << 6,
    Wasteland    = 1 << 7,
}

public enum ItemSlot { Weapon, Gear }

/// <summary>Passive or triggered combat effect on an item (He is Coming style auto-battler hooks).</summary>
public enum ItemEffect
{
    None,
    OnHitWound,        // Apply Wound (+Power) on hit
    OnHitAcid,         // Apply Acid (+Power) on hit (shreds ARM)
    OnHitStun,         // Every 3rd strike stuns foe (skip next turn)
    OnHitLifesteal,    // Heal Power HP on hit
    OnTurnRegen,       // Heal Power HP at start of each combat round
    BattleStartArm,    // Gain Power bonus ARM at battle start
    BattleStartAtk,    // Gain Power bonus ATK at battle start
    Thorns,            // Reflect Power damage when hit
    Dodge,             // +Power% chance to dodge incoming strike
    FirstStrike,       // Extra immediate strike at start of combat
    DoubleStrike,      // Strike twice every 2nd round
    LowHpFury,         // Below 50% HP: +Power ATK
    VsArmored,         // +Power bonus damage if foe has ARM > 0
    ReviveOnce,        // Survive lethal hit once per fight with Power HP
    OnKillHeal,        // Restore Power HP after winning a fight
}

public sealed record UltimaItemDef(
    string Id,
    string Name,
    ItemSlot Slot,
    int Col,
    int Row,
    int BaseTier,       // 1=Mk I, 2=Mk II, 3=Edge, 4=Meitou
    int Cost,
    int Hp,
    int Atk,
    int Arm,
    int Spd,
    ItemTag Tags,
    ItemEffect Effect,
    int EffectPower,
    string Desc);

public sealed class UltimaItemInst
{
    public UltimaItemDef Def { get; }
    public int Tier { get; set; } // 1..4 (fusing duplicates at campfire upgrades tier!)

    public UltimaItemInst(UltimaItemDef def, int tier = 0)
    {
        Def = def;
        Tier = Math.Clamp(tier > 0 ? tier : def.BaseTier, 1, 4);
    }

    public static string TierLabel(int t) => t switch
    {
        1 => "Mk I",
        2 => "Mk II",
        3 => "Edge",
        _ => "Meitou",
    };

    float Scale => 1f + (Tier - Def.BaseTier) * 0.45f;
    public int Hp => (int)MathF.Round(Def.Hp * Scale);
    public int Atk => (int)MathF.Round(Def.Atk * Scale);
    public int Arm => (int)MathF.Round(Def.Arm * Scale);
    public int Spd => Def.Spd + Math.Max(0, Tier - Def.BaseTier);
    public int EffectPower => Math.Max(Def.EffectPower, (int)MathF.Round(Def.EffectPower * Scale));
    public int ScrapValue => Math.Max(8, (Def.Cost * Tier) / 2);
    public string DisplayName => $"{Def.Name} [{TierLabel(Tier)}]";
}

public enum EnemyGimmick
{
    None,
    WoundClaws,     // Applies Wound on hit
    AcidSpit,       // Applies Acid on hit
    HeavyShell,     // Starts with high ARM + Thorns
    FastStriker,    // Strikes twice every 2nd round
    LifeDrain,      // Heals 30% of damage dealt
    StunSlam,       // Stuns hero every 3rd round
    CatLonFury,     // Act 5: gains +2 ATK every round ("I WAS NOT THE MONSTER!")
    MartialMaster,  // Act 5 Tinfist: high dodge + double strike
    CrimsonSwarm,   // Act 5 Hive King: applies Wound + Acid + Regen
}

public sealed record UltimaEnemyDef(
    string Id,
    string Name,
    int Act,           // 1..5 (0 = scaling miniboss)
    bool IsBoss,
    bool IsMiniboss,
    int ActorCol,
    int ActorRow,
    int BossCol,       // -1 = use Actor sprite scaled 2x
    int BossRow,
    int MaxHp,
    int Atk,
    int Arm,
    int Spd,
    int CatsReward,
    EnemyGimmick Gimmick,
    string Taunt);

public sealed record FusionRecipe(
    string IngredientA,
    string IngredientB,
    UltimaItemDef Result);

public sealed record SynergyBonus(
    ItemTag Tag,
    string Name,
    int Count,
    int Tier, // 0 = inactive, 1 = 2pc, 2 = 3pc+
    string Summary);

public static class UltimaData
{
    // ---- Weapons (items_16x16.png Row 0, cols 0..11) ----
    public static readonly UltimaItemDef[] Weapons =
    [
        new("pipe",      "Rusty Pipe",     ItemSlot.Weapon, 0, 0, 1, 12,  0,  3, 0, 0, ItemTag.Wasteland,                         ItemEffect.None,           0, "Scrap iron bludgeon"),
        new("katana",    "Katana",         ItemSlot.Weapon, 1, 0, 1, 24,  0,  5, 0, 2, ItemTag.Ninja,                             ItemEffect.OnHitWound,     2, "Hit: +2 WOUND"),
        new("nodachi",   "Nodachi",        ItemSlot.Weapon, 2, 0, 2, 38,  0,  8, 0, 1, ItemTag.Ninja | ItemTag.Wasteland,         ItemEffect.FirstStrike,    1, "First strike at battle start"),
        new("fallsun",   "Falling Sun",    ItemSlot.Weapon, 3, 0, 3, 55,  4, 11, 0,-1, ItemTag.SecondEmpire,                      ItemEffect.VsArmored,      5, "+5 dmg vs ARM"),
        new("palcross",  "Paladin Cross",  ItemSlot.Weapon, 4, 0, 2, 42,  2,  7, 2, 0, ItemTag.HolyNation,                        ItemEffect.VsArmored,      4, "+4 dmg vs ARM/Machines"),
        new("forsabre",  "Foreign Sabre",  ItemSlot.Weapon, 5, 0, 2, 34,  0,  6, 3, 1, ItemTag.Wasteland,                         ItemEffect.Dodge,         10, "+10% dodge"),
        new("dessabre",  "Desert Sabre",   ItemSlot.Weapon, 6, 0, 1, 28,  0,  6, 1, 1, ItemTag.Wasteland | ItemTag.Swamper,       ItemEffect.OnHitWound,     1, "Hit: +1 WOUND"),
        new("acidclev",  "Acid Cleaver",   ItemSlot.Weapon, 7, 0, 2, 36,  0,  7, 0, 0, ItemTag.Swamper,                           ItemEffect.OnHitAcid,      2, "Hit: +2 ACID (shreds ARM)"),
        new("ironfist",  "Iron Wraps",     ItemSlot.Weapon, 8, 0, 1, 26,  0,  4, 0, 3, ItemTag.MartialArts,                       ItemEffect.DoubleStrike,   1, "Double strike every 2nd turn"),
        new("plank",     "Heavy Plank",    ItemSlot.Weapon, 9, 0, 2, 40,  4, 10, 0,-2, ItemTag.Wasteland,                         ItemEffect.OnHitStun,      1, "Every 3rd hit STUNS"),
        new("meitou",    "Meitou Blade",   ItemSlot.Weapon,10, 0, 4, 90,  6, 14, 2, 3, ItemTag.SecondEmpire | ItemTag.Ninja,      ItemEffect.OnHitWound,     4, "Ancient masterwork: +4 WOUND"),
        new("polearm",   "Heavy Polearm",  ItemSlot.Weapon,11, 0, 1, 30,  2,  6, 1, 1, ItemTag.CrabRaider | ItemTag.Wasteland,    ItemEffect.VsArmored,      3, "+3 dmg vs ARM"),
    ];

    // ---- Gear: Armor, Limbs (Row 1, cols 0..15) & Relics (Row 2, cols 0..15) ----
    public static readonly UltimaItemDef[] Gear =
    [
        // Row 1: Armor & Cybernetic Limbs
        new("dustcoat",  "Dustcoat",       ItemSlot.Gear,  0, 1, 1, 24,  4, 0, 2, 1, ItemTag.Wasteland | ItemTag.MartialArts,   ItemEffect.Dodge,         10, "+10% dodge, acid resist"),
        new("samplate",  "Samurai Plate",  ItemSlot.Gear,  1, 1, 2, 40,  6, 0, 6,-1, ItemTag.SecondEmpire,                      ItemEffect.BattleStartArm, 4, "Start: +4 ARM"),
        new("assrags",   "Assassin Rags",  ItemSlot.Gear,  2, 1, 2, 34,  0, 3, 1, 3, ItemTag.Ninja | ItemTag.MartialArts,       ItemEffect.FirstStrike,    1, "First strike + SPD"),
        new("crabhelm",  "Crab Helmet",    ItemSlot.Gear,  3, 1, 2, 32,  5, 0, 4, 0, ItemTag.CrabRaider,                        ItemEffect.Thorns,         2, "Reflect 2 dmg when hit"),
        new("crabarm",   "Crab Armour",    ItemSlot.Gear,  4, 1, 2, 44,  8, 0, 7,-2, ItemTag.CrabRaider,                        ItemEffect.Thorns,         3, "Reflect 3 dmg when hit"),
        new("crabgaunt", "Crab Gauntlets", ItemSlot.Gear,  5, 1, 2, 30,  2, 2, 3, 0, ItemTag.CrabRaider | ItemTag.MartialArts,  ItemEffect.Thorns,         2, "Reflect 2 dmg + ATK"),
        new("fogmask",   "Fog Mask",       ItemSlot.Gear,  6, 1, 1, 22,  3, 0, 2, 1, ItemTag.Swamper | ItemTag.Ninja,           ItemEffect.Dodge,         12, "+12% dodge in fog/night"),
        new("ninjagi",   "Ninja Gi",       ItemSlot.Gear,  7, 1, 1, 26,  2, 2, 1, 2, ItemTag.Ninja,                             ItemEffect.OnHitWound,     1, "Hit: +1 WOUND"),
        new("holyplate", "Holy Plate",     ItemSlot.Gear,  8, 1, 2, 38,  8, 0, 5,-1, ItemTag.HolyNation,                        ItemEffect.OnTurnRegen,    2, "Turn: +2 HP regen"),
        new("scoutleg",  "Scout Leg",      ItemSlot.Gear,  9, 1, 2, 36,  0, 1, 1, 4, ItemTag.Cybernetic,                        ItemEffect.Dodge,         15, "+15% dodge + high SPD"),
        new("klrarm",    "KLR Arm",        ItemSlot.Gear, 10, 1, 2, 42,  6, 4, 2, 0, ItemTag.Cybernetic | ItemTag.SecondEmpire, ItemEffect.BattleStartAtk, 2, "Start: +2 ATK"),
        new("indlifter", "Ind. Lifter",    ItemSlot.Gear, 11, 1, 2, 38,  4, 5, 1,-1, ItemTag.Cybernetic | ItemTag.MartialArts,  ItemEffect.OnHitStun,      1, "Heavy cyber arm: STUN"),
        new("skelmusc",  "Skel. Muscle",   ItemSlot.Gear, 12, 1, 2, 36,  2, 3, 1, 2, ItemTag.Cybernetic | ItemTag.SecondEmpire, ItemEffect.DoubleStrike,   1, "Double strike every 2nd turn"),
        new("swampmask", "Swamp Mask",     ItemSlot.Gear, 13, 1, 1, 24,  2, 1, 2, 1, ItemTag.Swamper | ItemTag.Ninja,           ItemEffect.OnHitAcid,      1, "Hit: +1 ACID"),
        new("spikepaul", "Spike Pauldron", ItemSlot.Gear, 14, 1, 1, 26,  3, 2, 2, 0, ItemTag.Wasteland | ItemTag.CrabRaider,    ItemEffect.Thorns,         2, "Reflect 2 dmg"),
        new("strawhat",  "Straw Hat",      ItemSlot.Gear, 15, 1, 1, 18,  2, 1, 1, 2, ItemTag.Wasteland | ItemTag.Swamper,       ItemEffect.OnKillHeal,     4, "Victory: +4 HP"),

        // Row 2: Relics & Tech
        new("aicore",    "AI Core",        ItemSlot.Gear,  0, 2, 3, 60,  6, 4, 3, 2, ItemTag.SecondEmpire | ItemTag.Cybernetic, ItemEffect.BattleStartAtk, 3, "Ancient CPU: +3 ATK start"),
        new("powercore", "Power Core",     ItemSlot.Gear,  1, 2, 2, 40,  4, 2, 3, 1, ItemTag.SecondEmpire | ItemTag.Cybernetic, ItemEffect.BattleStartArm, 5, "Start: +5 ARM shield"),
        new("skelkit",   "Repair Kit",     ItemSlot.Gear,  2, 2, 2, 34,  4, 0, 2, 0, ItemTag.Cybernetic | ItemTag.SecondEmpire, ItemEffect.OnTurnRegen,    3, "Turn: +3 HP repair"),
        new("medkit",    "First Aid Kit",  ItemSlot.Gear,  3, 2, 1, 22,  5, 0, 0, 0, ItemTag.Wasteland | ItemTag.HolyNation,    ItemEffect.OnKillHeal,     8, "Victory: +8 HP"),
        new("gohan",     "Bowl of Gohan",  ItemSlot.Gear,  4, 2, 1, 18,  8, 0, 0, 1, ItemTag.Wasteland,                         ItemEffect.OnTurnRegen,    1, "Turn: +1 HP"),
        new("dustwich",  "Dustwich",       ItemSlot.Gear,  5, 2, 1, 16,  6, 1, 0, 0, ItemTag.Wasteland,                         ItemEffect.OnKillHeal,     5, "Victory: +5 HP"),
        new("bloodrum",  "Bloodrum",       ItemSlot.Gear,  6, 2, 1, 24,  0, 3, 0, 1, ItemTag.Swamper,                           ItemEffect.LowHpFury,      5, "<50% HP: +5 ATK"),
        new("hashish",   "Swamp Hashish",  ItemSlot.Gear,  7, 2, 1, 26,  0, 2, 0, 2, ItemTag.Swamper | ItemTag.Ninja,           ItemEffect.Dodge,         14, "+14% dodge"),
        new("acidvial",  "Acid Vial",      ItemSlot.Gear,  8, 2, 1, 24,  0, 1, 0, 1, ItemTag.Swamper,                           ItemEffect.OnHitAcid,      2, "Hit: +2 ACID"),
        new("spiderfng", "Spider Fang",    ItemSlot.Gear,  9, 2, 1, 24,  0, 2, 0, 1, ItemTag.Swamper | ItemTag.Wasteland,       ItemEffect.OnHitLifesteal, 2, "Hit: drain 2 HP"),
        new("beakegg",   "Beak Thing Egg", ItemSlot.Gear, 10, 2, 2, 36,  8, 2, 1, 1, ItemTag.Wasteland,                         ItemEffect.LowHpFury,      6, "<50% HP: +6 ATK"),
        new("levpearl",  "Leviathan Pearl",ItemSlot.Gear, 11, 2, 3, 58, 12, 2, 4, 0, ItemTag.Wasteland | ItemTag.CrabRaider,    ItemEffect.ReviveOnce,    18, "Survive lethal hit once (18 HP)"),
        new("okranflm",  "Okran's Flame",  ItemSlot.Gear, 12, 2, 2, 32,  4, 2, 2, 0, ItemTag.HolyNation,                        ItemEffect.ReviveOnce,    12, "Faith: survive lethal hit (12 HP)"),
        new("gorpelt",   "Gorillo Pelt",   ItemSlot.Gear, 13, 2, 2, 34,  8, 3, 2, 0, ItemTag.MartialArts | ItemTag.Wasteland,   ItemEffect.LowHpFury,      5, "<50% HP: +5 ATK"),
        new("elderhide", "Elder Hide",     ItemSlot.Gear, 14, 2, 2, 38,  8, 0, 5, 0, ItemTag.Wasteland,                         ItemEffect.Thorns,         3, "Thick hide: Reflect 3 dmg"),
        new("catspouch", "Cats Pouch",     ItemSlot.Gear, 15, 2, 1, 20,  2, 1, 1, 1, ItemTag.Wasteland,                         ItemEffect.BattleStartAtk, 2, "Lucky charm: +2 ATK start"),
    ];

    public static UltimaItemDef StarterWeapon => Weapons[0]; // Rusty Pipe
    public static UltimaItemDef StarterGear => Gear[15];     // Straw Hat

    // ---- 8 Named Kenshi Recipe Fusions (He is Coming cauldron/anvil style unique relics) ----
    public static readonly FusionRecipe[] Recipes =
    [
        new("katana",    "spiderfng", new("crimfang",  "Crimson Fang",    ItemSlot.Weapon, 10, 0, 3, 75,  4, 11, 1, 3, ItemTag.Ninja | ItemTag.Swamper,           ItemEffect.OnHitWound,     4, "Forged blade: +4 WOUND")),
        new("pipe",      "acidvial",  new("corrmace",  "Corrosive Mace",  ItemSlot.Weapon,  7, 0, 3, 60,  2,  9, 1, 0, ItemTag.Swamper | ItemTag.Wasteland,       ItemEffect.OnHitAcid,      4, "Melts armor: +4 ACID")),
        new("dustcoat",  "fogmask",   new("ashcoat",   "Ashland Coat",    ItemSlot.Gear,    0, 1, 3, 68,  8,  1, 5, 3, ItemTag.Wasteland | ItemTag.Ninja,         ItemEffect.Dodge,         22, "Acid-proof: +22% dodge")),
        new("crabarm",   "spikepaul", new("jugshell",  "Juggernaut Shell",ItemSlot.Gear,    4, 1, 3, 78, 14,  1,11,-1, ItemTag.CrabRaider,                        ItemEffect.Thorns,         6, "Reflects 6 dmg when hit")),
        new("aicore",    "powercore", new("empcore",   "2nd Empire Core", ItemSlot.Gear,    0, 2, 4, 98, 10,  7, 6, 3, ItemTag.SecondEmpire | ItemTag.Cybernetic, ItemEffect.BattleStartAtk, 5, "Ancient CPU: +5 ATK start")),
        new("klrarm",    "indlifter", new("cyberrig",  "Master Cyber-Rig",ItemSlot.Gear,   10, 1, 4, 92, 10, 10, 4, 1, ItemTag.Cybernetic | ItemTag.MartialArts,  ItemEffect.OnHitStun,      1, "Every 3rd hit STUNS")),
        new("holyplate", "okranflm",  new("phxaegis",  "Phoenix Aegis",   ItemSlot.Gear,    8, 1, 4, 88, 14,  2, 9, 0, ItemTag.HolyNation,                        ItemEffect.ReviveOnce,    25, "Survive lethal hit (25 HP)")),
        new("ironfist",  "gorpelt",   new("tinknuck",  "Tinfist Knuckles",ItemSlot.Weapon,  8, 0, 4, 95,  6, 13, 2, 5, ItemTag.MartialArts | ItemTag.Cybernetic,  ItemEffect.DoubleStrike,   1, "Double strike every 2nd turn")),
    ];

    public static string GimmickSummary(EnemyGimmick g) => g switch
    {
        EnemyGimmick.WoundClaws    => "WOUND CLAWS: Applies +2 WOUND on hit",
        EnemyGimmick.AcidSpit      => "ACID SPIT: Shreds your ARM with ACID",
        EnemyGimmick.HeavyShell    => "HEAVY SHELL: +5 ARM & reflects 2 dmg",
        EnemyGimmick.FastStriker   => "FAST STRIKER: Strikes 2x every 2nd turn",
        EnemyGimmick.LifeDrain     => "LIFE DRAIN: Heals 33% of damage dealt",
        EnemyGimmick.StunSlam      => "STUN SLAM: Stuns you every 3rd turn",
        EnemyGimmick.CatLonFury    => "CAT-LON FURY: Gains +2 ATK every round!",
        EnemyGimmick.MartialMaster => "MARTIAL MASTER: 22% Dodge + 2x Strike",
        EnemyGimmick.CrimsonSwarm  => "CRIMSON SWARM: Wound + Acid + 4 Regen",
        _                          => "STANDARD: Straightforward brawler",
    };

    public static string CounterTip(EnemyGimmick g) => g switch
    {
        EnemyGimmick.HeavyShell    => "Counter: ACID / Falling Sun / Swamper",
        EnemyGimmick.StunSlam      => "Counter: BRACE [D] on Turn 3,6,9!",
        EnemyGimmick.FastStriker   => "Counter: High ARM + Crab Thorns",
        EnemyGimmick.WoundClaws    => "Counter: Dodge / Regen / Kill fast",
        EnemyGimmick.AcidSpit      => "Counter: High HP / Dodge (ARM melts)",
        EnemyGimmick.LifeDrain     => "Counter: High ARM / Brace / Burst ATK",
        EnemyGimmick.CatLonFury    => "Counter: Burst + Stun + Revive relic!",
        EnemyGimmick.MartialMaster => "Counter: Thorns + Acid + Wound DoT",
        EnemyGimmick.CrimsonSwarm  => "Counter: Max Burst + Dodge + Revive",
        _                          => "Counter: Stack 3pc Tag Synergies!",
    };

    public static UltimaItemDef RollLoot(Random rng, int act, bool preferWeapon = false)
    {
        bool weapon = preferWeapon || rng.NextDouble() < 0.28;
        var pool = (weapon ? Weapons : Gear).Where(i => i.BaseTier <= Math.Min(4, act + 1)).ToArray();
        if (pool.Length == 0) pool = weapon ? Weapons : Gear;
        return pool[rng.Next(pool.Length)];
    }

    // ---- 16 Regular Overworld Enemies (actors_16x16.png Row 1, cols 0..15) ----
    public static readonly UltimaEnemyDef[] Enemies =
    [
        // Act 1 (Border Zone / Hub)
        new("hungry",   "Hungry Bandit",    1, false, false,  0, 1, -1, 0,  26,  6,  0,  4, 10, EnemyGimmick.None,        "Give us your food!"),
        new("dustband", "Dust Bandit",      1, false, false,  1, 1, -1, 0,  34,  8,  3,  5, 14, EnemyGimmick.None,        "Empty your pockets!"),
        new("bonedog",  "Bonedog",          1, false, false,  8, 1, -1, 0,  28,  9,  0,  7, 13, EnemyGimmick.WoundClaws,  "*Snarls hungrily*"),
        new("raptor",   "Swamp Raptor",     1, false, false,  5, 1, -1, 0,  36,  8,  2,  5, 15, EnemyGimmick.AcidSpit,    "*Hisses at crops*"),

        // Act 2 (Swamp / Fog Islands)
        new("bloodsp",  "Blood Spider",     2, false, false,  2, 1, -1, 0,  46, 12,  2,  7, 20, EnemyGimmick.WoundClaws,  "*Skittering fangs*"),
        new("fogman",   "Fogman",           2, false, false,  3, 1, -1, 0,  48, 11,  2,  8, 19, EnemyGimmick.FastStriker, "Wreeee!"),
        new("cannibal", "Cannibal",         2, false, false, 11, 1, -1, 0,  56, 12,  2,  6, 21, EnemyGimmick.LifeDrain,   "Meat for the pot!"),
        new("bdgenin",  "Black Dragon",     2, false, false, 12, 1, -1, 0,  52, 13,  3,  9, 24, EnemyGimmick.FastStriker, "Your bread is ours!"),

        // Act 3 (Great Desert / Deadlands / Crab Coast)
        new("beakth",   "Beak Thing",       3, false, false,  4, 1, -1, 0,  82, 18,  3, 10, 32, EnemyGimmick.WoundClaws,  "Relax. Enjoy death."),
        new("gurgler",  "Gurgler",          3, false, false, 13, 1, -1, 0,  78, 16,  5,  7, 28, EnemyGimmick.AcidSpit,    "Grrgl-blub!"),
        new("crabra",   "Crab Raider",      3, false, false, 14, 1, -1, 0,  92, 16, 11,  5, 34, EnemyGimmick.HeavyShell,  "For the Crabs!"),
        new("ucsam",    "UC Samurai",       3, false, false, 10, 1, -1, 0,  88, 19,  9,  7, 36, EnemyGimmick.None,        "Pay your taxes, drifter."),

        // Act 4 & 5 (Sonorous Dark / Ashlands)
        new("skinb",    "Skin Bandit",      4, false, false,  6, 1, -1, 0, 122, 24,  8,  8, 46, EnemyGimmick.LifeDrain,   "Fellow human! Nice skin!"),
        new("secspid",  "Security Spider",  4, false, false,  7, 1, -1, 0, 132, 26, 12,  7, 48, EnemyGimmick.StunSlam,    "INTRUDER DETECTED."),
        new("thrall",   "Headless Thrall",  5, false, false,  9, 1, -1, 0, 162, 30, 11,  9, 55, EnemyGimmick.FastStriker, "*Silent servo whine*"),
        new("kral",     "Kral's Chosen",    5, false, false, 15, 1, -1, 0, 178, 33, 10,  8, 60, EnemyGimmick.StunSlam,    "Die with honour!"),
    ];

    // ---- 15 Act Bosses (3 per Act, actors Row 2 cols 0..14, bosses_32x32 Rows 0..1) ----
    public static readonly UltimaEnemyDef[] ActBosses =
    [
        // Act 1
        new("dustking", "Dust King",         1, true, false,  0, 2,  1, 0,  82, 12,  5,  6, 45, EnemyGimmick.HeavyShell,    "You dare trespass in my tower?"),
        new("dimak",    "Dimak & Buzan",     1, true, false,  1, 2,  2, 0,  76, 13,  3,  9, 45, EnemyGimmick.FastStriker,   "Black Dragon style!"),
        new("redsabre", "Red Sabre Boss",    1, true, false,  2, 2,  3, 0,  86, 13,  4,  7, 45, EnemyGimmick.WoundClaws,    "Swamp blood runs red!"),
        // Act 2
        new("tora",     "Tora the Fearless", 2, true, false,  3, 2,  4, 0, 136, 18,  6,  8, 65, EnemyGimmick.StunSlam,      "Show me your blade, flatskin!"),
        new("meatlord", "The Meat Lord",     2, true, false,  4, 2,  5, 0, 148, 17,  5,  7, 65, EnemyGimmick.LifeDrain,     "FRESH MEAT FOR THE FEAST!"),
        new("gurgking", "King Gurgler",      2, true, false,  5, 2,  6, 0, 142, 19,  8,  6, 65, EnemyGimmick.AcidSpit,      "GRRGL-KING RISES!"),
        // Act 3
        new("savant",   "Savant",            3, true, false,  6, 2,  7, 0, 215, 25,  9,  9, 85, EnemyGimmick.LifeDrain,     "Such lovely skin you wear..."),
        new("seta",     "High Inq. Seta",    3, true, false,  7, 2, -1, 0, 230, 27, 13,  7, 85, EnemyGimmick.HeavyShell,    "Okran's light purges you!"),
        new("crabq",    "Crab Queen",        3, true, false,  8, 2,  1, 1, 240, 24, 16,  6, 85, EnemyGimmick.HeavyShell,    "Witness the glory of crabs!"),
        // Act 4
        new("bugmast",  "Bugmaster",         4, true, false,  9, 2,  2, 1, 315, 34,  9, 12,110, EnemyGimmick.WoundClaws,    "*Commands a tide of spiders*"),
        new("eyegore",  "General Eyegore",   4, true, false, 10, 2,  3, 1, 340, 36, 15, 10,110, EnemyGimmick.StunSlam,      "I WILL CRUSH YOUR BONES!"),
        new("phoenix",  "Lord Phoenix",      4, true, false, 11, 2,  4, 1, 330, 33, 17,  9,110, EnemyGimmick.HeavyShell,    "Burn in Okran's holy fire!"),
        // Act 5 (Final Bosses)
        new("catlon",   "Mad Cat-Lon",       5, true, false, 12, 2,  5, 1, 460, 42, 18, 11,200, EnemyGimmick.CatLonFury,    "I WAS NOT THE MONSTER!"),
        new("tinfist",  "Tinfist",           5, true, false, 13, 2,  6, 1, 430, 45, 12, 14,200, EnemyGimmick.MartialMaster, "DOWN WITH ALL SLAVERS!"),
        new("hiveking", "Southern Hive King",5, true, false, 14, 2,  7, 1, 500, 41, 16, 10,200, EnemyGimmick.CrimsonSwarm,  "*CRIMSON CHITIN ROAR*"),
    ];

    // ---- 7 Optional Map Minibosses (actors Row 3 cols 0..6, bosses_32x32 Row 2 cols 0..6) ----
    public static readonly UltimaEnemyDef[] Minibosses =
    [
        new("elderbeak", "Elder Beak Thing",  0, false, true, 0, 3, 0, 2,  95, 16,  5, 10, 55, EnemyGimmick.WoundClaws,  "Relax. Enjoy death."),
        new("leviathan", "Leviathan",         0, false, true, 1, 3, 1, 2, 155, 18, 14,  3, 75, EnemyGimmick.HeavyShell,  "*Earth-shaking bellow*"),
        new("cleanser",  "Cleanser Unit",     0, false, true, 2, 3, 2, 2, 135, 19, 12,  5, 70, EnemyGimmick.AcidSpit,    "PURGING ORGANIC MATTER."),
        new("gorillo",   "Great White Gorillo",0,false, true, 3, 3, 3, 2, 125, 21,  7,  9, 65, EnemyGimmick.StunSlam,    "*THUNDEROUS CHEST BEAT*"),
        new("screamer",  "Screamer the False",0, false, true, 4, 3, 4, 2, 118, 19,  9,  9, 65, EnemyGimmick.FastStriker, "Bow to the true empire!"),
        new("praet",     "Hive Praetorian",   0, false, true, 5, 3, 5, 2, 138, 22, 10,  8, 70, EnemyGimmick.WoundClaws,  "For the Queen!"),
        new("cyberbeep", "Cyber-Beep",        0, false, true, 6, 3, 6, 2, 115, 23,  8, 13, 80, EnemyGimmick.MartialMaster,"BEEP IS THE STRONGEST!"),
    ];

    public static UltimaItemDef? FindItem(string id) =>
        Weapons.FirstOrDefault(i => i.Id == id)
        ?? Gear.FirstOrDefault(i => i.Id == id)
        ?? Recipes.Select(r => r.Result).FirstOrDefault(i => i.Id == id);

    public static UltimaEnemyDef? FindEnemy(string id) =>
        Enemies.FirstOrDefault(e => e.Id == id) ?? ActBosses.FirstOrDefault(b => b.Id == id) ?? Minibosses.FirstOrDefault(m => m.Id == id);

    public static UltimaEnemyDef RollEnemy(Random rng, int act)
    {
        var pool = Enemies.Where(e => e.Act == act || (act > 1 && e.Act == act - 1)).ToArray();
        if (pool.Length == 0) pool = Enemies;
        return pool[rng.Next(pool.Length)];
    }

    public static UltimaEnemyDef RollActBoss(Random rng, int act)
    {
        var pool = ActBosses.Where(b => b.Act == act).ToArray();
        return pool[rng.Next(pool.Length)];
    }

    /// <summary>Evaluate all active Kenshi Tag-Set synergies across equipped Weapon + Gear.</summary>
    public static List<SynergyBonus> EvaluateSynergies(UltimaItemInst? weapon, IReadOnlyList<UltimaItemInst> gear)
    {
        var counts = new Dictionary<ItemTag, int>();
        void Count(ItemTag tags)
        {
            foreach (ItemTag t in Enum.GetValues<ItemTag>())
            {
                if (t == ItemTag.None) continue;
                if ((tags & t) != 0) counts[t] = counts.GetValueOrDefault(t) + 1;
            }
        }
        if (weapon is not null) Count(weapon.Def.Tags);
        foreach (var g in gear) Count(g.Def.Tags);

        var list = new List<SynergyBonus>();
        foreach (var (tag, cnt) in counts.OrderByDescending(k => k.Value))
        {
            if (cnt < 2) continue;
            int tier = cnt >= 3 ? 2 : 1;
            (string name, string s1, string s2) = tag switch
            {
                ItemTag.SecondEmpire => ("2ND EMPIRE", "+3 ARM, +2 ATK", "+6 ARM, +5 ATK"),
                ItemTag.Ninja        => ("SHINOBI",    "+15% Dodge",     "+25% Dodge, +2 Wound"),
                ItemTag.CrabRaider   => ("CRAB CULT",  "+4 ARM, +2 Thrn","+8 ARM, +5 Thorns"),
                ItemTag.HolyNation   => ("OKRANITE",   "+3 Regen/turn",  "+5 Regen, +4 ARM"),
                ItemTag.Swamper      => ("SWAMPER",    "+2 Acid on hit", "+4 Acid, +2 Drain"),
                ItemTag.Cybernetic   => ("CYBERNETIC", "+3 SPD, +2 ATK", "+5 SPD, +5 ATK, +2 Reg"),
                ItemTag.MartialArts  => ("MARTIAL",    "+3 ATK, +10% Dg","+6 ATK, Double Strike"),
                ItemTag.Wasteland    => ("DRIFTER",    "+8 Max HP",      "+16 HP, +6 Heal/Kill"),
                _                    => ("SET", "", ""),
            };
            list.Add(new SynergyBonus(tag, name, cnt, tier, tier == 2 ? s2 : s1));
        }
        return list;
    }
}
