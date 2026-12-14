"""Render the open (fitted) model beside a GTA VI ped (.glb from `opensix gta6 export-ped`), the ped 1 m to the right,
to compare pose and proportions.

    blender --background <fitted.blend> --python compare_render.py -- <gta6.glb> <output.png>
"""
import math
import sys

import bpy
from mathutils import Vector

glb, out = sys.argv[sys.argv.index("--") + 1:][:2]
before = set(bpy.data.objects)
bpy.ops.import_scene.gltf(filepath=glb)
for obj in set(bpy.data.objects) - before:
    if obj.parent is None:
        obj.location.x += 1.0

meshes = [o for o in bpy.data.objects if o.type == "MESH"]
bpy.context.view_layer.update()
corners = [o.matrix_world @ Vector(c) for o in meshes for c in o.bound_box]
lo = Vector((min(c.x for c in corners), min(c.y for c in corners), min(c.z for c in corners)))
hi = Vector((max(c.x for c in corners), max(c.y for c in corners), max(c.z for c in corners)))
centre, size = (lo + hi) / 2, max(hi.z - lo.z, hi.x - lo.x)

scene = bpy.context.scene
camera = bpy.data.objects.new("CompareCamera", bpy.data.cameras.new("CompareCamera"))
scene.collection.objects.link(camera)
camera.location = centre + Vector((0, -size * 2.0, 0))
camera.rotation_euler = (math.radians(90), 0, 0)
scene.camera = camera
light = bpy.data.objects.new("CompareLight", bpy.data.lights.new("CompareLight", "SUN"))
light.data.energy = 4
light.rotation_euler = (math.radians(60), 0, math.radians(-15))
scene.collection.objects.link(light)
scene.world = scene.world or bpy.data.worlds.new("World")
scene.world.color = (0.45, 0.45, 0.48)
engines = [e.identifier for e in bpy.types.RenderSettings.bl_rna.properties["engine"].enum_items]
scene.render.engine = next((e for e in ("BLENDER_EEVEE_NEXT", "BLENDER_EEVEE", "BLENDER_WORKBENCH") if e in engines), engines[0])
scene.render.resolution_x, scene.render.resolution_y = 1200, 1000
scene.render.filepath = out
bpy.ops.render.render(write_still=True)
print(f"rendered {out}")
