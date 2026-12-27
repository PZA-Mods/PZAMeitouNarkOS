// PZA's NarkOS. Author: PZA. Licence: GPLv3 or later.
// The mouse on the CRT (user 2026-12-05: "my mouse should work on all the items on the terminal"). The invisible native TextBox lies over the
// glass, so a click there is Meitou's own press on that box (MyGuiScreenHost.PressOverlayEdit, which gives it the keyboard). This postfix reads
// where the press was: on the glass while the shell is up, the point becomes a text cell (CrtMap, the shader's own curve) and the shell runs
// what was clicked (Shell.Click: a menu row, a program's name). Pointer moves and button release come from ModFrame (HostAccess.Frame), and
// mouse wheel goes natively through UiPointerEvents.Wheel on the TextBox.
using System.Numerics;
using HarmonyLib;
using Meitou.Data.Ui;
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
        var m = AccessTools.Method(typeof(MyGuiScreenHost), nameof(MyGuiScreenHost.PressOverlayEdit), [typeof(UiControl), typeof(Vector2)]);
        if (m is null) { NarkOSMod.Log("mouse on the CRT: off (no MyGuiScreenHost.PressOverlayEdit in this Meitou)"); return; }
        harmony.Patch(m, postfix: new HarmonyMethod(typeof(MouseOnCrt), nameof(PostPressOverlayEdit)));
        NarkOSMod.Log("mouse on the CRT: on (PressOverlayEdit)");
    }

    static void PostPressOverlayEdit(MyGuiScreenHost __instance, UiControl c, Vector2 p, bool __result)
    {
        if (!__result || c.Name != KeysWindow.EditId) return;
        try { Press(__instance, p, picked: true); }
        catch (Exception e) when (e is not OutOfMemoryException) { NarkOSMod.Log("mouse on the CRT: " + e.GetType().Name + ": " + e.Message); }
    }

    /// <summary>Called once a frame from HostAccess.Frame with the pointer position and left-button state.</summary>
    public static void Frame(Vector2 p, bool leftDown)
    {
        if (!leftDown) s_down = false;
        Move(p);
    }

    static float Curve => NarkOSMod.Settings.Glass == Glass.Flat ? 0f : 0.11f;

    static bool TryGlass(Vector2 p, out float gx, out float gy)
    {
        var g = KeysWindow.Glass;
        if (g.Width < 2 || g.Height < 2) { gx = gy = 0; return false; }
        gx = (p.X - (g.X + g.Width / 2)) / (g.Width / 2);
        gy = (p.Y - (g.Y + g.Height / 2)) / (g.Height / 2);
        return gx >= -1f && gx <= 1f && gy >= -1f && gy <= 1f;
    }

    /// <summary>Mouse move across the CRT glass: forwards smooth look/spin delta and map hover to an active real-time 3D session.</summary>
    public static void Move(Vector2 p)
    {
        if (!NarkOSMod.Crt || NarkOSMod.Term is null || NarkOSMod.Term.Power != Power.On || !KeysWindow.IsOpen
            || NarkOSMod.Term.Shell.ActiveSession is not IRealtimeSession)
        {
            s_lastGlass = null;
            return;
        }
        bool onGlass = TryGlass(p, out float gx, out float gy);
        if (NarkOSMod.Term.Shell.ActiveSession is IMapPick map)
        {
            var at = onGlass ? CrtMap.FrameAt(gx, gy, Curve) : null;
            map.Hover(at?.U ?? -1f, at?.V ?? -1f);
        }
        if (!onGlass) { s_lastGlass = null; return; }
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
        if (!picked || !NarkOSMod.Crt || NarkOSMod.Term is null || NarkOSMod.Term.Power != Power.On || !KeysWindow.IsOpen) return false;
        if (host.Focus is not { Screen: MyGuiScreenHost.OverlayScreen, Widget: KeysWindow.EditId }) return false;
        if (!TryGlass(p, out float gx, out float gy)) return false;
        if (HostAccess.Shift && NarkOSMod.Term.Shell.ActiveSession is IMapPick map)
        {
            // Shift+click is for coordinates only: it neither turns the map nor starts a drag
            s_down = false;
            Clicks++;
            if (CrtMap.FrameAt(gx, gy, Curve) is { } at) map.ShiftClick(at.U, at.V);
            KeysWindow.WantFocus();
            return true;
        }
        if (NarkOSMod.Term.Shell.ActiveSession is IRealtimeSession)
        {
            s_down = true;
            s_lastGlass = new Vector2(gx, gy);
            Clicks++;
            NarkOSMod.Term.Shell.RealtimeClick(gx, gy);
            KeysWindow.WantFocus();
            return true;
        }
        if (CrtMap.CellAt(gx, gy, Curve) is not { } cell) return false;
        Clicks++;
        NarkOSMod.Term.Draw(s_screen);
        if (NarkOSMod.Term.Shell.Click(s_screen, cell.Col, cell.Row) is not { } ran) return false;
        Ran++;
        NarkOSMod.Term.Cue("enter");
        KeysWindow.WantFocus();
        return true;
    }
}
