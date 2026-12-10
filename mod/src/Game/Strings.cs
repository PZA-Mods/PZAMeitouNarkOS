// PZA's NarkOS. Author: PZA. Licence: GPLv3 or later.
// Every user-visible string: English compiled in, Russian / Chinese / Japanese from lang\meitou.<code>.txt when they are written (PZA's Meitou
// UI's PzaStrings). The core's texts (boot lines, shell messages) go through the same table by key with their English as the fallback, so a
// language file covers them too. The CRT font is ASCII: a language the font cannot draw shows the flat screen (docs/design.md section 9).
// Log lines stay English. Settings labels are attribute constants and show in English, as in PZA's other Meitou mods.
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
        ("prog.none", "no signal"),
        ("prog.trail", "ASHLANDS TRAIL: a game, the road from the Hub to the Ashlands (q leaves)"),
        ("prog.sysmon", "system monitor: frames, GPU, CPU, memory, VRAM (try: watch sysmon)"),
        ("help.text",
            "PZA's NarkOS: an outpost computer. Switch it on with the NARKOS button (or F10 > Mods). It boots like an old machine, then gives you a shell.\n\n"
            + "Type straight onto the screen: while the terminal is on it has the keyboard, and what you type shows on its prompt line. Enter runs the line. "
            + "Click anywhere else to give the keyboard back to the game; click the screen to type again. A key during the boot skips to the prompt. "
            + "On a controller, PZA's WASD & Controller Support's on-screen keyboard types into it the same way.\n\n"
            + "The mouse works on the screen: click a program's or a command's name (in help, ls, or an old line) to run it, click a menu row to run that row, "
            + "or n / p / q at its foot to turn the page or leave.\n\n"
            + "The bezel's LED (bottom right) switches the terminal off; its first knob skips the boot.\n\n"
            + "Built-in commands: help, clear, ls (the programs), about, echo, history, watch, show, reboot, poweroff. "
            + "'show' lists the pictures; 'show <name>' puts one above the text (300 x 125 phosphor pixels, three tones), 'show off' or 'clear' takes it away. "
            + "Pictures need the curved CRT screen; the flat window shows text only. "
            + "Some programs are interactive: they open with their own prompt and every line you type goes to them (their state stays alive) until you type q (or click a q row). A game keeps its progress in the game's save: type q to save and quit, and 'trail' offers the journey back. "
            + "Programs: ledger (PZA's Supply Lines: stocks, shortages, caravans), war (Dustlife's war reports), news (The Wasteland Remembers), trail (ASHLANDS TRAIL, a game). "
            + "Each is a small Lua program run by MeitouMoonscript; it only reads, and it changes nothing in your world. Without the mod it reads, a program says 'no signal'.\n\n"
            + "While you type, the game's keys stand down: typing never moves a character.\n\n"
            + "Settings > Mods > PZA's NarkOS: the operating system (NarkOS or OkranOS), the screen colour (Old-world blue, green, amber or white), the glass, sounds, the button."),
    ];

    public static readonly PZA.MeitouUi.PzaStrings Text = new(Table);
    public static string T(string key) => Text.T(key);

    /// <summary>The core's lookup: a key with its English fallback (the core's own words), the language file's text when there is one.</summary>
    public static string Core(string key, string en)
    {
        string s = Text.T(key);
        return s == key ? en : s;
    }
}
