// PZA's NarkOS: 16-shade phosphor framebuffer for real-time 3D/2D programs, game-free. Author: PZA. Licence: GPLv3 or later.
// 160 x 115 pixels, 4 bits per pixel (16 phosphor shades 0..15), drawn at 2x (320 x 230) in the 360 x 250 text pixel grid between row 0
// (status bar) and row 24 (HUD / prompt). Packs 6 pixels per float (24 bits: exact integer in float32) into 767 vec4s, reusing uPic[782]
// in CrtShader with zero extra passes or uniforms. Also exposes raw 0..255 shade bytes for future PostTexture (R8) upgrade.
namespace PZA.NarkOS.Core;

public sealed class FrameBuffer
{
    public const int Width = 160, Height = 115;
    public const int Pixels = Width * Height;
    public const int Scale = 2;
    public const int Left = (Screen.Cols * 6 - Width * Scale) / 2;   // 20
    public const int Top = 10;                                       // row 1
    public const int PerFloat = 6;
    public const int PackedFloats = (Pixels + PerFloat - 1) / PerFloat;   // 3067
    public const int PackedVec4 = (PackedFloats + 3) / 4;                 // 767 (<= Picture.PackedVec4 = 782)

    readonly byte[] _shade = new byte[Pixels];   // 0..15 (monochrome shade or 16-color palette index)
    public int Serial { get; private set; }
    /// <summary>True = 16-color Kenshi-PSX Color CRT mode (RGB shadow mask); false = 16-shade NarkOS phosphor monochrome.</summary>
    public bool ColorMode { get; set; } = true;

    /// <summary>Direct read-only view of the 0..15 shade buffer (row-major, top-down).</summary>
    public ReadOnlySpan<byte> Shades => _shade;

    public byte this[int x, int y]
    {
        get => (uint)x < Width && (uint)y < Height ? _shade[y * Width + x] : (byte)0;
        set { if ((uint)x < Width && (uint)y < Height) _shade[y * Width + x] = (byte)(value > 15 ? 15 : value); }
    }

    public void Clear(byte shade = 0)
    {
        Array.Fill(_shade, shade > 15 ? (byte)15 : shade);
    }

    /// <summary>Mark the buffer changed so the CRT pass re-uploads uPic on this frame.</summary>
    public void Commit() => Serial++;

    /// <summary>Six 4-bit pixels per float (pixel j in bits 4j..4j+3): matches CrtShader's fbPixel.</summary>
    public void Pack(float[] into)
    {
        if (into.Length < PackedFloats) throw new ArgumentException($"needs {PackedFloats} floats", nameof(into));
        for (int f = 0; f < PackedFloats; f++)
        {
            int bits = 0;
            int baseIdx = f * PerFloat;
            for (int j = 0; j < PerFloat; j++)
            {
                int i = baseIdx + j;
                if (i < Pixels) bits |= (_shade[i] & 0xF) << (4 * j);
            }
            into[f] = bits;
        }
    }

    /// <summary>Inverse of Pack for one pixel (used by the offline check and fuzz harness).</summary>
    public static byte Unpack(float[] packed, int x, int y)
    {
        if ((uint)x >= Width || (uint)y >= Height) return 0;
        int i = y * Width + x;
        int bits = (int)(packed[i / PerFloat] + 0.25f);
        return (byte)((bits >> (4 * (i % PerFloat))) & 0xF);
    }

    /// <summary>Expand 0..15 shades to 0..255 R8 bytes (for future PostTexture or offline PNG previews).</summary>
    public void CopyToR8(Span<byte> dst)
    {
        if (dst.Length < Pixels) throw new ArgumentException($"needs {Pixels} bytes", nameof(dst));
        for (int i = 0; i < Pixels; i++) dst[i] = (byte)(_shade[i] * 17);
    }
}
