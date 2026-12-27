// PZA's NarkOS for Meitou: the fuzz harness. Author: PZA. Licence: GPLv3 or later. Never shipped; it never starts the game.
//   settings.keep / settings.roundtrip / strings.load   the shared PZA's Meitou UI targets on NarkSettings and Strings.Table
//   shell.parse   CommandLine.Parse on grammar-made lines, their mutations and raw nasty text. Invariants: never throws; a parsed line keeps
//                 every cap (commands, words, word length), names are [a-z0-9._-], no control character in any word; a refused line names a
//                 known error at a column inside the line; a line over MaxLine is refused; Quote(words) parses back to exactly those words.
//   shell.run     the Shell driven by random keys, lines and programs (one that throws, one that floods): input and scrollback stay capped,
//                 Draw never throws and every cell is a font code.
//   boot.at       BootPlan.Build with nasty drivers and texts, TubeAt / Draw at nasty times: every tube value finite and in 0..1, the picture
//                 opens monotonically, the shell comes before MaxSeconds, Draw never throws.
//   screen.pack   random cells through Pack / Unpack: exact, every float an integer below 2^20.
//   terminal.run  the Terminal through power on / off, skips, demos and nasty frame times: the clock never runs backwards inside a state,
//                 the power states follow each other as drawn in the storyboard.
// NarkOS fuzz harness. Author: PZA. Licence: GPLv3 or later.
using PZA.MeitouUi.Fuzz;
using PZA.NarkOS.Core;
using PZA.NarkOS.Meitou;

static class Program
{
    static int Main(string[] a) => PzaFuzz.Run("PZA's NarkOS for Meitou", a,
    [
        .. PzaFuzzUi.Settings("pza.narkos", () => new NarkSettings()),
        PzaFuzzUi.Strings(Strings.Table),
        new("shell.parse", 200000, Parse, fz =>
        {
            foreach (var what in new[] { "ok", "roundtrip", "err.open-quote", "err.too-long", "err.word-long", "err.too-many-args", "err.too-many-commands",
                         "err.bad-name", "err.control", "err.trailing-escape", "comment", "quoted" })
                fz.Expect(fz.Counted(what) > 0, $"'{what}' never happened in {fz.Case + 1} cases (a case that never happens is a failed test)");
        }),
        new("shell.run", 20000, RunShell),
        new("boot.at", 20000, BootAt),
        new("screen.pack", 20000, Pack),
        new("terminal.run", 5000, RunTerminal),
        new("compute", 20000, ComputeRule),
        new("shell.click", 20000, ClickRule),
        new("picture", 3000, PictureRule),
        new("session", 20000, SessionRule),
        new("session.click", 30000, SessionPickRule),
        new("trail", 250, TrailRule),
        new("save.read", 20000, SaveReadRule),
        new("map3d.war", 400, Map3dWarRule),
        new("lore.archive", 5000, LoreArchiveRule),
        new("mail.save", 5000, MailSaveRule),
        new("tape.deck", 3000, TapeDeckRule),
        new("desk.launcher", 3000, DeskLauncherRule),
    ]);

    static readonly string[] s_errors = ["err.too-long", "err.word-long", "err.too-many-args", "err.too-many-commands", "err.bad-name", "err.control",
        "err.trailing-escape", "err.open-quote"];

    const string Plain = "abcdefghijklmnopqrstuvwxyz0123456789._-ABCXYZ/+=:,!?@%^&*()[]{}<>|~`'";

    static string RandomWord(PzaFuzz fz, bool name)
    {
        int n = fz.Below(10) == 0 ? fz.Int(0, 90) : fz.Int(name ? 1 : 0, 12);
        var sb = new System.Text.StringBuilder();
        for (int i = 0; i < n; i++)
        {
            switch (fz.Below(name ? 12 : 8))
            {
                case 0: sb.Append(fz.Pick(new[] { ' ', '"', '\\', ';', '#', '\t' })); break;
                case 1: if (!name) sb.Append((char)fz.Int(0x80, 0x2FFF)); else sb.Append('x'); break;
                default: sb.Append(Plain[fz.Below(name ? 39 : Plain.Length)]); break;
            }
        }
        return sb.ToString();
    }

    static void Parse(PzaFuzz fz)
    {
        string line;
        List<string>? words = null;
        switch (fz.Below(6))
        {
            case 0:
            case 1:
            {
                words = [RandomWord(fz, true).ToLowerInvariant()];
                int n = fz.Below(8) == 0 ? fz.Int(0, 24) : fz.Int(0, 5);
                for (int i = 0; i < n; i++) words.Add(RandomWord(fz, false));
                line = CommandLine.Quote(words);
                break;
            }
            case 2:
            {
                var parts = new List<string>();
                int n = fz.Int(0, 12);
                for (int i = 0; i < n; i++) parts.Add(RandomWord(fz, true) + " " + RandomWord(fz, false));
                line = string.Join(fz.Bool() ? ";" : " ; ", parts);
                if (fz.Chance(0.2)) line += " # " + fz.Text(30);
                break;
            }
            case 3:
                line = fz.Mutate("ledger all; war 20 # the front\techo \"a \\\"b\\\" c\" \\; x", 600);
                break;
            case 4:
                line = new string('a', fz.Int(CommandLine.MaxLine - 2, CommandLine.MaxLine + 3));
                break;
            default:
                line = fz.Text(fz.Bool() ? 80 : 400);
                break;
        }
        if (line.Contains('"')) fz.Count("quoted");
        if (line.Contains('#')) fz.Count("comment");
        ParseResult r;
        try { r = CommandLine.Parse(line); }
        catch (Exception e) { fz.Expect(false, $"Parse threw {e.GetType().Name}: {PzaFuzzUi.Short(line)}"); return; }
        if (line.Length > CommandLine.MaxLine) fz.Expect(!r.Ok && r.Error == "err.too-long", $"a line of {line.Length} was not refused as too long");
        if (!r.Ok)
        {
            fz.Count(r.Error ?? "?");
            fz.Expect(Array.IndexOf(s_errors, r.Error) >= 0, $"unknown error '{r.Error}'");
            fz.Expect(r.ErrorAt >= 0 && r.ErrorAt <= line.Length, $"error column {r.ErrorAt} outside a line of {line.Length}");
            fz.Expect(r.Commands.Count == 0, "a refused line still gave commands");
            return;
        }
        fz.Count("ok");
        fz.Expect(r.Commands.Count <= CommandLine.MaxCommands, $"{r.Commands.Count} commands");
        foreach (var c in r.Commands)
        {
            fz.Expect(c.Name.Length is > 0 and <= CommandLine.MaxWord && c.Name.All(ch => ch is >= 'a' and <= 'z' or >= '0' and <= '9' or '.' or '_' or '-'),
                $"bad name '{PzaFuzzUi.Short(c.Name)}'");
            fz.Expect(c.Args.Count <= CommandLine.MaxArgs, $"{c.Args.Count} args");
            foreach (var w in c.Args)
                fz.Expect(w.Length <= CommandLine.MaxWord && !w.Any(ch => ch < ' ' && ch != '\t'), $"bad word '{PzaFuzzUi.Short(w)}'");
        }
        if (words is not null)
        {
            // the round trip: a quoted list of words that fits the caps parses back to exactly those words
            bool fits = words[0].Length is > 0 and <= CommandLine.MaxWord && words.Count - 1 <= CommandLine.MaxArgs
                && words.All(w => w.Length <= CommandLine.MaxWord) && line.Length <= CommandLine.MaxLine
                && words[0].All(ch => ch is >= 'a' and <= 'z' or >= '0' and <= '9' or '.' or '_' or '-');
            if (fits)
            {
                fz.Count("roundtrip");
                bool same = r.Commands.Count == 1 && r.Commands[0].Name == words[0] && r.Commands[0].Args.SequenceEqual(words.Skip(1));
                fz.Expect(same, $"round trip lost words: [{string.Join("|", words.Select(PzaFuzzUi.Short))}] -> '{PzaFuzzUi.Short(line)}' -> "
                    + $"[{string.Join("|", r.Commands.SelectMany(c => new[] { c.Name }.Concat(c.Args)).Select(PzaFuzzUi.Short))}]");
            }
        }
    }

    static void CheckScreen(PzaFuzz fz, Screen s, string what)
    {
        for (int r = 0; r < Screen.Rows; r++)
            for (int c = 0; c < Screen.Cols; c++)
            {
                int code = Screen.CodeOf(s[c, r]);
                if (code < Font.First || code > Font.Last) { fz.Expect(false, $"{what}: cell {c},{r} holds code {code}, outside the font"); return; }
            }
    }

    static void RunShell(PzaFuzz fz)
    {
        var shell = new Shell(fz.Bool() ? Flavour.NarkOS : Flavour.OkranOS);
        shell.Add(new ShellProgram("boom", "throws", _ => throw new InvalidOperationException("boom")));
        shell.Add(new ShellProgram("flood", "too much", args => Enumerable.Range(0, 1000).Select(i => new Line(fz.Text(90), (Ink)(i & 3)))));
        shell.Add(new ShellProgram("help", "a built-in's name", _ => []));   // refused: built-ins win
        shell.Host = fz.Bool() ? "outpost" : fz.Text(80);
        shell.Status = fz.Text(120);
        var screen = new Screen();
        int steps = fz.Int(1, 60);
        for (int i = 0; i < steps; i++)
        {
            switch (fz.Below(8))
            {
                case 6 when fz.Chance(0.3):
                {
                    var items = Enumerable.Range(0, fz.Int(0, 150)).Select(k => new MenuItem(fz.Bool() ? k.ToString() : fz.Text(8), fz.Text(140), fz.Bool() ? fz.Text(20) : "")).ToList();
                    shell.OpenMenu(new Menu(fz.Pick(new[] { "maint", "m", fz.Word(12) }), () => items, (it, a) => fz.Below(10) == 0 ? throw new InvalidOperationException() : fz.Text(200)));
                    for (int k = fz.Int(0, 12); k > 0; k--)
                    {
                        shell.Submit(fz.Pick(new[] { "", "n", "p", "q", "find " + fz.Text(30), fz.Int(-3, 160).ToString(), fz.Int(0, 160) + " " + fz.Text(40), fz.Text(60) }));
                        if (shell.ActiveMenu is { } m)
                        {
                            var ls = m.Lines();
                            fz.Expect(ls.Count <= Screen.Rows - 2 && ls.All(l => l.Text.Length <= Screen.Cols), $"the menu page is {ls.Count} lines, longest {ls.Max(l => l.Text.Length)}");
                        }
                    }
                    break;
                }
                case 7:
                    if (fz.Bool()) shell.Host = fz.Text(120);
                    else
                    {
                        shell.Submit("watch " + fz.Pick(new[] { fz.Double().ToString(System.Globalization.CultureInfo.InvariantCulture), "0", "-3", "1e9", "NaN", "2" }) + " " + fz.Pick(new[] { "flood", "help", "boom", "watch 1 help", fz.Text(40) }));
                        for (int k = fz.Int(0, 30); k > 0; k--) shell.TickWatch(fz.Below(6) == 0 ? fz.Double() : fz.Range(0, 1));
                    }
                    break;
                case 0: shell.Type((char)fz.Int(0, 0x2FF)); break;
                case 1: shell.Backspace(); break;
                case 2: shell.SetInput(fz.Text(400)); break;
                case 3: shell.Enter(); break;
                case 4: shell.Submit(fz.Pick(new[] { "flood", "boom", "help", "ls", "history", "echo " + fz.Text(80), "clear", "about", fz.Text(300) })); break;
                case 5: shell.Submit(fz.Mutate("flood; boom; echo \"x y\" z", 300)); break;
                default: for (int k = fz.Int(0, 300); k > 0; k--) shell.Type((char)fz.Int(0x20, 0x7E)); break;
            }
            fz.Expect(shell.Input.Length <= Shell.MaxInput, $"input {shell.Input.Length} chars");
            fz.Expect(shell.Watching is not { } w || (w.Every >= Shell.WatchMin && w.Every <= Shell.WatchMax && !w.Line.StartsWith("watch")),
                $"watch every {shell.Watching?.Every} '{shell.Watching?.Line}': out of {Shell.WatchMin}..{Shell.WatchMax}s, or a watch inside a watch");
            fz.Expect(shell.Host.Length is > 0 and <= Shell.MaxHost && shell.Prompt.Length <= Screen.Cols - 24, $"prompt '{PzaFuzzUi.Short(shell.Prompt)}' leaves too little room to type");
            fz.Expect(shell.Out.Lines.Count <= Screen.MaxLines, $"scrollback {shell.Out.Lines.Count} lines");
            fz.Expect(shell.Out.Lines.All(l => l.Text.Length <= Screen.Cols), "a scrollback line wider than the screen");
            try { shell.Draw(screen, fz.Bool()); }
            catch (Exception e) { fz.Expect(false, $"Draw threw {e.GetType().Name}"); return; }
            CheckScreen(fz, screen, "shell");
            shell.Request = null;
        }
        fz.Expect(shell.Programs.Count == 2, $"a program may not take a built-in's name ({shell.Programs.Count} programs)");
    }

    static double NastyTime(PzaFuzz fz) => fz.Below(4) switch
    {
        0 => fz.Double(),
        1 => fz.Range(0, 3),
        _ => fz.Range(0, 30),
    };

    static void BootAt(PzaFuzz fz)
    {
        var drivers = new List<Driver>();
        int n = fz.Below(5) == 0 ? fz.Int(0, 60) : fz.Int(0, 8);
        for (int i = 0; i < n; i++) drivers.Add(new Driver(fz.Text(40), fz.Text(40), fz.Bool()));
        Func<string, string, string>? t = fz.Bool() ? null : (k, en) => fz.Below(4) switch { 0 => fz.Text(300), 1 => "", _ => en };
        BootPlan plan;
        try { plan = BootPlan.Build(fz.Bool() ? Flavour.NarkOS : Flavour.OkranOS, fz.Below(10) == 0 ? null : drivers, t, fz.Text(30), fz.Text(30)); }
        catch (Exception e) { fz.Expect(false, $"Build threw {e.GetType().Name}"); return; }
        fz.Expect(plan.Steps <= BootPlan.MaxSteps, $"{plan.Steps} steps");
        fz.Expect(plan.ShellAt > BootPlan.PostAt && plan.ShellAt <= BootPlan.MaxSeconds, $"shell at {plan.ShellAt}");
        var screen = new Screen();
        double last = -1;
        float lastOpen = 0;
        var times = Enumerable.Range(0, 24).Select(_ => NastyTime(fz)).ToList();
        times.Sort();
        foreach (double time in times)
        {
            Tube tube;
            try { tube = plan.TubeAt(time); plan.Draw(screen, time); }
            catch (Exception e) { fz.Expect(false, $"TubeAt / Draw threw {e.GetType().Name} at {time}"); return; }
            foreach (var (name, v) in new[] { ("line", tube.LineWidth), ("open", tube.Open), ("flash", tube.Flash), ("wobble", tube.Wobble), ("text", tube.Text) })
                fz.Expect(float.IsFinite(v) && v is >= 0 and <= 1, $"{name} {v} at {time}");
            if (double.IsFinite(time) && time >= 0 && time > last)
            {
                fz.Expect(tube.Open >= lastOpen, $"the picture closed again: open {tube.Open} < {lastOpen} at {time}");
                lastOpen = tube.Open;
                last = time;
            }
            CheckScreen(fz, screen, "boot");
        }
    }

    static void Pack(PzaFuzz fz)
    {
        var s = new Screen();
        var want = new ushort[Screen.Cells];
        int n = fz.Int(0, 300);
        for (int i = 0; i < n; i++)
        {
            int k = fz.Below(Screen.Cells);
            var cell = Screen.Cell(fz.IntNasty(-5, 300), (Ink)fz.Below(4));
            s[k % Screen.Cols, k / Screen.Cols] = cell;
            want[k] = cell;
        }
        if (fz.Bool()) s.Put(fz.IntNasty(-80, 80), fz.IntNasty(-3, 30), fz.Text(100), (Ink)fz.Below(4));
        var packed = new float[Screen.PackedFloats];
        s.Pack(packed);
        foreach (var f in packed)
            if (!(f >= 0 && f < (1 << 20) && f == MathF.Floor(f))) { fz.Expect(false, $"packed value {f}"); return; }
        for (int i = 0; i < Screen.Cells; i++)
        {
            ushort cell = s[i % Screen.Cols, i / Screen.Cols];
            var back = Screen.Unpack(packed, i);
            if (back != (cell & 0x3FF)) { fz.Expect(false, $"cell {i}: {cell:X} came back {back:X}"); return; }
            int code = Screen.CodeOf(cell);
            if (code < Font.First || code > Font.Last) { fz.Expect(false, $"cell {i} code {code} outside the font"); return; }
        }
    }

    static void RunTerminal(PzaFuzz fz)
    {
        var shell = new Shell(Flavour.NarkOS);
        var term = new Terminal(shell, () => BootPlan.Build(fz.Bool() ? Flavour.NarkOS : Flavour.OkranOS, [new("a", "b", true)]));
        var screen = new Screen();
        int steps = fz.Int(1, 400);
        var before = term.Power;
        double clock = 0;
        for (int i = 0; i < steps; i++)
        {
            switch (fz.Below(30))
            {
                case 0: term.PowerOn(); break;
                case 1: term.PowerOff(); break;
                case 2: term.SkipBoot(); break;
                case 3: term.Demo(fz.Text(40), "ledger", fz.Text(250)); break;
                case 4: shell.Submit(fz.Pick(new[] { "reboot", "poweroff", "exit", "help" })); break;
                default: break;
            }
            var mid = term.Power;
            clock = term.Clock;   // an action may start a new boot or shutdown (the clock starts again from 0)
            double dt = fz.Below(8) == 0 ? fz.Double() : fz.Range(0, 0.2);
            term.Advance(dt);
            if (term.Power == mid && mid is Power.Booting or Power.ShuttingDown)
                fz.Expect(term.Clock >= clock, $"the {mid} clock ran backwards: {term.Clock} < {clock}");
            clock = term.Clock;
            var tube = term.Tube();
            fz.Expect(float.IsFinite(tube.Open) && tube.Open is >= 0 and <= 1 && float.IsFinite(tube.LineWidth) && tube.LineWidth is >= 0 and <= 1,
                $"tube {tube} in {term.Power}");
            term.Draw(screen);
            CheckScreen(fz, screen, "terminal");
            fz.Expect(term.TakeCues().Count <= 2000, "cues pile up");
            before = term.Power;
        }
    }

    /// <summary>compute: Budget is 0 below one core, PerCore x cores up to MaxCores, never more than MaxBudget, never falls as cores rise,
    /// and CanBoot exactly when the budget is above 0. The boot's POST shows the count it was given.</summary>
    static void ComputeRule(PzaFuzz fz)
    {
        int a = fz.IntNasty(-20, 40), b = fz.IntNasty(-20, 40);
        if (a > b) (a, b) = (b, a);
        long ba = Compute.Budget(a), bb = Compute.Budget(b);
        fz.Expect(ba >= 0 && bb <= Compute.MaxBudget, $"budget {ba} / {bb} out of 0..{Compute.MaxBudget}");
        fz.Expect(ba <= bb, $"more cores, less compute: {a} -> {ba}, {b} -> {bb}");
        fz.Expect(Compute.CanBoot(a) == (ba > 0), $"CanBoot({a}) disagrees with budget {ba}");
        if (a >= 1 && a <= Compute.MaxCores) fz.Expect(ba == a * Compute.PerCore, $"{a} cores gave {ba}");
        if (fz.Chance(0.05))
        {
            int n = fz.Int(0, 12);
            var plan = BootPlan.Build(Flavour.NarkOS, [], cores: n);
            var screen = new Screen();
            plan.Draw(screen, plan.LogoAt - 0.01);
            string t = screen.Text();
            fz.Expect(n == 0 ? t.Contains("none found") : t.Contains($"AI CORE: {n} found") && t.Contains(Compute.Ops(n)), $"the POST for {n} cores: no core line");
        }
    }

    /// <summary>shell.click (user 2026-12-05: the mouse on the CRT): a click never throws, never runs a hidden program, runs nothing on the
    /// status bar, the prompt line or off the screen, and what it runs is a clickable name or a row of the open menu. CrtMap: a point on the
    /// glass gives a cell inside the 60 x 25 grid, a point off the glass or not a number gives none, the middle of flat glass is the middle cell.</summary>
    static void ClickRule(PzaFuzz fz)
    {
        bool hiddenRan = false;
        var shell = new Shell(fz.Bool() ? Flavour.NarkOS : Flavour.OkranOS);
        shell.Add(new ShellProgram("ledger", "supplies", _ => [new("ok", Ink.Normal)]));
        shell.Add(new ShellProgram("war", "the war", _ => [new("war", Ink.Normal)]));
        shell.Add(new ShellProgram("maint", "secret", _ => { hiddenRan = true; return [new("in", Ink.Normal)]; }) { Hidden = true });
        string[] words = ["ledger", "war", "maint", "ls", "help", "n", "q", "  maint     secret", "  ledger    supplies", "root@outpost:~$ maint"];
        int lines = fz.Int(0, 30);
        for (int i = 0; i < lines; i++)
            shell.Out.Add(fz.Bool() ? fz.Pick(words) : fz.Text(70), (Ink)fz.Int(0, 3));
        Menu? menu = null;
        if (fz.Chance(0.3))
        {
            int count = fz.Int(0, 40);
            menu = new Menu("maint", () => [.. Enumerable.Range(1, count).Select(k => new MenuItem(k.ToString(System.Globalization.CultureInfo.InvariantCulture), fz.Text(30), ""))], (_, _) => "ran");
            shell.OpenMenu(menu);
            fz.Count("menu");
        }
        var screen = new Screen();
        shell.Draw(screen, fz.Bool());
        var rows = screen.Text().Split('\n');
        int col, row;
        if (fz.Chance(0.4))
        {
            // aim at a word: a hidden program's name half the time
            string aim = fz.Bool() ? "maint" : fz.Pick(new[] { "ledger", "ls", "q", "war" });
            row = fz.Int(0, Screen.Rows - 1);
            int at = rows[row].IndexOf(aim, StringComparison.Ordinal);
            col = at >= 0 ? at + fz.Int(0, aim.Length - 1) : fz.Int(0, Screen.Cols - 1);
            if (at >= 0 && aim == "maint") fz.Count("aimHidden");
        }
        else { col = fz.IntNasty(-5, 70); row = fz.IntNasty(-5, 30); }
        string? ran = null;
        try { ran = shell.Click(screen, col, row); }
        catch (Exception e) { fz.Expect(false, $"Click({col},{row}) threw {e.GetType().Name}: {e.Message}"); return; }
        fz.Expect(!hiddenRan, $"a click ran the hidden program (cell {col},{row}: '{(row >= 0 && row < rows.Length ? rows[row] : "")}')");
        if (row <= 0 || row >= Screen.Rows - 1 || col < 0 || col >= Screen.Cols) fz.Expect(ran is null, $"a click at {col},{row} ran '{ran}'");
        if (ran is not null)
        {
            fz.Count("ran");
            if (menu is null) fz.Expect(Shell.IsBuiltIn(ran) || ran is "ledger" or "war", $"a click ran '{ran}', not a clickable name");
            else fz.Expect(ran is "n" or "p" or "q" || int.TryParse(ran, out _), $"a click in the menu ran '{ran}'");
        }
        else fz.Count("none");

        float k = fz.Bool() ? 0f : fz.Float(-1, 2), gx = fz.Float(-1.5f, 1.5f), gy = fz.Float(-1.5f, 1.5f);
        var cell = CrtMap.CellAt(gx, gy, k);
        if (cell is { } c) fz.Expect(c.Col >= 0 && c.Col < Screen.Cols && c.Row >= 0 && c.Row < Screen.Rows, $"CellAt({gx},{gy},{k}) = {c}");
        if (!float.IsFinite(gx) || !float.IsFinite(gy) || MathF.Abs(gx) > 1 || MathF.Abs(gy) > 1) fz.Expect(cell is null, $"CellAt({gx},{gy},{k}) off the glass gave {cell}");
        var mid = CrtMap.CellAt(0.001f, 0.001f, 0f);
        fz.Expect(mid is { Col: Screen.Cols / 2, Row: Screen.Rows / 2 }, $"the middle of flat glass is {mid}");
    }

    // the .npic reader and the pack: any bytes are refused or read whole (never a throw); a picture read back is the one written; the shader's
    // read of the pack (Picture.Unpack) gives every pixel's tone; 'show' and 'clear' keep the output below the picture
    static void PictureRule(PzaFuzz fz)
    {
        var p = new Picture("p");
        int fill = fz.Below(4);
        for (int y = 0; y < Picture.Height; y++)
            for (int x = 0; x < Picture.Width; x++)
                p[x, y] = fill switch { 0 => (Tone)fz.Below(3), 1 => Tone.Off, 2 => (Tone)((x + y) % 3), _ => (Tone)fz.Int(0, 255) };
        foreach (var (x, y) in new[] { (-1, 0), (0, -1), (Picture.Width, 0), (0, Picture.Height), (int.MinValue, int.MaxValue) })
            fz.Expect(p[x, y] == Tone.Off, $"a pixel off the picture ({x}, {y}) reads {p[x, y]}");
        var packed = new float[Picture.PackedFloats];
        p.Pack(packed);
        foreach (float f in packed) fz.Expect(f >= 0 && f < 16777216f && f == MathF.Floor(f), $"a packed float {f} is not an exact 24-bit integer");
        for (int k = 0; k < 200; k++)
        {
            int x = fz.Int(0, Picture.Width - 1), y = fz.Int(0, Picture.Height - 1);
            fz.Expect(Picture.Unpack(packed, x, y) == p[x, y], $"pixel ({x}, {y}): packed {Picture.Unpack(packed, x, y)}, picture {p[x, y]}");
        }
        byte[] file = p.ToFile();
        var back = Picture.Parse("p", file);
        fz.Expect(back is not null, "a written picture is refused");
        if (back is not null)
            for (int k = 0; k < 200; k++)
            {
                int x = fz.Int(0, Picture.Width - 1), y = fz.Int(0, Picture.Height - 1);
                fz.Expect(back[x, y] == p[x, y], $"pixel ({x}, {y}) after the file: {back[x, y]}, was {p[x, y]}");
            }
        // broken files: cut, grown, a wrong head, a wrong size, random bytes
        byte[] bad = fz.Below(5) switch
        {
            0 => file[..fz.Int(0, file.Length - 1)],
            1 => [.. file, .. new byte[fz.Int(1, 9)]],
            2 => ((Func<byte[]>)(() => { var b = (byte[])file.Clone(); b[fz.Int(0, 4)] ^= (byte)fz.Int(1, 255); return b; }))(),
            3 => ((Func<byte[]>)(() => { var b = (byte[])file.Clone(); b[fz.Int(5, 8)] = (byte)fz.Int(0, 255); return b; }))(),
            _ => Enumerable.Range(0, fz.Int(0, 40)).Select(_ => (byte)fz.Int(0, 255)).ToArray(),
        };
        Picture? q = null;
        try { q = Picture.Parse("q", bad); }
        catch (Exception e) { fz.Expect(false, "Parse threw " + e.GetType().Name); }
        if (q is not null)
        {
            fz.Count("odd file read");
            int w = bad[5] | bad[6] << 8, h = bad[7] | bad[8] << 8;
            fz.Expect(w >= 1 && w <= Picture.Width && h >= 1 && h <= Picture.Height && bad.Length == 9 + (w * h + 3) / 4,
                $"a file of {bad.Length} bytes, {w} x {h}, was read");
        }
        // a small picture is centred
        int sw = fz.Int(1, Picture.Width), sh = fz.Int(1, Picture.Height);
        var small = new byte[9 + (sw * sh + 3) / 4];
        small[0] = (byte)'N'; small[1] = (byte)'P'; small[2] = (byte)'I'; small[3] = (byte)'C'; small[4] = 1;
        small[5] = (byte)(sw & 255); small[6] = (byte)(sw >> 8); small[7] = (byte)(sh & 255); small[8] = (byte)(sh >> 8);
        for (int i = 9; i < small.Length; i++) small[i] = 0xAA;   // every pixel Lit
        var sp = Picture.Parse("s", small);
        fz.Expect(sp is not null && sp.Count().Lit == sw * sh && sp[(Picture.Width - sw) / 2, (Picture.Height - sh) / 2] == Tone.Lit,
            $"a {sw} x {sh} picture is not read whole and centred ({sp?.Count().Lit} lit)");
        // the shell: the output stays below the picture, clear takes it away
        var shell = new Shell(Flavour.NarkOS) { Pictures = new Dictionary<string, Picture> { ["p"] = p } };
        var screen = new Screen();
        shell.Submit(fz.Pick(new[] { "show p", "show", "show nothing", "show off", fz.Text(20) }));
        for (int i = 0; i < fz.Int(0, 30); i++) shell.Submit("echo " + i);
        shell.Draw(screen, true);
        if (screen.Picture is not null)
        {
            fz.Count("shown");
            for (int r = Picture.FirstRow; r < Picture.FirstRow + Picture.Rows; r++)
                for (int c = 0; c < Screen.Cols; c++)
                    fz.Expect(Screen.CodeOf(screen[c, r]) == ' ', $"text at ({c}, {r}) under the picture");
            shell.Submit("clear");
            shell.Draw(screen, true);
            fz.Expect(screen.Picture is null, "clear left the picture up");
        }
    }

    // interactive programs: whatever a session does (a hostile prompt, a flood, a throw, Done at any turn), the shell keeps its rules: the
    // prompt is short and printable, a turn adds at most the cap, q always leaves, a throw ends it, Close is called once per session and
    // never on a live one, power-off ends it
    sealed class FakeSession(PzaFuzz fz, Action closed) : IShellSession
    {
        public bool Closing;
        public int Turns;
        public string Prompt => fz.Below(6) switch { 0 => fz.Text(200), 1 => "", 2 => "x\u0001y\u007f\u2603z", 3 => throw new InvalidOperationException("prompt"), _ => "game> " };
        public bool Done { get; private set; }
        public int MaxPulled;
        public bool Threw;
        IEnumerable<Line> Lines()
        {
            int n = fz.Below(8) == 0 ? fz.Int(0, 600) : fz.Int(0, 6);
            int pulled = 0;
            for (int i = 0; i < n; i++) { MaxPulled = Math.Max(MaxPulled, ++pulled); yield return new Line(fz.Text(fz.Below(5) == 0 ? 200 : 30), (Ink)fz.Int(0, 3)); }
            if (fz.Below(12) == 0) { Threw = true; throw new InvalidOperationException("session"); }
            if (fz.Below(10) == 0) Done = true;
        }
        public IEnumerable<Line> Start() => Lines();
        public IEnumerable<Line> Input(string line)
        {
            Turns++;
            fz.Expect(!Closing, "Input after Close");
            fz.Expect(line.Length <= Shell.MaxInput, $"a line of {line.Length} reached the session");
            fz.Expect(!line.Trim().Equals("q", StringComparison.OrdinalIgnoreCase) && !line.Trim().Equals("quit", StringComparison.OrdinalIgnoreCase), "q reached the program");
            return Lines();
        }
        public void Close()
        {
            fz.Expect(!Closing, "Close called twice");
            Closing = true;
            closed();
            if (fz.Below(8) == 0) throw new InvalidOperationException("close");
        }
    }

    static void SessionRule(PzaFuzz fz)
    {
        var shell = new Shell(fz.Bool() ? Flavour.NarkOS : Flavour.OkranOS);
        int opened = 0, closed = 0;
        FakeSession? last = null;
        shell.Add(new ShellProgram("game", "a game", _ => [new("one shot", Ink.Normal)])
        {
            Session = args =>
            {
                if (fz.Below(6) == 0) return null;
                if (fz.Below(40) == 0) throw new InvalidOperationException("open");
                opened++;
                return last = new FakeSession(fz, () => closed++);
            },
        });
        shell.Add(new ShellProgram("plain", "no session", _ => [new("plain", Ink.Normal)]));
        var screen = new Screen();
        var term = new Terminal(shell, () => BootPlan.Build(Flavour.NarkOS, []));
        term.PowerOn();
        for (int step = 0; step < 40; step++)
        {
            switch (fz.Below(9))
            {
                case 0: case 1: shell.Submit(fz.Pick(new[] { "game", "game x y", "game; echo no", "plain", "watch 1 game", "help" })); break;
                case 2: case 3: shell.Submit(fz.Pick(new[] { "q", "Q", " quit ", "move", "", "1", fz.Text(40), new string('z', 5000) })); break;
                case 4: shell.Click(screen, fz.Int(-2, Screen.Cols + 2), fz.Int(-2, Screen.Rows + 2)); break;
                case 5: for (int i = 0; i < fz.Int(0, 40); i++) shell.TickWatch(fz.Double()); break;
                case 6: term.PowerOff(); fz.Expect(shell.ActiveSession is null, "a session survived power-off"); break;
                case 7: shell.Submit("q"); break;
                default: shell.Draw(screen, fz.Bool()); break;
            }
            if (shell.ActiveSession is not null)
            {
                fz.Count("open");
                string p = shell.Prompt;
                fz.Expect(p.Length is >= 1 and <= Shell.MaxSessionPrompt && p.All(c => c >= ' ' && c <= '~'), $"the session prompt '{PzaFuzzUi.Short(p)}' is not short and printable");
                fz.Expect(!ReferenceEquals(last, null) && !last.Closing, "an open session was closed");
                fz.Expect(!ReferenceEquals(shell.ActiveSession, last) || !last!.Threw, "a session that threw is still open");
            }
            fz.Expect(shell.Out.Lines.Count <= Screen.MaxLines && (last is null || last.MaxPulled <= Shell.MaxOutputPerCommand + 1), $"the shell pulled {last?.MaxPulled} lines from one turn (cap {Shell.MaxOutputPerCommand})");
            shell.Draw(screen, true);
            CheckScreen(fz, screen, "session");
            fz.Expect(closed <= opened, $"closed {closed} sessions of {opened} opened");
            fz.Expect(opened - closed == (shell.ActiveSession is null ? 0 : 1), $"{opened} opened, {closed} closed, active {(shell.ActiveSession is null ? 0 : 1)}");
        }
    }


    // ASHLANDS TRAIL, the real trail.lua through the real MeitouMoonscript host (copied beside the harness): random lines in every mode,
    // the game's own ~check after each, no Lua fault, the session never left open on a dead program
    static readonly LocalScriptHost s_luaHost = new("0.1.8", _ => { });

    /// <summary>The folder that holds programs	rail.lua: beside the harness, or in the build folder the harness runs a copy of.</summary>
    static string TrailFolder()
    {
        foreach (var d in new[] { AppContext.BaseDirectory, Path.Combine(AppContext.BaseDirectory, "..", "bin"), Path.Combine(AppContext.BaseDirectory, "..") })
            if (File.Exists(Path.Combine(d, "programs", "trail.lua"))) return Path.GetFullPath(d);
        return AppContext.BaseDirectory;
    }

    static void TrailRule(PzaFuzz fz)
    {
        var log = new List<string>();
        ulong seed = fz.NextU64();
        var saves = new MemSaves();
        Shell Open()
        {
            var sh = new Shell(Flavour.NarkOS);
            var runner = new ProgramRunner(s_luaHost, TrailFolder(), log.Add, () => 400_000_000, () => seed, saves) { Shell = sh };
            foreach (var p in runner.Load()) sh.Add(p);
            sh.Submit("trail");
            return sh;
        }
        string[] pool = ["1", "2", "3", "4", "5", "6", "7", "8", "9", "", "", "", "0", "done", "again", "1 3", "2 5", "3 99", "x", "-1", "99", "Bob", "7 1", "1 0", "   ", "~check"];
        var shell = Open();
        fz.Expect(shell.ActiveSession is not null, "trail did not open: " + string.Join(" / ", log.Take(1)) + " out: " + string.Join(" / ", shell.Out.Lines.TakeLast(3).Select(l => l.Text)));
        bool canResume = false;   // the game's save holds a journey (written at every stop menu, dropped when a journey ends)
        for (int i = 0; i < 400 && shell.ActiveSession is not null; i++)
        {
            if (i > 12 && fz.Below(70) == 0)
            {
                // leave with q and come back: the save decides what is offered
                shell.Submit("q");
                fz.Expect(shell.ActiveSession is null, "q did not leave the game");
                seed = fz.NextU64();
                shell = Open();
                string first = string.Join("\n", shell.Out.Lines.Select(l => l.Text));
                bool offered = first.Contains("Your caravan waits");
                fz.Expect(shell.ActiveSession is not null && offered == canResume, $"after q the game {(offered ? "offers" : "does not offer")} a journey but the save {(canResume ? "holds" : "holds none")}");
                if (offered) fz.Count("resumed");
                if (shell.ActiveSession is null) break;
                continue;
            }
            string line = i switch { 0 => fz.Pick(new[] { "1", "2", "3" }), 1 => fz.Pick(new[] { "Rnd", "", fz.Text(20) }), 2 => "1 2", 3 => "2 6", 4 => "3 4", 5 => "4 2", 6 => "done", 7 => "", _ => fz.Below(6) == 0 ? fz.Text(12) : fz.Pick(pool) };
            shell.Submit(line);
            if (shell.ActiveSession is null) break;
            shell.Submit("~check");
            string last = shell.Out.Lines[^1].Text;
            fz.Expect(last == "~ok", $"after '{PzaFuzzUi.Short(line)}' step {i}: {last}");
            if (last != "~ok") break;
            string text = string.Join("\n", shell.Out.Lines.Select(l => l.Text));
            if (text.Contains("q  Save and quit")) canResume = true;
            if (text.Contains("THE CARAVAN IS LOST") || text.Contains("THE END OF THE ROAD") || text.Contains("THE ROAD WINS")) canResume = false;
            foreach (var key in new[] { "DUST KING", "SHARK", "MUD TOWN", "BLACK DESERT CITY", "SKINHOUSE", "TWO ROADS", "BLED", "STARV", "GRAVE", "THE END OF THE ROAD", "THE CARAVAN IS LOST" })
                if (text.Contains(key)) fz.Count(key.ToLowerInvariant());
        }
        fz.Expect(log.Count == 0, "a Lua fault: " + string.Join(" / ", log.Take(2)));
    }

    sealed class MemSaves : IProgramSaves
    {
        readonly Dictionary<string, byte[]> _d = [];
        public byte[]? Get(string name) => _d.GetValueOrDefault(name);
        public void Set(string name, byte[] data) => _d[name] = data;
    }

    // NarkSave.Read on hostile streams: never throws, never more than the caps, and what Write made comes back whole
    static void SaveReadRule(PzaFuzz fz)
    {
        var good = new NarkSave();
        int n = fz.Int(0, 24);
        for (int i = 0; i < n; i++)
            good.Set(fz.Below(8) == 0 ? fz.Pick(new[] { "BAD NAME", "", new string('z', 40), "a b" }) : fz.Below(3) == 0 ? "trail" : "n" + fz.Int(0, 15), Enumerable.Range(0, fz.Int(0, 60)).Select(_ => (byte)fz.Int(0, 255)).ToArray());
        fz.Expect(good.Count <= NarkSave.MaxPrograms, $"{good.Count} programs kept (cap {NarkSave.MaxPrograms})");
        var ms = new MemoryStream();
        good.Write(ms);
        byte[] bytes = ms.ToArray();
        var again = new NarkSave();
        again.Read(new MemoryStream(bytes));
        fz.Expect(again.Count == good.Count, $"a round trip kept {again.Count} of {good.Count} programs");
        // hostile: a cut, a flipped byte, a made-up count or length, random bytes
        byte[] bad = fz.Below(5) switch
        {
            0 => bytes[..fz.Int(0, bytes.Length)],
            1 => ((Func<byte[]>)(() => { var b = (byte[])bytes.Clone(); if (b.Length > 0) b[fz.Int(0, b.Length - 1)] ^= (byte)fz.Int(1, 255); return b; }))(),
            2 => ((Func<byte[]>)(() => { var b = (byte[])bytes.Clone(); if (b.Length > 7) { b[4] = (byte)fz.Int(0, 255); b[5] = (byte)fz.Int(0, 255); b[6] = (byte)fz.Int(0, 255); b[7] = 0x7F; } return b; }))(),
            3 => Enumerable.Range(0, fz.Int(0, 200)).Select(_ => (byte)fz.Int(0, 255)).ToArray(),
            _ => [.. BitConverter.GetBytes(NarkSave.Format), .. BitConverter.GetBytes(fz.Int(-5, 100000))],
        };
        var victim = new NarkSave();
        victim.Set("keep", [7]);
        try { victim.Read(new MemoryStream(bad)); }
        catch (Exception e) { fz.Expect(false, "Read threw " + e.GetType().Name); return; }
        fz.Expect(victim.Count <= NarkSave.MaxPrograms, $"a hostile stream left {victim.Count} programs (cap {NarkSave.MaxPrograms})");
        foreach (var name in new[] { "keep", "trail", "a", "b-c", "x.y", "p0", "p1", "p2" })
            if (victim.Get(name) is { } v) fz.Expect(v.Length <= NarkSave.MaxBytes, $"a program's bytes are {v.Length} (cap {NarkSave.MaxBytes})");
        if (victim.Get("keep") is null) fz.Count("replaced");
    }

    /// <summary>Some option marker with this key on the line: the key at the line start or after three spaces, then two spaces and a word.</summary>
    static bool HasMarker(string line, string key)
    {
        for (int i = 0; i + key.Length + 2 < line.Length; i++)
        {
            if (string.CompareOrdinal(line, i, key, 0, key.Length) != 0) continue;
            int e = i + key.Length;
            if (line[e] != ' ' || line[e + 1] != ' ' || line[e + 2] == ' ') continue;
            int lead = 0;
            while (i - lead - 1 >= 0 && line[i - lead - 1] == ' ') lead++;
            if (i - lead == 0 || lead >= 3) return true;
        }
        return false;
    }

    // Shell.SessionPick: a click inside a game. Never throws; "" only on a line with [Enter]; a number only when that number heads an option
    // (start of line, or after three spaces, then two spaces and a word); a word only the one under the click; a status line is nothing
    static void SessionPickRule(PzaFuzz fz)
    {
        string[] bits = ["1  Fight", "2  Run for it", "3  Pay", "   ", "    ", "  ", " ", "Day 0   Cats 3", "Food 120   Water 80", "[Enter]", "again", "q", "done", "10  Ten", "7 ", "42", "a", "hello world", "(60 cats)"];
        var sb = new System.Text.StringBuilder();
        int n = fz.Int(0, 7);
        for (int i = 0; i < n; i++) sb.Append(fz.Pick(bits)).Append(fz.Pick(new[] { "", " ", "  ", "   ", "    " }));
        string line = fz.Below(15) == 0 ? fz.Text(70) : sb.ToString();
        int col = fz.Int(-3, line.Length + 3);
        string? pick = null;
        try { pick = Shell.SessionPick(line, col); }
        catch (Exception e) { fz.Expect(false, "SessionPick threw " + e.GetType().Name + " on '" + PzaFuzzUi.Short(line) + "'"); return; }
        if (line.Contains("[Enter]") && col >= 0 && col < line.Length) fz.Expect(pick == "", $"a click on a [Enter] line gave '{pick}'");
        if (pick is null) return;
        fz.Count("picked");
        bool inRange = col >= 0 && col < line.Length;
        fz.Expect(inRange, $"a pick ('{pick}') for a column off the line");
        if (pick.Length == 0) { fz.Expect(line.Contains("[Enter]"), "an empty pick on a line without [Enter]"); return; }
        if (pick.All(char.IsAsciiDigit))
        {
            int at = line.IndexOf(pick, StringComparison.Ordinal);
            fz.Expect(at >= 0 && line.Contains(pick + "  "), $"pick {pick} is not an option of '{PzaFuzzUi.Short(line)}'");
            fz.Expect(HasMarker(line, pick), $"pick {pick} on '{PzaFuzzUi.Short(line)}' has no marker");
            return;
        }
        if (pick == "q" && HasMarker(line, "q")) return;   // a "q  Save and quit" row: the whole row is the option
        fz.Expect(pick is "done" or "again" or "q" or "quit" && Shell.WordAt(line, col).Equals(pick, StringComparison.OrdinalIgnoreCase), $"pick '{pick}' is not the word under column {col} of '{PzaFuzzUi.Short(line)}'");
    }

    // map3d.war: Dustlife war layer fed hostile data (NaN/Inf/huge positions, null/empty holders, thousands of places, very long names, throwing callback).
    static void Map3dWarRule(PzaFuzz fz)
    {
        bool useRgba = fz.Bool();
        bool prevRgba = RgbaBuffer.Enabled;
        RgbaBuffer.Enabled = useRgba;
        try
        {
            int mode = fz.Below(6);
            Func<TopoWarState> getWar;
            if (mode == 0)
            {
                fz.Count("throwing");
                getWar = () => throw new InvalidOperationException("bad dustlife");
            }
            else if (mode == 1)
            {
                fz.Count("missing");
                getWar = () => TopoWarState.Unavailable;
            }
            else if (mode == 2)
            {
                fz.Count("inactive");
                getWar = () => new TopoWarState(true, false, []);
            }
            else
            {
                int n = mode == 3 ? fz.Int(2000, 3500) : fz.Int(0, 80);
                if (n >= 2000) fz.Count("thousands");
                var places = new TopoWarPlace[n];
                string[] kinds = ["base", "resource", "territory", "lair", "", "UNKNOWN_KIND"];
                string[] holders = ["", "   ", "holy_nation", "united_cities", "shek_kingdom", new string('F', 600), "bad\0\n\t\rkey"];
                for (int i = 0; i < n; i++)
                {
                    float x = fz.Below(7) switch
                    {
                        0 => float.NaN,
                        1 => float.PositiveInfinity,
                        2 => float.NegativeInfinity,
                        3 => fz.Bool() ? 1e9f : -1e9f,
                        _ => (float)fz.Int(-160000, 160000),
                    };
                    float z = fz.Below(7) switch
                    {
                        0 => float.NaN,
                        1 => float.PositiveInfinity,
                        2 => -1e9f,
                        _ => (float)fz.Int(-160000, 160000),
                    };
                    string hk = fz.Pick(holders);
                    string hn = fz.Below(5) == 0 ? new string('A', fz.Int(100, 600)) : hk;
                    string name = fz.Below(5) == 0 ? new string('N', fz.Int(100, 500)) : "Place_" + i;
                    places[i] = new TopoWarPlace("t" + i, "town:t" + i, name, fz.Pick(kinds), hk, hn, fz.Below(6) == 0, x, z);
                }
                getWar = () => new TopoWarState(true, true, places);
            }

            var map = new TopoMapGame(
                getHero: () => new TopoHero("Beep", new System.Numerics.Vector3(0f, 1200f, 0f)),
                sampleHeight: (_, _) => 1000f,
                getWar: getWar,
                warMode: true,
                getCaravans: () => mode == 0 ? throw new InvalidOperationException("bad supply") : new TopoCaravanState(true, true, [new("uc", "A", "B", "food", 10, fz.Bool(), fz.Bool() ? float.NaN : 1000f, -2000f)]),
                caravanMode: fz.Bool());
            fz.Expect(map.WarLayer, "map3d starts with war layer on");
            fz.Expect(map.WarHeldCount >= 0 && map.WarSiegeCount >= 0 && map.CaravanCount >= 0, "war/caravan counts non-negative");
            var col0 = map.FactionColourOf("holy_nation");
            map.Tick(0.1);
            map.OnKey('g');
            map.OnKey('t');
            map.OnKey('t');
            map.Tick(0.1);
            fz.Expect(map.FactionColourOf("holy_nation") == col0, "faction colour stays stable for the session");
        }
        catch (Exception e)
        {
            fz.Expect(false, $"map3d.war threw {e.GetType().Name}: {e.Message}");
        }
        finally
        {
            RgbaBuffer.Enabled = prevRgba;
        }
    }

    static void LoreArchiveRule(PzaFuzz fz)
    {
        var toks = new List<string>();
        foreach (var t in LoreArchive.AllTokens)
            if (fz.Chance(0.2)) toks.Add(t.Id);
        var auth = new OperatorAuth(fz.Bool() ? "Beep" : fz.Text(80), fz.Bool(), toks);
        string? matched = LoreArchive.MatchToken(fz.Text(40), fz.Text(80));
        if (matched is not null)
            fz.Expect(LoreArchive.AllTokens.Any(t => t.Id == matched), $"unknown token '{matched}'");
        string[] queries = ["", "list", "tokens", "origin", "empires", "obedience", "stobe", "catlon", "dome1", "dome2", "dome3", "dome4", "arach", "bogus", fz.Text(40)];
        var lines = LoreArchive.RunArchive(auth, [fz.Pick(queries)]).ToList();
        fz.Expect(lines.Count > 0 && lines.All(l => l.Text.Length <= Screen.Cols), "RunArchive fits within screen width");
        var who = LoreArchive.RunWhoAmI(auth).ToList();
        fz.Expect(who.Count >= 3 && who.All(l => l.Text.Length <= Screen.Cols), "RunWhoAmI fits within screen width");
    }

    static void MailSaveRule(PzaFuzz fz)
    {
        var mb = new MailBox();
        var auth = new OperatorAuth(fz.Text(40), fz.Bool(), fz.Bool() ? ["ai_core"] : []);
        int ops = fz.Int(1, 10);
        for (int i = 0; i < ops; i++)
        {
            switch (fz.Below(4))
            {
                case 0: mb.Run(auth, ["send", fz.Text(30), fz.Text(260)]).ToList(); break;
                case 1: mb.Run(auth, ["read", fz.Int(-2, 70).ToString()]).ToList(); break;
                case 2: mb.Run(auth, ["list"]).ToList(); break;
                default: mb.Run(auth, ["clear"]).ToList(); break;
            }
        }
        fz.Expect(mb.SentCount <= MailBox.MaxMessages, $"MailBox exceeded cap ({mb.SentCount})");
        byte[] bytes = mb.SaveBytes();
        var back = new MailBox();
        fz.Expect(back.LoadBytes(bytes) && back.SentCount == mb.SentCount, "MailBox round-trip failed");
        byte[] bad = fz.Below(3) switch
        {
            0 => bytes[..fz.Int(0, bytes.Length)],
            1 => Enumerable.Range(0, fz.Int(0, 120)).Select(_ => (byte)fz.Int(0, 255)).ToArray(),
            _ => [0x4D, 0x41, 0x49, 0x4C, 1, 0xFF, 0xFF, 0xFF, 0x7F],
        };
        try { back.LoadBytes(bad); }
        catch (Exception e) { fz.Expect(false, $"MailBox.LoadBytes threw {e.GetType().Name}"); }
        fz.Expect(back.SentCount <= MailBox.MaxMessages, "MailBox cap broken after hostile load");
    }

    static void TapeDeckRule(PzaFuzz fz)
    {
        var tp = new TapePlayer();
        var auth = new OperatorAuth(fz.Text(30), fz.Bool(), fz.Bool() ? ["cpu_catlon"] : []);
        string[] queries = ["", "list", "stop", "eject", "finch", "iyo", "catlon", "bogus", fz.Text(30)];
        var lines = tp.RunCommand(auth, [fz.Pick(queries)]).ToList();
        fz.Expect(lines.All(l => l.Text.Length <= Screen.Cols), "TapePlayer.RunCommand fits within screen width");
        var j = fz.Pick(TapePlayer.Journals);
        var sess = new TapeSession(tp, j, fz.Bool(), _ => { }, () => { });
        var sc = new Screen();
        for (int i = 0; i < 6; i++)
        {
            double dt = fz.Below(4) == 0 ? fz.Double() : fz.Range(0, 1.5);
            tp.Advance(dt);
            sess.Tick(dt);
            sess.DrawOverlay(sc);
        }
        sess.OnKey(fz.Pick(new[] { 'b', 'q', 's', 'x', 'r', 'z' }));
    }

    static void DeskLauncherRule(PzaFuzz fz)
    {
        string? launched = null;
        var auth = new OperatorAuth(fz.Text(24), fz.Bool(), fz.Bool() ? ["ai_core"] : []);
        var desk = new DesktopSession(() => auth, cmd => launched = cmd);
        desk.Hover(fz.Float(-1f, 2f), fz.Float(-1f, 2f));
        desk.Tick(fz.Range(0, 0.5));
        if (fz.Bool()) desk.OnMouseClick(fz.Float(-1.5f, 1.5f), fz.Float(-1.5f, 1.5f));
        else desk.OnKey(fz.Pick(new[] { '1', '2', '3', '4', '5', '6', '7', '8', '9', '0', 'a', 'c', 'w', 's', 'j', 'l', '\r', 'q', 'z' }));
        if (launched is not null)
            fz.Expect(DesktopSession.Tiles.Any(t => t.Command == launched), $"unexpected launch '{launched}'");
    }
}
