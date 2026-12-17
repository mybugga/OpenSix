"""Import a GTA V vehicle (.yft, through Sollumz) and write its collision for OpenSix's vehicle port: every bound of the
fragment's composite but the wheels' discs (the hull, the chassis box, the panels, the windows), as triangles in the
vehicle's space (GTA's axes, as Sollumz imports them), with the bone each moves with.

    blender --background --python export_collision.py -- <model.yft> <output.json>

The output lists {"bound", "bone", "type", "positions": [x, y, z, ...], "indices": [...]} per bound.
"""
import json
import os
import sys

import bpy
import builtins


def print(*items):
    builtins.print(*items, flush=True)


args = sys.argv[sys.argv.index("--") + 1:]
source, output = os.path.abspath(args[0]), os.path.abspath(args[1])
for obj in list(bpy.data.objects):
    bpy.data.objects.remove(obj)
bpy.ops.sollumz.import_assets(directory=os.path.dirname(source) + os.sep, files=[{"name": os.path.basename(source)}])

bounds = []
for obj in bpy.data.objects:
    kind = str(getattr(obj, "sollum_type", "")).lower()
    # (Not the poly meshes Sollumz adds under a BVH bound for editing: the bound itself holds the same triangles, and some
    # came out elsewhere, 20 cm off the Sierra's sides, 2026-12-15.)
    if "bound" not in kind or obj.type != "MESH" or "composite" in kind or "disc" in kind or "poly" in kind:
        continue
    mesh = obj.data
    positions = []
    for vertex in mesh.vertices:
        p = obj.matrix_world @ vertex.co
        positions += [p.x, p.y, p.z]
    indices = []
    for polygon in mesh.polygons:
        corners = list(polygon.vertices)
        for k in range(1, len(corners) - 1):
            indices += [corners[0], corners[k], corners[k + 1]]
    if not indices:
        continue
    bone = obj.parent_bone if obj.parent_type == "BONE" and obj.parent_bone else obj.name.split(".")[0]
    bounds.append({"bound": obj.name, "bone": bone, "type": kind, "positions": positions, "indices": indices})

with open(output, "w") as f:
    json.dump({"source": source, "bounds": bounds}, f)
print("COLLISION_OK", len(bounds), "bounds", sum(len(b["indices"]) // 3 for b in bounds), "triangles")
