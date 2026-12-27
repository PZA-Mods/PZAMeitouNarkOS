// PZA's NarkOS. Author: PZA. Licence: GPLv3 or later.
// The terminal's frame: a picture (ui/bezel-narkos.png, made by the user with Gemini, its painted checkerboard cut out by tools/art/cut_checker.py)
// laid over the CRT pass as a native click-through UiNodeKind.Image on UiSlots.Overlay. Meitou draws its interface after every post pass, so the
// frame sits on top of the shader's own plainer bezel and the glass shows through its hole. Placed in screen pixels so the hole matches the tube's
// glass (NarkOSMod.Place) at every screen size and UI scale.
using Meitou.Game.Ui;

namespace PZA.NarkOS.Meitou;

public static class BezelPanel
{
    public const string Id = "pza.narkos.bezel";
    public const string File = "ui/bezel-narkos.png";
    // the picture's size and its glass hole (measured from the alpha: x 209..990, y 147..732 of 1200 x 896)
    const float ImgW = 1200, ImgH = 896, HoleX = 599.5f, HoleY = 439.5f, HoleH = 585f;

    static string s_path = "";
    public static bool Ready { get; private set; }
    public static bool Visible { get; private set; }

    public static void Setup(string folder)
    {
        s_path = Path.Combine(folder, File);
        Ready = System.IO.File.Exists(s_path);
        if (!Ready) NarkOSMod.Log($"no {File}: the shader's own frame stays");
    }

    public static void Show(bool on) => Visible = on;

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

    /// <summary>The native UiNodeKind.Image for the bezel when ready and visible; null otherwise.</summary>
    public static UiNode? BuildNode(float vw, float vh)
    {
        if (!Ready || !Visible || vw < 2 || vh < 2) return null;
        var (x, y, w, h) = Rect(vw, vh);
        return new UiNode(Id, UiNodeKind.Image)
        {
            Image = s_path,
            Pickable = false,
            Placement = new UiPlacement(w * vw, h * vh, x * vw, y * vh),
        };
    }
}
