"""Pose a GTA V-skeleton model (the open .blend, from import_gtav_ped.py) into a GTA VI ped's rest pose (a .glb from
`opensix gta6 export-ped`) and make that its rest pose, keeping the model's own shape, bones and skin weights:

- Only limbs turn (rotation, no stretch): clavicle -> upper arm -> forearm -> hand, the finger joints, thigh -> calf ->
  foot -> toe each point where GTA VI's matching joints do. The spine, neck and head stand alike in both and stay.
- GTA V and GTA VI name the main bones alike, except fingers: GTA V's finger joint N is GTA VI's N+1 (thumb aside).
- The pose is baked into the meshes and applied as the armatures' rest pose. Bone names stay GTA V's: the build stage
  (OpenSix's Gta6PedRetarget, vertices kept) maps the weights onto GTA VI's bones with its rules (fingers, the 4-bone
  spine shared over GTA VI's 7 by height, neck), so they are not renamed here.

    blender --background <model.blend> --python fit_to_gta6.py -- <gta6.glb> <out stem> [nopose]

With "nopose" the limbs keep the model's pose (only the meshes are named and the file exported).
"""
import os
import re
import sys

import bpy
from mathutils import Matrix

args = sys.argv[sys.argv.index("--") + 1:]
glb, stem = os.path.abspath(args[0]), os.path.abspath(args[1])
pose = "nopose" not in args[2:]

meshes = [o for o in bpy.data.objects if o.type == "MESH"]
source_arms = {m.name: next((mod.object for mod in m.modifiers if mod.type == "ARMATURE" and mod.object), None) for m in meshes}
before = set(bpy.data.objects)
bpy.ops.import_scene.gltf(filepath=glb)
imported = set(bpy.data.objects) - before
target = next(o for o in imported if o.type == "ARMATURE")
target_bones = {b.name.lower(): b for b in target.data.bones}

FINGER = re.compile(r"^skel_([lr])_finger([1-4])([0-2])$")


def gta6_name(name):
    """The GTA VI bone a GTA V bone stands for."""
    name = name.lower()
    if m := FINGER.match(name):
        return f"skel_{m[1]}_finger{m[2]}{int(m[3]) + 1}"
    return name


AIMS = {}
for side in ("l", "r"):
    AIMS[f"skel_{side}_clavicle"] = f"skel_{side}_upperarm"
    AIMS[f"skel_{side}_upperarm"] = f"skel_{side}_forearm"
    AIMS[f"skel_{side}_forearm"] = f"skel_{side}_hand"
    AIMS[f"skel_{side}_hand"] = f"skel_{side}_finger20"
    for finger in range(5):
        AIMS[f"skel_{side}_finger{finger}0"] = f"skel_{side}_finger{finger}1"
        AIMS[f"skel_{side}_finger{finger}1"] = f"skel_{side}_finger{finger}2"
    AIMS[f"skel_{side}_thigh"] = f"skel_{side}_calf"
    AIMS[f"skel_{side}_calf"] = f"skel_{side}_foot"
    AIMS[f"skel_{side}_foot"] = f"skel_{side}_toe0"


def target_joint(name):
    bone = target_bones.get(gta6_name(name))
    return None if bone is None else target.matrix_world @ bone.head_local


# 1. Turn each source skeleton's limbs to GTA VI's rest directions.
arms = {a for a in source_arms.values() if a is not None}
aligned = 0
for arm in (arms if pose else []):
    pose_bones = {pb.name.lower(): pb for pb in arm.pose.bones}
    for pb in sorted(arm.pose.bones, key=lambda pb: len(pb.parent_recursive)):
        name = pb.name.lower()
        aim = AIMS.get(name)
        if aim is None or aim not in pose_bones:
            continue
        start, end = target_joint(name), target_joint(aim)
        if start is None or end is None:
            continue
        bpy.context.view_layer.update()
        head = arm.matrix_world @ pose_bones[name].head
        now = (arm.matrix_world @ pose_bones[aim].head) - head
        want = end - start
        if now.length < 1e-5 or want.length < 1e-5:
            continue
        rotation = now.rotation_difference(want).to_matrix().to_4x4()
        pivot = Matrix.Translation(head)
        pb.matrix = arm.matrix_world.inverted() @ (pivot @ rotation @ pivot.inverted() @ (arm.matrix_world @ pb.matrix))
        aligned += 1
bpy.context.view_layer.update()
print(f"FIT posed {aligned} limb bones like GTA VI's")

# 2. Bake the pose into the meshes, then make it the armatures' rest pose and bind the meshes again.
for mesh in (meshes if pose else []):
    mod = next((m for m in mesh.modifiers if m.type == "ARMATURE"), None)
    if mod is None:
        continue
    arm = mod.object
    with bpy.context.temp_override(object=mesh, active_object=mesh, selected_objects=[mesh]):
        bpy.ops.object.modifier_apply(modifier=mod.name)
    mesh.modifiers.new("Armature", "ARMATURE").object = arm
for arm in (arms if pose else []):
    bpy.context.view_layer.objects.active = arm
    with bpy.context.temp_override(object=arm, active_object=arm, selected_objects=[arm]):
        bpy.ops.object.mode_set(mode="POSE")
        bpy.ops.pose.armature_apply(selected=False)
        bpy.ops.object.mode_set(mode="OBJECT")

for obj in imported:   # the GTA VI ped was only the reference
    bpy.data.objects.remove(obj)
for mesh in meshes:    # the build stage finds each part by name: the drawable's (the mesh's top parent)
    top = mesh
    while top.parent is not None:
        top = top.parent
    # A GTA V drawable (Sollumz): its top parent is named after the component. Blender 5's glTF import can make that
    # parent an armature rather than an empty, so the component name decides. Other files keep their mesh names.
    if top is not mesh and (top.type == "EMPTY" or re.fullmatch(r"[a-z]+_\d{3}_[a-z]", top.name)):
        mesh.name = top.name + "_mesh"
bpy.ops.wm.save_as_mainfile(filepath=stem + ".blend")
bpy.ops.export_scene.gltf(filepath=stem + ".glb", export_format="GLB", export_skins=True, export_yup=True)
print(f"FIT saved {stem}.blend and {stem}.glb ({len(meshes)} meshes, GTA V bone names, GTA VI rest pose)")
