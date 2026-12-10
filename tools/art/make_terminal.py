# PZA's NarkOS: turn the Meshy terminal (art/meshy/terminal-v1.glb) into the game's files in mod/meshes/. Author: PZA. GPLv3 or later.
# Run: python tools/art/make_terminal.py   (Blender 4.5 portable with Kenshi IO Tools, and texconv from the workspace's tools folder; see
# tools\README-blender-tools.md there). Writes:
#   mod/meshes/pza_narkos_terminal.mesh      17 units tall (10 to the metre: shoulder height), footprint centred, base on y = 0,
#                                            tangents generated (Kenshi's building shader reads a normal map)
#   mod/meshes/pza_narkos_terminal_d.dds     the base colour, BC3 with mips; its alpha is Kenshi's gloss: 41 (~0.16, matte like the casino's
#                                            props). BC1 has no alpha, read as 255: the terminal rendered as polished chrome (casino session,
#                                            headless 0.26.2, 2026-12-05)
#   mod/meshes/pza_narkos_terminal_n.dds     a flat normal map (the model's detail is in its colour; Meshy gave no normal map)
# Prints the triangle count and the bounds, so the record's footprint and the collision box (vanilla medicrate.xml) can be checked.
import os
import subprocess
import sys
import tempfile

HERE = os.path.dirname(os.path.abspath(__file__))
ROOT = os.path.dirname(os.path.dirname(HERE))
TOOLS = os.environ.get("PZA_TOOLS", os.path.join(os.path.dirname(ROOT), "tools"))   # Blender + texconv: PZA_TOOLS, else ../tools beside the repo
BLENDER = os.path.join(TOOLS, "blender-4.5.16-windows-x64", "blender.exe")
TEXCONV = os.path.join(TOOLS, "texconv", "texconv.exe")
GLOSS = 41   # the diffuse alpha Kenshi's building shader reads as gloss (0-255)
GLB = os.path.join(ROOT, "art", "meshy", "terminal-v1.glb")
OUT = os.path.join(ROOT, "mod", "meshes")
NAME = "pza_narkos_terminal"
HEIGHT = 17.0


def run(cmd):
    r = subprocess.run(cmd, capture_output=True, text=True)
    if r.returncode != 0:
        sys.exit(f"failed ({r.returncode}): {' '.join(cmd)}\n{r.stdout[-2000:]}\n{r.stderr[-2000:]}")
    return r.stdout


def matte(png):
    """Set the base colour's alpha to GLOSS (Kenshi reads it as gloss)."""
    from PIL import Image
    im = Image.open(png).convert("RGB")
    im.putalpha(GLOSS)
    im.save(png)


def resave_diffuse():
    """--matte: only redo the diffuse from the committed DDS (no Blender run, the mesh untouched)."""
    with tempfile.TemporaryDirectory() as tmp:
        src = os.path.join(OUT, NAME + "_d.dds")
        run([TEXCONV, "-nologo", "-y", "-ft", "png", "-m", "1", "-o", tmp, src])
        png = os.path.join(tmp, NAME + "_d.png")
        matte(png)
        run([TEXCONV, "-nologo", "-y", "-f", "BC3_UNORM", "-m", "0", "-o", OUT, png])
    print("diffuse resaved as BC3, gloss", GLOSS)


def main():
    os.makedirs(OUT, exist_ok=True)
    with tempfile.TemporaryDirectory() as tmp:
        mesh = os.path.join(tmp, NAME + ".mesh")
        out = run([BLENDER, "-b", "--python", os.path.join(HERE, "glb_to_kenshi.py"), "--", GLB, mesh, str(HEIGHT)])
        for line in out.splitlines():
            if line.startswith("KENSHI"):
                print(line)
        final = os.path.join(OUT, NAME + ".mesh")
        os.replace(mesh, final)
        print(f"wrote {final} ({os.path.getsize(final)} bytes)")
        png = os.path.join(tmp, NAME + ".png")
        if not os.path.exists(png):
            sys.exit("no base colour texture came out of the glb")
        d = os.path.join(tmp, NAME + "_d.png")
        os.replace(png, d)
        from PIL import Image
        matte(d)
        run([TEXCONV, "-nologo", "-y", "-f", "BC3_UNORM", "-m", "0", "-o", OUT, d])
        n = os.path.join(tmp, NAME + "_n.png")
        Image.new("RGB", (64, 64), (128, 128, 255)).save(n)
        run([TEXCONV, "-nologo", "-y", "-f", "BC1_UNORM", "-m", "0", "-o", OUT, n])
    for f in sorted(os.listdir(OUT)):
        print(f"  {f}: {os.path.getsize(os.path.join(OUT, f))} bytes")


if __name__ == "__main__":
    resave_diffuse() if "--matte" in sys.argv else main()
