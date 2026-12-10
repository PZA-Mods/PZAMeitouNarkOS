// PZA's NarkOS: physical sweeping animation for mounted Security Camera heads (bracket + rotating head parts).
// Author: PZA. Licence: GPLv3 or later.
// Camera head parts have no collision and rotation function=1, speed=0, so Meitou tracks a RotorState for each head and leaves it still.
// This postfix on RotatingParts.Advance sets each head's yaw angle from the smooth hold-and-sweep rule (drawing only; nothing saved).
using System.Collections;
using System.Numerics;
using System.Reflection;
using System.Runtime.CompilerServices;
using HarmonyLib;

namespace PZA.NarkOS.Meitou;

public static class CameraSweep
{
    const string NarkOsMod = "-PZANarkOS.mod";
    const string StandaloneMod = "-PZASecurityCameras.mod";

    static readonly ConditionalWeakTable<object, Head> s_heads = new();
    static FieldInfo? s_rotors, s_angle, s_moved, s_placed;
    static PropertyInfo? s_unbuilt;
    static double s_time;
    static bool s_failed, s_seen;

    sealed class Head { public bool Ours; public float Phase; }

    /// <summary>The head's yaw in radians at <paramref name="time"/> seconds, always within ±amplitude.</summary>
    public static float Angle(double time, float amplitude, float travel, float hold, float phase01)
    {
        if (!(amplitude > 0) || !float.IsFinite(amplitude) || !(travel > 0) || !float.IsFinite(travel)
            || !float.IsFinite(hold) || !float.IsFinite(phase01) || !double.IsFinite(time)) return 0;
        double h = hold > 0 ? hold : 0, period = 2 * (travel + h);
        double t = (time + phase01 * period) % period;
        if (t < 0) t += period;
        bool back = t >= period / 2;
        if (back) t -= period / 2;
        double u = t <= h ? 0 : Math.Min(1, (t - h) / travel);
        u = u * u * (3 - 2 * u);
        float a = (float)(-amplitude + 2 * amplitude * u);
        return Math.Clamp(back ? -a : a, -amplitude, amplitude);
    }

    /// <summary>A steady 0..1 phase offset from where a camera stands so adjacent cameras don't move in lockstep.</summary>
    public static float Phase(float x, float y, float z)
    {
        double s = x * 0.1371 + y * 0.0713 + z * 0.2297;
        return double.IsFinite(s) ? (float)(s - Math.Floor(s)) : 0;
    }

    public static void Install(Harmony harmony)
    {
        var type = AccessTools.TypeByName("Meitou.Game.Rendering.Objects.RotatingParts");
        var state = type?.GetNestedType("RotorState", BindingFlags.NonPublic);
        s_rotors = type is null ? null : AccessTools.Field(type, "_rotors");
        s_angle = state is null ? null : AccessTools.Field(state, "Angle");
        s_moved = state is null ? null : AccessTools.Field(state, "Moved");
        s_placed = state is null ? null : AccessTools.Field(state, "Placed");
        s_unbuilt = type is null ? null : AccessTools.Property(type, "Unbuilt");
        var advance = type is null ? null : AccessTools.Method(type, "Advance", [typeof(float)]);
        if (advance is null || s_rotors is null || s_angle is null || s_moved is null || s_placed is null)
        {
            NarkOSMod.Log("camera sweep: off (no RotatingParts.Advance on this Meitou)");
            return;
        }
        harmony.Patch(advance, postfix: new HarmonyMethod(typeof(CameraSweep), nameof(AfterAdvance)));
        NarkOSMod.Log("camera sweep: on (RotatingParts.Advance)");
    }

    static void AfterAdvance(object __instance, float __0)
    {
        if (s_failed) return;
        try
        {
            if (float.IsFinite(__0) && __0 > 0) s_time += __0;
            const float amplitudeRad = 35f * MathF.PI / 180f;
            const float travel = 4.5f, hold = 1.5f;
            var unbuilt = s_unbuilt?.GetValue(__instance) as Delegate;
            var e = ((IDictionary)s_rotors!.GetValue(__instance)!).GetEnumerator();
            while (e.MoveNext())
            {
                var rotor = e.Value!;
                if (!s_heads.TryGetValue(rotor, out var head))
                {
                    head = new Head();
                    if (e.Key is ITuple { Length: 3 } k && k[1] is string part && k[2] is Vector3 pivot
                        && (part.EndsWith(NarkOsMod, StringComparison.OrdinalIgnoreCase)
                            || part.EndsWith(StandaloneMod, StringComparison.OrdinalIgnoreCase)))
                    {
                        head.Ours = true;
                        head.Phase = Phase(pivot.X, pivot.Y, pivot.Z);
                        if (!s_seen) { s_seen = true; NarkOSMod.Log("camera sweep: first camera head sweeping."); }
                    }
                    s_heads.Add(rotor, head);
                }
                if (!head.Ours) continue;
                bool building = unbuilt?.DynamicInvoke(s_placed!.GetValue(rotor)) is true;
                float angle = building ? 0f : Angle(s_time, amplitudeRad, travel, hold, head.Phase);
                s_angle!.SetValue(rotor, angle);
                s_moved!.SetValue(rotor, true);
            }
        }
        catch (Exception ex)
        {
            s_failed = true;
            NarkOSMod.Log("camera sweep: stopped after error: " + ex.Message);
        }
    }
}
