#!/usr/bin/env python3
# PZA's NarkOS: a picture (Gemini's black-and-white art) -> a NarkOS .npic for 'show' (mod/src/Core/Picture.cs has the format).
# Author: PZA. Licence: GPLv3 or later. Needs Pillow: run WITHOUT -I (Pillow is a user package).
#   python tools/art/to_npic.py <in.png> [<in.png> ...]      -> mod/pictures/<name>.npic + tools/art/npic-preview/<name>.png
# 300 x 125 pixels, three tones (the user, 2026-12-05: "300 x 125, three tones"): the picture is cropped to 2.4 : 1 from its middle (a square icon
# is fitted with black at the sides), shrunk by averaging (so Gemini's dither and thin lines become grey), then Off below 60, Dim below 165, Lit.
import sys
from pathlib import Path
from PIL import Image

W, H = 300, 125
DIM, LIT = 60, 165
ROOT = Path(__file__).resolve().parents[2]
OUT = ROOT / "mod" / "pictures"
PREVIEW = ROOT / "tools" / "art" / "npic-preview"


def fit(im):
    w, h = im.size
    want = W / H
    if w / h > want:   # too wide: cut the sides
        nw = round(h * want)
        return im.crop(((w - nw) // 2, 0, (w - nw) // 2 + nw, h))
    nh = round(w / want)
    if nh <= h and h / w < 1.2:   # a bit too tall: cut top and bottom
        return im.crop((0, (h - nh) // 2, w, (h - nh) // 2 + nh))
    # much taller (an icon): the whole of it, centred on black
    nw = round(h * want)
    bg = Image.new("L", (nw, h), 0)
    bg.paste(im, ((nw - w) // 2, 0))
    return bg


def tones(path):
    im = fit(Image.open(path).convert("L")).resize((W, H), Image.BOX)
    px = im.load()
    return [[0 if px[x, y] < DIM else 1 if px[x, y] < LIT else 2 for x in range(W)] for y in range(H)]


def npic(t):
    b = bytearray(b"NPIC" + bytes([1, W & 255, W >> 8, H & 255, H >> 8]))
    b += bytes((W * H + 3) // 4)
    for i in range(W * H):
        b[9 + i // 4] |= t[i // W][i % W] << (2 * (i % 4))
    return bytes(b)


def preview(t, path):
    blue = [(0, 0, 0), (53, 76, 97), (140, 200, 255)]
    im = Image.new("RGB", (W, H))
    im.putdata([blue[v] for row in t for v in row])
    im.resize((W * 3, H * 3), Image.NEAREST).save(path)


def main():
    if len(sys.argv) < 2:
        sys.exit(__doc__ or "usage: to_npic.py <in.png> ...")
    OUT.mkdir(parents=True, exist_ok=True)
    PREVIEW.mkdir(parents=True, exist_ok=True)
    for a in sys.argv[1:]:
        src = Path(a)
        name = src.stem.lower()
        t = tones(src)
        (OUT / f"{name}.npic").write_bytes(npic(t))
        preview(t, PREVIEW / f"{name}.png")
        lit = sum(v == 2 for row in t for v in row)
        dim = sum(v == 1 for row in t for v in row)
        print(f"{name}: {lit} lit, {dim} dim -> {OUT / (name + '.npic')}")


if __name__ == "__main__":
    main()
