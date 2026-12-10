// PZA's NarkOS: high-resolution RGBA8 framebuffer for Meitou's PostTexture API (0.27.1+, PR #2120), game-free.
// Author: PZA. Licence: GPLv3 or later.
// Allows native 320x200 full-color Doom, 320x230 true-color PSX 3D, and future 2D/tile games inside the curved CRT glass.
// Older Meitou builds without PostTexture seamlessly fall back to FrameBuffer (160x115 packed into uPic).
namespace PZA.NarkOS.Core;

public sealed class RgbaBuffer
{
    /// <summary>Set true at startup when running on Meitou 0.27.1+ with PostTexture support.</summary>
    public static bool Enabled;

    readonly byte[] _rgba;

    public int Width { get; }
    public int Height { get; }
    public int Serial { get; private set; }
    /// <summary>True = Color CRT (RGB aperture-grille shadow mask); false = high-res NarkOS phosphor monochrome.</summary>
    public bool ColorMode { get; set; } = true;

    public RgbaBuffer(int width, int height)
    {
        if (width < 1 || height < 1) throw new ArgumentOutOfRangeException(nameof(width));
        Width = width;
        Height = height;
        _rgba = new byte[width * height * 4];
    }

    public byte[] RawBytes => _rgba;
    public ReadOnlySpan<byte> Pixels => _rgba;

    public void Clear(byte r = 0, byte g = 0, byte b = 0, byte a = 255)
    {
        if (r == 0 && g == 0 && b == 0 && a == 255)
        {
            Array.Clear(_rgba);
            for (int i = 3; i < _rgba.Length; i += 4) _rgba[i] = 255;
            return;
        }
        for (int i = 0; i < _rgba.Length; i += 4)
        {
            _rgba[i] = r;
            _rgba[i + 1] = g;
            _rgba[i + 2] = b;
            _rgba[i + 3] = a;
        }
    }

    public void SetPixel(int x, int y, byte r, byte g, byte b, byte a = 255)
    {
        if ((uint)x >= (uint)Width || (uint)y >= (uint)Height) return;
        int o = (y * Width + x) * 4;
        _rgba[o] = r;
        _rgba[o + 1] = g;
        _rgba[o + 2] = b;
        _rgba[o + 3] = a;
    }

    /// <summary>Mark the RGBA buffer dirty so NarkOS uploads it to PostTexture on the next frame.</summary>
    public void Commit() => Serial++;
}
