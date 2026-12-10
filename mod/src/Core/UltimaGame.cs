// PZA's NarkOS: CAT-LON IS COMING ('ultima' / 'hecomes') — Kenshi-Ultima x He is Coming roguelite.
// Author: PZA. Licence: GPLv3 or later. Game-free: compiles cleanly in offline checks and fuzz harnesses.
// Renders natively at 320x230 true-color RGBA8 via PostTexture (Meitou 0.27.1+) with 160x115 FrameBuffer fallback (0.26.2).
namespace PZA.NarkOS.Core;

public sealed class UltimaMeta
{
    public const int Format = 1;
    public int RunsPlayed { get; set; }
    public int RunsWon { get; set; }
    public int BestAct { get; set; }
    public int BestScore { get; set; }
    public uint BossesMask { get; set; } // bits 0..14 = Act bosses, 15..21 = Minibosses

    public byte[] SaveBytes()
    {
        using var ms = new MemoryStream(32);
        using var w = new BinaryWriter(ms);
        w.Write(Format);
        w.Write(RunsPlayed);
        w.Write(RunsWon);
        w.Write(BestAct);
        w.Write(BestScore);
        w.Write(BossesMask);
        return ms.ToArray();
    }

    public bool LoadBytes(byte[]? data)
    {
        if (data is null || data.Length < 24) return false;
        try
        {
            using var ms = new MemoryStream(data);
            using var r = new BinaryReader(ms);
            if (r.ReadInt32() != Format) return false;
            RunsPlayed = Math.Max(0, r.ReadInt32());
            RunsWon = Math.Max(0, r.ReadInt32());
            BestAct = Math.Clamp(r.ReadInt32(), 0, 5);
            BestScore = Math.Max(0, r.ReadInt32());
            BossesMask = r.ReadUInt32();
            return true;
        }
        catch (Exception e) when (e is IOException or EndOfStreamException) { return false; }
    }
}

public sealed class UltimaGame : IRealtimeSession
{
    public const int MapW = 48, MapH = 48;
    const int ViewCols = 14, ViewRows = 13; // 224 x 208 map viewport
    const int DayTurns = 18, NightTurns = 12, DaysPerAct = 4;
    const int TurnsPerDay = DayTurns + NightTurns;
    const int TurnsPerAct = TurnsPerDay * DaysPerAct;
    const int RunSaveFormat = 1;

    enum Mode { Title, Explore, Battle, Loot, Camp, Merchant, Forge, Inventory, BossScout, Altar, Victory, Defeat }

    enum PoiKind : byte { None, Campfire, Chest, ChestOpen, Lab, Merchant, Forge, Shrine, BossSigil, CampSpent, Watchtower, CursedAltar }

    sealed class MapEnemy
    {
        public int X, Y;
        public UltimaEnemyDef Def;
        public bool Alive = true;
        public MapEnemy(int x, int y, UltimaEnemyDef def) { X = x; Y = y; Def = def; }
    }

    sealed class CombatState
    {
        public UltimaEnemyDef Foe = null!;
        public MapEnemy? MapRef;
        public bool IsActBoss;
        public int HeroHp, HeroMaxHp, HeroArm, HeroAtk, HeroSpd;
        public int FoeHp, FoeMaxHp, FoeArm, FoeAtk, FoeSpd;
        public int HeroWound, HeroAcid, FoeWound, FoeAcid;
        public bool HeroStun, FoeStun, ReviveUsed;
        public int Round;
        public double StepTimer;
        public double HeroFlash, FoeFlash;
        public bool AutoBattle;
        public bool Resolved;
        public bool HeroWon;
        public readonly List<string> Log = [];
    }

    readonly FrameBuffer _fb = new();
    readonly RgbaBuffer? _rgba = RgbaBuffer.Enabled ? new(320, 230) : null;
    readonly UltimaAtlas _atlas;
    readonly UltimaMeta _meta;
    readonly Action<byte[]>? _saveMeta;
    readonly Action<byte[]>? _saveRun;
    byte[]? _savedRun;
    readonly Random _rng;

    readonly byte[,] _tiles = new byte[MapW, MapH];       // tiles_16x16 Row 0 col index
    readonly bool[,] _solid = new bool[MapW, MapH];
    readonly PoiKind[,] _poi = new PoiKind[MapW, MapH];
    readonly byte[,] _fog = new byte[MapW, MapH];         // 0=unseen, 1=explored, 2=visible
    readonly List<MapEnemy> _enemies = [];

    Mode _mode = Mode.Title;
    int _heroClass; // 0=Drifter, 1=Skeleton, 2=Shek, 3=Hive Prince
    int _px, _py;
    int _act = 1;
    int _actTurn; // 0 .. TurnsPerAct-1
    int _totalTurns;
    int _score;
    int _cats;
    int _hp, _maxHp, _baseAtk, _baseArm, _baseSpd;
    int _gearSlots = 4;

    UltimaItemInst _weapon = new(UltimaData.StarterWeapon);
    readonly List<UltimaItemInst> _gear = [];
    UltimaEnemyDef _actBoss = null!;
    CombatState? _combat;
    UltimaItemInst? _pendingLoot;
    readonly List<UltimaItemInst> _lootDraft = [];
    readonly List<UltimaItemInst> _shopStock = [];

    string _log1 = "Choose origin [1-4] or click to begin.";
    string _log2 = "WASD/Click move  I inventory  Z zoom  Q save&quit";
    int _inspectSlot = -1; // -1 none, 0 weapon, 1..N gear[slot-1]
    double _animTime;
    bool _largeScreen = true;
    bool _done;

    public UltimaGame(UltimaAtlas? atlas = null, UltimaMeta? meta = null, Action<byte[]>? saveMeta = null, int? seed = null, byte[]? savedRun = null, Action<byte[]>? saveRun = null)
    {
        _atlas = atlas ?? new UltimaAtlas(null, null, null, null);
        _meta = meta ?? new UltimaMeta();
        _saveMeta = saveMeta;
        _saveRun = saveRun;
        _savedRun = savedRun is { Length: > 16 } ? savedRun : null;
        _rng = seed.HasValue ? new Random(seed.Value) : new Random();
        _actBoss = UltimaData.RollActBoss(_rng, 1);
        Render();
    }

    public bool HasSavedRun => _savedRun is { Length: > 16 };

    // ---- Public read-only accessors for offline checks ----
    public int Act => _act;
    public int TurnInAct => _actTurn;
    public bool IsNight => (_actTurn % TurnsPerDay) >= DayTurns;
    public int PlayerX => _px;
    public int PlayerY => _py;
    public int HeroHp => _hp;
    public int HeroMaxHp => ComputeHeroStats().MaxHp;
    public int Cats => _cats;
    public bool InBattle => _mode == Mode.Battle;
    public bool AutoBattleOn => _combat?.AutoBattle ?? false;
    public bool IsTitle => _mode == Mode.Title;
    public string ModeName => _mode.ToString();

    public string Prompt => "ironmarch> ";
    public bool Done => _done;
    public bool LargeScreen => _largeScreen;
    public FrameBuffer? Frame => _rgba is null ? _fb : null;
    public RgbaBuffer? RgbaFrame => _rgba;
    public string HudLine => _mode switch
    {
        Mode.Title    => HasSavedRun ? "[C] CONTINUE  [1-4] NEW RUN  [Z] ZOOM  [Q] QUIT" : "[1-4] ORIGIN  [SPACE] START  [Z] ZOOM CRT  [Q] QUIT",
        Mode.Battle   => _combat is { Resolved: true }
                            ? "[SPACE/E] CONTINUE"
                            : _combat is { AutoBattle: true }
                                ? "[A] AUTO: ON (PAUSE)  [SPACE] STEP  [Z] ZOOM  [Q] QUIT"
                                : "[E/SPC] STRIKE  [D] BRACE  [A] AUTO: OFF  [R] FLEE",
        Mode.Loot     => _lootDraft.Count > 0 ? "[1-3/CLICK] PICK 1 OF 3  [0] SCRAP ALL" : "[E] EQUIP/FUSE  [1-8/CLICK] SWAP  [0] SCRAP",
        Mode.Camp     => "[E] REST (+35% HP, 1-USE)  [F] FUSE RECIPE/DUP  [WASD] LEAVE",
        Mode.Merchant => "[1-3/CLICK] BUY ITEM  [0/E] LEAVE SHOP",
        Mode.Forge    => "[1-8/CLICK] UPGRADE  [F] FUSE RECIPE  [0/E] LEAVE",
        Mode.Inventory => "[1-9/CLICK] INSPECT  [X] SCRAP GEAR  [I/E] CLOSE",
        Mode.BossScout => "[B/E/CLICK] CLOSE BOSS SCOUT",
        Mode.Altar    => "[E/CLICK] OFFER 35% HP FOR EDGE/MEITOU  [0] LEAVE",
        Mode.Victory or Mode.Defeat => "[R] NEW RUN  [Q] QUIT",
        _             => $"ACT {_act} D{(_actTurn / TurnsPerDay) + 1}/{DaysPerAct} {(IsNight ? "NIGHT" : "DAY")} | WASD/CLK  I INV  B BOSS  Q SAVE",
    };

    public IEnumerable<Line> Start() => [];
    public IEnumerable<Line> Input(string line) => [];
    public void Close()
    {
        SaveMeta();
        if (_mode is Mode.Explore or Mode.Camp or Mode.Merchant or Mode.Forge or Mode.Loot or Mode.Battle or Mode.Inventory or Mode.BossScout or Mode.Altar)
            SaveRun();
        _done = true;
    }

    void SaveMeta()
    {
        try { _saveMeta?.Invoke(_meta.SaveBytes()); }
        catch (Exception e) when (e is not OutOfMemoryException) { }
    }

    void ClearRunSave()
    {
        _savedRun = null;
        try { _saveRun?.Invoke([]); }
        catch (Exception e) when (e is not OutOfMemoryException) { }
    }

    void SaveRun()
    {
        try
        {
            var bytes = SaveRunBytes();
            _savedRun = bytes;
            _saveRun?.Invoke(bytes);
        }
        catch (Exception e) when (e is not OutOfMemoryException) { }
    }

    public byte[] SaveRunBytes()
    {
        using var ms = new MemoryStream(8192);
        using var w = new BinaryWriter(ms);
        w.Write(RunSaveFormat);
        w.Write(_heroClass);
        w.Write(_act);
        w.Write(_actTurn);
        w.Write(_totalTurns);
        w.Write(_score);
        w.Write(_cats);
        w.Write(_hp);
        w.Write(_maxHp);
        w.Write(_baseAtk);
        w.Write(_baseArm);
        w.Write(_baseSpd);
        w.Write(_gearSlots);
        w.Write(_px);
        w.Write(_py);
        w.Write(_actBoss.Id);
        w.Write(_weapon.Def.Id);
        w.Write(_weapon.Tier);
        w.Write(_gear.Count);
        foreach (var g in _gear) { w.Write(g.Def.Id); w.Write(g.Tier); }
        for (int y = 0; y < MapH; y++)
            for (int x = 0; x < MapW; x++)
            {
                w.Write(_tiles[x, y]);
                w.Write(_solid[x, y]);
                w.Write((byte)_poi[x, y]);
                w.Write(_fog[x, y]);
            }
        w.Write(_enemies.Count);
        foreach (var e in _enemies)
        {
            w.Write(e.X);
            w.Write(e.Y);
            w.Write(e.Def.Id);
            w.Write(e.Alive);
        }
        return ms.ToArray();
    }

    public bool LoadRunBytes(byte[]? data)
    {
        if (data is null || data.Length < 64) return false;
        try
        {
            using var ms = new MemoryStream(data);
            using var r = new BinaryReader(ms);
            if (r.ReadInt32() != RunSaveFormat) return false;
            int heroClass = Math.Clamp(r.ReadInt32(), 0, 3);
            int act = Math.Clamp(r.ReadInt32(), 1, 5);
            int actTurn = Math.Clamp(r.ReadInt32(), 0, TurnsPerAct - 1);
            int totalTurns = Math.Max(0, r.ReadInt32());
            int score = Math.Max(0, r.ReadInt32());
            int cats = Math.Max(0, r.ReadInt32());
            int hp = Math.Max(1, r.ReadInt32());
            int maxHp = Math.Max(10, r.ReadInt32());
            int baseAtk = Math.Max(1, r.ReadInt32());
            int baseArm = Math.Max(0, r.ReadInt32());
            int baseSpd = Math.Max(1, r.ReadInt32());
            int gearSlots = Math.Clamp(r.ReadInt32(), 4, 10);
            int px = Math.Clamp(r.ReadInt32(), 1, MapW - 2);
            int py = Math.Clamp(r.ReadInt32(), 1, MapH - 2);
            var boss = UltimaData.FindEnemy(r.ReadString()) ?? UltimaData.RollActBoss(_rng, act);
            var wDef = UltimaData.FindItem(r.ReadString()) ?? UltimaData.StarterWeapon;
            int wTier = Math.Clamp(r.ReadInt32(), 1, 4);
            int gCount = Math.Clamp(r.ReadInt32(), 0, 12);
            var gear = new List<UltimaItemInst>(gCount);
            for (int i = 0; i < gCount; i++)
            {
                var gDef = UltimaData.FindItem(r.ReadString());
                int gTier = Math.Clamp(r.ReadInt32(), 1, 4);
                if (gDef is not null) gear.Add(new UltimaItemInst(gDef, gTier));
            }
            var tiles = new byte[MapW, MapH];
            var solid = new bool[MapW, MapH];
            var poi = new PoiKind[MapW, MapH];
            var fog = new byte[MapW, MapH];
            for (int y = 0; y < MapH; y++)
                for (int x = 0; x < MapW; x++)
                {
                    tiles[x, y] = r.ReadByte();
                    solid[x, y] = r.ReadBoolean();
                    poi[x, y] = (PoiKind)r.ReadByte();
                    fog[x, y] = r.ReadByte();
                }
            int eCount = Math.Clamp(r.ReadInt32(), 0, 128);
            var enemies = new List<MapEnemy>(eCount);
            for (int i = 0; i < eCount; i++)
            {
                int ex = Math.Clamp(r.ReadInt32(), 1, MapW - 2);
                int ey = Math.Clamp(r.ReadInt32(), 1, MapH - 2);
                var eDef = UltimaData.FindEnemy(r.ReadString());
                bool alive = r.ReadBoolean();
                if (eDef is not null) enemies.Add(new MapEnemy(ex, ey, eDef) { Alive = alive });
            }

            _heroClass = heroClass; _act = act; _actTurn = actTurn; _totalTurns = totalTurns;
            _score = score; _cats = cats; _hp = hp; _maxHp = maxHp;
            _baseAtk = baseAtk; _baseArm = baseArm; _baseSpd = baseSpd; _gearSlots = gearSlots;
            _px = px; _py = py; _actBoss = boss;
            _weapon = new UltimaItemInst(wDef, wTier);
            _gear.Clear(); _gear.AddRange(gear);
            Array.Copy(tiles, _tiles, tiles.Length);
            Array.Copy(solid, _solid, solid.Length);
            Array.Copy(poi, _poi, poi.Length);
            Array.Copy(fog, _fog, fog.Length);
            _enemies.Clear(); _enemies.AddRange(enemies);
            _combat = null; _pendingLoot = null;
            _mode = Mode.Explore;
            UpdateFog();
            Log($"Resumed Act {_act} Day {(_actTurn / TurnsPerDay) + 1} ({_actBoss.Name} in {TurnsPerAct - _actTurn}T).");
            return true;
        }
        catch (Exception e) when (e is IOException or EndOfStreamException or ArgumentException) { return false; }
    }

    void Log(string l1, string? l2 = null)
    {
        _log1 = l1;
        if (l2 is not null) _log2 = l2;
    }

    // ---- Run & Map Generation ----

    void StartNewRun(int heroClass)
    {
        _heroClass = Math.Clamp(heroClass, 0, 3);
        _meta.RunsPlayed++;
        _act = 1;
        _totalTurns = 0;
        _score = 0;
        _cats = 25;
        _gearSlots = 4;
        _gear.Clear();
        _weapon = new UltimaItemInst(UltimaData.StarterWeapon);
        _gear.Add(new UltimaItemInst(UltimaData.StarterGear));

        // Origin perks
        (_maxHp, _baseAtk, _baseArm, _baseSpd) = _heroClass switch
        {
            1 => (38, 4, 3, 4), // Skeleton: sturdy frame, starts with Repair Kit
            2 => (44, 6, 1, 3), // Shek: high HP + ATK
            3 => (32, 4, 0, 7), // Hive Prince: blazing SPD + extra Cats
            _ => (36, 5, 1, 5), // Drifter: balanced
        };
        if (_heroClass == 1) _gear.Add(new UltimaItemInst(UltimaData.Gear[18])); // Repair Kit
        if (_heroClass == 3) _cats += 25;

        _hp = ComputeHeroStats().MaxHp;
        GenerateActMap(_act);
        _mode = Mode.Explore;
        Log($"ACT {_act}: {_actBoss.Name} approaches in {TurnsPerAct} turns!", "Explore ruins, gather gear, survive the night.");
        SaveMeta();
        SaveRun();
    }

    void GenerateActMap(int act)
    {
        _act = act;
        _actTurn = 0;
        _actBoss = UltimaData.RollActBoss(_rng, act);
        _enemies.Clear();
        Array.Clear(_fog);
        Array.Clear(_poi);
        Array.Clear(_solid);

        // Biome tile palette (tiles_16x16 Row 0)
        (byte ground, byte alt, byte hazard, byte wall, byte road) = act switch
        {
            1 => ((byte)0, (byte)1, (byte)2, (byte)8,  (byte)3),  // Border Zone: sand, dunes, cracked, cliff, road
            2 => ((byte)4, (byte)2, (byte)7, (byte)10, (byte)14), // Swamp/Fog: mud, cracked, water, dead tree, bridge
            3 => ((byte)1, (byte)2, (byte)5, (byte)11, (byte)3),  // Great Desert/Deadlands: dunes, earth, acid, scrap, road
            4 => ((byte)6, (byte)2, (byte)5, (byte)9,  (byte)15), // Sonorous Dark: basalt, earth, acid, ruin wall, grating
            _ => ((byte)6, (byte)15,(byte)5, (byte)9,  (byte)15), // Ashlands: basalt, grating, acid, ruin wall, grating
        };

        for (int y = 0; y < MapH; y++)
            for (int x = 0; x < MapW; x++)
            {
                bool border = x == 0 || y == 0 || x == MapW - 1 || y == MapH - 1;
                if (border) { _tiles[x, y] = wall; _solid[x, y] = true; continue; }

                double n = _rng.NextDouble();
                if (n < 0.14) { _tiles[x, y] = wall; _solid[x, y] = true; }
                else if (n < 0.20) { _tiles[x, y] = hazard; _solid[x, y] = (hazard == 7); }
                else if (n < 0.45) { _tiles[x, y] = alt; }
                else { _tiles[x, y] = ground; }
            }

        // Smooth walls slightly + carve cross-roads from center (24,24)
        _px = MapW / 2;
        _py = MapH / 2;
        for (int i = 3; i < MapW - 3; i++)
        {
            CarveRoad(i, _py, road);
            CarveRoad(_px, i, road);
        }
        // Clear spawn sanctuary 5x5
        for (int dy = -2; dy <= 2; dy++)
            for (int dx = -2; dx <= 2; dx++)
            {
                _tiles[_px + dx, _py + dy] = road;
                _solid[_px + dx, _py + dy] = false;
            }
        _poi[_px, _py - 1] = PoiKind.Campfire;

        // Place POIs at varied distances from center
        PlacePois(PoiKind.Campfire, 5, 6, 20, road);
        PlacePois(PoiKind.Chest, 10, 4, 21, road);
        PlacePois(PoiKind.Lab, 4, 9, 21, road);
        PlacePois(PoiKind.Merchant, 3, 6, 18, road);
        PlacePois(PoiKind.Forge, 2, 7, 19, road);
        PlacePois(PoiKind.Shrine, 2, 8, 20, road);
        PlacePois(PoiKind.Watchtower, 3, 5, 19, road);
        PlacePois(PoiKind.CursedAltar, 2, 8, 20, road);
        PlacePois(PoiKind.BossSigil, 1, 14, 21, road);

        // Place regular enemies
        int enemyCount = 15 + act * 2;
        for (int i = 0; i < enemyCount; i++)
        {
            if (TryFindOpenTile(5, 21, out int ex, out int ey))
                _enemies.Add(new MapEnemy(ex, ey, UltimaData.RollEnemy(_rng, act)));
        }

        // Place 1-2 optional Minibosses
        int mbCount = act >= 3 ? 2 : 1;
        for (int i = 0; i < mbCount; i++)
        {
            if (TryFindOpenTile(10, 21, out int mx, out int my))
            {
                var mb = UltimaData.Minibosses[_rng.Next(UltimaData.Minibosses.Length)];
                _enemies.Add(new MapEnemy(mx, my, mb));
            }
        }

        UpdateFog();
    }

    void CarveRoad(int x, int y, byte road)
    {
        if (x <= 0 || y <= 0 || x >= MapW - 1 || y >= MapH - 1) return;
        _tiles[x, y] = road;
        _solid[x, y] = false;
    }

    void PlacePois(PoiKind kind, int count, int minDist, int maxDist, byte road)
    {
        for (int i = 0; i < count; i++)
        {
            if (TryFindOpenTile(minDist, maxDist, out int x, out int y))
            {
                _poi[x, y] = kind;
                _solid[x, y] = false;
                if (_tiles[x, y] == 5 || _tiles[x, y] == 7) _tiles[x, y] = road;
            }
        }
    }

    bool TryFindOpenTile(int minDist, int maxDist, out int rx, out int ry)
    {
        for (int tries = 0; tries < 80; tries++)
        {
            int x = _rng.Next(2, MapW - 2);
            int y = _rng.Next(2, MapH - 2);
            int d = Math.Abs(x - _px) + Math.Abs(y - _py);
            if (d < minDist || d > maxDist) continue;
            if (_solid[x, y] || _poi[x, y] != PoiKind.None) continue;
            if (_enemies.Any(e => e.Alive && e.X == x && e.Y == y)) continue;
            rx = x; ry = y;
            return true;
        }
        rx = ry = 0;
        return false;
    }

    void UpdateFog()
    {
        for (int y = 0; y < MapH; y++)
            for (int x = 0; x < MapW; x++)
                if (_fog[x, y] == 2) _fog[x, y] = 1;

        int rad = IsNight ? 2 : 5;
        int r2 = rad * rad + 2;
        for (int dy = -rad; dy <= rad; dy++)
            for (int dx = -rad; dx <= rad; dx++)
            {
                int nx = _px + dx, ny = _py + dy;
                if ((uint)nx >= MapW || (uint)ny >= MapH) continue;
                if (dx * dx + dy * dy <= r2) _fog[nx, ny] = 2;
            }
    }

    // ---- Hero Stats & Synergies ----

    (int MaxHp, int Atk, int Arm, int Spd, List<SynergyBonus> Syns) ComputeHeroStats()
    {
        int hp = _maxHp + _weapon.Hp;
        int atk = _baseAtk + _weapon.Atk;
        int arm = _baseArm + _weapon.Arm;
        int spd = _baseSpd + _weapon.Spd;
        foreach (var g in _gear)
        {
            hp += g.Hp;
            atk += g.Atk;
            arm += g.Arm;
            spd += g.Spd;
        }
        var syns = UltimaData.EvaluateSynergies(_weapon, _gear);
        foreach (var s in syns)
        {
            switch (s.Tag)
            {
                case ItemTag.SecondEmpire: arm += s.Tier == 2 ? 6 : 3; atk += s.Tier == 2 ? 5 : 2; break;
                case ItemTag.CrabRaider:   arm += s.Tier == 2 ? 8 : 4; break;
                case ItemTag.HolyNation:   if (s.Tier == 2) arm += 4; break;
                case ItemTag.Cybernetic:   spd += s.Tier == 2 ? 5 : 3; atk += s.Tier == 2 ? 5 : 2; break;
                case ItemTag.MartialArts:  atk += s.Tier == 2 ? 6 : 3; break;
                case ItemTag.Wasteland:    hp  += s.Tier == 2 ? 16 : 8; break;
            }
        }
        return (Math.Max(10, hp), Math.Max(1, atk), Math.Max(0, arm), Math.Max(1, spd), syns);
    }

    IEnumerable<UltimaItemInst> AllEquipped()
    {
        yield return _weapon;
        foreach (var g in _gear) yield return g;
    }

    // ---- Exploration & Turn Advancement ----

    void TryMove(int dx, int dy)
    {
        int nx = _px + dx, ny = _py + dy;
        if ((uint)nx >= MapW || (uint)ny >= MapH) return;
        if (_solid[nx, ny]) { Log("Blocked by wasteland terrain."); return; }

        // Check enemy bump
        var foe = _enemies.FirstOrDefault(e => e.Alive && e.X == nx && e.Y == ny);
        if (foe is not null)
        {
            StartBattle(foe.Def, foe, isActBoss: false);
            return;
        }

        _px = nx;
        _py = ny;

        // Acid pool hazard (unless Dustcoat/Crab/Skeleton)
        if (_tiles[_px, _py] == 5 && _heroClass != 1 && !_gear.Any(g => g.Def.Id is "dustcoat" or "crabarm"))
        {
            _hp = Math.Max(1, _hp - 2);
            Log("Acid pool burns for 2 HP! (Dustcoat protects)");
        }

        AdvanceTurn(1);
        if (_mode != Mode.Explore) return;

        // Auto-trigger POIs on step
        var poi = _poi[_px, _py];
        if (poi == PoiKind.Chest) OpenLootDraft(_px, _py, isLab: false);
        else if (poi == PoiKind.Lab) OpenLootDraft(_px, _py, isLab: true);
        else if (poi == PoiKind.Shrine) UseShrine(_px, _py);
        else if (poi == PoiKind.Watchtower) UseWatchtower(_px, _py);
        else if (poi == PoiKind.CursedAltar) { _mode = Mode.Altar; Log("CURSED ALTAR! Offer 35% Max HP for an Edge/Meitou relic?", "[E] Accept Pact   [0] Walk Away"); }
        else if (poi == PoiKind.Campfire) { _mode = Mode.Camp; Log("Warm campfire. [E] Rest (+35% HP)  [F] Fuse recipe/dups"); }
        else if (poi == PoiKind.Merchant) OpenMerchant();
        else if (poi == PoiKind.Forge) { _mode = Mode.Forge; Log("Waystation Forge! [1-8] Upgrade tier  [F] Fuse recipe"); }
        else if (poi == PoiKind.BossSigil)
        {
            _poi[_px, _py] = PoiKind.None;
            StartBattle(_actBoss, null, isActBoss: true);
        }
    }

    void AdvanceTurn(int turns)
    {
        for (int t = 0; t < turns; t++)
        {
            bool wasNight = IsNight;
            _actTurn++;
            _totalTurns++;

            if (_actTurn >= TurnsPerAct)
            {
                UpdateFog();
                StartBattle(_actBoss, null, isActBoss: true);
                return;
            }

            if (!wasNight && IsNight)
                Log($"NIGHT FALLS (Day {(_actTurn / TurnsPerDay) + 1})! Predators stalk the dark...");
            else if (wasNight && !IsNight)
                Log($"DAWN of Day {(_actTurn / TurnsPerDay) + 1}. {_actBoss.Name} draws closer.");

            // At night, nearby enemies stalk 1 tile toward the player
            if (IsNight) StepNightStalkers();
            UpdateFog();
            if (_mode != Mode.Explore) return;
        }
    }

    void StepNightStalkers()
    {
        foreach (var e in _enemies)
        {
            if (!e.Alive) continue;
            int dist = Math.Abs(e.X - _px) + Math.Abs(e.Y - _py);
            if (dist > 9 || dist == 0) continue;
            int sx = Math.Sign(_px - e.X), sy = Math.Sign(_py - e.Y);
            int nx = e.X + (Math.Abs(_px - e.X) >= Math.Abs(_py - e.Y) ? sx : 0);
            int ny = e.Y + (nx == e.X ? sy : 0);
            if (nx == _px && ny == _py)
            {
                StartBattle(e.Def, e, isActBoss: false);
                return;
            }
            if (!_solid[nx, ny] && !_enemies.Any(o => o.Alive && o.X == nx && o.Y == ny))
            {
                e.X = nx; e.Y = ny;
            }
        }
    }

    void OpenLootDraft(int x, int y, bool isLab)
    {
        if (x >= 0 && y >= 0) _poi[x, y] = PoiKind.ChestOpen;
        RollLootDraft(isLab ? Math.Min(4, _act + 1) : _act, boostTier: isLab);
        int bonusCats = isLab ? 18 + _act * 6 : 6 + _act * 3;
        _cats += bonusCats;
        _mode = Mode.Loot;
        Log(isLab ? $"ANCIENT LAB CACHE (+{bonusCats}c)! Pick 1 of 3:" : $"LOOT CACHE (+{bonusCats}c)! Pick 1 of 3:", "[1-3/CLICK] Pick item   [0] Scrap all");
    }

    void RollLootDraft(int actTier, bool boostTier)
    {
        _lootDraft.Clear();
        _pendingLoot = null;
        var seen = new HashSet<string>(StringComparer.Ordinal);
        for (int tries = 0; tries < 40 && _lootDraft.Count < 3; tries++)
        {
            var def = UltimaData.RollLoot(_rng, actTier, preferWeapon: _lootDraft.Count == 0 && _rng.NextDouble() < 0.35);
            if (!seen.Add(def.Id)) continue;
            int tier = Math.Clamp(def.BaseTier + (boostTier && _rng.NextDouble() < 0.50 ? 1 : 0), 1, 4);
            _lootDraft.Add(new UltimaItemInst(def, tier));
        }
    }

    void UseWatchtower(int x, int y)
    {
        _poi[x, y] = PoiKind.None;
        const int rad = 14;
        int r2 = rad * rad;
        int foundLabs = 0, foundForges = 0;
        for (int dy = -rad; dy <= rad; dy++)
            for (int dx = -rad; dx <= rad; dx++)
            {
                int nx = x + dx, ny = y + dy;
                if ((uint)nx >= MapW || (uint)ny >= MapH || dx * dx + dy * dy > r2) continue;
                if (_fog[nx, ny] == 0) _fog[nx, ny] = 1;
                if (_poi[nx, ny] == PoiKind.Lab) foundLabs++;
                if (_poi[nx, ny] == PoiKind.Forge) foundForges++;
            }
        Log($"WATCHTOWER! Scouted huge area ({foundLabs} Lab(s), {foundForges} Forge(s)).", "Press [B] or click Boss name in HUD to scout Act Boss.");
    }

    void UseShrine(int x, int y)
    {
        _poi[x, y] = PoiKind.None;
        _maxHp += 5;
        _baseAtk += 1;
        _hp = Math.Min(ComputeHeroStats().MaxHp, _hp + 12);
        Log("Old-World Shrine blesses you: +5 Max HP, +1 ATK, +12 HP!");
    }

    void OpenMerchant()
    {
        _shopStock.Clear();
        for (int i = 0; i < 3; i++)
            _shopStock.Add(new UltimaItemInst(UltimaData.RollLoot(_rng, _act, preferWeapon: i == 0)));
        _mode = Mode.Merchant;
        Log($"Tech Hunter Merchant (You have {_cats} Cats). [1-3] Buy  [0] Leave");
    }

    // ---- Auto-Battler Engine ----

    void StartBattle(UltimaEnemyDef def, MapEnemy? mapRef, bool isActBoss)
    {
        var st = ComputeHeroStats();
        int startArm = st.Arm;
        int startAtk = st.Atk;
        foreach (var it in AllEquipped())
        {
            if (it.Def.Effect == ItemEffect.BattleStartArm) startArm += it.EffectPower;
            if (it.Def.Effect == ItemEffect.BattleStartAtk) startAtk += it.EffectPower;
        }
        // Scale miniboss sharply with Act; enemies gain +25% ATK Night Frenzy at night!
        float mbScale = def.IsMiniboss ? 1.0f + (_act - 1) * 0.45f : 1f;
        float nightAtk = (!isActBoss && IsNight) ? 1.25f : 1f;
        int fHp = (int)MathF.Round(def.MaxHp * mbScale);
        int fAtk = (int)MathF.Round(def.Atk * mbScale * nightAtk);
        int fArm = (int)MathF.Round(def.Arm * mbScale) + (def.Gimmick == EnemyGimmick.HeavyShell ? 5 : 0);

        _combat = new CombatState
        {
            Foe = def,
            MapRef = mapRef,
            IsActBoss = isActBoss,
            HeroHp = Math.Clamp(_hp, 1, st.MaxHp),
            HeroMaxHp = st.MaxHp,
            HeroArm = startArm,
            HeroAtk = startAtk,
            HeroSpd = st.Spd,
            FoeHp = fHp,
            FoeMaxHp = fHp,
            FoeArm = fArm,
            FoeAtk = fAtk,
            FoeSpd = def.Spd,
            StepTimer = 0.25,
        };
        _combat.Log.Add(isActBoss ? $"BOSS: {def.Name}! \"{def.Taunt}\"" : $"{def.Name}: \"{def.Taunt}\"");

        // First Strike trigger
        if (AllEquipped().Any(i => i.Def.Effect == ItemEffect.FirstStrike))
        {
            HeroStrike(_combat, "FIRST STRIKE");
        }
        _mode = Mode.Battle;
        Log($"COMBAT vs {def.Name}! [E/SPC] Strike  [D] Brace  [A] Auto-Battle", isActBoss ? "BOSS FIGHT: No retreat!" : "[R] Retreat");
    }

    void StepCombatRound(CombatState c, bool brace = false)
    {
        if (c.Resolved) return;
        c.Round++;
        var (_, _, _, _, syns) = ComputeHeroStats();

        if (brace)
        {
            int bonusArm = 3 + _act;
            c.HeroArm += bonusArm;
            c.Log.Add($"You BRACE (+{bonusArm} ARM)!");
        }

        // Start-of-round Regen
        int regen = AllEquipped().Where(i => i.Def.Effect == ItemEffect.OnTurnRegen).Sum(i => i.EffectPower);
        var holy = syns.FirstOrDefault(s => s.Tag == ItemTag.HolyNation);
        if (holy is not null) regen += holy.Tier == 2 ? 5 : 3;
        var cyb = syns.FirstOrDefault(s => s.Tag == ItemTag.Cybernetic);
        if (cyb is { Tier: 2 }) regen += 2;
        if (regen > 0 && c.HeroHp < c.HeroMaxHp)
        {
            c.HeroHp = Math.Min(c.HeroMaxHp, c.HeroHp + regen);
            c.Log.Add($"Regen +{regen} HP");
        }

        // Boss round scaling
        if (c.Foe.Gimmick == EnemyGimmick.CatLonFury)
        {
            c.FoeAtk += 2;
            if (c.Round % 2 == 0) c.Log.Add("Cat-Lon's fury grows! (+2 ATK)");
        }
        else if (c.Foe.Gimmick == EnemyGimmick.CrimsonSwarm)
        {
            c.FoeHp = Math.Min(c.FoeMaxHp, c.FoeHp + 4);
        }

        bool heroFirst = c.HeroSpd >= c.FoeSpd;
        if (brace)
        {
            DoFoeTurn(c, syns);
            if (!CheckCombatEnd(c)) HeroStrike(c, "COUNTER");
        }
        else if (heroFirst)
        {
            DoHeroTurn(c, syns);
            if (!CheckCombatEnd(c)) DoFoeTurn(c, syns);
        }
        else
        {
            DoFoeTurn(c, syns);
            if (!CheckCombatEnd(c)) DoHeroTurn(c, syns);
        }

        // End-of-round Wound & Acid
        if (!c.Resolved)
        {
            if (c.FoeWound > 0) { c.FoeHp -= c.FoeWound; c.Log.Add($"{c.Foe.Name} takes {c.FoeWound} wound"); c.FoeWound = Math.Max(0, c.FoeWound - 1); }
            if (c.FoeAcid > 0) { int sh = Math.Min(c.FoeArm, c.FoeAcid); c.FoeArm -= sh; c.FoeHp -= Math.Max(0, c.FoeAcid - sh); c.FoeAcid = Math.Max(0, c.FoeAcid - 1); }
            if (c.HeroWound > 0) { c.HeroHp -= c.HeroWound; c.Log.Add($"Wound deals {c.HeroWound}"); c.HeroWound = Math.Max(0, c.HeroWound - 1); }
            if (c.HeroAcid > 0) { int sh = Math.Min(c.HeroArm, c.HeroAcid); c.HeroArm -= sh; c.HeroHp -= Math.Max(0, c.HeroAcid - sh); c.HeroAcid = Math.Max(0, c.HeroAcid - 1); }
            CheckCombatEnd(c);
        }

        // Safety cap at 35 rounds so no infinite stalemate
        if (!c.Resolved && c.Round >= 35)
        {
            c.HeroWon = c.HeroHp >= c.FoeHp;
            c.Resolved = true;
        }
        while (c.Log.Count > 5) c.Log.RemoveAt(0);
    }

    void DoHeroTurn(CombatState c, List<SynergyBonus> syns)
    {
        if (c.HeroStun) { c.HeroStun = false; c.Log.Add("You are STUNNED!"); return; }
        HeroStrike(c, null);
        if (CheckCombatEnd(c)) return;
        bool dbl = (AllEquipped().Any(i => i.Def.Effect == ItemEffect.DoubleStrike) || syns.Any(s => s.Tag == ItemTag.MartialArts && s.Tier == 2))
                   && (c.Round % 2 == 0);
        if (dbl) HeroStrike(c, "2x");
    }

    void HeroStrike(CombatState c, string? tag)
    {
        if (c.Foe.Gimmick == EnemyGimmick.MartialMaster && _rng.NextDouble() < 0.22)
        {
            c.Log.Add($"{c.Foe.Name} dodges!");
            return;
        }
        var (_, _, _, _, syns) = ComputeHeroStats();
        int dmg = c.HeroAtk;
        if (c.HeroHp * 2 < c.HeroMaxHp)
            dmg += AllEquipped().Where(i => i.Def.Effect == ItemEffect.LowHpFury).Sum(i => i.EffectPower);
        if (c.FoeArm > 0)
            dmg += AllEquipped().Where(i => i.Def.Effect == ItemEffect.VsArmored).Sum(i => i.EffectPower);

        int absorbed = Math.Min(c.FoeArm, (dmg * 3) / 5);
        c.FoeArm -= absorbed;
        int dealt = Math.Max(1, dmg - absorbed);
        c.FoeHp -= dealt;
        c.FoeFlash = 0.16;

        // On-hit triggers
        int wound = AllEquipped().Where(i => i.Def.Effect == ItemEffect.OnHitWound).Sum(i => i.EffectPower);
        if (syns.Any(s => s.Tag == ItemTag.Ninja && s.Tier == 2)) wound += 2;
        if (wound > 0) c.FoeWound += wound;

        int acid = AllEquipped().Where(i => i.Def.Effect == ItemEffect.OnHitAcid).Sum(i => i.EffectPower);
        var sw = syns.FirstOrDefault(s => s.Tag == ItemTag.Swamper);
        if (sw is not null) acid += sw.Tier == 2 ? 4 : 2;
        if (acid > 0) c.FoeAcid += acid;

        int drain = AllEquipped().Where(i => i.Def.Effect == ItemEffect.OnHitLifesteal).Sum(i => i.EffectPower);
        if (sw is { Tier: 2 }) drain += 2;
        if (drain > 0) c.HeroHp = Math.Min(c.HeroMaxHp, c.HeroHp + drain);

        if (c.Round > 0 && c.Round % 3 == 0 && AllEquipped().Any(i => i.Def.Effect == ItemEffect.OnHitStun))
        {
            c.FoeStun = true;
            c.Log.Add($"Hit {dealt} + STUN!");
        }
        else
        {
            c.Log.Add(tag is null ? $"You hit for {dealt}" : $"{tag} hit for {dealt}!");
        }

        // Enemy HeavyShell thorns
        if (c.Foe.Gimmick == EnemyGimmick.HeavyShell)
        {
            c.HeroHp -= 2;
        }
    }

    void DoFoeTurn(CombatState c, List<SynergyBonus> syns)
    {
        if (c.FoeStun) { c.FoeStun = false; c.Log.Add($"{c.Foe.Name} is STUNNED!"); return; }
        FoeStrike(c, syns);
        if (CheckCombatEnd(c)) return;
        if ((c.Foe.Gimmick == EnemyGimmick.FastStriker || c.Foe.Gimmick == EnemyGimmick.MartialMaster) && c.Round % 2 == 0)
            FoeStrike(c, syns);
    }

    void FoeStrike(CombatState c, List<SynergyBonus> syns)
    {
        int dodge = AllEquipped().Where(i => i.Def.Effect == ItemEffect.Dodge).Sum(i => i.EffectPower);
        var nin = syns.FirstOrDefault(s => s.Tag == ItemTag.Ninja);
        if (nin is not null) dodge += nin.Tier == 2 ? 25 : 15;
        if (syns.Any(s => s.Tag == ItemTag.MartialArts)) dodge += 10;
        dodge = Math.Min(60, dodge);

        if (_rng.Next(100) < dodge)
        {
            c.Log.Add($"You DODGED {c.Foe.Name}!");
            return;
        }

        int absorbed = Math.Min(c.HeroArm, c.FoeAtk / 2);
        c.HeroArm -= absorbed;
        int dealt = Math.Max(1, c.FoeAtk - absorbed);
        c.HeroHp -= dealt;
        c.HeroFlash = 0.16;
        c.Log.Add($"{c.Foe.Name} hits for {dealt}");

        // Hero Thorns reflection
        int thorns = AllEquipped().Where(i => i.Def.Effect == ItemEffect.Thorns).Sum(i => i.EffectPower);
        var crab = syns.FirstOrDefault(s => s.Tag == ItemTag.CrabRaider);
        if (crab is not null) thorns += crab.Tier == 2 ? 5 : 2;
        if (thorns > 0) { c.FoeHp -= thorns; c.Log.Add($"Thorns reflect {thorns}"); }

        // Enemy gimmick on-hit
        if (c.Foe.Gimmick is EnemyGimmick.WoundClaws or EnemyGimmick.CrimsonSwarm) c.HeroWound += 2;
        if (c.Foe.Gimmick is EnemyGimmick.AcidSpit or EnemyGimmick.CrimsonSwarm) c.HeroAcid += 2;
        if (c.Foe.Gimmick == EnemyGimmick.LifeDrain) c.FoeHp = Math.Min(c.FoeMaxHp, c.FoeHp + Math.Max(1, dealt / 3));
        if (c.Foe.Gimmick == EnemyGimmick.StunSlam && c.Round % 3 == 0) c.HeroStun = true;
    }

    bool CheckCombatEnd(CombatState c)
    {
        if (c.FoeHp <= 0)
        {
            c.FoeHp = 0;
            c.HeroWon = true;
            c.Resolved = true;
            return true;
        }
        if (c.HeroHp <= 0)
        {
            var rev = AllEquipped().FirstOrDefault(i => i.Def.Effect == ItemEffect.ReviveOnce);
            if (!c.ReviveUsed && rev is not null)
            {
                c.ReviveUsed = true;
                c.HeroHp = Math.Min(c.HeroMaxHp, rev.EffectPower);
                c.Log.Add($"{rev.Def.Name} saves you! (+{c.HeroHp} HP)");
                return false;
            }
            c.HeroHp = 0;
            c.HeroWon = false;
            c.Resolved = true;
            return true;
        }
        return false;
    }

    void FinishCombat()
    {
        var c = _combat!;
        _combat = null;
        if (!c.HeroWon)
        {
            _hp = 0;
            _meta.BestAct = Math.Max(_meta.BestAct, _act);
            _meta.BestScore = Math.Max(_meta.BestScore, _score);
            SaveMeta();
            ClearRunSave();
            _mode = Mode.Defeat;
            Log($"SLAIN BY {c.Foe.Name} in Act {_act}! Score: {_score}", "[R] New Run   [Q] Quit");
            return;
        }

        // Victory rewards
        var st = ComputeHeroStats();
        int killHeal = AllEquipped().Where(i => i.Def.Effect == ItemEffect.OnKillHeal).Sum(i => i.EffectPower);
        if (st.Syns.Any(s => s.Tag == ItemTag.Wasteland && s.Tier == 2)) killHeal += 6;
        _hp = Math.Min(st.MaxHp, c.HeroHp + killHeal);
        _cats += c.Foe.CatsReward;
        _score += c.Foe.CatsReward * 10 + (c.IsActBoss ? 500 * _act : c.Foe.IsMiniboss ? 350 : 50);
        if (c.MapRef is not null) c.MapRef.Alive = false;

        // Track boss kill in meta-unlocks
        int bIdx = Array.IndexOf(UltimaData.ActBosses, c.Foe);
        if (bIdx >= 0) _meta.BossesMask |= 1u << bIdx;
        int mIdx = Array.IndexOf(UltimaData.Minibosses, c.Foe);
        if (mIdx >= 0) _meta.BossesMask |= 1u << (15 + mIdx);

        if (c.IsActBoss)
        {
            if (_act >= 5)
            {
                _meta.RunsWon++;
                _meta.BestAct = 5;
                _meta.BestScore = Math.Max(_meta.BestScore, _score + 2000);
                SaveMeta();
                ClearRunSave();
                _mode = Mode.Victory;
                Log($"VICTORY! {c.Foe.Name} defeated! Final Score: {_score + 2000}", "[R] New Run   [Q] Quit");
                return;
            }
            _gearSlots = Math.Min(8, _gearSlots + 1);
            var stAfter = ComputeHeroStats();
            _hp = Math.Min(stAfter.MaxHp, _hp + stAfter.MaxHp / 2);
            GenerateActMap(_act + 1);
            _mode = Mode.Explore;
            Log($"DEFEATED {c.Foe.Name}! +1 Gear Slot & +50% HP! Entering ACT {_act}.", $"Next Boss: {_actBoss.Name}");
            SaveMeta();
            SaveRun();
            return;
        }

        // Regular enemy / Miniboss loot drop (3-choice draft!)
        if (c.Foe.IsMiniboss || _rng.NextDouble() < 0.60)
        {
            RollLootDraft(c.Foe.IsMiniboss ? Math.Min(4, _act + 1) : _act, boostTier: c.Foe.IsMiniboss);
            _mode = Mode.Loot;
            Log($"Defeated {c.Foe.Name}! (+{c.Foe.CatsReward}c) Pick 1 of 3 spoils:", "[1-3/CLICK] Pick   [0] Scrap all");
        }
        else
        {
            _mode = Mode.Explore;
            Log($"Defeated {c.Foe.Name}! (+{c.Foe.CatsReward} Cats)");
        }
    }

    // ---- Named Kenshi Recipe Fusion + Duplicate Fusion ----

    FusionRecipe? FindAvailableRecipe()
    {
        foreach (var r in UltimaData.Recipes)
        {
            bool hasA = _weapon.Def.Id == r.IngredientA || _gear.Any(g => g.Def.Id == r.IngredientA);
            bool hasB = _weapon.Def.Id == r.IngredientB || _gear.Any(g => g.Def.Id == r.IngredientB);
            if (hasA && hasB) return r;
        }
        return null;
    }

    bool TryCraftRecipe(out string craftedName)
    {
        var r = FindAvailableRecipe();
        if (r is null) { craftedName = ""; return false; }

        void RemoveOne(string id)
        {
            int gi = _gear.FindIndex(g => g.Def.Id == id);
            if (gi >= 0) { _gear.RemoveAt(gi); return; }
            if (_weapon.Def.Id == id && r.Result.Slot != ItemSlot.Weapon)
                _weapon = new UltimaItemInst(UltimaData.StarterWeapon);
        }
        RemoveOne(r.IngredientA);
        RemoveOne(r.IngredientB);

        var forged = new UltimaItemInst(r.Result, r.Result.BaseTier);
        if (forged.Def.Slot == ItemSlot.Weapon) _weapon = forged;
        else _gear.Add(forged);
        craftedName = forged.DisplayName;
        return true;
    }

    int AutoFuseDuplicates()
    {
        int fused = 0;
        for (int i = 0; i < _gear.Count; i++)
        {
            for (int j = _gear.Count - 1; j > i; j--)
            {
                if (_gear[i].Def.Id == _gear[j].Def.Id && _gear[i].Tier < 4)
                {
                    _gear[i].Tier++;
                    _gear.RemoveAt(j);
                    fused++;
                }
            }
        }
        return fused;
    }

    bool TryEquipOrFuse(UltimaItemInst item)
    {
        if (item.Def.Slot == ItemSlot.Weapon)
        {
            if (_weapon.Def.Id == item.Def.Id && _weapon.Tier < 4)
            {
                _weapon.Tier++;
                Log($"FUSED {_weapon.DisplayName}!");
                return true;
            }
            _cats += _weapon.ScrapValue;
            _weapon = item;
            Log($"Equipped {_weapon.DisplayName} (scrapped old weapon).");
            return true;
        }
        // Check duplicate fuse first
        var dup = _gear.FirstOrDefault(g => g.Def.Id == item.Def.Id && g.Tier < 4);
        if (dup is not null)
        {
            dup.Tier++;
            Log($"FUSED {dup.DisplayName}!");
            return true;
        }
        if (_gear.Count < _gearSlots)
        {
            _gear.Add(item);
            Log($"Equipped {item.DisplayName}.");
            return true;
        }
        return false; // full: player must press 1..9 to swap or 0 to scrap
    }

    // ---- Tick & Input ----

    public void Tick(double dt)
    {
        _animTime += dt;
        if (_mode == Mode.Battle && _combat is not null)
        {
            if (_combat.HeroFlash > 0) _combat.HeroFlash = Math.Max(0, _combat.HeroFlash - dt);
            if (_combat.FoeFlash > 0) _combat.FoeFlash = Math.Max(0, _combat.FoeFlash - dt);
            if (_combat.AutoBattle)
            {
                _combat.StepTimer -= dt;
                if (_combat.StepTimer <= 0)
                {
                    if (_combat.Resolved) FinishCombat();
                    else
                    {
                        StepCombatRound(_combat);
                        _combat.StepTimer = _combat.Resolved ? 0.45 : 0.34;
                    }
                }
            }
        }
        Render();
    }

    public bool OnKey(char key)
    {
        char k = char.ToLowerInvariant(key);
        if (k == 'q') { Close(); return true; }
        if (k == 'z')
        {
            _largeScreen = !_largeScreen;
            Log(_largeScreen ? "CRT: Large screen (85%)" : "CRT: Compact bezel mode");
            Render();
            return false;
        }

        switch (_mode)
        {
            case Mode.Title:
                if (k == 'c' && HasSavedRun) LoadRunBytes(_savedRun);
                else if (k is '1' or '2' or '3' or '4') { _heroClass = k - '1'; StartNewRun(_heroClass); }
                else if (k is ' ' or '\r' or '\n' or 'e') StartNewRun(_heroClass);
                break;

            case Mode.Explore:
                if (k == 'w') TryMove(0, -1);
                else if (k == 's') TryMove(0, 1);
                else if (k == 'a') TryMove(-1, 0);
                else if (k == 'd') TryMove(1, 0);
                else if (k == 'i') OpenInventory(0);
                else if (k == 'b') { _mode = Mode.BossScout; Log($"Scouting Act {_act} Boss: {_actBoss.Name}", UltimaData.CounterTip(_actBoss.Gimmick)); }
                else if (k is 'e' or ' ')
                {
                    if (_poi[_px, _py] == PoiKind.Campfire) { _mode = Mode.Camp; Log("Campfire: [E] Rest  [F] Fuse"); }
                    else if (_poi[_px, _py] == PoiKind.Merchant) OpenMerchant();
                    else if (_poi[_px, _py] == PoiKind.Forge) { _mode = Mode.Forge; Log("Forge: [1-8] Upgrade gear"); }
                    else { AdvanceTurn(1); Log("Waited 1 turn."); }
                }
                break;

            case Mode.Battle:
                if (_combat is null) break;
                if (k == 'a')
                {
                    _combat.AutoBattle = !_combat.AutoBattle;
                    _combat.StepTimer = 0.08;
                    Log(_combat.AutoBattle ? "AUTO-BATTLE: ON (press [A] to pause)" : "AUTO-BATTLE: OFF (manual turn-based)");
                }
                else if (k is ' ' or 'e' or '\r')
                {
                    if (_combat.Resolved) FinishCombat();
                    else StepCombatRound(_combat, brace: false);
                }
                else if (k == 'd' && !_combat.Resolved)
                {
                    StepCombatRound(_combat, brace: true);
                }
                else if (k == 'r' && !_combat.Resolved)
                {
                    if (_combat.IsActBoss) Log("Cannot retreat from an Act Boss!");
                    else
                    {
                        int hit = Math.Max(1, _combat.FoeAtk / 2);
                        _hp = Math.Max(1, _combat.HeroHp - hit);
                        _combat = null;
                        _mode = Mode.Explore;
                        Log($"Retreated! Took {hit} parting damage.");
                    }
                }
                break;

            case Mode.Loot:
                if (_lootDraft.Count > 0)
                {
                    if (k is '1' or '2' or '3')
                    {
                        int idx = k - '1';
                        if (idx < _lootDraft.Count)
                        {
                            var chosen = _lootDraft[idx];
                            _lootDraft.Clear();
                            if (TryEquipOrFuse(chosen)) _mode = Mode.Explore;
                            else { _pendingLoot = chosen; Log($"Gear full! Swap {chosen.DisplayName} into [1-8] or [0] scrap."); }
                        }
                    }
                    else if (k == '0')
                    {
                        int scrap = _lootDraft.Sum(i => i.ScrapValue) / 2;
                        _cats += scrap;
                        _lootDraft.Clear();
                        _mode = Mode.Explore;
                        Log($"Scrapped draft for +{scrap} Cats.");
                    }
                    break;
                }
                if (_pendingLoot is null) { _mode = Mode.Explore; break; }
                if (k is 'e' or ' ' or 'f')
                {
                    if (TryEquipOrFuse(_pendingLoot)) { _pendingLoot = null; _mode = Mode.Explore; }
                    else Log("Gear full! Press [1-8] (or click slot) to swap, or [0] scrap.");
                }
                else if (k == '0')
                {
                    _cats += _pendingLoot.ScrapValue;
                    Log($"Scrapped {_pendingLoot.Def.Name} for +{_pendingLoot.ScrapValue} Cats.");
                    _pendingLoot = null;
                    _mode = Mode.Explore;
                }
                else if (k >= '1' && k <= '9')
                {
                    int idx = k - '1';
                    if (_pendingLoot.Def.Slot == ItemSlot.Weapon)
                    {
                        _cats += _weapon.ScrapValue;
                        _weapon = _pendingLoot;
                        Log($"Swapped weapon -> {_weapon.DisplayName}");
                        _pendingLoot = null;
                        _mode = Mode.Explore;
                    }
                    else if (idx < _gear.Count)
                    {
                        _cats += _gear[idx].ScrapValue;
                        _gear[idx] = _pendingLoot;
                        Log($"Swapped slot {idx + 1} -> {_pendingLoot.DisplayName}");
                        _pendingLoot = null;
                        _mode = Mode.Explore;
                    }
                }
                break;

            case Mode.Camp:
                if (k == 'e')
                {
                    if (_poi[_px, _py] == PoiKind.CampSpent)
                    {
                        Log("This campfire has burned out. Find a fresh fire.");
                    }
                    else
                    {
                        var st = ComputeHeroStats();
                        int heal = Math.Max(6, (int)(st.MaxHp * 0.35f));
                        _hp = Math.Min(st.MaxHp, _hp + heal);
                        _poi[_px, _py] = PoiKind.CampSpent;
                        SaveRun();
                        AdvanceTurn(2);
                        if (_mode == Mode.Camp) { _mode = Mode.Explore; Log($"Rested (+{heal} HP, saved run). Fire burned out."); }
                    }
                }
                else if (k == 'f')
                {
                    if (TryCraftRecipe(out var crafted)) Log($"RECIPE FORGED: {crafted}!");
                    else
                    {
                        int n = AutoFuseDuplicates();
                        Log(n > 0 ? $"Forged {n} duplicate item(s) to higher tier!" : "No matching recipe or duplicate gear to fuse.");
                    }
                }
                else if (k is 'w' or 'a' or 's' or 'd' or '0' or ' ')
                {
                    _mode = Mode.Explore;
                    Log("Left campfire.");
                }
                break;

            case Mode.Merchant:
                if (k is '1' or '2' or '3')
                {
                    int idx = k - '1';
                    if (idx < _shopStock.Count)
                    {
                        var it = _shopStock[idx];
                        if (_cats < it.Def.Cost) Log($"Need {it.Def.Cost} Cats (have {_cats}).");
                        else
                        {
                            _cats -= it.Def.Cost;
                            _shopStock.RemoveAt(idx);
                            if (!TryEquipOrFuse(it)) { _pendingLoot = it; _mode = Mode.Loot; }
                        }
                    }
                }
                else if (k is '0' or 'e' or ' ')
                {
                    _mode = Mode.Explore;
                    Log("Safe travels, drifter.");
                }
                break;

            case Mode.Forge:
                if (k is '0' or 'e' or ' ') { _mode = Mode.Explore; Log("Left forge."); }
                else if (k == 'f')
                {
                    if (TryCraftRecipe(out var crafted)) Log($"RECIPE FORGED: {crafted}!");
                    else Log("No matching Kenshi recipe ingredients held.");
                }
                else if (k >= '1' && k <= '9')
                {
                    int idx = k - '1';
                    UltimaItemInst? target = idx == 0 ? _weapon : (idx - 1 < _gear.Count ? _gear[idx - 1] : null);
                    if (target is not null)
                    {
                        int cost = 20 * target.Tier;
                        if (target.Tier >= 4) Log($"{target.Def.Name} is already Meitou!");
                        else if (_cats < cost) Log($"Upgrade needs {cost} Cats (have {_cats}).");
                        else { _cats -= cost; target.Tier++; Log($"FORGED {target.DisplayName}!"); }
                    }
                }
                break;

            case Mode.Inventory:
                if (k is 'i' or 'e' or ' ' or '0') { _mode = Mode.Explore; Log("Closed inventory."); }
                else if (k >= '1' && k <= '9') SelectInspectSlot(k - '1');
                else if (k == 'x')
                {
                    if (_inspectSlot > 0 && _inspectSlot - 1 < _gear.Count)
                    {
                        var removed = _gear[_inspectSlot - 1];
                        _gear.RemoveAt(_inspectSlot - 1);
                        _cats += removed.ScrapValue;
                        _inspectSlot = Math.Min(_inspectSlot, _gear.Count);
                        Log($"Scrapped {removed.DisplayName} for +{removed.ScrapValue} Cats.");
                    }
                    else Log("Cannot scrap your equipped weapon (swap it via loot/shop).");
                }
                break;

            case Mode.BossScout:
                if (k is 'b' or 'e' or ' ' or '0') { _mode = Mode.Explore; Log("Closed Boss Scout."); }
                break;

            case Mode.Altar:
                if (k == 'e')
                {
                    var st = ComputeHeroStats();
                    int cost = Math.Max(6, (int)(st.MaxHp * 0.35f));
                    if (_hp <= cost) { Log($"Too weak! Need >{cost} HP to survive the pact."); break; }
                    _hp -= cost;
                    _poi[_px, _py] = PoiKind.None;
                    RollLootDraft(4, boostTier: true);
                    foreach (var it in _lootDraft) it.Tier = Math.Max(3, it.Tier); // guaranteed Edge/Meitou!
                    _mode = Mode.Loot;
                    Log($"BLOOD PACT (-{cost} HP)! Pick 1 of 3 Edge/Meitou relics!", "[1-3/CLICK] Pick relic");
                }
                else if (k is '0' or ' ' or 'w' or 'a' or 's' or 'd')
                {
                    _mode = Mode.Explore;
                    Log("Walked away from the Cursed Altar.");
                }
                break;

            case Mode.Victory or Mode.Defeat:
                if (k == 'r') _mode = Mode.Title;
                break;
        }

        Render();
        return false;
    }

    void OpenInventory(int slot)
    {
        _mode = Mode.Inventory;
        SelectInspectSlot(slot);
    }

    void SelectInspectSlot(int slot)
    {
        UltimaItemInst? it = slot == 0 ? _weapon : (slot > 0 && slot - 1 < _gear.Count ? _gear[slot - 1] : null);
        if (it is null) { _inspectSlot = -1; Log("Empty gear slot."); return; }
        _inspectSlot = slot;
        Log($"{it.DisplayName}: HP+{it.Hp} ATK+{it.Atk} ARM+{it.Arm} SPD+{it.Spd}", $"{it.Def.Desc} [{it.Def.Tags}]");
    }

    static bool TryGlassToFb(float gx, float gy, out int px, out int py)
    {
        // Match CrtMap / CrtShader barrel curve (k = 0.11) and 360x250 text grid -> 320x230 FB at (20, 10)
        const float k = 0.11f;
        float yUp = -gy;
        float r2 = gx * gx + yUp * yUp;
        float cx = gx * (1f + k * r2) / (1f + k * 0.5f);
        float cy = yUp * (1f + k * r2) / (1f + k * 0.5f);
        float tx = (cx * 0.5f + 0.5f - CrtMap.MarginX) / (1f - 2f * CrtMap.MarginX);
        float ty = (-cy * 0.5f + 0.5f - CrtMap.MarginY) / (1f - 2f * CrtMap.MarginY);
        px = (int)MathF.Floor(tx * (Screen.Cols * 6) - FrameBuffer.Left);
        py = (int)MathF.Floor(ty * (Screen.Rows * 10) - FrameBuffer.Top);
        return px >= 0 && px < 320 && py >= 0 && py < 230;
    }

    int HitTestGearGrid(int px, int py)
    {
        // Slot 0 = weapon at (230, 94), slots 1..11 in 4x3 grid of 21px stride (18x18 cells)
        const int x0 = 230, y0 = 94;
        if (px < x0 || py < y0 || py >= y0 + 63) return -1;
        int col = (px - x0) / 21;
        int row = (py - y0) / 21;
        if (col < 0 || col > 3 || row < 0 || row > 2) return -1;
        if ((px - x0) % 21 >= 18 || (py - y0) % 21 >= 18) return -1;
        int slot = row * 4 + col;
        return slot <= _gearSlots ? slot : -1;
    }

    public void OnMouseClick(float nx, float ny)
    {
        if (!TryGlassToFb(nx, ny, out int px, out int py)) return;

        switch (_mode)
        {
            case Mode.Title:
                if (HasSavedRun && py >= 190 && py <= 204) { OnKey('c'); return; }
                for (int i = 0; i < 4; i++)
                {
                    int ry = 90 + i * 20;
                    if (px >= 20 && px <= 300 && py >= ry && py < ry + 18) { OnKey((char)('1' + i)); return; }
                }
                if (py >= 205) OnKey(' ');
                break;

            case Mode.Explore:
                // Right HUD: clicking Act Boss opens Boss Scout; GEAR header opens Inventory; gear cell inspects
                if (px >= 224)
                {
                    if (py >= 24 && py < 45) { OnKey('b'); return; }
                    if (py >= 79 && py < 93) { OpenInventory(0); Render(); return; }
                    int slot = HitTestGearGrid(px, py);
                    if (slot >= 0)
                    {
                        if (_inspectSlot == slot && (slot == 0 || slot - 1 < _gear.Count)) OpenInventory(slot);
                        else SelectInspectSlot(slot);
                        Render();
                    }
                    return;
                }
                // Map viewport (224x208): clicking a distant visible enemy inspects it; otherwise step/attack
                if (px < 224 && py < 208)
                {
                    int tx = px / 16 - ViewCols / 2;
                    int ty = py / 16 - ViewRows / 2;
                    int mx = _px + tx, my = _py + ty;
                    if (Math.Abs(tx) + Math.Abs(ty) > 1 && (uint)mx < MapW && (uint)my < MapH && _fog[mx, my] == 2)
                    {
                        var clickedFoe = _enemies.FirstOrDefault(e => e.Alive && e.X == mx && e.Y == my);
                        if (clickedFoe is not null)
                        {
                            Log($"{clickedFoe.Def.Name}: HP {clickedFoe.Def.MaxHp} ATK {clickedFoe.Def.Atk} ARM {clickedFoe.Def.Arm} SPD {clickedFoe.Def.Spd}",
                                UltimaData.GimmickSummary(clickedFoe.Def.Gimmick));
                            Render();
                            return;
                        }
                    }
                    if (tx == 0 && ty == 0) OnKey('e');
                    else if (Math.Abs(tx) >= Math.Abs(ty)) OnKey(tx > 0 ? 'd' : 'a');
                    else OnKey(ty > 0 ? 's' : 'w');
                }
                break;

            case Mode.Battle:
                if (_combat is null) break;
                // Action bar at y = 172..188 inside battle modal (bx=12, by=18, bw=200, bh=172)
                if (py >= 170 && py <= 190 && px >= 12 && px <= 212)
                {
                    if (_combat.Resolved) { OnKey(' '); return; }
                    if (px < 64) OnKey('e');
                    else if (px < 118) OnKey('d');
                    else if (px < 168) OnKey('a');
                    else OnKey('r');
                }
                else if (_combat.Resolved) OnKey(' ');
                break;

            case Mode.Loot:
                if (_lootDraft.Count > 0)
                {
                    if (px >= 10 && px <= 214)
                    {
                        for (int i = 0; i < _lootDraft.Count; i++)
                        {
                            int iy = 42 + i * 40;
                            if (py >= iy && py < iy + 36) { OnKey((char)('1' + i)); return; }
                        }
                        if (py >= 164 && py <= 184) OnKey('0');
                    }
                    break;
                }
                // Right HUD gear grid click swaps directly with that slot!
                int swapSlot = HitTestGearGrid(px, py);
                if (swapSlot > 0 && swapSlot - 1 < _gear.Count) { OnKey((char)('1' + swapSlot - 1)); return; }
                if (px >= 14 && px <= 210)
                {
                    if (py >= 120 && py < 134) OnKey('e');
                    else if (py >= 144 && py <= 162) OnKey('0');
                }
                break;

            case Mode.Camp:
                if (px >= 22 && px <= 202)
                {
                    if (py >= 80 && py < 96) OnKey('e');
                    else if (py >= 96 && py < 112) OnKey('f');
                    else if (py >= 112 && py <= 136) OnKey('0');
                }
                else OnKey('0');
                break;

            case Mode.Merchant:
                if (px >= 14 && px <= 210)
                {
                    for (int i = 0; i < _shopStock.Count; i++)
                    {
                        int iy = 58 + i * 30;
                        if (py >= iy && py < iy + 26) { OnKey((char)('1' + i)); return; }
                    }
                    if (py >= 148 && py <= 166) OnKey('0');
                }
                else OnKey('0');
                break;

            case Mode.Forge:
                if (px >= 14 && px <= 210)
                {
                    for (int i = 0; i < 8; i++)
                    {
                        int iy = 50 + i * 14;
                        if (py >= iy && py < iy + 13) { OnKey((char)('1' + i)); return; }
                    }
                    if (py >= 160 && py <= 176) OnKey('0');
                }
                else OnKey('0');
                break;

            case Mode.Inventory:
                if (px >= 10 && px <= 214 && py >= 16 && py <= 194)
                {
                    for (int i = 0; i < 9; i++)
                    {
                        int iy = 34 + i * 12;
                        if (py >= iy && py < iy + 11) { SelectInspectSlot(i); Render(); return; }
                    }
                    if (py >= 176 && py <= 192)
                    {
                        if (px < 112) OnKey('x');
                        else OnKey('i');
                    }
                }
                else OnKey('i');
                break;

            case Mode.BossScout:
                OnKey('b');
                break;

            case Mode.Altar:
                if (px >= 22 && px <= 202)
                {
                    if (py >= 80 && py < 102) OnKey('e');
                    else OnKey('0');
                }
                else OnKey('0');
                break;

            case Mode.Victory or Mode.Defeat:
                if (py >= 116 && py <= 136)
                {
                    if (px < 112) OnKey('r');
                    else OnKey('q');
                }
                break;
        }
    }

    // ---- Rendering: 320x230 RGBA8 (PostTexture) + 160x115 FrameBuffer fallback ----

    void Render()
    {
        if (_rgba is not null)
        {
            RenderRgba(_rgba);
            _rgba.Commit();
        }
        else
        {
            RenderFallback(_fb);
            _fb.Commit();
        }
    }

    void RenderRgba(RgbaBuffer g)
    {
        g.Clear(14, 12, 16);
        if (_mode == Mode.Title) { DrawTitleRgba(g); return; }

        // 1. Left 224x208 map viewport (14x13 tiles)
        int camX = _px - ViewCols / 2;
        int camY = _py - ViewRows / 2;
        bool night = IsNight;
        float rM = night ? 0.56f : 1f, gM = night ? 0.60f : 1f, bM = night ? 0.88f : 1f;
        int campFrame = ((int)(_animTime * 4) & 1) == 0 ? 1 : 2;

        for (int vy = 0; vy < ViewRows; vy++)
        {
            int my = camY + vy;
            for (int vx = 0; vx < ViewCols; vx++)
            {
                int mx = camX + vx;
                int dx = vx * 16, dy = vy * 16;
                if ((uint)mx >= MapW || (uint)my >= MapH || _fog[mx, my] == 0)
                {
                    if (_atlas.Tiles is not null) _atlas.Tiles.Blit(g, 13, 0, dx, dy);
                    else UltimaAtlas.FillRect(g, dx, dy, 16, 16, 10, 10, 14);
                    continue;
                }
                bool vis = _fog[mx, my] == 2;
                float tr = vis ? rM : rM * 0.42f;
                float tg = vis ? gM : gM * 0.42f;
                float tb = vis ? bM : bM * 0.48f;

                if (_atlas.Tiles is not null)
                {
                    _atlas.Tiles.Blit(g, _tiles[mx, my], 0, dx, dy, tr, tg, tb);
                    var p = _poi[mx, my];
                    if (p != PoiKind.None)
                    {
                        int pCol = p switch
                        {
                            PoiKind.Campfire  => campFrame,
                            PoiKind.CampSpent => 0,
                            PoiKind.Chest     => 5,
                            PoiKind.ChestOpen => 6,
                            PoiKind.Lab       => 4,
                            PoiKind.Merchant  => 7,
                            PoiKind.Forge     => 8,
                            PoiKind.Shrine      => 9,
                            PoiKind.Watchtower  => 12,
                            PoiKind.CursedAltar => 13,
                            PoiKind.BossSigil   => 14,
                            _                 => -1,
                        };
                        if (pCol >= 0) _atlas.Tiles.Blit(g, pCol, 1, dx, dy, vis ? 1f : 0.45f, vis ? 1f : 0.45f, vis ? 1f : 0.52f);
                    }
                }
                else
                {
                    byte v = (byte)(vis ? 70 : 30);
                    UltimaAtlas.FillRect(g, dx, dy, 16, 16, v, (byte)(v - 10), (byte)(v - 15));
                }
            }
        }

        // Visible enemies
        foreach (var e in _enemies)
        {
            if (!e.Alive) continue;
            if (_fog[e.X, e.Y] != 2) continue;
            int vx = e.X - camX, vy = e.Y - camY;
            if ((uint)vx >= ViewCols || (uint)vy >= ViewRows) continue;
            if (_atlas.Actors is not null) _atlas.Actors.Blit(g, e.Def.ActorCol, e.Def.ActorRow, vx * 16, vy * 16, rM, gM, bM);
            else UltimaAtlas.FillRect(g, vx * 16 + 3, vy * 16 + 3, 10, 10, 210, 60, 50);
        }

        // Hero at center (7, 6)
        int hx = (ViewCols / 2) * 16, hy = (ViewRows / 2) * 16;
        if (_atlas.Actors is not null) _atlas.Actors.Blit(g, _heroClass, 0, hx, hy);
        else UltimaAtlas.FillRect(g, hx + 2, hy + 2, 12, 12, 240, 210, 90);

        // 2. Right 96x208 HUD Panel
        DrawHudRgba(g);

        // 3. Bottom 320x22 Ticker Bar (auto-wraps _log1 onto line 2 if long, so dialogue is never cut off)
        UltimaAtlas.FillRect(g, 0, 208, 320, 22, 18, 16, 22);
        UltimaAtlas.FillRect(g, 0, 208, 320, 1, 120, 96, 64);
        var tickLines = new List<string>(2);
        WrapInto(tickLines, _log1, 51);
        if (tickLines.Count >= 2)
        {
            UltimaAtlas.DrawText(g, 4, 211, tickLines[0], 240, 224, 180);
            UltimaAtlas.DrawText(g, 4, 220, tickLines[1], 240, 224, 180);
        }
        else
        {
            UltimaAtlas.DrawText(g, 4, 211, tickLines.Count == 1 ? tickLines[0] : "", 240, 224, 180);
            UltimaAtlas.DrawText(g, 4, 220, Trunc(_log2, 51), 145, 165, 145);
        }

        // 4. Active Modal Overlay
        if (_mode == Mode.Battle && _combat is not null) DrawBattleModalRgba(g, _combat);
        else if (_mode == Mode.Loot && (_lootDraft.Count > 0 || _pendingLoot is not null)) DrawLootModalRgba(g);
        else if (_mode == Mode.Camp)
        {
            var rec = FindAvailableRecipe();
            DrawSimpleModalRgba(g, "CAMPFIRE", [
                "[E] Rest (+35% HP, 1-use)",
                rec is not null ? $"[F] RECIPE: {Trunc(rec.Result.Name, 16)}!" : "[F] Fuse duplicate gear",
                "[WASD/CLK] Back to wasteland",
            ]);
        }
        else if (_mode == Mode.Merchant) DrawMerchantModalRgba(g);
        else if (_mode == Mode.Forge) DrawForgeModalRgba(g);
        else if (_mode == Mode.Inventory) DrawInventoryModalRgba(g);
        else if (_mode == Mode.BossScout) DrawBossScoutModalRgba(g);
        else if (_mode == Mode.Altar) DrawSimpleModalRgba(g, "CURSED ALTAR", ["[E] Offer 35% Max HP ->", "    Edge/Meitou 1-of-3!", "[0/CLK] Walk away"]);
        else if (_mode is Mode.Victory or Mode.Defeat) DrawEndModalRgba(g);
    }

    void DrawTitleRgba(RgbaBuffer g)
    {
        UltimaAtlas.FillRect(g, 0, 0, 320, 230, 16, 12, 18);
        UltimaAtlas.DrawBox(g, 6, 6, 308, 218, 190, 120, 52);
        UltimaAtlas.DrawText(g, 112, 16, "IRON MARCH", 245, 198, 92);
        UltimaAtlas.DrawText(g, 64, 27, "NARKOS WASTELAND ROGUELITE", 160, 150, 140);

        // Preview Mad Cat-Lon, Drifter, and Cyber-Beep 32x32 portraits (unified 16x4 grid)
        if (_atlas.Bosses is not null)
        {
            _atlas.Bosses.Blit(g, 12, 2, 144, 44); // Mad Cat-Lon
            _atlas.Bosses.Blit(g, 0, 0, 74, 44);   // Drifter
            _atlas.Bosses.Blit(g, 6, 3, 214, 44);  // Cyber-Beep cameo!
        }

        string[] origins = ["[1] DRIFTER   Balanced wasteland survivor", "[2] SKELETON  Acid-proof + Repair Kit", "[3] SHEK      High HP & heavy strike", "[4] HIVE PRC  Fast SPD + extra Cats"];
        for (int i = 0; i < 4; i++)
        {
            int y = 92 + i * 20;
            bool sel = i == _heroClass;
            if (sel) UltimaAtlas.FillRect(g, 20, y - 2, 280, 18, 48, 36, 28);
            if (_atlas.Actors is not null) _atlas.Actors.Blit(g, i, 0, 24, y - 1);
            UltimaAtlas.DrawText(g, 46, y + 3, origins[i], sel ? (byte)255 : (byte)195, sel ? (byte)228 : (byte)185, sel ? (byte)130 : (byte)165);
        }

        UltimaAtlas.DrawText(g, 24, 178, $"RUNS: {_meta.RunsPlayed}  WINS: {_meta.RunsWon}  BEST ACT: {_meta.BestAct}  HI: {_meta.BestScore}", 135, 195, 150);
        if (HasSavedRun)
            UltimaAtlas.DrawText(g, 24, 193, "[C] CONTINUE SAVED RUN!   (Auto-saved on Q & Camp)", 110, 245, 155);
        else
            UltimaAtlas.DrawText(g, 24, 193, "Survive 4 Days per Act. Night = +25% Foe ATK.", 185, 170, 140);
        UltimaAtlas.DrawText(g, 36, 208, HasSavedRun ? "[C] CONTINUE  [1-4] NEW RUN  [Z] ZOOM  [Q] QUIT" : "PRESS [1-4] OR [SPACE] TO BEGIN   [Q] QUIT", 245, 220, 120);
    }

    void DrawHudRgba(RgbaBuffer g)
    {
        const int x0 = 224;
        UltimaAtlas.FillRect(g, x0, 0, 96, 208, 22, 18, 24);
        UltimaAtlas.FillRect(g, x0, 0, 1, 208, 120, 96, 64);

        var st = ComputeHeroStats();
        int day = (_actTurn / TurnsPerDay) + 1;
        int rem = Math.Max(0, TurnsPerAct - _actTurn);
        UltimaAtlas.DrawText(g, x0 + 4, 4, $"ACT {_act}  DAY {day}/{DaysPerAct}", 245, 198, 92);
        UltimaAtlas.DrawText(g, x0 + 4, 14, IsNight ? "NIGHT (STALK!)" : "DAYLIGHT", IsNight ? (byte)140 : (byte)230, IsNight ? (byte)160 : (byte)215, IsNight ? (byte)250 : (byte)130);

        // Timeline bar
        UltimaAtlas.FillRect(g, x0 + 4, 24, 88, 6, 40, 34, 44);
        int fill = (int)(88f * _actTurn / TurnsPerAct);
        UltimaAtlas.FillRect(g, x0 + 4, 24, fill, 6, IsNight ? (byte)110 : (byte)215, IsNight ? (byte)120 : (byte)145, IsNight ? (byte)230 : (byte)55);
        UltimaAtlas.DrawText(g, x0 + 4, 33, $"IN {rem}T: {Trunc(_actBoss.Name, 9)}", 235, 110, 90);

        // Hero Stats
        UltimaAtlas.FillRect(g, x0 + 4, 44, 88, 1, 72, 60, 50);
        UltimaAtlas.DrawText(g, x0 + 4, 48, $"HP  {_hp,3}/{st.MaxHp,-3}", 235, 95, 85);
        UltimaAtlas.DrawText(g, x0 + 4, 58, $"ATK {st.Atk,3} ARM {st.Arm,2}", 230, 205, 155);
        UltimaAtlas.DrawText(g, x0 + 4, 68, $"SPD {st.Spd,3} CAT {_cats,3}", 170, 215, 175);

        // Equipment Grid (Weapon + up to 8 Gear slots)
        UltimaAtlas.FillRect(g, x0 + 4, 79, 88, 1, 72, 60, 50);
        UltimaAtlas.DrawText(g, x0 + 4, 83, $"GEAR {_gear.Count}/{_gearSlots} [I]", 210, 195, 145);

        // Slot 0 = Weapon
        DrawItemCell(g, x0 + 6, 94, _weapon, selected: _inspectSlot == 0);
        for (int i = 0; i < _gearSlots && i < 11; i++)
        {
            int slot = i + 1;
            int gx = x0 + 6 + (slot % 4) * 21;
            int gy = 94 + (slot / 4) * 21;
            DrawItemCell(g, gx, gy, i < _gear.Count ? _gear[i] : null, selected: _inspectSlot == slot);
        }

        // Active Synergies
        UltimaAtlas.FillRect(g, x0 + 4, 160, 88, 1, 72, 60, 50);
        UltimaAtlas.DrawText(g, x0 + 4, 164, "SYNERGIES:", 190, 175, 145);
        for (int i = 0; i < Math.Min(3, st.Syns.Count); i++)
        {
            var s = st.Syns[i];
            byte r = s.Tier == 2 ? (byte)250 : (byte)150;
            byte gr = s.Tier == 2 ? (byte)215 : (byte)220;
            byte b = s.Tier == 2 ? (byte)90 : (byte)160;
            UltimaAtlas.DrawText(g, x0 + 4, 175 + i * 10, $"{s.Name}({s.Count})", r, gr, b);
        }
        if (st.Syns.Count == 0)
            UltimaAtlas.DrawText(g, x0 + 4, 176, "Match 2+ tags", 110, 105, 115);
    }

    void DrawItemCell(RgbaBuffer g, int x, int y, UltimaItemInst? it, bool selected = false)
    {
        UltimaAtlas.FillRect(g, x, y, 18, 18, selected ? (byte)55 : (byte)30, selected ? (byte)48 : (byte)26, selected ? (byte)36 : (byte)34);
        if (it is null)
        {
            UltimaAtlas.DrawBox(g, x, y, 18, 18, 56, 50, 62);
            return;
        }
        (byte br, byte bg, byte bb) = selected
            ? ((byte)255, (byte)255, (byte)255)
            : it.Tier switch
            {
                1 => ((byte)130, (byte)125, (byte)115),
                2 => ((byte)95,  (byte)185, (byte)215),
                3 => ((byte)225, (byte)155, (byte)65),
                _ => ((byte)255, (byte)225, (byte)85),
            };
        UltimaAtlas.DrawBox(g, x, y, 18, 18, br, bg, bb);
        if (_atlas.Items is not null) _atlas.Items.Blit(g, it.Def.Col, it.Def.Row, x + 1, y + 1);
    }

    void DrawBattleModalRgba(RgbaBuffer g, CombatState c)
    {
        const int bx = 12, by = 18, bw = 200, bh = 172;
        UltimaAtlas.FillRect(g, bx, by, bw, bh, 18, 14, 22);
        UltimaAtlas.DrawBox(g, bx, by, bw, bh, c.IsActBoss ? (byte)230 : (byte)185, c.IsActBoss ? (byte)80 : (byte)145, 65);
        UltimaAtlas.DrawText(g, bx + 8, by + 6, Trunc(c.IsActBoss ? $"BOSS: {c.Foe.Name}" : c.Foe.Name, 20), 250, 210, 110);
        UltimaAtlas.DrawText(g, bx + bw - 62, by + 6, c.AutoBattle ? "[AUTO ON]" : "[MANUAL] ", c.AutoBattle ? (byte)255 : (byte)130, c.AutoBattle ? (byte)215 : (byte)220, c.AutoBattle ? (byte)85 : (byte)240);

        // Enemy Intent banner (telegraphs next turn so [D] BRACE is tactical!)
        (string intent, byte ir, byte ig, byte ib) = NextEnemyIntent(c);
        UltimaAtlas.DrawText(g, bx + 8, by + 16, Trunc(intent, 30), ir, ig, ib);

        // Hero native 32x32 portrait (left, unified 16x4 grid)
        if (_atlas.Bosses is not null)
            _atlas.Bosses.Blit(g, _heroClass, 0, bx + 20, by + 27, flashWhite: c.HeroFlash > 0);
        else if (_atlas.Actors is not null)
            _atlas.Actors.BlitScaled(g, _heroClass, 0, bx + 20, by + 27, 2, flashWhite: c.HeroFlash > 0);

        // Foe native 32x32 portrait (right, unified 16x4 grid — crisp Bonedog, Beak Thing, all Bosses & Minibosses!)
        if (_atlas.Bosses is not null)
            _atlas.Bosses.Blit(g, c.Foe.ActorCol, c.Foe.ActorRow, bx + bw - 52, by + 27, flipX: true, flashWhite: c.FoeFlash > 0);
        else if (_atlas.Actors is not null)
            _atlas.Actors.BlitScaled(g, c.Foe.ActorCol, c.Foe.ActorRow, bx + bw - 52, by + 27, 2, flipX: true, flashWhite: c.FoeFlash > 0);

        UltimaAtlas.DrawText(g, bx + 92, by + 39, "VS", 230, 100, 80);

        // HP, ARM & live status badges
        DrawBar(g, bx + 10, by + 62, 82, 7, c.HeroHp, c.HeroMaxHp, 215, 65, 60);
        UltimaAtlas.DrawText(g, bx + 10, by + 71, $"HP {c.HeroHp}/{c.HeroMaxHp}", 240, 220, 200);
        UltimaAtlas.DrawText(g, bx + 10, by + 80, $"ARM{c.HeroArm} ATK{c.HeroAtk}", 170, 200, 220);
        DrawStatusBadges(g, bx + 10, by + 89, c.HeroWound, c.HeroAcid, c.HeroStun);

        DrawBar(g, bx + 108, by + 62, 82, 7, c.FoeHp, c.FoeMaxHp, 215, 65, 60);
        UltimaAtlas.DrawText(g, bx + 108, by + 71, $"HP {c.FoeHp}/{c.FoeMaxHp}", 240, 220, 200);
        UltimaAtlas.DrawText(g, bx + 108, by + 80, $"ARM{c.FoeArm} ATK{c.FoeAtk}", 230, 175, 140);
        DrawStatusBadges(g, bx + 108, by + 89, c.FoeWound, c.FoeAcid, c.FoeStun);

        // Combat log (word-wrapped cleanly so dialogue never gets cut off!) + action bar
        UltimaAtlas.FillRect(g, bx + 6, by + 99, bw - 12, 54, 12, 10, 16);
        int ly = by + 101;
        var wrapped = new List<string>(8);
        foreach (var entry in c.Log) WrapInto(wrapped, entry, 30);
        int startLine = Math.Max(0, wrapped.Count - 5);
        for (int i = startLine; i < wrapped.Count && ly <= by + 144; i++, ly += 10)
            UltimaAtlas.DrawText(g, bx + 10, ly, wrapped[i], 215, 220, 195);
        string actBar = c.Resolved
            ? "[SPACE/E/CLICK] CONTINUE"
            : c.IsActBoss
                ? "[E]HIT  [D]BRACE  [A]AUTO"
                : "[E]HIT [D]BRC [A]AUTO [R]FLEE";
        UltimaAtlas.DrawText(g, bx + 8, by + 157, actBar, 245, 225, 135);
    }

    static void WrapInto(List<string> lines, string text, int maxCols)
    {
        if (string.IsNullOrEmpty(text)) return;
        int i = 0;
        while (i < text.Length)
        {
            int rem = text.Length - i;
            if (rem <= maxCols) { lines.Add(text[i..]); break; }
            int cut = text.LastIndexOf(' ', i + maxCols, maxCols);
            if (cut <= i) cut = i + maxCols;
            lines.Add(text[i..cut].TrimEnd());
            i = cut;
            while (i < text.Length && text[i] == ' ') i++;
        }
    }

    static (string Text, byte R, byte G, byte B) NextEnemyIntent(CombatState c)
    {
        if (c.Resolved) return (c.HeroWon ? "VICTORY!" : "DEFEATED!", c.HeroWon ? (byte)130 : (byte)245, c.HeroWon ? (byte)245 : (byte)85, 100);
        if (c.FoeStun) return ("NEXT: STUNNED (SKIPS TURN)", 120, 230, 245);
        int nextR = c.Round + 1;
        return c.Foe.Gimmick switch
        {
            EnemyGimmick.StunSlam when nextR % 3 == 0 => ("NEXT: STUN SLAM! (BRACE [D]!)", 255, 110, 75),
            EnemyGimmick.FastStriker or EnemyGimmick.MartialMaster when nextR % 2 == 0 => ($"NEXT: 2x STRIKE ({c.FoeAtk}x2)!", 250, 185, 80),
            EnemyGimmick.CatLonFury => ($"NEXT: FURY STRIKE ({c.FoeAtk + 2} ATK)", 255, 100, 90),
            EnemyGimmick.CrimsonSwarm => ($"NEXT: SWARM ({c.FoeAtk} +WND/ACD)", 240, 120, 135),
            _ => ($"NEXT: ATTACK ({c.FoeAtk} ATK)", 215, 195, 165),
        };
    }

    static void DrawStatusBadges(RgbaBuffer g, int x, int y, int wnd, int acd, bool stun)
    {
        int cx = x;
        if (wnd > 0) { UltimaAtlas.DrawText(g, cx, y, $"W{wnd}", 245, 95, 85); cx += 22; }
        if (acd > 0) { UltimaAtlas.DrawText(g, cx, y, $"A{acd}", 145, 235, 90); cx += 22; }
        if (stun)    { UltimaAtlas.DrawText(g, cx, y, "STN", 250, 225, 85); }
    }

    void DrawLootModalRgba(RgbaBuffer g)
    {
        if (_lootDraft.Count > 0)
        {
            const int bx = 10, by = 18, bw = 204, bh = 172;
            UltimaAtlas.FillRect(g, bx, by, bw, bh, 18, 15, 24);
            UltimaAtlas.DrawBox(g, bx, by, bw, bh, 240, 195, 85);
            UltimaAtlas.DrawText(g, bx + 8, by + 6, "PICK 1 OF 3 ITEMS:", 245, 215, 105);
            for (int i = 0; i < _lootDraft.Count; i++)
            {
                var it = _lootDraft[i];
                int y = by + 24 + i * 40;
                UltimaAtlas.FillRect(g, bx + 6, y - 2, bw - 12, 36, 28, 24, 36);
                DrawItemCell(g, bx + 8, y + 6, it);
                UltimaAtlas.DrawText(g, bx + 30, y, $"[{i + 1}] {Trunc(it.DisplayName, 23)}", 245, 235, 200);
                UltimaAtlas.DrawText(g, bx + 30, y + 10, $"HP+{it.Hp} ATK+{it.Atk} ARM+{it.Arm} SPD+{it.Spd}", 160, 220, 175);
                UltimaAtlas.DrawText(g, bx + 30, y + 20, Trunc(it.Def.Desc, 26), 210, 185, 145);
            }
            UltimaAtlas.DrawText(g, bx + 8, by + 152, "[1-3/CLK] PICK    [0] SCRAP ALL", 225, 210, 140);
            return;
        }
        var lit = _pendingLoot!;
        const int sbx = 14, sby = 36, sbw = 196, sbh = 128;
        UltimaAtlas.FillRect(g, sbx, sby, sbw, sbh, 20, 16, 26);
        UltimaAtlas.DrawBox(g, sbx, sby, sbw, sbh, 235, 195, 85);
        UltimaAtlas.DrawText(g, sbx + 8, sby + 8, "GEAR FULL - SWAP OR SCRAP", 245, 210, 95);
        DrawItemCell(g, sbx + 10, sby + 24, lit);
        UltimaAtlas.DrawText(g, sbx + 34, sby + 24, Trunc(lit.DisplayName, 25), 245, 235, 210);
        UltimaAtlas.DrawText(g, sbx + 34, sby + 35, $"HP+{lit.Hp} ATK+{lit.Atk} ARM+{lit.Arm} SPD+{lit.Spd}", 165, 215, 175);
        UltimaAtlas.DrawText(g, sbx + 10, sby + 50, Trunc(lit.Def.Desc, 30), 220, 195, 150);
        UltimaAtlas.DrawText(g, sbx + 10, sby + 64, $"TAGS: {Trunc(lit.Def.Tags.ToString(), 24)}", 150, 185, 225);
        UltimaAtlas.DrawText(g, sbx + 10, sby + 88, "[E] Auto-Fuse (if duplicate)", 245, 230, 140);
        UltimaAtlas.DrawText(g, sbx + 10, sby + 100, "[1-8/CLK HUD] Swap gear slot", 200, 200, 200);
        UltimaAtlas.DrawText(g, sbx + 10, sby + 112, $"[0] Scrap (+{lit.ScrapValue} Cats)", 175, 160, 145);
    }

    void DrawBossScoutModalRgba(RgbaBuffer g)
    {
        const int bx = 10, by = 22, bw = 204, bh = 162;
        UltimaAtlas.FillRect(g, bx, by, bw, bh, 20, 14, 22);
        UltimaAtlas.DrawBox(g, bx, by, bw, bh, 235, 90, 75);
        UltimaAtlas.DrawText(g, bx + 8, by + 8, $"ACT {_act} BOSS SCOUT", 245, 125, 100);
        if (_atlas.Bosses is not null)
            _atlas.Bosses.Blit(g, _actBoss.ActorCol, _actBoss.ActorRow, bx + 12, by + 24);
        else if (_atlas.Actors is not null)
            _atlas.Actors.BlitScaled(g, _actBoss.ActorCol, _actBoss.ActorRow, bx + 12, by + 24, 2);

        UltimaAtlas.DrawText(g, bx + 52, by + 26, Trunc(_actBoss.Name, 22), 255, 220, 120);
        UltimaAtlas.DrawText(g, bx + 52, by + 38, $"HP {_actBoss.MaxHp}  ATK {_actBoss.Atk}", 235, 150, 130);
        UltimaAtlas.DrawText(g, bx + 52, by + 49, $"ARM {_actBoss.Arm}  SPD {_actBoss.Spd}", 175, 205, 225);
        UltimaAtlas.DrawText(g, bx + 10, by + 68, Trunc($"\"{_actBoss.Taunt}\"", 31), 215, 195, 170);
        UltimaAtlas.DrawText(g, bx + 10, by + 86, Trunc(UltimaData.GimmickSummary(_actBoss.Gimmick), 31), 245, 185, 110);
        UltimaAtlas.DrawText(g, bx + 10, by + 106, Trunc(UltimaData.CounterTip(_actBoss.Gimmick), 31), 130, 235, 165);
        UltimaAtlas.DrawText(g, bx + 10, by + 128, $"Arrives in {Math.Max(0, TurnsPerAct - _actTurn)} turns!", 230, 165, 140);
        UltimaAtlas.DrawText(g, bx + 10, by + 146, "[B/E/CLICK] CLOSE", 220, 220, 160);
    }

    void DrawMerchantModalRgba(RgbaBuffer g)
    {
        const int bx = 14, by = 32, bw = 196, bh = 136;
        UltimaAtlas.FillRect(g, bx, by, bw, bh, 20, 16, 26);
        UltimaAtlas.DrawBox(g, bx, by, bw, bh, 120, 195, 140);
        UltimaAtlas.DrawText(g, bx + 8, by + 8, $"MERCHANT (CATS: {_cats})", 160, 235, 160);
        for (int i = 0; i < _shopStock.Count; i++)
        {
            var it = _shopStock[i];
            int y = by + 26 + i * 30;
            DrawItemCell(g, bx + 8, y, it);
            UltimaAtlas.DrawText(g, bx + 30, y, $"[{i + 1}] {Trunc(it.Def.Name, 14)} {it.Def.Cost}c", 240, 230, 190);
            UltimaAtlas.DrawText(g, bx + 30, y + 10, Trunc(it.Def.Desc, 26), 170, 170, 160);
        }
        UltimaAtlas.DrawText(g, bx + 10, by + 120, "[1-3] Buy   [0/E] Leave", 215, 215, 155);
    }

    void DrawForgeModalRgba(RgbaBuffer g)
    {
        const int bx = 14, by = 26, bw = 196, bh = 152;
        UltimaAtlas.FillRect(g, bx, by, bw, bh, 22, 16, 18);
        UltimaAtlas.DrawBox(g, bx, by, bw, bh, 235, 130, 60);
        UltimaAtlas.DrawText(g, bx + 8, by + 8, $"FORGE (CATS: {_cats})", 245, 165, 85);
        int row = 0;
        foreach (var it in AllEquipped().Take(8))
        {
            int y = by + 24 + row * 14;
            string cost = it.Tier >= 4 ? "MAX" : $"{20 * it.Tier}c";
            UltimaAtlas.DrawText(g, bx + 8, y, $"[{row + 1}] {Trunc(it.DisplayName, 19)} {cost}", 230, 220, 200);
            row++;
        }
        UltimaAtlas.DrawText(g, bx + 8, by + 138, "[1-8] Upgrade  [0/E] Leave", 215, 215, 155);
    }

    void DrawInventoryModalRgba(RgbaBuffer g)
    {
        const int bx = 10, by = 16, bw = 204, bh = 178;
        UltimaAtlas.FillRect(g, bx, by, bw, bh, 18, 15, 24);
        UltimaAtlas.DrawBox(g, bx, by, bw, bh, 175, 195, 235);
        UltimaAtlas.DrawText(g, bx + 8, by + 6, $"INVENTORY ({_gear.Count}/{_gearSlots} GEAR)", 245, 215, 110);

        int idx = 0;
        UltimaItemInst? selItem = null;
        foreach (var it in AllEquipped().Take(9))
        {
            int y = by + 18 + idx * 12;
            bool sel = idx == _inspectSlot;
            if (sel) { UltimaAtlas.FillRect(g, bx + 4, y - 1, bw - 8, 11, 46, 42, 62); selItem = it; }
            string tag = idx == 0 ? "WPN" : $"G{idx} ";
            UltimaAtlas.DrawText(g, bx + 6, y, $"[{idx + 1}]{tag} {Trunc(it.DisplayName, 22)}", sel ? (byte)255 : (byte)215, sel ? (byte)235 : (byte)210, sel ? (byte)140 : (byte)195);
            idx++;
        }

        // Selected item details card
        UltimaAtlas.FillRect(g, bx + 6, by + 128, bw - 12, 32, 12, 10, 18);
        if (selItem is not null)
        {
            UltimaAtlas.DrawText(g, bx + 10, by + 131, $"HP+{selItem.Hp} ATK+{selItem.Atk} ARM+{selItem.Arm} SPD+{selItem.Spd}", 165, 225, 175);
            UltimaAtlas.DrawText(g, bx + 10, by + 141, Trunc(selItem.Def.Desc, 30), 235, 210, 155);
            UltimaAtlas.DrawText(g, bx + 10, by + 150, Trunc($"Tags: {selItem.Def.Tags}", 30), 150, 185, 230);
        }
        UltimaAtlas.DrawText(g, bx + 8, by + 164, "[X] SCRAP GEAR", 230, 120, 100);
        UltimaAtlas.DrawText(g, bx + 120, by + 164, "[I/CLK] CLOSE", 190, 225, 175);
    }

    void DrawSimpleModalRgba(RgbaBuffer g, string title, string[] lines)
    {
        const int bx = 22, by = 56, bw = 180, bh = 82;
        UltimaAtlas.FillRect(g, bx, by, bw, bh, 22, 16, 20);
        UltimaAtlas.DrawBox(g, bx, by, bw, bh, 235, 155, 65);
        UltimaAtlas.DrawText(g, bx + 10, by + 10, title, 245, 195, 95);
        for (int i = 0; i < lines.Length; i++)
            UltimaAtlas.DrawText(g, bx + 10, by + 28 + i * 14, lines[i], 225, 220, 205);
    }

    void DrawEndModalRgba(RgbaBuffer g)
    {
        bool win = _mode == Mode.Victory;
        const int bx = 20, by = 48, bw = 184, bh = 96;
        UltimaAtlas.FillRect(g, bx, by, bw, bh, 18, 14, 22);
        UltimaAtlas.DrawBox(g, bx, by, bw, bh, win ? (byte)245 : (byte)215, win ? (byte)205 : (byte)65, 65);
        UltimaAtlas.DrawText(g, bx + 16, by + 14, win ? "ASHLANDS CONQUERED!" : "YOU HAVE FALLEN", win ? (byte)255 : (byte)245, win ? (byte)220 : (byte)95, 90);
        UltimaAtlas.DrawText(g, bx + 16, by + 34, $"ACT REACHED: {_act}/5", 225, 220, 200);
        UltimaAtlas.DrawText(g, bx + 16, by + 48, $"SCORE: {_score}", 240, 210, 120);
        UltimaAtlas.DrawText(g, bx + 16, by + 72, "[R] NEW RUN    [Q] QUIT", 170, 225, 175);
    }

    static void DrawBar(RgbaBuffer g, int x, int y, int w, int h, int val, int max, byte r, byte gr, byte b)
    {
        UltimaAtlas.FillRect(g, x, y, w, h, 38, 30, 36);
        int fw = max > 0 ? Math.Clamp((int)((long)w * val / max), 0, w) : 0;
        if (fw > 0) UltimaAtlas.FillRect(g, x, y, fw, h, r, gr, b);
    }

    static string Trunc(string s, int max) => s.Length <= max ? s : s[..max];

    // ---- 160x115 Monochrome Phosphor Fallback (Meitou 0.26.2 / 0.27.0) ----

    void RenderFallback(FrameBuffer fb)
    {
        fb.Clear(0);
        int camX = _px - 9, camY = _py - 6;
        for (int vy = 0; vy < 13; vy++)
        {
            int my = camY + vy;
            for (int vx = 0; vx < 19; vx++)
            {
                int mx = camX + vx;
                if ((uint)mx >= MapW || (uint)my >= MapH || _fog[mx, my] == 0) continue;
                byte shade = _solid[mx, my] ? (byte)11 : _poi[mx, my] != PoiKind.None ? (byte)14 : (byte)(_fog[mx, my] == 2 ? 4 : 2);
                for (int py = 0; py < 7; py++)
                    for (int px = 0; px < 7; px++)
                        fb[4 + vx * 8 + px, 4 + vy * 8 + py] = shade;
            }
        }
        // Enemies + Hero
        foreach (var e in _enemies)
        {
            if (!e.Alive || _fog[e.X, e.Y] != 2) continue;
            int vx = e.X - camX, vy = e.Y - camY;
            if ((uint)vx < 19 && (uint)vy < 13)
                for (int py = 1; py < 6; py++)
                    for (int px = 1; px < 6; px++)
                        fb[4 + vx * 8 + px, 4 + vy * 8 + py] = 13;
        }
        for (int py = 1; py < 6; py++)
            for (int px = 1; px < 6; px++)
                fb[4 + 9 * 8 + px, 4 + 6 * 8 + py] = 15;
    }
}
