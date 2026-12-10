// PZA's NarkOS: the terminal's text screen, game-free (the fuzz harness and the offline check compile it alone). Author: PZA. Licence: GPLv3 or later.
// A fixed grid of cells (code + ink). The CRT pass draws it from a packed uniform array (Pack): two cells a float, 10 bits a cell, so every value
// is an exact integer below 2^20 and survives a float32 uniform. Scrollback keeps the last MaxLines lines for the shell.
namespace PZA.NarkOS.Core;

/// <summary>How a cell is lit: Normal phosphor, Bright (headings, OK), Dim (hints), Inverse (dark on lit: the cursor block, bars).</summary>
public enum Ink : byte { Normal = 0, Bright = 1, Dim = 2, Inverse = 3 }

public sealed class Screen
{
    public const int Cols = 60, Rows = 25;
    public const int Cells = Cols * Rows;
    /// <summary>Floats the pack needs (two cells a float), and vec4s (uText's length in the shader).</summary>
    public const int PackedFloats = (Cells + 1) / 2, PackedVec4 = (PackedFloats + 3) / 4;
    public const int MaxLines = 400;

    readonly ushort[] _cell = new ushort[Cells];

    public Screen() => Clear();

    public static ushort Cell(int code, Ink ink) => (ushort)((Clamp(code) & 0xFF) | ((int)ink << 8));
    public static int CodeOf(ushort cell) => cell & 0xFF;
    public static Ink InkOf(ushort cell) => (Ink)((cell >> 8) & 3);

    /// <summary>A code the font draws: printable ASCII, the block and the shade; tabs become a space; anything else is '?'.</summary>
    public static int Clamp(int code)
    {
        if (code == '\t') return ' ';
        if (code >= Font.First && code <= Font.Last) return code;
        return '?';
    }

    public ushort this[int col, int row]
    {
        get => (uint)col < Cols && (uint)row < Rows ? _cell[row * Cols + col] : Cell(' ', Ink.Normal);
        set { if ((uint)col < Cols && (uint)row < Rows) _cell[row * Cols + col] = value; }
    }

    /// <summary>The picture over the top of the text (Picture.Left / Top in the text pixel grid), or none. Clear takes it away.</summary>
    public Picture? Picture { get; set; }

    /// <summary>A 16-shade 160 x 115 real-time framebuffer (rows 1..23), or none. Clear takes it away.</summary>
    public FrameBuffer? Frame { get; set; }

    /// <summary>An optional high-res RGBA8 framebuffer for Meitou PostTexture (rows 1..23), or none. Clear takes it away.</summary>
    public RgbaBuffer? RgbaFrame { get; set; }

    /// <summary>Live CCTV security camera feed mode (uPicOn.x = 4): draws uImage inside the curved CRT glass.</summary>
    public bool Cctv { get; set; }
    public int CctvGrade { get; set; }
    public float CctvStatic { get; set; }

    public void Clear()
    {
        var blank = Cell(' ', Ink.Normal);
        Array.Fill(_cell, blank);
        Picture = null;
        Frame = null;
        RgbaFrame = null;
        Cctv = false;
        CctvGrade = 0;
        CctvStatic = 0f;
    }

    /// <summary>Write text at a place; it is cut at the right edge (never wraps, never throws).</summary>
    public void Put(int col, int row, string? text, Ink ink = Ink.Normal)
    {
        if (text is null || (uint)row >= Rows) return;
        for (int i = 0; i < text.Length; i++)
        {
            int c = col + i;
            if (c >= Cols) break;
            if (c < 0) continue;
            _cell[row * Cols + c] = Cell(text[i], ink);
        }
    }

    /// <summary>Two cells a float: the low 10 bits the even cell, the next 10 the odd one. The last float of an odd count holds one cell.</summary>
    public void Pack(float[] into)
    {
        if (into.Length < PackedFloats) throw new ArgumentException($"needs {PackedFloats} floats", nameof(into));
        for (int i = 0; i < PackedFloats; i++)
        {
            int a = _cell[2 * i] & 0x3FF;
            int b = 2 * i + 1 < Cells ? _cell[2 * i + 1] & 0x3FF : 0;
            into[i] = a | (b << 10);
        }
    }

    /// <summary>The inverse of Pack for one cell (what the shader computes): for the check and the fuzz harness.</summary>
    public static ushort Unpack(float[] packed, int index)
    {
        int v = (int)packed[index >> 1];
        return (ushort)((index & 1) == 0 ? v & 0x3FF : (v >> 10) & 0x3FF);
    }

    /// <summary>The screen as plain text (the log's picture of it, the headless check's read-back).</summary>
    public string Text()
    {
        var sb = new System.Text.StringBuilder(Cells + Rows);
        for (int r = 0; r < Rows; r++)
        {
            for (int c = 0; c < Cols; c++)
            {
                int code = CodeOf(_cell[r * Cols + c]);
                sb.Append(code == Font.Block ? '#' : code == Font.Shade ? '%' : (char)code);
            }
            sb.Append('\n');
        }
        return sb.ToString();
    }
}

/// <summary>A line of output with its ink: the shell's scrollback.</summary>
public readonly record struct Line(string Text, Ink Ink);

/// <summary>The shell's scrollback: lines wrapped to the screen width, at most Screen.MaxLines kept.</summary>
public sealed class Scrollback
{
    readonly List<Line> _lines = [];
    public IReadOnlyList<Line> Lines => _lines;
    /// <summary>Lines scrolled up from the bottom (0 = live bottom).</summary>
    public int Offset { get; private set; }

    public void Add(string? text, Ink ink = Ink.Normal)
    {
        Offset = 0;
        text ??= "";
        foreach (var part in text.Replace("\r", "").Split('\n'))
        {
            if (part.Length == 0) { Push(new Line("", ink)); continue; }
            for (int i = 0; i < part.Length; i += Screen.Cols)
                Push(new Line(part.Substring(i, Math.Min(Screen.Cols, part.Length - i)), ink));
        }
    }

    void Push(Line l)
    {
        _lines.Add(l);
        if (_lines.Count > Screen.MaxLines) _lines.RemoveRange(0, _lines.Count - Screen.MaxLines);
    }

    public void Clear() { _lines.Clear(); Offset = 0; }

    /// <summary>Scroll up (+delta) or down (-delta) within the kept scrollback.</summary>
    public void Scroll(int delta, int visibleRows)
    {
        int max = Math.Max(0, _lines.Count - Math.Max(1, visibleRows));
        Offset = Math.Clamp(Offset + delta, 0, max);
    }

    public void ResetScroll() => Offset = 0;

    /// <summary>Draw the visible window of lines into the screen from row top.</summary>
    public void Draw(Screen s, int top, int rows)
    {
        int max = Math.Max(0, _lines.Count - Math.Max(1, rows));
        if (Offset > max) Offset = max;
        int first = Math.Max(0, _lines.Count - rows - Offset);
        for (int i = 0; i < rows; i++)
        {
            int k = first + i;
            if (k >= _lines.Count) break;
            s.Put(0, top + i, _lines[k].Text, _lines[k].Ink);
        }
    }
}
