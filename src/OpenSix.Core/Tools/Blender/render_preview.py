"""Render a front preview of the open scene's meshes to a PNG.

    blender --background <scene.blend> --python render_preview.py -- <output.png>
"""
import math
import sys

import bpy
from mathutils import Vector

out = sys.argv[sys.argv.index("--") + 1]
meshes = [o for o in bpy.data.objects if o.type == "MESH"]
corners = [o.matrix_world @ Vector(c) for o in meshes for c in o.bound_box]
lo = Vector((min(c.x for c in corners), min(c.y for c in corners), min(c.z for c in corners)))
hi = Vector((max(c.x for c in corners), max(c.y for c in corners), max(c.z for c in corners)))
centre, height = (lo + hi) / 2, hi.z - lo.z

scene = bpy.context.scene
camera = bpy.data.objects.new("PreviewCamera", bpy.data.cameras.new("PreviewCamera"))
scene.collection.objects.link(camera)
camera.data.lens = 50
distance = height * 2.2
camera.location = centre + Vector((0, -distance, 0))
camera.rotation_euler = (math.radians(90), 0, 0)
scene.camera = camera
light = bpy.data.objects.new("PreviewLight", bpy.data.lights.new("PreviewLight", "SUN"))
light.data.energy = 4
light.rotation_euler = (math.radians(50), 0, math.radians(20))
scene.collection.objects.link(light)
scene.world = scene.world or bpy.data.worlds.new("World")
scene.world.color = (0.35, 0.35, 0.38)
engines = [e.identifier for e in bpy.types.RenderSettings.bl_rna.properties["engine"].enum_items]
scene.render.engine = next((e for e in ("BLENDER_EEVEE_NEXT", "BLENDER_EEVEE", "BLENDER_WORKBENCH") if e in engines), engines[0])
scene.render.resolution_x, scene.render.resolution_y = 700, 1000
scene.render.filepath = out
bpy.ops.render.render(write_still=True)
print(f"rendered {out} with {scene.render.engine}")
