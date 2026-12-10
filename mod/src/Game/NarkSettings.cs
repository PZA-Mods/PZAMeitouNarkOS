// PZA's NarkOS. Author: PZA. Licence: GPLv3 or later.
// The Settings > Mods group (MeitouClient docs/modding.md "Settings"): ready-made choices, no sliders (the user's rule for looks).
using Meitou.Modding;

namespace PZA.NarkOS.Meitou;

public enum Build { NarkOS = 0, OkranOS = 1 }

/// <summary>The screen colour, Old-world blue first (the default, from Kenshi's own ruin consoles; green read too much like another game's
/// terminals). A new key since 2026-12-05 (was "Phosphor", green first), so a green saved under the old default no longer holds.</summary>
public enum ScreenColour { OldWorldBlue = 0, Green = 1, Amber = 2, White = 3 }

public enum Glass { Curved = 0, Flat = 1 }

public sealed class NarkSettings
{
    [Setting(Strings.En.BuildLabel, Hint = Strings.En.BuildHint)]
    public Build Build { get; set; } = Build.NarkOS;

    [Setting(Strings.En.PhosphorLabel, Hint = Strings.En.PhosphorHint)]
    public ScreenColour Screen { get; set; } = ScreenColour.OldWorldBlue;

    /// <summary>The shader's colour row (NarkOSMod's tables: Green, Amber, White, Old-world blue).</summary>
    public static int Look(ScreenColour s) => s switch { ScreenColour.Green => 0, ScreenColour.Amber => 1, ScreenColour.White => 2, _ => 3 };

    [Setting(Strings.En.TubeLabel, Hint = Strings.En.TubeHint)]
    public Glass Glass { get; set; } = Glass.Curved;

    [Setting(Strings.En.SoundLabel, Hint = Strings.En.SoundHint)]
    public bool Sound { get; set; } = true;

    [Setting(Strings.En.ButtonLabel, Hint = Strings.En.ButtonHint)]
    public bool Button { get; set; } = true;

    /// <summary>Development: the boot clock follows the world's ticks (1/30 s each) instead of the frame time, so a clip filmed by stepping a
    /// paused game plays at true speed. Off for play.</summary>
    [Setting(Strings.En.FilmLabel, Hint = Strings.En.FilmHint)]
    public bool FilmClock { get; set; }

    // where the button and the keyboard window were left (PZA windows remember their place): drag them, these follow
    [Setting("Button place across", Hint = "Where you left the NARKOS button (a fraction of the screen). Drag the button to move it.", Min = -1, Max = 2, Step = 0.001)]
    public double ButtonX { get; set; } = 1;

    [Setting("Button place down", Hint = "Where you left the NARKOS button (a fraction of the screen). Drag the button to move it.", Min = -1, Max = 2, Step = 0.001)]
    public double ButtonY { get; set; } = 0.16;

    [Setting("Keyboard place across", Hint = "Where you left the terminal's keyboard window (an offset from the middle of the screen). Drag its title to move it.", Min = -1, Max = 2, Step = 0.001)]
    public double KeysX { get; set; } = 0.37;

    [Setting("Keyboard place down", Hint = "Where you left the terminal's keyboard window (an offset from the middle of the screen). Drag its title to move it.", Min = -1, Max = 2, Step = 0.001)]
    public double KeysY { get; set; } = -0.2;
}
