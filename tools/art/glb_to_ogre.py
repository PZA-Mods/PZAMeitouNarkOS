"""glb_to_ogre.py - one Meshy .glb as one static Ogre XML mesh (copied 2026-12-05 from PZA's Air Combat for Meitou, where PZA wrote it). Author: PZA. GPLv3 or later.
  blender -b --python glb_to_ogre.py -- <glb> <out .mesh.xml> <material> <size u> [--by height|width] [--turn <deg about up>]
All the glb's mesh objects merged, scaled so its height (or its widest ground extent, --by width) is <size> world units (10 to the
metre), its footprint centred on the origin and its lowest point on y = 0, turned <deg> about up, written in Ogre space (x, z, -y of
Blender), triangulated, one sub-mesh with <material>. The base colour texture is saved beside it as <out stem>.png (convert with texconv).
Prints OGRE lines: triangles, size, the texture written.
"""
import math
import os
import sys

import bmesh
import bpy
import mathutils

argv = sys.argv[sys.argv.index("--") + 1:]
GLB, OUT, MATERIAL, SIZE = argv[0], argv[1], argv[2], float(argv[3])
BY = argv[argv.index("--by") + 1] if "--by" in argv else "height"
TURN = float(argv[argv.index("--turn") + 1]) if "--turn" in argv else 0.0

bpy.ops.wm.read_factory_settings(use_empty=True)
bpy.ops.import_scene.gltf(filepath=GLB)
obs = [o for o in bpy.context.scene.objects if o.type == "MESH"]
img = None
for o in obs:
    for m in o.data.materials:
        for n in (m.node_tree.nodes if m and m.use_nodes else []):
            if n.type == "TEX_IMAGE" and n.image and img is None: img = n.image
stem = os.path.splitext(OUT)[0].replace(".mesh", "")
if img is not None:
    img.filepath_raw = stem + ".png"; img.file_format = "PNG"; img.save()

bm = bmesh.new()
for o in obs:
    t = bmesh.new(); t.from_mesh(o.data); t.transform(o.matrix_world)
    me = bpy.data.meshes.new("tmp"); t.to_mesh(me); bm.from_mesh(me); t.free()
bmesh.ops.triangulate(bm, faces=bm.faces[:])
uv = bm.loops.layers.uv.active
co = [v.co for v in bm.verts]
lo = mathutils.Vector([min(c[i] for c in co) for i in range(3)]); hi = mathutils.Vector([max(c[i] for c in co) for i in range(3)])
ext = hi - lo
scale = SIZE / (ext.z if BY == "height" else max(ext.x, ext.y))
centre = mathutils.Vector(((lo.x + hi.x) / 2, (lo.y + hi.y) / 2, lo.z))
rot = mathutils.Matrix.Rotation(math.radians(TURN), 3, "Z")


def ogre(v): return (v.x, v.z, -v.y)


key, V, T = {}, [], []
for f in bm.faces:
    tri = []
    for l in f.loops:
        n = (rot @ (l.vert.normal if f.smooth else f.normal)).normalized()
        u = l[uv].uv if uv else mathutils.Vector((0, 0))
        k = (l.vert.index, round(u.x, 5), round(u.y, 5), round(n.x, 3), round(n.y, 3), round(n.z, 3))
        if k not in key:
            key[k] = len(V); V.append((ogre(rot @ ((l.vert.co - centre) * scale)), ogre(n), (u.x, 1 - u.y)))
        tri.append(key[k])
    T.append(tri)
with open(OUT, "w", newline="\n") as f:
    f.write('<mesh>\n<submeshes>\n<submesh material="%s" usesharedvertices="false" use32bitindexes="%s" operationtype="triangle_list">\n'
            % (MATERIAL, "true" if len(V) > 65535 else "false"))
    f.write('<faces count="%d">\n' % len(T))
    for t in T: f.write('<face v1="%d" v2="%d" v3="%d"/>\n' % tuple(t))
    f.write('</faces>\n<geometry vertexcount="%d">\n<vertexbuffer positions="true" normals="true" texture_coords="1" texture_coord_dimensions_0="2">\n' % len(V))
    for p, n, t in V:
        f.write('<vertex><position x="%.5f" y="%.5f" z="%.5f"/><normal x="%.5f" y="%.5f" z="%.5f"/><texcoord u="%.5f" v="%.5f"/></vertex>\n' % (p + n + t))
    f.write('</vertexbuffer>\n</geometry>\n</submesh>\n</submeshes>\n</mesh>\n')
blo = [min(v[0][i] for v in V) for i in range(3)]; bhi = [max(v[0][i] for v in V) for i in range(3)]
print("OGRE %s: %d tris, bounds %s .. %s, texture %s" % (OUT, len(T), [round(x, 1) for x in blo], [round(x, 1) for x in bhi],
                                                          stem + ".png" if img else "none"))
