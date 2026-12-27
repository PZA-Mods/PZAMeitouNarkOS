// PZA's NarkOS. Author: PZA. Licence: GPLv3 or later.
// Every user-visible string: English compiled in, Russian / Chinese / Japanese from lang\meitou.<code>.txt when they are written.
// The core's texts (boot lines, shell messages) go through the same table by key with their English as the fallback, so a
// language file covers them too. The CRT font is ASCII: a language the font cannot draw shows the flat screen (docs/design.md section 9).
// Log lines stay English. Settings labels are attribute constants and show in English, as in PZA's other Meitou mods.
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace PZA.NarkOS.Meitou;

public static class Strings
{
    public static class En
    {
        public const string BuildLabel = "Operating system";
        public const string BuildHint = "NarkOS: the heretic Tech Hunter build (Narko's own). OkranOS: the Holy Nation's approved build, licensed by the Phoenix. Only the boot and the words change.";
        public const string PhosphorLabel = "Screen colour";
        public const string PhosphorHint = "Old-world blue (default): a lit blue screen with white panels and green highlights, like the old consoles in Kenshi's ruins. Or green, amber or white phosphor on a dark tube.";
        public const string TubeLabel = "Glass";
        public const string TubeHint = "Curved: an old tube's bulging glass. Flat: no curve (the scanlines and the glow stay).";
        public const string SoundLabel = "Sounds";
        public const string SoundHint = "The power-on hum, the beep and the key clicks.";
        public const string ButtonLabel = "NARKOS button";
        public const string ButtonHint = "A small NARKOS button on the screen that switches the terminal on and off. Drag it anywhere; the mouse wheel over it sets how faint it is.";
        public const string FilmLabel = "Film clock (for clips)";
        public const string FilmHint = "Development only: the boot follows the game's ticks instead of the clock, so a clip filmed one step at a time plays at true speed. Leave it off.";
    }

    public static readonly (string Key, string En)[] Table =
    [
        ("mod.name", "PZA's NarkOS"),
        ("tiny.on", "NARKOS ON"),
        ("tiny.off", "NARKOS"),
        ("tiny.okran.on", "OKRANOS ON"),
        ("tiny.okran.off", "OKRANOS"),
        ("tiny.tip", "Switch the terminal on / off. Drag to move; mouse wheel adjusts opacity."),
        ("debug.toggle", "NarkOS: terminal on / off"),
        ("debug.demo", "NarkOS: boot demo (ledger, war)"),
        ("debug.place", "NarkOS: place a finished terminal with 2 AI Cores here (test)"),
        ("menu.on", "Switch on NarkOS ({0} AI Core(s), {1})"),
        ("menu.no_core", "Needs an AI Core in its store to start"),
        ("keys.title", "TERMINAL KEYBOARD"),
        ("keys.tab", "KEYS"),
        ("keys.help", "HELP"),
        ("keys.enter", "ENTER"),
        ("keys.power", "POWER"),
        ("keys.skip", "SKIP"),
        ("keys.enter.tip", "Run the typed line (Enter)."),
        ("keys.power.tip", "Switch the terminal off."),
        ("keys.skip.tip", "Skip the boot to the prompt."),
        ("prog.ledger", "supply ledger: stocks, shortages, caravans"),
        ("prog.war", "war ticker: the latest war reports"),
        ("prog.news", "news feed: what the Wasteland remembers"),
        ("prog.roster", "squad roster: Service Record ranks, kills, battles"),
        ("prog.flak", "air defence: Stobe's Foundry gun mounts, reload, hit%"),
        ("prog.none", "no signal"),
        ("prog.trail", "ASHLANDS TRAIL: a game, the road from the Hub to the Ashlands (q leaves)"),
        ("prog.sysmon", "system monitor: frames, GPU, CPU, memory, VRAM (try: watch sysmon)"),
        ("admin.about", "PZA's NarkOS: status; server admin commands (terminals, cameras, gates, on, off, reset, reload)"),
        ("admin.help",
            "PZA's NarkOS admin commands:\n"
            + "  narkos help               this list (anyone)\n"
            + "  narkos status             version, on/off, counts (anyone)\n"
            + "  narkos terminals          every faction's terminals (admin)\n"
            + "  narkos cameras            every faction's cameras (admin)\n"
            + "  narkos gates              every faction's gates and doors (admin)\n"
            + "  narkos on | off           NarkOS's world features, saved with the world (admin)\n"
            + "  narkos reset [--yes]      clear lab pings, lockouts, drained labs, program progress (admin)\n"
            + "  narkos reload             re-read pza-admins.txt (admin)\n"
            + "Admin: single player, the server, or your identity in the server's multiplayer/pza-admins.txt."),
        ("help.text",
            "PZA's NarkOS: an outpost computer. Switch it on with the NARKOS button (or F10 > Mods). It boots like an old machine, then gives you a shell.\n\n"
            + "Type straight onto the screen: while the terminal is on it has the keyboard, and what you type shows on its prompt line. Enter runs the line. "
            + "Click anywhere else to give the keyboard back to the game; click the screen to type again. A key during the boot skips to the prompt. "
            + "On a controller, PZA's WASD & Controller Support's on-screen keyboard types into it the same way.\n\n"
            + "The mouse works on the screen: click a program's or a command's name (in help, ls, or an old line) to run it, click a menu row to run that row, "
            + "or n / p / q at its foot to turn the page or leave.\n\n"
            + "The bezel's LED (bottom right) switches the terminal off; its first knob skips the boot.\n\n"
            + "On the map ('map'), the pointer shows the coordinates under it and Shift+click copies them (X, Z) and makes them the strike target.\n\n"
            + "Built-in commands: help, clear, ls (the programs), about, echo, history, watch, show, reboot, poweroff. "
            + "'show' lists the pictures; 'show <name>' puts one above the text (300 x 125 phosphor pixels, three tones), 'show off' or 'clear' takes it away. "
            + "Pictures need the curved CRT screen; the flat window shows text only. "
            + "Some programs are interactive: they open with their own prompt and every line you type goes to them (their state stays alive) until you type q (or click a q row). A game keeps its progress in the game's save: type q to save and quit, and 'trail' offers the journey back. "
            + "Programs: ledger (PZA's Supply Lines: stocks, shortages, caravans), war (Dustlife's war reports), news (The Wasteland Remembers), trail (ASHLANDS TRAIL, a game). "
            + "Each is a small Lua program run on Meitou's Lua runtime; it only reads, and it changes nothing in your world. Without the mod it reads, a program says 'no signal'.\n\n"
            + "While you type, the game's keys stand down: typing never moves a character.\n\n"
            + "Multiplayer: terminals, cameras, gates and wrist units show what the server has; breaches are paid by the server, once per lab; 'strike', 'maint' and 'con' are off in a joined game; lab pings and program progress are not saved there. Server admins: type 'narkos help' in the console.\n\n"
            + "Settings > Mods > PZA's NarkOS: the operating system (NarkOS or OkranOS), the screen colour (Old-world blue, green, amber or white), the glass, sounds, the button."),
    ];

    public static readonly NarkStrings Text = new(Table);
    public static string T(string key) => Text.T(key);

    /// <summary>The core's lookup: a key with its English fallback (the core's own words), the language file's text when there is one.</summary>
    public static string Core(string key, string en)
    {
        string s = Text.T(key);
        return s == key ? en : s;
    }
}

/// <summary>Self-contained localization table (same key = value format and placeholder validation as PZA's lang files).</summary>
public sealed class NarkStrings((string Key, string En)[] table)
{
    readonly Dictionary<string, string> _en = table.ToDictionary(t => t.Key, t => t.En, StringComparer.Ordinal);
    readonly Dictionary<string, string> _text = new(StringComparer.Ordinal);
    static readonly Regex Placeholder = new(@"\{([1-9])\}", RegexOptions.CultureInvariant);

    public string Lang { get; private set; } = "en";

    public static string? CodeFor(string? v)
    {
        if (string.IsNullOrEmpty(v) || v.Length < 2) return null;
        string c = v[..2].ToLowerInvariant();
        return c is "en" or "ru" or "zh" or "ja" ? c : null;
    }

    public List<string> Init(string modFolder, string gameLanguage, string setting, params string[] files)
    {
        var log = new List<string>();
        _text.Clear();
        string code = CodeFor(gameLanguage) ?? "en";
        if (!string.Equals(setting, "auto", StringComparison.OrdinalIgnoreCase)) code = CodeFor(setting) ?? code;
        Lang = code;
        log.Add($"language: the game runs in '{gameLanguage}', setting '{setting}' -> {code}");
        if (code == "en") return log;
        foreach (var pattern in files)
        {
            string file = Path.Combine(modFolder, pattern.Replace("{code}", code));
            if (!File.Exists(file)) { log.Add($"language: {pattern.Replace("{code}", code)} not found - English for its keys"); continue; }
            var (ok, refused) = Load(File.ReadAllBytes(file), _text);
            log.Add($"language: {Path.GetFileName(file)}: {ok} texts used, {refused.Count} line(s) refused" + (refused.Count > 0 ? ": " + string.Join(", ", refused.Take(10)) : ""));
        }
        var missing = _en.Keys.Where(k => !_text.ContainsKey(k)).ToList();
        if (missing.Count > 0) log.Add("language: shown in English: " + string.Join(", ", missing.Take(40)) + (missing.Count > 40 ? ", ..." : ""));
        return log;
    }

    static string PlaceholderSet(string s) => string.Concat(Placeholder.Matches(s).Select(m => m.Groups[1].Value).Distinct().OrderBy(x => x));

    public (int Used, List<string> Refused) Load(byte[] data, Dictionary<string, string> into)
    {
        var refused = new List<string>();
        int used = 0;
        string text;
        try { text = new UTF8Encoding(false, true).GetString(data); }
        catch (DecoderFallbackException) { refused.Add("file: not valid UTF-8"); return (0, refused); }
        if (text.Length > 0 && text[0] == '\uFEFF') text = text[1..];
        string[] lines = text.Split('\n');
        for (int n = 0; n < lines.Length; n++)
        {
            string line = lines[n].TrimEnd('\r').Trim(' ', '\t');
            if (line.Length == 0 || line[0] == '#' || line[0] == ';') continue;
            int eq = line.IndexOf('=');
            if (eq <= 0) { refused.Add($"line {n + 1} no key"); continue; }
            string key = line[..eq].TrimEnd(' ', '\t');
            if (!_en.TryGetValue(key, out var english)) continue;
            string raw = line[(eq + 1)..].TrimStart(' ', '\t');
            var sb = new StringBuilder();
            bool bad = raw.Length == 0;
            for (int i = 0; i < raw.Length && !bad; i++)
            {
                char c = raw[i];
                if (c == '\t' || c < 0x20) { bad = true; break; }
                if (c != '\\') { sb.Append(c); continue; }
                if (i + 1 >= raw.Length) { bad = true; break; }
                char d = raw[++i];
                if (d == 'n') sb.Append('\n'); else if (d is '\\' or '=' or '#') sb.Append(d); else bad = true;
            }
            if (bad) { refused.Add($"line {n + 1} {key} (bad text or escape)"); continue; }
            string val = sb.ToString();
            if (PlaceholderSet(val) != PlaceholderSet(english)) { refused.Add($"line {n + 1} {key} (placeholders differ from English)"); continue; }
            if (into.ContainsKey(key)) { refused.Add($"line {n + 1} {key} (duplicate, first kept)"); continue; }
            into[key] = val; used++;
        }
        return (used, refused);
    }

    public string T(string key) => _text.TryGetValue(key, out var s) ? s : _en.TryGetValue(key, out var e) ? e : key;

    public string TF(string key, params string[] args)
    {
        string s = T(key);
        for (int i = 0; i < args.Length && i < 9; i++) s = s.Replace("{" + (i + 1).ToString(CultureInfo.InvariantCulture) + "}", args[i]);
        return s;
    }
}
