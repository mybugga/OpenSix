"""Give an imported model (the open .blend, from import_any.py) GTA V's skeleton as OpenSix planned it (<stem>_rig.json,
Gta6ModelRigging) and save it as a .blend and a skinned .glb for the porter:

- "rename": its own armatures' bones take GTA V's names (SKEL_Pelvis, SKEL_Spine0..., SKEL_L_UpperArm...), their vertex
  groups with them; the skeletons stand in their rest pose. Meshes no skeleton moves (a hat, glasses) follow the bone they
  hang from, or the main skeleton's bone nearest to them.
- "rig": its armatures are left out and a new one is made from the planned joints, with each mesh's skin weights from
  <stem>_rig.bin (per mesh: u16 x 4 bone indices, then f32 x 4 weights, a vertex).

Either way the skeleton gets GTA V's SKEL_Spine_Root (at the pelvis, under the spine) when it lacks one: OpenSix spreads
the spine over GTA VI's by its length from there.

    blender --background <stem>.blend --python apply_rig.py -- <stem>
"""
import json
import os
import sys

import bpy
import numpy as np
from mathutils import Vector

stem = os.path.abspath(sys.argv[sys.argv.index("--") + 1:][0])
with open(stem + "_rig.json", encoding="utf-8") as f:
    plan = json.load(f)
meshes = [o for o in bpy.data.objects if o.type == "MESH"]
layer = bpy.context.view_layer


def armature_of(obj):
    mod = next((m for m in obj.modifiers if m.type == "ARMATURE" and m.object), None)
    if mod is not None:
        return mod.object
    return obj.parent if obj.parent and obj.parent.type == "ARMATURE" else None


def edit(arm):
    for other in list(bpy.context.selected_objects):
        other.select_set(False)
    arm.hide_set(False)
    arm.select_set(True)
    layer.objects.active = arm
    bpy.ops.object.mode_set(mode="EDIT")


def bind(obj, arm):
    """Moved by ARM: an armature modifier, and ARM as its parent (where it is stays)."""
    world = obj.matrix_world.copy()
    obj.parent = arm
    obj.parent_type = "OBJECT"
    obj.matrix_world = world
    if not any(m.type == "ARMATURE" for m in obj.modifiers):
        obj.modifiers.new("Armature", "ARMATURE")
    for mod in obj.modifiers:
        if mod.type == "ARMATURE":
            mod.object = arm


def spine_root(arm):
    """SKEL_Spine_Root at the pelvis, between it and SKEL_Spine0."""
    bones = arm.data.bones
    if "SKEL_Spine_Root" in bones or "SKEL_Pelvis" not in bones or "SKEL_Spine0" not in bones:
        return
    edit(arm)
    eb = arm.data.edit_bones
    pelvis, spine = eb["SKEL_Pelvis"], eb["SKEL_Spine0"]
    root = eb.new("SKEL_Spine_Root")
    root.head = pelvis.head
    root.tail = spine.head if (spine.head - pelvis.head).length > 1e-4 else pelvis.head + Vector((0, 0, 0.05))
    root.parent = pelvis
    spine.use_connect = False
    spine.parent = root
    bpy.ops.object.mode_set(mode="OBJECT")


def rest(arm):
    """The skeleton in its rest pose: no animation, every pose bone at rest."""
    arm.animation_data_clear()
    arm.data.pose_position = "REST"
    for pb in arm.pose.bones:
        pb.location = (0, 0, 0)
        pb.rotation_quaternion = (1, 0, 0, 0)
        pb.rotation_euler = (0, 0, 0)
        pb.scale = (1, 1, 1)
    arm.data.pose_position = "POSE"


if plan["mode"] == "rename":
    arms = {o.name: o for o in bpy.data.objects if o.type == "ARMATURE"}
    for name, renames in plan["renames"].items():
        arm = arms[name]
        rest(arm)
        bones = arm.data.bones
        # Through temporary names, so that two bones can swap theirs; another bone already called a GTA V name steps aside.
        taken = set(renames.values())
        for bone in list(bones):
            if bone.name in taken and bone.name not in renames:
                bone.name = bone.name + "_own"
        for old in renames:
            bones[old].name = "~" + old
        for old, new in renames.items():
            bones["~" + old].name = new
        # Renaming a bone renames the vertex groups of the meshes it moves; those of a mesh bound otherwise follow here.
        for obj in meshes:
            for group in obj.vertex_groups:
                if group.name in renames and armature_of(obj) is arm:
                    group.name = renames[group.name]
        spine_root(arm)
        if renames:
            print(f"RIG {arm.name}: {len(renames)} bones renamed to GTA V's")
    main = arms[plan["main"]]
    heads = [(b.name, main.matrix_world @ b.head_local) for b in main.data.bones if b.name.startswith("SKEL_")]
    for obj in meshes:
        arm = armature_of(obj)
        if obj.parent_type == "BONE" and obj.parent is not None and obj.parent.type == "ARMATURE":
            bone = obj.parent_bone
            arm = obj.parent
        elif arm is None and heads:
            centre = sum((obj.matrix_world @ Vector(c) for c in obj.bound_box), Vector()) / 8
            bone = min(heads, key=lambda h: (h[1] - centre).length)[0]
            arm = main
        else:
            continue
        group = obj.vertex_groups.get(bone) or obj.vertex_groups.new(name=bone)
        group.add(range(len(obj.data.vertices)), 1.0, "REPLACE")
        bind(obj, arm)
        print(f"RIG {obj.name}: follows {bone}")
else:
    old = [o for o in bpy.data.objects if o.type == "ARMATURE"]
    for obj in meshes:
        world = obj.matrix_world.copy()
        obj.parent = None
        obj.matrix_world = world
        for mod in [m for m in obj.modifiers if m.type == "ARMATURE"]:
            obj.modifiers.remove(mod)
        obj.vertex_groups.clear()
    for arm in old:
        bpy.data.objects.remove(arm)
    bones = plan["bones"]
    heads = {b["name"]: Vector(b["head"]) for b in bones}
    children = {}
    for b in bones:
        children.setdefault(b["parent"], []).append(b["name"])
    height = max(h.z for h in heads.values()) - min(min(h.z for h in heads.values()), 0)
    # Each bone points at the joint it leads to: its one child, or the spine's next (the pelvis has the thighs too).
    leads = {"SKEL_Pelvis": "SKEL_Spine0", "SKEL_Spine2": "SKEL_Neck_1"}
    data = bpy.data.armatures.new("Armature")
    arm = bpy.data.objects.new("Armature", data)
    bpy.context.scene.collection.objects.link(arm)
    edit(arm)
    for b in bones:
        bone = data.edit_bones.new(b["name"])
        head = heads[b["name"]]
        to = leads.get(b["name"]) or (children[b["name"]][0] if len(children.get(b["name"], [])) == 1 else None)
        if to is not None and (heads[to] - head).length > 1e-4:
            tail = heads[to]
        elif b["parent"] is not None and (head - heads[b["parent"]]).length > 1e-4 and b["name"] != "SKEL_Head":
            tail = head + (head - heads[b["parent"]]).normalized() * max(0.03 * height, 0.5 * (head - heads[b["parent"]]).length)
        else:
            tail = head + Vector((0, 0, 0.07 * height))
        bone.head, bone.tail = head, tail
    for b in bones:
        if b["parent"] is not None:
            data.edit_bones[b["name"]].parent = data.edit_bones[b["parent"]]
    bpy.ops.object.mode_set(mode="OBJECT")
    raw = np.fromfile(stem + "_rig.bin", np.uint8)
    names = [b["name"] for b in bones]
    by_name = {o.name: o for o in meshes}
    for entry in plan["meshes"]:
        obj = by_name.get(entry["name"])
        count = entry["vertices"]
        if obj is None or count != len(obj.data.vertices):
            raise SystemExit(f"the skin planned for {entry['name']} doesn't fit its mesh")
        at = entry["offset"]
        index = np.frombuffer(raw[at:at + count * 8].tobytes(), np.uint16).reshape(-1, 4)
        weight = np.frombuffer(raw[at + count * 8:at + count * 24].tobytes(), np.float32).reshape(-1, 4)
        groups = [obj.vertex_groups.new(name=n) for n in names]
        for v in range(count):
            for c in range(4):
                if weight[v, c] > 0:
                    groups[index[v, c]].add([v], float(weight[v, c]), "REPLACE")
        bind(obj, arm)
    print(f"RIG new skeleton: {len(bones)} bones, {len(plan['meshes'])} meshes skinned")
    spine_root(arm)

# A scan or a generated model is far denser than a game's part (a GTA part geometry holds 65,535 vertices, and parts of
# 80,000 triangles came out unreadable): a mesh over 30,000 triangles is simplified to 24,000, VicePeds' budget for a
# character's finest level, its skin weights carried along.
LIMIT, BUDGET = 30000, 24000
for obj in meshes:
    obj.data.calc_loop_triangles()
    count, triangles = len(obj.data.vertices), len(obj.data.loop_triangles)
    if triangles <= LIMIT:
        continue
    for other in list(bpy.context.selected_objects):
        other.select_set(False)
    obj.select_set(True)
    layer.objects.active = obj
    if obj.data.shape_keys:
        bpy.ops.object.shape_key_remove(all=True, apply_mix=True)
    mod = obj.modifiers.new("Simplify", "DECIMATE")
    mod.ratio = BUDGET / triangles
    bpy.ops.object.modifier_move_to_index(modifier=mod.name, index=0)
    bpy.ops.object.modifier_apply(modifier=mod.name)
    obj.data.calc_loop_triangles()
    print(f"RIG {obj.name}: {triangles} triangles simplified to {len(obj.data.loop_triangles)} ({count} vertices to {len(obj.data.vertices)})")

bpy.ops.wm.save_as_mainfile(filepath=stem + ".blend")
bpy.ops.export_scene.gltf(filepath=stem + ".glb", export_format="GLB", export_skins=True, export_yup=True, export_apply=False)
print(f"saved {stem}.blend and {stem}.glb")
