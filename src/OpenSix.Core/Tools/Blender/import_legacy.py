"""Read a Collada (.dae) or 3D Studio (.3ds) model into a .blend for the model porter's import_any.py: Blender 5 imports
neither any more. Meshes with their UVs, materials (colour, colour map) and, from Collada, the skeleton with its skin
weights, in Blender's Z-up space and metres.

    blender --background --python import_legacy.py -- <model.dae|.3ds> <out.blend>
"""
import math
import os
import struct
import sys
import urllib.parse
import xml.etree.ElementTree as ET

import bmesh
import bpy
from mathutils import Matrix, Vector

args = sys.argv[sys.argv.index("--") + 1:]
source, out = os.path.abspath(args[0]), os.path.abspath(args[1])
here = os.path.dirname(source)
for obj in list(bpy.data.objects):
    bpy.data.objects.remove(obj)


def find_picture(path):
    """A picture the model names: where it says, beside the model, or beside it by name alone (another PC's folder)."""
    if not path:
        return None
    path = urllib.parse.unquote(path.strip())
    if path.lower().startswith("file:"):
        path = path[5:].lstrip("/")
    candidates = [path, os.path.join(here, path), os.path.join(here, os.path.basename(path.replace("\\", "/")))]
    for candidate in candidates:
        if os.path.isfile(candidate):
            return os.path.abspath(candidate)
    want = os.path.basename(path.replace("\\", "/")).lower()
    for name in os.listdir(here):
        if name.lower() == want:
            return os.path.join(here, name)
    return None


def make_material(name, colour, picture):
    material = bpy.data.materials.new(name)
    material.use_nodes = True
    shader = next(n for n in material.node_tree.nodes if n.type == "BSDF_PRINCIPLED")
    if colour is not None:
        shader.inputs["Base Color"].default_value = (*colour[:3], 1)
    path = find_picture(picture)
    if path:
        node = material.node_tree.nodes.new("ShaderNodeTexImage")
        node.image = bpy.data.images.load(path, check_existing=True)
        material.node_tree.links.new(node.outputs["Color"], shader.inputs["Base Color"])
    elif picture:
        print(f"texture {picture} of {name} was not found beside the model")
    return material


def build_mesh(name, positions, faces, uvs, face_materials, materials, weld=False):
    """A mesh object: positions (Vectors), faces (vertex index lists), uvs (per corner, or None), a material index per face.
    Smooth, with edges sharper than 50 degrees kept sharp (the files' own normals aren't read). WELD: vertices in one
    place become one (3DS repeats them along UV seams; a skinned mesh's are kept, its weights go by vertex)."""
    mesh = bpy.data.meshes.new(name)
    mesh.from_pydata([tuple(p) for p in positions], [], faces)
    for material in materials:
        mesh.materials.append(material)
    if face_materials and materials:
        mesh.polygons.foreach_set("material_index", face_materials)
    if uvs is not None:
        layer = mesh.uv_layers.new(name="UVMap")
        flat = [c for uv in uvs for c in uv]
        if len(flat) == len(mesh.loops) * 2:
            layer.data.foreach_set("uv", flat)
    mesh.validate()
    if weld:
        bm = bmesh.new()
        bm.from_mesh(mesh)
        bmesh.ops.remove_doubles(bm, verts=bm.verts, dist=1e-6)
        bm.to_mesh(mesh)
        bm.free()
    mesh.shade_smooth()
    mesh.set_sharp_from_angle(angle=math.radians(50))
    obj = bpy.data.objects.new(name, mesh)
    bpy.context.scene.collection.objects.link(obj)
    return obj


# ------------------------------------------------------------------ Collada

def read_collada():
    tree = ET.parse(source)
    root = tree.getroot()
    for el in root.iter():
        if "}" in el.tag:
            el.tag = el.tag.split("}", 1)[1]
    ids = {el.get("id"): el for el in root.iter() if el.get("id")}

    def ref(url):
        return ids.get((url or "").lstrip("#"))

    def floats(el):
        return [float(v) for v in (el.text or "").split()] if el is not None else []

    def matrix16(values):
        return Matrix([values[0:4], values[4:8], values[8:12], values[12:16]])

    up = (root.findtext("asset/up_axis") or "Y_UP").strip()
    unit = root.find("asset/unit")
    metres = float(unit.get("meter", "1")) if unit is not None else 1.0
    if up == "Y_UP":
        axes = Matrix(((1, 0, 0, 0), (0, 0, -1, 0), (0, 1, 0, 0), (0, 0, 0, 1)))
    elif up == "X_UP":
        axes = Matrix(((0, -1, 0, 0), (0, 0, -1, 0), (1, 0, 0, 0), (0, 0, 0, 1)))
    else:
        axes = Matrix.Identity(4)
    convert = axes @ Matrix.Scale(metres, 4)

    def source_values(el):
        """A <source>: its values split into items (by its accessor's stride)."""
        array = el.find("float_array")
        if array is None:
            array = el.find("Name_array") if el.find("Name_array") is not None else el.find("IDREF_array")
            values = (array.text or "").split() if array is not None else []
        else:
            values = floats(array)
        accessor = el.find("technique_common/accessor")
        stride = int(accessor.get("stride", "1")) if accessor is not None else 1
        return [values[i:i + stride] for i in range(0, len(values) - stride + 1, stride)] if stride > 1 else values

    # Materials: <material> -> <effect> -> its diffuse colour or texture (through sampler and surface params, or an image directly).
    material_cache = {}

    def material_of(material_id):
        if material_id in material_cache:
            return material_cache[material_id]
        material_el = ids.get(material_id)
        colour, picture = None, None
        effect = ref(material_el.find("instance_effect").get("url")) if material_el is not None and material_el.find("instance_effect") is not None else None
        if effect is not None:
            params = {p.get("sid"): p for p in effect.iter("newparam")}
            diffuse = next((d for d in effect.iter("diffuse")), None)
            if diffuse is not None:
                if diffuse.find("color") is not None:
                    colour = floats(diffuse.find("color"))
                texture = diffuse.find("texture")
                if texture is not None:
                    name = texture.get("texture")
                    if name in params and params[name].find("sampler2D/source") is not None:
                        name = params[name].findtext("sampler2D/source")
                    if name in params and params[name].find("surface/init_from") is not None:
                        name = params[name].findtext("surface/init_from")
                    elif name in params and params[name].find("sampler2D/instance_image") is not None:
                        name = params[name].find("sampler2D/instance_image").get("url", "").lstrip("#")
                    image = ids.get(name)
                    if image is not None:
                        picture = image.findtext("init_from/ref") or image.findtext("init_from")
        label = material_el.get("name", material_id) if material_el is not None else material_id
        material_cache[material_id] = make_material(label, colour, picture)
        return material_cache[material_id]

    def geometry_parts(geometry, binding):
        """A <geometry>'s mesh: positions, faces, corner UVs, material per face, materials."""
        mesh = geometry.find("mesh")
        if mesh is None:
            return None
        sources = {s.get("id"): source_values(s) for s in mesh.findall("source")}
        vertices = mesh.find("vertices")
        position_source = next((i.get("source").lstrip("#") for i in vertices.findall("input") if i.get("semantic") == "POSITION"), None)
        positions = [Vector(p) for p in sources.get(position_source, [])]
        faces, uvs, face_materials, materials = [], [], [], []
        has_uv = False
        for prim in mesh:
            if prim.tag not in ("triangles", "polylist", "polygons"):
                continue
            inputs = prim.findall("input")
            stride = max(int(i.get("offset", "0")) for i in inputs) + 1
            vertex_offset = next(int(i.get("offset", "0")) for i in inputs if i.get("semantic") == "VERTEX")
            uv_input = next((i for i in inputs if i.get("semantic") == "TEXCOORD" and i.get("set", "0") in ("0", "1")), None)
            uv_values = sources.get(uv_input.get("source").lstrip("#")) if uv_input is not None else None
            uv_offset = int(uv_input.get("offset", "0")) if uv_input is not None else 0
            has_uv |= uv_values is not None
            symbol = prim.get("material")
            target = binding.get(symbol, symbol)
            materials.append(material_of(target) if target else make_material("material", None, None))
            index = len(materials) - 1
            polygons = []
            if prim.tag == "polygons":
                polygons = [[int(v) for v in (p.text or "").split()] for p in prim.findall("p")]
            else:
                p = [int(v) for v in (prim.findtext("p") or "").split()]
                counts = [int(v) for v in (prim.findtext("vcount") or "").split()] if prim.tag == "polylist" else [3] * (len(p) // (3 * stride))
                at = 0
                for count in counts:
                    polygons.append(p[at:at + count * stride])
                    at += count * stride
            for polygon in polygons:
                corners = [polygon[i:i + stride] for i in range(0, len(polygon) - stride + 1, stride)]
                if len(corners) < 3:
                    continue
                faces.append([c[vertex_offset] for c in corners])
                uvs.extend((uv_values[c[uv_offset]][0], uv_values[c[uv_offset]][1]) if uv_values and c[uv_offset] < len(uv_values) else (0.0, 0.0)
                           for c in corners)
                face_materials.append(index)
        return positions, faces, uvs if has_uv else None, face_materials, materials

    def local_matrix(node):
        m = Matrix.Identity(4)
        for el in node:
            if el.tag == "matrix":
                m = m @ matrix16(floats(el))
            elif el.tag == "translate":
                m = m @ Matrix.Translation(Vector(floats(el)[:3]))
            elif el.tag == "rotate":
                x, y, z, angle = floats(el)[:4]
                m = m @ Matrix.Rotation(math.radians(angle), 4, Vector((x, y, z)))
            elif el.tag == "scale":
                sx, sy, sz = floats(el)[:3]
                m = m @ Matrix.Diagonal((sx, sy, sz, 1))
        return m

    scene_el = ref(root.find("scene/instance_visual_scene").get("url")) if root.find("scene/instance_visual_scene") is not None else root.find("library_visual_scenes/visual_scene")
    if scene_el is None:
        raise SystemExit("The Collada file has no scene.")
    nodes, parent_of, world_of = [], {}, {}

    def walk(node, parent, world):
        world = world @ local_matrix(node)
        nodes.append(node)
        parent_of[node] = parent
        world_of[node] = world
        for child in node.findall("node"):
            walk(child, node, world)
        for inst in node.findall("instance_node"):
            target = ref(inst.get("url"))
            if target is not None:
                walk(target, node, world)

    for top in scene_el.findall("node"):
        walk(top, None, Matrix.Identity(4))

    # The joints: nodes marked as joints, and those a skin names (by sid, id or name).
    by_key = {}
    for node in nodes:
        for key in (node.get("sid"), node.get("id"), node.get("name")):
            if key:
                by_key.setdefault(key, node)
    joints = {n for n in nodes if n.get("type") == "JOINT"}
    bind_world = {}
    skins = []
    for node in nodes:
        for inst in node.findall("instance_controller"):
            controller = ref(inst.get("url"))
            skin = controller.find("skin") if controller is not None else None
            if skin is None:
                continue
            sources = {s.get("id"): source_values(s) for s in skin.findall("source")}
            joints_input = skin.find("joints")
            inputs = {i.get("semantic"): i.get("source").lstrip("#") for i in joints_input.findall("input")}
            names = sources.get(inputs.get("JOINT"), [])
            inverse = [matrix16(v) for v in sources.get(inputs.get("INV_BIND_MATRIX"), [])]
            skin_nodes = [by_key.get(n) for n in names]
            for joint, inv in zip(skin_nodes, inverse):
                if joint is not None:
                    joints.add(joint)
                    bind_world.setdefault(joint, inv.inverted_safe())
            skins.append((node, inst, skin, sources, skin_nodes))
    bone_name = {n: n.get("name") or n.get("sid") or n.get("id") or "bone" for n in joints}

    arm = None
    if joints:
        data = bpy.data.armatures.new("Armature")
        arm = bpy.data.objects.new("Armature", data)
        bpy.context.scene.collection.objects.link(arm)
        bpy.context.view_layer.objects.active = arm
        bpy.ops.object.mode_set(mode="EDIT")
        heads = {n: (convert @ bind_world.get(n, world_of[n])).to_translation() for n in joints}
        ordered = [n for n in nodes if n in joints]
        bones = {}
        for n in ordered:
            bones[n] = data.edit_bones.new(bone_name[n])
            bone_name[n] = bones[n].name
        for n in ordered:
            kids = [c for c in ordered if parent_of.get(c) is n]
            head = heads[n]
            parent = parent_of.get(n)
            while parent is not None and parent not in joints:
                parent = parent_of.get(parent)
            if kids and (heads[kids[0]] - head).length > 1e-5:
                tail = heads[kids[0]]
            elif parent is not None and (head - heads[parent]).length > 1e-5:
                tail = head + (head - heads[parent]).normalized() * 0.5 * (head - heads[parent]).length
            else:
                tail = head + Vector((0, 0, 0.05))
            bones[n].head, bones[n].tail = head, tail
            if parent is not None:
                bones[n].parent = bones[parent]
        bpy.ops.object.mode_set(mode="OBJECT")

    def binding_of(inst):
        return {m.get("symbol"): m.get("target", "").lstrip("#") for m in inst.iter("instance_material")}

    count = 0
    for node in nodes:
        for inst in node.findall("instance_geometry"):
            geometry = ref(inst.get("url"))
            parts = geometry_parts(geometry, binding_of(inst)) if geometry is not None else None
            if parts:
                positions, faces, uvs, face_materials, materials = parts
                world = convert @ world_of[node]
                build_mesh(node.get("name") or geometry.get("name") or "mesh", [world @ p for p in positions], faces, uvs,
                           face_materials, materials)
                count += 1
    for node, inst, skin, sources, skin_nodes in skins:
        geometry = ref(skin.get("source"))
        parts = geometry_parts(geometry, binding_of(inst)) if geometry is not None else None
        if not parts:
            continue
        positions, faces, uvs, face_materials, materials = parts
        shape_el = skin.find("bind_shape_matrix")
        shape = matrix16(floats(shape_el)) if shape_el is not None else Matrix.Identity(4)
        obj = build_mesh(node.get("name") or geometry.get("name") or "mesh", [convert @ shape @ p for p in positions], faces, uvs,
                         face_materials, materials)
        count += 1
        weights_el = skin.find("vertex_weights")
        inputs = {i.get("semantic"): (int(i.get("offset", "0")), i.get("source").lstrip("#")) for i in weights_el.findall("input")}
        stride = max(o for o, _ in inputs.values()) + 1
        weight_values = sources.get(inputs["WEIGHT"][1], [])
        counts = [int(v) for v in (weights_el.findtext("vcount") or "").split()]
        v = [int(x) for x in (weights_el.findtext("v") or "").split()]
        groups = {}
        at = 0
        for vertex, n in enumerate(counts):
            for k in range(n):
                pair = v[at + k * stride:at + (k + 1) * stride]
                joint = skin_nodes[pair[inputs["JOINT"][0]]] if pair[inputs["JOINT"][0]] >= 0 else None
                weight = float(weight_values[pair[inputs["WEIGHT"][0]]])
                if joint is None or weight <= 0 or vertex >= len(obj.data.vertices):
                    continue
                name = bone_name[joint]
                group = groups.get(name) or obj.vertex_groups.new(name=name)
                groups[name] = group
                group.add([vertex], weight, "REPLACE")
            at += n * stride
        if arm is not None:
            obj.modifiers.new("Armature", "ARMATURE").object = arm
            obj.parent = arm
    print(f"read {count} meshes and {len(joints)} joints from the Collada file ({up}, {metres} m a unit)")


# ------------------------------------------------------------------ 3D Studio

def read_3ds():
    with open(source, "rb") as f:
        data = f.read()

    def chunks(start, end):
        while start + 6 <= end:
            kind, length = struct.unpack_from("<HI", data, start)
            if length < 6:
                return
            yield kind, start + 6, min(start + length, end)
            start += length

    def text(at):
        stop = data.index(b"\0", at)
        return data[at:stop].decode("latin-1"), stop + 1

    def colour(start, end):
        for kind, a, _ in chunks(start, end):
            if kind == 0x0010 or kind == 0x0013:
                return list(struct.unpack_from("<3f", data, a))
            if kind == 0x0011 or kind == 0x0012:
                return [c / 255 for c in data[a:a + 3]]
        return None

    if struct.unpack_from("<H", data, 0)[0] != 0x4D4D:
        raise SystemExit("It isn't a 3D Studio file.")
    materials, objects = {}, []
    for kind, a, b in chunks(6, len(data)):
        if kind != 0x3D3D:
            continue
        for kind2, a2, b2 in chunks(a, b):
            if kind2 == 0xAFFF:
                name, diffuse, picture = "material", None, None
                for kind3, a3, b3 in chunks(a2, b2):
                    if kind3 == 0xA000:
                        name = text(a3)[0]
                    elif kind3 == 0xA020:
                        diffuse = colour(a3, b3)
                    elif kind3 == 0xA200:
                        for kind4, a4, _ in chunks(a3, b3):
                            if kind4 == 0xA300:
                                picture = text(a4)[0]
                materials[name] = (diffuse, picture)
            elif kind2 == 0x4000:
                name, at = text(a2)
                for kind3, a3, b3 in chunks(at, b2):
                    if kind3 != 0x4100:
                        continue
                    positions, faces, uvs, groups = [], [], None, []
                    for kind4, a4, b4 in chunks(a3, b3):
                        if kind4 == 0x4110:
                            n = struct.unpack_from("<H", data, a4)[0]
                            values = struct.unpack_from(f"<{n * 3}f", data, a4 + 2)
                            positions = [Vector(values[i:i + 3]) for i in range(0, n * 3, 3)]
                        elif kind4 == 0x4140:
                            n = struct.unpack_from("<H", data, a4)[0]
                            values = struct.unpack_from(f"<{n * 2}f", data, a4 + 2)
                            uvs = [values[i:i + 2] for i in range(0, n * 2, 2)]
                        elif kind4 == 0x4120:
                            n = struct.unpack_from("<H", data, a4)[0]
                            values = struct.unpack_from(f"<{n * 4}H", data, a4 + 2)
                            faces = [list(values[i:i + 3]) for i in range(0, n * 4, 4)]
                            for kind5, a5, _ in chunks(a4 + 2 + n * 8, b4):
                                if kind5 == 0x4130:
                                    group, at5 = text(a5)
                                    m = struct.unpack_from("<H", data, at5)[0]
                                    groups.append((group, struct.unpack_from(f"<{m}H", data, at5 + 2)))
                    objects.append((name, positions, faces, uvs, groups))
    made = {}
    for name, positions, faces, uvs, groups in objects:
        if not faces:
            continue
        names = [g for g, _ in groups]
        face_materials = [0] * len(faces)
        for index, (_, members) in enumerate(groups):
            for face in members:
                if face < len(faces):
                    face_materials[face] = index
        for group in names:
            if group not in made:
                diffuse, picture = materials.get(group, (None, None))
                made[group] = make_material(group, diffuse, picture)
        corner_uvs = [tuple(uvs[v]) for face in faces for v in face] if uvs and len(uvs) == len(positions) else None
        build_mesh(name, positions, faces, corner_uvs, face_materials, [made[g] for g in names], weld=True)
    print(f"read {len(objects)} objects and {len(materials)} materials from the 3D Studio file")


extension = os.path.splitext(source)[1].lower()
if extension == ".dae":
    read_collada()
elif extension == ".3ds":
    read_3ds()
else:
    raise SystemExit(f"import_legacy.py reads .dae and .3ds files, not {extension}")
os.makedirs(os.path.dirname(out), exist_ok=True)
bpy.ops.wm.save_as_mainfile(filepath=out)
print(f"saved {out}")
