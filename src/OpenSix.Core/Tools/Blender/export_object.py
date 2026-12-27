"""Read a model file as one still object for the object porter (Gta6ObjectModelFile): FBX, glTF/GLB, VRM, .blend, OBJ,
USD/USDZ, PLY and STL (Collada and 3DS come as a .blend from import_legacy.py).

What is visible is taken as it is displayed: modifiers, poses, curves, text and instances. Each material becomes plain
pictures, whatever its nodes do: colour with see-through, normal map (green down), and metalness, roughness. One that only
needs texture coordinates is baked on a flat square, so that tiling pictures stay sharp; one that depends on the mesh
(painted colours, patterns in space) on the mesh itself, unwrapped anew.

    blender --background --disable-autoexec --python export_object.py -- <model file> <output stem> <folder of its textures> [<longest side in metres>]

Writes <stem>.json and <stem>.bin: per geometry, f32 position, normal and texture coordinate (v down) of each vertex, then
i32 vertex indices of each triangle; per picture, its RGBA rows from the top.
"""
import json
import math
import os
import shutil
import sys

import bmesh
import bpy
import numpy as np
from mathutils import Matrix, Vector

args = sys.argv[sys.argv.index("--") + 1:]
source, stem, folder = (os.path.abspath(a) for a in args[:3])
wanted_size = float(args[3]) if len(args) > 3 else 0
extension = os.path.splitext(source)[1].lower()

SHAPES = {"MESH", "CURVE", "SURFACE", "META", "FONT"}
MOST_TRIANGLES = 50000
LEAST_MAP, MOST_MAP, PATTERN_MAP = 16, 2048, 1024
notes = []


def note(text):
    notes.append(text)
    print("NOTE " + text)


# ------------------------------------------------------------------ import

if extension == ".blend":
    bpy.ops.wm.open_mainfile(filepath=source, load_ui=False, use_scripts=False)
else:
    for old in list(bpy.data.objects):
        bpy.data.objects.remove(old)
    if extension == ".fbx":
        bpy.ops.import_scene.fbx(filepath=source)
    elif extension in (".glb", ".gltf"):
        bpy.ops.import_scene.gltf(filepath=source)
    elif extension == ".vrm":   # glTF binary with the avatar's extensions: Blender reads it as .glb
        shutil.copyfile(source, stem + "_vrm.glb")
        bpy.ops.import_scene.gltf(filepath=stem + "_vrm.glb")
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
scene, layer = bpy.context.scene, bpy.context.view_layer

# Files without normals come all flat: smooth, with edges sharper than 50 degrees kept sharp. STL's triangles share no corners.
if extension in (".stl", ".ply", ".obj"):
    for obj in [o for o in layer.objects if o.type == "MESH" and len(o.data.polygons)]:
        if extension == ".stl":
            bm = bmesh.new()
            bm.from_mesh(obj.data)
            bmesh.ops.remove_doubles(bm, verts=bm.verts, dist=1e-6)
            bm.to_mesh(obj.data)
            bm.free()
        if not any(p.use_smooth for p in obj.data.polygons) and not obj.data.has_custom_normals:
            obj.data.shade_smooth()
            obj.data.set_sharp_from_angle(angle=math.radians(50))

# A picture whose file isn't where the model says (another PC's folder): the one of that name near the model.
lost = [i for i in bpy.data.images if i.source == "FILE" and not i.packed_file and i.size[0] == 0]
near = {}
for root, folders, files in os.walk(folder) if lost else ():
    if len(os.path.relpath(root, folder).split(os.sep)) > 3 or len(near) > 20000:   # a loose file can lie among anything
        folders.clear()
    for file in files:
        near.setdefault(file.lower(), os.path.join(root, file))
for image in lost:
    name = os.path.basename(image.filepath.replace("\\", "/")).lower()
    if name in near:
        image.filepath = near[name]
        image.reload()

# ------------------------------------------------------------------ what is displayed

bone_shapes = {pb.custom_shape for o in bpy.data.objects if o.type == "ARMATURE" for pb in o.pose.bones if pb.custom_shape}
to_metres = scene.unit_settings.scale_length if extension == ".blend" and scene.unit_settings.system != "NONE" else 1


def snapshot():
    """A mesh of each displayed object as it looks (its own copy), with its place and materials."""
    graph = bpy.context.evaluated_depsgraph_get()
    taken, hidden = [], set()
    for instance in graph.object_instances:
        shown = instance.object
        owner = instance.parent.original if instance.is_instance and instance.parent else shown.original
        if shown.type not in SHAPES or not instance.show_self or shown.original in bone_shapes or not owner.visible_get():
            continue
        if extension == ".blend" and owner.hide_render:   # displayed to work with, and not part of the picture
            hidden.add(owner.name)
            continue
        mesh = bpy.data.meshes.new_from_object(shown, preserve_all_data_layers=True, depsgraph=graph)
        if mesh is None or len(mesh.polygons) == 0:
            continue
        slots = [slot.material.original if slot.material else None for slot in shown.material_slots]
        taken.append((shown.original.name, mesh, instance.matrix_world.copy(), slots or [m.original if m else None for m in mesh.materials]))
    if hidden:
        note("not in the object, as Blender leaves them out of a render: " + ", ".join(sorted(hidden)))
    return taken


pieces = snapshot()
if not pieces:
    raise SystemExit("Nothing to import: the file has no visible model with faces.")
total = 0
for _, mesh, _, _ in pieces:
    mesh.calc_loop_triangles()
    total += len(mesh.loop_triangles)

for other in bpy.data.objects:   # nothing else has to be ready for a bake
    other.hide_render = True

if total > MOST_TRIANGLES:
    slim = []
    for name, mesh, place, slots in pieces:
        carrier = bpy.data.objects.new("slim", mesh)
        scene.collection.objects.link(carrier)
        modifier = carrier.modifiers.new("slim", "DECIMATE")
        modifier.ratio = MOST_TRIANGLES / total
        graph = bpy.context.evaluated_depsgraph_get()
        slim.append((name, bpy.data.meshes.new_from_object(carrier.evaluated_get(graph), preserve_all_data_layers=True, depsgraph=graph), place, slots))
        bpy.data.objects.remove(carrier)
    pieces = [piece for piece in slim if len(piece[1].polygons)]
    note(f"{total:,} triangles are too many for a prop: thinned out to about {MOST_TRIANGLES:,}")

corners = []
for _, mesh, place, _ in pieces:
    co = np.empty(len(mesh.vertices) * 3, np.float32)
    mesh.vertices.foreach_get("co", co)
    world = np.array(place, np.float64)
    points = co.reshape(-1, 3) @ world[:3, :3].T + world[:3, 3]
    corners += [points.min(axis=0), points.max(axis=0)]
low, high = np.min(corners, axis=0) * to_metres, np.max(corners, axis=0) * to_metres
longest = float((high - low).max())
if longest <= 0:
    raise SystemExit("The model has no size.")
factor = to_metres * (wanted_size / longest if wanted_size else 1)
low, high = low * factor / to_metres, high * factor / to_metres
size = high - low
# The origin is where the object is put: kept when it lies in or at the model.
move = np.zeros(3)
if np.any(low > size.max() * 0.1) or np.any(high < -size.max() * 0.1):
    move = -np.array([(low[0] + high[0]) / 2, (low[1] + high[1]) / 2, low[2]])
    note("the model lies away from its file's origin: the middle of its underside is the origin now")
fit = Matrix.Translation(Vector(move)) @ Matrix.Scale(factor, 4)

# ------------------------------------------------------------------ materials

PATTERNS = {"TEX_NOISE", "TEX_VORONOI", "TEX_WAVE", "TEX_MAGIC", "TEX_CHECKER", "TEX_BRICK", "TEX_GRADIENT", "TEX_WHITE_NOISE", "TEX_GABOR"}
ON_THE_MESH = {"VERTEX_COLOR", "ATTRIBUTE", "NEW_GEOMETRY", "OBJECT_INFO", "PARTICLE_INFO", "HAIR_INFO", "AMBIENT_OCCLUSION", "BEVEL", "WIREFRAME"}
# What can make a picture not repeat with its texture coordinates.
UNEVEN = PATTERNS | {"MAPPING", "VECT_MATH", "VECTOR_ROTATE", "SEPXYZ", "TEX_ENVIRONMENT"}


def plain_material(name, colour, attribute=None):
    material = bpy.data.materials.new(name)
    if material.node_tree is None:
        material.use_nodes = True
    shader = next(n for n in material.node_tree.nodes if n.type == "BSDF_PRINCIPLED")
    shader.inputs["Base Color"].default_value = colour
    if attribute is not None:
        node = material.node_tree.nodes.new("ShaderNodeVertexColor")
        node.layer_name = attribute
        material.node_tree.links.new(node.outputs["Color"], shader.inputs["Base Color"])
    return material


def output_of(tree):
    outputs = [n for n in tree.nodes if n.type == "OUTPUT_MATERIAL"]
    return next((n for n in outputs if n.is_active_output), outputs[0] if outputs else None)


def upstream(tree, start):
    """The nodes that lead to a node, and all of the groups among them."""
    seen, todo = [], [start]
    while todo:
        node = todo.pop()
        if node in seen:
            continue
        seen.append(node)
        todo += [link.from_node for socket in node.inputs for link in socket.links]
        if node.type == "GROUP" and node.node_tree:
            todo += list(node.node_tree.nodes)
    return seen


class Look:
    """A material taken apart: where its colour, see-through, metalness, roughness and glow come from."""

    def __init__(self, material):
        self.name = material.name
        self.material = material.copy()   # changed for the bakes
        self.tree = self.material.node_tree
        self.output = output_of(self.tree) if self.tree else None
        surface = self.output.inputs["Surface"].links if self.output else None
        if not surface:
            self.material = plain_material(material.name, tuple(material.diffuse_color))
            self.tree = self.material.node_tree
            self.output = output_of(self.tree)
            surface = self.output.inputs["Surface"].links
        self.end = surface[0].from_socket
        self.nodes = upstream(self.tree, self.output)
        self.opacity = None   # (socket, turned round)
        shader = surface[0].from_node
        if shader.type == "MIX_SHADER":   # the older way to cut something out
            sides = [link.from_node for socket in shader.inputs[1:] for link in socket.links]
            if len(sides) == 2 and "BSDF_TRANSPARENT" in (sides[0].type, sides[1].type):
                clear_first = sides[0].type == "BSDF_TRANSPARENT"
                self.opacity = (shader.inputs[0], not clear_first)
                shader = sides[1 if clear_first else 0]
        self.shader = shader if shader.type == "BSDF_PRINCIPLED" else None
        if self.shader and self.opacity is None:
            self.opacity = (self.shader.inputs["Alpha"], False)
        pictures = [n.image for n in self.nodes if n.type == "TEX_IMAGE" and n.image]
        self.missing = sorted({os.path.basename(i.filepath) or i.name for i in pictures if i.size[0] == 0})
        self.pictures = [i for i in pictures if i.size[0] > 0]
        # A normal map read as a colour picture would tilt the whole surface.
        for node in [n for n in self.nodes if n.type == "NORMAL_MAP"]:
            for link in node.inputs["Color"].links:
                if link.from_node.type == "TEX_IMAGE" and link.from_node.image:
                    link.from_node.image.colorspace_settings.is_data = True
        self.varies = any(n.type.startswith("TEX_") or n.type in ON_THE_MESH for n in self.nodes)
        self.maps = [n.uv_map for n in self.nodes if n.type == "UVMAP" and n.uv_map]
        self.on_the_mesh = len(set(self.maps)) > 1 or any(
            n.type in ON_THE_MESH
            or n.type == "TEX_COORD" and any(s.is_linked and s.name != "UV" for s in n.outputs)
            or n.type in PATTERNS and not n.inputs["Vector"].is_linked
            or n.type == "TEX_IMAGE" and n.projection != "FLAT" for n in self.nodes)
        self.uneven = any(n.type in UNEVEN or n.type == "TEX_IMAGE" and n.extension != "REPEAT" for n in self.nodes)

    def layer(self, mesh):
        """The texture coordinates of a mesh that it uses, by name."""
        if self.maps and self.maps[0] in mesh.uv_layers:
            return self.maps[0]
        return next((uv.name for uv in mesh.uv_layers if uv.active_render), mesh.uv_layers[0].name if mesh.uv_layers else None)


looks = {}


def look_of(mesh, slots, index):
    material = slots[index] if index < len(slots) else None
    if material is None:
        paint = mesh.color_attributes[mesh.color_attributes.render_color_index].name if len(mesh.color_attributes) else None
        key = ("", paint)
        if key not in looks:
            looks[key] = Look(plain_material("painted" if paint else "plain", (0.5, 0.5, 0.5, 1), paint))
        return looks[key]
    if material.name_full not in looks:
        looks[material.name_full] = Look(material)
    return looks[material.name_full]


# ------------------------------------------------------------------ geometry

class Part:
    """The triangles of one mesh with one material."""

    def __init__(self, mesh, place, look, name):
        self.look, self.name, self.mesh, self.place = look, name, mesh, place
        self.positions = self.normals = self.uvs = None


def read(part, uv_layer):
    """The corners of the part's triangles, placed: position, normal, texture coordinate."""
    mesh = part.mesh
    mesh.calc_loop_triangles()
    count = len(mesh.loop_triangles)
    loops, vertices, materials = (np.empty(count * n, np.int32) for n in (3, 3, 1))
    mesh.loop_triangles.foreach_get("loops", loops)
    mesh.loop_triangles.foreach_get("vertices", vertices)
    mesh.loop_triangles.foreach_get("material_index", materials)
    mine = np.repeat(np.isin(materials, part.indices), 3)
    loops, vertices = loops[mine], vertices[mine]
    co = np.empty(len(mesh.vertices) * 3, np.float32)
    mesh.vertices.foreach_get("co", co)
    normals = np.empty(len(mesh.loops) * 3, np.float32)
    mesh.corner_normals.foreach_get("vector", normals)
    world = np.array(fit @ part.place, np.float64)
    turn = world[:3, :3]
    part.positions = co.reshape(-1, 3)[vertices] @ turn.T + world[:3, 3]
    flipped = np.linalg.det(turn) < 0
    try:
        across = np.linalg.inv(turn)
    except np.linalg.LinAlgError:   # squashed flat
        across = turn.T
    part.normals = normals.reshape(-1, 3)[loops] @ across
    part.normals /= np.maximum(np.linalg.norm(part.normals, axis=1, keepdims=True), 1e-12)
    uvs = np.zeros((len(mesh.loops), 2), np.float32)
    if uv_layer:
        flat = np.empty(len(mesh.loops) * 2, np.float32)
        mesh.uv_layers[uv_layer].uv.foreach_get("vector", flat)
        uvs = flat.reshape(-1, 2)
    part.uvs = uvs[loops].astype(np.float64)
    if flipped:
        for name in ("positions", "normals", "uvs"):
            setattr(part, name, getattr(part, name).reshape(-1, 3, getattr(part, name).shape[1])[:, ::-1].reshape(-1, getattr(part, name).shape[1]))


def metres_per_uv(parts):
    """How long a whole texture is on the parts, the middle one of their triangles'."""
    lengths = []
    for part in parts:
        p, t = part.positions.reshape(-1, 3, 3), part.uvs.reshape(-1, 3, 2)
        area = np.linalg.norm(np.cross(p[:, 1] - p[:, 0], p[:, 2] - p[:, 0]), axis=1)
        a, b = t[:, 1] - t[:, 0], t[:, 2] - t[:, 0]
        flat = np.abs(a[:, 0] * b[:, 1] - a[:, 1] * b[:, 0])
        good = (flat > 1e-10) & (area > 1e-12)
        lengths.append(np.sqrt(area[good] / flat[good]))
    lengths = np.concatenate(lengths)
    return float(np.median(lengths)) if len(lengths) else 1


# ------------------------------------------------------------------ bakes

def begin_bakes():
    scene.render.engine = "CYCLES"
    scene.cycles.device = "CPU"
    scene.cycles.samples = 1
    scene.cycles.use_denoising = False


def flat_square(look, low_uv, high_uv, length):
    """A square whose texture coordinates run over the given range, as large as that is on the model."""
    (u0, v0), (u1, v1) = low_uv, high_uv
    mesh = bpy.data.meshes.new("square")
    wide, tall = (u1 - u0) * length, (v1 - v0) * length
    mesh.from_pydata([(0, 0, 0), (wide, 0, 0), (wide, tall, 0), (0, tall, 0)], [], [(0, 1, 2, 3)])
    own = mesh.uv_layers.new(name=look.maps[0] if look.maps else "own")
    target = mesh.uv_layers.new(name="target")
    for i, (u, v) in enumerate([(0, 0), (1, 0), (1, 1), (0, 1)]):
        own.uv[i].vector = (u0 + u * (u1 - u0), v0 + v * (v1 - v0))
        target.uv[i].vector = (u, v)
    own.active_render = True
    return mesh


def unwrapped(part):
    """The part's own faces with fresh texture coordinates ("target") beside the ones its material uses."""
    mesh = part.mesh.copy()
    mesh.use_auto_texspace = False   # patterns stay where the whole mesh has them
    bm = bmesh.new()
    bm.from_mesh(mesh)
    bmesh.ops.delete(bm, geom=[f for f in bm.faces if f.material_index not in part.indices], context="FACES")
    for face in bm.faces:
        face.material_index = 0
    bm.to_mesh(mesh)
    bm.free()
    shown = part.look.layer(mesh)
    while len(mesh.uv_layers) > 7:
        mesh.uv_layers.remove(next(uv for uv in reversed(mesh.uv_layers) if uv.name != shown))
    mesh.uv_layers.new(name="target")
    if shown:
        mesh.uv_layers[shown].active_render = True
    mesh.uv_layers.active = mesh.uv_layers["target"]
    return mesh


class Bench:
    """Bakes one material on one mesh, whose "target" coordinates the pictures are laid out by; so many times finer, then averaged."""

    def __init__(self, look, mesh, place, width, height, finer, unwrap):
        self.look, self.width, self.height, self.finer = look, width, height, finer
        mesh.materials.clear()
        mesh.materials.append(look.material)
        self.object = bpy.data.objects.new("bake", mesh)
        self.object.matrix_world = place
        scene.collection.objects.link(self.object)
        for other in list(bpy.context.selected_objects):
            other.select_set(False)
        self.object.select_set(True)
        layer.objects.active = self.object
        if unwrap:
            bpy.ops.object.mode_set(mode="EDIT")
            bpy.ops.mesh.select_all(action="SELECT")
            bpy.ops.uv.smart_project(island_margin=0.003)
            bpy.ops.object.mode_set(mode="OBJECT")
        self.target = look.tree.nodes.new("ShaderNodeTexImage")
        self.emission = look.tree.nodes.new("ShaderNodeEmission")
        self.end = look.output.inputs["Surface"]

    def close(self):
        self.look.tree.nodes.remove(self.target)
        self.look.tree.nodes.remove(self.emission)
        mesh = self.object.data
        bpy.data.objects.remove(self.object)
        return mesh

    def run(self, kind, **options):
        """One bake as linear RGB, rows from the top."""
        wide, tall = self.width * self.finer, self.height * self.finer
        image = bpy.data.images.new("bake", wide, tall, alpha=False, float_buffer=True, is_data=True)
        self.target.image = image
        for node in self.look.tree.nodes:
            node.select = False
        self.target.select = True
        self.look.tree.nodes.active = self.target
        bpy.ops.object.bake(type=kind, margin=8 * self.finer, use_clear=True, uv_layer="target", **options)
        values = np.empty(wide * tall * 4, np.float32)
        image.pixels.foreach_get(values)
        bpy.data.images.remove(image)
        rows = values.reshape(tall, wide, 4)[::-1, :, :3]
        return rows.reshape(self.height, self.finer, self.width, self.finer, 3).mean(axis=(1, 3))

    def value(self, socket):
        """What an input is given, as a picture, or as a single pixel when it is the same everywhere."""
        links = socket.links
        if not links:
            value = socket.default_value
            return np.full((1, 1, 3), value, np.float32) if isinstance(value, float) else np.array(value, np.float32)[:3].reshape(1, 1, 3)
        tree = self.look.tree
        tree.links.new(links[0].from_socket, self.emission.inputs["Color"])
        tree.links.new(self.emission.outputs[0], self.end)
        baked = self.run("EMIT")
        tree.links.new(self.look.end, self.end)
        return baked


def srgb(linear):
    linear = np.clip(linear, 0, 1)
    return np.where(linear <= 0.0031308, linear * 12.92, 1.055 * np.power(linear, 1 / 2.4) - 0.055)


def bake(look, mesh, place, width, height, finer, unwrap=False):
    """The material's pictures (a pixel for what is the same everywhere) and what kind of surface it is."""
    bench = Bench(look, mesh, place, width, height, finer, unwrap)
    shader = look.shader
    if shader:
        colour = bench.value(shader.inputs["Base Color"])
        rough, metal = bench.value(shader.inputs["Roughness"])[..., :1], bench.value(shader.inputs["Metallic"])[..., :1]
        glow = bench.value(shader.inputs["Emission Color"]) * bench.value(shader.inputs["Emission Strength"])
        through = shader.inputs["Transmission Weight"]
        clear = 0 if through.is_linked else through.default_value
    else:
        colour = bench.run("DIFFUSE", pass_filter={"COLOR"})
        if colour.max() < 0.01:
            colour = bench.run("GLOSSY", pass_filter={"COLOR"})
        rough, metal = bench.run("ROUGHNESS")[..., :1], np.zeros((1, 1, 1), np.float32)
        glow, clear = bench.run("EMIT"), 0
    alpha = np.ones((1, 1, 1), np.float32)
    if look.opacity:
        socket, turned = look.opacity
        alpha = np.clip(bench.value(socket)[..., :1], 0, 1)
        alpha = 1 - alpha if turned else alpha
    alpha = alpha * (1 - 0.75 * min(max(clear, 0), 1))
    normal = None
    if any(n.type in ("NORMAL_MAP", "BUMP") for n in look.nodes):
        normal = bench.run("NORMAL", normal_space="TANGENT", normal_r="POS_X", normal_g="NEG_Y", normal_b="POS_Z")
        if np.abs(normal - (0.5, 0.5, 1)).max() < 0.01:
            normal = None

    glows = bool((glow.max(axis=-1) > 0.05).mean() > 0.5)
    if glows:
        colour = glow / max(1, float(glow.max()))   # the colour map is what glows
    elif glow.max() > 0.05:
        note(f"material {look.name}: only parts of it glow, which is lost")
    if alpha.min() > 0.98:
        kind = "opaque"
    else:
        kind = "cutout" if ((alpha > 0.1) & (alpha < 0.9)).mean() < 0.1 else "alpha"

    def joined(*channels):
        shape = np.broadcast_shapes(*(c.shape[:2] for c in channels))
        return np.concatenate([np.broadcast_to(c, (*shape, c.shape[2])) for c in channels], axis=2)

    solid = np.ones((1, 1, 1), np.float32)
    maps = {"colour": joined(srgb(colour), alpha), "surface": joined(np.clip(metal, 0, 1), np.clip(rough, 0, 1), solid, solid)}
    if normal is not None:
        maps["normal"] = joined(normal, solid)
    return bench.close(), maps, kind, glows


def power(length):
    return int(min(max(2 ** round(math.log2(max(length, 1))), LEAST_MAP), MOST_MAP))


# ------------------------------------------------------------------ all of it

result = {"materials": [], "geometries": [], "notes": notes}
begin_bakes()
parts = []
for name, mesh, place, slots in pieces:
    used = np.empty(len(mesh.polygons), np.int32)
    mesh.polygons.foreach_get("material_index", used)
    by_look = {}
    for index in np.unique(used):
        by_look.setdefault(id(look_of(mesh, slots, int(index))), (look_of(mesh, slots, int(index)), []))[1].append(int(index))
    for look, indices in by_look.values():
        part = Part(mesh, place, look, name)
        part.indices = indices
        parts.append(part)

with open(stem + ".bin", "wb") as out:
    def add_material(look, maps, kind, glows):
        entry = {"name": look.name, "kind": kind, "glows": glows, "maps": {}}
        for role, picture in maps.items():
            pixels = (np.clip(picture, 0, 1) * 255 + 0.5).astype(np.uint8)
            if pixels.shape[0] == 1:
                pixels = np.tile(pixels, (LEAST_MAP, LEAST_MAP, 1))
            entry["maps"][role] = {"offset": out.tell(), "width": pixels.shape[1], "height": pixels.shape[0]}
            out.write(pixels.tobytes())
        result["materials"].append(entry)
        return len(result["materials"]) - 1

    def add_geometry(material, some):
        rows = np.concatenate([np.concatenate([p.positions, p.normals, p.uvs * (1, -1) + (0, 1)], axis=1) for p in some]).astype(np.float32)
        rows += 0.0   # no negative zeros
        _, first, places = np.unique(rows.view(np.dtype((np.void, rows.shape[1] * 4))).ravel(), return_index=True, return_inverse=True)
        result["geometries"].append({"material": material, "offset": out.tell(), "vertices": len(first), "triangles": len(rows) // 3})
        out.write(rows[first].tobytes())
        out.write(places.astype(np.int32).tobytes())

    for look in looks.values():
        mine = [part for part in parts if part.look is look]
        if not mine:
            continue
        if look.missing:
            note(f"material {look.name}: pictures that are not with the model: {', '.join(look.missing)}")
        on_the_mesh = [p for p in mine if look.varies and (look.on_the_mesh or look.layer(p.mesh) is None)]
        flat = [p for p in mine if p not in on_the_mesh]
        if flat:
            for part in flat:
                read(part, look.layer(part.mesh))
            uvs = np.concatenate([part.uvs for part in flat])
            start, end = np.zeros(2), np.ones(2)
            if look.uneven and (uvs.min() < -0.001 or uvs.max() > 1.001):
                start, end = uvs.min(axis=0), np.maximum(uvs.max(axis=0), uvs.min(axis=0) + 1e-3)
                for part in flat:
                    part.uvs = (part.uvs - start) / (end - start)
            across, down = (max((i.size[axis] for i in look.pictures), default=PATTERN_MAP) * (end - start)[axis] for axis in (0, 1))
            # As large as it is in the file, which is what the depth of a bump goes by.
            square = flat_square(look, start, end, metres_per_uv(flat) / factor)
            # Reading between four of a picture's pixels averages twice its size away; the bake does the rest.
            finer = 2 if across > power(across) * 2.1 or down > power(down) * 2.1 else 1
            _, maps, kind, glows = bake(look, square, Matrix.Identity(4), power(across), power(down), finer)
            add_geometry(add_material(look, maps, kind, glows), flat)
        for part in on_the_mesh:
            across = MOST_MAP if len(part.mesh.polygons) > 50000 else PATTERN_MAP
            place = part.place
            own, maps, kind, glows = bake(look, unwrapped(part), place, across, across, 1, unwrap=True)
            part.mesh, part.indices = own, [0]
            read(part, "target")
            add_geometry(add_material(look, maps, kind, glows), [part])

result["size"] = [round(float(s), 4) for s in size]
result["objects"] = sorted({name for name, _, _, _ in pieces})
result["scaled"] = bool(wanted_size)
with open(stem + ".json", "w", encoding="utf-8") as out:
    json.dump(result, out, ensure_ascii=False)
print(f"exported {len(result['objects'])} objects, {len(result['materials'])} materials, {sum(g['triangles'] for g in result['geometries'])} triangles")
