"""Import a model file for the model porter, rigged or not: FBX, glTF/GLB, VRM, .blend, OBJ, USD/USDZ, PLY and STL (Collada
and 3DS come as a .blend from import_legacy.py). Saves it as a .blend and lists what OpenSix needs to give it GTA V's
skeleton (Gta6ModelRigging): each armature's bones with their parents and skin weight, the roles a VRM declares, and each
mesh's vertices and triangles in world space. apply_rig.py then renames the bones or adds a new skeleton and writes the .glb.

Modifiers are applied (an armature's aside), curves and text made meshes; of a .blend, only what is visible. Each mesh
keeps its object name, which the porter's parts list uses. Its colour map goes to OpenSix as raw pixels: the one its
material uses, one found beside the model by its name (VicePeds' rules), or its painted colours or material colours baked
into one.

    blender --background --python import_any.py -- <model file> <output stem> [<folder to look for textures in>]

Writes <stem>.blend, <stem>_textures/<mesh>.bgra (u32 width, u32 height, BGRA rows from the top), <stem>_scene.json and
<stem>_scene.bin (per mesh: f32 x, y, z of each vertex, then i32 vertex indices of each triangle).
"""
import json
import math
import os
import re
import shutil
import struct
import sys
import unicodedata

import bmesh
import bpy
import numpy as np
from mathutils import Matrix, Vector

args = sys.argv[sys.argv.index("--") + 1:]
source, stem = os.path.abspath(args[0]), os.path.abspath(args[1])
folder = os.path.abspath(args[2]) if len(args) > 2 else os.path.dirname(source)
extension = os.path.splitext(source)[1].lower()
PICTURE = re.compile(r"\.(png|jpe?g|tga|bmp|webp|tiff?|dds|exr|hdr|psd)$", re.I)

# ------------------------------------------------------------------ import

humanoid = {}   # bone name -> role, from a VRM


def vrm_humanoid(path):
    """The bones a VRM (0.x or 1.0) names for each role, by node name."""
    with open(path, "rb") as f:
        data = f.read()
    if data[:4] != b"glTF":
        return {}
    length = struct.unpack_from("<I", data, 12)[0]
    gltf = json.loads(data[20:20 + length])
    nodes = gltf.get("nodes", [])
    extensions = gltf.get("extensions", {})
    roles = {}
    if "VRMC_vrm" in extensions:
        for role, bone in extensions["VRMC_vrm"].get("humanoid", {}).get("humanBones", {}).items():
            roles[bone.get("node")] = role
    elif "VRM" in extensions:
        for bone in extensions["VRM"].get("humanoid", {}).get("humanBones", []):
            roles[bone.get("node")] = bone.get("bone")
    return {nodes[i].get("name", ""): role for i, role in roles.items() if isinstance(i, int) and 0 <= i < len(nodes) and role}


def clear_scene():
    for obj in list(bpy.data.objects):
        bpy.data.objects.remove(obj)


if extension == ".blend":
    # Opened as it is (scripts inside stay off unless Blender's preferences allow them), so that what is visible counts.
    bpy.ops.wm.open_mainfile(filepath=source, load_ui=False)
else:
    clear_scene()
    if extension == ".fbx":
        bpy.ops.import_scene.fbx(filepath=source)
    elif extension in (".glb", ".gltf"):
        bpy.ops.import_scene.gltf(filepath=source)
    elif extension == ".vrm":   # glTF binary with the avatar's extensions: Blender reads it as .glb
        os.makedirs(os.path.dirname(stem), exist_ok=True)
        copy = stem + "_vrm.glb"
        shutil.copyfile(source, copy)
        bpy.ops.import_scene.gltf(filepath=copy)
        humanoid = vrm_humanoid(source)
    elif extension == ".obj":
        bpy.ops.wm.obj_import(filepath=source)
    elif extension in (".usd", ".usda", ".usdc", ".usdz"):
        bpy.ops.wm.usd_import(filepath=source)
    elif extension == ".ply":
        bpy.ops.wm.ply_import(filepath=source)
    elif extension == ".stl":
        bpy.ops.wm.stl_import(filepath=source)
    else:
        raise SystemExit(f"unsupported model file {source}")
if bpy.context.object and bpy.context.object.mode != "OBJECT":
    bpy.ops.object.mode_set(mode="OBJECT")

# What is visible counts (all of it, in any other file): mesh-like objects, and the skeletons that move them even if hidden.
layer = bpy.context.view_layer
SHAPES = {"MESH", "CURVE", "SURFACE", "META", "FONT"}
# Not the shapes bones are drawn with (the glTF importer's Icosphere).
bone_shapes = {pb.custom_shape for o in bpy.data.objects if o.type == "ARMATURE" for pb in o.pose.bones if pb.custom_shape}
shapes = [o for o in layer.objects if o.type in SHAPES and o not in bone_shapes and (extension != ".blend" or o.visible_get())]
if not shapes:
    raise SystemExit("Nothing to import: the file has no visible model.")
rigs = {m.object for o in shapes for m in o.modifiers if m.type == "ARMATURE" and m.object}
rigs |= {o.parent for o in shapes if o.parent and o.parent.type == "ARMATURE"}
for rig in rigs:
    if rig.name not in layer.objects:
        bpy.context.scene.collection.objects.link(rig)   # its own collection may be hidden
    rig.hide_viewport = False
    rig.hide_set(False)
keep = set(shapes) | rigs
for obj in list(bpy.data.objects):
    if obj not in keep and obj.type != "EMPTY":
        bpy.data.objects.remove(obj)


def select_only(obj):
    for other in list(bpy.context.selected_objects):
        other.select_set(False)
    obj.hide_set(False)
    obj.select_set(True)
    layer.objects.active = obj


# Curves and text become meshes; every modifier but the armature is applied (shape keys first mixed in, as they block that).
meshes = []
for obj in shapes:
    if obj.type != "MESH":
        select_only(obj)
        bpy.ops.object.convert(target="MESH")
    if obj.data.users > 1:
        obj.data = obj.data.copy()
    if any(m.type != "ARMATURE" for m in obj.modifiers):
        if obj.data.shape_keys:
            select_only(obj)
            bpy.ops.object.shape_key_remove(all=True, apply_mix=True)
        for mod in list(obj.modifiers):
            if mod.type == "ARMATURE":
                continue
            with bpy.context.temp_override(object=obj, active_object=obj, selected_objects=[obj]):
                try:
                    bpy.ops.object.modifier_apply(modifier=mod.name)
                except RuntimeError as error:
                    print(f"modifier {mod.name} on {obj.name} left out: {error}")
                    obj.modifiers.remove(mod)
    if len(obj.data.polygons) == 0:
        print(f"left out {obj.name}: it has no faces" + (" (a cloud of points: export it as a mesh)" if len(obj.data.vertices) else ""))
        bpy.data.objects.remove(obj)
        continue
    meshes.append(obj)
if not meshes:
    raise SystemExit("The model has no faces: export it as a mesh, not as points or lines.")

# Files without normals (STL, and PLY or OBJ written without them) come all flat: smooth, with edges sharper than 50
# degrees kept sharp, as VicePeds does. STL's triangles share no corners: those in one place become one first.
if extension in (".stl", ".ply", ".obj"):
    for obj in meshes:
        if extension == ".stl":
            bm = bmesh.new()
            bm.from_mesh(obj.data)
            bmesh.ops.remove_doubles(bm, verts=bm.verts, dist=1e-6)
            bm.to_mesh(obj.data)
            bm.free()
        smooth = np.empty(len(obj.data.polygons), bool)
        obj.data.polygons.foreach_get("use_smooth", smooth)
        if not smooth.any() and not obj.data.has_custom_normals:
            obj.data.shade_smooth()
            obj.data.set_sharp_from_angle(angle=math.radians(50))

# A model in centimetres or millimetres (OBJ, STL and PLY don't say) would come out a giant, one in kilometres a speck:
# such a one is made a person's height.
corners = [obj.matrix_world @ Vector(c) for obj in meshes for c in obj.bound_box]
height = max(c.z for c in corners) - min(c.z for c in corners)
if height > 5 or 0 < height < 0.2:
    factor = 1.8 / height
    for obj in [o for o in bpy.data.objects if o.parent is None]:
        obj.matrix_world = Matrix.Scale(factor, 4) @ obj.matrix_world
    for other in list(bpy.context.selected_objects):
        other.select_set(False)
    for obj in meshes + [o for o in bpy.data.objects if o.type == "ARMATURE"]:
        obj.select_set(True)
        if obj.type == "ARMATURE" and obj.data.users > 1:
            obj.data = obj.data.copy()
    layer.objects.active = meshes[0]
    bpy.ops.object.transform_apply(location=False, rotation=False, scale=True)
    print(f"the model was {height:.3g} units tall: scaled to 1.8 m (by {factor:.4g})")

# ------------------------------------------------------------------ textures

def plain(name):
    return "".join(c for c in name.lower() if unicodedata.category(c)[0] in "LN")


def stem_of(name):
    return os.path.splitext(name)[0]


ROLES = [
    ("normal", re.compile(r"^(normals?|nrml?|norm|nor|nm|ddn|n|normalmap|normal(gl|dx|opengl|directx))$")),
    ("other", re.compile(r"^(rough(ness)?|metal(lic|ness)?|metallicroughness|spec(ular)?|gloss(iness)?|ao|occlusion|ambientocclusion|height|"
                         r"disp(lacement)?|bump|opacity|alpha|emis(sion|sive|sv)|mask|orm|arm|rma|mra|cavity|curvature|thickness|sss|preview|"
                         r"thumb(nail)?|screenshot|render)$")),
    ("colour", re.compile(r"^(basecolou?r|albedo|diffuse|diff|dif|colou?r|col|d|c|bc|base|alb|texture|tex)$")),
]


def picture_role(name):
    """What a picture is of, by its name: (colour | normal | other | "", the name without that word)."""
    words = re.sub(r"([a-z])([A-Z])", r"\1 \2", stem_of(os.path.basename(name))).lower()
    words = [w for w in re.split(r"[^\w]+|_", re.sub(r"(base|ambient)[ _.-]+(colou?r|occlusion)", r"\1\2", words)) if w]
    for role, test in ROLES:
        left = [w for w in words if not test.match(w)]
        if len(left) < len(words):
            return role, "".join(w for w in left if not re.match(r"^(\d+k|\d|map)$", w))
    return "", "".join(words)


def pictures_near():
    """The pictures beside the model, or in a texture folder up to two levels below it (path from the model's folder)."""
    found = []
    model = plain(stem_of(os.path.basename(source if extension != ".blend" else args[0])))
    for root, dirs, files in os.walk(folder):
        rel = os.path.relpath(root, folder)
        parts = [] if rel == "." else rel.replace("\\", "/").lower().split("/")
        if len(parts) > 2:
            dirs[:] = []
            continue
        if parts and not any(re.search(r"tex|map|image|material|diffuse", p) or plain(p) == model or plain(p).startswith(model + "tex") for p in parts):
            continue
        found += [os.path.join(root, f) for f in files if PICTURE.search(f)]
    return found


NEAR = pictures_near()


def relink(image):
    """An image whose file isn't where the model says (another PC's folder): the one of that name near the model, or saved as another kind of picture."""
    if image.source != "FILE" or image.packed_file or (image.has_data and image.size[0] > 0):
        return
    want = os.path.basename(bpy.path.abspath(image.filepath).replace("\\", "/")).lower()
    if not want:
        return
    hit = next((p for p in NEAR if os.path.basename(p).lower() == want), None) or \
        next((p for p in NEAR if stem_of(os.path.basename(p)).lower() == stem_of(want)), None)
    if hit:
        image.filepath = hit
        image.reload()
        print(f"texture {want}: found as {os.path.relpath(hit, folder)}")


for image in bpy.data.images:
    relink(image)


def guess(name, only):
    """A colour picture (and its normal map) for a material without one, from how the pictures near the model are called. A wrong picture is worse than none."""
    near = [(p, *picture_role(p)) for p in NEAR]
    _, about = picture_role(name + ".x")
    keys = {k for k in (plain(name), about) if len(k) > 1}
    tests = [
        lambda a: a in keys or (a and plain(a) in keys),
        lambda a: len(a) >= 4 and any(len(k) >= 4 and (a.endswith(k) or a.startswith(k) or k.endswith(a) or k.startswith(a)) for k in keys),
    ]
    if only:
        model = plain(stem_of(os.path.basename(args[0])))
        tests.append(lambda a: bool(model) and a == model)
        colours = [n for n in near if n[1] == "colour"]
        if len(colours) == 1:   # one material and one picture that says it's a colour: they belong together
            tests.append(lambda a: a == colours[0][2])
    for test in tests:
        hits = [n for n in near if n[1] in ("colour", "") and test(n[2])]
        hits.sort(key=lambda n: (n[1] != "colour", len(n[2]), len(n[0])))
        if hits:
            colour = hits[0]
            normal = next((n[0] for n in near if n[1] == "normal" and n[2] == colour[2]), None)
            return colour[0], normal
    return None, None


def shader_of(material):
    if material is None or not material.use_nodes:
        return None
    return next((n for n in material.node_tree.nodes if n.type == "BSDF_PRINCIPLED"), None)


def colour_image(material):
    shader = shader_of(material)
    links = shader.inputs["Base Color"].links if shader is not None else []
    if links and links[0].from_node.type == "TEX_IMAGE" and links[0].from_node.image is not None:
        image = links[0].from_node.image
        return image if image.has_data or image.size[0] > 0 else None
    return None


def wants_picture(material, shader):
    """Its base colour is plain, or an image node whose picture is missing (not painted colours or a pattern)."""
    links = shader.inputs["Base Color"].links
    return not links or (links[0].from_node.type == "TEX_IMAGE" and colour_image(material) is None)


materials = {slot.material for obj in meshes for slot in obj.material_slots if slot.material is not None}
for material in materials:
    shader = shader_of(material)
    if shader is None or not wants_picture(material, shader):
        continue
    colour, normal = guess(material.name, len(materials) == 1)
    if colour is None:
        continue
    tree = material.node_tree
    node = tree.nodes.new("ShaderNodeTexImage")
    node.image = bpy.data.images.load(colour, check_existing=True)
    tree.links.new(node.outputs["Color"], shader.inputs["Base Color"])
    if normal is not None and not shader.inputs["Normal"].links:
        texture = tree.nodes.new("ShaderNodeTexImage")
        texture.image = bpy.data.images.load(normal, check_existing=True)
        texture.image.colorspace_settings.name = "Non-Color"
        bump = tree.nodes.new("ShaderNodeNormalMap")
        tree.links.new(texture.outputs["Color"], bump.inputs["Color"])
        tree.links.new(bump.outputs["Normal"], shader.inputs["Normal"])
    print(f"texture of {material.name}: matched by name, {os.path.relpath(colour, folder)} (check that it looks right)")


def painted(obj):
    """The mesh's colour attribute, when its colours differ (a scan's, a vertex-painted model's)."""
    attribute = obj.data.color_attributes.active_color or (obj.data.color_attributes[0] if len(obj.data.color_attributes) else None)
    if attribute is None or len(attribute.data) == 0:
        return None
    values = np.empty(len(attribute.data) * 4, np.float32)
    attribute.data.foreach_get("color", values)
    rgb = values.reshape(-1, 4)[:, :3]
    return attribute if float(np.abs(rgb - rgb[0]).sum(axis=1).max()) >= 0.02 else None


def base_colour(material):
    shader = shader_of(material)
    if shader is not None:
        return tuple(shader.inputs["Base Color"].default_value)
    return tuple(material.diffuse_color) if material is not None else (0.8, 0.8, 0.8, 1)


def bake(obj, attribute):
    """The mesh's look (painted colours, or its materials' colours) baked into one picture on a fresh UV map, which becomes its only one."""
    scene = bpy.context.scene
    scene.render.engine = "CYCLES"
    scene.cycles.device = "CPU"
    scene.cycles.samples = 1
    size = 2048 if len(obj.data.vertices) > 100000 else 1024
    image = bpy.data.images.new(f"{obj.name}_baked", size, size, alpha=False)
    select_only(obj)
    old = [uv.name for uv in obj.data.uv_layers]
    obj.data.uv_layers.new(name="baked")
    obj.data.uv_layers.active = obj.data.uv_layers["baked"]
    bpy.ops.object.mode_set(mode="EDIT")
    bpy.ops.mesh.select_all(action="SELECT")
    bpy.ops.uv.smart_project(island_margin=0.003)
    bpy.ops.object.mode_set(mode="OBJECT")
    if not obj.material_slots:
        obj.data.materials.append(bpy.data.materials.new(obj.name))
    for slot in obj.material_slots:
        if slot.material is None:
            slot.material = bpy.data.materials.new(obj.name)
        material = slot.material
        material.use_nodes = True
        tree = material.node_tree
        shader = shader_of(material)
        if shader is None:
            shader = tree.nodes.new("ShaderNodeBsdfPrincipled")
            output = next((n for n in tree.nodes if n.type == "OUTPUT_MATERIAL"), None) or tree.nodes.new("ShaderNodeOutputMaterial")
            tree.links.new(shader.outputs[0], output.inputs["Surface"])
        if attribute is not None:
            node = tree.nodes.new("ShaderNodeVertexColor")
            node.layer_name = attribute.name
            tree.links.new(node.outputs["Color"], shader.inputs["Base Color"])
        target = tree.nodes.new("ShaderNodeTexImage")
        target.image = image
        tree.nodes.active = target
    bpy.ops.object.bake(type="DIFFUSE", pass_filter={"COLOR"}, margin=4, use_clear=True)
    for name in old:   # the porter reads the first UV map: only the one the picture fits stays
        obj.data.uv_layers.remove(obj.data.uv_layers[name])
    for slot in obj.material_slots:
        tree = slot.material.node_tree
        shader = shader_of(slot.material)
        node = next(n for n in tree.nodes if n.type == "TEX_IMAGE" and n.image == image)
        tree.links.new(node.outputs["Color"], shader.inputs["Base Color"])
    image.pack()
    print(f"texture {obj.name}: " + ("its painted colours" if attribute is not None else "its materials' colours") + " baked into a picture")
    return image


def solid(colour):
    """A small picture of one colour."""
    image = bpy.data.images.new("solid", 4, 4, alpha=True)
    image.pixels.foreach_set(np.tile(np.array(colour, np.float32), 16))
    return image


# Each mesh's colour map as raw pixels for OpenSix (it reads no PNG/JPEG).
textures = stem + "_textures"
os.makedirs(textures, exist_ok=True)
for obj in meshes:
    used = [slot.material for slot in obj.material_slots if slot.material is not None]
    image = next((i for i in map(colour_image, used) if i is not None), None)
    if image is None:
        attribute = painted(obj)
        colours = {tuple(round(c, 3) for c in base_colour(m)) for m in used}
        if attribute is not None or len(colours) > 1:
            image = bake(obj, attribute)
        elif colours:
            image = solid(next(iter(colours)))
    if image is None or image.size[0] == 0:
        continue
    width, height = image.size
    values = np.empty(width * height * 4, np.float32)
    image.pixels.foreach_get(values)
    rgba = (np.clip(values.reshape(height, width, 4)[::-1], 0, 1) * 255 + 0.5).astype(np.uint8)   # Blender keeps rows from the bottom
    with open(os.path.join(textures, obj.name + ".bgra"), "wb") as out:
        out.write(struct.pack("<II", width, height))
        out.write(rgba[:, :, [2, 1, 0, 3]].tobytes())
    print(f"texture {obj.name}: {image.name} {width}x{height}")
for image in bpy.data.images:
    if image.source == "FILE" and image.size[0] > 0 and not image.packed_file:
        image.pack()

# ------------------------------------------------------------------ what OpenSix plans the skeleton from

armatures = sorted({m.object for o in meshes for m in o.modifiers if m.type == "ARMATURE" and m.object} |
                   {o.parent for o in meshes if o.parent and o.parent.type == "ARMATURE"}, key=lambda a: a.name)


def armature_of(obj):
    mod = next((m for m in obj.modifiers if m.type == "ARMATURE" and m.object), None)
    if mod is not None:
        return mod.object
    return obj.parent if obj.parent and obj.parent.type == "ARMATURE" else None


scene = {"armatures": [], "meshes": []}
for arm in armatures:
    bones = list(arm.data.bones)
    index = {b.name: i for i, b in enumerate(bones)}
    weight = dict.fromkeys(index, 0.0)
    for obj in meshes:
        if armature_of(obj) is not arm:
            continue
        if obj.parent is arm and obj.parent_type == "BONE" and obj.parent_bone in weight:
            weight[obj.parent_bone] += len(obj.data.vertices)
        groups = {g.index: g.name for g in obj.vertex_groups if g.name in weight}
        for v in obj.data.vertices:
            for g in v.groups:
                if g.group in groups:
                    weight[groups[g.group]] += g.weight
    scene["armatures"].append({
        "name": arm.name,
        "bones": [{"name": b.name, "parent": index[b.parent.name] if b.parent else -1, "weight": weight[b.name]} for b in bones],
        "humanoid": {name: role for name, role in humanoid.items() if name in index},
    })
with open(stem + "_scene.bin", "wb") as out:
    for obj in meshes:
        mesh = obj.data
        mesh.calc_loop_triangles()
        co = np.empty(len(mesh.vertices) * 3, np.float32)
        mesh.vertices.foreach_get("co", co)
        world = np.array(obj.matrix_world, np.float32)
        co = (co.reshape(-1, 3) @ world[:3, :3].T + world[:3, 3]).astype(np.float32)
        triangles = np.empty(len(mesh.loop_triangles) * 3, np.int32)
        mesh.loop_triangles.foreach_get("vertices", triangles)
        arm = armature_of(obj)
        scene["meshes"].append({"name": obj.name, "armature": armatures.index(arm) if arm in armatures else -1, "offset": out.tell(),
                                "vertices": len(mesh.vertices), "triangles": len(mesh.loop_triangles)})
        out.write(co.tobytes())
        out.write(triangles.tobytes())
with open(stem + "_scene.json", "w", encoding="utf-8") as out:
    json.dump(scene, out, ensure_ascii=False)
print(f"imported {len(meshes)} meshes, {sum(len(m.data.vertices) for m in meshes)} vertices: {', '.join(m.name for m in meshes)}; "
      f"{len(armatures)} skeleton(s)")
os.makedirs(os.path.dirname(stem), exist_ok=True)
bpy.ops.wm.save_as_mainfile(filepath=stem + ".blend")
print(f"saved {stem}.blend")
