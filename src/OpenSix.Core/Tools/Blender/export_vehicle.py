"""Import a GTA V vehicle (.yft, through Sollumz) and write its visible meshes for OpenSix's vehicle port: one part per
mesh object and material, with the bone it moves with, the material's GTA V shader and its vertices in the vehicle's
space (GTA's axes, as Sollumz imports them). Collision, and the wheels and hubs unless asked, are left out (the
donor's own wheels stay).

    blender --background --python export_vehicle.py -- <model.yft> <output stem> [--wheels] [--atlas <size>]
        [--no-ao] [--ao-distance <m>] [--ao-samples <n>]

The model's textures come from the .ytd files beside it. Everything but body paint and glass (trim, chrome, lights,
interior, badges) is given one shared texture layout and its look baked into one colour map, <stem>_atlas.bgra (u32 width,
u32 height, then BGRA rows from the top); those parts are "textured" and carry the atlas's texture coordinates. Body
paint keeps the game's paint, glass the game's glass.

<stem>.json lists the bones' positions and the parts ({bone, object, material, shader, layer, category, vertices,
indices, at}); <stem>.bin holds, per part from its "at", float32 x y z nx ny nz u v per vertex and then u32 triangle
indices. Texture coordinates are flipped back to GTA's (Blender's v runs up).
"""
import json
import os
import struct
import sys

import bmesh
import bpy
import builtins


def print(*items):
    builtins.print(*items, flush=True)


# The share of the colour map (each side) the baked islands use; the strip above them holds the flat colours' swatches.
SWATCH_SCALE = 15 / 16


args = sys.argv[sys.argv.index("--") + 1:]
source, stem = os.path.abspath(args[0]), os.path.abspath(args[1])
wheels = "--wheels" in args[2:]
atlas_size = int(args[args.index("--atlas") + 1]) if "--atlas" in args else 4096
no_ao = "--no-ao" in args[2:]
ao_distance = float(args[args.index("--ao-distance") + 1]) if "--ao-distance" in args else 0.6
ao_samples = int(args[args.index("--ao-samples") + 1]) if "--ao-samples" in args else 16
folder = os.path.dirname(source)
for obj in list(bpy.data.objects):
    bpy.data.objects.remove(obj)
bpy.ops.sollumz.import_assets(directory=folder + os.sep, files=[{"name": os.path.basename(source)}])


def is_collision(obj):
    kind = str(getattr(obj, "sollum_type", ""))
    return "BOUND" in kind.upper() or obj.name.endswith(".col") or ".col." in obj.name or (obj.parent and is_collision(obj.parent))


def bone_of(obj):
    if obj.parent_type == "BONE" and obj.parent_bone:
        return obj.parent_bone
    groups = [g.name for g in obj.vertex_groups]
    if groups:
        return groups[0]
    return obj.name.split(".")[0]


def shader_of(material):
    if material is not None and hasattr(material, "shader_properties"):
        return material.shader_properties.filename or ""
    return ""


def layer_of(material):
    if material is not None and "[" in material.name and "]" in material.name:
        return material.name[material.name.index("[") + 1:material.name.rindex("]")]
    return ""


def category_of(material):
    shader, layer = shader_of(material).lower(), layer_of(material)
    if shader.startswith("vehicle_paint") or layer in ("PRIMARY", "SECONDARY"):
        return "paint"
    if "glass" in shader:
        return "glass"
    return "textured"


# The textures: the vehicle's .ytd files (Sollumz leaves the materials' images empty until they're loaded).
def key(name):
    name = name.lower()
    return name[:-4] if name.endswith(".dds") else name


known = {key(i.name): i for i in bpy.data.images if i.size[0] > 0}
for ytd in sorted(f for f in os.listdir(folder) if f.lower().endswith(".ytd")):
    before = set(bpy.data.images)
    try:
        bpy.ops.sollumz.import_assets(directory=folder + os.sep, files=[{"name": ytd}])
    except Exception as error:
        print("YTD_FAILED", ytd, error)
    for image in set(bpy.data.images) - before:
        if image.size[0] > 0:
            known.setdefault(key(image.name), image)
linked = 0
for material in bpy.data.materials:
    if not material.use_nodes:
        continue
    for node in material.node_tree.nodes:
        if node.type == "TEX_IMAGE" and node.image is not None and node.image.size[0] == 0 and key(node.image.name) in known:
            node.image = known[key(node.image.name)]
            linked += 1
print("TEXTURES", len(known), "loaded,", linked, "material slots linked")

meshes = [o for o in bpy.data.objects if o.type == "MESH" and not is_collision(o)]
if not wheels:
    meshes = [o for o in meshes if not (bone_of(o).startswith(("wheel_", "hub_")) or o.name.startswith(("wheel_", "hub_")))]
for obj in [o for o in bpy.data.objects if o not in meshes]:
    obj.hide_render = True

import numpy


def sample(image, limit=4096):
    """A sparse sample of an image's RGBA pixels (as an N x 4 array)."""
    pixels = numpy.empty(image.size[0] * image.size[1] * 4, dtype=numpy.float32)
    image.pixels.foreach_get(pixels)
    pixels = pixels.reshape(-1, 4)
    return pixels[:: max(1, len(pixels) // limit)]


detail_cache = {}


def detail_of(material):
    """How much texture space a material's faces get: little for a flat colour, more the busier its colour map."""
    if material is None or not material.use_nodes:
        return 0.3
    diffuse = material.node_tree.nodes.get("DiffuseSampler")
    image = diffuse.image if diffuse is not None else None
    if image is None or image.size[0] == 0:
        return 0.3
    if image.name not in detail_cache:
        rgba = sample(image)
        # The share of pixels that differ from the map's typical colour: a flat map with a small logo still counts.
        busy = float((numpy.abs(rgba[:, :3] - numpy.median(rgba[:, :3], axis=0)).max(axis=1) > 0.08).mean())
        cutout = float((rgba[:, 3] < 0.5).mean()) > 0.02
        detail_cache[image.name] = 3.0 if cutout else 0.3 if busy < 0.01 else min(3.0, 1.0 + busy * 8)
    return detail_cache[image.name]


cutout_cache = {}


def has_cutout(image):
    if image.name not in cutout_cache:
        cutout_cache[image.name] = float((sample(image)[:, 3] < 0.5).mean()) > 0.02
    return cutout_cache[image.name]


parts = []
blob = bytearray()


def write_part(mesh, triangles, bone, name, material, category, uv_layer):
    uv = uv_layer.data if uv_layer else None
    normals = mesh.corner_normals
    keys = {}
    vertices = bytearray()
    indices = []
    for triangle in triangles:
        for loop in triangle.loops:
            vertex = mesh.loops[loop].vertex_index
            normal = normals[loop].vector
            tex = uv[loop].uv if uv else (0.0, 0.0)
            k = (vertex, round(normal.x, 4), round(normal.y, 4), round(normal.z, 4), round(tex[0], 5), round(tex[1], 5))
            index = keys.get(k)
            if index is None:
                index = keys[k] = len(keys)
                p = mesh.vertices[vertex].co
                n = normal.normalized()
                vertices += struct.pack("<8f", p.x, p.y, p.z, n.x, n.y, n.z, tex[0], 1.0 - tex[1])
            indices.append(index)
    at = len(blob)
    blob.extend(vertices)
    blob.extend(struct.pack(f"<{len(indices)}I", *indices))
    parts.append({"bone": bone, "object": name, "material": material.name if material else "", "shader": shader_of(material),
                  "layer": layer_of(material), "category": category, "vertices": len(keys), "indices": len(indices), "at": at})


# World-space copies of the meshes (modifiers applied).
depsgraph = bpy.context.evaluated_depsgraph_get()
copies = []
for index, obj in enumerate(meshes):
    mesh = bpy.data.meshes.new_from_object(obj.evaluated_get(depsgraph), preserve_all_data_layers=True, depsgraph=depsgraph)
    mesh.transform(obj.matrix_world)
    if obj.matrix_world.is_negative:
        mesh.flip_normals()
    copy = bpy.data.objects.new(obj.name + ".export", mesh)
    bpy.context.scene.collection.objects.link(copy)
    copies.append(copy)
    obj.hide_render = True

# Paint and glass: as they are.
for index, copy in enumerate(copies):
    mesh = copy.data
    mesh.calc_loop_triangles()
    groups = {}
    for triangle in mesh.loop_triangles:
        material = mesh.materials[triangle.material_index] if triangle.material_index < len(mesh.materials) else None
        if category_of(material) != "textured":
            groups.setdefault(triangle.material_index, []).append(triangle)
    for material_index, triangles in sorted(groups.items()):
        material = mesh.materials[material_index] if material_index < len(mesh.materials) else None
        write_part(mesh, triangles, bone_of(meshes[index]), meshes[index].name, material, category_of(material), mesh.uv_layers.active)

# Everything else: one new texture layout over all of it, its look baked into one colour map.
textured = []
occluders = []
for copy in copies:
    mesh = copy.data
    categories = [category_of(mesh.materials[p.material_index] if p.material_index < len(mesh.materials) else None) for p in mesh.polygons]
    keep = [c == "textured" for c in categories]
    # The painted faces, kept apart: they shade what they enclose (engine bay, cab) in the occlusion bake.
    if any(c == "paint" for c in categories):
        shell = mesh.copy()
        bm = bmesh.new()
        bm.from_mesh(shell)
        bmesh.ops.delete(bm, geom=[f for f, c in zip(bm.faces, categories) if c != "paint"], context="FACES")
        bm.to_mesh(shell)
        bm.free()
        occluder = bpy.data.objects.new(copy.name + ".occluder", shell)
        bpy.context.scene.collection.objects.link(occluder)
        occluders.append(occluder)
    if not any(keep):
        bpy.data.objects.remove(copy)
        continue
    bm = bmesh.new()
    bm.from_mesh(mesh)
    bmesh.ops.delete(bm, geom=[f for f, k in zip(bm.faces, keep) if not k], context="FACES")
    bm.to_mesh(mesh)
    bm.free()
    if len(mesh.uv_layers) == 0:
        mesh.uv_layers.new(name="UVMap")
    textured.append(copy)

if textured:
    import bmesh

    # One shared layout: every copy gets an "atlas" texture layout (its first one stays what the materials sample).
    for copy in textured:
        mesh = copy.data
        mesh.uv_layers[0].active_render = True
        atlas = mesh.uv_layers.new(name="atlas")
        mesh.uv_layers.active = atlas

    # Sollumz imports every face apart (a vertex per corner), which would make each face its own island, mostly margin.
    # Each layout is made on a welded copy (same faces, same order, nothing but positions and the layout), then copied
    # back corner by corner; all copies are unwrapped together so their islands share one texture.
    unwraps = []
    for copy in textured:
        welded = copy.data.copy()
        for attribute in [a for a in welded.attributes if not a.name.startswith(".") and a.name not in ("position", "atlas", "material_index")]:
            try:
                welded.attributes.remove(attribute)
            except (RuntimeError, ReferenceError):
                pass
        bm = bmesh.new()
        bm.from_mesh(welded)
        bmesh.ops.remove_doubles(bm, verts=bm.verts, dist=0.00002)
        bm.to_mesh(welded)
        bm.free()
        if len(welded.polygons) != len(copy.data.polygons):
            bpy.data.meshes.remove(welded)
            welded = copy.data.copy()
            for attribute in [a for a in welded.attributes if not a.name.startswith(".") and a.name not in ("position", "atlas", "material_index")]:
                try:
                    welded.attributes.remove(attribute)
                except (RuntimeError, ReferenceError):
                    pass
        welded.uv_layers.active = welded.uv_layers["atlas"]
        unwrap = bpy.data.objects.new(copy.name + ".unwrap", welded)
        bpy.context.scene.collection.objects.link(unwrap)
        unwraps.append((copy, unwrap))
    bpy.ops.object.select_all(action="DESELECT")
    for _, unwrap in unwraps:
        unwrap.select_set(True)
    bpy.context.view_layer.objects.active = unwraps[0][1]
    bpy.ops.object.mode_set(mode="EDIT")
    bpy.ops.mesh.select_all(action="SELECT")
    bpy.ops.uv.smart_project(angle_limit=1.15, island_margin=0.001, area_weight=0.0, scale_to_bounds=False)
    bpy.ops.object.mode_set(mode="OBJECT")

    # Texture space by detail: a material whose colour map is one flat colour (black plastic, grey, chrome) needs few
    # pixels; one with a pattern, a logo or text (grille mesh, badges, lights, dials, upholstery) gets many more. Each
    # face's layout is scaled by its material's weight, then all islands are packed again (keeping those scales).
    weights = {}
    for copy, unwrap in unwraps:
        mesh = unwrap.data
        layout = mesh.uv_layers["atlas"].data
        for face in mesh.polygons:
            material = mesh.materials[face.material_index] if face.material_index < len(mesh.materials) else None
            name = material.name if material else ""
            if name not in weights:
                weights[name] = detail_of(material)
            w = weights[name]
            for loop in face.loop_indices:
                layout[loop].uv = layout[loop].uv * w
    print("WEIGHTS", ", ".join(f"{k}={v:.2g}" for k, v in sorted(weights.items(), key=lambda kv: -kv[1])))
    bpy.ops.object.mode_set(mode="EDIT")
    bpy.ops.mesh.select_all(action="SELECT")
    bpy.ops.uv.select_all(action="SELECT")
    bpy.ops.uv.pack_islands(rotate=True, scale=True, margin=0.003)
    bpy.ops.object.mode_set(mode="OBJECT")
    for copy, unwrap in unwraps:
        layout = unwrap.data.uv_layers["atlas"].data
        target = copy.data.uv_layers["atlas"].data
        for face, other in zip(copy.data.polygons, unwrap.data.polygons):
            for loop, other_loop in zip(face.loop_indices, other.loop_indices):
                # The top sixteenth of the map is kept for the flat colours' swatches (below).
                target[loop].uv = layout[other_loop].uv * SWATCH_SCALE
        welded = unwrap.data
        bpy.data.objects.remove(unwrap)
        bpy.data.meshes.remove(welded)
    print("UNWRAPPED", len(textured), "objects")

    image = bpy.data.images.new("opensix_atlas", atlas_size, atlas_size, alpha=False)
    bake_nodes = []
    done = set()
    for copy in textured:
        for material in copy.data.materials:
            if material is None or material.name in done or not material.use_nodes:
                continue
            done.add(material.name)
            # Sollumz reaches the base colour through its own parameter nodes, which Cycles can't evaluate (they bake
            # black): the colour map goes straight to the base colour (grey when it's one the game shares, not the mod's).
            tree = material.node_tree
            bsdf = next((n for n in tree.nodes if n.type == "BSDF_PRINCIPLED"), None)
            if bsdf is not None:
                base = bsdf.inputs["Base Color"]
                for link in list(base.links):
                    tree.links.remove(link)
                diffuse = tree.nodes.get("DiffuseSampler")
                if diffuse is not None and diffuse.image is not None and diffuse.image.size[0] > 0:
                    if has_cutout(diffuse.image):
                        # A cut-out map (grille mesh, decals): its pattern over a dark backing, as it reads from outside.
                        mix = tree.nodes.new("ShaderNodeMix")
                        mix.data_type = "RGBA"
                        mix.inputs[6].default_value = (0.02, 0.02, 0.02, 1.0)
                        tree.links.new(diffuse.outputs["Alpha"], mix.inputs[0])
                        tree.links.new(diffuse.outputs["Color"], mix.inputs[7])
                        tree.links.new(mix.outputs[2], base)
                    else:
                        tree.links.new(diffuse.outputs["Color"], base)
                else:
                    base.default_value = (0.25, 0.25, 0.25, 1.0)
            node = tree.nodes.new("ShaderNodeTexImage")
            node.image = image
            tree.nodes.active = node
            bake_nodes.append(node)
    bpy.ops.object.select_all(action="DESELECT")
    for copy in textured:
        copy.select_set(True)
    bpy.context.view_layer.objects.active = textured[0]
    scene = bpy.context.scene
    scene.render.engine = "CYCLES"
    scene.cycles.samples = 1
    scene.render.bake.margin = 16
    bpy.ops.object.bake(type="DIFFUSE", pass_filter={"COLOR"}, use_clear=True)
    print("BAKED", atlas_size)

    pixels = numpy.empty(atlas_size * atlas_size * 4, dtype=numpy.float32)
    image.pixels.foreach_get(pixels)
    pixels = pixels.reshape(atlas_size, atlas_size, 4)

    # Ambient occlusion: GTA V shades a vehicle's enclosed parts (engine bay, the cab's corners) when it draws them; the
    # donor's plain textured material doesn't, so a bright engine showed through the grille. Baked here, with the painted
    # body shading what it encloses, and multiplied in (never below a quarter, so dark corners keep some colour).
    if not no_ao:
        occlusion = bpy.data.images.new("opensix_ao", atlas_size, atlas_size, alpha=False)
        for node in bake_nodes:
            node.image = occlusion
        if scene.world is None:
            scene.world = bpy.data.worlds.new("opensix_world")
        scene.world.light_settings.distance = ao_distance
        scene.cycles.samples = ao_samples
        bpy.ops.object.bake(type="AO", use_clear=True)
        ao = numpy.empty(atlas_size * atlas_size * 4, dtype=numpy.float32)
        occlusion.pixels.foreach_get(ao)
        ao = numpy.clip(ao.reshape(atlas_size, atlas_size, 4)[:, :, :1], 0, 1)
        pixels[:, :, :3] *= 0.25 + 0.75 * ao
        print("OCCLUSION", f"mean {float(ao.mean()):.2f}", f"distance {ao_distance}", f"samples {ao_samples}")

    # Flat colours (black plastic, chrome, grey: a material whose colour map is one colour) get no islands of their own:
    # thousands of tiny ones packed side by side bled into one another in the map's smaller mip levels, so black trim
    # sparkled with its neighbours' colours and edges shimmered as the camera moved (sierra25, 2026-12-13). Each such face
    # takes a solid swatch of the colour baked for it (occlusion included), 32 pixels square in the strip kept at the top;
    # faces of one colour share a swatch, and swatches go darkest to lightest so neighbours stay alike.
    def baked(u, v):
        x = min(atlas_size - 1, max(0, int(u * atlas_size)))
        y = min(atlas_size - 1, max(0, int(v * atlas_size)))
        return pixels[y, x, :3]
    flat_faces = []
    for copy in textured:
        mesh = copy.data
        layout = mesh.uv_layers["atlas"].data
        for face in mesh.polygons:
            material = mesh.materials[face.material_index] if face.material_index < len(mesh.materials) else None
            if weights.get(material.name if material else "", 1.0) > 0.3:
                continue
            uvs = [layout[loop].uv for loop in face.loop_indices]
            centre = (sum(uv[0] for uv in uvs) / len(uvs), sum(uv[1] for uv in uvs) / len(uvs))
            samples = [baked(*centre)] + [baked(0.75 * uv[0] + 0.25 * centre[0], 0.75 * uv[1] + 0.25 * centre[1]) for uv in uvs]
            flat_faces.append((layout, face, numpy.mean(samples, axis=0)))
    cell = 32
    cells = (atlas_size // cell) * max(1, int(atlas_size * (1 - SWATCH_SCALE)) // cell)
    levels = 64
    while True:
        keys = {}
        for _, _, colour in flat_faces:
            keys.setdefault(tuple((colour * (levels - 1) + 0.5).astype(int)), []).append(colour)
        if len(keys) <= cells or levels <= 4:
            break
        levels //= 2
    order = sorted(keys, key=lambda k: sum(k))
    swatch_of = {}
    per_row = atlas_size // cell
    strip = int(atlas_size * SWATCH_SCALE)
    for i, key in enumerate(order[:cells]):
        x0, y0 = (i % per_row) * cell, strip + (i // per_row) * cell
        pixels[y0:y0 + cell, x0:x0 + cell, :3] = numpy.mean(keys[key], axis=0)
        swatch_of[key] = ((x0 + cell / 2) / atlas_size, (y0 + cell / 2) / atlas_size)
    for layout, face, colour in flat_faces:
        key = tuple((colour * (levels - 1) + 0.5).astype(int))
        uv = swatch_of.get(key, swatch_of[order[0]] if order else (0.0, 0.0))
        for loop in face.loop_indices:
            layout[loop].uv = uv
    print("SWATCHES", len(flat_faces), "faces", len(order), "colours")

    rgba = (numpy.clip(pixels, 0, 1) ** (1 / 2.2) * 255 + 0.5).astype(numpy.uint8)[::-1]
    bgra = rgba[:, :, [2, 1, 0, 3]].copy()
    bgra[:, :, 3] = 255
    with open(stem + "_atlas.bgra", "wb") as f:
        f.write(struct.pack("<II", atlas_size, atlas_size))
        f.write(bgra.tobytes())

    for copy in textured:
        index = copies.index(copy)
        mesh = copy.data
        mesh.calc_loop_triangles()
        groups = {}
        for triangle in mesh.loop_triangles:
            groups.setdefault(triangle.material_index, []).append(triangle)
        for material_index, triangles in sorted(groups.items()):
            material = mesh.materials[material_index] if material_index < len(mesh.materials) else None
            write_part(mesh, triangles, bone_of(meshes[index]), meshes[index].name, material, "textured", mesh.uv_layers["atlas"])


# Bone positions in the vehicle's space (the armature's rest pose): the port picks the GTA VI vehicle whose wheels and seats
# sit where these do.
bones = {}
for obj in bpy.data.objects:
    if obj.type == "ARMATURE":
        for bone in obj.data.bones:
            head = obj.matrix_world @ bone.head_local
            bones.setdefault(bone.name, [round(head.x, 4), round(head.y, 4), round(head.z, 4)])

with open(stem + ".bin", "wb") as f:
    f.write(blob)
with open(stem + ".json", "w", encoding="utf-8") as f:
    json.dump({"source": source, "wheels": wheels, "atlas": os.path.basename(stem) + "_atlas.bgra" if textured else None, "bones": bones, "parts": parts}, f, indent=1)
print("EXPORT_OK", len(parts), "parts", sum(p["indices"] for p in parts) // 3, "triangles")
