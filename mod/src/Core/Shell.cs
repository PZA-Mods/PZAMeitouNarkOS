// PZA's NarkOS: the shell, game-free. Author: PZA. Licence: GPLv3 or later.
// Holds the scrollback, the line being typed, the history and the programs; draws the shell screen (status bar, output, prompt). Built-ins
// are here; programs (Lua, run by the game side through MeitouMoonscript) come in as delegates, so the fuzz harness can drive the shell alone.
namespace PZA.NarkOS.Core;

/// <summary>A program the shell can run: its name, a one-line description, and the call (args in, lines out; never throws to the shell).</summary>
public sealed record ShellProgram(string Name, string About, Func<IReadOnlyList<string>, IEnumerable<Line>> Run)
{
    /// <summary>Not in help or ls (the maintenance backdoors: user 2026-12-05 "make the debug thing a hidden feature").</summary>
    public bool Hidden { get; init; }

    /// <summary>For an interactive program: opens a session (null = run it once with Run). The shell keeps the session until it is Done, 'q' or power-off.</summary>
    public Func<IReadOnlyList<string>, IShellSession?>? Session { get; init; }
}

public sealed partial class Shell
{
    public const int MaxInput = CommandLine.MaxLine, MaxHistory = 32, MaxPrograms = 64, MaxOutputPerCommand = 200, MaxSessionPrompt = 24;

    readonly Dictionary<string, ShellProgram> _programs = new(StringComparer.Ordinal);
    readonly List<string> _history = [];
    readonly Func<string, string, string> _t;
    public Scrollback Out { get; } = new();
    public string Input { get; private set; } = "";
    public Flavour Flavour { get; set; }
    public const int MaxHost = 16;
    string _host = "outpost";
    /// <summary>The machine's name on the prompt: at most MaxHost printable characters (a long one would leave no room to type).</summary>
    public string Host
    {
        get => _host;
        set
        {
            var sb = new System.Text.StringBuilder();
            foreach (char c in value ?? "") { if (sb.Length >= MaxHost) break; if (c > ' ' && c <= '~') sb.Append(c); }
            _host = sb.Length > 0 ? sb.ToString() : "outpost";
        }
    }
    public string Status { get; set; } = "";
    /// <summary>Set by "reboot" / "poweroff": the game side acts on it and clears it.</summary>
    public string? Request { get; set; }
    public long Runs { get; private set; }

    public Shell(Flavour flavour, Func<string, string, string>? t = null)
    {
        Flavour = flavour;
        _t = t ?? ((_, en) => en);
    }

    string T(string key, string en) => _t(key, en);

    public string User => Flavour == Flavour.NarkOS ? "root" : "pilgrim";
    public string Prompt => ActiveMenu is { } m ? m.Name + "> " : ActiveSession is { } s ? SessionPrompt(s) : $"{User}@{Host}:~$ ";

    /// <summary>The open interactive program (trail): typed lines go to it until it is Done, 'q' or the power goes.</summary>
    public IShellSession? ActiveSession { get; private set; }

    static string SessionPrompt(IShellSession s)
    {
        string p;
        try { p = s.Prompt ?? ""; }
        catch (Exception e) when (e is not OutOfMemoryException) { p = ""; }
        p = new string(p.Where(c => c >= ' ' && c <= '~').Take(MaxSessionPrompt).ToArray());
        return p.Length == 0 ? "> " : p;
    }

    /// <summary>Leave the open session (q, power-off, reboot): the program is told, nothing it does can throw to the shell.</summary>
    public void CloseSession()
    {
        var s = ActiveSession;
        ActiveSession = null;
        if (s is null) return;
        Shown = null;   // a game's picture goes with the game
        try { s.Close(); }
        catch (Exception e) when (e is not OutOfMemoryException) { }
    }

    /// <summary>Advance an active real-time session (e.g. PSX 3D engine), closing it cleanly if it finishes or faults.</summary>
    public void TickSession(double dt)
    {
        if (ActiveSession is not IRealtimeSession rt) return;
        try
        {
            rt.Tick(dt);
            if (rt.Done && ReferenceEquals(ActiveSession, rt)) CloseSession();
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            Out.Add("session: " + e.GetType().Name, Ink.Inverse);
            CloseSession();
        }
    }

    /// <summary>Deliver a single instant keystroke to an active real-time session. True if handled.</summary>
    public bool RealtimeKey(char key)
    {
        if (ActiveSession is not IRealtimeSession rt) return false;
        try
        {
            if ((rt.OnKey(key) || rt.Done) && ReferenceEquals(ActiveSession, rt)) CloseSession();
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            Out.Add("session: " + e.GetType().Name, Ink.Inverse);
            CloseSession();
        }
        return true;
    }

    /// <summary>Deliver a left-click on the CRT glass (nx, ny in -1..1) to an active real-time session.</summary>
    public bool RealtimeClick(float nx, float ny)
    {
        if (ActiveSession is not IRealtimeSession rt) return false;
        try { rt.OnMouseClick(nx, ny); if (rt.Done && ReferenceEquals(ActiveSession, rt)) CloseSession(); }
        catch (Exception e) when (e is not OutOfMemoryException) { Out.Add("session: " + e.GetType().Name, Ink.Inverse); CloseSession(); }
        return true;
    }

    /// <summary>Deliver mouse movement across the CRT glass to an active real-time session.</summary>
    public bool RealtimeMove(float dx, float dy, bool dragging)
    {
        if (ActiveSession is not IRealtimeSession rt) return false;
        try { rt.OnMouseMove(dx, dy, dragging); if (rt.Done && ReferenceEquals(ActiveSession, rt)) CloseSession(); }
        catch (Exception e) when (e is not OutOfMemoryException) { Out.Add("session: " + e.GetType().Name, Ink.Inverse); CloseSession(); }
        return true;
    }

    /// <summary>The open menu (maint): typed lines answer it until it is left.</summary>
    public Menu? ActiveMenu { get; private set; }

    public void OpenMenu(Menu m)
    {
        CloseSession();
        StopWatch();
        ActiveMenu = m;
        DrawMenu();
    }

    public void CloseMenu() => ActiveMenu = null;

    void DrawMenu()
    {
        if (ActiveMenu is not { } m) return;
        Out.Clear();
        foreach (var l in m.Lines()) Out.Add(l.Text, l.Ink);
    }

    public IReadOnlyCollection<ShellProgram> Programs => _programs.Values;

    /// <summary>The pictures 'show' can put on the screen (the game loads them from the mod's pictures\ folder).</summary>
    public IReadOnlyDictionary<string, Picture> Pictures { get; set; } = new Dictionary<string, Picture>();

    /// <summary>The picture on the screen now (rows 1..13; the output scrolls below it), or none.</summary>
    public Picture? Shown { get; set; }

    public bool Add(ShellProgram p)
    {
        if (_programs.Count >= MaxPrograms || p.Name.Length == 0 || p.Name.Length > CommandLine.MaxWord) return false;
        if (IsBuiltIn(p.Name)) return false;
        _programs[p.Name] = p;
        return true;
    }

    static readonly string[] s_builtIns = ["help", "clear", "ls", "programs", "about", "echo", "history", "reboot", "poweroff", "exit", "watch", "show"];
    public const double WatchMin = 0.5, WatchMax = 10;

    /// <summary>The command "watch" reruns, its period in seconds, and the time to the next run; null when nothing is watched.</summary>
    public (string Line, double Every)? Watching { get; private set; }
    double _watchDue;

    /// <summary>Stop watching (a key typed, Enter, clear, power off).</summary>
    public void StopWatch() => Watching = null;

    /// <summary>The terminal's clock: rerun the watched command when it is due (the screen shows only its latest output).</summary>
    public void TickWatch(double dt)
    {
        if (Watching is not { } w || !double.IsFinite(dt) || dt <= 0) return;
        _watchDue -= dt;
        if (_watchDue > 0) return;
        _watchDue = w.Every;
        Out.Clear();
        Out.Add($"every {w.Every:0.#}s: {w.Line}    (type anything to stop)", Ink.Dim);
        var parsed = CommandLine.Parse(w.Line);
        if (!parsed.Ok) { Watching = null; return; }
        foreach (var c in parsed.Commands)
        {
            if (c.Name == "watch") { Watching = null; return; }   // no watch inside a watch
            Run(c);
            if (ActiveSession is not null) { CloseSession(); Watching = null; return; }   // no interactive program inside a watch
        }
    }
    public static bool IsBuiltIn(string name) => Array.IndexOf(s_builtIns, name) >= 0;

    public void Welcome()
    {
        Out.Clear();
        if (Flavour == Flavour.NarkOS)
        {
            Out.Add(T("motd.nark.1", "NarkOS  (c) Narko-Tek Systems"), Ink.Bright);
            Out.Add(T("motd.nark.2", "Unregistered copy."), Ink.Dim);
        }
        else
        {
            Out.Add(T("motd.okran.1", "OkranOS  Licensed by the Phoenix"), Ink.Bright);
            Out.Add(T("motd.okran.2", "Licence 0001. Inspected by the Inquisition."), Ink.Dim);
        }
        Out.Add(T("motd.help", "Type 'help' for commands, 'ls' for programs."), Ink.Normal);
        Out.Add("", Ink.Normal);
    }

    public void Type(char c)
    {
        StopWatch();
        if (Input.Length >= MaxInput) return;
        if (c < ' ' || c > '~') return;
        Input += c;
    }

    public void Backspace()
    {
        if (Input.Length > 0) Input = Input[..^1];
    }

    public void SetInput(string? text)
    {
        text ??= "";
        if (text.Length > 0 && text != Input) StopWatch();
        var sb = new System.Text.StringBuilder();
        foreach (char c in text) { if (sb.Length >= MaxInput) break; if (c >= ' ' && c <= '~') sb.Append(c); }
        Input = sb.ToString();
    }

    /// <summary>Run the typed line (Enter).</summary>
    public void Enter()
    {
        string line = Input;
        Input = "";
        Submit(line);
    }

    public void Submit(string line)
    {
        line ??= "";
        Out.ResetScroll();
        StopWatch();
        if (ActiveMenu is { } menu)
        {
            if (line.Length > MaxInput) line = line[..MaxInput];
            if (menu.Answer_(line)) DrawMenu();
            else
            {
                ActiveMenu = null;
                Out.Clear();
                Out.Add(T("menu.left", "left ") + menu.Name, Ink.Dim);
            }
            return;
        }
        if (ActiveSession is { } session)
        {
            SessionLine(session, line.Length > MaxInput ? line[..MaxInput] : line);
            return;
        }
        if (line.Length > MaxInput) line = line[..MaxInput];
        Out.Add(Prompt + line, Ink.Dim);
        if (line.Trim().Length == 0) return;
        _history.Add(line);
        if (_history.Count > MaxHistory) _history.RemoveAt(0);
        var parsed = CommandLine.Parse(line);
        if (!parsed.Ok)
        {
            Out.Add(new string(' ', Math.Clamp(Prompt.Length + parsed.ErrorAt, 0, Screen.Cols - 1)) + "^", Ink.Bright);
            Out.Add(T("err", "error") + ": " + T(parsed.Error!, ErrorText(parsed.Error!)), Ink.Inverse);
            return;
        }
        foreach (var c in parsed.Commands)
        {
            Run(c);
            if (ActiveSession is not null) break;   // a program opened a session: the rest of the line is not for the shell
        }
    }

    /// <summary>One line typed inside a session: 'q' or 'quit' leaves; any other goes to the program (an empty one too: Enter continues).</summary>
    void SessionLine(IShellSession session, string line)
    {
        string prompt = Prompt;
        Out.Add(prompt + line, Ink.Dim);
        string word = line.Trim();
        if (word.Equals("q", StringComparison.OrdinalIgnoreCase) || word.Equals("quit", StringComparison.OrdinalIgnoreCase))
        {
            CloseSession();
            Out.Add(T("session.left", "left ") + prompt.TrimEnd(' ', '>'), Ink.Dim);
            return;
        }
        if (!Emit(prompt.TrimEnd(' ', '>'), () => session.Input(line)) || session.Done) CloseSession();
    }

    /// <summary>Add a program's lines to the output, at most MaxOutputPerCommand; a throw becomes one error line. False when it threw.</summary>
    bool Emit(string name, Func<IEnumerable<Line>> lines)
    {
        int n = 0;
        try
        {
            foreach (var l in lines())
            {
                if (++n > MaxOutputPerCommand) { Out.Add(T("err.output-cut", "(output cut)"), Ink.Dim); break; }
                Out.Add(l.Text, l.Ink);
            }
            return true;
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            Out.Add($"{name}: " + T("err.crashed", "the program failed") + " (" + e.GetType().Name + ")", Ink.Inverse);
            return false;
        }
    }

    static string ErrorText(string key) => key switch
    {
        "err.too-long" => "the line is too long",
        "err.word-long" => "a word is too long",
        "err.too-many-args" => "too many words",
        "err.too-many-commands" => "too many commands on one line",
        "err.bad-name" => "a program's name is letters, digits, '.', '_' or '-'",
        "err.control" => "a control character",
        "err.trailing-escape" => "a '\\' with nothing after it",
        "err.open-quote" => "a quote that is never closed",
        _ => key,
    };

    void Run(Command c)
    {
        Runs++;
        switch (c.Name)
        {
            case "help":
                Out.Add(T("help.head", "Built-in commands:"), Ink.Bright);
                Out.Add("  help clear ls about echo history watch show reboot poweroff", Ink.Normal);
                Out.Add(T("help.programs", "Programs (run by name, 'ls' lists them):"), Ink.Bright);
                foreach (var p in _programs.Values.Where(p => !p.Hidden).OrderBy(p => p.Name, StringComparer.Ordinal))
                    Out.Add("  " + p.Name.PadRight(10) + " " + p.About, Ink.Normal);
                return;
            case "clear":
                Out.Clear();
                Shown = null;
                return;
            case "show":
            {
                string what = c.Args.Count > 0 ? c.Args[0] : "";
                if (what.Length == 0)
                {
                    Out.Add(Pictures.Count == 0 ? T("show.none", "no pictures") : string.Join("  ", Pictures.Keys.OrderBy(k => k, StringComparer.Ordinal)), Ink.Bright);
                    Out.Add(T("show.usage", "show <name>: a picture above the text ('show off' takes it away)"), Ink.Dim);
                }
                else if (what is "off" or "none") Shown = null;
                else if (Pictures.TryGetValue(what, out var pic)) Shown = pic;
                else Out.Add($"{what}: " + T("show.not-found", "no such picture (type 'show')"), Ink.Inverse);
                return;
            }
            case "watch":
            {
                var args = c.Args.ToList();
                double every = 1;
                if (args.Count > 0 && double.TryParse(args[0], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double e))
                {
                    every = e;
                    args.RemoveAt(0);
                }
                if (args.Count == 0) { Out.Add(T("watch.usage", "watch [seconds] <command>: run it again and again (type anything to stop)"), Ink.Normal); return; }
                if (args[0].Equals("watch", StringComparison.OrdinalIgnoreCase))
                {
                    Out.Add(T("watch.nested", "watch: one plain command, no watch inside a watch"), Ink.Inverse);   // fuzz found a nested one stored
                    return;
                }
                if (!double.IsFinite(every)) every = 1;
                every = Math.Clamp(every, WatchMin, WatchMax);
                Watching = (CommandLine.Quote(args), every);
                _watchDue = 0;
                return;
            }
            case "ls" or "programs":
                Out.Add(string.Join("  ", _programs.Values.Where(p => !p.Hidden).Select(p => p.Name).OrderBy(k => k, StringComparer.Ordinal)), Ink.Bright);
                return;
            case "about":
                Out.Add(Flavour == Flavour.NarkOS
                    ? T("about.nark", "NarkOS, Narko-Tek Systems. Unregistered. Programs are Meitou Lua.")
                    : T("about.okran", "OkranOS, licensed by the Phoenix. Programs are Meitou Lua."), Ink.Normal);
                Out.Add(T("about.by", "PZA's NarkOS, by PZA. GPLv3."), Ink.Dim);
                return;
            case "echo":
                Out.Add(string.Join(" ", c.Args), Ink.Normal);
                return;
            case "history":
                for (int i = 0; i < _history.Count; i++) Out.Add($"{i + 1,3}  {_history[i]}", Ink.Normal);
                return;
            case "reboot":
                Request = "reboot";
                return;
            case "poweroff" or "exit":
                Request = "poweroff";
                return;
        }
        if (!_programs.TryGetValue(c.Name, out var prog))
        {
            Out.Add($"{c.Name}: " + T("err.not-found", "no such program (try 'ls')"), Ink.Inverse);
            return;
        }
        if (prog.Session is { } open)
        {
            IShellSession? opened = null;
            try { opened = open(c.Args); }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                Out.Add($"{c.Name}: " + T("err.crashed", "the program failed") + " (" + e.GetType().Name + ")", Ink.Inverse);
                return;
            }
            if (opened is not null)
            {
                bool ok = Emit(c.Name, opened.Start);
                if (ok && !opened.Done) ActiveSession = opened;
                else { try { opened.Close(); } catch (Exception e) when (e is not OutOfMemoryException) { } }
                return;
            }
        }
        Emit(c.Name, () => prog.Run(c.Args));
    }

    /// <summary>Scroll the shell output up (+delta) or down (-delta) by lines (mouse wheel over the CRT).</summary>
    public void Scroll(int delta)
    {
        if (ActiveSession is IRealtimeSession) return;
        int rows = Shown is not null ? Screen.Rows - 2 - Picture.Rows : Screen.Rows - 2;
        Out.Scroll(delta, rows);
    }

    /// <summary>Draw the shell: status bar on row 0, output, the prompt and the input on the last row (the input's tail when it is long).</summary>
    public void Draw(Screen s, bool cursorOn)
    {
        s.Clear();
        string left = " " + (Flavour == Flavour.NarkOS ? "NarkOS" : "OkranOS") + " | " + Host + (Status.Length > 0 ? " | " + Status : "");
        string right = Out.Offset > 0 ? $" [SCROLL +{Out.Offset}] " : "";
        string bar = right.Length > 0 && left.Length + right.Length <= Screen.Cols
            ? left.PadRight(Screen.Cols - right.Length) + right
            : left.PadRight(Screen.Cols);
        s.Put(0, 0, bar, Ink.Inverse);
        if (ActiveSession is IRealtimeSession rt && (rt.Frame is not null || rt.RgbaFrame is not null || rt.IsCctv))
        {
            if (rt.TopBar is { Length: > 0 } tb) s.Put(0, 0, tb.PadRight(Screen.Cols), Ink.Inverse);
            s.Frame = rt.Frame;
            s.RgbaFrame = rt.RgbaFrame;
            s.Cctv = rt.IsCctv;
            s.CctvGrade = rt.CctvGrade;
            s.CctvStatic = rt.CctvStatic;
            string hud = rt.HudLine ?? "";
            if (hud.Length > Screen.Cols) hud = hud[..Screen.Cols];
            s.Put(0, Screen.Rows - 1, hud.PadRight(Screen.Cols), Ink.Bright);
            return;
        }
        if (Shown is { } pic)
        {
            s.Picture = pic;
            Out.Draw(s, Picture.FirstRow + Picture.Rows, Screen.Rows - 2 - Picture.Rows);
        }
        else Out.Draw(s, 1, Screen.Rows - 2);
        string p = Prompt;
        string shown = Input;
        int room = Math.Max(1, Screen.Cols - p.Length - 1);
        if (shown.Length > room) shown = shown[^room..];
        s.Put(0, Screen.Rows - 1, p, Ink.Bright);
        s.Put(p.Length, Screen.Rows - 1, shown, Ink.Normal);
        if (cursorOn) s[p.Length + shown.Length, Screen.Rows - 1] = Screen.Cell(Font.Block, Ink.Normal);
    }
}
