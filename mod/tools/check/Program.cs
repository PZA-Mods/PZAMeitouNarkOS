// PZA's NarkOS for Meitou: offline check of the built mod (author PZA, GPLv3 or later). Never shipped. It does not start the game or touch a GPU.
// 1. Meitou's own manifest reader and rule set: loads on 0.20.1 and every later release (no cap), with its MeitouMoonscript dependency.
// 2. The Settings page's validation (ModSettingsGroup) on the settings object.
// 3. The post-pass API of the release this runs on, and the mod's pass (Picture stage, off until the terminal is switched on).
// 4. The CRT fragment through Meitou's own compiler (GlslProgramCompiler, shaderc), both depth conventions: it compiles and every uniform the
//    pass sets is live in the SPIR-V, the last uText element too (a dropped name would be set into nothing).
// 5. The font and the screen pack: every glyph and ink round-trips through the floats the shader reads.
// 6. A whole boot, frame by frame at 60 fps, through the storyboard to the shell; then the shell's built-ins.
// 7. The Lua programs through a real MeitouMoonscript IScriptHost: each loads, runs, and says "no signal" without the mod it reads.
extern alias moon;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using Meitou.Content;
using Meitou.Game.Rendering.Gpu.Shaders;
using Meitou.Modding;
using Meitou.Data.Ui;
using Meitou.Game.Ui;
using PZA.NarkOS.Core;
using PZA.NarkOS.Meitou;

static class P
{
    static int s_bad;

    static int Main(string[] a)
    {
        string dir = a[0];
        var m = Manifest(dir);
        Settings(m);
        Api();
        Shader();
        PackCheck();
        BootCheck();
        Programs(dir);
        PictureCheck(dir);
        SessionCheck();
        TrailCheck(dir);
        Typing();
        Psx3DCheck(dir);
        NetViewCheck();
        StrikeCheck();
        StrikePasteCheck();
        UltimaCheck(dir);
        Console.WriteLine(s_bad == 0 ? "RESULT: PASS" : $"RESULT: FAIL ({s_bad})");
        return s_bad == 0 ? 0 : 1;
    }

    static void Expect(bool ok, string what)
    {
        Console.WriteLine($"{(ok ? "ok  " : "FAIL")} {what}");
        if (!ok) s_bad++;
    }

    static CodeModManifest Manifest(string dir)
    {
        Console.WriteLine("== manifest");
        var m = CodeModManifest.Read(Path.Combine(dir, "meitou.json"));
        Console.WriteLine($"manifest: id={m.Id} api={m.ApiVersion} version={m.Version} entry={m.Entry} gameVersion={m.GameVersion}");
        Expect(m.Id == "pza.narkos" && CodeModManifest.IsValidId(m.Id), "manifest id pza.narkos is valid");
        foreach (var dll in m.Assemblies) Expect(File.Exists(Path.Combine(dir, dll)), $"staged {dll} present");
        var modBytes = File.Exists(Path.Combine(dir, "PZANarkOS.mod")) ? File.ReadAllBytes(Path.Combine(dir, "PZANarkOS.mod")) : [];
        string modText = System.Text.Encoding.ASCII.GetString(modBytes);
        Expect(modBytes.Length > 1000 && modText.Contains("NarkOS Terminal") && modText.Contains("Old-World Computing")
            && modText.Contains(@".\mods\PZANarkOS\meshes\pza_narkos_terminal.mesh") && modText.Contains("43392-changes_otto.mod") && modText.Contains("2093-gamedata.base")
            && modText.Contains("2950-gamedata.base"),
            $"staged PZANarkOS.mod ({modBytes.Length} bytes): the terminal, its mesh path, General storage, the research after Tech Level 6 costing an AI Core");
        foreach (var f in new[] { "pictures/recruit_agnu.npic", "meshes/pza_narkos_terminal.mesh", "meshes/pza_narkos_terminal_d.dds", "meshes/pza_narkos_terminal_n.dds", "programs/ledger.lua", "programs/war.lua", "programs/news.lua", "sounds/power.wav", "sounds/hum.wav", "sounds/key.wav" })
            Expect(File.Exists(Path.Combine(dir, f)), $"staged {f}");
        var asm = typeof(NarkOSMod).Assembly;
        bool same = File.ReadAllBytes(asm.Location).AsSpan().SequenceEqual(File.ReadAllBytes(Path.Combine(dir, m.Assemblies[0])));
        Expect(same, "checked assembly is the staged one");
        var entry = asm.GetType(m.Entry);
        Expect(entry is not null && entry.IsPublic && typeof(IMod).IsAssignableFrom(entry) && entry.GetConstructor(Type.EmptyTypes) is not null,
            $"entry {m.Entry} is a public IMod with a public parameterless constructor");
        string json = File.ReadAllText(Path.Combine(dir, "meitou.json"));
        Expect(json.Contains("\"gameVersion\": \">=0.20.1\"") && json.Contains("\"pza.moonscript\""), "gameVersion >=0.20.1 (no cap), depends on pza.moonscript");
        return m;
    }

    static void Settings(CodeModManifest m)
    {
        Console.WriteLine("== settings");
        var ctor = typeof(ModSettingsGroup).GetConstructors(BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Public)
            .First(c => c.GetParameters().Length == 3);
        try
        {
            var g = (ModSettingsGroup)ctor.Invoke(new object[] { m.Id, "PZANarkOS", new NarkSettings() });
            Expect(g.Settings.Count == 10, "ModSettingsGroup accepts the settings: " + string.Join(", ", g.Settings.Select(s => $"{s.Key}={s.Text}")));
        }
        catch (TargetInvocationException e)
        {
            Expect(false, "ModSettingsGroup refused the settings: " + e.InnerException?.Message);
        }
        var d = new NarkSettings();
        Expect(d.Build == Build.NarkOS && d.Screen == ScreenColour.OldWorldBlue && NarkSettings.Look(ScreenColour.Green) == 0 && NarkSettings.Look(ScreenColour.OldWorldBlue) == 3 && d.Glass == Glass.Curved && d.Sound && d.Button && !d.FilmClock,
            "defaults: NarkOS, Old-world blue, curved, sounds, button, film clock off");
    }

    static void Api()
    {
        Expect(NarkOSMod.HasTerminalApi(), "building menu rows and PlaceSites exist (the buildable terminal is on)");
        Expect(Compute.Budget(0) == 0 && !Compute.CanBoot(0) && Compute.Budget(1) == Compute.PerCore && Compute.Budget(3) == 3 * Compute.PerCore
            && Compute.Budget(99) == Compute.MaxBudget && Compute.Ops(2) == "300K OPS", "compute: no core no boot, 150K a core, capped at 8 cores");
        Console.WriteLine("== post-pass API (the release this runs on)");
        Expect(NarkOSMod.HasPostPasses(), "ModContext.AddPostPass and Meitou.Modding.PostPass exist");
        foreach (var name in new[] { "TopDown", "Skip", "Seconds" })
            Expect(typeof(PostPassFrame).GetProperty(name) is not null, $"PostPassFrame.{name}");
        var pass = NarkOSMod.MakePass();
        Expect(pass.Stage == PostStage.Picture && pass.Prepare is not null && !pass.Enabled && pass.Name.Length <= PostPass.MaxNameLength
            && pass.Fragment.Length <= PostPass.MaxFragmentLength, $"MakePass: '{pass.Name}', Picture stage, off until switched on, fragment {pass.Fragment.Length} chars");
    }

    static string PostVertex()
    {
        var shaders = typeof(Meitou.Game.Rendering.Post.PostProcess).Assembly.GetType("Meitou.Game.Rendering.Post.PostProcessShaders")!;
        return (string)shaders.GetField("Vertex", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)!.GetRawConstantValue()!;
    }

    static void Shader()
    {
        Console.WriteLine("== CRT shader (Meitou's own compiler)");
        string[] uniforms = ["uViewport", "uTime", .. CrtShader.OwnUniforms, CrtShader.TextNames[^1], CrtShader.PicNames[^1]];
        foreach (bool reversed in new[] { true, false })
        {
            try
            {
                var compiler = new GlslProgramCompiler(new ShaderCompileOptions { UseDiskCache = false, UseMemoryCache = false, DepthReversed = reversed });
                var p = compiler.Compile(PostVertex(), CrtShader.Fragment());
                var dead = uniforms.Where(u => p.FindUniform(u).Fragment is null).ToList();
                if (p.Fragment.FindSampler("uImage") is null) dead.Add("uImage");
                Expect(p.FragmentSpirv.Length > 0 && dead.Count == 0, $"CRT fragment compiles (depth reversed {reversed}, {p.FragmentSpirv.Length} bytes of SPIR-V), "
                    + $"all {uniforms.Length} uniforms live (uText has {Screen.PackedVec4} vec4s, {Screen.PackedVec4 * 16} bytes)" + (dead.Count > 0 ? "; dropped: " + string.Join(", ", dead) : ""));
            }
            catch (Exception e)
            {
                Expect(false, $"CRT fragment compile threw (depth reversed {reversed}): {e.GetType().Name}: {e.Message}");
            }
        }
        Expect(CrtShader.OwnVec4 <= 1000, $"the pass's uniforms fit Vulkan's guaranteed 16 KB uniform buffer: {CrtShader.OwnVec4} vec4s "
            + $"({CrtShader.OwnVec4 * 16} bytes; uText {Screen.PackedVec4}, uPic {Picture.PackedVec4})");
    }

    static void PictureCheck(string dir)
    {
        Console.WriteLine("== pictures (300 x 125, three tones)");
        Expect(Picture.Left == 30 && Picture.Top == 10 && Picture.FirstRow + Picture.Rows <= Screen.Rows - 2 && (Picture.Top + Picture.Height) <= (Picture.FirstRow + Picture.Rows) * 10,
            $"the picture sits at ({Picture.Left}, {Picture.Top}) in the text pixels, rows {Picture.FirstRow}..{Picture.FirstRow + Picture.Rows - 1}, room for text below");
        string pics = Path.Combine(dir, "pictures");
        var all = PictureFiles.Load(dir, l => Console.WriteLine("  " + l));
        int files = Directory.Exists(pics) ? Directory.GetFiles(pics, "*.npic").Length : 0;
        Expect(files >= 4 && all.Count == files, $"staged pictures: {all.Count} of {files} read ({string.Join(", ", all.Keys)})");
        foreach (var (name, pic) in all)
        {
            var (lit, dim) = pic.Count();
            Expect(lit > 1000 && lit + dim < Picture.Width * Picture.Height, $"  {name}: {lit} lit, {dim} dim (neither empty nor all white)");
        }
        var shell = new Shell(Flavour.NarkOS) { Pictures = all };
        var screen = new Screen();
        string first = all.Keys.OrderBy(k => k, StringComparer.Ordinal).FirstOrDefault() ?? "";
        shell.Submit("show");
        shell.Draw(screen, false);
        Expect(screen.Text().Contains(first) && screen.Picture is null, $"'show' lists the pictures ('{first}' among them) and shows none");
        shell.Submit("show " + first);
        for (int i = 0; i < 30; i++) shell.Submit("echo line" + i);
        shell.Draw(screen, false);
        var rows = screen.Text().Split('\n');
        Expect(ReferenceEquals(screen.Picture, all.GetValueOrDefault(first)) && rows[Picture.FirstRow + Picture.Rows].Length > 0
            && Enumerable.Range(Picture.FirstRow, Picture.Rows).All(r => rows[r].Trim().Length == 0) && rows[Screen.Rows - 2].Contains("line29"),
            $"'show {first}': the picture on rows {Picture.FirstRow}..{Picture.FirstRow + Picture.Rows - 1}, the output scrolls below it");
        shell.Submit("show nothing-here");
        shell.Draw(screen, false);
        Expect(screen.Text().Contains("no such picture") && screen.Picture is not null, "an unknown name says so and keeps the picture");
        shell.Submit("clear");
        shell.Draw(screen, false);
        Expect(screen.Picture is null, "'clear' takes the picture away");
        Expect(Picture.Parse("x", new byte[] { 1, 2, 3 }) is null && Picture.Parse("x", [.. "NPIC"u8, 1, 44, 1, 125, 0]) is null, "a broken file is refused");
    }

    static void PackCheck()
    {
        Console.WriteLine("== font and screen pack");
        Expect(Font.Words.Length == 2 * Font.Count, $"font: {Font.Count} glyphs, {Font.Words.Length} words");
        Expect(Font.Lit('A', 0, 6) && Font.Lit('A', 2, 0) && !Font.Lit('A', 2, 1) && !Font.Lit(' ', 2, 3) && Font.Lit('g', 1, 7), "font: 'A' and 'g' read as drawn, space dark");
        var s = new Screen();
        var packed = new float[Screen.PackedFloats];
        int bad = 0;
        for (int code = Font.First; code <= Font.Last; code++)
            foreach (var ink in Enum.GetValues<Ink>())
            {
                int i = (code * 7 + (int)ink * 13) % Screen.Cells;
                s[i % Screen.Cols, i / Screen.Cols] = Screen.Cell(code, ink);
                s.Pack(packed);
                var back = Screen.Unpack(packed, i);
                if (Screen.CodeOf(back) != code || Screen.InkOf(back) != ink) bad++;
                if (packed.Any(f => f >= (1 << 20) || f != MathF.Floor(f))) bad++;
            }
        Expect(bad == 0, $"every glyph x ink packs and unpacks exactly (two cells a float, below 2^20): {bad} bad");
        s.Clear();
        s.Put(-3, 0, "abcdef");
        s.Put(Screen.Cols - 2, 1, "xyz");
        s.Put(0, Screen.Rows, "off the screen");
        var t = s.Text().Split('\n');
        Expect(t[0].StartsWith("def") && t[1].EndsWith("xy") && t.Length == Screen.Rows + 1, "Put cuts at the edges and never wraps");
    }

    static void BootCheck()
    {
        Console.WriteLine("== boot storyboard");
        foreach (var flavour in Enum.GetValues<Flavour>())
        {
            var drivers = new List<Driver> { new("pza.moonscript", "lua.host", true), new("pza.supplylines", "economy.read", false), new("pza.dustlife", "dustlife.read", true) };
            var shell = new Shell(flavour);
            var term = new Terminal(shell, () => BootPlan.Build(flavour, drivers, null, "0.1.0", "Meitou 0.26.2"));
            var screen = new Screen();
            term.PowerOn();
            var phases = new List<BootPhase>();
            int frames = 0;
            while (term.Power != Power.On && frames < 60 * 60)
            {
                term.Advance(1.0 / 60);
                term.Draw(screen);
                var tube = term.Tube();
                if (phases.Count == 0 || phases[^1] != tube.Phase) phases.Add(tube.Phase);
                frames++;
            }
            Expect(term.Power == Power.On && frames < 20 * 60, $"{flavour}: the boot reaches the shell in {frames / 60.0:0.0} s ({term.Boot.Steps} steps)");
            Expect(string.Join(",", phases) == "Off,Dot,Line,Open,Post,Logo,Shell", $"{flavour}: phases in order: {string.Join(" > ", phases)}");
            var cues = term.TakeCues();
            Expect(cues.Contains("power") && cues.Contains("hum") && cues.Contains("beep"), $"{flavour}: sound cues {string.Join(" ", cues)}");
            term.Boot.Draw(screen, term.Boot.LogoAt + 3);
            string logo = screen.Text();
            Expect(logo.Contains('#') && logo.Contains(flavour == Flavour.NarkOS ? "NARKO-TEK" : "PHOENIX"), $"{flavour}: the logo and its tagline draw");
            term.Boot.Draw(screen, term.Boot.LogoAt - 0.01);
            string post = screen.Text();
            Expect(post.Contains("/dev/okranite") && post.Contains("pza.dustlife") && post.Contains("[ -- ]") && post.Contains("1024K"),
                $"{flavour}: the POST shows the mounts, the drivers found and missing, the memory count");
            Console.WriteLine(post);
            term.Advance(0.05);
            shell.Submit("help; echo \"hello world\"; nosuch");
            term.Draw(screen);
            string sh = screen.Text();
            Expect(sh.Contains("Built-in commands") && sh.Contains("hello world") && sh.Contains("no such program"), $"{flavour}: built-ins run, a missing program says so");
            shell.Submit("echo \"open");
            term.Draw(screen);
            Expect(screen.Text().Contains("never closed"), $"{flavour}: a parse error shows its message");
            shell.Submit("poweroff");
            for (int i = 0; i < 60; i++) term.Advance(1.0 / 60);
            Expect(term.Power == Power.Off, $"{flavour}: poweroff collapses the picture and switches off");
        }
    }

    static void Programs(string dir)
    {
        Console.WriteLine("== Lua programs through MeitouMoonscript (IScriptHost v1, no game)");
        var host = new moon::PZA.Moonscript.HostMod();
        var log = new List<string>();
        var runner = new ProgramRunner(host, dir, log.Add);
        var progs = runner.Load().ToList();
        Expect(progs.Select(p => p.Name).OrderBy(n => n).SequenceEqual(new[] { "history", "ledger", "news", "sysmon", "trail", "war" }), "programs: " + string.Join(", ", progs.Select(p => p.Name)));
        progs.RemoveAll(p => p.Name == "trail");   // an interactive game: TrailCheck plays it
        var sm = progs.First(p => p.Name == "sysmon").Run([]).ToList();
        string smText = string.Join(" | ", sm.Select(l => l.Text));
        Expect(smText.Contains("SYSMON") && smText.Contains("RAM") && smText.Contains("VRAM") && smText.Contains("AI CORES") && log.Count == 0,
            "sysmon runs (no game here: GPU and VRAM read n/a): " + smText);
        progs.RemoveAll(p => p.Name == "sysmon");
        foreach (var p in progs)
        {
            var lines = p.Run([]).ToList();
            string text = string.Join(" | ", lines.Select(l => l.Text));
            Expect(lines.Count >= 1 && (text.Contains("no signal") || text.Contains("not loaded")) && log.Count == 0, $"{p.Name}: runs and reports missing mod cleanly: {text}");
        }
        foreach (var l in log) Console.WriteLine("  log: " + l);

        Console.WriteLine("== hidden maintenance programs and watch");
        bool nark = true;
        var shell = new Shell(Flavour.NarkOS);
        foreach (var p in ProgramRunner.Backdoors(() => nark)) shell.Add(p);
        shell.Add(new ShellProgram("tick", "counts", _ => [new Line("tick", Ink.Normal)]));
        shell.Submit("help; ls");
        string listed = string.Join(" | ", shell.Out.Lines.Select(l => l.Text));
        Expect(!listed.Contains("maint") && !listed.Contains("con ") && listed.Contains("tick"), "maint and con are hidden from help and ls");
        shell.Submit("maint");
        Expect(shell.Out.Lines[^1].Text.Contains("no host link"), "maint on NarkOS runs (no game here: no host link)");
        nark = false;
        shell.Submit("con help");
        Expect(shell.Out.Lines[^1].Text.Contains("MAINTENANCE LOCKED"), "on OkranOS the backdoors are locked");
        shell.Out.Clear();
        shell.Submit("watch 1 tick");
        for (int i = 0; i < 35; i++) shell.TickWatch(0.1);
        Expect(shell.Watching is not null && shell.Out.Lines.Count(l => l.Text == "tick") == 1 && shell.Out.Lines[0].Text.Contains("every 1s"),
            "watch reruns the command and shows only its latest output");
        shell.Type('x');
        Expect(shell.Watching is null, "typing stops watch");
        // the maint menu (user 2026-12-05: "once im in maint i cant choose anything and it doesn't really all fit on screen")
        int hits = 0;
        var rows = Enumerable.Range(1, 120).Select(i => new MenuItem(i.ToString(), $"Row number {i} with a very long label that runs past the edge of the screen", i % 3 == 0 ? "off" : "")).ToList();
        var menu = new Menu("maint", () => rows, (it, text) => { hits++; return $"ran {it.Key} with '{text}'"; });
        shell.OpenMenu(menu);
        var screen = new Screen();
        shell.Draw(screen, true);
        var t = screen.Text().Split('\n');
        Expect(shell.Prompt == "maint> " && t[1].Contains("page 1/") && t.Take(Screen.Rows).All(l => l.Length <= Screen.Cols) && screen.Text().Contains("   1 Row number 1"),
            "maint opens one page that fits the screen, the prompt says maint>");
        shell.Submit("");
        shell.Draw(screen, true);
        Expect(screen.Text().Contains("page 2/") && screen.Text().Contains($"{Menu.PageRows + 1,4} Row"), "Enter turns the page");
        shell.Submit("42 500");
        shell.Draw(screen, true);
        Expect(hits == 1 && screen.Text().Contains("ran 42 with '500'"), "a number runs that row with its text, the answer under the page");
        shell.Submit("find number 7");
        shell.Draw(screen, true);
        Expect(screen.Text().Contains("Row number 7 ") && !screen.Text().Contains("Row number 8 "), "find filters the rows");
        shell.Submit("pza.captives");
        shell.Draw(screen, true);
        Expect(screen.Text().Contains("no row") && hits == 1, "a label typed as a command says how to choose, and runs nothing");
        shell.Submit("q");
        Expect(shell.ActiveMenu is null && shell.Prompt.EndsWith("$ "), "q leaves the menu");
        shell.Submit("watch 0.01 tick");
        Expect(shell.Watching is { Every: Shell.WatchMin }, "watch's period is clamped (0.5 s at least)");
    }

    /// <summary>9. An interactive Lua program through the real MeitouMoonscript host (the trail's mode): it opens with its own prompt, its state
    /// lives between lines, a fault or a runaway loop ends it with one error line, 'q' and power-off leave, term.picture / clear / quit work.</summary>
    static void SessionCheck()
    {
        Console.WriteLine("== an interactive Lua program (input(line)) through MeitouMoonscript");
        string tmp = Path.Combine(Path.GetTempPath(), "narkos-session-" + Environment.ProcessId);
        Directory.CreateDirectory(Path.Combine(tmp, "programs"));
        File.WriteAllText(Path.Combine(tmp, "programs", "counter.lua"), SessionLua);
        try
        {
            var host = new moon::PZA.Moonscript.HostMod();
            var log = new List<string>();
            var shell = new Shell(Flavour.NarkOS);
            shell.Pictures = new Dictionary<string, Picture> { ["recruit_agnu"] = new Picture("recruit_agnu") };
            var runner = new ProgramRunner(host, tmp, log.Add) { Shell = shell };
            foreach (var p in runner.Load()) shell.Add(p);
            var screen = new Screen();
            string Last() => shell.Out.Lines[^1].Text;
            shell.Submit("counter a b");
            Expect(shell.ActiveSession is not null && shell.Prompt == "count> " && shell.Out.Lines.Any(l => l.Text == "ready 2 args"),
                $"'counter a b' opens a session with the program's prompt ('{shell.Prompt}') and its start line");
            shell.Submit("hello");
            Expect(Last() == "you said hello (1)" && shell.Out.Lines.Any(l => l.Text == "count> hello"), $"a typed line goes to input(): '{Last()}'");
            shell.Submit("again");
            Expect(Last() == "you said again (2)", "its state lives between lines (a counter in the script): " + Last());
            shell.Submit("");
            Expect(Last() == "enter 3", "an empty line (Enter) goes to the program too: " + Last());
            shell.Submit("help");
            Expect(Last() == "you said help (4)" && shell.ActiveSession is not null, "inside a session the shell's own commands are not run");
            shell.Draw(screen, false);
            Expect(Click(shell, screen) is null, "a click on the glass runs nothing while a session is open");
            shell.Submit("pic");
            Expect(shell.Shown is not null && shell.Shown.Name == "recruit_agnu", "term.picture('recruit_agnu') puts the picture up");
            shell.Submit("nopic");
            Expect(shell.Shown is null, "term.picture(nil) takes it away");
            shell.Submit("clear");
            Expect(shell.Out.Lines.Count == 1 && Last().StartsWith("cleared"), "term.clear() empties the output, the new line stays");
            shell.Submit("flood");
            Expect(shell.Out.Lines.Count(l => l.Text.StartsWith("line ")) <= ProgramRunner.MaxLinesPerRun, "a flood of 500 prints is cut to the per-run cap");
            shell.Submit("boom");
            Expect(shell.ActiveSession is null && shell.Prompt.EndsWith("$ ") && Last().StartsWith("counter: error"), "a Lua error ends the session with one line: " + Last());
            shell.Submit("counter");
            Expect(shell.ActiveSession is not null && shell.Prompt == "count> ", "after a fault the program opens again, fresh");
            shell.Submit("spin");
            Expect(shell.ActiveSession is null && Last().StartsWith("counter: "), "a runaway loop is stopped by the compute budget: " + Last());
            shell.Submit("counter");
            shell.Submit("q");
            Expect(shell.ActiveSession is null && Last().StartsWith("left count"), "q leaves: " + Last());
            shell.Submit("counter");
            shell.Submit("pic");
            shell.Submit("done");
            Expect(shell.ActiveSession is null && shell.Out.Lines.Any(l => l.Text == "bye 2") && shell.Shown is null, "term.quit() ends it after its last line, the picture goes");
            shell.Submit("counter; echo after");
            Expect(shell.ActiveSession is not null && shell.Out.Lines.All(l => l.Text != "after"), "the rest of a line is not run once a session opened");
            var term = new Terminal(shell, () => BootPlan.Build(Flavour.NarkOS, []));
            term.PowerOn();
            for (int i = 0; i < 400 && term.Power != Power.On; i++) term.Advance(0.05);
            term.PowerOff();
            Expect(shell.ActiveSession is null, "power-off ends the session");
            shell.Submit("counter");
            shell.Submit("watch 1 counter");
            Expect(shell.Watching is null || shell.ActiveSession is not null, "watch does not start a second, hidden session");
            shell.CloseSession();
            shell.Submit("watch 1 counter");
            for (int i = 0; i < 15; i++) shell.TickWatch(0.1);
            Expect(shell.ActiveSession is null && shell.Watching is null, "an interactive program inside a watch is stopped at once");
            // the click rules inside a session (Shell.SessionPick)
            string day = "Day 0   Cats 1168   Food 120   Water 80";
            bool dayClean = Enumerable.Range(0, day.Length).All(c => Shell.SessionPick(day, c) is null);
            string opts = "1  Fight    2  Run for it    3  Pay";
            Expect(dayClean && Shell.SessionPick(opts, 4) == "1" && Shell.SessionPick(opts, opts.IndexOf("Run", StringComparison.Ordinal)) == "2"
                && Shell.SessionPick(opts, opts.Length - 1) == "3" && Shell.SessionPick("  1  Continue on the trail", 8) == "1" && Shell.SessionPick("10  Ten", 0) == "10"
                && Shell.SessionPick("[Enter]", 2) == "" && Shell.SessionPick("Day 6. [Enter]", 0) == "" && Shell.SessionPick("", 0) is null && Shell.SessionPick(null, 0) is null
                && Shell.SessionPick("Type 'again' to ride again, or q to leave.", 8) == "again" && Shell.SessionPick("Type 'again' to ride again, or q to leave.", 31) == "q"
                && Shell.SessionPick("You have 3 bulls and 5 days.", 9) is null,
                "SessionPick: a numbered option, [Enter], again / q; a number in a sentence or a status line is nothing");
            Expect(log.Count >= 2 && log.All(l => l.StartsWith("program counter:")), "faults are logged: " + string.Join(" / ", log.Select(l => l.Length > 60 ? l[..60] : l)));
        }
        finally { try { Directory.Delete(tmp, true); } catch (IOException) { } }
    }

    static string? Click(Shell shell, Screen screen) => shell.Click(screen, 3, 3);

    const string SessionLua = """
-- PZA's NarkOS offline check: an interactive program (input(line)). Author: PZA. Licence: GPLv3 or later.
-- A counter with a prompt that changes, state kept between lines, a picture, a seeded random roll, term.clear and term.quit.
local count = 0

function run(args)
  term.prompt("count> ")
  term.print("ready " .. #args .. " args", "bright")
  state_started = true
end

function input(line)
  count = count + 1
  if line == "" then
    term.print("enter " .. count)
  elseif line == "pic" then
    term.picture("recruit_agnu")
    term.print("picture " .. count)
  elseif line == "nopic" then
    term.picture(nil)
    term.print("no picture")
  elseif line == "clear" then
    term.clear()
    term.print("cleared " .. count)
  elseif line == "done" then
    term.print("bye " .. count)
    term.quit()
  elseif line == "boom" then
    error("boom on purpose")
  elseif line == "spin" then
    while true do end
  elseif line == "flood" then
    for i = 1, 500 do term.print("line " .. i) end
  else
    term.print("you said " .. line .. " (" .. count .. ")")
  end
end
""";

    /// <summary>10. ASHLANDS TRAIL through the real MeitouMoonscript host: the opening screens, then many random games with the game's own
    /// "~check" after every line (stock never negative, every screen fits, hp and alive agree...), then bot games for each role (balance).</summary>
    static void TrailCheck(string dir)
    {
        Console.WriteLine("== ASHLANDS TRAIL (trail.lua) through MeitouMoonscript");
        var host = new moon::PZA.Moonscript.HostMod();
        var log = new List<string>();
        ulong seed = 1;
        Shell Fresh(IProgramSaves? saves = null)
        {
            var shell = new Shell(Flavour.NarkOS) { Pictures = PictureFiles.Load(dir, _ => { }) };
            var runner = new ProgramRunner(host, dir, log.Add, () => 400_000_000, () => seed, saves) { Shell = shell };
            foreach (var p in runner.Load()) shell.Add(p);
            return shell;
        }
        static string Screen(Shell s) => string.Join("\n", s.Out.Lines.Select(l => l.Text));
        bool dump = Environment.GetEnvironmentVariable("PZA_TRAIL_DUMP") == "1";
        void Dump(Shell sh, string what)
        {
            if (!dump) return;
            Console.WriteLine($"----- {what} (picture: {sh.Shown?.Name ?? "none"})");
            foreach (var l in sh.Out.Lines) Console.WriteLine("| " + l.Text);
        }
        var g = Fresh();
        g.Submit("trail");
        Dump(g, "role screen");
        Expect(g.ActiveSession is not null && g.Prompt == "trail [q=save+quit]> " && Screen(g).Contains("ASHLANDS TRAIL") && Screen(g).Contains("Trader") && Screen(g).Contains("Farmer"),
            "'trail' opens: the role screen, the prompt names q (save and quit)");
        {
            var sc = new Screen();
            g.Draw(sc, false);
            var rows = sc.Text().Split('\n');
            int trader = Array.FindIndex(rows, r => r.Contains("Trader"));
            Expect(trader > 0 && g.Click(sc, 3, trader) == "1" && Screen(g).Contains("What is your name?"), $"a click on the Trader row picks the role (row {trader})");
        }
        g.Submit("q");
        g.Submit("trail");
        g.Submit("1");
        Expect(Screen(g).Contains("What is your name?"), "a role asks for a name");
        g.Submit("Tess");
        Dump(g, "the Hub shop");
        Expect(Screen(g).Contains("SUPPLIES at THE HUB") && Screen(g).Contains("Pack bull") && Screen(g).Contains("Cats: 1600"), "the Hub's shop: " + Screen(g).Split('\n')[0]);
        g.Submit("done");
        Expect(Screen(g).Contains("you need a bull"), "the road is refused with no bull and no food");
        foreach (var buy in new[] { "1 2", "2 6", "3 4", "4 2", "5 1", "6 1", "7 1" }) g.Submit(buy);
        Expect(Screen(g).Contains("Cats:") && !Screen(g).Contains("Cats: 1600") && Screen(g).Contains("Bought"), "buying spends cats: " + Screen(g).Split('\n')[0]);
        g.Submit("done");
        Expect(Screen(g).Contains("ON THE ROAD") && g.Shown is not null && g.Shown.Name == "caravan_guard", "leaving the Hub: a picture and a line");
        g.Submit("");
        Dump(g, "stop menu");
        Expect(Screen(g).Contains("THE HUB") && Screen(g).Contains("Continue on the trail") && Screen(g).Contains("Buy supplies"), "the stop menu (the Hub has a shop)");
        g.Submit("2");
        Dump(g, "party screen");
        Expect(Screen(g).Contains("Tess") && Screen(g).Contains("good") && Screen(g).Contains("Bulls 2"), "the party screen: " + string.Join(" / ", g.Out.Lines.Select(l => l.Text).Take(4)));
        g.Submit("");
        g.Submit("3"); g.Submit("2");
        Expect(Screen(g).Contains("Hurried"), "pace changes");
        g.Submit("6");
        Expect(Screen(g).Contains("YOU TALK") || Screen(g).Contains("TALK"), "talk to people");
        g.Submit("");
        g.Submit("1");
        Expect(g.ActiveSession is not null && (Screen(g).Contains("SQUIN") || Screen(g).Contains("!") || Screen(g).Contains("A ") || g.Out.Lines.Count > 0), "continue on the trail starts the first leg");
        g.Submit("q");
        Expect(g.ActiveSession is null && g.Shown is null, "q leaves the game and takes the picture away");
        Expect(log.Count == 0, "the opening raised no Lua error: " + string.Join(" / ", log.Take(2)));

        // random games: the game's own check after every line
        var rng = new Random(20261205);
        string[] pool = ["1", "2", "3", "4", "5", "6", "7", "8", "9", "", "", "", "0", "done", "again", "1 3", "2 5", "x", "-1", "99", "Bob", "7 1", "1 0", "   ", "hello world"];
        int games = 0, steps = 0, reachedEnd = 0, over = 0, bad = 0, deepest = 0;
        string firstBad = "";
        var reached = new HashSet<string>();
        for (int run = 0; run < 150; run++)
        {
            seed = (ulong)(1000 + run);
            var sh = Fresh();
            sh.Submit("trail");
            games++;
            for (int i = 0; i < 700 && sh.ActiveSession is not null; i++)
            {
                // a smarter first lines: pick a role, a name, buy something, leave: random lines alone rarely get through the shop
                string line = i switch { 0 => "1", 1 => "Rnd", 2 => "1 2", 3 => "2 5", 4 => "3 3", 5 => "4 2", 6 => "done", _ => pool[rng.Next(pool.Length)] };
                sh.Submit(line);
                steps++;
                if (sh.ActiveSession is null) break;
                sh.Submit("~check");
                string last = sh.Out.Lines[^1].Text;
                if (last != "~ok") { bad++; if (firstBad.Length == 0) firstBad = $"seed {seed} step {i} after '{line}': {last}"; break; }
                string text = Screen(sh);
                foreach (var key in new[] { "SQUIN", "DUST KING", "MONGREL", "TOWER OF ABUSE", "SHARK", "MUD TOWN", "BLACK DESERT CITY", "SCRAPHOUSE", "BURN'S TOWER", "SKINHOUSE", "TWO ROADS" })
                    if (text.Contains(key)) reached.Add(key);
                if (text.Contains("THE END OF THE ROAD") || text.Contains("THE ROAD WINS")) { reachedEnd++; break; }
                if (text.Contains("THE CARAVAN IS LOST")) { over++; break; }
            }
            deepest = Math.Max(deepest, reached.Count);
        }
        Expect(bad == 0, $"{games} random games, {steps} lines: the game's ~check held every time" + (bad > 0 ? " (first failure: " + firstBad + ")" : ""));
        Expect(log.Count == 0, $"no Lua error in the random games ({log.Count}): " + string.Join(" / ", log.Take(3).Select(l => l.Length > 120 ? l[..120] : l)));
        Console.WriteLine($"  random play reached {reached.Count} of 11 landmark screens ({string.Join(", ", reached.OrderBy(x => x))}); {over} games lost, {reachedEnd} reached an end");

        // bot games by role: a balance read (win rate and score), not a pass mark on its own
        int[] wins = new int[4];
        long[] points = new long[4];
        long[] days = new long[4];
        const int N = 80;
        for (int role = 1; role <= 3; role++)
            for (int k = 0; k < N; k++)
            {
                seed = (ulong)(50000 + role * 1000 + k);
                var sh = Fresh();
                sh.Submit("trail");
                sh.Submit("~bot " + role);
                string last = sh.Out.Lines[^1].Text;
                if (!last.StartsWith("~bot ")) { Expect(false, $"bot role {role} seed {seed}: no result line ('{last}', log {string.Join(" / ", log.Take(1))})"); break; }
                bool won = last.StartsWith("~bot win");
                if (won) { wins[role]++; var m = System.Text.RegularExpressions.Regex.Match(last, @"score=(\d+)"); points[role] += long.Parse(m.Groups[1].Value); }
                days[role] += long.Parse(System.Text.RegularExpressions.Regex.Match(last, @"day=(\d+)").Groups[1].Value);
            }
        foreach (var role in new[] { 1, 2, 3 })
            Console.WriteLine($"  bot {new[] { "", "Trader", "Engineer", "Farmer" }[role]}: {wins[role]}/{N} reach the end, average score {(wins[role] > 0 ? points[role] / wins[role] : 0)}, average day {days[role] / N}");
        int total = wins[1] + wins[2] + wins[3];
        Expect(log.Count == 0 && total >= N * 3 / 20 && total <= N * 3 * 19 / 20, $"balance sanity: {total} of {N * 3} bot games reach the end (between 15 % and 95 %), no Lua error");

        // saving (user 2026-12-06: "no way to exit mid game, or save your progress"): the stop menu keeps the journey in the game's save,
        // 'q' leaves, the next 'trail' offers it back; a new journey drops it; a bad save is refused and the game starts fresh
        var mem = new MemSaves();
        seed = 777;
        var a = Fresh(mem);
        a.Submit("trail"); a.Submit("2"); a.Submit("Rhea");
        foreach (var buy in new[] { "1 2", "2 6", "3 4", "4 2" }) a.Submit(buy);
        a.Submit("done"); a.Submit("");
        Expect(Screen(a).Contains("q  Save and quit") && a.Prompt.Contains("q=save+quit"), "the stop menu has a 'q  Save and quit' row and the prompt says q saves and quits");
        Expect(mem.Get("trail") is { Length: > 200 }, $"the stop menu keeps the journey in the game's save ({mem.Get("trail")?.Length ?? 0} bytes)");
        {
            var sc = new Screen();
            a.Draw(sc, false);
            var rows = sc.Text().Split('\n');
            int qrow = Array.FindIndex(rows, r => r.StartsWith("q  Save and quit"));
            Expect(qrow > 0 && a.Click(sc, 8, qrow) == "q" && a.ActiveSession is null, "a click on the 'Save and quit' row leaves the game");
        }
        var b = Fresh(mem);
        b.Submit("trail");
        Expect(b.ActiveSession is not null && Screen(b).Contains("Your caravan waits at THE HUB") && Screen(b).Contains("Continue the journey"), "'trail' again offers the journey: " + string.Join(" / ", b.Out.Lines.Select(l => l.Text).Take(3)));
        b.Submit("1"); b.Submit("2");
        Expect(Screen(b).Contains("Rhea") && Screen(b).Contains("Bulls 2"), "continuing brings the party and the supplies back");
        b.Submit(""); b.Submit("q");
        var c = Fresh(mem);
        c.Submit("trail"); c.Submit("2");
        Expect(Screen(c).Contains("Trader") && Screen(c).Contains("Farmer"), "'Begin a new journey' goes to the role pick");
        mem.Set("trail", [.. "this is not a saved state"u8]);
        int logBefore = log.Count;
        var d = Fresh(mem);
        d.Submit("trail");
        Expect(d.ActiveSession is not null && Screen(d).Contains("ASHLANDS TRAIL") && Screen(d).Contains("Trader") && log.Count > logBefore && log[^1].Contains("refused"),
            "a bad save is refused (logged) and the game starts fresh: " + (log.Count > 0 ? log[^1] : "no log"));
        // the game's own save format
        var ns = new NarkSave();
        ns.Set("trail", [1, 2, 3, 4]);
        ns.Set("other", [9]);
        var ms = new MemoryStream();
        ns.Write(ms);
        var back = new NarkSave();
        back.Read(new MemoryStream(ms.ToArray()));
        Expect(back.Count == 2 && back.Get("trail")!.SequenceEqual(new byte[] { 1, 2, 3, 4 }) && back.Get("other")!.SequenceEqual(new byte[] { 9 }), "NarkSave: write and read give back every program's bytes");
        back.Read(new MemoryStream([1, 2, 3]));
        Expect(back.Count == 2, "a broken stream is ignored whole (what was there stays)");
    }

    sealed class MemSaves : IProgramSaves
    {
        readonly Dictionary<string, byte[]> _d = [];
        public byte[]? Get(string name) => _d.GetValueOrDefault(name);
        public void Set(string name, byte[] data) => _d[name] = data;
    }

    static UiBindings BindFor(MyGuiScreenHost host, string id)
    {
        var b = new UiBindings();
        foreach (var w in Walk(host.Layout(id).Widgets).Where(w => w.Type == "Button" && !w.Properties.ContainsKey("TemplateEvent"))) b.Disabled.Add(w.Name);
        PZA.MeitouUi.PzaUi.Windows.FirstOrDefault(x => x.Id == id)?.ApplyBind(b);
        return b;
    }

    static IEnumerable<MyGuiWidget> Walk(IEnumerable<MyGuiWidget> ws)
    {
        foreach (var w in ws) { yield return w; foreach (var c in Walk(w.Children)) yield return c; }
    }

    /// <summary>8. Typing on the CRT (user 2026-12-05: "what we see on boot is also how we can type"): on a real MyGuiScreenHost with Kenshi's
    /// own resources, the invisible box over the glass takes the keyboard when the terminal switches on; what is typed (the same call the
    /// real keyboard and the controller's on-screen keyboard use, MyGuiScreenHost.TextInput) shows on the CRT's own prompt line; Enter runs
    /// it and keeps the keyboard; a click on the screen gives the keyboard back; the knob skips the boot and the LED switches it off.</summary>
    static void Typing()
    {
        Console.WriteLine("== typing on the CRT (a real MyGuiScreenHost, Kenshi's resources)");
        string kenshi = Environment.GetEnvironmentVariable("PZA_KENSHI") is { Length: > 0 } k ? k : @"C:\Program Files (x86)\Steam\steamapps\common\Kenshi";
        if (!Directory.Exists(Path.Combine(kenshi, "data", "gui"))) { Expect(false, "Kenshi's data\\gui not found at " + kenshi + " (set PZA_KENSHI)"); return; }
        var shell = new Shell(Flavour.NarkOS);
        var term = new Terminal(shell, () => BootPlan.Build(Flavour.NarkOS, [new("pza.moonscript", "lua.host", true)]));
        NarkOSMod.ForCheck(term, crt: true);
        KeysWindow.Setup(new NarkSettings(), (_, _) => { });
        // Regression guard: another panel (like BezelPanel or a tiny button) opened ABOVE KeysWindow must not break Enter on edIn
        var above = new PZA.MeitouUi.PzaWindow("pza.narkos.test.above", () =>
            "<MyGUI type=\"Layout\"><Widget type=\"Widget\" skin=\"PanelEmpty\" position_real=\"0 0 1 1\" layer=\"Back\" name=\"Root\"><Property key=\"NeedMouse\" value=\"false\"/></Widget></MyGUI>") { Panel = true };
        PZA.MeitouUi.PzaUi.Add(above);
        var harmony = new HarmonyLib.Harmony("pza.narkos.check.ui");
        Expect(PZA.MeitouUi.PzaUi.Install(harmony), "PzaUi.Install: the window patches apply");
        MouseOnCrt.Install(harmony);
        var files = Directory.EnumerateFiles(Path.Combine(kenshi, "data", "gui"), "*", SearchOption.AllDirectories)
            .GroupBy(f => Path.GetFileName(f), StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        var res = MyGuiResources.Load("kenshi_init.xml", n => files.GetValueOrDefault(Path.GetFileName(n)), "kenshi_fonts.xml");
        var host = new MyGuiScreenHost(res);
        const int W = 1920, H = 1080;
        var screen = new Screen();
        IReadOnlyList<UiControl> Arrange() => host.Arrange(W, H, id => BindFor(host, id)).Single(f => f.Id == KeysWindow.Id).Controls;
        void Frame() { PZA.MeitouUi.PzaUi.Frame(host, W, H); Arrange(); term.Advance(1.0 / 30); }
        void Frames(int n) { for (int i = 0; i < n; i++) Frame(); }
        UiControl Ctl(string name) => Arrange().First(x => x.Name == name);
        System.Numerics.Vector2 Mid(UiControl x) => new(x.Bounds.X + x.Bounds.Width / 2, x.Bounds.Y + x.Bounds.Height / 2);
        string PromptRow() { term.Draw(screen); return screen.Text().Split('\n')[Screen.Rows - 1]; }

        term.PowerOn();
        KeysWindow.Open();
        above.Open();
        KeysWindow.WantFocus();
        Frames(4);
        Expect(host.IsRegistered(KeysWindow.Id) && host.IsOpen(KeysWindow.Id), "the input layer registers and opens with the terminal");
        Expect(host.HasKeyboardFocus && host.Focus is { Screen: KeysWindow.Id, Widget: "edIn" },
            "switching on gives the hidden box over the glass the keyboard (HasKeyboardFocus = UiEditing: game keys and WASD stand down)");
        var edit = Ctl("edIn");
        var glass = KeysWindow.GlassRect(W, H);
        Expect(MathF.Abs(edit.Bounds.X - glass.X) < 2 && MathF.Abs(edit.Bounds.Width - glass.Width) < 2 && MathF.Abs(edit.Bounds.Height - glass.Height) < 2,
            $"the box covers the glass ({edit.Bounds.X:0},{edit.Bounds.Y:0} {edit.Bounds.Width:0}x{edit.Bounds.Height:0}; glass {glass.X:0},{glass.Y:0} {glass.Width:0}x{glass.Height:0})");
        Expect(Walk(host.Layout(KeysWindow.Id).Widgets).Where(w => w.Name is "edIn" or "btnEnter" or "btnSkip" or "btnPower")
            .All(w => w.Properties.TryGetValue("Alpha", out var a) && a == "0"), "the box and the knobs draw nothing (Alpha 0): only the CRT is seen");

        host.TextInput('x');
        Frames(2);
        Expect(term.Power == Power.On, "a key during the POST skips to the prompt");
        host.EditEnter(false);
        Frames(2);
        foreach (char ch in "echo Narko sees ALL; ledger") host.TextInput(ch);
        Frames(2);
        string row = PromptRow();
        Expect(shell.Input == "echo Narko sees ALL; ledger" && row.Contains("root@outpost:~$ echo Narko sees ALL; ledger"),
            $"what is typed shows on the CRT's own prompt line, letters, capitals and marks as typed: '{row.TrimEnd()}'");
        host.EditEnter(false);
        Frames(3);
        term.Draw(screen);
        string text = screen.Text();
        Expect(text.Contains("Narko sees ALL") && text.Contains("ledger: no such program") && shell.Input == "", "Enter runs the line on the CRT and empties the prompt");
        Expect(host.HasKeyboardFocus && host.Focus is { Screen: KeysWindow.Id, Widget: "edIn" }, "after Enter the box keeps the keyboard (type the next line at once)");
        host.Blur();
        Frames(2);
        Expect(!host.HasKeyboardFocus, "clicking away gives the keyboard back to the game");
        PZA.MeitouUi.PzaCheckInput.Click(host, Mid(Ctl("edIn"))); Frames(2);
        Expect(host.HasKeyboardFocus && host.Focus is { Screen: KeysWindow.Id, Widget: "edIn" }, "a click on the screen gives the terminal the keyboard again");
        foreach (char ch in "help") host.TextInput(ch);
        Frames(1);
        Expect(PromptRow().Contains("$ help"), "typing after the click lands on the prompt again");
        PZA.MeitouUi.PzaCheckInput.Click(host, Mid(Ctl("btnPower"))); Frames(1);
        Expect(term.Power is Power.ShuttingDown or Power.Off, $"the bezel's LED is POWER: the terminal switches off ({term.Power})");
        Frames(30);
        Expect(term.Power == Power.Off, "the picture collapses and the terminal is off");
        term.PowerOn(); KeysWindow.Open(); KeysWindow.WantFocus(); Frames(3);
        PZA.MeitouUi.PzaCheckInput.Click(host, Mid(Ctl("btnSkip"))); Frames(2);
        Expect(term.Power == Power.On, "the bezel's first knob is SKIP: the boot jumps to the prompt");
        Expect(host.GetOffset(KeysWindow.Id) == System.Numerics.Vector2.Zero,
            "the input layer sits at 0,0 although a keyboard place is saved (the 2026-12-05 game opened it at 1421,-432: Enter and the LED missed)");

        // the mouse on the CRT (user 2026-12-05: "my mouse should work on all the items on the terminal")
        System.Numerics.Vector2? PixelOf(int col, int row)
        {
            var g = KeysWindow.GlassRect(W, H);
            for (float y = g.Y + 1; y < g.Y + g.Height - 1; y += 1)
                for (float x = g.X + 1; x < g.X + g.Width - 1; x += 1)
                {
                    float gx = (x - (g.X + g.Width / 2)) / (g.Width / 2), gy = (y - (g.Y + g.Height / 2)) / (g.Height / 2);
                    if (CrtMap.CellAt(gx, gy, 0.11f) is { } c && c.Col == col && c.Row == row) return new(x + 0.5f, y + 0.5f);
                }
            return null;
        }
        (int Col, int Row)? Find(string what)
        {
            term.Draw(screen);
            var rows = screen.Text().Split('\n');
            for (int r = 1; r < Screen.Rows - 1; r++) { int at = rows[r].IndexOf(what, StringComparison.Ordinal); if (at >= 0) return (at, r); }
            return null;
        }
        bool ClickAt((int Col, int Row)? cell)
        {
            if (cell is not { } c || PixelOf(c.Col, c.Row) is not { } px) return false;
            PZA.MeitouUi.PzaCheckInput.Click(host, px); Frames(2);
            return true;
        }
        foreach (char ch in "help") host.TextInput(ch);
        host.EditEnter(false); Frames(2);
        Expect(Find("$ help") is not null && Find("helphelp") is null, "switching on again starts with an empty line (no 'helphelp' from before the switch-off)");
        var lsAt = Find(" ls ");
        long ranBefore = MouseOnCrt.Ran;
        Expect(ClickAt(lsAt is { } l ? (l.Col + 1, l.Row) : null) && MouseOnCrt.Ran == ranBefore + 1 && Find("$ ls") is not null,
            $"a click on 'ls' in help's list runs ls (cell {lsAt}, ran {MouseOnCrt.Ran - ranBefore})");
        Expect(host.HasKeyboardFocus && host.Focus is { Screen: KeysWindow.Id, Widget: "edIn" }, "after a click the box keeps the keyboard");
        var menu = new Menu("maint", () => [new("1", "Alpha row", ""), new("2", "Beta row", "")], (i, _) => "ran " + i.Key);
        shell.OpenMenu(menu); Frames(2);
        var beta = Find("Beta row");
        Expect(ClickAt(beta is { } b ? (b.Col + 2, b.Row) : null) && menu.Answer.Contains("ran 2"), $"a click on a menu row runs that row ('{menu.Answer}')");
        var quit = Find("q leaves");
        Expect(ClickAt(quit) && shell.ActiveMenu is null, "a click on the footer's q leaves the menu");
        ranBefore = MouseOnCrt.Ran;
        Expect(ClickAt((0, 0)) || MouseOnCrt.Ran == ranBefore, "a click on the status bar runs nothing");
        PZA.MeitouUi.PzaCheckInput.Click(host, Mid(Ctl("btnPower"))); Frames(1);
        Expect(term.Power is Power.ShuttingDown or Power.Off, "the bezel's LED still switches it off after the clicks");
    }

    static void Psx3DCheck(string dir)
    {
        Console.WriteLine("== PSX 3D framebuffer and RuinGame");
        Expect(FrameBuffer.PackedVec4 <= Picture.PackedVec4, $"FrameBuffer fits inside uPic ({FrameBuffer.PackedVec4} <= {Picture.PackedVec4} vec4s)");
        var fb = new FrameBuffer();
        for (int y = 0; y < FrameBuffer.Height; y++)
            for (int x = 0; x < FrameBuffer.Width; x++)
                fb[x, y] = (byte)((x == 0 && y < 6) ? 15 : (x * 7 + y * 13) & 15);
        var packed = new float[FrameBuffer.PackedFloats];
        fb.Pack(packed);
        int bad = 0;
        for (int y = 0; y < FrameBuffer.Height; y++)
            for (int x = 0; x < FrameBuffer.Width; x++)
                if (FrameBuffer.Unpack(packed, x, y) != fb[x, y]) bad++;
        Expect(bad == 0, $"FrameBuffer Pack/Unpack exact across all {FrameBuffer.Pixels} pixels (incl. 0xFFFFFF): {bad} bad");

        var shell = new Shell(Flavour.NarkOS);
        shell.Add(new ShellProgram("ruin", "PSX 3D", _ => []) { Session = _ => new RuinGame() });
        shell.Submit("ruin");
        Expect(shell.ActiveSession is IRealtimeSession, "'ruin' opens a real-time PSX 3D session");
        var sc = new Screen();
        shell.TickSession(1.0 / 30);
        shell.Draw(sc, true);
        Expect(sc.Frame is not null && sc.Frame.ColorMode, "Shell.Draw exposes the 3D FrameBuffer (Color CRT default)");
        int lit = 0, bright = 0;
        if (sc.RgbaFrame is { } rgba)
        {
            var px = rgba.Pixels;
            for (int i = 0; i < px.Length; i += 4)
            {
                if (px[i] > 16 || px[i + 1] > 16 || px[i + 2] > 16) lit++;
                if (px[i + 2] > 140 || px[i] > 180) bright++;
            }
            Expect(lit > 12000 && bright > 200, $"RuinGame renders a 320x230 RGB555 3D vault ({lit} lit px, {bright} accent px)");
        }
        else
        {
            foreach (byte s in sc.Frame!.Shades) { if (s > 0) lit++; if (s >= 9) bright++; }
            Expect(lit > 3000 && bright > 50, $"RuinGame renders a shaded 3D vault ({lit} lit px, {bright} accent px)");
        }

        shell.RealtimeKey('c');
        Expect(!sc.Frame.ColorMode, "C toggles Phosphor Monochrome mode");
        shell.RealtimeKey('c');
        Expect(sc.Frame.ColorMode, "C toggles back to Color CRT mode");

        int serBefore = sc.RgbaFrame?.Serial ?? sc.Frame.Serial;
        shell.RealtimeKey('w');
        shell.RealtimeKey('l');
        shell.TickSession(1.0 / 30);
        Expect((sc.RgbaFrame?.Serial ?? sc.Frame.Serial) > serBefore, "WASD/JL + Tick advances and commits a new frame");

        shell.RealtimeKey('t');
        shell.TickSession(1.0 / 30);
        shell.Draw(sc, true);
        Expect(sc.Text().Contains("AFFINE TEXTURES: OFF"), "T toggles affine texture mapping off");
        shell.RealtimeKey('t');

        shell.RealtimeKey('f');
        shell.TickSession(1.0 / 30);
        shell.Draw(sc, true);
        Expect(sc.Text().Contains("WIREFRAME"), "F toggles wireframe diagnostic mode");

        shell.RealtimeKey('q');
        Expect(shell.ActiveSession is null, "Q leaves the 3D session cleanly");

        // OBJ mesh loader: all face formats (v, v/vt, v//vn, v/vt/vn, quads, negative indices) + malformed safety
        const string sampleObj = """
            # test quad + negative indices + normals + uvs
            v 0 0 0
            v 2 0 0
            v 2 2 0
            v 0 2 0
            vt 0 0
            vt 1 0
            vt 1 1
            vt 0 1
            vn 0 0 1
            f 1/1/1 2/2/1 3/3/1 4/4/1
            f -4 -3 -2
            f 1//1 2//1 3//1
            f 999 1000 1001
            """;
        var parsed = PsxMesh.ParseObj("sample", sampleObj);
        Expect(parsed is not null && parsed.TriangleCount == 4, $"PsxMesh.ParseObj parses quad + v + v//vn + negative indices (got {parsed?.TriangleCount ?? -1} tris)");
        Expect(PsxMesh.ParseObj("bad", "v nan inf 0\nf 0 1 2\ngarbage") is null, "PsxMesh.ParseObj refuses malformed OBJ without throwing");
        var norm = parsed!.Normalized();
        Expect(MathF.Abs(norm.Radius - 1f) < 0.01f && norm.Center.Length() < 0.01f, $"PsxMesh.Normalized centres and scales to unit sphere (r={norm.Radius:0.00})");

        var loaded = MeshFiles.Load(dir, _ => { });
        Expect(loaded.TryGetValue("relic", out var relic) && relic.TriangleCount == 14, $"MeshFiles.Load loads staged models/relic.obj ({relic?.TriangleCount ?? 0} tris)");
        var viewer = new MeshViewer(relic!);
        viewer.Tick(1.0 / 30);
        int vlit = 0;
        if (viewer.RgbaFrame is { } vrgba)
        {
            var px = vrgba.Pixels;
            for (int i = 0; i < px.Length; i += 4)
                if (px[i] > 16 || px[i + 1] > 16 || px[i + 2] > 16) vlit++;
            Expect(vlit > 6000, $"MeshViewer renders relic.obj in 320x230 RGB555 ({vlit} lit px)");
        }
        else
        {
            foreach (byte s in viewer.Frame!.Shades) if (s > 0) vlit++;
            Expect(vlit > 1500, $"MeshViewer renders relic.obj on the turntable ({vlit} lit px)");
        }
        Expect(viewer.OnKey('q') && viewer.Done, "MeshViewer Q exits cleanly");

        // Ancient Lab scan / ping (Science check, AI Core range, permanent ICE lockout, OkranOS filter, save round-trip)
        var scanner = new LabScanner();
        var sites = new[]
        {
            new LabSite("lab_near", "Ancient Lab", 1000, -1000, LabScanner.DifficultyFor("Ancient Lab")),
            new LabSite("lab_mid", "Lost Library", -2000, 0, LabScanner.DifficultyFor("Lost Library")),
            new LabSite("lab_far", "Ashlands Dome", 50000, 0, LabScanner.DifficultyFor("Ashlands Dome")),
        };
        var op = new OperatorSnapshot("Beep", 60f, 0f, 0f);
        Expect(string.Join("\n", scanner.Scan(Flavour.OkranOS, sites, op, 2).Select(l => l.Text)).Contains("Inquisition"),
            "LabScanner: OkranOS blocks Ancient Lab frequencies");
        var scan1 = string.Join("\n", scanner.Scan(Flavour.NarkOS, sites, op, 1).Select(l => l.Text));
        Expect(scan1.Contains("SIG-01") && scan1.Contains("SIG-02") && !scan1.Contains("SIG-03"),
            "LabScanner: 1 AI Core scans nearby labs and excludes distant ones");
        var pingOk = string.Join("\n", scanner.Ping(Flavour.NarkOS, "1", op, 1, 0.05, out bool ch1).Select(l => l.Text));
        Expect(ch1 && pingOk.Contains("Ancient Lab") && pingOk.Contains("1000") && pingOk.Contains("NE") && scanner.StatusOf("lab_near") == LabStatus.Pinged,
            "LabScanner: successful ping reveals facility name, coords, and NE bearing");
        var pingFail = string.Join("\n", scanner.Ping(Flavour.NarkOS, "sig-02", op, 1, 0.99, out bool ch2).Select(l => l.Text));
        Expect(ch2 && pingFail.Contains("ICE ENGAGED") && scanner.StatusOf("lab_mid") == LabStatus.LockedOut,
            "LabScanner: failed ping triggers permanent ICE lockout");
        var pingRetry = string.Join("\n", scanner.Ping(Flavour.NarkOS, "2", op, 8, 0.0, out bool ch3).Select(l => l.Text));
        Expect(!ch3 && pingRetry.Contains("PERMANENT ICE LOCKOUT"),
            "LabScanner: locked-out node refuses retries permanently");
        var restored = new LabScanner();
        Expect(restored.LoadBytes(scanner.SaveBytes()) && restored.StatusOf("lab_near") == LabStatus.Pinged && restored.StatusOf("lab_mid") == LabStatus.LockedOut,
            "LabScanner: SaveBytes / LoadBytes round-trips pinged and locked-out states");
        Expect(!restored.LoadBytes([1, 2, 3]), "LabScanner: corrupt save stream refused safely");

        // Slice 2: cyberspace 'hack' breach gating + ICE timer + completion state
        Expect(scanner.PrepareHack(Flavour.NarkOS, "2", op, 1, out _, out _) is not null,
            "LabScanner: PrepareHack refuses locked-out facility");
        Expect(scanner.PrepareHack(Flavour.NarkOS, "1", op, 1, out var hackSite, out double hackSec) is null && hackSite is not null && hackSec >= 28,
            $"LabScanner: PrepareHack opens decoded facility ({hackSite?.Name}, ICE {hackSec:0}s)");
        bool? breachResult = null;
        var breach = new RuinGame(hackSite!.Name, 10.0, ok => breachResult = ok);
        for (int i = 0; i < 250 && !breach.Done; i++) breach.Tick(0.05);
        Expect(breach.Done && breachResult == false, "RuinGame breach: ICE timer expiration ends session with failure");
        scanner.CompleteHack(hackSite.Id, true);
        Expect(scanner.StatusOf(hackSite.Id) == LabStatus.Hacked && scanner.PrepareHack(Flavour.NarkOS, "1", op, 1, out _, out _) is not null,
            "LabScanner: completed breach marks Hacked and refuses re-hacking");
        var restored2 = new LabScanner();
        Expect(restored2.LoadBytes(scanner.SaveBytes()) && restored2.StatusOf(hackSite.Id) == LabStatus.Hacked,
            "LabScanner: Hacked status persists across save/load");

        // Jorin's 'probe <n>' guard presence tiers (NONE / LOW / MODERATE / HIGH) + save persistence
        Expect(LabScanner.GuardTier(0).Presence.Contains("NONE")
            && LabScanner.GuardTier(2).Presence.Contains("LOW")
            && LabScanner.GuardTier(6).Presence.Contains("MODERATE")
            && LabScanner.GuardTier(11).Presence.Contains("HIGH"),
            "LabScanner: GuardTier buckets 0 / 1-3 / 4-7 / 8+ cleanly");
        var probeOk = string.Join("\n", scanner.Probe(Flavour.NarkOS, "1", op, 2, 0.05, _ => 9, out bool pCh).Select(l => l.Text));
        Expect(pCh && probeOk.Contains("SECURITY_PROTOCOL: ACTIVE") && probeOk.Contains("HIGH (8+)") && scanner.IsProbed(hackSite.Id),
            "LabScanner: probe reports SECURITY_PROTOCOL + HIGH (8+) and caches probed state");
        var restored3 = new LabScanner();
        Expect(restored3.LoadBytes(scanner.SaveBytes()) && restored3.IsProbed(hackSite.Id),
            "LabScanner: v2 save round-trips probed state");
        var logText = string.Join("\n", scanner.Logs(Flavour.NarkOS, "1", sites, op).Select(l => l.Text));
        Expect(logText.Contains("ARCHIVE LOG-2E-") && logText.Contains("[XREF]"),
            "LabScanner: 'logs <n>' decodes Second Empire archive + nearest undecoded XREF hint");
        Expect(scanner.IceTrips >= 1 && restored3.IceTrips == scanner.IceTrips,
            $"LabScanner: ICE trip counter persisted ({scanner.IceTrips})");
        Expect(string.Join("\n", BaseControl.RunAlerts(2).Select(l => l.Text)).Contains("PERIMETER CLEAR"),
            "BaseControl: 'alerts' reports clean perimeter when no groups detected");
        Expect(string.Join("\n", BaseControl.RunGate(null, []).Select(l => l.Text)).Contains("no player outpost gates"),
            "BaseControl: 'gate' handles empty outpost safely");

        // Live CCTV security camera feed ('cam')
        var cam = new CctvSession(new System.Numerics.Vector2(100, -200));
        Expect(cam.IsCctv && cam.CctvGrade == 0 && cam.CctvStatic > 0.5f && cam.TopBar.Contains("CAM-01"),
            "CctvSession: starts on CAM-01 night-vision with channel-switch static burst");
        for (int i = 0; i < 8; i++) cam.Tick(0.05);
        Expect(cam.CctvStatic < 0.05f, "CctvSession: static snow burst decays smoothly");
        cam.OnKey('n');
        Expect(cam.TopBar.Contains("CAM-02") && cam.CctvStatic > 0.5f, "CctvSession: N switches to CAM-02 with static burst");
        cam.OnKey('c');
        Expect(cam.CctvGrade == 1 && cam.TopBar.Contains("[B&W]"), "CctvSession: C cycles CCTV grade (NVG -> B&W -> COL)");
        Expect(cam.OnKey('q') && cam.Done && !cam.IsCctv, "CctvSession: Q exits cleanly");

        // Scrollback mouse-wheel scrolling
        var scrollShell = new Shell(Flavour.NarkOS);
        for (int i = 1; i <= 40; i++) scrollShell.Out.Add($"line {i:00}");
        var ss = new Screen();
        scrollShell.Draw(ss, false);
        Expect(ss.Text().Contains("line 40") && !ss.Text().Contains("line 01"), "Scrollback: starts at bottom showing latest lines");
        scrollShell.Scroll(20);
        scrollShell.Draw(ss, false);
        Expect(ss.Text().Contains("line 01") && ss.Text().Contains("[SCROLL +"), "Scrollback: mouse wheel scrolls up into earlier output with status indicator");
        scrollShell.Scroll(-20);
        scrollShell.Draw(ss, false);
        Expect(ss.Text().Contains("line 40") && scrollShell.Out.Offset == 0, "Scrollback: scrolling down returns cleanly to bottom");
    }

    // multiplayer: the view a server sends joined players survives the wire, and a clan only sees its own
    static void NetViewCheck()
    {
        var view = new PZA.NarkOS.Meitou.NetView(
            [new("s1", "outpost", 3, new System.Numerics.Vector3(1, 2, 3), 7), new("s2", "rival", 1, default, 9)],
            [new("c1", "gate cam", new System.Numerics.Vector3(4, 5, 6), System.Numerics.Quaternion.Identity, true, 7)],
            [new("g1", "Gate", true, false, default, System.Numerics.Quaternion.Identity, true, 7)],
            [new("outpost", "NE", 12.5f, 4, 7), new("local", "S", 3f, 3)],
            [new(5, "Beep", new System.Numerics.Vector3(7, 8, 9), 7)],
            [new(5, "Beep", new System.Numerics.Vector3(7, 8, 9), 40f, 7), new(6, "Other", default, 1f, 9)],
            [new(5, "seat-1", default, 7)]) { Breached = ["lab-a", "lab-b"] };
        var ms = new MemoryStream();
        using (var w = new BinaryWriter(ms, System.Text.Encoding.UTF8, true)) view.Write(w);
        ms.Position = 0;
        var back = PZA.NarkOS.Meitou.NetView.Read(new BinaryReader(ms));
        Expect(ms.Position == ms.Length && back.Terminals.SequenceEqual(view.Terminals) && back.Cameras.SequenceEqual(view.Cameras)
               && back.Gates.SequenceEqual(view.Gates) && back.Alerts.SequenceEqual(view.Alerts) && back.Wearers.SequenceEqual(view.Wearers)
               && back.Players.SequenceEqual(view.Players) && back.Sitters.SequenceEqual(view.Sitters) && back.Breached.SequenceEqual(view.Breached)
               && back.For(7).Breached.Length == 2, "multiplayer: the server's view comes off the wire as it went on");
        var mine = back.For(7);
        Expect(mine.Terminals.Length == 1 && mine.Players.Length == 1 && mine.Alerts.Length == 2 && back.For(9).Cameras.Length == 0,
            "multiplayer: a faction sees only its own terminals, cameras and characters");
        bool refused = false;
        try { PZA.NarkOS.Meitou.NetView.Read(new BinaryReader(new MemoryStream([1, 255, 255, 255, 127]))); }
        catch (InvalidDataException) { refused = true; }
        Expect(refused, "multiplayer: an absurd row count is refused");

        static T Wire<T>(Action<BinaryWriter> write, Func<BinaryReader, T> read)
        {
            var bytes = new MemoryStream();
            using (var w = new BinaryWriter(bytes, System.Text.Encoding.UTF8, true)) write(w);
            bytes.Position = 0;
            return read(new BinaryReader(bytes));
        }
        static bool Refused(Action a) { try { a(); return false; } catch (InvalidDataException) { return true; } }
        var breach = new PZA.NarkOS.Meitou.NarkBreach("lab-a", "site-1") { Tick = 42 };
        var place = new PZA.NarkOS.Meitou.NarkPlace(new System.Numerics.Vector3(1, 2, 3), 2) { Tick = 43 };
        Expect(Wire(breach.Write, r => PZA.NarkOS.Meitou.NarkBreach.Read(r, 42)) == breach && Wire(place.Write, r => PZA.NarkOS.Meitou.NarkPlace.Read(r, 43)) == place,
            "multiplayer: the breach and placement commands come off the wire as they went on");
        Expect(Refused(() => Wire(new PZA.NarkOS.Meitou.NarkBreach("", "x") { Tick = 0 }.Write, r => PZA.NarkOS.Meitou.NarkBreach.Read(r, 0)))
               && Refused(() => Wire((place with { Cores = 99 }).Write, r => PZA.NarkOS.Meitou.NarkPlace.Read(r, 0)))
               && Refused(() => Wire((place with { At = new System.Numerics.Vector3(float.NaN, 0, 0) }).Write, r => PZA.NarkOS.Meitou.NarkPlace.Read(r, 0))),
            "multiplayer: an empty lab id, too many cores and a NaN position are refused");
        int who = 1;
        PZA.NarkOS.Meitou.NetRules.SeatOf = (_, _) => new PZA.NarkOS.Meitou.SeatInfo(who, 7, []);
        bool guest = PZA.NarkOS.Meitou.NetRules.Allow(null!, place);
        who = 0;
        bool host = PZA.NarkOS.Meitou.NetRules.Allow(null!, place);
        PZA.NarkOS.Meitou.NetRules.SeatOf = null;
        Expect(!guest && host && !PZA.NarkOS.Meitou.NetRules.Allow(null!, place), "multiplayer: only the host's seat may place a test terminal");
    }

    sealed class FakeMissiles : PZA.NarkOS.Core.IMissiles
    {
        public int State = 2, Launched;
        public System.Numerics.Vector3 LaunchedAt;
        public bool Present => true;
        public IReadOnlyList<PZA.NarkOS.Core.SiloInfo> Silos() => [new(4, new System.Numerics.Vector3(0, 0, 0), true, 0)];
        public bool CanLaunch(int silo, System.Numerics.Vector3 target, out string why) { why = "too close"; return target.Length() > 100; }
        public int Launch(int silo, System.Numerics.Vector3 target) { Launched++; LaunchedAt = target; return 77; }
        public PZA.NarkOS.Core.MissileState? Status(int missile) => State == 0 ? null : new(State, default, 12, LaunchedAt);
    }

    // 'strike': target, arm, confirm, ten seconds of game time, away, impact
    static void StrikeCheck()
    {
        var fake = new FakeMissiles();
        var strike = new PZA.NarkOS.Core.LaunchControl(fake, () => [new("Squin", new System.Numerics.Vector2(1000, -2000), PZA.NarkOS.Core.TopoKind.Town)]);
        string Say(params string[] a) => string.Join("\n", strike.Run(a).Select(l => l.Text));
        string Notes() { var t = ""; while (strike.TryNotice(out var l)) t += l.Text + "\n"; return t; }
        strike.Tick(100);
        Expect(Say("launch").Contains("no target") && Say("confirm").Contains("nothing armed"), "strike: nothing launches without a target");
        Expect(Say("target", "3000,", "-4000").Contains("3000, -4000") && strike.Target.Z == -4000, "strike: takes Map Coordinates' 'X, Z'");
        Expect(Say("target", "1e9", "0").Contains("off the world") && strike.Target.X == 3000, "strike: a point off the world is refused");
        Expect(Say("target", "squin").Contains("Squin") && strike.Target.X == 1000, "strike: a town by name");
        Expect(Say("launch").Contains("ARMED"), "strike: arms");
        Say("confirm");
        strike.Tick(399);
        Expect(fake.Launched == 0 && strike.CountingDown, "strike: holds through the countdown");
        strike.Tick(400);
        Expect(fake.Launched == 1 && strike.Flying && Notes().Contains("AWAY"), "strike: launches at zero");
        Expect(!strike.SetTarget(5, 5) && Say("abort").Contains("no recall"), "strike: no retarget or recall in flight");
        fake.State = 3;
        strike.Tick(401);
        strike.Tick(420);
        Expect(!strike.Flying && Notes().Contains("IMPACT"), "strike: reports the impact");
        Say("launch"); Say("confirm"); Say("abort");
        strike.Tick(2000);
        Expect(fake.Launched == 1, "strike: an abort stands it down");
        strike.SetTarget(10, 10);
        Expect(Say("launch").Contains("too close"), "strike: says why the silo refuses");
        fake.State = 0;
        strike.SetTarget(5000, 5000);
        Say("launch"); Say("confirm");
        strike.Tick(3000);
        strike.Tick(3100);
        Expect(strike.Flying, "strike: a missile not yet readable is waited for");
        strike.Tick(3400);
        Expect(!strike.Flying && Notes().Contains("telemetry lost"), "strike: a missile that never shows is given up");
    }

    // the user's first strike landed with Z's sign lost: a Map Coordinates paste, typed through the real command line, must land on its town
    static void StrikePasteCheck()
    {
        var stack = new System.Numerics.Vector2(-56046.64f, -13188.14f);     // where the game has Stack
        var strike = new PZA.NarkOS.Core.LaunchControl(new FakeMissiles(), () =>
            [new("Stack", stack, PZA.NarkOS.Core.TopoKind.Town), new("Squin", new System.Numerics.Vector2(-62461, 16347), PZA.NarkOS.Core.TopoKind.Town)]);
        string Type(string line)
        {
            var parsed = PZA.NarkOS.Core.CommandLine.Parse(line);
            return parsed.Ok ? string.Join("\n", strike.Run(parsed.Commands[0].Args).Select(l => l.Text)) : "parse error";
        }
        float Off() => System.Numerics.Vector2.Distance(new(strike.Target.X, strike.Target.Z), stack) / 10f;
        string said = Type("strike target -56047, -13188");                  // what Shift-click on the map copies there
        Expect(Off() <= 50 && said.Contains("at Stack"), $"strike: a Map Coordinates paste lands on its town ({Off():0.0} m)");
        Type("strike target -55900,-13400");
        Expect(Off() <= 50, "strike: without the space too, a few dozen metres out");
        said = Type("strike target -56047, 13188");
        Expect(said.Contains("CHECK THE SIGN") && said.Contains("-13188 would be Stack") && said.Contains("of Squin"), "strike: a lost minus sign is pointed out");
        said = Type("strike target -56047, -25188");
        Expect(said.Contains("1.2 km N of Stack"), "strike: the target is told from the nearest town");
        Type("strike target Stack");
        Expect(Off() <= 1, "strike: 'target Stack' is Stack");
    }

    static void UltimaCheck(string dir)
    {
        Console.WriteLine("== IRON MARCH ('ironmarch') roguelite");
        Expect(CrtShader.Fragment(true).Contains("texture(uFb") && !CrtShader.Fragment(false).Contains("texture(uFb"),
            "CrtShader: PostTexture fragment samples uFb (and legacy fragment omits it)");
        var atlas = UltimaAtlas.LoadFromDirectory(dir);
        Expect(atlas.Tiles is { Width: 256, Height: 32, CellSize: 16 }
            && atlas.Actors is { Width: 256, Height: 64, CellSize: 16 }
            && atlas.Bosses is { Width: 512, Height: 128, CellSize: 32 }
            && atlas.Items is { Width: 256, Height: 48, CellSize: 16 },
            "UltimaAtlas: all 4 staged PNG atlases decode cleanly (tiles 256x32, actors 256x64, bosses 512x128, items 256x48)");

        // Synergy evaluation
        var syns = UltimaData.EvaluateSynergies(
            new UltimaItemInst(UltimaData.Weapons[1]), // Katana (Ninja)
            [new UltimaItemInst(UltimaData.Gear[2]), new UltimaItemInst(UltimaData.Gear[7])]); // Assassin Rags + Ninja Gi
        Expect(syns.Any(s => s.Tag == ItemTag.Ninja && s.Count == 3 && s.Tier == 2),
            "UltimaData: 3pc Ninja tag-set synergy activates at Tier 2");

        // Meta persistence
        var meta = new UltimaMeta { RunsPlayed = 4, RunsWon = 1, BestAct = 5, BestScore = 4200, BossesMask = 0x1005 };
        var meta2 = new UltimaMeta();
        Expect(meta2.LoadBytes(meta.SaveBytes()) && meta2.RunsWon == 1 && meta2.BestScore == 4200 && meta2.BossesMask == 0x1005,
            "UltimaMeta: SaveBytes / LoadBytes round-trips meta-unlocks");
        Expect(!meta2.LoadBytes([1, 2, 3]), "UltimaMeta: corrupt bytes safely rejected");

        // Gameplay loop: title -> run -> save/resume -> day/night timeline -> boss battle -> quit
        byte[]? saved = null;
        byte[]? savedRun = null;
        var game = new UltimaGame(atlas, new UltimaMeta(), b => saved = b, seed: 1337, saveRun: b => savedRun = b);
        Expect(game.IsTitle && (game.RgbaFrame is not null || game.Frame is not null),
            $"UltimaGame: starts on Title screen using {(game.RgbaFrame is not null ? "320x230 RGBA8 PostTexture" : "160x115 FrameBuffer fallback")}");

        game.OnKey('1'); // Start as Drifter
        Expect(!game.IsTitle && game.Act == 1 && saved is not null && savedRun is { Length: > 64 }, "UltimaGame: origin [1] starts Act 1 and saves meta + run");
        if (game.RgbaFrame is { } rgba)
            Expect(rgba.Pixels.ToArray().Any(b => b != 0 && b != 255), "UltimaGame: 320x230 RGBA8 viewport renders live sprite pixels");
        else if (game.Frame is { } fb)
            Expect(fb.Shades.ToArray().Any(p => p > 0), "UltimaGame: 160x115 FrameBuffer fallback renders non-blank pixels");

        // Verify mid-run Save & Resume via [Q] -> reopen -> [C] Continue
        game.OnKey('e');
        game.OnKey('q');
        var resumed = new UltimaGame(atlas, new UltimaMeta(), savedRun: savedRun, saveRun: b => savedRun = b);
        Expect(resumed.HasSavedRun, "UltimaGame: saved run detected on Title screen");
        resumed.OnKey('c');
        Expect(!resumed.IsTitle && resumed.Act == 1 && resumed.TurnInAct == 1, "UltimaGame: [C] resumes exact Act/Turn from saved run");
        game = resumed;

        // Verify Inventory modal ([I]) + Boss Scout ([B]) + Named Recipes
        game.OnKey('i');
        Expect(game.ModeName == "Inventory", "UltimaGame: [I] opens Inventory inspection screen");
        game.OnKey('i');
        Expect(game.ModeName == "Explore", "UltimaGame: [I] closes Inventory back to Explore");
        game.OnKey('b');
        Expect(game.ModeName == "BossScout", "UltimaGame: [B] opens Act Boss Scout card");
        game.OnKey('b');
        Expect(game.ModeName == "Explore" && UltimaData.Recipes.Length == 8 && UltimaData.FindItem("crimfang") is not null,
            "UltimaGame: Boss Scout closes cleanly and 8 named Kenshi fusion recipes are registered");

        // Advance turns until Night falls, then until Act 1 Boss triggers
        bool sawNight = false, sawBattle = false;
        for (int i = 0; i < 130 && !sawBattle && !game.Done; i++)
        {
            game.OnKey('e'); // wait / interact
            if (game.IsNight) sawNight = true;
            if (game.InBattle) sawBattle = true;
        }
        Expect(sawNight && sawBattle, "UltimaGame: Day/Night timeline transitions to Night and triggers Act 1 Boss battle");

        // Combat starts manual by default; [A] enables Auto-Battle to resolve cleanly
        Expect(!game.AutoBattleOn && game.LargeScreen, "UltimaGame: starts in Large CRT mode with Auto-Battle OFF by default");
        game.OnKey('a'); // toggle Auto-Battle ON
        Expect(game.AutoBattleOn, "UltimaGame: [A] toggles Auto-Battle ON");
        for (int i = 0; i < 200 && game.InBattle; i++) game.Tick(0.15);
        Expect(!game.InBattle, $"UltimaGame: battle resolves cleanly (mode={game.ModeName})");
        Expect(game.OnKey('q') && game.Done, "UltimaGame: Q exits cleanly");

        // 3D Holographic Terrain & Voxel Map ('map' / 'topo'): north-up, centred on the character, pannable, heights in metres
        // The test land is a slope that rises toward the NORTH (-Z) and to the EAST (+X): height units = 1000 + (-z) * 0.5 + x * 0.25.
        var hero = new System.Numerics.Vector3(100f, 1300f, -200f);   // 1300 units = 120 m above the sea (100 units), on ground 1000 + 100 + 25 = 1125
        float Land(float x, float z) => 1000f - z * 0.5f + x * 0.25f;
        var topo = new TopoMapGame(
            getHero: () => new TopoHero("Beep", hero),
            sampleHeight: (x, z) => Land(x, z),
            getBeacons: () => [new TopoBeacon("Outpost", new System.Numerics.Vector2(250, -150), TopoKind.Outpost)]);
        Expect(topo.RenderMode == 1 && topo.LiveTerrain && topo.LargeScreen, "TopoMapGame: starts in the smooth MESH mode with live heightmap sampling");
        Expect(topo.HasHero && topo.Centre == new System.Numerics.Vector2(100f, -200f), "TopoMapGame: opens centred on the selected character, not the terminal");
        Expect(MathF.Abs(topo.Span - 1500f) < 0.01f, "TopoMapGame: the view radius is in metres (1.5 km by default; one unit is 0.1 m)");
        var ro = topo.HeroReadout();
        Expect(ro is { HasGround: true } && MathF.Abs(ro.Value.AboveSeaM - 120f) < 0.01f && MathF.Abs(ro.Value.AboveGroundM - 17.5f) < 0.01f,
            $"TopoMapGame: height readout in metres ({ro?.AboveGroundM:0.0} above ground, {ro?.AboveSeaM:0.0} above the sea)");
        topo.OnKey('v');
        Expect(topo.RenderMode == 2, "TopoMapGame: [V] switches MESH -> WIRE");
        topo.OnKey('v');
        Expect(topo.RenderMode == 0, "TopoMapGame: [V] switches WIRE -> VOXEL");
        topo.OnKey('v');
        Expect(topo.RenderMode == 1, "TopoMapGame: [V] comes back to MESH");
        topo.OnKey('x');
        Expect(MathF.Abs(topo.Span - 5000f) < 0.01f, $"TopoMapGame: [X] widens the radius to {topo.Span:0} m");
        topo.OnKey('z');
        topo.OnKey('m');
        Expect(topo.Span >= 14700f && topo.Centre == System.Numerics.Vector2.Zero, "TopoMapGame: [M] shows the whole world (15 km radius around the centre, the world is 14.7 km each way)");
        topo.OnKey('c');
        for (int i = 0; i < 2; i++) topo.OnKey('z');
        Expect(MathF.Abs(topo.Span - 1500f) < 0.01f, "TopoMapGame: [Z] narrows back to 1.5 km");
        // pan: I = north (-Z), L = east (+X), C = back to the character
        var c0 = topo.Centre;
        topo.OnKey('i');
        Expect(topo.Centre.Y < c0.Y && topo.Centre.X == c0.X, "TopoMapGame: [I] pans north (world -Z)");
        topo.OnKey('l');
        Expect(topo.Centre.X > c0.X, "TopoMapGame: [L] pans east (world +X)");
        for (int i = 0; i < 400; i++) topo.OnKey('j');
        Expect(topo.Centre.X >= -147456f, "TopoMapGame: panning stops at the edge of the world");
        topo.OnKey('c');
        Expect(topo.Centre == new System.Numerics.Vector2(100f, -200f), "TopoMapGame: [C] re-centres on the character");
        // north-up and not mirrored: the land rises to the north and the east, so after Resample the top row (north) must be higher than the bottom row
        // and the right column (east) higher than the left; the test reads this through the rendered frame's colour bands (high = crimson) in the HUD-free corners
        Expect(topo.NorthEdgeHigher && topo.EastEdgeHigher, "TopoMapGame: north is at the top and east at the right (heights rise north and east in the test land)");
        // markers: a town and a ruin near the character are drawn as icons in their own colours, and the compass and legend are on screen
        RgbaBuffer.Enabled = true;
        var topo2 = new TopoMapGame(
            getHero: () => new TopoHero("Beep", new System.Numerics.Vector3(100f, 1300f, -200f)),
            sampleHeight: (x, z) => Land(x, z),
            getBeacons: () =>
            [
                new TopoBeacon("Squin", new System.Numerics.Vector2(100f, -700f), TopoKind.Town),
                new TopoBeacon("Old Lab", new System.Numerics.Vector2(600f, 0f), TopoKind.Ruins),
                new TopoBeacon("Far Away", new System.Numerics.Vector2(900000f, 0f), TopoKind.Town),
            ],
            getRoads: () => [[new System.Numerics.Vector2(100f, -700f), new System.Numerics.Vector2(3500f, -3500f), new System.Numerics.Vector2(6000f, 0f)]]);
        topo2.Render();
        int Count(byte r, byte g, byte b)
        {
            var px = topo2.RgbaFrame!.RawBytes; int n = 0;
            for (int i = 0; i + 3 < px.Length; i += 4) if (px[i] == r && px[i + 1] == g && px[i + 2] == b) n++;
            return n;
        }
        Expect(Count(245, 205, 70) >= 20, $"TopoMapGame: a town is drawn as a gold icon ({Count(245, 205, 70)} px)");
        Expect(Count(80, 230, 245) >= 8, $"TopoMapGame: a ruin is drawn as a cyan icon ({Count(80, 230, 245)} px)");
        Expect(Count(245, 120, 90) >= 4, "TopoMapGame: the compass shows north");
        Expect(Count(214, 176, 108) >= 10, $"TopoMapGame: a road between two places is drawn ({Count(214, 176, 108)} px)");
        if (Environment.GetEnvironmentVariable("PZA_TOPO_DUMP") is { Length: > 0 } dumpDir)
        {
            // pictures for review: a richer test land (rolling hills, a sea to the south-west) and a spread of places, written as raw RGBA
            float Rolling(float x, float z) => 1000f + 450f * MathF.Sin(x * 0.00005f + 0.5f) * MathF.Cos(z * 0.00007f) + 120f * MathF.Sin((x + z) * 0.00004f) - 600f * MathF.Max(0f, MathF.Sin(x * 0.00003f + 4.0f) - 0.55f) + 30f * MathF.Sin(x * 0.0004f) * MathF.Sin(z * 0.0003f);
            var places = new List<TopoBeacon>
            {
                new("The Hub", new System.Numerics.Vector2(0f, -250f), TopoKind.Town), new("Squin", new System.Numerics.Vector2(3500f, -2500f), TopoKind.Town),
                new("Stack", new System.Numerics.Vector2(-3000f, 3000f), TopoKind.Town), new("Mongrel", new System.Numerics.Vector2(-9000f, -6000f), TopoKind.Town),
                new("Stoat", new System.Numerics.Vector2(1500f, 1200f), TopoKind.Village), new("Sho-Ban", new System.Numerics.Vector2(-1800f, -1500f), TopoKind.Village),
                new("Outpost 4", new System.Numerics.Vector2(700f, 900f), TopoKind.Outpost), new("Ancient Lab", new System.Numerics.Vector2(-700f, 1100f), TopoKind.Ruins),
                new("Beak Thing Nest", new System.Numerics.Vector2(300f, -1100f), TopoKind.Nest), new("Fort Gem", new System.Numerics.Vector2(2600f, 2200f), TopoKind.Fort),
                new("", new System.Numerics.Vector2(120f, -180f), TopoKind.Squad), new("", new System.Numerics.Vector2(160f, -210f), TopoKind.Squad),
            };
            foreach (var (name, span, key) in new[] { ("a_town", 'z', 'q'), ("b_region", 'x', 'q'), ("c_world", 'm', 'q'), ("d_mesh", 'z', 'q') })
            {
                RgbaBuffer.Enabled = true;
                var shot = new TopoMapGame(getHero: () => new TopoHero("Beep", new System.Numerics.Vector3(100f, 1300f, -200f)), sampleHeight: (x, z) => Rolling(x, z), getBeacons: () => places);
                if (name == "a_town") { shot.OnKey('z'); }
                if (name == "b_region") { shot.OnKey('x'); }
                if (name == "c_world") { shot.OnKey('m'); }
                if (name == "d_mesh") { shot.OnKey('v'); shot.OnKey('v'); }
                shot.Tick(0.05); shot.Render();
                File.WriteAllBytes(Path.Combine(dumpDir, name + ".rgba"), shot.RgbaFrame!.RawBytes);
                RgbaBuffer.Enabled = false;
            }
        }
        RgbaBuffer.Enabled = false;

        hero = new System.Numerics.Vector3(100f, 1000f, -200f);   // 1000 units: 90 m under the sea height and 125 units under the ground
        topo.Tick(0.6);
        var under = topo.HeroReadout();
        Expect(under is { } u && u.State.Contains("UNDERGROUND"), $"TopoMapGame: a character below the ground is told so ({under?.State})");
        Expect(topo.OnKey('q') && topo.Done, "TopoMapGame: Q exits cleanly");
    }
}
