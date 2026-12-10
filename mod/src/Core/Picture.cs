// PZA's NarkOS: pictures on the CRT, game-free. Author: PZA. Licence: GPLv3 or later.
// The user, 2026-12-05: "300 x 125, three tones" (block characters made Gemini's art mush at 120 x 50). A picture is 300 x 125 phosphor pixels,
// each Off, Dim or Lit, drawn by the CRT shader over the top of the text area (the text pixel grid, 6 x 10 a cell: 30 px in from the left,
// from row 1), so the scanlines, the glow and the curve fall on it as on the letters. The pass gets it as a uniform array: twelve pixels a float
// (2 bits each, 24 bits: an exact integer in a float32).
// File (.npic): "NPIC" 1 (version) width height (two bytes each, little end, 1..300 and 1..125), then the pixels row by row, four a byte, the first
// in the low bits. A smaller picture is centred. A file that breaks any rule is refused whole (Parse returns null, never throws).
namespace PZA.NarkOS.Core;

public enum Tone : byte { Off = 0, Dim = 1, Lit = 2 }

public sealed class Picture
{
    public const int Width = 300, Height = 125;
    /// <summary>Where it sits in the text pixel grid (Screen.Cols x 6 by Screen.Rows x 10): centred across, from the top of row 1.</summary>
    public const int Left = (Screen.Cols * 6 - Width) / 2, Top = 10;
    /// <summary>The text rows it covers (rows 1..13): the shell draws its output below.</summary>
    public const int FirstRow = 1, Rows = (Top + Height + 9) / 10 - FirstRow;
    public const int PerFloat = 12, PackedFloats = (Width * Height + PerFloat - 1) / PerFloat, PackedVec4 = (PackedFloats + 3) / 4;
    public const int MaxFileBytes = 9 + (Width * Height + 3) / 4;
    public const int MaxName = 24;

    readonly byte[] _px = new byte[Width * Height];

    public string Name { get; }

    public Picture(string name) => Name = name.Length > MaxName ? name[..MaxName] : name;

    public Tone this[int x, int y]
    {
        get => (uint)x < Width && (uint)y < Height ? (Tone)_px[y * Width + x] : Tone.Off;
        set { if ((uint)x < Width && (uint)y < Height) _px[y * Width + x] = (byte)((int)value is >= 0 and <= 2 ? value : Tone.Lit); }
    }

    /// <summary>Twelve pixels a float, pixel i of a float in bits 2i..2i+1: what the shader reads (uPic).</summary>
    public void Pack(float[] into)
    {
        if (into.Length < PackedFloats) throw new ArgumentException($"needs {PackedFloats} floats", nameof(into));
        for (int f = 0; f < PackedFloats; f++)
        {
            int bits = 0;
            for (int j = 0; j < PerFloat; j++)
            {
                int i = f * PerFloat + j;
                if (i < _px.Length) bits |= (_px[i] & 3) << (2 * j);
            }
            into[f] = bits;
        }
    }

    /// <summary>The shader's read of one pixel from the pack (the check and the fuzz harness hold Pack to it).</summary>
    public static Tone Unpack(float[] packed, int x, int y)
    {
        if ((uint)x >= Width || (uint)y >= Height) return Tone.Off;
        int i = y * Width + x;
        int bits = (int)(packed[i / PerFloat] + 0.25f);   // + 0.5 rounds an odd value near 2^24 up (the fuzz found it)
        int t = (bits >> (2 * (i % PerFloat))) & 3;
        return t == 3 ? Tone.Lit : (Tone)t;
    }

    /// <summary>A .npic file, or null when it breaks a rule (magic, version, size, length). Never throws.</summary>
    public static Picture? Parse(string name, ReadOnlySpan<byte> file)
    {
        if (file.Length < 9 || file.Length > MaxFileBytes) return null;
        if (file[0] != 'N' || file[1] != 'P' || file[2] != 'I' || file[3] != 'C' || file[4] != 1) return null;
        int w = file[5] | file[6] << 8, h = file[7] | file[8] << 8;
        if (w < 1 || w > Width || h < 1 || h > Height) return null;
        if (file.Length != 9 + (w * h + 3) / 4) return null;
        var p = new Picture(name);
        int ox = (Width - w) / 2, oy = (Height - h) / 2;
        for (int i = 0; i < w * h; i++)
        {
            int t = (file[9 + i / 4] >> (2 * (i % 4))) & 3;
            p[ox + i % w, oy + i / w] = t == 3 ? Tone.Lit : (Tone)t;
        }
        return p;
    }

    /// <summary>The file for this picture (full size), as Parse reads it.</summary>
    public byte[] ToFile()
    {
        var b = new byte[9 + (Width * Height + 3) / 4];
        b[0] = (byte)'N'; b[1] = (byte)'P'; b[2] = (byte)'I'; b[3] = (byte)'C'; b[4] = 1;
        b[5] = Width & 0xFF; b[6] = Width >> 8; b[7] = Height & 0xFF; b[8] = Height >> 8;
        for (int i = 0; i < _px.Length; i++) b[9 + i / 4] |= (byte)((_px[i] & 3) << (2 * (i % 4)));
        return b;
    }

    /// <summary>Lit and dim pixel counts (the log and the check).</summary>
    public (int Lit, int Dim) Count()
    {
        int lit = 0, dim = 0;
        foreach (byte v in _px) { if (v == 2) lit++; else if (v == 1) dim++; }
        return (lit, dim);
    }
}
