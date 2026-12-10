// PZA's NarkOS. Author: PZA. Licence: GPLv3 or later.
// Typing into the terminal (user 2026-12-05: "what we see on boot is also how we can type"). On the CRT there is no keyboard window: an
// invisible text box lies over the glass and holds the keyboard while it is switched on, so your keys, and the WASD & Controller Support mod's
// on-screen keyboard (it types into whatever box Meitou has focused, MyGuiScreenHost.TextInput), land on the CRT's own prompt line. A click on
// the screen gives the box the keyboard back; any key during the POST skips to the prompt; Enter runs the line. POWER and SKIP are the
// bezel's LED and first knob. While the box has the keyboard, Meitou's PlayerInterface.UiEditing is true: the game's keys and WASD stand down.
// On a Meitou without post passes it is a normal PZA window (help page, remembered place) showing the screen as text rows (the flat screen).
using System.Globalization;
using System.Numerics;
using System.Reflection;
using HarmonyLib;
using Meitou.Data.Ui;
using Meitou.Game.Ui;
using PZA.MeitouUi;
using PZA.NarkOS.Core;
using L = PZA.MeitouUi.PzaLayout;

namespace PZA.NarkOS.Meitou;

public static class KeysWindow
{
    public const string Id = "pza.narkos.keys";
    public static PzaWindow Window { get; private set; } = null!;
    /// <summary>The screen to show as text rows (a Meitou without post passes), or null on the CRT.</summary>
    public static Screen? FlatText { get; set; }
    static string s_draft = "";
    static bool s_clear, s_wantFocus;
    static MethodInfo? s_focusEdit;
    static bool s_focusLooked;
    public static long Entered;

    static string Row(int i) => "r" + i.ToString(CultureInfo.InvariantCulture);

    static string[] KeysPage()
    {
        var w = new List<string>();
        double top = 0.03;
        if (!NarkOSMod.Crt)
        {
            for (int i = 0; i < Screen.Rows; i++) w.Add(L.Text(Row(i), 0.02, 0.02 + i * 0.8 / Screen.Rows, 0.96, 0.8 / Screen.Rows));
            top = 0.85;
        }
        if (NarkOSMod.Crt)
        {
            // beside the tube: the text box on its own row, the three buttons under it
            w.Add(L.Edit("edIn", 0.03, 0.06, 0.94, 0.38, maxLength: Shell.MaxInput));
            w.Add(L.Button("btnEnter", 0.03, 0.54, 0.36, 0.38, isDefault: true));
            w.Add(L.Button("btnSkip", 0.42, 0.54, 0.25, 0.38));
            w.Add(L.Button("btnPower", 0.70, 0.54, 0.27, 0.38));
        }
        else
        {
            w.Add(L.Edit("edIn", 0.02, top, 0.56, 0.1, maxLength: Shell.MaxInput));
            w.Add(L.Button("btnEnter", 0.60, top, 0.13, 0.1, isDefault: true));
            w.Add(L.Button("btnSkip", 0.74, top, 0.11, 0.1));
            w.Add(L.Button("btnPower", 0.86, top, 0.12, 0.1));
        }
        return [.. w];
    }

    static string WithSubmit(string widget) => widget.Replace("</Widget>", "<Property key=\"SubmitAction\" value=\"btnEnter\"/></Widget>");

    static string Hidden(string widget) => widget.Replace("</Widget>", "<Property key=\"Alpha\" value=\"0\"/></Widget>");

    /// <summary>The CRT's input layer: a full-screen, click-through root; the invisible box over the glass, the default button for Enter,
    /// the bezel's knob and LED as SKIP and POWER. Places are set in Bind from the tube's place (they follow the screen's size).</summary>
    static string CrtLayout() =>
        "<MyGUI type=\"Layout\"><Widget type=\"Widget\" skin=\"PanelEmpty\" position_real=\"0 0 1 1\" layer=\"Back\" name=\"Root\">"
        + "<Property key=\"NeedMouse\" value=\"false\"/>"
        + Hidden(WithSubmit(L.Edit("edIn", 0.4, 0.4, 0.2, 0.05, maxLength: Shell.MaxInput)))
        + Hidden(L.Button("btnEnter", 0, 0, 0.001, 0.001, isDefault: true))
        + Hidden(L.Button("btnSkip", 0, 0, 0.01, 0.01))
        + Hidden(L.Button("btnPower", 0, 0, 0.01, 0.01))
        + "</Widget></MyGUI>";

    static string Layout() => NarkOSMod.Crt
        ? CrtLayout()
        : L.Doc(L.Window("Root", Strings.T("keys.title"), 0.2, 0.06, 0.6, 0.86,
            L.Tabs("Tabs", 0.02, 0.02, 0.96, 0.96, ("TabKeys", KeysPage()), L.HelpList("TabHelp", "lstHelp"))));

    public static void Setup(NarkSettings settings, Action<string, object> set)
    {
        Window = new PzaWindow(Id, Layout)
        {
            Panel = NarkOSMod.Crt,
            Bind = Bind,
            Event = Event,
            OpenChanged = open => { s_wantFocus = open; },
            // the CRT's input layer covers the whole screen and must sit exactly there: the old keyboard window's saved place shifted it off the
            // glass (the user's 2026-12-05 game: 'opened at offset 1421,-432', Enter and the LED missed), so it always opens at 0,0
            LoadPlace = () => NarkOSMod.Crt ? Vector2.Zero : null,
            SavePlace = _ => { },   // nothing to keep: the CRT layer sits at 0,0, the flat window opens in its layout's place
        };
        PzaUi.Add(Window);
    }

    public static void Open()
    {
        if (Window is null) return;
        Window.Open();
        s_wantFocus = true;
        s_draft = "";   // a line typed before the last switch-off must not come back glued to the next one ('helphelp', check 2026-12-05)
        s_clear = true;
        try { PzaUi.Host?.SetText(Id, "edIn", ""); } catch (Exception) { }
    }

    public static void Close() => Window?.Close();

    static void Bind(UiBindings b)
    {
        SyncFocus();
        if (NarkOSMod.Crt) { BindCrt(b); return; }
        PzaWindow.Enable(b, "btnEnter", "btnSkip", "btnPower");
        PzaWindow.TabText(b, "Tabs", 0, Strings.T("keys.tab"));
        PzaWindow.TabText(b, "Tabs", 1, Strings.T("keys.help"));
        b.Text["btnEnter"] = Strings.T("keys.enter");
        b.Text["btnSkip"] = Strings.T("keys.skip");
        b.Text["btnPower"] = Strings.T("keys.power");
        PzaWindow.Tooltip(b, "btnEnter", Strings.T("keys.enter.tip"));
        PzaWindow.Tooltip(b, "btnSkip", Strings.T("keys.skip.tip"));
        PzaWindow.Tooltip(b, "btnPower", Strings.T("keys.power.tip"));
        if (s_clear) { b.Text["edIn"] = ""; s_clear = false; }
        if (FlatText is { } s)
        {
            var lines = s.Text().Split('\n');
            for (int i = 0; i < Screen.Rows; i++)
            {
                b.Text[Row(i)] = i < lines.Length && lines[i].TrimEnd().Length > 0 ? lines[i].TrimEnd() : " ";
                PzaWindow.Props(b, Row(i), ("TextColour", "#7CFF9A"));
            }
        }
        Window.Paragraphs(b, "lstHelp", Strings.T("help.text"));
    }

    static void BindCrt(UiBindings b)
    {
        PzaWindow.Enable(b, "btnEnter", "btnSkip", "btnPower");
        if (s_clear) { b.Text["edIn"] = ""; s_clear = false; }
        var vp = PzaUi.Host?.LastFrame.FirstOrDefault(f => f.Id == Id)?.Controls.FirstOrDefault(c => c.Name == "Root")?.Bounds;
        float vw = vp is { Width: > 1 } r ? r.Width : PzaUi.Width, vh = vp is { Height: > 1 } r2 ? r2.Height : PzaUi.Height;
        var g = GlassRect(vw, vh);
        Glass = g;
        b.Positions["edIn"] = g;
        b.Positions["btnEnter"] = new UiRect(g.X, g.Y, 1, 1);
        float knob = MathF.Max(12f, g.Height * 0.08f);
        var skip = BezelPanel.ImagePoint(748, 800, vw, vh);
        var power = BezelPanel.ImagePoint(920, 800, vw, vh);
        b.Positions["btnSkip"] = new UiRect(skip.X - knob / 2, skip.Y - knob / 2, knob, knob);
        b.Positions["btnPower"] = new UiRect(power.X - knob / 2, power.Y - knob / 2, knob, knob);
        PzaWindow.Tooltip(b, "btnSkip", Strings.T("keys.skip.tip"));
        PzaWindow.Tooltip(b, "btnPower", Strings.T("keys.power.tip"));
    }

    /// <summary>The glass as last laid out (screen pixels): where a click lands (MouseOnCrt).</summary>
    public static UiRect Glass { get; private set; }

    /// <summary>The tube's glass in screen pixels (NarkOSMod.Place: centre from the bottom, half height, aspect).</summary>
    public static UiRect GlassRect(float vw, float vh)
    {
        var p = NarkOSMod.Place;
        float h = 2f * p.Z * vh, w = h * p.W;
        return new UiRect(p.X * vw - w / 2, (1f - p.Y) * vh - h / 2, w, h);
    }

    /// <summary>Let the box have the keyboard (the terminal switched on, a line run).</summary>
    public static void WantFocus() => s_wantFocus = true;

    static void Event(MyGuiEvent e)
    {
        var shell = NarkOSMod.Term.Shell;
        if (e.Widget == "edIn" && e.Action == "text")
        {
            string t = e.Text ?? "";
            if (shell.ActiveSession is IRealtimeSession)
            {
                if (t.Length > 0)
                {
                    foreach (char ch in t) shell.RealtimeKey(ch);
                    s_draft = "";
                    s_clear = true;
                    try { PzaUi.Host?.SetText(Id, "edIn", ""); } catch (Exception) { }
                    s_wantFocus = true;
                }
                return;
            }
            if (t.Length > s_draft.Length) NarkOSMod.Term.Cue("key");
            if (NarkOSMod.Term.Power == Power.Booting && t.Length > 0) NarkOSMod.Term.SkipBoot();   // any key during the POST: to the prompt
            s_draft = t;
            shell.SetInput(t);
            return;
        }
        string what = e.Action ?? "";
        if (what == "btnEnter" || e.Widget == "btnEnter")
        {
            if (NarkOSMod.Term.Power == Power.Booting) { NarkOSMod.Term.SkipBoot(); s_wantFocus = true; return; }
            string line = e.Widget == "edIn" && e.Text is not null ? e.Text : s_draft;
            shell.SetInput(line);
            shell.Enter();
            NarkOSMod.Term.Cue("enter");
            Entered++;
            s_draft = "";
            s_clear = true;
            try { PzaUi.Host?.SetText(Id, "edIn", ""); } catch (Exception) { }
            s_wantFocus = true;
            return;
        }
        if (what == "btnSkip" || e.Widget == "btnSkip") { NarkOSMod.Term.SkipBoot(); s_wantFocus = true; return; }   // the knob took the keyboard: give it back
        if (what == "btnPower" || e.Widget == "btnPower") { NarkOSMod.Term.PowerOff(); return; }
    }

    /// <summary>Give the text box the keyboard when the window opens or after Enter (Moonscript's terminal does the same).</summary>
    static void SyncFocus()
    {
        if (!s_wantFocus || PzaUi.Host is not { } host || !host.IsOpen(Id)) return;
        if (!NarkOSMod.Crt && host.GetTab(Id, "Tabs") != 0) { s_wantFocus = false; return; }
        if (host.Focus is { Screen: Id, Widget: "edIn" }) { s_wantFocus = false; return; }
        var frame = host.LastFrame.FirstOrDefault(f => f.Id == Id);
        var edit = frame?.Controls.FirstOrDefault(c => c.Name == "edIn" && c.Type == "EditBox" && c.Enabled);
        if (edit is null) return;
        try
        {
            if (!s_focusLooked)
            {
                s_focusLooked = true;
                s_focusEdit = AccessTools.Method(typeof(MyGuiScreenHost), "FocusEdit", [typeof(string), typeof(UiControl)]);
            }
            if (s_focusEdit is not null) s_focusEdit.Invoke(host, [Id, edit]);
            s_wantFocus = false;
        }
        catch (Exception) { s_wantFocus = false; }
    }
}
