# PZA's NarkOS: cut the painted transparency checkerboard out of a Gemini image (Gemini paints the checker instead of saving alpha).
# Author: PZA. Licence: GPLv3 or later. Run: python tools/art/cut_checker.py <in> <out.png> [seed x,y ...]   (needs Pillow + numpy)
# A pixel is "checker" when it is grey (low saturation) and light; only checker pixels CONNECTED to a seed (the image's border by default,
# plus any seed given, e.g. the bezel's glass hole) become transparent, so grey highlights inside the art stay. The edge is feathered by one
# pixel, and a coloured glow over the checker (the logo's green halo) keeps its colour with a soft alpha.
import sys
from collections import deque

import numpy as np
from PIL import Image


def main():
    src, dst = sys.argv[1], sys.argv[2]
    seeds = [tuple(int(v) for v in a.split(",")) for a in sys.argv[3:] if not a.startswith("--")]
    glow = "--glow" in sys.argv
    im = np.asarray(Image.open(src).convert("RGB")).astype(np.float32)
    h, w, _ = im.shape
    mx, mn = im.max(axis=2), im.min(axis=2)
    light = float(next((a.split("=")[1] for a in sys.argv if a.startswith("--light=")), 150))
    checker = (mx - mn < 18) & (mn > light)
    seen = np.zeros((h, w), bool)
    q = deque()
    starts = [(x, 0) for x in range(w)] + [(x, h - 1) for x in range(w)] + [(0, y) for y in range(h)] + [(w - 1, y) for y in range(h)] + seeds
    for x, y in starts:
        if 0 <= x < w and 0 <= y < h and checker[y, x] and not seen[y, x]:
            seen[y, x] = True
            q.append((x, y))
    while q:
        x, y = q.popleft()
        for nx, ny in ((x + 1, y), (x - 1, y), (x, y + 1), (x, y - 1)):
            if 0 <= nx < w and 0 <= ny < h and not seen[ny, nx] and checker[ny, nx]:
                seen[ny, nx] = True
                q.append((nx, ny))
    alpha = np.where(seen, 0.0, 1.0)
    if glow:
        # a halo painted over the checker: greenish, light, and touching the cut. Its alpha follows how green it is; its colour becomes the
        # halo's own green at full strength, so it blends over any background (a second flood from the cut through halo pixels)
        r, g, b = im[..., 0], im[..., 1], im[..., 2]
        green = g - np.maximum(r, b)
        halo = (green > 6) & (mn > 90) & ~seen
        hseen = np.zeros((h, w), bool)
        q = deque((x, y) for y, x in zip(*np.nonzero(halo)) if any(
            0 <= x + dx < w and 0 <= y + dy < h and seen[y + dy, x + dx] for dx, dy in ((1, 0), (-1, 0), (0, 1), (0, -1))))
        for x, y in q: hseen[y, x] = True
        while q:
            x, y = q.popleft()
            for nx, ny in ((x + 1, y), (x - 1, y), (x, y + 1), (x, y - 1)):
                if 0 <= nx < w and 0 <= ny < h and halo[ny, nx] and not hseen[ny, nx]:
                    hseen[ny, nx] = True
                    q.append((nx, ny))
        a = np.clip(green / 140.0, 0.05, 1.0)
        alpha = np.where(hseen, a, alpha)
        im = np.where(hseen[..., None], np.array([60.0, 255.0, 112.0]), im)
    # feather: a pixel next to the cut gets half alpha
    pad = np.pad(alpha, 1, constant_values=1)
    near = (pad[:-2, 1:-1] + pad[2:, 1:-1] + pad[1:-1, :-2] + pad[1:-1, 2:]) < 4
    alpha = np.where((alpha > 0) & near, 0.6, alpha)
    rgba = np.dstack([im, alpha * 255]).clip(0, 255).astype(np.uint8)
    Image.fromarray(rgba, "RGBA").save(dst)
    print(f"{dst}: {w}x{h}, {seen.mean() * 100:.1f}% cut")


if __name__ == "__main__":
    main()
