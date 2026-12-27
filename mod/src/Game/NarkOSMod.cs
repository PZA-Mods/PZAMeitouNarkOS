// PZA's NarkOS for Meitou. Author: PZA. Licence: GPLv3 or later.
// The code mod's entry (meitou.json "entry"): an outpost computer on Meitou's bundled Lua runtime. The terminal is drawn by one post pass in the Picture
// stage (Meitou 0.24.1 and newer: the CRT, its boot and its text, CrtShader); an older Meitou gets the same screen as plain text rows in the
// keyboard window (the flat screen). Typing goes through a small PZA window's text box, so the game's keys stand down while you type.
// Opened by the NARKOS button or F10 > Mods; no hotkey (every safe Shift letter is taken by PZA's other mods: docs/design.md section 8).
using System.Diagnostics;
using System.Numerics;
using System.Reflection;
using System.Runtime.CompilerServices;
using Meitou.Localisation;
using Meitou.Modding;
using Meitou.Simulation;
using PZA.Moonscript;
using PZA.Moonscript.Bridge;
using PZA.NarkOS.Core;

namespace PZA.NarkOS.Meitou;

public sealed class NarkOSMod : IMod
{
    static Action<string> s_log = _ => { };
    public static void Log(string line) => s_log(line);

    public static NarkSettings Settings { get; } = new();
    static ModSettingsGroup? s_group;
    static ModContext? s_context;
    public static string Version { get; private set; } = "?";
    public static Terminal Term { get; private set; } = null!;
    public static bool Crt { get; private set; }
    /// <summary>The 'strike' console: the map and others set a target through Strike.SetTarget.</summary>
    public static LaunchControl? Strike { get; private set; }

    static readonly Screen s_screen = new();
    static readonly TapePlayer s_tape = new();
    static object? s_tapeSoundHandle;
    static string? s_pendingDeskCmd;
    static readonly float[] s_packed = new float[Screen.PackedFloats];
    static readonly object s_lock = new();
    static readonly Vector4[] s_text = new Vector4[Screen.PackedVec4];
    static readonly float[] s_picPacked = new float[Picture.PackedFloats];
    static readonly Vector4[] s_pic = new Vector4[Picture.PackedVec4];
    static Picture? s_picFor;          // the picture s_pic holds
    static FrameBuffer? s_fbFor;       // the framebuffer s_pic holds
    static int s_fbSerial = -1;
    static RgbaBuffer? s_rgbaFor;      // high-res PostTexture RGBA8 framebuffer (Meitou 0.27.1+)
    static int s_rgbaSerial = -1;
    static bool s_rgbaColor = true;
    static int s_picMode;              // 0 none, 1 picture, 2 mono FB, 3 color FB, 4 live CCTV, 5 PostTexture RGBA8
    static int s_cctvGrade;
    static float s_cctvStatic;
    static bool s_largeScreen;

    delegate void SetPixelsDel(ReadOnlySpan<byte> data);
    static bool? s_hasPostTex;
    static MethodInfo? s_bindMethod;
    static object? s_postTex;
    static SetPixelsDel? s_setPixels;
    static int s_postTexW, s_postTexH;
    static int s_picSerial, s_picSetSerial = -1;
    public static long PicSets;
    static Core.Tube s_tube;
    static bool s_powered;
    static object? s_pass;
    static readonly Stopwatch s_watch = Stopwatch.StartNew();
    static double s_lastSeconds;
    static long s_lastTick = -1;
    public static long WorldTick;   // ClockSystem writes it every tick
    public static long Frames, Packs;
    // test only: the headless harness sets PZA_NARKOS_DEMO to a file path (its channel has no key presses); the demo starts when that file
    // appears (the harness writes it with `go` after pausing the game, so a film-clock clip starts at its first tick)
    static string? s_demoFile = Environment.GetEnvironmentVariable("PZA_NARKOS_DEMO") is { Length: > 3 } f ? f : null;
    static long s_demoLook;
    static bool s_useWhenBuilt;
    static int s_typeTestStep, s_typeTestWait;

    static int s_worldFlag;

    /// <summary>A new world began (ClockSystem): the next frame closes an open game.</summary>
    public static void WorldStarted() => Interlocked.Exchange(ref s_worldFlag, 1);

    [MethodImpl(MethodImplOptions.NoInlining)]
    static void AskPlace(Vector3? spot = null)
    {
        if (NetLink.Remote)   // the headless test on a joined player: the same command the debug row sends
        {
            if (NetLink.Registered && s_context is { } c) c.Enqueue(new NarkPlace(spot ?? (LabProbe.Hero is { } h ? h.Pos : default), 2) { Tick = c.Tick });
            return;
        }
        var sel = HostAccess.SelectedCharacters().ToArray();
        TerminalSystem.Ask((w, t) => t.PlaceForTest(w, default, sel, 2));
    }

    /// <summary>A spot Shift+clicked on the CRT map: onto the clipboard and into 'strike' as its target (launching still takes 'strike launch'
    /// and 'strike confirm'). The map's banner words.</summary>
    static string TakeSpot(System.Numerics.Vector2 at)
    {
        string text = MapPick.Format(at);
        bool copied = false;
        try { copied = HostAccess.Copy(text); }
        catch (Exception e) when (e is not OutOfMemoryException) { Log("map: clipboard failed (" + e.GetType().Name + ")"); }
        bool aimed = !NetLink.Remote && Strike?.SetTarget(at.X, at.Y) == true;
        string where = Strike?.Where(at.X, at.Y) ?? "";
        Log($"map: Shift+click {text} ({where}){(copied ? ", copied" : ", not copied")}{(aimed ? ", strike target set" : "")}");
        Term.Shell.Out.Add($"map: {text} ({where}){(aimed ? " is the strike target" : "")}", Ink.Bright);
        Term.Cue("beep");
        return $" {text}{(copied ? " COPIED" : "")}{(aimed ? " + STRIKE TARGET" : "")}";
    }

    /// <summary>A joined player's breach goes to the server, which pays it once per lab; the line to print.</summary>
    public static string SendBreach(string labId, string terminalSite)
    {
        if (!NetLink.Registered || s_context is not { } c) return "Hack rewards are single player (not paid in a joined game).";
        c.Enqueue(new NarkBreach(labId, terminalSite) { Tick = c.Tick });
        Log($"multiplayer: breach of {labId} sent to the server");
        return "Breach data sent: the server delivers it to your squad (once per lab).";
    }

    /// <summary>Queue a NarkoNet chat (kind=0) or MP mail (kind=1) packet to the multiplayer host.</summary>
    public static void SendNarkoNet(byte kind, string target, string from, string text)
    {
        if (!NetLink.Registered || s_context is not { } c) return;
        c.Enqueue(new NarkNetSend(kind, target, from, text) { Tick = c.Tick });
    }

    /// <summary>A row that reads the server's lists: in a joined game with nothing from the server it says why instead of "none".</summary>
    static IEnumerable<Line> Served(Func<IEnumerable<Line>> run) => NetLink.Waiting ? [new(NetLink.WaitingText, Ink.Inverse)]
        : NetRules.SwitchedOff ? [new("NarkOS's world features are switched off in this world ('narkos on').", Ink.Inverse)] : run();

    /// <summary>The casino computer's stool (TerminalSystem.StoolAsk, set on the serial step): sitting down boots the house terminal, standing
    /// up switches it off (only when the house terminal is the one on).</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    static void TakeStoolAsk()
    {
        var ask = Interlocked.Exchange(ref TerminalSystem.StoolAsk, null);
        if (ask is TerminalView v) UseTerminal(v);
        else if (ReferenceEquals(ask, TerminalSystem.Off) && Term.Shell.Host == TerminalSystem.CasinoName && Term.Power is not Power.Off) Term.PowerOff();
    }

    /// <summary>The test path: switch on the first finished terminal, as its right-click row would (false until one is built).</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    static bool UseFirstTerminal()
    {
        if (TerminalSystem.View.Count == 0) return false;
        UseTerminal(TerminalSystem.View[0]);
        return true;
    }

    public void Initialize(ModContext context)
    {
        s_log = context.Log;
        s_context = context;
        Version = typeof(NarkOSMod).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "?";
        int plus = Version.IndexOf('+');
        if (plus >= 0) Version = Version[..plus];

        s_group = context.AddSettings(Settings);
        foreach (var l in NarkSettingsStore.Keep(s_group, context.Folder, Log)) Log(l);
        foreach (var line in Strings.Text.Init(context.Folder, Loc.Language?.Code ?? "en", "auto", "lang/meitou.{code}.txt")) Log(line);

        var host = new LocalScriptHost(Version, Log);
        NarkOrgBridge.Attach(context, Log);
        var shell = new Shell(Flavour(), Strings.Core);
        var models = MeshFiles.Load(context.Folder, Log);
        Log($"models: {models.Count} loaded from models\\");
        LabProbe.Init(context, Log);
        shell.Add(new ShellProgram("scan", "Scan for nearby Second Empire Ancient Labs / Ruins", _ => Served(() => LabProbe.RunScan(Flavour(), Cores))));
        shell.Add(new ShellProgram("ping", "Ping a scanned Ancient Lab ('ping 1', Science check)", args => Served(() => LabProbe.RunPing(Flavour(), Cores, args))));
        shell.Add(new ShellProgram("probe", "Probe a decoded lab's guard presence ('probe 1', Science)", args => Served(() => LabProbe.RunProbe(Flavour(), Cores, args))));
        shell.Add(new ShellProgram("logs", "Read Second Empire archive logs from a decoded lab ('logs 1')", args => LabProbe.RunLogs(Flavour(), args)));
        shell.Add(new ShellProgram("gate", "Remote outpost gate control ('gate [status|open|close|lock]')", args => Served(() => BaseControl.RunGate(s_context, args))));
        shell.Add(new ShellProgram("alerts", "Perimeter sensor radar for approaching groups / raids", _ => Served(() => BaseControl.RunAlerts(Cores))));
        shell.Add(new ShellProgram("hack", "Breach a pinged Ancient Lab ('hack 1', timed 3D ICE)", args => Served(() => LabProbe.RunHackError(Flavour(), Cores, args)))
        {
            Session = args => LabProbe.OpenHackSession(Flavour(), Cores, args, shell),
        });
        Strike = new LaunchControl(new MissileLink(), () => LabProbe.MapSites) { Log = Log };
        shell.Add(new ShellProgram("strike", "Ballistic missile launch control ('strike help'; needs a silo)", args => NetLink.Remote ? [new(NetLink.NotAvailable, Ink.Inverse)] : Strike.Run(args)));
        var link = new DroneLink();
        var drone = new DroneConsole(link, () => LabProbe.MapSites, () => HostAccess.ReadCamera(out var at, out _, out _, out _) ? at : null) { Log = Log };
        shell.Add(new ShellProgram("drone", "Loitering drone control ('drone help'; needs PZA's Stobe's Foundry)",
            args => NetLink.Remote ? [new(NetLink.NotAvailable, Ink.Inverse)] : drone.Run(args))
        {
            Session = args => !NetLink.Remote && args.Count == 1 && args[0].Equals("feed", StringComparison.OrdinalIgnoreCase)
                && link.HasPose && link.Pose(out _, out _, out _) ? new DroneSession(link) : null,
        });
        shell.Add(new ShellProgram("cam", "Live CCTV security camera feeds (requires built cameras)", _ => Served(() =>
            [new("NO SECURITY CAMERAS DETECTED.", Ink.Inverse),
             new("Build NarkOS Security Cameras (TECH menu) on gate, wall or building light mounts.", Ink.Dim)]))
        {
            Session = _ => TerminalSystem.Cameras.Count > 0 ? new CctvSession(LabProbe.AnchorXz, TerminalSystem.View) : null,
        });
        shell.Add(new ShellProgram("wrist", "Show wireless NarkOS Wrist Unit uplinks on your squad", _ => Served(RunWristStatus)));
        shell.Add(new ShellProgram("whoami", "Show operator clearance tier & mounted hardware tokens", _ => LoreArchive.RunWhoAmI(CurrentAuth())));
        shell.Add(new ShellProgram("archive", "World's End & Second Empire archive ('archive <id|tokens>')", args => LoreArchive.RunArchive(CurrentAuth(), args)));
        shell.Add(new ShellProgram("mail", "Outpost wire messaging & dead-drop relay ('mail read|send')", args => LabProbe.RunMail(CurrentAuth(), args)));
        shell.Add(new ShellProgram("chat", "NarkoNet outpost IRC/radio chat ('chat <msg>|join|channels')", args => LabProbe.RunNarkoNet(CurrentAuth(), args)));
        shell.Add(new ShellProgram("narkonet", "Alias for 'chat' (NarkoNet multiplayer IRC relay)", args => LabProbe.RunNarkoNet(CurrentAuth(), args)));
        shell.Add(new ShellProgram("irc", "Alias for 'chat' (NarkoNet multiplayer IRC relay)", args => LabProbe.RunNarkoNet(CurrentAuth(), args)));
        shell.Add(new ShellProgram("catwire", "CATWIRE.EXE NarkoNet cat-transfer clearinghouse ('catwire wire <to> <cats>')", args => LabProbe.RunCatWire(CurrentAuth(), args)));
        shell.Add(new ShellProgram("wire", "Alias for 'catwire' (CATWIRE.EXE clearinghouse)", args => LabProbe.RunCatWire(CurrentAuth(), args)));
        shell.Add(new ShellProgram("bank", "Alias for 'catwire' (CATWIRE.EXE clearinghouse)", args => LabProbe.RunCatWire(CurrentAuth(), args)));
        shell.Add(new ShellProgram("plc", "Outpost Redstone automation ('plc preset defense' / 'plc add ...')", args => LabProbe.RunPlc(args)));
        shell.Add(new ShellProgram("pwd", "Print current virtual filesystem directory", _ => LabProbe.RunPwd()));
        shell.Add(new ShellProgram("cd", "Change virtual filesystem directory (/home, /etc, /var/log, /dev)", args => LabProbe.RunCd(args)));
        shell.Add(new ShellProgram("dir", "List virtual filesystem directory contents", args => LabProbe.RunDir(args)));
        shell.Add(new ShellProgram("cat", "Read a file or virtual device ('cat /dev/gates', 'cat readme.txt')", args => LabProbe.RunCat(CurrentAuth(), shell.Host, args)));
        shell.Add(new ShellProgram("write", "Write a text file under /home ('write notes.txt ...')", args => LabProbe.RunWrite(args)));
        shell.Add(new ShellProgram("rm", "Delete a user file under /home", args => LabProbe.RunRm(args)));
        IShellSession? OpenTape(IReadOnlyList<string> args)
        {
            if (args.Count == 0) return null;
            var j = TapePlayer.Find(args[0]);
            var auth = CurrentAuth();
            if (j is null || j.MinTier > auth.Tier) return null;
            bool direct = j.PreferredToken is not null && auth.HasToken(j.PreferredToken);
            return new TapeSession(s_tape, j, direct, PlayTapeClip, StopTapeClip);
        }
        shell.Add(new ShellProgram("play", "Holotape audio journal deck ('play [finch|iyo|catlon|stop]')", args => s_tape.RunCommand(CurrentAuth(), args)) { Session = OpenTape });
        shell.Add(new ShellProgram("tape", "Alias for 'play' (holotape audio journal deck)", args => s_tape.RunCommand(CurrentAuth(), args)) { Session = OpenTape });
        shell.Add(new ShellProgram("foundry", "Launch Stobe's Foundry (FOUNDRY.EXE) window", _ => RunFoundryExe()));
        IShellSession OpenDesk()
        {
            static bool Has(string type, string asm) => ApiReader.FindLoaded(type, asm) is not null;
            var dl = ApiReader.Targets["dustlife"];
            bool hasDust = Has(dl.Type, dl.Assembly);
            bool hasRec = Has("PZA.ServiceRecord.Meitou.ServiceRecordApi", "PZAServiceRecord.Meitou");
            var tiles = DesktopSession.BuildGameTiles(Economy.Present, hasDust, hasRec, FoundryBridge.Present);
            return new DesktopSession(CurrentAuth, cmd => s_pendingDeskCmd = cmd, () => Settings.Glass == Glass.Flat ? 0f : 0.11f, tiles);
        }
        shell.Add(new ShellProgram("desk", "Clickable blue-phosphor app icon desktop launcher", _ => []) { Session = _ => OpenDesk() });
        shell.Add(new ShellProgram("menu", "Alias for 'desk' (clickable app icon launcher)", _ => []) { Session = _ => OpenDesk() });
        shell.Add(new ShellProgram("apps", "Alias for 'desk' (clickable app icon launcher)", _ => []) { Session = _ => OpenDesk() });
        shell.Add(new ShellProgram("ruin", "PSX 3D archive explorer ('ruin demo' auto-tour)", _ => [])
        {
            Session = args => new RuinGame(args.Any(a => a.Equals("demo", StringComparison.OrdinalIgnoreCase))),
        });
        shell.Add(new ShellProgram("view", "3D OBJ viewer ('view <name>' or 'view' to list)", args =>
        {
            if (models.Count == 0) return [new Line("view: no .obj models in models\\", Ink.Dim)];
            if (args.Count == 0)
                return [new Line("models: " + string.Join("  ", models.Keys.OrderBy(k => k, StringComparer.Ordinal)), Ink.Normal),
                        new Line("usage: view <name>", Ink.Dim)];
            return [new Line($"view: unknown model '{args[0]}' (try 'view' to list)", Ink.Inverse)];
        })
        {
            Session = args => args.Count > 0 && models.TryGetValue(args[0], out var m) ? new MeshViewer(m) : null,
        });
        shell.Add(new ShellProgram("doom", "Managed Doom ('doom [wad]'; place .wad in wads\\)", args =>
        {
            string? req = args.Count > 0 ? args[0] : null;
            return [new Line(req is null ? "doom: no .wad found in wads\\" : $"doom: '{req}' not found in wads\\", Ink.Inverse),
                    new Line("drop freedoom1.wad or doom1.wad into mods\\PZANarkOS\\wads\\", Ink.Dim)];
        })
        {
            Session = args => DoomSession.FindWad(context.Folder, args.Count > 0 ? args[0] : null) is { } wad ? new DoomSession(wad) : null,
        });
        var ironMarchAtlas = UltimaAtlas.LoadFromDirectory(context.Folder);
        int holos = TapePlayer.LoadHolograms(context.Folder);
        Log($"tapes: {holos} hologram portrait(s) loaded from tapes\\");
        Log($"ironmarch: sprites {(ironMarchAtlas.Tiles is not null ? "tiles " : "")}{(ironMarchAtlas.Actors is not null ? "actors " : "")}{(ironMarchAtlas.Bosses is not null ? "bosses " : "")}{(ironMarchAtlas.Items is not null ? "items" : "")}".Trim());
        IShellSession OpenIronMarch()
        {
            var meta = new UltimaMeta();
            meta.LoadBytes(NarkSave.Current.Get("ironmarch") ?? NarkSave.Current.Get("ultima"));
            return new UltimaGame(
                ironMarchAtlas,
                meta,
                b => NarkSave.Current.Set("ironmarch", b),
                savedRun: NarkSave.Current.Get("ironmarch.run") ?? NarkSave.Current.Get("ultima.run"),
                saveRun: b => NarkSave.Current.Set("ironmarch.run", b));
        }
        shell.Add(new ShellProgram("ironmarch", "IRON MARCH — Kenshi wasteland survival roguelite", _ => []) { Session = _ => OpenIronMarch() });
        IShellSession OpenTopo(bool warMode = false) => new TopoMapGame(
            getHero: () => LabProbe.Hero is { } h ? new TopoHero(h.Name, h.Pos) : null,
            sampleHeight: HostAccess.SampleHeight,
            getBeacons: () =>
            {
                var all = new List<TopoBeacon>(LabProbe.MapSites);
                foreach (var v in TerminalSystem.View) all.Add(new TopoBeacon(v.Name, new Vector2(v.Position.X, v.Position.Z), TopoKind.Terminal));
                foreach (var p in LabProbe.Players) all.Add(new TopoBeacon("", new Vector2(p.X, p.Z), TopoKind.Squad));
                return all;
            },
            getRoads: () => LabProbe.MapRoads,
            getWar: () => NarkOrgBridge.WarState,
            warMode: warMode,
            getCaravans: Economy.SnapshotCaravans) { Picked = TakeSpot };
        shell.Add(new ShellProgram("map", "3D holographic voxel/mesh terrain map around your live position", _ => []) { Session = _ => OpenTopo(false) });
        shell.Add(new ShellProgram("topo", "Alias for 'map' (3D holographic terrain map)", _ => []) { Session = _ => OpenTopo(false) });
        shell.Add(new ShellProgram("map3d", "3D war map: world terrain with Dustlife faction holds and sieges", _ => []) { Session = _ => OpenTopo(true) });
        IShellSession OpenTacMap() => new TacMapGame(
            getHero: () => LabProbe.Hero is { } h ? new TopoHero(h.Name, h.Pos) : null,
            getBeacons: () =>
            {
                var all = new List<TopoBeacon>(LabProbe.MapSites);
                foreach (var v in TerminalSystem.View) all.Add(new TopoBeacon(v.Name, new Vector2(v.Position.X, v.Position.Z), TopoKind.Terminal));
                return all;
            },
            getRoads: () => LabProbe.MapRoads,
            getUnits: () => LabProbe.SquadUnits,
            getThreats: () => LabProbe.Threats,
            getGameHour: () => LabProbe.GameHour);
        shell.Add(new ShellProgram("tacmap", "2D phosphor tactical war-room radar (squads, threat heatmap, territory, rangefinder)", _ => []) { Session = _ => OpenTacMap() });
        shell.Add(new ShellProgram("radar", "Alias for 'tacmap' (2D phosphor tactical war-room radar)", _ => []) { Session = _ => OpenTacMap() });
        {
            var runner = new ProgramRunner(host, context.Folder, Log, () => Compute.Budget(Cores), () => (ulong)Stopwatch.GetTimestamp(), NarkSave.Current) { Shell = shell };
            int n = 0;
            foreach (var p in runner.Load()) if (shell.Add(p)) n++;
            foreach (var p in ProgramRunner.Backdoors(() => Settings.Build == Build.NarkOS, m => Term.Shell.OpenMenu(m))) shell.Add(p);
            Log($"programs: {n} loaded from programs\\ (built-in Meitou Lua host)");
        }
        shell.Pictures = PictureFiles.Load(context.Folder, Log);
        Log($"pictures: {shell.Pictures.Count} loaded from pictures\\");
        Term = new Terminal(shell, () => BootPlan.Build(Flavour(), Drivers(), Strings.Core, Version, EngineVersion(), Cores));
        Log($"plan: {Term.Boot.Steps} boot steps, shell at {Term.Boot.ShellAt:0.00} s, logo at {Term.Boot.LogoAt:0.00} s");

        context.AddSystem("pza.narkos.clock", _ => new ClockSystem(), SystemAnchor.End);
        try { context.AddFrame(HostAccess.Frame); }   // the host's numbers for sysmon and the maintenance programs
        catch (Exception e) when (e is not OutOfMemoryException) { Log("no AddFrame: sysmon reads only what NarkOS counts itself (" + e.GetType().Name + ")"); }
        try { HostAccess.InstallCameraHook(context); }
        catch (Exception e) when (e is not OutOfMemoryException) { Log("cctv camera hook failed: " + e.GetType().Name); }
        try { CameraSweep.Install(context.Harmony); }
        catch (Exception e) when (e is not OutOfMemoryException) { Log("camera sweep hook failed: " + e.GetType().Name); }

        if (HasTerminalApi()) RegisterTerminal(context);
        else Log("this Meitou has no building menu rows (0.23+): the buildable terminal is off; the NARKOS button still works");

        Crt = HasPostPasses();
        if (Crt) Register(context);
        Log($"{Version} for Meitou, by PZA: {(Crt ? "CRT post pass (Picture stage)" : "flat screen (this Meitou has no post passes)")}, "
            + $"{Settings.Build}, {Settings.Screen} screen, {Settings.Glass} glass");

        context.AddDebugCommand(Strings.T("debug.toggle"), _ => { Toggle(); return Term.Power.ToString(); });
        context.AddDebugCommand(Strings.T("debug.demo"), _ => { Demo(); return "demo"; });

        if (Crt) BezelPanel.Setup(context.Folder);
        if (Crt) MouseOnCrt.Install(context.Harmony);
        context.AddUi(KeysWindow.Extension);
        Log("native UI: registered (CRT input layer, bezel, draggable NARKOS button)");
    }

    /// <summary>The offline check's way in: a terminal and the drawing mode without a game (Initialize does this in play).</summary>
    public static void ForCheck(Terminal term, bool crt)
    {
        Term = term;
        Crt = crt;
    }

    public static void Set(string key, object value) => NarkSettingsStore.Set(s_group, Settings, key, value);

    static Flavour Flavour() => Settings.Build == Build.OkranOS ? Core.Flavour.OkranOS : Core.Flavour.NarkOS;

    static string EngineVersion()
    {
        try { return "Meitou " + (typeof(ModContext).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion?.Split('+')[0] ?? "?"); }
        catch (Exception) { return "Meitou"; }
    }

    /// <summary>The mods the BIOS probes for, found by their public API's type (no references, no dependencies).</summary>
    static List<Driver> Drivers()
    {
        static bool Has(string type, string asm) => ApiReader.FindLoaded(type, asm) is not null;
        var list = new List<Driver> { new("meitou.lua", "lua.host", true) };
        list.Add(new("pza.supplylines", "economy.read", Economy.Present));
        list.Add(new("pza.chronicle", "chronicle.read", Chronicle.Present));
        foreach (var (key, cap, id) in new[] { ("dustlife", "dustlife.read", "pza.dustlife"), ("composer", "composer.read", "pza.composer"), ("twr", "twr.read", "twr") })
        {
            var t = ApiReader.Targets[key];
            list.Add(new(id, cap, Has(t.Type, t.Assembly)));
        }
        list.Add(new("pza.servicerecord", "squad.read", Has("PZA.ServiceRecord.Meitou.ServiceRecordApi", "PZAServiceRecord.Meitou")));
        list.Add(new("pza.stobesfoundry", "flak.read",
            Has("PZA.AirCombat.Meitou.FoundryApi", "PZAAirCombat.Meitou")
            || Has("PZA.AirCombat.Meitou.AirCombatApi", "PZAAirCombat.Meitou")
            || Has("PZA.StobesFoundry.Meitou.FoundryApi", "PZAStobesFoundry.Meitou")));
        return list;
    }

    // the AI Cores of the terminal in use (tracks the active built terminal live, or best built terminal when opened via quick button)
    static int s_cores = 1;
    static string? s_activeSite;
    static readonly HashSet<string> s_knownTokens = new(StringComparer.OrdinalIgnoreCase);
    static bool s_tokensSeeded;
    static double s_relicToastTimer;
    static double s_lastPlcTick;
    public static int Cores => LiveCores();

    static void HandlePlcAction(PlcAction action, string summary)
    {
        Log(summary);
        if (Term.Power == Power.On && Term.Shell.ActiveSession is null)
            Term.Shell.Out.Add(summary, Ink.Bright);
        switch (action)
        {
            case PlcAction.CloseGates:  _ = BaseControl.RunGate(s_context, ["close", "all"]).ToList(); break;
            case PlcAction.OpenGates:   _ = BaseControl.RunGate(s_context, ["open", "all"]).ToList(); break;
            case PlcAction.LockGates:   _ = BaseControl.RunGate(s_context, ["lock", "all"]).ToList(); break;
            case PlcAction.UnlockGates: _ = BaseControl.RunGate(s_context, ["unlock", "all"]).ToList(); break;
            case PlcAction.Alarm:       Play("beep"); break;
        }
    }

    static void PollRelicMountToast(double dt)
    {
        if (s_relicToastTimer > 0)
        {
            s_relicToastTimer = Math.Max(0, s_relicToastTimer - dt);
            if (s_relicToastTimer <= 0 && Term.Shell.Status.StartsWith("MOUNTED:", StringComparison.Ordinal))
                Term.Shell.Status = "";
        }
        if (Term.Power != Power.On) return;
        var auth = CurrentAuth();
        if (!s_tokensSeeded)
        {
            s_knownTokens.Clear();
            foreach (var t in auth.Tokens) s_knownTokens.Add(t);
            s_tokensSeeded = true;
            return;
        }
        string? newest = null;
        foreach (var t in auth.Tokens)
            if (s_knownTokens.Add(t)) newest = t;
        // Remove tokens that were taken back out so re-slotting announces again
        s_knownTokens.RemoveWhere(t => !auth.HasToken(t));
        if (newest is not null)
        {
            string label = LoreArchive.TokenLabel(newest);
            Play("beep");
            Term.Shell.Out.Add($"RELIC BAY: MOUNTED '{label}' -- TIER 2 handshake_brother", Ink.Bright);
            Term.Shell.Status = $"MOUNTED: {label.ToUpperInvariant()} // TIER 2";
            s_relicToastTimer = 6.0;
            Log($"relic mounted: {newest} ({label})");
        }
    }

    /// <summary>Live operator authentication: Skeleton chassis OR slotted/carried Second Empire relics unlock Tier 2 (handshake_brother).</summary>
    public static OperatorAuth CurrentAuth()
    {
        var toks = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var t in LabProbe.OperatorTokens) toks.Add(t);
        var views = TerminalSystem.View;
        if (s_activeSite is { } sid)
        {
            for (int i = 0; i < views.Count; i++)
                if (views[i].Site == sid)
                    foreach (var t in views[i].Tokens) toks.Add(t);
        }
        else
        {
            for (int i = 0; i < views.Count; i++)
                foreach (var t in views[i].Tokens) toks.Add(t);
        }
        return new OperatorAuth(LabProbe.OperatorName, LabProbe.OperatorIsSkeleton, [.. toks.OrderBy(x => x, StringComparer.Ordinal)]);
    }

    static int LiveCores()
    {
        var views = TerminalSystem.View;
        if (s_activeSite is { } sid)
        {
            for (int i = 0; i < views.Count; i++)
                if (views[i].Site == sid) return views[i].Cores;
        }
        int best = s_cores;
        for (int i = 0; i < views.Count; i++)
            if (views[i].Cores > best) best = views[i].Cores;
        return best;
    }

    /// <summary>A built terminal's right-click "Switch on": its name on the prompt, its cores in the boot and the programs' budget.</summary>
    public static void UseTerminal(TerminalView v)
    {
        s_activeSite = v.Site;
        s_cores = v.Cores;
        LabProbe.SetTerminal(v.Site, v.Position);
        Term.Shell.Host = v.Name;
        if (Term.Power is Power.Off or Power.ShuttingDown) PowerOn();
        Log($"terminal {v.Site} '{v.Name}': {v.Cores} AI core(s), {Compute.Ops(v.Cores)}");
    }

    /// <summary>Whether this Meitou has building menu rows and PlaceSites (0.23+), asked by reflection.</summary>
    public static bool HasTerminalApi() =>
        typeof(ModContext).GetMethod("AddUi", BindingFlags.Public | BindingFlags.Instance) is not null
        && typeof(global::Meitou.Game.Ui.MyGuiScreenHost).Assembly.GetType("Meitou.Game.Ui.UiMenuVerb") is not null
        && typeof(World).Assembly.GetType("Meitou.Simulation.Construction.ConstructionSystem")?.GetMethod("PlaceSites") is not null;

    [MethodImpl(MethodImplOptions.NoInlining)]
    static void RegisterTerminal(ModContext context)
    {
        context.AddSystem("pza.narkos.terminals", b => new TerminalSystem(b), SystemAnchor.End);
        context.AddUi(new TerminalMenu());
        Admin.Register(context);
        Log(NetLink.Register(context) ? "multiplayer: registered (a joined player gets terminals, cameras, gates, wrist units; breaches paid by the server)"
            : "multiplayer: this Meitou has no networked mod API; single player only");
        context.AddDebugCommand(Strings.T("debug.place"), c =>
        {
            var at = c.Target;
            var sel = c.Selected.ToArray();
            if (NetLink.Remote)
            {
                if (!NetLink.Registered) return NetLink.NotAvailable;
                c.Enqueue(new NarkPlace(at, 2) { Tick = c.Tick });
                return "asked the server (admins only)";
            }
            TerminalSystem.Ask((w, t) => t.PlaceForTest(w, at, sel, 2));
            return "asked";
        });
        Log("buildable terminal on: record " + TerminalSystem.TerminalRecord + ", AI Core " + TerminalSystem.AiCore);
    }

    static WristWearer? ActiveWristWearer()
    {
        var wearers = TerminalSystem.WristWearers;
        if (wearers.Count == 0) return null;
        try
        {
            foreach (var sel in HostAccess.SelectedCharacters())
                for (int i = 0; i < wearers.Count; i++)
                    if (wearers[i].Slot == sel.Slot) return wearers[i];
        }
        catch (Exception e) when (e is not OutOfMemoryException) { }
        return wearers[0];
    }

    static IEnumerable<Line> RunFoundryExe()
    {
        if (FoundryBridge.ToggleDock())
            return [new("FOUNDRY.EXE launched (Stobe's Foundry dock toggled).", Ink.Bright)];
        return [new("foundry: PZA's Stobe's Foundry is not running.", Ink.Inverse)];
    }

    static IEnumerable<Line> RunWristStatus()
    {
        var wearers = TerminalSystem.WristWearers;
        if (wearers.Count == 0)
            return [new("WRIST UPLINK: no squad member wearing a NarkOS Wrist Unit (Belt slot).", Ink.Dim),
                    new("Craft at Clothing Bench (Old-World Computing) and equip in Belt slot.", Ink.Dim)];
        var outp = new List<Line> { new($"WRIST UPLINK ACTIVE ({wearers.Count} unit(s), linked compute: {Cores} core(s))", Ink.Bright) };
        foreach (var w in wearers)
            outp.Add(new($"  {w.Name,-20}  pos ({w.Position.X:0}, {w.Position.Z:0})  [BELT / LINKED]", Ink.Normal));
        return outp;
    }

    public static void Toggle()
    {
        if (Term.Power is Power.Off or Power.ShuttingDown)
        {
            if (ActiveWristWearer() is { } w)
            {
                // Wireless Wrist Unit uplink: anchor scanner to wearer's live position, link compute to best built terminal (min 1 portable core)
                var best = TerminalSystem.View.OrderByDescending(v => v.Cores).FirstOrDefault();
                s_activeSite = best?.Site;
                s_cores = Math.Max(1, best?.Cores ?? 1);
                LabProbe.SetTerminal(best?.Site, w.Position);
                Term.Shell.Host = "wrist-uplink";
                Log($"wrist uplink: '{w.Name}' at ({w.Position.X:0},{w.Position.Z:0}), {s_cores} AI core(s)");
            }
            PowerOn();
        }
        else Term.PowerOff();
    }

    static void PowerOn()
    {
        Term.Shell.Flavour = Flavour();
        Term.PowerOn();
        KeysWindow.Open();
        KeysWindow.WantFocus();
        Log($"power on: {Settings.Build}, film clock {(Settings.FilmClock ? "on" : "off")}");
    }

    /// <summary>The proof clip and the debug demo: boot, then type the two first programs.</summary>
    public static void Demo()
    {
        PowerOn();
        Term.Demo("ledger", "war");
    }

    /// <summary>Headless-only (PZA_NARKOS_DEMO=type): drives Meitou's live MyGuiScreenHost.TextInput + EditEnter to prove two typed lines run without clicking.</summary>
    static void StepTypeTest()
    {
        if (--s_typeTestWait > 0) return;
        var screens = HostAccess.FaithfulScreens();
        if (screens is null) { Log("TYPE_TEST FAIL: FaithfulScreens not found"); s_typeTestStep = 0; return; }
        switch (s_typeTestStep)
        {
            case 1:
                Log($"TYPE_TEST step1: focus={screens.Focus} hasFocus={screens.HasKeyboardFocus} editing={HostAccess.UiEditing}");
                screens.TextInput('x');
                screens.EditEnter(false);
                s_typeTestStep = 2;
                s_typeTestWait = 4;
                break;
            case 2:
                Log($"TYPE_TEST step2 (after boot skip): power={Term.Power} focus={screens.Focus} editing={HostAccess.UiEditing}");
                foreach (char ch in "echo NARKOS_NATIVE_OK") screens.TextInput(ch);
                screens.EditEnter(false);
                s_typeTestStep = 3;
                s_typeTestWait = 4;
                break;
            case 3:
                Log($"TYPE_TEST step3 (after line 1 Enter, no click): focus={screens.Focus} editing={HostAccess.UiEditing}");
                foreach (char ch in "echo SECOND_LINE_NO_CLICK") screens.TextInput(ch);
                screens.EditEnter(false);
                s_typeTestStep = 4;
                s_typeTestWait = 4;
                break;
            case 4:
                string txt = ScreenText();
                bool ok = txt.Contains("NARKOS_NATIVE_OK") && txt.Contains("SECOND_LINE_NO_CLICK") && screens.HasKeyboardFocus;
                Log($"TYPE_TEST {(ok ? "PASS" : "FAIL")}: focus={screens.Focus} editing={HostAccess.UiEditing}\n{txt}");
                s_typeTestStep = 0;
                break;
        }
    }

    /// <summary>Every frame on the interface thread: advance the terminal, draw and pack its screen, play its sounds.</summary>
    internal static void Frame()
    {
        if (s_demoFile is not null && HostAccess.InGame && Environment.TickCount64 > s_demoLook)
        {
            s_demoLook = Environment.TickCount64 + 250;
            if (File.Exists(s_demoFile))
            {
                string what = File.ReadAllText(s_demoFile).Trim();
                s_demoFile = null;
                s_lastTick = -1;
                if (what.StartsWith("place ", StringComparison.Ordinal) && HasTerminalApi() && LaunchControl.Coordinates(what[6..], out float px, out float pz))
                {
                    AskPlace(new Vector3(px, 0, pz));
                    s_demoFile = Environment.GetEnvironmentVariable("PZA_NARKOS_DEMO");
                    try { File.Delete(s_demoFile!); } catch (Exception) { }
                }
                else if (what == "place" && HasTerminalApi())
                {
                    Log("PZA_NARKOS_DEMO: placing a finished terminal with 2 AI Cores beside the selected character (switch it on with 'go use')");
                    AskPlace();
                    s_demoFile = Environment.GetEnvironmentVariable("PZA_NARKOS_DEMO");   // listen again for 'use'
                    try { File.Delete(s_demoFile!); } catch (Exception) { }
                }
                else if (what == "breach" && NetLink.Remote)
                {
                    if (LabProbe.FirstOpenLab() is { } lab) Log("PZA_NARKOS_DEMO: " + SendBreach(lab, ""));
                    s_demoFile = Environment.GetEnvironmentVariable("PZA_NARKOS_DEMO");
                    try { File.Delete(s_demoFile!); } catch (Exception) { }
                }
                else if (what == "use" && HasTerminalApi())
                {
                    Log("PZA_NARKOS_DEMO: switching on the first finished terminal, as its right-click row does");
                    s_useWhenBuilt = true;
                }
                else if (what == "type")
                {
                    Log("PZA_NARKOS_DEMO: starting live native-UI typing proof (2 lines, no click between)");
                    PowerOn();
                    s_typeTestStep = 1;
                    s_typeTestWait = 4;
                }
                else if (what == "map3d")
                {
                    Log("PZA_NARKOS_DEMO: opening map3d (war layer on at world zoom)");
                    PowerOn();
                    Term.SkipBoot();
                    Term.Shell.Submit("map3d");
                }
                else if (what == "ruin")
                {
                    Log("PZA_NARKOS_DEMO: opening ruin (Second Empire Archive PSX-3D)");
                    PowerOn();
                    Term.SkipBoot();
                    Term.Shell.Submit("ruin");
                }
                else
                {
                    Log("PZA_NARKOS_DEMO: starting the boot demo");
                    Demo();
                }
            }
        }
        if (s_typeTestStep > 0) StepTypeTest();
        if (Interlocked.Exchange(ref s_worldFlag, 0) == 1) { Term.Shell.CloseSession(); Strike?.Reset(); s_tape.Stop(); s_knownTokens.Clear(); s_tokensSeeded = false; s_relicToastTimer = 0; TerminalSystem.ClearAsks(); }
        if (Strike is { } strike)
        {
            strike.Tick(Interlocked.Read(ref WorldTick));
            while (strike.TryNotice(out var line))
            {
                Log(line.Text);
                if (Term.Power == Power.On && Term.Shell.ActiveSession is null) Term.Shell.Out.Add(line.Text, line.Ink);
            }
        }
        if (HasTerminalApi()) { NetLink.Frame(); TakeStoolAsk(); }
        if (s_useWhenBuilt && UseFirstTerminal())
        {
            s_useWhenBuilt = false;
            Term.Demo("ledger", "war");
        }
        double now = s_watch.Elapsed.TotalSeconds;
        double dt = now - s_lastSeconds;
        s_lastSeconds = now;
        if (Settings.FilmClock)
        {
            long tick = Interlocked.Read(ref WorldTick);
            dt = s_lastTick < 0 ? 0 : Math.Max(0, tick - s_lastTick) / 30.0;
            s_lastTick = tick;
        }
        else s_lastTick = -1;
        HostAccess.CountFrame(dt, Interlocked.Read(ref WorldTick));
        s_tape.Advance(dt);
        PollRelicMountToast(dt);
        if (now - s_lastPlcTick >= 1.0)
        {
            s_lastPlcTick = now;
            LabProbe.TickPlc(now, HandlePlcAction);
        }
        if (Interlocked.Exchange(ref s_pendingDeskCmd, null) is { Length: > 0 } deskCmd && Term.Power == Power.On)
        {
            Term.Shell.CloseSession();
            Term.Shell.Submit(deskCmd);
        }
        var before = Term.Power;
        Term.Advance(dt);
        if (before != Power.Off && Term.Power == Power.Off)
        {
            KeysWindow.Close();
            s_knownTokens.Clear();
            s_tokensSeeded = false;
            s_relicToastTimer = 0;
            Log("power off");
        }
        if (before == Power.Booting && Term.Power == Power.On)
        {
            if (NetLink.Remote) Term.Shell.Out.Add(NetLink.JoinNote, Ink.Bright);
            Log("boot finished: shell up\n" + ScreenText());
        }
        foreach (var cue in Term.TakeCues()) Play(cue);
        if (Term.Power == Power.Off && !s_powered) return;
        Frames++;
        Term.Draw(s_screen);
        lock (s_lock)
        {
            s_screen.Pack(s_packed);
            for (int i = 0; i < Screen.PackedVec4; i++)
            {
                int k = 4 * i;
                s_text[i] = new Vector4(At(k), At(k + 1), At(k + 2), At(k + 3));
            }
            var rgba = HasPostTextures() ? s_screen.RgbaFrame : null;
            var fb = rgba is null ? s_screen.Frame : null;
            var pic = (rgba is null && fb is null) ? s_screen.Picture : null;
            if (s_screen.Cctv)
            {
                s_picMode = 4;
                s_cctvGrade = s_screen.CctvGrade;
                s_cctvStatic = s_screen.CctvStatic;
            }
            else if (rgba is not null)
            {
                if (!ReferenceEquals(rgba, s_rgbaFor) || rgba.Serial != s_rgbaSerial)
                {
                    UploadPostTexture(rgba);
                    s_rgbaFor = rgba;
                    s_rgbaSerial = rgba.Serial;
                }
                s_rgbaColor = rgba.ColorMode;
                s_picMode = 5;
            }
            else if (fb is not null)
            {
                if (!ReferenceEquals(fb, s_fbFor) || fb.Serial != s_fbSerial)
                {
                    fb.Pack(s_picPacked);
                    for (int i = 0; i < FrameBuffer.PackedVec4; i++)
                    {
                        int k = 4 * i;
                        s_pic[i] = new Vector4(PicAt(k), PicAt(k + 1), PicAt(k + 2), PicAt(k + 3));
                    }
                    s_fbFor = fb;
                    s_fbSerial = fb.Serial;
                    s_picFor = null;
                    s_picSerial++;
                }
                s_picMode = fb.ColorMode ? 3 : 2;
            }
            else if (pic is not null)
            {
                if (!ReferenceEquals(pic, s_picFor))
                {
                    pic.Pack(s_picPacked);
                    for (int i = 0; i < Picture.PackedVec4; i++)
                    {
                        int k = 4 * i;
                        s_pic[i] = new Vector4(PicAt(k), PicAt(k + 1), PicAt(k + 2), PicAt(k + 3));
                    }
                    s_picFor = pic;
                    s_fbFor = null;
                    s_fbSerial = -1;
                    s_picSerial++;
                }
                s_picMode = 1;
            }
            else
            {
                s_picMode = 0;
            }
            s_tube = Term.Tube();
            s_powered = Term.Power != Power.Off;
            s_largeScreen = s_powered && Term.Shell.ActiveSession is IRealtimeSession { LargeScreen: true };
        }
        if (Crt) { SetEnabled(s_powered); BezelPanel.Show(s_powered && !s_largeScreen); }
        KeysWindow.FlatText = Crt ? null : s_screen;
    }

    static float At(int i) => i < s_packed.Length ? s_packed[i] : 0f;
    static float PicAt(int i) => i < s_picPacked.Length ? s_picPacked[i] : 0f;

    public static string ScreenText()
    {
        lock (s_lock) return s_screen.Text();
    }

    static void Play(string cue)
    {
        if (!Settings.Sound || s_context is null) return;
        string file = cue switch
        {
            "power" => "sounds/power.wav",
            "hum" => "sounds/hum.wav",
            "beep" => "sounds/beep.wav",
            "key" => "sounds/key.wav",
            "enter" => "sounds/enter.wav",
            "off" => "sounds/off.wav",
            _ => "",
        };
        if (file.Length == 0) return;
        try { s_context.PostInterfaceSound(file); }
        catch (Exception e) when (e is not OutOfMemoryException) { Log($"sound {file}: {e.GetType().Name}"); }
    }

    static MethodInfo? s_postWithHandle;
    static bool s_postWithHandleLooked;

    static void PlayTapeClip(string file)
    {
        if (!Settings.Sound || s_context is null || string.IsNullOrEmpty(file)) return;
        StopTapeClip();
        try
        {
            if (!s_postWithHandleLooked)
            {
                s_postWithHandleLooked = true;
                s_postWithHandle = typeof(ModContext).GetMethods(BindingFlags.Public | BindingFlags.Instance)
                    .FirstOrDefault(m => m.Name == "PostInterfaceSound" && m.GetParameters().Length == 4 && m.GetParameters()[1].IsOut);
            }
            if (s_postWithHandle is not null)
            {
                object?[] args = [file, null, null, null];
                s_postWithHandle.Invoke(s_context, args);
                s_tapeSoundHandle = args[1];
                return;
            }
            s_context.PostInterfaceSound(file);
        }
        catch (Exception e) when (e is not OutOfMemoryException) { Log($"tape {file}: {e.GetType().Name}"); }
    }

    static void StopTapeClip()
    {
        var h = Interlocked.Exchange(ref s_tapeSoundHandle, null);
        if (h is null) return;
        try
        {
            h.GetType().GetMethod("Stop", [typeof(float)])?.Invoke(h, [0.15f]);
        }
        catch (Exception e) when (e is not OutOfMemoryException) { }
    }

    // ---- the CRT pass (Meitou 0.24.1+): every member that names PostPass types stays out of line, so an older game never loads them ----

    /// <summary>Whether this Meitou has the post-pass API, asked by reflection so nothing of it is touched on an older game.</summary>
    public static bool HasPostPasses() =>
        typeof(ModContext).GetMethod("AddPostPass", BindingFlags.Public | BindingFlags.Instance) is not null
        && typeof(ModContext).Assembly.GetType("Meitou.Modding.PostPass") is not null;

    [MethodImpl(MethodImplOptions.NoInlining)]
    static void Register(ModContext context) => s_pass = context.AddPostPass(MakePass());

    [MethodImpl(MethodImplOptions.NoInlining)]
    static void SetEnabled(bool on)
    {
        if (s_pass is PostPass p && p.Enabled != on) p.Enabled = on;
    }

    /// <summary>Whether this Meitou has the PostTexture API (0.27.1+, PR #2120) for high-res RGBA8 CRT frames.</summary>
    public static bool HasPostTextures()
    {
        if (s_hasPostTex is { } cached) return cached;
        var asm = typeof(ModContext).Assembly;
        var pt = asm.GetType("Meitou.Modding.PostTexture");
        var pf = asm.GetType("Meitou.Modding.PostPassFrame");
        s_bindMethod = (pt is not null && pf is not null) ? pf.GetMethod("Bind", [typeof(string), pt]) : null;
        s_hasPostTex = pt is not null && s_bindMethod is not null;
        RgbaBuffer.Enabled = s_hasPostTex.Value;
        return s_hasPostTex.Value;
    }

    static void EnsurePostTexture(int w, int h)
    {
        if (s_postTex is not null && s_postTexW == w && s_postTexH == h) return;
        var asm = typeof(ModContext).Assembly;
        var pt = asm.GetType("Meitou.Modding.PostTexture")!;
        var fmtEnum = asm.GetType("Meitou.Modding.PostTextureFormat")!;
        var fltEnum = asm.GetType("Meitou.Modding.PostTextureFilter")!;
        object rgba8 = Enum.Parse(fmtEnum, "Rgba8");
        object nearest = Enum.Parse(fltEnum, "Nearest");
        s_postTex = Activator.CreateInstance(pt, w, h, rgba8, nearest)!;
        var setPx = pt.GetMethod("SetPixels", [typeof(ReadOnlySpan<byte>)])!;
        s_setPixels = (SetPixelsDel)Delegate.CreateDelegate(typeof(SetPixelsDel), s_postTex, setPx);
        s_postTexW = w;
        s_postTexH = h;
        Log($"post-texture: allocated {w}x{h} Rgba8 Nearest");
    }

    static void UploadPostTexture(RgbaBuffer rgba)
    {
        try
        {
            EnsurePostTexture(rgba.Width, rgba.Height);
            s_setPixels?.Invoke(rgba.Pixels);
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            Log($"post-texture upload failed: {e.GetType().Name}: {e.Message}");
            s_hasPostTex = false;
            s_postTex = null;
            s_setPixels = null;
        }
    }

    /// <summary>The pass, not yet registered (public for the offline check).</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static PostPass MakePass()
    {
        bool pt = HasPostTextures();
        Log(pt ? "post-texture: on (high-res Rgba8 CRT enabled)" : "post-texture: off (using 160x115 uPic fallback)");
        return new("pza narkos crt", CrtShader.Fragment(pt))
        {
            Stage = PostStage.Picture,
            Order = 900,   // after other mods' looks: the terminal is the last thing on the picture before the interface
            Prepare = Prepare,
            Enabled = false,
        };
    }

    // text colour, bright-ink colour, lit background (rgb, strength) for Green, Amber, White and Old-world blue
    static readonly Vector3[] s_phosphor = [new(0.25f, 1.0f, 0.45f), new(1.0f, 0.62f, 0.14f), new(0.82f, 0.9f, 1.0f), new(0.90f, 0.93f, 1.0f)];
    static readonly Vector3[] s_hi = [new(0.75f, 1.0f, 0.8f), new(1.0f, 0.85f, 0.5f), new(1.0f, 1.0f, 1.0f), new(0.35f, 1.0f, 0.45f)];
    static readonly Vector4[] s_back = [Vector4.Zero, Vector4.Zero, Vector4.Zero, new(0.13f, 0.17f, 0.78f, 1f)];

    /// <summary>The tube's place on the picture: centre (x, y up from the bottom), half height, aspect (public for the check).</summary>
    static readonly Vector4 NormalPlace = new(0.5f, 0.657f, 0.229f, 4f / 3f);   // framed tube above Kenshi's bottom HUD (30% up)
    static readonly Vector4 LargePlace  = new(0.5f, 0.500f, 0.425f, 4f / 3f);   // large 85%-height CRT for pixel-art games
    public static Vector4 Place => s_largeScreen ? LargePlace : NormalPlace;

    static readonly Vector4[] s_heatBuf = new Vector4[ThermalFlir.MaxSlots * 2];

    static void Prepare(PostPassFrame f)
    {
        Core.Tube t;
        Vector4[] text = s_text;
        int picMode;
        int cctvGrade;
        float cctvStatic;
        lock (s_lock)
        {
            if (!s_powered) { f.Skip = true; return; }
            t = s_tube;
            picMode = s_picMode;
            cctvGrade = s_cctvGrade;
            cctvStatic = s_cctvStatic;
            for (int i = 0; i < text.Length; i++) f.Set(CrtShader.TextNames[i], text[i]);
            if (s_bindMethod is not null)
            {
                if (s_postTex is null)
                {
                    try { EnsurePostTexture(1, 1); s_setPixels?.Invoke(new byte[4]); }
                    catch (Exception e) when (e is not OutOfMemoryException) { s_bindMethod = null; }
                }
                if (s_postTex is not null && s_bindMethod is not null)
                    s_bindMethod.Invoke(f, ["uFb", s_postTex]);
            }
            // the picture or framebuffer only when it changed (the program keeps a uniform's value), and once a second in case the pass was rebuilt
            if (picMode is > 0 and < 4 && (s_picSerial != s_picSetSerial || Packs % 60 == 0))
            {
                int count = picMode >= 2 ? FrameBuffer.PackedVec4 : s_pic.Length;
                for (int i = 0; i < count; i++) f.Set(CrtShader.PicNames[i], s_pic[i]);
                s_picSetSerial = s_picSerial;
                PicSets++;
            }
        }
        int heatCount = 0;
        if (picMode == 4 && cctvGrade >= 3 && f.HasScene)
        {
            heatCount = ThermalFlir.Project(ThermalProbe.Snapshot(), f.Eye, f.View, f.FieldOfView, f.Aspect, f.TopDown, s_heatBuf);
            for (int i = 0; i < heatCount; i++)
            {
                f.Set(CrtShader.PicNames[i], s_heatBuf[i]);
                f.Set(CrtShader.PicNames[ThermalFlir.MaxSlots + i], s_heatBuf[ThermalFlir.MaxSlots + i]);
            }
        }
        f.Set("uPicOn", picMode == 4
            ? new Vector4(4f, cctvGrade, cctvStatic, heatCount)
            : picMode == 5
                ? new Vector4(5f, s_rgbaColor ? 1f : 0f, 0f, 0f)
                : new Vector4(picMode, 0, 0, 0));
        Packs++;
        float centreY = f.TopDown ? 1f - Place.Y : Place.Y;
        f.Set("uScreen", new Vector4(Place.X, centreY, Place.Z, Place.W));
        f.Set("uTube", new Vector4(t.LineWidth, t.Open, t.Flash, t.Wobble));
        int look = Math.Clamp(NarkSettings.Look(Settings.Screen), 0, s_phosphor.Length - 1);
        f.Set("uLook", new Vector4(s_phosphor[look], Settings.Glass == Glass.Flat ? 0f : 0.11f));
        f.Set("uHi", new Vector4(s_hi[look], 1f));
        f.Set("uBack", s_back[look]);
        f.Set("uFx", new Vector4(t.Text, f.TopDown ? 1f : 0f, 1f, 0.55f));
        float dot = t.Phase == BootPhase.Dot ? 1f : t.Phase == BootPhase.Line && t.LineWidth < 0.05f ? 1f - t.LineWidth / 0.05f : 0f;
        f.Set("uDot", new Vector4(dot, 0, 0, 0));
    }
}

/// <summary>Writes the world's tick for the film clock, and keeps the terminal programs' saved state (the trail) in the game's save: a new world
/// starts with none, a save that holds some brings it back (NarkSave).</summary>
public sealed class ClockSystem : ITickSystem, IModSaveData
{
    public ClockSystem()
    {
        NarkSave.Current.Clear();                 // a fresh world: nothing kept
        NetRules.SwitchedOff = false;
        LabProbe.ResetForNewWorld();
        BaseControl.Reset();
        NarkOSMod.WorldStarted();                 // a game open from the world before has nothing to do with this one (the interface thread closes it)
    }

    public void Write(Stream stream) => NarkSave.Current.Write(stream);
    public void Read(Stream stream)
    {
        NarkSave.Current.Read(stream);
        LabProbe.LoadFromSave();
    }

    public void SlowWorld(World world)
    {
        Interlocked.Exchange(ref NarkOSMod.WorldTick, world.Tick);
        LabProbe.SampleWorld(world);
    }
}
