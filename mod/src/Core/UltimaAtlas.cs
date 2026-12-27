// PZA's NarkOS: zero-dependency PNG sprite atlas loader + 320x230 RGBA8 pixel renderer for 'ultima' (Cat-Lon Is Coming).
// Author: PZA. Licence: GPLv3 or later. Game-free: compiles cleanly in offline checks and fuzz harnesses.
using System.IO.Compression;

namespace PZA.NarkOS.Core;

public sealed class SpriteSheet
{
    public int Width { get; }
    public int Height { get; }
    public int CellSize { get; }
    public int Cols => Width / CellSize;
    public int Rows => Height / CellSize;
    public ReadOnlySpan<byte> Pixels => _rgba;
    readonly byte[] _rgba;

    public SpriteSheet(int width, int height, int cellSize, byte[] rgba)
    {
        Width = width;
        Height = height;
        CellSize = cellSize;
        _rgba = rgba;
    }

    /// <summary>Blit cell (col, row) onto dst at (dx, dy) with alpha cutout and optional night/tint multiplier.</summary>
    public void Blit(RgbaBuffer dst, int col, int row, int dx, int dy, float rMul = 1f, float gMul = 1f, float bMul = 1f, bool flipX = false, bool flashWhite = false)
    {
        if (col < 0 || row < 0 || col >= Cols || row >= Rows) return;
        int sx0 = col * CellSize, sy0 = row * CellSize;
        var outPx = dst.RawBytes;
        int dw = dst.Width, dh = dst.Height;
        for (int y = 0; y < CellSize; y++)
        {
            int ty = dy + y;
            if ((uint)ty >= (uint)dh) continue;
            int srcRow = (sy0 + y) * Width;
            int dstRow = ty * dw;
            for (int x = 0; x < CellSize; x++)
            {
                int tx = dx + x;
                if ((uint)tx >= (uint)dw) continue;
                int sx = sx0 + (flipX ? (CellSize - 1 - x) : x);
                int so = (srcRow + sx) * 4;
                if (_rgba[so + 3] < 128) continue;
                int doff = (dstRow + tx) * 4;
                if (flashWhite)
                {
                    outPx[doff] = 255; outPx[doff + 1] = 248; outPx[doff + 2] = 231; outPx[doff + 3] = 255;
                }
                else
                {
                    outPx[doff]     = (byte)Math.Clamp((int)(_rgba[so]     * rMul), 0, 255);
                    outPx[doff + 1] = (byte)Math.Clamp((int)(_rgba[so + 1] * gMul), 0, 255);
                    outPx[doff + 2] = (byte)Math.Clamp((int)(_rgba[so + 2] * bMul), 0, 255);
                    outPx[doff + 3] = 255;
                }
            }
        }
    }

    /// <summary>Blit cell scaled 2x (for 32x32 battle portraits if needed).</summary>
    public void BlitScaled(RgbaBuffer dst, int col, int row, int dx, int dy, int scale, bool flipX = false, bool flashWhite = false)
    {
        if (col < 0 || row < 0 || col >= Cols || row >= Rows || scale < 1) return;
        int sx0 = col * CellSize, sy0 = row * CellSize;
        var outPx = dst.RawBytes;
        int dw = dst.Width, dh = dst.Height;
        for (int y = 0; y < CellSize; y++)
        {
            int srcRow = (sy0 + y) * Width;
            for (int x = 0; x < CellSize; x++)
            {
                int sx = sx0 + (flipX ? (CellSize - 1 - x) : x);
                int so = (srcRow + sx) * 4;
                if (_rgba[so + 3] < 128) continue;
                byte r = flashWhite ? (byte)255 : _rgba[so];
                byte g = flashWhite ? (byte)248 : _rgba[so + 1];
                byte b = flashWhite ? (byte)231 : _rgba[so + 2];
                for (int sy = 0; sy < scale; sy++)
                {
                    int ty = dy + y * scale + sy;
                    if ((uint)ty >= (uint)dh) continue;
                    int dstRow = ty * dw;
                    for (int sxx = 0; sxx < scale; sxx++)
                    {
                        int tx = dx + x * scale + sxx;
                        if ((uint)tx >= (uint)dw) continue;
                        int doff = (dstRow + tx) * 4;
                        outPx[doff] = r; outPx[doff + 1] = g; outPx[doff + 2] = b; outPx[doff + 3] = 255;
                    }
                }
            }
        }
    }
}

public sealed class UltimaAtlas
{
    public SpriteSheet? Tiles { get; }
    public SpriteSheet? Actors { get; }
    public SpriteSheet? Bosses { get; }
    public SpriteSheet? Items { get; }

    public UltimaAtlas(SpriteSheet? tiles, SpriteSheet? actors, SpriteSheet? bosses, SpriteSheet? items)
    {
        Tiles = tiles;
        Actors = actors;
        Bosses = bosses;
        Items = items;
    }

    public static UltimaAtlas LoadFromDirectory(string? modDir)
    {
        if (string.IsNullOrWhiteSpace(modDir)) return new(null, null, null, null);
        string dir = Path.Combine(modDir, "assets", "ultima");
        if (!Directory.Exists(dir)) return new(null, null, null, null);
        return new(
            TryLoadPng(Path.Combine(dir, "tiles_16x16.png"), 16),
            TryLoadPng(Path.Combine(dir, "actors_16x16.png"), 16),
            TryLoadPng(Path.Combine(dir, "bosses_32x32.png"), 32),
            TryLoadPng(Path.Combine(dir, "items_16x16.png"), 16)
        );
    }

    /// <summary>Minimal pure-C# PNG decoder (8-bit RGB/RGBA, non-interlaced, all 5 PNG scanline filters).</summary>
    public static SpriteSheet? TryLoadPng(string path, int cellSize)
    {
        try
        {
            if (!File.Exists(path)) return null;
            byte[] data = File.ReadAllBytes(path);
            if (data.Length < 33 || data[0] != 137 || data[1] != 80 || data[2] != 78 || data[3] != 71) return null;

            int width = 0, height = 0, bitDepth = 0, colorType = 0;
            using var idat = new MemoryStream();
            int pos = 8;
            while (pos + 12 <= data.Length)
            {
                int len = ReadBe32(data, pos);
                string tag = System.Text.Encoding.ASCII.GetString(data, pos + 4, 4);
                int dataStart = pos + 8;
                if (len < 0 || dataStart + len + 4 > data.Length) break;
                if (tag == "IHDR" && len >= 13)
                {
                    width = ReadBe32(data, dataStart);
                    height = ReadBe32(data, dataStart + 4);
                    bitDepth = data[dataStart + 8];
                    colorType = data[dataStart + 9];
                }
                else if (tag == "IDAT")
                {
                    idat.Write(data, dataStart, len);
                }
                else if (tag == "IEND") break;
                pos = dataStart + len + 4;
            }
            if (width < cellSize || height < cellSize || bitDepth != 8 || (colorType != 6 && colorType != 2)) return null;

            int bpp = colorType == 6 ? 4 : 3;
            int stride = width * bpp;
            byte[] raw = new byte[height * (stride + 1)];
            idat.Position = 0;
            using (var z = new ZLibStream(idat, CompressionMode.Decompress))
            {
                int got = 0;
                while (got < raw.Length)
                {
                    int n = z.Read(raw, got, raw.Length - got);
                    if (n <= 0) break;
                    got += n;
                }
            }

            byte[] recon = new byte[height * stride];
            for (int y = 0; y < height; y++)
            {
                byte filter = raw[y * (stride + 1)];
                int srcOff = y * (stride + 1) + 1;
                int dstOff = y * stride;
                int prevOff = (y - 1) * stride;
                for (int x = 0; x < stride; x++)
                {
                    byte f = raw[srcOff + x];
                    byte a = x >= bpp ? recon[dstOff + x - bpp] : (byte)0;
                    byte b = y > 0 ? recon[prevOff + x] : (byte)0;
                    byte c = (x >= bpp && y > 0) ? recon[prevOff + x - bpp] : (byte)0;
                    recon[dstOff + x] = filter switch
                    {
                        0 => f,
                        1 => (byte)(f + a),
                        2 => (byte)(f + b),
                        3 => (byte)(f + ((a + b) >> 1)),
                        4 => (byte)(f + Paeth(a, b, c)),
                        _ => f,
                    };
                }
            }

            byte[] rgba = new byte[width * height * 4];
            if (bpp == 4)
            {
                Buffer.BlockCopy(recon, 0, rgba, 0, rgba.Length);
            }
            else
            {
                for (int i = 0, j = 0; i < recon.Length; i += 3, j += 4)
                {
                    rgba[j] = recon[i]; rgba[j + 1] = recon[i + 1]; rgba[j + 2] = recon[i + 2]; rgba[j + 3] = 255;
                }
            }
            return new SpriteSheet(width, height, cellSize, rgba);
        }
        catch (Exception e) when (e is not OutOfMemoryException) { return null; }
    }

    static int ReadBe32(byte[] b, int o) => (b[o] << 24) | (b[o + 1] << 16) | (b[o + 2] << 8) | b[o + 3];

    static byte Paeth(byte a, byte b, byte c)
    {
        int p = a + b - c;
        int pa = Math.Abs(p - a), pb = Math.Abs(p - b), pc = Math.Abs(p - c);
        return pa <= pb && pa <= pc ? a : pb <= pc ? b : c;
    }

    // ---- Lightweight 2D pixel drawing helpers on RgbaBuffer (320 x 230) ----

    public static void FillRect(RgbaBuffer dst, int x, int y, int w, int h, byte r, byte g, byte b)
    {
        int x0 = Math.Max(0, x), y0 = Math.Max(0, y);
        int x1 = Math.Min(dst.Width, x + w), y1 = Math.Min(dst.Height, y + h);
        var px = dst.RawBytes;
        for (int yy = y0; yy < y1; yy++)
        {
            int row = yy * dst.Width;
            for (int xx = x0; xx < x1; xx++)
            {
                int o = (row + xx) * 4;
                px[o] = r; px[o + 1] = g; px[o + 2] = b; px[o + 3] = 255;
            }
        }
    }

    public static void DrawBox(RgbaBuffer dst, int x, int y, int w, int h, byte r, byte g, byte b)
    {
        FillRect(dst, x, y, w, 1, r, g, b);
        FillRect(dst, x, y + h - 1, w, 1, r, g, b);
        FillRect(dst, x, y, 1, h, r, g, b);
        FillRect(dst, x + w - 1, y, 1, h, r, g, b);
    }

    /// <summary>Draw crisp 5x8 text using NarkOS's built-in bitmap Font right onto the RGBA8 buffer.</summary>
    public static void DrawText(RgbaBuffer dst, int x, int y, string text, byte r, byte g, byte b)
    {
        if (string.IsNullOrEmpty(text)) return;
        int cx = x;
        for (int i = 0; i < text.Length; i++)
        {
            int code = Screen.Clamp(text[i]);
            if (code >= Font.First && code <= Font.Last)
            {
                for (int gy = 0; gy < 8; gy++)
                    for (int gx = 0; gx < 5; gx++)
                        if (Font.Lit(code, gx, gy))
                            dst.SetPixel(cx + gx, y + gy, r, g, b);
            }
            cx += 6;
        }
    }
}
