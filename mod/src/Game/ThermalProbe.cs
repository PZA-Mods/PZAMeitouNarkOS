// PZA's NarkOS: Aggregates live 3D FLIR heat signatures from Kenshi's living bodies + optional sibling mods
// (Stobe's Foundry, VehicleFramework, MadBeep) via zero-dependency reflection.
// Author: PZA. Licence: GPLv3 or later.
using System.Collections;
using System.Numerics;
using System.Reflection;
using PZA.Moonscript.Bridge;
using PZA.NarkOS.Core;

namespace PZA.NarkOS.Meitou;

/// <summary>
/// Shared thermal signature registry. Sibling mods (Stobe's Foundry, VehicleFramework, MadBeep) can either:
///   1) Expose public static IEnumerable&lt;(Vector3 Pos, float Radius, float Temp)&gt; HeatSources() on their ThermalApi, OR
///   2) Read NarkOS's live living-body + external heat signatures via ThermalProbe.Snapshot().
/// </summary>
public static class ThermalProbe
{
    static readonly (string Type, string Assembly)[] s_externalTargets =
    [
        ("PZA.AirCombat.Meitou.ThermalApi",        "PZAAirCombat.Meitou"),
        ("PZA.StobesFoundry.Meitou.ThermalApi",    "PZAStobesFoundry.Meitou"),
        ("PZA.VehicleFramework.Meitou.ThermalApi", "PZAVehicleFramework.Meitou"),
        ("PZA.MadBeep.Meitou.ThermalApi",          "PZAMadBeep.Meitou"),
    ];

    static readonly List<MethodInfo> s_externalMethods = [];
    static bool s_probed;
    static readonly List<ThermalEmitter> s_scratch = new(128);

    static void ProbeExternal()
    {
        if (s_probed) return;
        s_probed = true;
        foreach (var (typeName, asmName) in s_externalTargets)
        {
            var t = ApiReader.FindLoaded(typeName, asmName);
            if (t is null) continue;
            var m = t.GetMethod("HeatSources", BindingFlags.Public | BindingFlags.Static, Type.EmptyTypes)
                 ?? t.GetMethod("GetHeatSources", BindingFlags.Public | BindingFlags.Static, Type.EmptyTypes);
            if (m is not null)
            {
                s_externalMethods.Add(m);
                NarkOSMod.Log($"thermal: linked external heat source provider {typeName}.{m.Name}()");
            }
        }
    }

    /// <summary>Snapshot of all live 3D heat emitters (living organics, Skeletons, plus any linked vehicle/explosion providers).</summary>
    public static IReadOnlyList<ThermalEmitter> Snapshot()
    {
        ProbeExternal();
        var bodies = LabProbe.ThermalEmitters;
        if (s_externalMethods.Count == 0) return bodies;

        s_scratch.Clear();
        for (int i = 0; i < bodies.Count; i++) s_scratch.Add(bodies[i]);

        for (int mIdx = 0; mIdx < s_externalMethods.Count; mIdx++)
        {
            try
            {
                if (s_externalMethods[mIdx].Invoke(null, null) is not IEnumerable seq) continue;
                foreach (var item in seq)
                {
                    if (item is ValueTuple<Vector3, float, float> vt)
                        s_scratch.Add(new ThermalEmitter(vt.Item1, vt.Item2, vt.Item2 * 2f, vt.Item3, Kind: 3));
                    else if (item is Vector4 v4)
                        s_scratch.Add(new ThermalEmitter(new Vector3(v4.X, v4.Y, v4.Z), 12f, 20f, v4.W, Kind: 3));
                }
            }
            catch (Exception e) when (e is not OutOfMemoryException) { }
        }
        return s_scratch;
    }
}
