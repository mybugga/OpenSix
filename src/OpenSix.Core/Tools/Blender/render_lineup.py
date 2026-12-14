"""Render every imported drawable of the open .blend (from import_gtav_ped.py) side by side, front view, each labelled with
its name, to pick a model's parts:

    blender --background <parts.blend> --python render_lineup.py -- <out.png>
"""
import math
import os
import sys

import bpy
from mathutils import Vector

out = os.path.abspath(sys.argv[sys.argv.index("--") + 1])
tops = [o for o in bpy.data.objects if o.parent is None and o.type == "EMPTY"]
tops.sort(key=lambda o: o.name)
spacing = 0.9
for i, top in enumerate(tops):
    top.location.x = i * spacing
    bpy.context.view_layer.update()
    # The label, under the part.
    bpy.ops.object.text_add(location=(i * spacing, 0, -0.1), rotation=(math.pi / 2, 0, 0))
    label = bpy.context.object
    label.data.body = top.name
    label.data.size = 0.07
    label.data.align_x = "CENTER"

meshes = [o for o in bpy.data.objects if o.type in ("MESH", "FONT")]
low = Vector((min(v[0] for o in meshes for v in o.bound_box) + 0, 0, 0))
xs, zs = [], []
for o in meshes:
    for corner in o.bound_box:
        world = o.matrix_world @ Vector(corner)
        xs.append(world.x)
        zs.append(world.z)
centre = Vector(((min(xs) + max(xs)) / 2, 0, (min(zs) + max(zs)) / 2))
width, height = max(xs) - min(xs) + 0.4, max(zs) - min(zs) + 0.4

bpy.ops.object.camera_add(location=(centre.x, -10, centre.z), rotation=(math.pi / 2, 0, 0))
camera = bpy.context.object
camera.data.type = "ORTHO"
camera.data.ortho_scale = max(width, height * 2.4)
scene = bpy.context.scene
scene.camera = camera
scene.render.resolution_x, scene.render.resolution_y = 2400, 1000
bpy.ops.object.light_add(type="SUN", rotation=(math.radians(60), 0, math.radians(20)))
bpy.context.object.data.energy = 3
world = scene.world or bpy.data.worlds.new("World")
scene.world = world
world.use_nodes = True
background = next(n for n in world.node_tree.nodes if n.type == "BACKGROUND")
background.inputs[0].default_value = (0.35, 0.35, 0.38, 1)
background.inputs[1].default_value = 1.0
try:
    scene.render.engine = "BLENDER_EEVEE_NEXT"
except TypeError:
    scene.render.engine = "BLENDER_EEVEE"
scene.render.filepath = out
bpy.ops.render.render(write_still=True)
print(f"rendered {out} ({len(tops)} parts)")
