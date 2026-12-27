// PZA's NarkOS: the door to the drone of PZA's Stobe's Foundry. Author: PZA. Licence: GPLv3 or later.
// Found by type name ("PZA.AirCombat.Meitou.DroneApi", version 1), so neither mod needs the other installed. Pose is read when the Foundry
// has it: bool Pose(int drone, out Vector3 eye, out Vector3 mark, out string readout). A joined player is told there is none.
using System.Numerics;
using System.Reflection;
using PZA.NarkOS.Core;
using PZA.Moonscript.Bridge;

namespace PZA.NarkOS.Meitou;

public sealed class DroneLink : IDrone
{
    const string TypeName = "PZA.AirCombat.Meitou.DroneApi", AssemblyName = "PZAAirCombat.Meitou";

    delegate bool PoseDel(int drone, out Vector3 eye, out Vector3 mark, out string readout);

    Type? _type;
    Func<float, float, string>? _launch;
    Func<string, string>? _fire, _mode;
    Func<string>? _recall, _status;
    Func<bool, string>? _feed;
    PoseDel? _pose;

    bool Find()
    {
        if (NetLink.Remote) return false;
        if (_type is not null) return _status is not null;
        var t = ApiReader.FindLoaded(TypeName, AssemblyName);
        if (t is null) return false;
        _type = t;
        try
        {
            const BindingFlags Public = BindingFlags.Public | BindingFlags.Static;
            _launch = t.GetMethod("Launch", Public)!.CreateDelegate<Func<float, float, string>>();
            _fire = t.GetMethod("Fire", Public)!.CreateDelegate<Func<string, string>>();
            _mode = t.GetMethod("Mode", Public)!.CreateDelegate<Func<string, string>>();
            _recall = t.GetMethod("Recall", Public)!.CreateDelegate<Func<string>>();
            _feed = t.GetMethod("Feed", Public)!.CreateDelegate<Func<bool, string>>();
            _status = t.GetMethod("Status", Public)!.CreateDelegate<Func<string>>();
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            NarkOSMod.Log("drone: the drone API is not the shape NarkOS knows (" + e.GetType().Name + ")");
            _status = null;
            return false;
        }
        try { _pose = t.GetMethod("Pose", BindingFlags.Public | BindingFlags.Static)?.CreateDelegate<PoseDel>(); }
        catch (Exception e) when (e is not OutOfMemoryException) { NarkOSMod.Log("drone: Pose has another shape (" + e.GetType().Name + "): full-screen feed only"); }
        return true;
    }

    public bool Present => Find();
    public bool HasPose => Find() && _pose is not null;

    public bool Pose(out Vector3 eye, out Vector3 mark, out string readout)
    {
        eye = mark = default;
        readout = "";
        if (!HasPose || !_pose!(0, out eye, out mark, out string said)) return false;
        readout = said ?? "";
        return true;
    }

    public string Launch(float x, float z) => Find() ? _launch!(x, z) : "no drone";
    public string Fire(string mode) => Find() ? _fire!(mode) : "no drone";
    public string Recall() => Find() ? _recall!() : "no drone";
    public string Feed(bool on) => Find() ? _feed!(on) : "no drone";
    public string Mode(string mode) => Find() ? _mode!(mode) : "no drone";
    public string Status() => Find() ? _status!() : "no drone";
}
