// PZA's NarkOS. Author: PZA. Licence: GPLv3 or later.
// The game host's own numbers and menus, for the system monitor and the debug programs (user 2026-12-05: "show in-game VRAM, FPS, CPU
// stats... interactable"; "the game's current debug menu, interactable through it"). Meitou's mod API has none of these, so they are read by
// name from the host a ModFrame carries (ModFrame._host): the F11 overlay's sources (VulkanDevice.VideoMemory, FrameLoop.GpuFrameMs), the F10
// debug menu (DebugMenu: DebugLabels, DebugApply, DebugTools; the mod rows through GameMods.DebugLabel) and the dev console
// (DevConsoleHost.DevConsole.Execute). Every member is looked up once and every read is guarded: a Meitou that moved one gives "n/a" for that
// line, never an exception. All of it runs on the interface thread, where the menu and the console run themselves.
using System.Collections;
using System.Diagnostics;
using System.Numerics;
using System.Reflection;
using HarmonyLib;
using Meitou.Game.Host.Input;
using Meitou.Game.Rendering.Frame;
using Meitou.Modding;
using Meitou.Simulation;

namespace PZA.NarkOS.Meitou;

public static class HostAccess
{
    const BindingFlags Any = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;
    static object? s_host;
    static volatile CharacterId[] s_selected = [];
    static volatile bool s_inGame = true;
    public static bool HasHost => s_host is not null;
    public static bool InGame { get => s_inGame; set => s_inGame = value; }
    public static IReadOnlyList<CharacterId> SelectedCharacters() => s_selected;
    public static readonly List<string> Missing = [];

    /// <summary>ModContext.AddFrame's callback: keep the host, selected characters, title-screen state, pointer, and run NarkOS's per-frame work.</summary>
    public static void Frame(ModFrame f)
    {
        try { ReadFrame(f); }
        catch (MissingMemberException) { }
        if (s_host is null)
        {
            s_host = typeof(ModFrame).GetField("_host", Any)?.GetValue(f);
            NarkOSMod.Log(s_host is null ? "host: ModFrame._host not found (sysmon and debug read nothing)" : "host: reached the game host (" + s_host.GetType().Name + ")");
        }
        NarkOSMod.Frame();
    }

    static volatile bool s_shift;
    static PropertyInfo? s_slowMod;

    /// <summary>Shift held now: ModFrame.Shift OR PlayerInterface.SlowModifier (which GameLoop sets before UiKey swallows Shift for our text box).</summary>
    public static bool Shift
    {
        get
        {
            if (s_shift) return true;
            try { return s_ui is not null && s_slowMod?.GetValue(s_ui) is true; }
            catch (Exception e) when (e is not OutOfMemoryException) { return false; }
        }
        set => s_shift = value;
    }

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    static void ReadFrame(ModFrame f)
    {
        s_shift = f.Shift;
        s_inGame = !f.TitleOpen;
        var sel = f.Selected;
        s_selected = sel.Count == 0 ? [] : [.. sel];
        MouseOnCrt.Frame(f.Pointer, f.Held(MouseButton.Left));
        if (s_ui is null)
        {
            s_ui = typeof(ModFrame).GetProperty("Ui", Any)?.GetValue(f);
            s_slowMod = s_ui?.GetType().GetProperty("SlowModifier", Any);
        }
    }

    static object? s_ui;   // the host's PlayerInterface: its ClipboardWrite is the game's own clipboard writer (as PZA's Map Coordinates uses it)

    /// <summary>Put text on the clipboard; false when this Meitou gives no writer.</summary>
    public static bool Copy(string text)
    {
        if (s_ui?.GetType().GetProperty("ClipboardWrite", Any)?.GetValue(s_ui) is not Action<string> write) return false;
        write(text);
        return true;
    }

    internal static global::Meitou.Game.Ui.MyGuiScreenHost? FaithfulScreens() =>
        Get(s_ui, "FaithfulScreens") as global::Meitou.Game.Ui.MyGuiScreenHost;

    internal static bool UiEditing => Get(s_ui, "UiEditing") is true;

    static object? Get(object? o, string name)
    {
        if (o is null) return null;
        try
        {
            var t = o.GetType();
            for (var ty = t; ty is not null; ty = ty.BaseType)
            {
                if (ty.GetField(name, Any | BindingFlags.DeclaredOnly) is { } f) return f.GetValue(o);
                if (ty.GetProperty(name, Any | BindingFlags.DeclaredOnly) is { } p && p.GetIndexParameters().Length == 0) return p.GetValue(o);
            }
        }
        catch (Exception e) when (e is not OutOfMemoryException) { }
        Note($"{o.GetType().Name}.{name}");
        return null;
    }

    /// <summary>On a joined player (a ReplicaSession): the shown snapshot's mod extras and the seat's faction. False with a world of its own.</summary>
    public static bool ReplicaSnapshot(out System.Collections.IEnumerable extras, out int faction)
    {
        extras = Array.Empty<object>();
        faction = -1;
        if (s_host is null) return false;
        var session = Get(s_host, "Session");
        if (session?.GetType().Name != "ReplicaSession") return false;
        var snapshot = Get(session, "CurrentSnapshot");
        if (Get(snapshot, "Extras") is System.Collections.IEnumerable list) extras = list;
        if (Get(Get(snapshot, "Viewer"), "Faction") is int f) faction = f;
        return true;
    }

    static void Note(string what)
    {
        lock (Missing) if (!Missing.Contains(what) && Missing.Count < 32) { Missing.Add(what); NarkOSMod.Log("host: not found " + what); }
    }

    // ---------------------------------------------------------------- the system monitor

    static readonly Stopwatch s_wall = Stopwatch.StartNew();
    static double s_cpuLastWall, s_cpuLastProc, s_cpuPct;
    static long s_frames, s_frameMark, s_tickMark;
    static double s_fps, s_tps, s_rateMark, s_lastDt;

    /// <summary>Every frame (NarkOSMod.Frame): the frame and tick rates, a second at a time.</summary>
    public static void CountFrame(double dt, long worldTick)
    {
        s_frames++;
        s_lastDt = dt;
        double now = s_wall.Elapsed.TotalSeconds;
        if (now - s_rateMark < 1) return;
        double span = now - s_rateMark;
        s_fps = (s_frames - s_frameMark) / span;
        s_tps = s_tickMark > 0 ? Math.Max(0, worldTick - s_tickMark) / span : 0;
        s_frameMark = s_frames;
        s_tickMark = worldTick;
        s_rateMark = now;
        try
        {
            double proc = Process.GetCurrentProcess().TotalProcessorTime.TotalSeconds;
            if (s_cpuLastWall > 0) s_cpuPct = 100 * (proc - s_cpuLastProc) / Math.Max(1e-6, (now - s_cpuLastWall) * Environment.ProcessorCount);
            s_cpuLastProc = proc;
            s_cpuLastWall = now;
        }
        catch (Exception e) when (e is not OutOfMemoryException) { }
    }

    public static double Fps => s_fps;
    public static double FrameMs => s_fps > 0 ? 1000 / s_fps : s_lastDt * 1000;
    public static double TicksPerSecond => s_tps;
    public static double CpuPercent => s_cpuPct;
    public static long RamBytes { get { try { return Process.GetCurrentProcess().WorkingSet64; } catch (Exception) { return 0; } } }
    public static long ManagedBytes => GC.GetTotalMemory(false);

    /// <summary>The GPU's time for the last frame (FrameLoop.GpuFrameMs through GameLoop._display.Context), or NaN.</summary>
    public static double GpuMs
    {
        get
        {
            var v = Get(Get(Get(Get(s_host, "GameLoop"), "_display"), "Context"), "GpuFrameMs");
            return v is null ? double.NaN : Convert.ToDouble(v, System.Globalization.CultureInfo.InvariantCulture);
        }
    }

    /// <summary>Video memory used and its budget in bytes (VulkanDevice.VideoMemory through host.Gpu.Sky.Gpu.Device), or (0, 0).</summary>
    public static (ulong Used, ulong Budget) Vram
    {
        get
        {
            var device = Get(Get(Get(Get(s_host, "Gpu"), "Sky"), "Gpu"), "Device");
            try
            {
                if (device?.GetType().GetMethod("VideoMemory", Any, Type.EmptyTypes)?.Invoke(device, null) is System.Runtime.CompilerServices.ITuple t && t.Length >= 2)
                    return (Convert.ToUInt64(t[0]), Convert.ToUInt64(t[1]));
            }
            catch (Exception e) when (e is not OutOfMemoryException) { }
            if (device is not null) Note(device.GetType().Name + ".VideoMemory()");
            return (0, 0);
        }
    }

    /// <summary>Meitou's own F11 statistics overlay (DebugMenu.StatsVisible): read, or set when on is given.</summary>
    public static bool? Overlay(bool? on = null)
    {
        var menu = Get(s_host, "DebugMenu");
        var f = menu?.GetType().GetField("StatsVisible", Any);
        if (f is null) { if (menu is not null) Note("DebugMenu.StatsVisible"); return null; }
        try
        {
            if (on is { } v) f.SetValue(menu, v);
            return (bool)f.GetValue(menu)!;
        }
        catch (Exception e) when (e is not OutOfMemoryException) { return null; }
    }

    // ---------------------------------------------------------------- the debug menu (F10)

    /// <summary>A debug menu row: its number, its label, and for a tool row its state ("" for a cheat or a mod row).</summary>
    public readonly record struct DebugEntry(string Key, string Label, string State, bool Tool, int Row);

    public static IReadOnlyList<DebugEntry> DebugRows()
    {
        var list = new List<DebugEntry>();
        var menu = Get(s_host, "DebugMenu");
        if (menu is null) return list;
        var labels = (menu.GetType().GetField("DebugLabels", Any | BindingFlags.Static)?.GetValue(menu) ?? Get(menu, "DebugLabels")) as string[];
        int n = labels?.Length ?? 0;
        for (int i = 0; i < n; i++) list.Add(new DebugEntry((i + 1).ToString(System.Globalization.CultureInfo.InvariantCulture), labels![i], "", false, i));
        var modding = Get(s_host, "Modding");
        if (Get(modding, "ModDebugRows") is IEnumerable mods)
        {
            var label = modding!.GetType().GetMethod("DebugLabel", Any, [typeof(int)]);
            int k = 0;
            foreach (var _ in mods)
            {
                int row = n + k++;
                string text = "";
                try { text = label?.Invoke(modding, [row]) as string ?? "mod row " + row; } catch (Exception) { text = "mod row " + row; }
                list.Add(new DebugEntry((row + 1).ToString(System.Globalization.CultureInfo.InvariantCulture), text, "", false, row));
            }
        }
        if (Get(menu, "DebugTools") is Array tools)
            for (int i = 0; i < tools.Length; i++)
            {
                var t = tools.GetValue(i);
                string lab = Get(t, "Label") as string ?? "?", sec = Get(t, "Section") as string ?? "";
                string state = "";
                try { state = (Get(t, "State") as Func<string>)?.Invoke() ?? ""; } catch (Exception) { }
                list.Add(new DebugEntry("t" + (i + 1).ToString(System.Globalization.CultureInfo.InvariantCulture), (sec.Length > 0 ? sec + ": " : "") + lab, state, true, i));
            }
        return list;
    }

    /// <summary>Run a debug row (a cheat or mod row with its text, or a tool's switch), as the F10 menu does. The menu's answer, or why not.</summary>
    public static string RunDebug(DebugEntry e, string field)
    {
        var menu = Get(s_host, "DebugMenu");
        if (menu is null) return "no debug menu";
        try
        {
            if (e.Tool)
            {
                if (Get(menu, "DebugTools") is not Array tools || e.Row >= tools.Length) return "no such tool";
                var t = tools.GetValue(e.Row);
                (Get(t, "Switch") as Action)?.Invoke();
                return "switched: " + ((Get(t, "State") as Func<string>)?.Invoke() ?? "done");
            }
            var apply = menu.GetType().GetMethods(Any).FirstOrDefault(m => m.Name == "DebugApply" && m.GetParameters().Length >= 2);
            if (apply is null) { Note("DebugMenu.DebugApply"); return "DebugApply not found"; }
            var ps = apply.GetParameters();
            var args = new object?[ps.Length];
            args[0] = Enum.ToObject(ps[0].ParameterType, e.Row);
            args[1] = field ?? "";
            for (int i = 2; i < ps.Length; i++) args[i] = ps[i].HasDefaultValue ? ps[i].DefaultValue : (ps[i].ParameterType.IsValueType ? Activator.CreateInstance(ps[i].ParameterType) : null);
            return apply.Invoke(menu, args) as string ?? "done";
        }
        catch (TargetInvocationException x) { return "failed: " + (x.InnerException?.Message ?? x.Message); }
        catch (Exception x) when (x is not OutOfMemoryException) { return "failed: " + x.Message; }
    }

    // ---------------------------------------------------------------- the dev console

    /// <summary>Run one dev console line (DevConsoleHost.DevConsole.Execute) and return the lines it printed.</summary>
    public static IReadOnlyList<string> Console(string line)
    {
        var console = Get(Get(s_host, "DevConsoleHost"), "DevConsole");
        if (console is null) return ["no dev console"];
        try
        {
            var lines = Get(console, "Lines") as IList;
            int before = lines?.Count ?? 0;
            console.GetType().GetMethod("Execute", Any, [typeof(string)])?.Invoke(console, [line]);
            var outp = new List<string>();
            if (lines is not null) for (int i = before; i < lines.Count && outp.Count < 200; i++) outp.Add(lines[i]?.ToString() ?? "");
            return outp.Count > 0 ? outp : ["(no output)"];
        }
        catch (TargetInvocationException x) { return ["failed: " + (x.InnerException?.Message ?? x.Message)]; }
        catch (Exception x) when (x is not OutOfMemoryException) { return ["failed: " + x.Message]; }
    }

    // ---------------------------------------------------------------- CCTV security camera rig (StrategyCamera)

    static object? StrategyCamera() => Get(Get(Get(s_host, "Session"), "Camera"), "Strategy");

    /// <summary>Read the current StrategyCamera pose (pivotXz, yaw, pitch, distance). False if unavailable.</summary>
    public static bool ReadCamera(out Vector2 pivotXz, out float yaw, out float pitch, out float distance)
    {
        pivotXz = Vector2.Zero; yaw = pitch = distance = 0f;
        var cam = StrategyCamera();
        if (cam is null) return false;
        try
        {
            if (Get(cam, "PivotXz") is Vector2 px && Get(cam, "Yaw") is float y && Get(cam, "Pitch") is float p && Get(cam, "Distance") is float d)
            {
                pivotXz = px; yaw = y; pitch = p; distance = d;
                return true;
            }
        }
        catch (Exception e) when (e is not OutOfMemoryException) { }
        return false;
    }

    /// <summary>Move StrategyCamera to a security-camera vantage point (restored when CctvSession closes).</summary>
    public static bool PlaceCamera(Vector2 pivotXz, float yaw, float pitch, float distance)
    {
        var cam = StrategyCamera();
        if (cam is null) return false;
        try
        {
            var m4 = cam.GetType().GetMethod("Place", Any, [typeof(Vector2), typeof(float), typeof(float), typeof(float)]);
            if (m4 is not null) { m4.Invoke(cam, [pivotXz, yaw, pitch, distance]); return true; }
            var m5 = cam.GetType().GetMethod("Place", Any, [typeof(Vector2), typeof(float), typeof(float), typeof(float), typeof(float?)]);
            if (m5 is not null) { m5.Invoke(cam, [pivotXz, yaw, pitch, distance, null]); return true; }
        }
        catch (Exception e) when (e is not OutOfMemoryException) { }
        return false;
    }

    /// <summary>Read and clear host.Player.Follow so CCTV cameras aren't snapped back onto a followed character.</summary>
    public static object? SuspendFollow()
    {
        var player = Get(s_host, "Player");
        if (player is null) return null;
        try
        {
            var prop = player.GetType().GetProperty("Follow", Any);
            if (prop is null || !prop.CanWrite) return null;
            var prev = prop.GetValue(player);
            if (prev is not null) prop.SetValue(player, null);
            return prev;
        }
        catch (Exception e) when (e is not OutOfMemoryException) { return null; }
    }

    /// <summary>Restore a previously suspended host.Player.Follow target when CCTV exits.</summary>
    public static void RestoreFollow(object? saved)
    {
        if (saved is null) return;
        var player = Get(s_host, "Player");
        if (player is null) return;
        try { player.GetType().GetProperty("Follow", Any)?.SetValue(player, saved); }
        catch (Exception e) when (e is not OutOfMemoryException) { }
    }

    // ---- PlaceSceneCameras postfix (runs Priority.Last, AFTER Meitou, WASD & Director's Kit) ----

    public readonly record struct CctvPose(Vector2 PivotXz, float Yaw, float Pitch, float Distance, float? TargetY = null);
    public static volatile object? ActiveCctvPose;   // boxed CctvPose while 'cam' is active, null otherwise
    static MethodInfo? s_groundAt;
    static bool s_groundLooked;

    sealed class CctvCameraModifier : ICameraModifier
    {
        // Negative priority + Exclusive = true: transient CCTV feed overrides WASD / Director's Kit cleanly.
        public int Priority => -100;

        public void ModifyCamera(ref CameraModifierContext context)
        {
            if (ActiveCctvPose is not CctvPose pose) return;
            try
            {
                var wc = context.Camera;
                float y = pose.TargetY ?? wc.Target.Y;
                if (pose.TargetY is null && SampleHeight(pose.PivotXz.X, pose.PivotXz.Y) is { } gy)
                    y = gy + 12f;
                wc.Target = new Vector3(pose.PivotXz.X, y, pose.PivotXz.Y);
                wc.Yaw = pose.Yaw;
                wc.Pitch = pose.Pitch;
                wc.Distance = pose.Distance;
                context.Exclusive = true;
            }
            catch (Exception e) when (e is not OutOfMemoryException) { }
        }
    }

    public static void InstallCameraHook(ModContext context)
    {
        context.AddCameraModifier(new CctvCameraModifier());
        NarkOSMod.Log("cctv camera hook: on (public ModContext.AddCameraModifier, Priority -100 Exclusive)");

        // Suppress Meitou's Advanced building hover outline while CCTV is active so buildings don't glow through the blacked-out monitor
        var bs = typeof(WorldCamera).Assembly.GetType("Meitou.Game.Building.BuildingSelection");
        var om = bs is not null ? AccessTools.Method(bs, "OutlinedBuildings", [typeof(bool)]) : null;
        if (om is not null)
        {
            context.Harmony.Patch(om, prefix: new HarmonyMethod(typeof(HostAccess), nameof(PreOutlinedBuildings)));
            NarkOSMod.Log("cctv outline suppress: on (BuildingSelection.OutlinedBuildings)");
        }
    }

    static bool PreOutlinedBuildings(ref List<(string Key, float Floor, Vector4 Colour)> __result)
    {
        if (ActiveCctvPose is null) return true;
        __result = [];
        return false;
    }

    /// <summary>Sample Kenshi's live terrain height at world (x, z) via Meitou's camera rig, or null if no world is loaded.</summary>
    public static float? SampleHeight(float x, float z)
    {
        if (s_host is null) return null;
        try
        {
            var rig = Get(Get(s_host, "Session"), "Camera");
            if (rig is null) return null;
            if (!s_groundLooked)
            {
                s_groundLooked = true;
                s_groundAt = rig.GetType().GetMethod("GroundAt", Any, [typeof(float), typeof(float)]);
            }
            if (s_groundAt?.Invoke(rig, [x, z]) is float gy && float.IsFinite(gy))
                return gy;
        }
        catch (Exception e) when (e is not OutOfMemoryException) { }
        return null;
    }
}
