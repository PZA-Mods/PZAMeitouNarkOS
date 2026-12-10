// PZA's NarkOS. Author: PZA. Licence: GPLv3 or later.
// The mouse on the CRT (user 2026-12-05: "my mouse should work on all the items on the terminal"). The invisible text box lies over the glass,
// so a click there is Meitou's own press on that box (it keeps the keyboard). This postfix on MyGuiScreenHost.PointerDown reads where the press
// was: on the glass while the shell is up, the point becomes a text cell (CrtMap, the shader's own curve) and the shell runs what was clicked
// (Shell.Click: a menu row, a program's name). Interface thread only, like every other press. A Meitou without PointerDown by this name just
// has no mouse on the CRT (logged).
using System.Numerics;
using HarmonyLib;
using Meitou.Game.Ui;
using PZA.NarkOS.Core;

namespace PZA.NarkOS.Meitou;

public static class MouseOnCrt
{
    public static long Clicks, Ran;
    static readonly Screen s_screen = new();
    static Vector2? s_lastGlass;
    static bool s_down;

    public static void Install(Harmony harmony)
    {
        // Patch the 2-arg internal PointerDown(Vector2, Func<...>) that GameLoop/PlayerInterface calls (the 1-arg public PointerDown forwards to it)
        var m = typeof(MyGuiScreenHost).GetMethods(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)
            .FirstOrDefault(x => x.Name == "PointerDown" && x.GetParameters().Length == 2 && x.GetParameters()[0].ParameterType == typeof(Vector2))
            ?? AccessTools.Method(typeof(MyGuiScreenHost), "PointerDown", [typeof(Vector2)]);
        if (m is null) { NarkOSMod.Log("mouse on the CRT: off (no MyGuiScreenHost.PointerDown in this Meitou)"); return; }
        harmony.Patch(m, postfix: new HarmonyMethod(typeof(MouseOnCrt), nameof(Post)));
        var mm = AccessTools.Method(typeof(MyGuiScreenHost), "PointerMove", [typeof(Vector2)]);
        if (mm is not null) harmony.Patch(mm, postfix: new HarmonyMethod(typeof(MouseOnCrt), nameof(PostMove)));
        var mu = AccessTools.Method(typeof(MyGuiScreenHost), "PointerUp", Type.EmptyTypes);
        if (mu is not null) harmony.Patch(mu, postfix: new HarmonyMethod(typeof(MouseOnCrt), nameof(PostUp)));
        var mw = AccessTools.Method(typeof(MyGuiScreenHost), "Wheel", [typeof(Vector2), typeof(float)]);
        if (mw is not null) harmony.Patch(mw, postfix: new HarmonyMethod(typeof(MouseOnCrt), nameof(PostWheel)));
        NarkOSMod.Log($"mouse on the CRT: on ({m.GetParameters().Length}-arg PointerDown)");
    }

    static void Post(MyGuiScreenHost __instance, Vector2 p, bool __result)
    {
        try { Press(__instance, p, __result); }
        catch (Exception e) when (e is not OutOfMemoryException) { NarkOSMod.Log("mouse on the CRT: " + e.GetType().Name + ": " + e.Message); }
    }

    static void PostMove(MyGuiScreenHost __instance, Vector2 p)
    {
        try { Move(__instance, p); }
        catch (Exception e) when (e is not OutOfMemoryException) { }
    }

    static void PostUp() => s_down = false;

    static void PostWheel(MyGuiScreenHost __instance, Vector2 p, float steps)
    {
        try
        {
            if (!NarkOSMod.Crt || NarkOSMod.Term.Power != Power.On || !__instance.IsOpen(KeysWindow.Id)) return;
            if (!TryGlass(p, out _, out _)) return;
            int delta = (int)MathF.Round(steps * 3f);
            if (delta != 0) NarkOSMod.Term.Shell.Scroll(delta);
        }
        catch (Exception e) when (e is not OutOfMemoryException) { }
    }

    static bool TryGlass(Vector2 p, out float gx, out float gy)
    {
        var g = KeysWindow.Glass;
        if (g.Width < 2 || g.Height < 2) { gx = gy = 0; return false; }
        gx = (p.X - (g.X + g.Width / 2)) / (g.Width / 2);
        gy = (p.Y - (g.Y + g.Height / 2)) / (g.Height / 2);
        return gx >= -1f && gx <= 1f && gy >= -1f && gy <= 1f;
    }

    /// <summary>Mouse move across the CRT glass: forwards smooth look/spin delta to an active real-time 3D session.</summary>
    public static void Move(MyGuiScreenHost host, Vector2 p)
    {
        if (!NarkOSMod.Crt || NarkOSMod.Term.Power != Power.On || !host.IsOpen(KeysWindow.Id)
            || NarkOSMod.Term.Shell.ActiveSession is not IRealtimeSession)
        {
            s_lastGlass = null;
            return;
        }
        if (!TryGlass(p, out float gx, out float gy)) { s_lastGlass = null; return; }
        var cur = new Vector2(gx, gy);
        if (s_lastGlass is { } prev)
        {
            float dx = cur.X - prev.X, dy = cur.Y - prev.Y;
            if (MathF.Abs(dx) > 1e-4f || MathF.Abs(dy) > 1e-4f)
                NarkOSMod.Term.Shell.RealtimeMove(Math.Clamp(dx, -0.35f, 0.35f), Math.Clamp(dy, -0.35f, 0.35f), s_down);
        }
        s_lastGlass = cur;
    }

    /// <summary>A press at <paramref name="p"/> (screen pixels) that the host gave to our box: run what is under it. True when it ran something.</summary>
    public static bool Press(MyGuiScreenHost host, Vector2 p, bool picked = true)
    {
        if (!picked || !NarkOSMod.Crt || NarkOSMod.Term.Power != Power.On || !host.IsOpen(KeysWindow.Id)) return false;
        if (host.Focus is not { Screen: KeysWindow.Id, Widget: "edIn" }) return false;   // the press went to a window above the tube
        if (!TryGlass(p, out float gx, out float gy)) return false;
        if (NarkOSMod.Term.Shell.ActiveSession is IRealtimeSession)
        {
            s_down = true;
            s_lastGlass = new Vector2(gx, gy);
            Clicks++;
            NarkOSMod.Term.Shell.RealtimeClick(gx, gy);
            KeysWindow.WantFocus();
            return true;
        }
        if (CrtMap.CellAt(gx, gy, NarkOSMod.Settings.Glass == Glass.Flat ? 0f : 0.11f) is not { } cell) return false;
        Clicks++;
        NarkOSMod.Term.Draw(s_screen);
        if (NarkOSMod.Term.Shell.Click(s_screen, cell.Col, cell.Row) is not { } ran) return false;
        Ran++;
        NarkOSMod.Term.Cue("enter");
        KeysWindow.WantFocus();
        return true;
    }
}
