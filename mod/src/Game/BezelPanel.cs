// PZA's NarkOS. Author: PZA. Licence: GPLv3 or later.
// The terminal's frame: a picture (ui/bezel-narkos.png, made by the user with Gemini, its painted checkerboard cut out by tools/art/cut_checker.py)
// laid over the CRT pass as a click-through HUD panel. Meitou draws its interface after every post pass, so the frame sits on top of the
// shader's own plainer bezel and the glass shows through its hole. Placed so the hole matches the tube's glass (NarkOSMod.Place) exactly.
using Meitou.Data.Ui;
using Meitou.Game.Ui;
using PZA.MeitouUi;

namespace PZA.NarkOS.Meitou;

public static class BezelPanel
{
    public const string Id = "pza.narkos.bezel";
    public const string File = "ui/bezel-narkos.png";
    // the picture's size and its glass hole (measured from the alpha: x 209..990, y 147..732 of 1200 x 896)
    const float ImgW = 1200, ImgH = 896, HoleX = 599.5f, HoleY = 439.5f, HoleH = 585f;

    static PzaWindow? s_window;
    static string s_path = "";
    public static bool Ready { get; private set; }

    public static void Setup(string folder)
    {
        s_path = Path.Combine(folder, File);
        Ready = System.IO.File.Exists(s_path);
        if (!Ready) { NarkOSMod.Log($"no {File}: the shader's own frame stays"); return; }
        s_window = new PzaWindow(Id, () => "<MyGUI type=\"Layout\"><Widget type=\"Widget\" skin=\"PanelEmpty\" position_real=\"0 0 1 1\" layer=\"Back\" name=\"Root\">"
            + "<Property key=\"NeedMouse\" value=\"false\"/>"
            + "<Widget type=\"ImageBox\" skin=\"ImageBox\" position_real=\"0 0 0.01 0.01\" name=\"Frame\"><Property key=\"NeedMouse\" value=\"false\"/></Widget>"
            + "</Widget></MyGUI>") { Panel = true, Bind = Bind };
        PzaUi.Add(s_window);
    }

    public static void Show(bool on)
    {
        if (s_window is null) return;
        if (on && !s_window.IsOpen) s_window.Open();
        else if (!on && s_window.IsOpen) s_window.Close();
    }

    /// <summary>The frame's place as fractions of the screen (x, y from the top-left, w, h) for a screen of that size (public for the check).</summary>
    public static (float X, float Y, float W, float H) Rect(float width, float height)
    {
        var p = NarkOSMod.Place;
        float glassPx = 2f * p.Z * height;               // the glass's height in pixels
        float s = glassPx / HoleH;                        // picture pixels to screen pixels
        float cx = p.X * width, cy = (1f - p.Y) * height; // the glass's centre, from the top
        return ((cx - HoleX * s) / width, (cy - HoleY * s) / height, ImgW * s / width, ImgH * s / height);
    }

    /// <summary>A point of the picture (its own pixels, e.g. a knob) on the screen, in screen pixels.</summary>
    public static System.Numerics.Vector2 ImagePoint(float px, float py, float width, float height)
    {
        var (x, y, w, h) = Rect(width, height);
        return new(x * width + px / ImgW * w * width, y * height + py / ImgH * h * height);
    }

    static void Bind(UiBindings b)
    {
        var vp = PzaUi.Host?.LastFrame.FirstOrDefault(f => f.Id == Id)?.Controls.FirstOrDefault(c => c.Name == "Root")?.Bounds;
        float vw = vp is { Width: > 1 } r ? r.Width : PzaUi.Width, vh = vp is { Height: > 1 } r2 ? r2.Height : PzaUi.Height;
        var (x, y, w, h) = Rect(vw, vh);
        PzaWindow.Props(b, "Frame", ("ImageTexture", "file:" + s_path));
        b.Positions["Frame"] = new UiRect(x * vw, y * vh, w * vw, h * vh);
    }
}
