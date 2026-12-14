"""Import a rigged model from another source (FBX, OBJ, glTF/GLB) for the model porter and save it as a .blend and a
skinned .glb, like import_gtav_ped.py does for GTA V peds. Its skeleton should use GTA V's bone names (SKEL_Pelvis,
SKEL_L_UpperArm...): OpenSix maps the weights onto GTA VI's bones by name. Each mesh keeps its object name, which the
porter's parts list uses.

    blender --background --python import_any.py -- <model file> <output stem>
"""
import os
import sys

import bpy

args = sys.argv[sys.argv.index("--") + 1:]
source, stem = os.path.abspath(args[0]), os.path.abspath(args[1])
for obj in list(bpy.data.objects):
    bpy.data.objects.remove(obj)
extension = os.path.splitext(source)[1].lower()
if extension == ".fbx":
    bpy.ops.import_scene.fbx(filepath=source)
elif extension == ".obj":
    bpy.ops.wm.obj_import(filepath=source)
elif extension in (".glb", ".gltf"):
    bpy.ops.import_scene.gltf(filepath=source)
else:
    raise SystemExit(f"unsupported model file {source}")
for image in bpy.data.images:
    if image.source == "FILE" and image.size[0] > 0 and not image.packed_file:
        image.pack()
meshes = [o for o in bpy.data.objects if o.type == "MESH"]

# Each mesh's colour map as raw pixels for OpenSix (it reads no PNG/JPEG): <stem>_textures/<mesh>.bgra = u32 width,
# u32 height, then BGRA rows from the top (Blender keeps them from the bottom).
import struct

textures = stem + "_textures"
os.makedirs(textures, exist_ok=True)
for mesh in meshes:
    image = None
    for slot in mesh.material_slots:
        material = slot.material
        if material is None or not material.use_nodes:
            continue
        shader = next((n for n in material.node_tree.nodes if n.type == "BSDF_PRINCIPLED"), None)
        links = shader.inputs["Base Color"].links if shader is not None else []
        if links and links[0].from_node.type == "TEX_IMAGE" and links[0].from_node.image is not None:
            image = links[0].from_node.image
            break
    if image is None or image.size[0] == 0:
        continue
    width, height = image.size
    values = list(image.pixels)
    rows = []
    for y in range(height - 1, -1, -1):
        row = bytearray(width * 4)
        for x in range(width):
            r, g, b, a = values[(y * width + x) * 4:(y * width + x) * 4 + 4]
            row[x * 4:x * 4 + 4] = bytes((int(b * 255 + 0.5), int(g * 255 + 0.5), int(r * 255 + 0.5), int(a * 255 + 0.5)))
        rows.append(bytes(row))
    with open(os.path.join(textures, mesh.name + ".bgra"), "wb") as out:
        out.write(struct.pack("<II", width, height))
        out.write(b"".join(rows))
    print(f"texture {mesh.name}: {image.name} {width}x{height}")
print(f"imported {len(meshes)} meshes, {sum(len(m.data.vertices) for m in meshes)} vertices: {', '.join(m.name for m in meshes)}")
os.makedirs(os.path.dirname(stem), exist_ok=True)
bpy.ops.wm.save_as_mainfile(filepath=stem + ".blend")
bpy.ops.export_scene.gltf(filepath=stem + ".glb", export_format="GLB", export_skins=True, export_yup=True, export_apply=False)
print(f"saved {stem}.blend and {stem}.glb")
