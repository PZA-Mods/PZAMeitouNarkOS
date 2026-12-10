// PZA's NarkOS: the boot sequence as a pure function of time, game-free. Author: PZA. Licence: GPLv3 or later.
// Storyboard (docs/design.md section 6): the tube warms (a dot, a white line, the picture opens with a flash and a degauss wobble), the BIOS
// POST types out (memory count, mounts, the installed mods found as "drivers"), the screen clears to the NarkOS / OkranOS logo, then the shell.
// BootPlan.At(t) gives the CRT's state and draws the screen for any time t >= 0: the same t always draws the same picture, so a captured clip
// and a live boot match, and the fuzz harness can check every moment.
namespace PZA.NarkOS.Core;

public enum Flavour { NarkOS = 0, OkranOS = 1 }

public enum BootPhase { Off, Dot, Line, Open, Post, Logo, Shell }

/// <summary>The tube at one moment: what the CRT pass needs besides the text.</summary>
public readonly record struct Tube(
    BootPhase Phase,
    float LineWidth,    // 0..1: the horizontal line's width while it grows from the dot
    float Open,         // 0..1: how far the picture has opened vertically (0 = a line, 1 = the full screen)
    float Flash,        // 0..1: the white flash of the power-on
    float Wobble,       // 0..1: the degauss wobble's strength
    float Text,         // 0..1: how much the text shows (fades in with the picture)
    bool Cursor);       // the blinking cursor may show

/// <summary>A driver line: a mod NarkOS looked for, the capability it brings, and whether it is there.</summary>
public readonly record struct Driver(string Id, string Capability, bool Found);

public sealed class BootPlan
{
    // the tube's own timing, seconds (the storyboard)
    public const double DotAt = 0.30, LineAt = 0.45, OpenAt = 0.70, PostAt = 1.30;
    public const double FlashFor = 0.35, WobbleFor = 1.1;
    public const double MaxSeconds = 60;   // a boot never takes longer, whatever the plan (cap)
    public const int MaxSteps = 64, MaxText = 120;

    enum Kind { Type, Instant, Dots, Count, Pause, Logo }

    sealed record Step(Kind Kind, string Text, Ink Ink, double Seconds, string Tail = "", Ink TailInk = Ink.Bright, int From = 0, int To = 0);

    readonly List<Step> _steps = [];
    readonly double[] _start;
    public Flavour Flavour { get; }
    public string[] Logo { get; }
    public string Tagline { get; }
    public double LogoAt { get; }
    public double ShellAt { get; }

    BootPlan(Flavour flavour, List<Step> steps, string[] logo, string tagline)
    {
        Flavour = flavour;
        _steps = steps;
        Logo = logo;
        Tagline = tagline;
        _start = new double[steps.Count + 1];
        double t = PostAt;
        for (int i = 0; i < steps.Count; i++)
        {
            _start[i] = t;
            t += steps[i].Seconds;
        }
        _start[steps.Count] = t;
        double logoAt = PostAt;
        for (int i = 0; i < steps.Count; i++) if (steps[i].Kind == Kind.Logo) { logoAt = _start[i]; break; }
        LogoAt = logoAt;
        ShellAt = Math.Min(t, MaxSeconds);
    }

    public int Steps => _steps.Count;

    /// <summary>The plan for a flavour, with the drivers found and a text lookup (key, English) -> shown text.</summary>
    public static BootPlan Build(Flavour flavour, IReadOnlyList<Driver>? drivers, Func<string, string, string>? t = null, string version = "0.1.0",
        string engine = "", int cores = 1)
    {
        t ??= (_, en) => en;
        string T(string key, string en) => Cut(t(key, en));
        bool nark = flavour == Flavour.NarkOS;
        var s = new List<Step>();
        void Type(string text, Ink ink = Ink.Normal, double cps = 90) => s.Add(new(Kind.Type, Cut(text), ink, Math.Max(0.05, text.Length / cps)));
        void Instant(string text, Ink ink = Ink.Normal, double pause = 0.06) => s.Add(new(Kind.Instant, Cut(text), ink, pause));
        void Dots(string text, string tail, Ink tailInk = Ink.Bright, double seconds = 0.45) => s.Add(new(Kind.Dots, Cut(text), Ink.Normal, seconds, Cut(tail), tailInk));
        void Pause(double seconds) => s.Add(new(Kind.Pause, "", Ink.Normal, seconds));

        if (nark)
        {
            Instant(T("boot.nark.bios", "NARKO-TEK BIOS v6.66"), Ink.Bright, 0.10);
            Instant(T("boot.nark.salvage", "ARCHIVE CORE #0418   SECOND EMPIRE"), Ink.Dim, 0.25);
        }
        else
        {
            Instant(T("boot.okran.bios", "OKRAN BIOS 1.0"), Ink.Bright, 0.10);
            Instant(T("boot.okran.blessed", "LICENCE 0001   HOLY NATION"), Ink.Dim, 0.25);
        }
        Instant("", Ink.Normal, 0.05);
        Type(T("boot.cpu", "CPU   : ARCH-9 skeleton logic @ 4.77 MHz"));
        s.Add(new(Kind.Count, T("boot.mem", "MEMORY: "), Ink.Normal, 0.9, "K  OK", Ink.Bright, 0, 1024));
        int used = Compute.Used(cores);
        string coreLine = cores <= 0 ? T("boot.core.none", "AI CORE: none found")
            : T("boot.core.n", "AI CORE: {0} found").Replace("{0}", cores.ToString(System.Globalization.CultureInfo.InvariantCulture))   // never string.Format on translated text (fuzz: a stray brace threw)
              + (nark ? T("boot.nark.core", "  (unregistered)") : T("boot.okran.core", "  (licensed)"));
        Type(coreLine, cores <= 0 ? Ink.Inverse : Ink.Normal);
        if (cores > 0)
            Instant(T("boot.compute", "COMPUTE: ") + Compute.Ops(cores) + (cores > used ? "  (" + (cores - used) + " idle)" : ""), Ink.Bright, 0.12);
        Pause(0.25);
        Dots(T("boot.mount.okranite", "Mounting /dev/okranite"), "[ OK ]");
        Dots(T("boot.mount.archive", "Mounting /dev/archive0"), "[ OK ]");
        Dots(T("boot.mount.outpost", "Mounting /home/outpost"), "[ OK ]");
        Pause(0.2);
        Instant(T("boot.drivers", "Probing drivers:"), Ink.Bright, 0.15);
        int n = 0;
        foreach (var d in drivers ?? [])
        {
            if (++n > 16) break;   // cap: the screen holds the rest of the boot
            string line = "  " + Cut(d.Id).PadRight(18) + " " + Cut(d.Capability);
            Dots(line, d.Found ? "[ OK ]" : "[ -- ]", d.Found ? Ink.Bright : Ink.Dim, 0.22);
        }
        if (engine.Length > 0) Instant("  " + Cut(T("boot.engine", "engine")).PadRight(18) + " " + Cut(engine), Ink.Dim, 0.1);
        Pause(0.2);
        if (nark)
        {
            Dots(T("boot.nark.licence", "Phoenix licence check"), T("boot.nark.skipped", "[SKIPPED]"), Ink.Inverse, 0.5);
            Type(T("boot.nark.ready", "Loading NarkOS..."), Ink.Bright);
        }
        else
        {
            Dots(T("boot.okran.heresy", "Heresy scan"), T("boot.okran.clean", "[ CLEAN ]"), Ink.Bright, 0.6);
            Type(T("boot.okran.ready", "Loading OkranOS..."), Ink.Bright);
        }
        Pause(0.6);
        string tagline = nark
            ? T("logo.nark.tag", "NARKO-TEK SYSTEMS")
            : T("logo.okran.tag", "LICENSED BY THE PHOENIX");
        s.Add(new(Kind.Logo, "", Ink.Bright, 2.6));
        if (s.Count > MaxSteps) s.RemoveRange(MaxSteps - 1, s.Count - MaxSteps);   // cap (the logo step can be cut: the shell still comes)
        return new BootPlan(flavour, s, BigText(nark ? "NARKOS" : "OKRANOS"), tagline + "   REL " + (nark ? "6.66" : "1.0"));   // the machine's own release, not the mod's version
    }

    static string Cut(string? s)
    {
        s ??= "";
        var sb = new System.Text.StringBuilder(Math.Min(s.Length, MaxText));
        foreach (char ch in s)
        {
            if (sb.Length >= MaxText) break;
            sb.Append(ch < ' ' ? ' ' : ch);
        }
        return sb.ToString();
    }

    /// <summary>The tube's state at time t (seconds since the power switch).</summary>
    public Tube TubeAt(double t)
    {
        if (!double.IsFinite(t) || t < 0) t = 0;
        float Ease(double x) => (float)(x <= 0 ? 0 : x >= 1 ? 1 : 1 - Math.Pow(1 - x, 3));
        float flash = t >= OpenAt ? (float)Math.Max(0, 1 - (t - OpenAt) / FlashFor) : 0f;
        float wobble = t >= OpenAt ? (float)Math.Max(0, 1 - (t - OpenAt) / WobbleFor) : 0f;
        if (t < DotAt) return new Tube(BootPhase.Off, 0, 0, 0, 0, 0, false);
        if (t < LineAt) return new Tube(BootPhase.Dot, 0, 0, 0, 0, 0, false);
        if (t < OpenAt) return new Tube(BootPhase.Line, Ease((t - LineAt) / (OpenAt - LineAt)), 0, 0, 0, 0, false);
        if (t < PostAt) return new Tube(BootPhase.Open, 1, Ease((t - OpenAt) / 0.22), flash, wobble, Ease((t - OpenAt - 0.2) / 0.3), false);
        var phase = t >= ShellAt ? BootPhase.Shell : t >= LogoAt && LogoAt > PostAt ? BootPhase.Logo : BootPhase.Post;
        return new Tube(phase, 1, 1, flash, wobble, 1, true);
    }

    /// <summary>Draw the screen at time t: the POST text so far (scrolled like a real POST), or the logo. Returns the rows used.</summary>
    public int Draw(Screen screen, double t)
    {
        screen.Clear();
        if (!double.IsFinite(t) || t < PostAt) return 0;
        if (t >= LogoAt && LogoAt > PostAt) { DrawLogo(screen, t - LogoAt); return Screen.Rows; }
        var lines = new List<(string Text, Ink Ink, string Tail, Ink TailInk)>();
        for (int i = 0; i < _steps.Count; i++)
        {
            double start = _start[i], end = _start[i + 1];
            if (t < start) break;
            var st = _steps[i];
            double f = st.Seconds <= 0 ? 1 : Math.Clamp((t - start) / st.Seconds, 0, 1);
            bool done = t >= end;
            switch (st.Kind)
            {
                case Kind.Instant:
                    lines.Add((st.Text, st.Ink, "", Ink.Normal));
                    break;
                case Kind.Type:
                    lines.Add((st.Text[..(done ? st.Text.Length : (int)(st.Text.Length * f))], st.Ink, "", Ink.Normal));
                    break;
                case Kind.Dots:
                {
                    const int col = 44;
                    int room = Math.Max(1, col - st.Text.Length - 1);
                    int dots = done ? room : (int)(room * Math.Min(1, f / 0.8));
                    lines.Add((st.Text + " " + new string('.', dots), st.Ink, done || f >= 0.8 ? " " + st.Tail : "", st.TailInk));
                    break;
                }
                case Kind.Count:
                {
                    int v = done ? st.To : st.From + (int)((st.To - st.From) * f);
                    v = v / 16 * 16;
                    lines.Add((st.Text + v.ToString("D6", System.Globalization.CultureInfo.InvariantCulture), st.Ink, done ? st.Tail : "K", Ink.Bright));
                    break;
                }
            }
        }
        int first = Math.Max(0, lines.Count - Screen.Rows);
        for (int r = 0; r < Screen.Rows && first + r < lines.Count; r++)
        {
            var (text, ink, tail, tailInk) = lines[first + r];
            screen.Put(0, r, text, ink);
            if (tail.Length > 0) screen.Put(text.Length, r, tail, tailInk);
        }
        return Math.Min(lines.Count, Screen.Rows);
    }

    void DrawLogo(Screen screen, double t)
    {
        int h = Logo.Length;
        int w = Logo.Length > 0 ? Logo.Max(l => l.Length) : 0;
        int top = Math.Max(0, (Screen.Rows - h) / 2 - 3);
        int left = Math.Max(0, (Screen.Cols - w) / 2);
        // the logo wipes in row by row (0.08 s a row), its shadow a row later; the tagline types after it
        for (int r = 0; r < h; r++)
        {
            if (t < r * 0.08) break;
            string row = Logo[r];
            for (int c = 0; c < row.Length; c++)
            {
                if (row[c] != '#') continue;
                if (screen[left + c + 1, top + r + 1] == Screen.Cell(' ', Ink.Normal)) screen[left + c + 1, top + r + 1] = Screen.Cell(Font.Shade, Ink.Dim);
                screen[left + c, top + r] = Screen.Cell(Font.Block, Ink.Bright);
            }
        }
        double tagAt = h * 0.08 + 0.3;
        if (t > tagAt)
        {
            int n = Math.Min(Tagline.Length, (int)((t - tagAt) * 45));
            screen.Put(Math.Max(0, (Screen.Cols - Tagline.Length) / 2), top + h + 3, Tagline[..n], Ink.Normal);
        }
    }

    // 5x5 big letters for the logo (PZA's own): '#' a block
    static readonly Dictionary<char, string[]> s_big = new()
    {
        ['N'] = ["#...#", "##..#", "#.#.#", "#..##", "#...#"],
        ['A'] = [".###.", "#...#", "#####", "#...#", "#...#"],
        ['R'] = ["####.", "#...#", "####.", "#..#.", "#...#"],
        ['K'] = ["#...#", "#..#.", "###..", "#..#.", "#...#"],
        ['O'] = [".###.", "#...#", "#...#", "#...#", ".###."],
        ['S'] = [".####", "#....", ".###.", "....#", "####."],
    };

    /// <summary>Big block letters, 5 cells wide and 5 rows tall with a one-cell gap (OKRANOS: 41 of the screen's 60 columns).</summary>
    public static string[] BigText(string word)
    {
        var rows = new string[5];
        for (int r = 0; r < 5; r++)
        {
            var sb = new System.Text.StringBuilder();
            foreach (char ch in word)
            {
                if (!s_big.TryGetValue(ch, out var g)) g = [".....", ".....", ".....", ".....", "....."];
                foreach (char px in g[r]) sb.Append(px == '#' ? '#' : ' ');
                sb.Append(' ');
            }
            rows[r] = sb.ToString().TrimEnd();
        }
        return rows;
    }
}
