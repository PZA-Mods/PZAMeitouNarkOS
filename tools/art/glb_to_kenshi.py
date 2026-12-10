"""glb_to_kenshi.py - one Meshy .glb as one static Kenshi .mesh with tangents, through Kenshi IO Tools (Lucius64, GPL-3.0+, the extension in
the portable Blender 4.5 described in the workspace's README-blender-tools.md). Author: PZA. GPLv3 or later.
  blender -b --python glb_to_kenshi.py -- <glb> <out .mesh> <height u>
All mesh objects joined, scaled so the height is <height> world units (10 to the metre), the footprint centred on the origin and the lowest
point on the ground, transforms applied, then exported as Ogre 1.10 with every tangent (Kenshi's building shader reads a normal map). The base
colour texture is saved beside it as <out stem>.png. Prints KENSHI lines: triangles, bounds, the texture.
"""
import os
import sys

import bpy
import mathutils

argv = sys.argv[sys.argv.index("--") + 1:]
GLB, OUT, HEIGHT = argv[0], argv[1], float(argv[2])

# (no read_factory_settings: it switches the Kenshi IO Tools extension off)
for o in list(bpy.data.objects):
    bpy.data.objects.remove(o, do_unlink=True)
bpy.ops.import_scene.gltf(filepath=GLB)
obs = [o for o in bpy.context.scene.objects if o.type == "MESH"]
for o in bpy.context.scene.objects:
    o.select_set(o in obs)
bpy.context.view_layer.objects.active = obs[0]
if len(obs) > 1:
    bpy.ops.object.join()
ob = bpy.context.view_layer.objects.active
bpy.ops.object.select_all(action="DESELECT")
ob.select_set(True)
bpy.context.view_layer.objects.active = ob
ob.parent = None
bpy.ops.object.transform_apply(location=True, rotation=True, scale=True)

img = None
for m in ob.data.materials:
    for n in (m.node_tree.nodes if m and m.use_nodes else []):
        if n.type == "TEX_IMAGE" and n.image and img is None:
            img = n.image
stem = os.path.splitext(OUT)[0]
if img is not None:
    img.filepath_raw = stem + ".png"
    img.file_format = "PNG"
    img.save()

co = [v.co for v in ob.data.vertices]
lo = mathutils.Vector([min(c[i] for c in co) for i in range(3)])
hi = mathutils.Vector([max(c[i] for c in co) for i in range(3)])
s = HEIGHT / (hi.z - lo.z)
centre = mathutils.Vector(((lo.x + hi.x) / 2, (lo.y + hi.y) / 2, lo.z))
for v in ob.data.vertices:
    v.co = (v.co - centre) * s
ob.data.update()
bpy.ops.object.mode_set(mode="EDIT")
bpy.ops.mesh.select_all(action="SELECT")
bpy.ops.mesh.quads_convert_to_tris()
bpy.ops.object.mode_set(mode="OBJECT")
co = [v.co for v in ob.data.vertices]
lo = [min(c[i] for c in co) for i in range(3)]
hi = [max(c[i] for c in co) for i in range(3)]
getattr(bpy.ops, "export").kenshi_ogre_objects(filepath=OUT, export_version="V_1_10", tangent_format="ALL", export_skeleton=False)
print("KENSHI %s: %d tris, bounds %s .. %s (Blender z up), texture %s" % (OUT, len(ob.data.polygons), [round(x, 2) for x in lo],
                                                                       [round(x, 2) for x in hi], stem + ".png" if img else "none"))
