extern alias moon;
// PZA's NarkOS: the door to PZA's Stobe's Foundry missile system. Author: PZA. Licence: GPLv3 or later.
// Found by type name ("PZA.AirCombat.Meitou.MissileApi"), so neither mod needs the other installed. In a multiplayer game the launch
// would have to be a command the server takes; until the Foundry has one, a joined player is told there is no launch system.
using System.Numerics;
using System.Reflection;
using PZA.NarkOS.Core;
using moon::PZA.Moonscript.Bridge;

namespace PZA.NarkOS.Meitou;

public sealed class MissileLink : IMissiles
{
    const string TypeName = "PZA.AirCombat.Meitou.MissileApi", AssemblyName = "PZAAirCombat.Meitou";
    const int MaxSilos = 64;

    delegate bool SiloDel(int index, out int siloId, out Vector3 position, out bool ready, out float secondsToReady);
    delegate bool CanDel(int siloId, Vector3 target, out string why);
    delegate int LaunchDel(int siloId, Vector3 target);
    delegate bool StatusDel(int missileId, out int state, out Vector3 position, out float secondsToImpact, out Vector3 target);

    Type? _type;
    PropertyInfo? _count;
    SiloDel? _silo;
    CanDel? _can;
    LaunchDel? _launch;
    StatusDel? _status;

    bool Find()
    {
        if (NetLink.Remote) return false;
        if (_type is not null) return _status is not null;
        var t = ApiReader.FindLoaded(TypeName, AssemblyName);
        if (t is null) return false;
        _type = t;
        try
        {
            _count = t.GetProperty("SiloCount", BindingFlags.Public | BindingFlags.Static);
            _silo = t.GetMethod("Silo")!.CreateDelegate<SiloDel>();
            _can = t.GetMethod("CanLaunch")!.CreateDelegate<CanDel>();
            _launch = t.GetMethod("Launch")!.CreateDelegate<LaunchDel>();
            _status = t.GetMethod("Status")!.CreateDelegate<StatusDel>();
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            NarkOSMod.Log("strike: the missile API is not the shape NarkOS knows (" + e.GetType().Name + ")");
            _status = null;
        }
        return _status is not null && _count is not null;
    }

    public bool Present => Find();

    public IReadOnlyList<SiloInfo> Silos()
    {
        if (!Find()) return [];
        var list = new List<SiloInfo>();
        int n = _count!.GetValue(null) is int c ? Math.Clamp(c, 0, MaxSilos) : 0;
        for (int i = 0; i < n; i++)
            if (_silo!(i, out int id, out var at, out bool ready, out float wait)) list.Add(new SiloInfo(id, at, ready, wait));
        return list;
    }

    public bool CanLaunch(int silo, Vector3 target, out string why)
    {
        why = "no launch system";
        if (!Find()) return false;
        bool ok = _can!(silo, target, out string said);
        why = said ?? "";
        return ok;
    }

    public int Launch(int silo, Vector3 target) => Find() ? _launch!(silo, target) : 0;

    public MissileState? Status(int missile) =>
        Find() && _status!(missile, out int state, out var at, out float left, out var target) ? new MissileState(state, at, left, target) : null;
}
