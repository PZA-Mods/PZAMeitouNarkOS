// PZA's NarkOS. Author: PZA. Licence: GPLv3 or later.
// Native Meitou UI (IUiExtension on UiSlots.Overlay):
//   - CRT mode: the bezel picture (BezelPanel), an invisible UiNodeKind.TextBox (Opacity 0) over the glass that holds the keyboard while
//     switched on (so typing, Enter via UiEventKind.Submit, and WASD's on-screen keyboard land straight on the CRT prompt, while game keys and
//     WASD stand down), plus invisible SKIP (knob) and POWER (LED) buttons with tooltips.
//   - Flat-screen mode (a Meitou without post passes): a native draggable text window with a '?' help page, remembered place, and screen scaling.
//   - Draggable NARKOS button (hidden on the title screen and with F7, opacity adjustable by mouse wheel, place remembered in ButtonX/ButtonY).
using System.Numerics;
using Meitou.Data.Ui;
using Meitou.Game.Ui;
using PZA.NarkOS.Core;

namespace PZA.NarkOS.Meitou;

public static class KeysWindow
{
    public const string Id = "pza.narkos.keys";
    public const string EditId = "pza.narkos.edin";
    public const string SkipId = "pza.narkos.skip";
    public const string PowerId = "pza.narkos.power";
    public const string ButtonId = "pza.narkos.btn";

    /// <summary>The native UI extension registered with ModContext.AddUi (public for the offline check).</summary>
    public static IUiExtension Extension { get; } = new NarkOSUi();

    /// <summary>The screen to show as text rows (a Meitou without post passes), or null on the CRT.</summary>
    public static Screen? FlatText { get; set; }

    public static bool IsOpen { get; private set; }
    public static long Entered;

    /// <summary>The glass as last laid out (screen pixels): where a click lands (MouseOnCrt).</summary>
    public static UiRect Glass { get; private set; }

    /// <summary>The NARKOS button's last laid-out bounds (screen pixels, public for the offline check).</summary>
    public static UiRect? ButtonRect { get; private set; }

    static string s_draft = "";
    // One-shot focus pulse for UiNode.Focus (MyGuiScreenHost.TakeFocusRequest is edge-triggered on FocusRequest):
    // 0 = idle (Focus=false), 1 = emit Focus=true this build then 0, 2 = emit Focus=false this build (cooldown) then 1.
    static int s_focusPulse;
    static bool s_focusEmittedLast;
    static bool s_flatHelp;

    // Draggable NARKOS button state
    static float s_btnOpacity = 1f;
    static bool s_btnDragging, s_btnMoved;
    static Vector2 s_btnGrab, s_btnPressAt;
    static Vector2? s_btnDragPos;
    static UiRect s_lastVp = new(0, 0, 1920, 1080);

    // Draggable flat-screen window state
    static bool s_flatDragging;
    static Vector2 s_flatGrab;
    static Vector2? s_flatDragPos;
    static UiRect s_flatRect;

    public static void Open()
    {
        IsOpen = true;
        s_draft = "";   // a line typed before the last switch-off must not come back glued to the next one ('helphelp')
        WantFocus();
    }

    public static void Close()
    {
        IsOpen = false;
        s_focusPulse = 0;
        s_focusEmittedLast = false;
        s_flatHelp = false;
        s_flatDragging = false;
        s_flatDragPos = null;
    }

    /// <summary>Let the box have the keyboard (the terminal switched on, a line run, or a click on the glass).</summary>
    public static void WantFocus() => s_focusPulse = s_focusEmittedLast ? 2 : 1;

    /// <summary>The tube's glass in screen pixels (NarkOSMod.Place: centre from the bottom, half height, aspect).</summary>
    public static UiRect GlassRect(float vw, float vh)
    {
        var p = NarkOSMod.Place;
        float h = 2f * p.Z * vh, w = h * p.W;
        return new UiRect(p.X * vw - w / 2, (1f - p.Y) * vh - h / 2, w, h);
    }

    /// <summary>Layout scale from the screen height: 1080p = 1, steps of 0.25, 1 to 3 (PZA UI rules 7).</summary>
    public static float Scale(float height) => Math.Clamp(MathF.Round(height / 1080f * 4f) / 4f, 1f, 3f);

    static Vector2 PlaceClamped(UiRect vp, Vector2 frac, Vector2 size, Vector2? drag)
    {
        float x = drag?.X ?? vp.Width * Math.Clamp(frac.X, 0f, 1f);
        float y = drag?.Y ?? vp.Height * Math.Clamp(frac.Y, 0f, 1f);
        return new(MathF.Round(Math.Clamp(x, 0f, Math.Max(0f, vp.Width - size.X))),
                   MathF.Round(Math.Clamp(y, 0f, Math.Max(0f, vp.Height - size.Y))));
    }

    static void SubmitLine(string line)
    {
        if (NarkOSMod.Term is null) return;
        if (NarkOSMod.Term.Power == Power.Booting)
        {
            NarkOSMod.Term.SkipBoot();
            s_draft = "";
            WantFocus();
            return;
        }
        var shell = NarkOSMod.Term.Shell;
        shell.SetInput(line);
        shell.Enter();
        NarkOSMod.Term.Cue("enter");
        Entered++;
        s_draft = "";
        WantFocus();
    }

    static void OnEditAction(UiActionContext ctx)
    {
        if (NarkOSMod.Term is null) return;
        if (ctx.Kind == UiEventKind.Wheel)
        {
            if (NarkOSMod.Term.Power == Power.On && ctx.Wheel != 0)
            {
                int delta = (int)MathF.Round(ctx.Wheel * 3f);
                if (delta != 0) NarkOSMod.Term.Shell.Scroll(delta);
            }
            return;
        }
        if (ctx.Kind == UiEventKind.Submit)
        {
            SubmitLine(ctx.Text ?? s_draft);
            return;
        }
        if (ctx.Kind == UiEventKind.Text)
        {
            var shell = NarkOSMod.Term.Shell;
            string t = ctx.Text ?? "";
            if (shell.ActiveSession is IRealtimeSession)
            {
                if (t.Length > 0)
                {
                    foreach (char ch in t) shell.RealtimeKey(ch);
                    s_draft = "";
                    WantFocus();
                }
                return;
            }
            if (t.Length > s_draft.Length) NarkOSMod.Term.Cue("key");
            if (NarkOSMod.Term.Power == Power.Booting && t.Length > 0) NarkOSMod.Term.SkipBoot();   // any key during the POST: to the prompt
            s_draft = t;
            shell.SetInput(t);
        }
    }

    static void OnSkip()
    {
        if (NarkOSMod.Term is null) return;
        NarkOSMod.Term.SkipBoot();
        WantFocus();
    }

    static void OnPower() => NarkOSMod.Term?.PowerOff();

    static void OnButtonAction(UiActionContext ctx)
    {
        switch (ctx.Kind)
        {
            case UiEventKind.Press:
                if (ButtonRect is { } r)
                {
                    s_btnDragging = true;
                    s_btnMoved = false;
                    s_btnPressAt = ctx.Position;
                    s_btnGrab = ctx.Position - new Vector2(r.X, r.Y);
                }
                break;
            case UiEventKind.Drag:
                if (!s_btnDragging) return;
                if (!s_btnMoved && Vector2.Distance(ctx.Position, s_btnPressAt) > 4f) s_btnMoved = true;
                if (s_btnMoved) s_btnDragPos = ctx.Position - s_btnGrab;
                break;
            case UiEventKind.Release:
                if (!s_btnDragging) return;
                s_btnDragging = false;
                if (!s_btnMoved)
                {
                    s_btnDragPos = null;
                    NarkOSMod.Toggle();
                    return;
                }
                if (s_btnDragPos is { } raw && s_lastVp.Width > 0 && s_lastVp.Height > 0 && ButtonRect is { } br)
                {
                    var p = new Vector2(
                        Math.Clamp(raw.X, 0f, Math.Max(0f, s_lastVp.Width - br.Width)),
                        Math.Clamp(raw.Y, 0f, Math.Max(0f, s_lastVp.Height - br.Height)));
                    NarkOSMod.Set(nameof(NarkSettings.ButtonX), Math.Round((double)(p.X / s_lastVp.Width), 3));
                    NarkOSMod.Set(nameof(NarkSettings.ButtonY), Math.Round((double)(p.Y / s_lastVp.Height), 3));
                }
                s_btnMoved = false;
                s_btnDragPos = null;
                break;
            case UiEventKind.Wheel:
                if (ctx.Wheel != 0)
                    s_btnOpacity = Math.Clamp(MathF.Round((s_btnOpacity + (ctx.Wheel > 0 ? 0.1f : -0.1f)) / 0.05f) * 0.05f, 0.35f, 1f);
                break;
        }
    }

    static void OnFlatDrag(UiActionContext ctx)
    {
        switch (ctx.Kind)
        {
            case UiEventKind.Press:
                s_flatDragging = true;
                s_flatGrab = ctx.Position - new Vector2(s_flatRect.X, s_flatRect.Y);
                break;
            case UiEventKind.Drag:
                if (s_flatDragging) s_flatDragPos = ctx.Position - s_flatGrab;
                break;
            case UiEventKind.Release:
                if (!s_flatDragging) return;
                s_flatDragging = false;
                if (s_flatDragPos is { } raw && s_lastVp.Width > 0 && s_lastVp.Height > 0)
                {
                    var p = new Vector2(
                        Math.Clamp(raw.X, 0f, Math.Max(0f, s_lastVp.Width - s_flatRect.Width)),
                        Math.Clamp(raw.Y, 0f, Math.Max(0f, s_lastVp.Height - s_flatRect.Height)));
                    NarkOSMod.Set(nameof(NarkSettings.KeysX), Math.Round((double)(p.X / s_lastVp.Width), 3));
                    NarkOSMod.Set(nameof(NarkSettings.KeysY), Math.Round((double)(p.Y / s_lastVp.Height), 3));
                }
                s_flatDragPos = null;
                break;
        }
    }

    static List<string> WrapLines(string text, int maxChars)
    {
        var lines = new List<string>();
        maxChars = Math.Max(20, maxChars);
        foreach (var para in text.Split('\n'))
        {
            if (para.Length == 0) { lines.Add(""); continue; }
            int i = 0;
            while (i < para.Length)
            {
                int len = Math.Min(maxChars, para.Length - i);
                if (i + len < para.Length)
                {
                    int sp = para.LastIndexOf(' ', i + len, len);
                    if (sp > i) len = sp - i;
                }
                lines.Add(para.Substring(i, len).TrimEnd());
                i += len;
                while (i < para.Length && para[i] == ' ') i++;
            }
        }
        return lines;
    }

    sealed class NarkOSUi : IUiExtension
    {
        public string Id => "pza-narkos-ui";

        string _sBtn = "", _sPanel = "", _sEdge = "", _sTitle = "", _sTitleText = "", _sRow = "", _sHelp = "", _sKey = "", _sEdit = "";
        string _aEdit = "", _aSkip = "", _aPower = "", _aEnter = "", _aHelp = "", _aBtn = "", _aFlatDrag = "";

        public void Register(UiRegistration r)
        {
            var ink = new Vector4(0.92f, 0.92f, 0.88f, 1f);
            var green = new Vector4(0.486f, 1f, 0.604f, 1f);
            _sBtn = r.RegisterStyle("btn", new UiStyle
            {
                TextAlign = "Center",
                Background = new Vector4(0.16f, 0.15f, 0.13f, 0.90f),
                Hover = new Vector4(0.24f, 0.22f, 0.18f, 0.95f),
                Text = ink,
                TextPadding = new UiInsets(4, 2, 4, 2),
            });
            _sPanel = r.RegisterStyle("panel", new UiStyle { Background = new Vector4(0.08f, 0.08f, 0.07f, 0.94f) });
            _sEdge = r.RegisterStyle("edge", new UiStyle { Background = new Vector4(0.42f, 0.37f, 0.29f, 1f) });
            _sTitle = r.RegisterStyle("title", new UiStyle { Background = new Vector4(0.20f, 0.17f, 0.14f, 1f) });
            _sTitleText = r.RegisterStyle("titleText", new UiStyle { Text = ink, TextPadding = new UiInsets(10, 0, 10, 0), TextScale = 0.95f });
            _sRow = r.RegisterStyle("row", new UiStyle { Text = green, TextPadding = new UiInsets(6, 0, 6, 0), TextScale = 0.85f });
            _sHelp = r.RegisterStyle("help", new UiStyle { Text = ink, TextPadding = new UiInsets(8, 0, 8, 0), TextScale = 0.85f });
            _sKey = r.RegisterStyle("key", new UiStyle
            {
                Background = new Vector4(0.23f, 0.20f, 0.16f, 1f),
                Hover = new Vector4(0.31f, 0.27f, 0.22f, 1f),
                Text = ink,
                TextAlign = "Center",
                TextScale = 0.86f,
            });
            _sEdit = r.RegisterStyle("edit", new UiStyle
            {
                Background = new Vector4(0.12f, 0.12f, 0.10f, 1f),
                Text = green,
                TextPadding = new UiInsets(6, 2, 6, 2),
                TextScale = 0.9f,
            });

            _aEdit = r.RegisterAction("edit", OnEditAction);
            _aSkip = r.RegisterAction("skip", _ => OnSkip());
            _aPower = r.RegisterAction("power", _ => OnPower());
            _aEnter = r.RegisterAction("enter", _ => SubmitLine(s_draft));
            _aHelp = r.RegisterAction("help", _ => s_flatHelp = !s_flatHelp);
            _aBtn = r.RegisterAction("btn", OnButtonAction);
            _aFlatDrag = r.RegisterAction("flatdrag", OnFlatDrag);

            string control = r.RegisterControl("overlay", BuildOverlay);
            r.Contribute(UiSlots.Overlay, c => c.CreateControl(control));
        }

        UiNode BuildOverlay(UiFrameContext c)
        {
            s_lastVp = c.Viewport;
            var root = new UiNode(Id + ".root") { Placement = UiPlacement.Fill, Pickable = false };
            ButtonRect = null;

            if (!HostAccess.InGame) return new UiNode(Id + ".root") { Visible = false };

            float vw = c.Viewport.Width, vh = c.Viewport.Height;
            float k = Scale(vh);

            if (IsOpen && NarkOSMod.Term is not null)
            {
                bool emitFocus = false;
                if (s_focusPulse == 2) { s_focusPulse = 1; emitFocus = false; }
                else if (s_focusPulse == 1) { s_focusPulse = 0; emitFocus = true; }
                s_focusEmittedLast = emitFocus;

                if (NarkOSMod.Crt)
                {
                    if (BezelPanel.BuildNode(vw, vh) is { } bezel) root.Children.Add(bezel);
                    var g = GlassRect(vw, vh);
                    Glass = g;
                    root.Children.Add(new UiNode(EditId, UiNodeKind.TextBox)
                    {
                        Placement = new UiPlacement(MathF.Max(1f, g.Width), MathF.Max(1f, g.Height), g.X, g.Y),
                        Text = s_draft,
                        MaxLength = Shell.MaxInput,
                        Opacity = 0f,
                        Pickable = true,
                        Enabled = true,
                        Focus = emitFocus,
                        Animated = s_focusPulse != 0,
                        Action = _aEdit,
                        Pointer = UiPointerEvents.Wheel,
                    });
                    float knob = MathF.Max(12f, g.Height * 0.08f);
                    var skip = BezelPanel.ImagePoint(748, 800, vw, vh);
                    var power = BezelPanel.ImagePoint(920, 800, vw, vh);
                    root.Children.Add(new UiNode(SkipId, UiNodeKind.Button)
                    {
                        Placement = new UiPlacement(knob, knob, skip.X - knob / 2, skip.Y - knob / 2),
                        Opacity = 0f,
                        Action = _aSkip,
                        Tooltip = Strings.T("keys.skip.tip"),
                    });
                    root.Children.Add(new UiNode(PowerId, UiNodeKind.Button)
                    {
                        Placement = new UiPlacement(knob, knob, power.X - knob / 2, power.Y - knob / 2),
                        Opacity = 0f,
                        Action = _aPower,
                        Tooltip = Strings.T("keys.power.tip"),
                    });
                }
                else
                {
                    BuildFlatWindow(root, vw, vh, k, emitFocus);
                }
            }
            else
            {
                s_focusPulse = 0;
                s_focusEmittedLast = false;
            }

            if (NarkOSMod.Settings.Button)
            {
                float w = MathF.Round(150f * k), h = MathF.Round(30f * k);
                var at = PlaceClamped(c.Viewport, new Vector2((float)NarkOSMod.Settings.ButtonX, (float)NarkOSMod.Settings.ButtonY), new Vector2(w, h), s_btnDragPos);
                string caption = Strings.T(NarkOSMod.Settings.Build == Build.OkranOS
                    ? (NarkOSMod.Term?.Power is null or Power.Off ? "tiny.okran.off" : "tiny.okran.on")
                    : (NarkOSMod.Term?.Power is null or Power.Off ? "tiny.off" : "tiny.on"));
                root.Children.Add(new UiNode(ButtonId, UiNodeKind.Button)
                {
                    Style = _sBtn,
                    Text = caption,
                    Opacity = s_btnOpacity,
                    Placement = new UiPlacement(w, h, at.X, at.Y),
                    Action = _aBtn,
                    Pointer = UiPointerEvents.Drag | UiPointerEvents.Release | UiPointerEvents.Wheel,
                    Tooltip = Strings.T("tiny.tip"),
                });
                ButtonRect = new UiRect(at.X, at.Y, w, h);
            }

            return root;
        }

        void BuildFlatWindow(UiNode root, float vw, float vh, float k, bool emitFocus)
        {
            float w = MathF.Round(Math.Min(vw - 20f, 760f * k));
            float h = MathF.Round(Math.Min(vh - 20f, 640f * k));
            float defX = (float)Math.Clamp(NarkOSMod.Settings.KeysX, 0, 1);
            float defY = (float)Math.Clamp(NarkOSMod.Settings.KeysY < 0 ? 0.08 : NarkOSMod.Settings.KeysY, 0, 1);
            var at = PlaceClamped(new UiRect(0, 0, vw, vh), new Vector2(defX, defY), new Vector2(w, h), s_flatDragPos);
            s_flatRect = new UiRect(at.X, at.Y, w, h);

            root.Children.Add(new UiNode(KeysWindow.Id + ".edge", UiNodeKind.Panel)
            {
                Style = _sEdge,
                Placement = new UiPlacement(w + 2, h + 2, at.X - 1, at.Y - 1),
                Pickable = true,
            });
            var win = new UiNode(KeysWindow.Id + ".win", UiNodeKind.Panel)
            {
                Style = _sPanel,
                Placement = new UiPlacement(w, h, at.X, at.Y),
                Pickable = true,
            };
            root.Children.Add(win);

            float titleH = MathF.Round(28f * k);
            float btnSmall = MathF.Round(26f * k);
            win.Children.Add(new UiNode(KeysWindow.Id + ".title", UiNodeKind.Panel)
            {
                Style = _sTitle,
                Placement = new UiPlacement(w - btnSmall * 2 - 4, titleH, 0, 0),
                Action = _aFlatDrag,
                Pointer = UiPointerEvents.Drag | UiPointerEvents.Release,
                Pickable = true,
            });
            win.Children.Add(new UiNode(KeysWindow.Id + ".titleText", UiNodeKind.Label)
            {
                Style = _sTitleText,
                Text = Strings.T("keys.title"),
                Placement = new UiPlacement(w - btnSmall * 2 - 4, titleH, 0, 0),
            });
            win.Children.Add(new UiNode(KeysWindow.Id + ".helpBtn", UiNodeKind.Button)
            {
                Style = _sKey,
                Text = s_flatHelp ? "<" : "?",
                Placement = new UiPlacement(btnSmall, titleH, w - btnSmall * 2 - 2, 0),
                Action = _aHelp,
                Tooltip = Strings.T("keys.help"),
            });
            win.Children.Add(new UiNode(KeysWindow.Id + ".closeBtn", UiNodeKind.Button)
            {
                Style = _sKey,
                Text = "X",
                Placement = new UiPlacement(btnSmall, titleH, w - btnSmall, 0),
                Action = _aPower,
                Tooltip = Strings.T("keys.power.tip"),
            });

            float pad = MathF.Round(8f * k);
            float footerH = MathF.Round(34f * k);
            float bodyY = titleH + pad;
            float bodyH = MathF.Max(40f, h - bodyY - footerH - pad * 2);

            if (s_flatHelp)
            {
                var scroll = new UiNode(KeysWindow.Id + ".helpScroll", UiNodeKind.ScrollView)
                {
                    Placement = new UiPlacement(w - pad * 2, bodyH, pad, bodyY),
                    Flow = UiFlow.Column,
                    Gap = 2f,
                    ScrollStep = 24f * k,
                };
                int cols = Math.Max(36, (int)((w - pad * 2 - 24f) / (8f * k)));
                var wrapped = WrapLines(Strings.T("help.text"), cols);
                float lh = MathF.Round(18f * k);
                for (int i = 0; i < wrapped.Count; i++)
                {
                    scroll.Children.Add(new UiNode($"{KeysWindow.Id}.hl{i}", UiNodeKind.Label)
                    {
                        Style = _sHelp,
                        Text = wrapped[i].Length > 0 ? wrapped[i] : " ",
                        Placement = new UiPlacement(w - pad * 2 - 20f, lh),
                    });
                }
                win.Children.Add(scroll);
            }
            else
            {
                var lines = (FlatText?.Text() ?? "").Split('\n');
                float rowH = bodyH / Screen.Rows;
                for (int i = 0; i < Screen.Rows; i++)
                {
                    string txt = i < lines.Length && lines[i].TrimEnd().Length > 0 ? lines[i].TrimEnd() : " ";
                    win.Children.Add(new UiNode($"{KeysWindow.Id}.r{i}", UiNodeKind.Label)
                    {
                        Style = _sRow,
                        Text = txt,
                        Placement = new UiPlacement(w - pad * 2, rowH, pad, bodyY + i * rowH),
                    });
                }
            }

            float fy = h - footerH - pad;
            float bw = MathF.Round(76f * k), gap = MathF.Round(6f * k);
            float editW = MathF.Max(60f, w - pad * 2 - bw * 3 - gap * 3);
            win.Children.Add(new UiNode(EditId, UiNodeKind.TextBox)
            {
                Style = _sEdit,
                Placement = new UiPlacement(editW, footerH, pad, fy),
                Text = s_draft,
                MaxLength = Shell.MaxInput,
                Focus = !s_flatHelp && emitFocus,
                Animated = s_focusPulse != 0,
                Action = _aEdit,
                Pointer = UiPointerEvents.Wheel,
            });
            float bx = pad + editW + gap;
            win.Children.Add(new UiNode(KeysWindow.Id + ".enter", UiNodeKind.Button)
            {
                Style = _sKey,
                Text = Strings.T("keys.enter"),
                Placement = new UiPlacement(bw, footerH, bx, fy),
                Action = _aEnter,
                Tooltip = Strings.T("keys.enter.tip"),
            });
            bx += bw + gap;
            win.Children.Add(new UiNode(SkipId, UiNodeKind.Button)
            {
                Style = _sKey,
                Text = Strings.T("keys.skip"),
                Placement = new UiPlacement(bw, footerH, bx, fy),
                Action = _aSkip,
                Tooltip = Strings.T("keys.skip.tip"),
            });
            bx += bw + gap;
            win.Children.Add(new UiNode(PowerId, UiNodeKind.Button)
            {
                Style = _sKey,
                Text = Strings.T("keys.power"),
                Placement = new UiPlacement(bw, footerH, bx, fy),
                Action = _aPower,
                Tooltip = Strings.T("keys.power.tip"),
            });
        }
    }
}
