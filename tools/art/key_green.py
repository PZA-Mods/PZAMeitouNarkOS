# PZA's NarkOS: key a pure-green (#00FF00) background out of a Gemini image into a PNG with real alpha. Author: PZA. Licence: GPLv3 or later.
# Run: python tools/art/key_green.py <in> <out.png>   (needs Pillow + numpy)
# Alpha from how much green leads the other two channels (a soft edge, not a hard cut); then despill: green above the larger of red and blue
# is clamped down, so no green fringe is left. A logo whose own colour is green keeps it where it is opaque (the spill clamp only acts on
# the soft edge, where the background bled in).
import sys

import numpy as np
from PIL import Image


def main():
    src, dst = sys.argv[1], sys.argv[2]
    im = np.asarray(Image.open(src).convert("RGB")).astype(np.float32)
    r, g, b = im[..., 0], im[..., 1], im[..., 2]
    lead = g - np.maximum(r, b)                       # 255 on the pure screen, ~0 on neutral art
    alpha = 1.0 - np.clip((lead - 90.0) / (200.0 - 90.0), 0.0, 1.0)
    edge = alpha < 0.999
    g2 = np.where(edge, np.minimum(g, np.maximum(r, b) + 20.0), g)
    # a clear pixel keeps no colour: texture filtering would blend its green into the edge (the in-game fringe, 2026-12-04)
    clear = alpha < 0.02
    r, g2, b = (np.where(clear, c, ch) for c, ch in ((24.0, r), (20.0, g2), (16.0, b)))
    out = np.dstack([r, g2, b, alpha * 255.0]).clip(0, 255).astype(np.uint8)
    Image.fromarray(out, "RGBA").save(dst, optimize=True)
    print(f"{dst}: {im.shape[1]}x{im.shape[0]}, {np.mean(alpha < 0.01) * 100:.1f}% clear, {np.mean(edge & (alpha > 0.01)) * 100:.2f}% soft edge")


if __name__ == "__main__":
    main()
