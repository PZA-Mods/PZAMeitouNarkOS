// PZA's NarkOS. Author: PZA. Licence: GPLv3 or later.
// The Settings > Mods group (MeitouClient docs/modding.md "Settings"): ready-made choices, no sliders (the user's rule for looks).
using System.Globalization;
using System.Text.Json;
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

/// <summary>Keeps NarkSettings in pza.narkos.settings.json beside the mod (exact same format as before, so updating players keep their choices).</summary>
public static class NarkSettingsStore
{
    public static void Set(ModSettingsGroup? group, object target, string key, object value)
    {
        var s = group?.Settings.FirstOrDefault(x => x.Key == key);
        if (s is not null) s.Set(value);
        else target.GetType().GetProperty(key)!.SetValue(target, value);
    }

    public static string FileFor(string folder, string modId) => Path.Combine(folder, modId + ".settings.json");

    public static List<string> Keep(ModSettingsGroup group, string folder, Action<string>? log = null)
    {
        var lines = new List<string>();
        string path = FileFor(folder, group.ModId), name = Path.GetFileName(path);
        int applied = 0;
        var refused = new List<string>();
        try
        {
            if (File.Exists(path))
            {
                var saved = JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(path)) ?? [];
                foreach (var (key, text) in saved)
                {
                    var s = group.Settings.FirstOrDefault(x => x.Key == key);
                    object? v = s is null ? null : Parse(s, text);
                    if (v is null) { refused.Add(key); continue; }
                    if (s!.Text == text) continue;
                    try { s.Set(v); applied++; }
                    catch { refused.Add(key); }
                }
            }
            lines.Add($"settings kept in {name}: {applied} value(s) put back" + (refused.Count > 0 ? $"; ignored {string.Join(", ", refused)}" : ""));
        }
        catch (Exception e)
        {
            lines.Add($"could not read {name} ({e.GetType().Name}: {e.Message}); starting from Meitou's saved settings");
        }
        bool failed = false;
        group.Changed += _ =>
        {
            try { Save(group, path); }
            catch (Exception e)
            {
                if (failed) return;
                failed = true;
                (log ?? NarkOSMod.Log)($"could not write {name} ({e.GetType().Name}: {e.Message}); changes made in the game are not kept");
            }
        };
        return lines;
    }

    public static void Save(ModSettingsGroup group, string path)
    {
        var all = group.Settings.ToDictionary(s => s.Key, s => s.Text, StringComparer.Ordinal);
        string tmp = path + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(all, new JsonSerializerOptions { WriteIndented = true }));
        File.Move(tmp, path, overwrite: true);
    }

    static object? Parse(ModSetting s, string text) => s.Kind switch
    {
        ModSettingKind.Switch => bool.TryParse(text, out bool b) ? b : null,
        ModSettingKind.Slider => double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double d) && double.IsFinite(d) ? d : null,
        _ => s.Options.Contains(text) ? text : null,
    };
}
