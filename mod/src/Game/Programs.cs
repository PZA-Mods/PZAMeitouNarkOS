// PZA's NarkOS. Author: PZA. Licence: GPLv3 or later.
// The shell's programs: Lua files in the mod's programs\ folder, each run on Meitou's bundled MoonSharp Lua runtime in its own sandbox with a fresh
// state per run (docs/design.md section 3). A program reads through narrow, read-only host functions and writes lines with term.*:
//   term.print(text [, ink])   ink "bright", "dim", "inverse" or none     term.head(text)   term.rule()
//   term.prompt(text)  term.quit()  term.clear()  term.picture(name | nil)   (interactive programs, below)
// A program that defines input(line) is interactive: run once it stays open (its script and its state alive) with its own prompt, every line
// typed goes to input(line), term.quit() or the player's 'q' ends it. Without input() it runs once, as before.
//   economy.*   PZA's Supply Lines (EconomyApi, found by name): active(), nodes(), caravans(), shortage(node, good)
//   dustlife.* composer.* twr.*   MeitouMoonscript's org bridge, the very snapshot its packs read (read only)
// Nothing here touches the world; a program that faults gives one error line and the shell goes on.
using System.Reflection;
using System.Runtime.CompilerServices;
using Meitou.Modding;
using Meitou.Simulation;
using PZA.Moonscript;
using PZA.Moonscript.Bridge;
using PZA.Moonscript.Core;
using PZA.NarkOS.Core;

namespace PZA.NarkOS.Meitou;

/// <summary>In-process sandboxed Lua host backed by Meitou's bundled MoonSharp.Interpreter (zero external mod dependency).</summary>
public sealed class LocalScriptHost(string hostVersion, Action<string> log) : IScriptHost
{
    public int ApiVersion => 1;
    public string HostVersion => hostVersion;

    public IScript Open(ScriptSpec spec)
    {
        ArgumentNullException.ThrowIfNull(spec);
        var s = new HostedScript(spec, log);
        if (s.Fault is not null) log($"{spec.Owner}/{spec.Name}: did not load: {s.Fault}: {s.FaultDetail}");
        return s;
    }
}

/// <summary>Polls Dustlife, Composer, and The Wasteland Remembers read-only public APIs in SlowWorld for NarkOS Lua programs and map3d.</summary>
public sealed class NarkOrgBridge : ITickSystem
{
    static Action<string>? s_log;
    static bool s_warned;
    static IReadOnlyDictionary<string, string> s_factionNames = new Dictionary<string, string>(StringComparer.Ordinal);
    static volatile object s_warBox = TopoWarState.Unavailable;
    static long s_warGen = long.MinValue;
    static long s_warNextPoll;
    public static readonly BridgePoller Poller = new(ApiReader.FindLoaded, s => s_log?.Invoke(s));

    /// <summary>Latest Dustlife war snapshot for TopoMapGame ('map3d' / 'map' T layer). Thread-safe, read-only.</summary>
    public static TopoWarState WarState => (TopoWarState)s_warBox;

    public static void Attach(ModContext context, Action<string> log)
    {
        s_log = log;
        var names = new Dictionary<string, string>(StringComparer.Ordinal);
        try
        {
            foreach (var f in context.Population.Factions)
                if (!string.IsNullOrWhiteSpace(f.Id) && !string.IsNullOrWhiteSpace(f.Name))
                    names.TryAdd(f.Id, f.Name);
        }
        catch (Exception e) when (e is not OutOfMemoryException) { }
        s_factionNames = names;
        s_warBox = TopoWarState.Unavailable;
        s_warGen = long.MinValue;
        s_warNextPoll = 0;
        context.AddSystem("pza.narkos.bridge", _ => new NarkOrgBridge(), SystemAnchor.End);
    }

    public void SlowWorld(World world)
    {
        try
        {
            Poller.Poll(world.GameHours);
            PollWarPlaces();
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            if (!s_warned) { s_warned = true; s_log?.Invoke($"bridge: a poll failed ({e.GetType().Name}); reads stay as they were"); }
        }
    }

    static void PollWarPlaces()
    {
        var cur = Poller.Current;
        if (!cur.Dustlife) { s_warBox = TopoWarState.Unavailable; return; }
        if (!cur.DustlifeActive) { s_warBox = new TopoWarState(true, false, []); return; }
        if (cur.DustlifeGeneration == s_warGen && Poller.Polls < s_warNextPoll) return;
        s_warGen = cur.DustlifeGeneration;
        s_warNextPoll = Poller.Polls + BridgePoller.SlowEvery;

        var raw = Poller.Dustlife.Read("Places");
        var list = new List<TopoWarPlace>();
        if (raw is System.Collections.IEnumerable seq && raw is not string)
        {
            foreach (var item in seq)
            {
                if (item is not IReadOnlyDictionary<string, object> d) continue;
                string Str(string k) => d.TryGetValue(k, out var v) && v is string s ? s : "";
                float Num(string k) => d.TryGetValue(k, out var v) && v is IConvertible c ? Convert.ToSingle(c, System.Globalization.CultureInfo.InvariantCulture) : float.NaN;
                bool Bool(string k) => d.TryGetValue(k, out var v) && v is bool b && b;
                string holder = Str("Holder");
                string holderName = holder.Length > 0 && s_factionNames.TryGetValue(holder, out var fn) ? fn : holder;
                list.Add(new TopoWarPlace(Str("Town"), Str("Node"), Str("Name"), Str("Kind"), holder, holderName, Bool("Besieged"), Num("X"), Num("Z")));
                if (list.Count >= 2048) break;
            }
        }
        ReadDustlifeView(CurrentDustlifeView(), out _, out var bands, out var plans);
        s_warBox = new TopoWarState(true, true, list.ToArray(), bands, plans);
    }

    static Type? s_dustlifeViewType;
    static bool s_dustlifeViewLooked;

    static object? CurrentDustlifeView()
    {
        try
        {
            if (!s_dustlifeViewLooked || s_dustlifeViewType is null)
            {
                s_dustlifeViewLooked = true;
                s_dustlifeViewType = ApiReader.FindLoaded("Dustlife.Game.DustlifeView", "Dustlife");
            }
            return s_dustlifeViewType?.GetProperty("Current", BindingFlags.Public | BindingFlags.Static)?.GetValue(null);
        }
        catch (Exception e) when (e is not OutOfMemoryException) { return null; }
    }

    /// <summary>Multiplayer joined client: read Dustlife.Game.DustlifeView from Meitou's replica snapshot extras so 'map3d' works live in MP.</summary>
    public static void TakeRemoteExtras(System.Collections.IEnumerable extras)
    {
        object? view = null;
        foreach (var ex in extras)
            if (ex?.GetType().FullName == "Dustlife.Game.DustlifeView") { view = ex; break; }
        if (view is null)
        {
            if (NetLink.Remote) s_warBox = Poller.Current.Dustlife ? new TopoWarState(true, false, []) : TopoWarState.Unavailable;
            return;
        }
        ReadDustlifeView(view, out var places, out var bands, out var plans);
        s_warBox = new TopoWarState(true, true, places, bands, plans);
    }

    static void ReadDustlifeView(object? view, out TopoWarPlace[] places, out TopoWarBand[] bands, out TopoWarPlan[] plans)
    {
        places = [];
        bands = [];
        plans = [];
        if (view is null) return;
        try
        {
            var vt = view.GetType();
            static string PropStr(object o, string name) => o.GetType().GetProperty(name)?.GetValue(o) as string ?? "";
            static float PropF(object o, string name) => o.GetType().GetProperty(name)?.GetValue(o) is IConvertible c ? Convert.ToSingle(c, System.Globalization.CultureInfo.InvariantCulture) : float.NaN;
            static double PropD(object o, string name) => o.GetType().GetProperty(name)?.GetValue(o) is IConvertible c ? Convert.ToDouble(c, System.Globalization.CultureInfo.InvariantCulture) : 0.0;
            static int PropI(object o, string name) => o.GetType().GetProperty(name)?.GetValue(o) is IConvertible c ? Convert.ToInt32(c, System.Globalization.CultureInfo.InvariantCulture) : 0;
            static bool PropB(object o, string name) => o.GetType().GetProperty(name)?.GetValue(o) is true;

            var placeMap = new Dictionary<int, TopoWarPlace>();
            if (vt.GetProperty("Flipped")?.GetValue(view) is System.Collections.IEnumerable flipped)
            {
                foreach (var f in flipped)
                {
                    if (f is null) continue;
                    int pid = PropI(f, "PlaceId");
                    string name = PropStr(f, "PlaceName");
                    string hk = PropStr(f, "HolderKey");
                    string hn = PropStr(f, "HolderName");
                    string kind = f.GetType().GetProperty("Kind")?.GetValue(f)?.ToString()?.ToLowerInvariant() ?? "base";
                    placeMap[pid] = new TopoWarPlace(pid.ToString(), "", name, kind, hk, hn, false, PropF(f, "X"), PropF(f, "Z"));
                }
            }
            if (vt.GetProperty("Sieges")?.GetValue(view) is System.Collections.IEnumerable sieges)
            {
                foreach (var s in sieges)
                {
                    if (s is null) continue;
                    int pid = PropI(s, "PlaceId");
                    string name = PropStr(s, "PlaceName");
                    string hk = PropStr(s, "HolderKey");
                    string hn = PropStr(s, "HolderName");
                    placeMap[pid] = new TopoWarPlace(pid.ToString(), "", name, "base", hk, hn, true, PropF(s, "X"), PropF(s, "Z"));
                }
            }
            if (placeMap.Count > 0) places = [.. placeMap.Values];

            var blist = new List<TopoWarBand>();
            if (vt.GetProperty("Marching")?.GetValue(view) is System.Collections.IEnumerable marching)
            {
                foreach (var b in marching)
                {
                    if (b is null) continue;
                    blist.Add(new TopoWarBand(PropStr(b, "FactionKey"), PropStr(b, "FactionName"), PropF(b, "X"), PropF(b, "Z"), PropI(b, "Size"), PropB(b, "LiveSquad")));
                    if (blist.Count >= 512) break;
                }
            }
            bands = [.. blist];

            var plist = new List<TopoWarPlan>();
            if (vt.GetProperty("Plans")?.GetValue(view) is System.Collections.IEnumerable planSeq)
            {
                foreach (var p in planSeq)
                {
                    if (p is null) continue;
                    plist.Add(new TopoWarPlan(PropStr(p, "FactionKey"), PropStr(p, "FactionName"), PropStr(p, "TargetName"), PropF(p, "X"), PropF(p, "Z"), PropD(p, "InHours")));
                    if (plist.Count >= 128) break;
                }
            }
            plans = [.. plist];
        }
        catch (Exception e) when (e is not OutOfMemoryException) { }
    }
}

public sealed class ProgramRunner(IScriptHost host, string folder, Action<string> log, Func<long>? budget = null, Func<ulong>? seed = null, IProgramSaves? saves = null)
{
    public const int MaxPrograms = 32, MaxLinesPerRun = 200;
    long _runs;

    /// <summary>The shell the programs print to: term.clear and term.picture reach it (set once the shell exists).</summary>
    public Shell? Shell { get; set; }

    public IEnumerable<ShellProgram> Load()
    {
        string dir = Path.Combine(folder, "programs");
        if (!Directory.Exists(dir)) yield break;
        int n = 0;
        foreach (var file in Directory.GetFiles(dir, "*.lua").OrderBy(f => f, StringComparer.Ordinal))
        {
            if (++n > MaxPrograms) { log($"programs: more than {MaxPrograms}, the rest are not loaded"); yield break; }
            string name = Path.GetFileNameWithoutExtension(file).ToLowerInvariant();
            if (name.Length == 0 || name.Length > CommandLine.MaxWord || name.Any(c => !(char.IsAsciiLetterLower(c) || char.IsAsciiDigit(c) || c is '-' or '_' or '.')))
                continue;
            string rel = "programs/" + Path.GetFileName(file);
            string aboutKey = "prog." + name;
            string about = Strings.T(aboutKey);
            if (about == aboutKey) about = "";
            yield return new ShellProgram(name, about, args => Run(name, rel, args)) { Session = args => OpenSession(name, rel, args) };
        }
    }

    /// <summary>Run it once: the lines of its Start (an interactive program is left open and dropped).</summary>
    IEnumerable<Line> Run(string name, string rel, IReadOnlyList<string> args) => OpenSession(name, rel, args).Start();

    LuaSession OpenSession(string name, string rel, IReadOnlyList<string> args)
    {
        var session = new LuaSession(name, args);
        var fns = new List<HostFunction>
        {
            new("term", "print", a => { session.Add(Str(a, 0), InkOf(Str(a, 1))); return ScriptValue.Nil; }),
            new("term", "head", a => { session.Add(Str(a, 0), Ink.Bright); return ScriptValue.Nil; }),
            new("term", "rule", _ => { session.Add(new string('-', Screen.Cols), Ink.Dim); return ScriptValue.Nil; }),
            new("term", "width", _ => ScriptValue.Of(Screen.Cols)),
            new("term", "prompt", a => { session.PromptText = Str(a, 0); return ScriptValue.Nil; }),
            new("term", "quit", _ => { session.Quit = true; return ScriptValue.Nil; }),
            new("term", "save", _ => { session.WantSave = true; return ScriptValue.Nil; }),   // keep the script's state in the game's save (after this call)
            new("term", "clear", _ => { Shell?.Out.Clear(); session.ClearBuffer(); return ScriptValue.Nil; }),   // what this call printed before the clear goes too
            new("term", "picture", a =>
            {
                string pic = a.Count > 0 && a[0].Kind == ScriptKind.String ? a[0].String ?? "" : "";
                if (Shell is { } sh) sh.Shown = pic.Length > 0 && sh.Pictures.TryGetValue(pic, out var p) ? p : null;
                return ScriptValue.Nil;
            }),
        };
        fns.AddRange(Economy.Functions());
        fns.AddRange(Chronicle.Functions());
        fns.AddRange(ServiceRecordBridge.Functions());
        fns.AddRange(FoundryBridge.Functions());
        fns.AddRange(AuthFunctions());
        fns.AddRange(SysFunctions());
        fns.AddRange(BridgeFunctions.Dustlife(() => NarkOrgBridge.Poller.Current));
        fns.AddRange(BridgeFunctions.Composer(() => NarkOrgBridge.Poller.Current));
        fns.AddRange(BridgeFunctions.Twr(() => NarkOrgBridge.Poller.Current));
        long run = Interlocked.Increment(ref _runs);
        var spec = new ScriptSpec
        {
            Owner = "pza.narkos",
            Name = name,
            Folder = folder,
            File = rel,
            Seed = seed?.Invoke() ?? (ulong)run,
            Functions = fns,
            Print = s => session.Add(s, Ink.Normal),
            // the terminal's compute: its AI Cores' budget (Compute), the per-tick budget left to the per-call one
            Limits = new ScriptLimits { InstructionsPerCall = Math.Max(10_000, budget?.Invoke() ?? Compute.PerCore), InstructionsPerTick = long.MaxValue / 4 },
        };
        var script = host.Open(spec);
        // a kept state from the game's save comes back before the program starts (run() then finds state.g); a bad one is dropped and the program starts fresh
        if (saves?.Get(name) is { } kept && script.Fault is null && !script.Restore(kept))
        {
            log($"program {name}: its saved state was refused ({script.Fault} {script.FaultDetail}); starting fresh");
            script = host.Open(spec);
        }
        session.Open(script, run, log);
        if (saves is not null) session.SaveSink = bytes => saves.Set(name, bytes);
        return session;
    }

    /// <summary>One run of a Lua program: its script, the lines it printed since the shell last took them, its prompt and whether it asked to
    /// quit. One-shot (no input()) it is Done after Start; interactive it lives until term.quit(), a fault or the shell closes it.</summary>
    sealed class LuaSession(string name, IReadOnlyList<string> args) : IShellSession
    {
        IScript? _script;
        long _tick;
        Action<string> _log = _ => { };
        readonly List<Line> _lines = [];
        public string PromptText = "";
        public bool Quit, WantSave;
        public Action<byte[]>? SaveSink;

        public string Prompt => PromptText.Length > 0 ? PromptText : name + "> ";
        public bool Done { get; private set; }

        public void Open(IScript script, long run, Action<string> log)
        {
            _script = script;
            _tick = run;
            _log = log;
        }

        public void ClearBuffer() => _lines.Clear();

        public void Add(string text, Ink ink)
        {
            if (_lines.Count < MaxLinesPerRun) _lines.Add(new Line(text ?? "", ink));
        }

        IEnumerable<Line> Take()
        {
            if (_script?.Fault is { } fault)
            {
                _log($"program {name}: {fault} {_script.FaultDetail}");
                Add($"{name}: {fault}: {Cut(_script.FaultDetail ?? "", 48)}", Ink.Inverse);
                Done = true;
            }
            if (Quit) Done = true;
            if (WantSave)
            {
                WantSave = false;
                if (_script is { Fault: null } sv && SaveSink is { } sink)
                {
                    try { sink(sv.Save()); }
                    catch (Exception e) when (e is not OutOfMemoryException) { _log($"program {name}: save failed: {e.GetType().Name}"); }
                }
            }
            var taken = _lines.ToArray();
            _lines.Clear();
            return taken;
        }

        public IEnumerable<Line> Start()
        {
            if (_script is { Fault: null } s)
            {
                s.BeginTick(_tick);
                if (s.Has("run")) s.Call("run", ScriptValue.List(args.Select(a => ScriptValue.Of(a)).ToArray()));
                if (!s.Has("input")) Done = true;   // a one-shot program
            }
            else Done = true;
            return Take();
        }

        public IEnumerable<Line> Input(string line)
        {
            if (_script is { Fault: null } s)
            {
                s.BeginTick(++_tick);
                s.Call("input", ScriptValue.Of(line ?? ""));
            }
            else Done = true;
            return Take();
        }

        public void Close() { Done = true; _script = null; }
    }

    /// <summary>auth.* : live operator privilege tier (Skeleton chassis or slotted/carried Second Empire relics).</summary>
    static IReadOnlyList<HostFunction> AuthFunctions() =>
    [
        new("auth", "tier", _ => ScriptValue.Of((double)NarkOSMod.CurrentAuth().Tier)),
        new("auth", "is_skeleton", _ => ScriptValue.Of(NarkOSMod.CurrentAuth().IsSkeleton)),
        new("auth", "operator", _ => ScriptValue.Of(NarkOSMod.CurrentAuth().OperatorName)),
        new("auth", "reason", _ => ScriptValue.Of(NarkOSMod.CurrentAuth().Reason)),
        new("auth", "tokens", _ => ScriptValue.List(NarkOSMod.CurrentAuth().Tokens.Select(ScriptValue.Of).ToArray())),
        new("auth", "has_token", a => ScriptValue.Of(NarkOSMod.CurrentAuth().HasToken(Str(a, 0)))),
    ];

    /// <summary>sys.* : the machine's health (HostAccess), read-only except sys.overlay(on), Meitou's own statistics overlay.</summary>
    static IReadOnlyList<HostFunction> SysFunctions() =>
    [
        new("sys", "fps", _ => ScriptValue.Of(Math.Round(HostAccess.Fps, 1))),
        new("sys", "frame_ms", _ => ScriptValue.Of(Math.Round(HostAccess.FrameMs, 2))),
        new("sys", "gpu_ms", _ => ScriptValue.Of(HostAccess.GpuMs is var g && double.IsFinite(g) ? Math.Round(g, 2) : -1)),
        new("sys", "cpu", _ => ScriptValue.Of(Math.Round(Math.Clamp(HostAccess.CpuPercent, 0, 100), 1))),
        new("sys", "threads", _ => ScriptValue.Of(Environment.ProcessorCount)),
        new("sys", "ram", _ => ScriptValue.Of(HostAccess.RamBytes)),
        new("sys", "managed", _ => ScriptValue.Of(HostAccess.ManagedBytes)),
        new("sys", "vram_used", _ => ScriptValue.Of(HostAccess.Vram.Used)),
        new("sys", "vram_budget", _ => ScriptValue.Of(HostAccess.Vram.Budget)),
        new("sys", "tps", _ => ScriptValue.Of(Math.Round(HostAccess.TicksPerSecond, 1))),
        new("sys", "cores", _ => ScriptValue.Of(NarkOSMod.Cores)),
        new("sys", "ops", _ => ScriptValue.Of(Compute.Ops(NarkOSMod.Cores))),
        new("sys", "overlay", a => a.Count > 0 && a[0].Kind == ScriptKind.Boolean
            ? (HostAccess.Overlay(a[0].Boolean) is bool b1 ? ScriptValue.Of(b1) : ScriptValue.Nil)
            : (HostAccess.Overlay() is bool b2 ? ScriptValue.Of(b2) : ScriptValue.Nil)),
    ];

    /// <summary>The maintenance backdoors (hidden: not in help or ls; NarkOS only): maint = the F10 debug menu, con = the dev console.</summary>
    public static IEnumerable<ShellProgram> Backdoors(Func<bool> jailbroken, Action<Menu>? openMenu = null)
    {
        IEnumerable<Line> Locked() => [new Line(Strings.Core("maint.locked", "MAINTENANCE LOCKED. Report this attempt to the Inquisition."), Ink.Inverse)];
        yield return new ShellProgram("maint", "", args => !jailbroken() ? Locked() : NetLink.Remote ? [new(NetLink.NotAvailable, Ink.Inverse)] : args.Count == 0 && openMenu is not null && HostAccess.HasHost ? OpenMaint(openMenu) : Maint(args)) { Hidden = true };
        yield return new ShellProgram("con", "", args => !jailbroken() ? Locked() : NetLink.Remote ? [new(NetLink.NotAvailable, Ink.Inverse)] : Con(args)) { Hidden = true };
    }

    /// <summary>maint alone: the debug menu as a paged menu in the shell (pick a row by its number; Menu.cs).</summary>
    static IEnumerable<Line> OpenMaint(Action<Menu> open)
    {
        var menu = new Menu("maint",
            () => HostAccess.DebugRows().Select(r => new MenuItem(r.Key, r.Label, r.State)).ToList(),
            (item, text) =>
            {
                var e = HostAccess.DebugRows().FirstOrDefault(r => r.Key == item.Key);
                if (e.Key is null) return "gone";
                string answer = HostAccess.RunDebug(e, text);
                NarkOSMod.Log($"maint {e.Key} '{e.Label}': {answer}");
                return answer;
            });
        open(menu);
        return [];
    }

    // maint             the debug menu's rows, numbered (tools with their state)
    // maint find <w>    the rows whose label has the word
    // maint <n> [text]  run row n (with its text field), or t<n> to flip tool n
    static IEnumerable<Line> Maint(IReadOnlyList<string> args)
    {
        if (!HostAccess.HasHost) return [new Line("maint: no host link", Ink.Inverse)];
        var rows = HostAccess.DebugRows();
        if (rows.Count == 0) return [new Line("maint: the debug menu is not there", Ink.Inverse)];
        var outp = new List<Line>();
        if (args.Count == 0 || args[0] == "find")
        {
            string? word = args.Count > 1 ? string.Join(" ", args.Skip(1)) : null;
            outp.Add(new Line("MAINTENANCE  (maint <n> [text] runs a row, maint t<n> flips a tool)", Ink.Bright));
            foreach (var r in rows)
            {
                if (word is not null && r.Label.IndexOf(word, StringComparison.OrdinalIgnoreCase) < 0) continue;
                string line = $"{r.Key,4}  {r.Label}" + (r.State.Length > 0 ? $"  [{r.State}]" : "");
                outp.Add(new Line(line.Length > Screen.Cols ? line[..Screen.Cols] : line, r.Tool ? Ink.Dim : Ink.Normal));
            }
            return outp;
        }
        var e = rows.FirstOrDefault(r => string.Equals(r.Key, args[0], StringComparison.OrdinalIgnoreCase));
        if (e.Key is null) return [new Line($"maint: no row {args[0]} (maint lists them)", Ink.Inverse)];
        string answer = HostAccess.RunDebug(e, string.Join(" ", args.Skip(1)));
        NarkOSMod.Log($"maint {e.Key} '{e.Label}': {answer}");
        return [new Line($"{e.Label}: {answer}", Ink.Bright)];
    }

    // con <line>   one dev console line, its output on the screen
    static IEnumerable<Line> Con(IReadOnlyList<string> args)
    {
        if (!HostAccess.HasHost) return [new Line("con: no host link", Ink.Inverse)];
        if (args.Count == 0) return [new Line("con <command>: the dev console (con help lists its commands)", Ink.Normal)];
        string line = string.Join(" ", args);
        NarkOSMod.Log("con " + line);
        return HostAccess.Console(line).Select(l => new Line(l, Ink.Normal)).ToList();
    }

    static string Cut(string s, int n) => s.Length <= n ? s : s[..n];

    static string Str(IReadOnlyList<ScriptValue> a, int i) =>
        i < a.Count ? a[i].Kind switch
        {
            ScriptKind.String => a[i].String ?? "",
            ScriptKind.Number => a[i].Number.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture),
            ScriptKind.Boolean => a[i].Boolean ? "true" : "false",
            _ => "",
        } : "";

    static Ink InkOf(string s) => s switch { "bright" => Ink.Bright, "dim" => Ink.Dim, "inverse" => Ink.Inverse, _ => Ink.Normal };
}

/// <summary>economy.* : PZA's Supply Lines' EconomyApi, found by name (no reference, no dependency); empty answers when it is not there.</summary>
public static class Economy
{
    const string TypeName = "PZA.SupplyLines.Meitou.EconomyApi", AssemblyName = "SupplyLines.Meitou";
    const int MaxRows = 256;   // every place (the ledger names caravans by their towns)
    static Type? s_type;
    static bool s_looked;

    static Type? Api()
    {
        if (!s_looked || s_type is null)
        {
            s_looked = true;
            s_type = ApiReader.FindLoaded(TypeName, AssemblyName);
        }
        return s_type;
    }

    static object? Call(string member, params object?[] args)
    {
        try
        {
            var t = Api();
            if (t is null) return null;
            if (args.Length == 0 && t.GetProperty(member, BindingFlags.Public | BindingFlags.Static) is { } p) return p.GetValue(null);
            var m = t.GetMethods(BindingFlags.Public | BindingFlags.Static).FirstOrDefault(x => x.Name == member && x.GetParameters().Length == args.Length);
            return m?.Invoke(null, args);
        }
        catch (Exception e) when (e is not OutOfMemoryException) { return null; }
    }

    public static bool Present => Api() is not null;

    static IEnumerable<IReadOnlyDictionary<string, object>> Rows(object? o) =>
        o is IEnumerable<IReadOnlyDictionary<string, object>> rows ? rows : [];

    static ScriptValue Row(IReadOnlyDictionary<string, object> r, params string[] keys)
    {
        var pairs = new List<KeyValuePair<ScriptValue, ScriptValue>>();
        foreach (var k in keys)
        {
            if (!r.TryGetValue(k, out var v)) continue;
            var sv = Plain.Of(v);
            if (!sv.IsNil) pairs.Add(new(ScriptValue.Of(k.Replace('.', '_')), sv));
        }
        return ScriptValue.Of(pairs);
    }

    public static IReadOnlyList<HostFunction> Functions() =>
    [
        new("economy", "available", _ => ScriptValue.Of(Present)),
        new("economy", "active", _ => ScriptValue.Of(Call("Active") is true)),
        new("economy", "nodes", _ => ScriptValue.List(Rows(Call("Nodes")).Take(MaxRows)
            .Select(r => Row(r, "Node", "Name", "Kind", "Holder", "Besieged", "IsPlayerBase", "food", "food.cap", "Treasury", "Fed", "ShopPurseMult", "X", "Z")).ToArray())),
        new("economy", "caravans", _ => ScriptValue.List(Rows(Call("Caravans")).Take(MaxRows)
            .Select(r => Row(r, "Faction", "From", "To", "Good", "Amount", "Progress", "Smuggler", "Escort", "X", "Z")).ToArray())),
        new("economy", "shortage", a => ScriptValue.Of(Call("Shortage", S(a, 0), S(a, 1)) is double d && double.IsFinite(d) ? d : 0)),
        new("economy", "stock", a => ScriptValue.Of(Call("Stock", S(a, 0), S(a, 1)) is double d && double.IsFinite(d) ? d : 0)),
    ];

    /// <summary>Live walking SupplyLines caravans with world X/Z for TopoMapGame ('map' / 'map3d' [G] layer).</summary>
    public static TopoCaravanState SnapshotCaravans()
    {
        if (!Present) return TopoCaravanState.Unavailable;
        if (Call("Active") is not true) return new TopoCaravanState(true, false, []);
        var list = new List<TopoCaravan>();
        foreach (var r in Rows(Call("Caravans")).Take(MaxRows))
        {
            static string Str(IReadOnlyDictionary<string, object> d, string k) => d.TryGetValue(k, out var v) && v is string s ? s : "";
            static float Num(IReadOnlyDictionary<string, object> d, string k) => d.TryGetValue(k, out var v) && v is IConvertible c ? Convert.ToSingle(c, System.Globalization.CultureInfo.InvariantCulture) : float.NaN;
            static int Int(IReadOnlyDictionary<string, object> d, string k) => d.TryGetValue(k, out var v) && v is IConvertible c ? Convert.ToInt32(c, System.Globalization.CultureInfo.InvariantCulture) : 0;
            static bool Bool(IReadOnlyDictionary<string, object> d, string k) => d.TryGetValue(k, out var v) && v is bool b && b;
            list.Add(new TopoCaravan(Str(r, "Faction"), Str(r, "From"), Str(r, "To"), Str(r, "Good"), Int(r, "Amount"), Bool(r, "Smuggler"), Num(r, "X"), Num(r, "Z")));
        }
        return new TopoCaravanState(true, true, list.ToArray());
    }

    static string S(IReadOnlyList<ScriptValue> a, int i) => i < a.Count && a[i].Kind == ScriptKind.String ? a[i].String! : "";
}

/// <summary>chronicle.* : PZA's Chronicle (ChronicleApi v2, found by name, no hard dependency).</summary>
public static class Chronicle
{
    const string TypeName = "PZA.Chronicle.Meitou.ChronicleApi", AssemblyName = "PZA.Chronicle.Meitou";
    const int MaxRows = 64;
    static Type? s_type;
    static bool s_looked;

    static Type? Api()
    {
        if (!s_looked || s_type is null)
        {
            s_looked = true;
            s_type = ApiReader.FindLoaded(TypeName, AssemblyName);
        }
        return s_type;
    }

    static object? Call(string member, params object?[] args)
    {
        try
        {
            var t = Api();
            if (t is null) return null;
            if (args.Length == 0 && t.GetProperty(member, BindingFlags.Public | BindingFlags.Static) is { } p) return p.GetValue(null);
            var m = t.GetMethods(BindingFlags.Public | BindingFlags.Static).FirstOrDefault(x => x.Name == member && x.GetParameters().Length == args.Length);
            return m?.Invoke(null, args);
        }
        catch (Exception e) when (e is not OutOfMemoryException) { return null; }
    }

    public static bool Present => Api() is not null;

    static IEnumerable<IReadOnlyDictionary<string, object>> Rows(object? o) =>
        o is IEnumerable<IReadOnlyDictionary<string, object>> rows ? rows : [];

    static ScriptValue Row(IReadOnlyDictionary<string, object> r, params string[] keys)
    {
        var pairs = new List<KeyValuePair<ScriptValue, ScriptValue>>();
        foreach (var k in keys)
        {
            if (!r.TryGetValue(k, out var v)) continue;
            var sv = Plain.Of(v);
            if (!sv.IsNil) pairs.Add(new(ScriptValue.Of(k), sv));
        }
        return ScriptValue.Of(pairs);
    }

    static string? OptStr(IReadOnlyList<ScriptValue> a, int i)
        => i < a.Count && a[i].Kind == ScriptKind.String && !string.IsNullOrWhiteSpace(a[i].String) ? a[i].String : null;

    static int OptInt(IReadOnlyList<ScriptValue> a, int i, int fallback)
        => i < a.Count && a[i].Kind == ScriptKind.Number && double.IsFinite(a[i].Number) ? Math.Clamp((int)a[i].Number, 1, MaxRows) : fallback;

    public static IReadOnlyList<HostFunction> Functions() =>
    [
        new("chronicle", "available", _ => ScriptValue.Of(Present)),
        new("chronicle", "active", _ => ScriptValue.Of(Call("Active") is true)),
        new("chronicle", "stats", _ => Call("Stats") is IReadOnlyDictionary<string, object> d
            ? Row(d, "Active", "PlaythroughId", "LastGameHours", "TerritoryEvents", "EconomyEvents", "Battles", "Biographies", "Squads")
            : ScriptValue.Of(Array.Empty<KeyValuePair<ScriptValue, ScriptValue>>())),
        new("chronicle", "events", a => ScriptValue.List(Rows(Call("Events", OptStr(a, 0), OptStr(a, 1), OptStr(a, 2), (double?)null, 0, OptInt(a, 3, 15)))
            .Take(MaxRows)
            .Select(r => Row(r, "Id", "Stream", "Day", "Kind", "PlaceName", "Faction", "Importance", "Text")).ToArray())),
        new("chronicle", "battles", a => ScriptValue.List(Rows(Call("Battles", (double?)null, OptStr(a, 0), OptInt(a, 1, 15)))
            .Take(MaxRows)
            .Select(r => Row(r, "Id", "Day", "PlaceName", "Enemy", "Outcome", "OursCount", "OursDown", "EnemyCount", "EnemyDown", "Title")).ToArray())),
        new("chronicle", "squads", a => ScriptValue.List(Rows(Call("Squads", OptStr(a, 0), false, OptInt(a, 1, 16)))
            .Take(MaxRows)
            .Select(r => Row(r, "BandId", "FactionKey", "Role", "State", "Quality", "Size", "SizeMax", "HomeNode", "TargetNode", "EndReason")).ToArray())),
        new("chronicle", "bio", a =>
        {
            string? name = OptStr(a, 0);
            if (name is null) return ScriptValue.Nil;
            return Call("Biography", name) is IReadOnlyDictionary<string, object> d
                ? Row(d, "Name", "Epithet", "FactionKey", "IsPlayer", "Alive", "Kills", "KosDealt", "LimbsRemoved", "DamageDealt", "BiggestHit", "BiggestHitOn", "Fights", "Merit", "Rank", "Wounds", "Renown")
                : ScriptValue.Nil;
        }),
        new("chronicle", "top_bios", a => ScriptValue.List(Rows(Call("TopBiographies", OptInt(a, 0, 12), false))
            .Take(MaxRows)
            .Select(r => Row(r, "Name", "Epithet", "FactionKey", "Alive", "Kills", "Fights", "Merit", "Rank")).ToArray())),
        new("chronicle", "trend", a =>
        {
            string? node = OptStr(a, 0);
            if (node is null) return ScriptValue.List([]);
            return ScriptValue.List(Rows(Call("EconomyTrend", node, OptInt(a, 1, 14)))
                .Take(MaxRows)
                .Select(r => Row(r, "Day", "PlaceName", "Treasury", "Hunger", "FoodPriceMult", "ArmsPriceMult", "Besieged")).ToArray());
        }),
        new("chronicle", "legends", a => ScriptValue.List(Rows(Call("Legends", OptInt(a, 0, 12), OptStr(a, 1)))
            .Take(MaxRows)
            .Select(r => Row(r, "PlaythroughId", "Name", "Epithet", "FactionKey", "Rank", "Kills", "Fights", "Merit", "AliveAtExport", "ExportedDay", "Epitaph")).ToArray())),
        new("chronicle", "export_legend", a =>
        {
            string? name = OptStr(a, 0);
            if (name is null) return ScriptValue.Of(false);
            return ScriptValue.Of(Call("ExportLegend", name, OptStr(a, 1) ?? "") is true);
        }),
    ];
}

/// <summary>squad.* : PZA's Service Record (ServiceRecordApi v1, found by name, no hard dependency).</summary>
public static class ServiceRecordBridge
{
    const string TypeName = "PZA.ServiceRecord.Meitou.ServiceRecordApi", AssemblyName = "PZAServiceRecord.Meitou";
    const int MaxRows = 64;
    static Type? s_type;
    static bool s_looked;

    static Type? Api()
    {
        if (!s_looked || s_type is null)
        {
            s_looked = true;
            s_type = ApiReader.FindLoaded(TypeName, AssemblyName);
        }
        return s_type;
    }

    static object? Call(string member, params object?[] args)
    {
        try
        {
            var t = Api();
            if (t is null) return null;
            if (args.Length == 0 && t.GetProperty(member, BindingFlags.Public | BindingFlags.Static) is { } p) return p.GetValue(null);
            var m = t.GetMethods(BindingFlags.Public | BindingFlags.Static).FirstOrDefault(x => x.Name == member && x.GetParameters().Length == args.Length);
            return m?.Invoke(null, args);
        }
        catch (Exception e) when (e is not OutOfMemoryException) { return null; }
    }

    public static bool Present => Api() is not null;

    static string Str(IReadOnlyList<ScriptValue> a, int i) => i < a.Count && a[i].Kind == ScriptKind.String ? a[i].String! : "";
    static double Num(IReadOnlyList<ScriptValue> a, int i, double fallback) =>
        i < a.Count && a[i].Kind == ScriptKind.Number && double.IsFinite(a[i].Number) ? a[i].Number : fallback;

    public static IReadOnlyList<HostFunction> Functions() =>
    [
        new("squad", "available", _ => ScriptValue.Of(Present)),
        new("squad", "ready", _ => ScriptValue.Of(Call("Ready") is true)),
        new("squad", "members", _ => ScriptValue.List(LabProbe.SquadMembers.Take(MaxRows).Select(m => ScriptValue.Of(m.Name)).ToArray())),
        new("squad", "rank", a => ScriptValue.Of(Call("Rank", Str(a, 0)) as string ?? "")),
        new("squad", "stats", a => Call("Stats", Str(a, 0)) is IReadOnlyDictionary<string, object> d && d.Count > 0 ? Plain.Of(d) : ScriptValue.Nil),
        new("squad", "battles", a =>
        {
            if (Call("Battles", Num(a, 0, 0)) is not IEnumerable<IReadOnlyDictionary<string, object>> rows) return ScriptValue.List([]);
            return ScriptValue.List(rows.Take(MaxRows).Select(r => Plain.Of(r)).ToArray());
        }),
    ];
}

/// <summary>flak.* : PZA's Stobe's Foundry (FoundryApi / AirCombatApi, found by name, no hard dependency).</summary>
public static class FoundryBridge
{
    const int MaxProbeMount = 64;
    static Type? s_type;
    static bool s_looked;

    static Type? Api()
    {
        if (!s_looked || s_type is null)
        {
            s_looked = true;
            s_type = ApiReader.FindLoaded("PZA.AirCombat.Meitou.FoundryApi", "PZAAirCombat.Meitou")
                  ?? ApiReader.FindLoaded("PZA.AirCombat.Meitou.AirCombatApi", "PZAAirCombat.Meitou")
                  ?? ApiReader.FindLoaded("PZA.StobesFoundry.Meitou.FoundryApi", "PZAStobesFoundry.Meitou");
        }
        return s_type;
    }

    public static bool Present => Api() is not null;

    /// <summary>Toggle Stobe's Foundry's FOUNDRY.EXE dock window via zero-dependency reflection (AirUi.Dock.Toggle).</summary>
    public static bool ToggleDock()
    {
        try
        {
            var ui = ApiReader.FindLoaded("PZA.AirCombat.Meitou.AirUi", "PZAAirCombat.Meitou")
                  ?? ApiReader.FindLoaded("PZA.StobesFoundry.Meitou.AirUi", "PZAStobesFoundry.Meitou");
            var dock = ui?.GetField("Dock", BindingFlags.Public | BindingFlags.Static)?.GetValue(null);
            if (dock is null) return false;
            var toggle = dock.GetType().GetMethod("Toggle", BindingFlags.Public | BindingFlags.Instance, Type.EmptyTypes);
            if (toggle is null) return false;
            toggle.Invoke(dock, null);
            return true;
        }
        catch (Exception e) when (e is not OutOfMemoryException) { return false; }
    }

    static int Version()
    {
        try { return Api()?.GetField("Version", BindingFlags.Public | BindingFlags.Static)?.GetValue(null) is int v ? v : 0; }
        catch (Exception e) when (e is not OutOfMemoryException) { return 0; }
    }

    static bool Aiming()
    {
        try { return Api()?.GetProperty("Aiming", BindingFlags.Public | BindingFlags.Static)?.GetValue(null) is true; }
        catch (Exception e) when (e is not OutOfMemoryException) { return false; }
    }

    static ScriptValue Mounts()
    {
        var t = Api();
        if (t is null) return ScriptValue.List([]);
        try
        {
            var mManning = t.GetMethod("Manning", BindingFlags.Public | BindingFlags.Static);
            var mPose = t.GetMethod("MountPose", BindingFlags.Public | BindingFlags.Static);
            var mReload = t.GetMethod("Reload", BindingFlags.Public | BindingFlags.Static);
            var mHit = t.GetMethod("HitChance", BindingFlags.Public | BindingFlags.Static);
            var mLead = t.GetMethod("LeadPoint", BindingFlags.Public | BindingFlags.Static);
            var mOnSpot = t.GetMethod("OnSpot", BindingFlags.Public | BindingFlags.Static);
            if (mPose is null) return ScriptValue.List([]);

            var gunners = new Dictionary<int, string>();
            if (mManning is not null)
            {
                foreach (var (cid, name) in LabProbe.SquadMembers)
                {
                    object?[] args = [cid, 0];
                    if (mManning.Invoke(null, args) is true && args[1] is int mid && mid > 0)
                        gunners.TryAdd(mid, name);
                }
            }

            var items = new List<ScriptValue>();
            for (int id = 1; id <= MaxProbeMount; id++)
            {
                object?[] poseArgs = [id, default(System.Numerics.Vector3), 0f, 0f];
                if (mPose.Invoke(null, poseArgs) is not true) continue;
                var pos = poseArgs[1] is System.Numerics.Vector3 v ? v : default;
                float yaw = poseArgs[2] is float y && float.IsFinite(y) ? y * (180f / MathF.PI) : 0f;
                float pitch = poseArgs[3] is float p && float.IsFinite(p) ? p * (180f / MathF.PI) : 0f;
                float reload = mReload?.Invoke(null, [id]) is float r && float.IsFinite(r) ? r : 0f;
                float hit = mHit?.Invoke(null, [id]) is float h && float.IsFinite(h) ? h : 0f;
                object?[] leadArgs = [id, default(System.Numerics.Vector3)];
                bool hasLead = mLead?.Invoke(null, leadArgs) is true;
                bool onSpot = mOnSpot?.Invoke(null, [id]) is true;
                bool manned = gunners.TryGetValue(id, out var gunner);

                items.Add(ScriptValue.Of(new KeyValuePair<ScriptValue, ScriptValue>[]
                {
                    new(ScriptValue.Of("Id"), ScriptValue.Of((double)id)),
                    new(ScriptValue.Of("Manned"), ScriptValue.Of(manned)),
                    new(ScriptValue.Of("Gunner"), ScriptValue.Of(gunner ?? "")),
                    new(ScriptValue.Of("Reload"), ScriptValue.Of((double)reload)),
                    new(ScriptValue.Of("HitChance"), ScriptValue.Of((double)hit)),
                    new(ScriptValue.Of("HasLead"), ScriptValue.Of(hasLead)),
                    new(ScriptValue.Of("OnSpot"), ScriptValue.Of(onSpot)),
                    new(ScriptValue.Of("X"), ScriptValue.Of((double)pos.X)),
                    new(ScriptValue.Of("Z"), ScriptValue.Of((double)pos.Z)),
                    new(ScriptValue.Of("YawDeg"), ScriptValue.Of((double)yaw)),
                    new(ScriptValue.Of("PitchDeg"), ScriptValue.Of((double)pitch)),
                }));
            }
            return ScriptValue.List([.. items]);
        }
        catch (Exception e) when (e is not OutOfMemoryException) { return ScriptValue.List([]); }
    }

    public static IReadOnlyList<HostFunction> Functions() =>
    [
        new("flak", "available", _ => ScriptValue.Of(Present)),
        new("flak", "version", _ => ScriptValue.Of((double)Version())),
        new("flak", "aiming", _ => ScriptValue.Of(Aiming())),
        new("flak", "mounts", _ => Mounts()),
    ];
}
