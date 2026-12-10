// PZA's NarkOS: compute from AI Cores, game-free (fuzz target "compute"). Author: PZA. Licence: GPLv3 or later.
// The user (2026-12-05): "It will require an AI Core. And it will take multiple AI Cores to increase compute power."
// A terminal with no AI Core in its store does not start. Each core gives its Lua programs PerCore more instructions a call, up to MaxCores
// cores (more sit idle): budget(c) = PerCore * min(c, MaxCores) for c >= 1, 0 for c <= 0. Monotonic, capped, never negative.
namespace PZA.NarkOS.Core;

public static class Compute
{
    public const int MaxCores = 8;
    public const long PerCore = 150_000;
    public const long MaxBudget = PerCore * MaxCores;

    /// <summary>Whether the terminal can start.</summary>
    public static bool CanBoot(int cores) => cores >= 1;

    /// <summary>The instructions a program call may use with that many AI Cores in the terminal's store.</summary>
    public static long Budget(int cores) => cores <= 0 ? 0 : PerCore * Math.Min(cores, MaxCores);

    /// <summary>The cores that count (the rest sit idle).</summary>
    public static int Used(int cores) => Math.Clamp(cores, 0, MaxCores);

    /// <summary>The POST line's figure: "450K OPS".</summary>
    public static string Ops(int cores) => (Budget(cores) / 1000).ToString(System.Globalization.CultureInfo.InvariantCulture) + "K OPS";
}
