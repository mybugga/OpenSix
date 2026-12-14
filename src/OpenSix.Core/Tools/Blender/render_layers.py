"""Render a drawable's material layers one by one (each on its own, beside the others), with the head, to choose which
layers of a part to keep (hair is often several stacked shells):

    blender --background <model.blend> --python render_layers.py -- <drawable> <out.png> [head drawable]
"""
import math
import os
import sys

import bpy
import bmesh

args = sys.argv[sys.argv.index("--") + 1:]
drawable, out = args[0], os.path.abspath(args[1])
head_name = args[2] if len(args) > 2 else "head_000_r"


def top(obj):
    while obj.parent is not None:
        obj = obj.parent
    return obj.name


meshes = [o for o in bpy.data.objects if o.type == "MESH"]
part = next(o for o in meshes if top(o) == drawable)
head = next((o for o in meshes if top(o) == head_name), None)
for o in meshes:
    if o not in (part, head):
        o.hide_render = True
part.hide_render = True
count = len(part.material_slots)
labels = []
spacing = 0.35
for index in range(count + 1):   # each layer alone, then all of them
    copy = part.copy()
    copy.data = part.data.copy()
    copy.hide_render = False
    bpy.context.collection.objects.link(copy)
    if index < count:
        bm = bmesh.new()
        bm.from_mesh(copy.data)
        bmesh.ops.delete(bm, geom=[f for f in bm.faces if f.material_index != index], context="FACES")
        bm.to_mesh(copy.data)
        bm.free()
    copy.matrix_world.translation.x += index * spacing
    if head is not None:
        twin = head.copy()
        twin.hide_render = False
        bpy.context.collection.objects.link(twin)
        twin.matrix_world.translation.x += index * spacing
    bpy.ops.object.text_add(location=(head.matrix_world.translation.x if head else 0, 0, 0))
    label = bpy.context.object
    label.data.body = f"layer {index}" if index < count else "all"
    label.data.size = 0.03
    label.data.align_x = "CENTER"
    label.rotation_euler = (math.pi / 2, 0, 0)
    label.location = (index * spacing + part.matrix_world.translation.x, -0.2, 0)
    labels.append(label)
if head is not None:
    head.hide_render = True

bpy.context.view_layer.update()
from mathutils import Vector
shown = [o for o in bpy.data.objects if o.type == "MESH" and not o.hide_render]
corners = [o.matrix_world @ Vector(c) for o in shown for c in o.bound_box]
low = Vector((min(c.x for c in corners), 0, min(c.z for c in corners)))
high = Vector((max(c.x for c in corners), 0, max(c.z for c in corners)))
for label in labels:
    label.location.z = low.z - 0.05
bpy.ops.object.camera_add(location=((low.x + high.x) / 2, -3, (low.z + high.z) / 2 - 0.02), rotation=(math.radians(90), 0, 0))
camera = bpy.context.object
camera.data.type = "ORTHO"
camera.data.ortho_scale = max(high.x - low.x + 0.1, (high.z - low.z + 0.15) * 4)
scene = bpy.context.scene
scene.camera = camera
scene.render.resolution_x, scene.render.resolution_y = 2400, 600
bpy.ops.object.light_add(type="SUN", rotation=(math.radians(50), 0, math.radians(25)))
bpy.context.object.data.energy = 4
world = scene.world or bpy.data.worlds.new("World")
scene.world = world
world.use_nodes = True
background = next(n for n in world.node_tree.nodes if n.type == "BACKGROUND")
background.inputs[0].default_value = (0.55, 0.55, 0.58, 1)
try:
    scene.render.engine = "BLENDER_EEVEE_NEXT"
except TypeError:
    scene.render.engine = "BLENDER_EEVEE"
scene.render.filepath = out
bpy.ops.render.render(write_still=True)
print(f"rendered {out} ({count} layers)")
