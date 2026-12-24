"""Import a GTA V vehicle (.yft, through Sollumz) and write its visible meshes for OpenSix's vehicle port: one part per
mesh object and material, with the bone it moves with, the material's GTA V shader and its vertices in the vehicle's
space (GTA's axes, as Sollumz imports them). Collision, and the wheels and hubs unless asked, are left out (the
donor's own wheels stay).

    blender --background --python export_vehicle.py -- <model.yft> <output stem> [--wheels] [--atlas <size>]
        [--no-ao] [--ao-distance <m>] [--ao-samples <n>]

The model's textures come from the .ytd files beside it. Everything but body paint and glass (trim, chrome, lights,
interior, badges) is given one shared texture layout and its look baked into one colour map, <stem>_atlas.bgra (u32 width,
u32 height, then BGRA rows from the top); those parts are "textured" and carry the atlas's texture coordinates. Their
GTA V specular look goes into <stem>_spec.bgra, in the same layout at half the size, as GTA VI's spec map has it (R
metalness, G roughness, B 1). Body paint keeps the game's paint, glass the game's glass (a paint shader's part none of
the vehicle's colours reach is textured, see fixed_paint). See-through decals (badges, decals, cutouts whose colour map
has clear pixels) get a layout and a map of their own, <stem>_decals.bgra (as the atlas, with its alpha): "decal" parts.
So does a livery over the paint (GTA V's livery map, see livery_of): "decal" parts that are the painted faces again,
"livery" naming the map. A repeating material (a weave or mesh whose colour map repeats many times over the model, as
the AMG One's carbon) keeps its own texture, <stem>_tile<n>.bgra (u32 width, u32 height, BGRA rows from the top), and
its own texture coordinates over it (divided by the "repeat" the json's "tiles" list gives: the texture the port embeds
is the map repeated that many times each way): "tiled" parts.

<stem>.json lists the bones' positions and the parts ({bone, object, material, shader, layer, category, vertices,
indices, at; livery for a livery}); <stem>.bin holds, per part from its "at", float32 x y z nx ny nz u v per vertex and
then u32 triangle indices. Texture coordinates are flipped back to GTA's (Blender's v runs up).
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


# Cycles bakes on the best GPU this PC has (OptiX, CUDA, HIP, oneAPI or Metal), else on every CPU core. A GPU bake that
# fails (out of memory, a driver fault) is baked again on the CPU. OPENSIX_BLENDER_DEVICE=CPU keeps it on the CPU.
def choose_device():
    if os.environ.get("OPENSIX_BLENDER_DEVICE", "").upper() == "CPU":
        return None
    try:
        preferences = bpy.context.preferences.addons["cycles"].preferences
    except KeyError:
        return None
    for kind in ("OPTIX", "CUDA", "HIP", "ONEAPI", "METAL"):
        try:
            preferences.compute_device_type = kind
        except TypeError:
            continue
        preferences.get_devices()
        gpus = [device for device in preferences.devices if device.type == kind]
        if not gpus:
            continue
        for device in preferences.devices:
            device.use = device.type == kind
        return kind + " " + ", ".join(device.name for device in gpus)
    preferences.compute_device_type = "NONE"
    return None


gpu = choose_device()
print("DEVICE", gpu or f"CPU ({os.cpu_count()} threads)")


def cycles_bake(**options):
    global gpu
    scene = bpy.context.scene
    scene.cycles.device = "GPU" if gpu else "CPU"
    try:
        bpy.ops.object.bake(**options)
    except RuntimeError as error:
        if not gpu:
            raise
        print("DEVICE", gpu, "failed:", str(error).strip(), "- baking on the CPU")
        gpu = None
        scene.cycles.device = "CPU"
        bpy.ops.object.bake(**options)


# The share of the colour map (each side) the baked islands use; the strip above them holds the flat colours' swatches.
SWATCH_SCALE = 15 / 16


args = sys.argv[sys.argv.index("--") + 1:]
source, stem = os.path.abspath(args[0]), os.path.abspath(args[1])
wheels = "--wheels" in args[2:]
atlas_size = int(args[args.index("--atlas") + 1]) if "--atlas" in args else 4096
no_ao = "--no-ao" in args[2:]
# The .ytd textures as OpenSix decoded them (<name>.tga), for those Sollumz can't import.
textures_folder = args[args.index("--textures") + 1] if "--textures" in args else None
ao_distance = float(args[args.index("--ao-distance") + 1]) if "--ao-distance" in args else 0.6
ao_samples = int(args[args.index("--ao-samples") + 1]) if "--ao-samples" in args else 16
folder = os.path.dirname(source)
for obj in list(bpy.data.objects):
    bpy.data.objects.remove(obj)
# A skeleton bone with no name (the Peterbilt 379's, a replacement for GTA V's phantom, 2026-12-17) stops Sollumz's import:
# Blender names the bone itself, and Sollumz then looks it up by its empty name (bone properties, then constraints). Such a
# bone is named bone_unnamed_<index> before the skeleton is built.
for module_name, module in list(sys.modules.items()):
    if module_name.endswith("sollumz.ydr.ydrimport") and hasattr(module, "create_drawable_skel"):
        def named_skeleton(armature_obj, skeleton, original=module.create_drawable_skel):
            for index, bone in enumerate(getattr(skeleton, "bones", None) or []):
                if not getattr(bone, "name", ""):
                    bone.name = f"bone_unnamed_{index}"
            return original(armature_obj, skeleton)
        module.create_drawable_skel = named_skeleton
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


# GTA V's see-through shaders: vehicle_badges and vehicle_decal(2) blend their colour map's alpha over what lies under
# them, vehicle_cutout (and _track_cutout) tests it. Baked into the opaque colour map (as every such material was until
# 2026-12-15), the AMG One's Mercedes star sat on a black square, its bonnet vent showed the decal sheet's red pattern
# and its "AMG" grille lettering came out dotted.
DECAL_SHADERS = ("decal", "badge", "cutout")
# And every GTA V shader that reads its colour map's alpha at all: those, the alpha-blended ones (*_alpha, the rotor blur).
# The rest draw opaque whatever the alpha holds: kim4's lamp map ("emis 3", vehicle_lightsemissive, alpha all but 0)
# baked as a cut-out over its dark backing, and its headlights' and indicators' graphics came out black (2026-12-20).
SEE_THROUGH_SHADERS = DECAL_SHADERS + ("alpha", "blurredrotor")
decal_cache = {}


def is_decal(material):
    """A material of a see-through shader whose colour map has see-through pixels (an opaque badge stays textured)."""
    if material is None or not material.use_nodes:
        return False
    if material.name not in decal_cache:
        diffuse = material.node_tree.nodes.get("DiffuseSampler")
        image = diffuse.image if diffuse is not None else None
        decal_cache[material.name] = (any(word in shader_of(material).lower() for word in DECAL_SHADERS)
                                      and image is not None and image.size[0] > 0 and has_cutout(image))
    return decal_cache[material.name]


# GTA V's glow planes: a lamp shader's part whose colour map is a dim glow (under 1% of it brighter than a quarter, at
# least a fifth of it black) over partly clear pixels, which GTA V blends over what lies behind it. The Tecnomar 63's
# lightmap, lightmap2 and lightmap3 (vehicle_lightsemissive on its light bone: planes up to 21 m long, faint at their
# edges) were drawn solid and lit by GTA VI's lamp program, as streaks of light off the hull (2026-12-20). They are left
# out. Not a lamp's own map (kim4's light4, emis 3: bright) or gauges' backlight (the 379's gauges_emissive: dim, but
# nowhere black). Nor are windows lit at night drawn, on a map clear all over and black but for them (the 747's
# front_windows, mid_windows and rear_windows, alpha under 0.02): GTA V adds their light over the windows its livery
# has, and solid they stood through the livery as black patches across the airline's name (2026-12-21).
glow_cache = {}


def is_glow_plane(material):
    if material is None or not material.use_nodes or "emissive" not in shader_of(material).lower():
        return False
    if material.name not in glow_cache:
        diffuse = material.node_tree.nodes.get("DiffuseSampler")
        image = diffuse.image if diffuse is not None else None
        pixels = sample(image) if image is not None and image.size[0] > 0 else None
        brightness = pixels[:, :3].max(axis=1) if pixels is not None else None
        if pixels is not None:
            bright, dark, alpha = float((brightness > 0.25).mean()), float((brightness < 0.05).mean()), float(pixels[:, 3].mean())
            glow_cache[material.name] = bright < 0.01 and dark > 0.2 and 0.01 < alpha < 0.9 or dark > 0.9 and alpha <= 0.01
        else:
            glow_cache[material.name] = False
        if glow_cache[material.name]:
            print("GLOW_PLANE", repr(material.name))
    return glow_cache[material.name]


# GTA V's paint layers (Sollumz's VehiclePaintLayer, from the material's matDiffuseColor): (2, n, n) tints the part with
# the vehicle's colour n (1 primary, 2 secondary, 3 pearlescent, 4 wheels, 6 interior trim, 7 dashboard), and Sollumz
# tags the material's name with it ("[PRIMARY]"). Layer 5 ("default") and any other value (Sollumz's "custom", the value
# itself the tint) are none of the vehicle's colours: those parts look the same whatever colours the vehicle spawns in.
# A paint shader's part of such a layer is drawn as it looks (textured), not as body paint: the police Mustang's push
# bar (vehicle_paint2, layer 5, a near-black colour map) took the body's white (2026-12-16).
FIXED_LAYERS = (0, 5)
# Sollumz's preview colour for layer 5 (its others preview white): what such a part's colour map is tinted with.
DEFAULT_LAYER_TINT = (0.5, 0.5, 0.5)


def paint_parameter(material):
    """matDiffuseColor's x, y, z, or None."""
    if material is None or not material.use_nodes:
        return None
    node = material.node_tree.nodes.get("matDiffuseColor")
    if node is None or node.bl_idname != "SOLLUMZ_NT_SHADER_Parameter" or len(node.outputs) < 3:
        return None
    return [node.outputs[i].default_value for i in range(3)]


def paint_layer(material):
    """The material's GTA V paint layer as Sollumz reads it (0 when it is none of the vehicle's colours)."""
    value = paint_parameter(material)
    if value is None:
        return 0
    x, y, z = value
    if abs(x - 2) > 1e-3 or abs(y - z) > 1e-3 or abs(y - round(y)) > 1e-3 or not 1 <= round(y) <= 7:
        return 0
    return int(round(y))


def fixed_paint(material):
    """A paint shader's material that none of the vehicle's colours reach (see FIXED_LAYERS)."""
    return (shader_of(material).lower().startswith("vehicle_paint") and layer_of(material) == ""
            and paint_layer(material) in FIXED_LAYERS)


def fixed_tint(material):
    """The tint GTA V gives a fixed paint material's colour map: layer 5's, or the custom matDiffuseColor itself."""
    if not fixed_paint(material):
        return None
    if paint_layer(material) == 5:
        return DEFAULT_LAYER_TINT
    value = paint_parameter(material)
    return tuple(min(1.0, max(0.0, v)) for v in value) if value is not None else (1.0, 1.0, 1.0)


# A SECONDARY part of a shader that isn't paint (leather, carpet, a dashboard) is cabin trim in the vehicle's second colour,
# baked as its first colour combination has it (see layer_tint), as the interior and dashboard colours are: as paint the
# port drew it with the donor's cabin material, and the Tecnomar 63's tan cushions (secondary colour 38) came out
# calder's pale grey (2026-12-20).
def category_of(material):
    shader, layer = shader_of(material).lower(), layer_of(material)
    if layer == "PRIMARY" or shader.startswith("vehicle_paint") and not fixed_paint(material):
        return "paint"
    if is_glow_plane(material):
        return "glow"
    if "glass" in shader:
        return "glass"
    if is_decal(material):
        return "decal"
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
# Textures Sollumz couldn't give (one bad mip in a dictionary fails all of it: the AMG One's forza.ytd, "Mip 4 has
# invalid layer size", and the whole car baked grey, 2026-12-15) from OpenSix's own decoding.
fallback = 0
if textures_folder:
    for material in bpy.data.materials:
        if not material.use_nodes:
            continue
        for node in material.node_tree.nodes:
            if node.type != "TEX_IMAGE" or node.image is None or node.image.size[0] > 0 or key(node.image.name) in known:
                continue
            path = os.path.join(textures_folder, key(node.image.name) + ".tga")
            if os.path.exists(path):
                known[key(node.image.name)] = bpy.data.images.load(path)
                fallback += 1
    print("TEXTURE_FALLBACK", fallback, "loaded from", textures_folder)
linked = 0
# What the materials name and none of the files hold: {material: [(texture, whether it is its colour map)]}.
missing = {}
for material in bpy.data.materials:
    if not material.use_nodes:
        continue
    for node in material.node_tree.nodes:
        if node.type == "TEX_IMAGE" and node.image is not None and node.image.size[0] == 0 and key(node.image.name) in known:
            node.image = known[key(node.image.name)]
            linked += 1
        elif node.type == "TEX_IMAGE" and node.image is not None and node.image.size[0] == 0:
            missing.setdefault(material.name, []).append((key(node.image.name), node.name in ("DiffuseSampler", "DiffuseSampler2")))
print("TEXTURES", len(known), "loaded,", linked, "material slots linked")

import re

import numpy

# Alpha-only maps (A8, which OpenSix's decoding names in alpha_only.txt) as the GPU samples them: black, their alpha kept.
# Sollumz loads them white: kim4 ships its own copies of GTA V's "black" and vehicle_generic_black_plastic, and its trim,
# engine bay and underbody baked white, the black spec map read as full intensity and gloss, a mirror (2026-12-20).
alpha_only_list = os.path.join(textures_folder, "alpha_only.txt") if textures_folder else None
if alpha_only_list and os.path.exists(alpha_only_list):
    with open(alpha_only_list, encoding="utf-8") as f:
        alpha_only = {key(line.strip()) for line in f if line.strip()}
    blackened = 0
    for image in bpy.data.images:
        if key(image.name) in alpha_only and image.size[0] > 0:
            pixels = numpy.empty(image.size[0] * image.size[1] * 4, dtype=numpy.float32)
            image.pixels.foreach_get(pixels)
            pixels = pixels.reshape(-1, 4)
            pixels[:, :3] = 0.0
            image.pixels.foreach_set(pixels.ravel())
            blackened += 1
    print("ALPHA_ONLY", blackened, "images read black:", ", ".join(sorted(alpha_only)))


# Liveries (2026-12-16). GTA V's livery paint shader (vehicle_paint3 and kin) draws a second colour map over the paint,
# DiffuseSampler2 on the mesh's second texture layout, blended by its alpha (Sollumz: Mix(paint, livery, livery alpha)):
# the police Mustang's black-and-white scheme is mstng_sign_1, opaque all over, on its PRIMARY paint. As plain paint it
# came out the spawn colour, white. The livery is baked like the see-through decals (below): copies of the painted faces
# laid out in the decal map with the livery's colour and alpha, "decal" parts the port draws over the paint with GTA
# VI's decal program. The carvariations.meta beside the model picks which: its first colour set's livery k is the
# dictionary's "<name>_sign_<k + 1>" (GTA V numbers them so), else the material's own map.
def first_variation():
    """The model's entry in the carvariations.meta beside it (its text up to the next model's), or "" without one."""
    path = os.path.join(folder, "carvariations.meta")
    if not os.path.exists(path):
        return ""
    with open(path, encoding="utf-8", errors="replace") as f:
        text = f.read()
    model = os.path.splitext(os.path.basename(source))[0].lower()
    model = model[:-3] if model.endswith("_hi") else model
    chunks = re.split(r"<modelName>", text, flags=re.IGNORECASE)[1:]
    return next((c for c in chunks if c.split("<", 1)[0].strip().lower() == model), chunks[0] if chunks else "")


def default_livery():
    """The index of the livery the model's first colour combination in carvariations.meta turns on, or None."""
    liveries = re.search(r"<liveries>(.*?)</liveries>", first_variation(), flags=re.IGNORECASE | re.DOTALL)
    if liveries is None:
        return None
    values = re.findall(r'value="(\w+)"', liveries.group(1))
    return values.index("true") if "true" in values else None


livery_index = default_livery()


# GTA V's vehicle colours (carcols.ymt's palette, update.rpf x64\data, as stored: sRGB 0xRRGGBB): a part of paint layer 2
# (secondary), 6 (interior trim) or 7 (dashboard) on a shader that isn't paint is its colour map tinted with the vehicle's
# second, interior or dashboard colour, the first colour set's second, fifth or sixth index in carvariations.meta. Baked
# as its map alone, kim4's leather (the white vehicle_generic_smallspecmap under its interior colour 0, metallic black)
# came out white (2026-12-20).
GTA5_COLOURS = (
    0x080808, 0x0F0F0F, 0x1C1E21, 0x292C2E, 0x5A5E66, 0x777C87, 0x515459, 0x323B47, 0x333333, 0x1F2226, 0x23292E, 0x121110,
    0x050505, 0x121212, 0x2F3233, 0x080808, 0x121212, 0x202224, 0x575961, 0x23292E, 0x323B47, 0x0F1012, 0x212121, 0x5B5D5E,
    0x888A99, 0x697187, 0x3B4654, 0x690000, 0x8A0B00, 0x6B0000, 0x611009, 0x4A0A0A, 0x470E0E, 0x380C00, 0x26030B, 0x630012,
    0x802800, 0x6E4F2D, 0xBD4800, 0x780000, 0x360000, 0xAB3F00, 0xDE7E00, 0x520000, 0x8C0404, 0x4A1000, 0x592525, 0x754231,
    0x210804, 0x001207, 0x001A0B, 0x00211E, 0x1F261E, 0x003805, 0x0B4145, 0x418503, 0x0F1F15, 0x023613, 0x162419, 0x2A3625,
    0x455C56, 0x000D14, 0x001029, 0x1C2F4F, 0x001B57, 0x3B4E78, 0x272D3B, 0x95B2DB, 0x3E627A, 0x1C3140, 0x0055C4, 0x1A182E,
    0x161629, 0x0E316D, 0x395A83, 0x09142E, 0x0F1021, 0x152A52, 0x324654, 0x152563, 0x223BA1, 0x1F1FA1, 0x030E2E, 0x0F1E73,
    0x001C32, 0x2A3754, 0x303C5E, 0x3B6796, 0xF5890F, 0xD9A600, 0x4A341B, 0xA2A827, 0x568F00, 0x57514B, 0x291B06, 0x262117,
    0x120D07, 0x332111, 0x3D3023, 0x5E5343, 0x37382B, 0x221918, 0x575036, 0x241309, 0x3B1700, 0x6E6246, 0x998D73, 0xCFC0A5,
    0x1F1709, 0x3D311D, 0x665847, 0xF0F0F0, 0xB3B9C9, 0x615F55, 0x241E1A, 0x171413, 0x3B372F, 0x3B4045, 0x1A1E21, 0x5E646B,
    0x000000, 0xB0B0B0, 0x999999, 0xB56519, 0xC45C33, 0x47783C, 0xBA8425, 0x2A77A1, 0x243022, 0x6B5F54, 0xC96E34, 0xD9D9D9,
    0xF0F0F0, 0x3F4228, 0xFFFFFF, 0xB01259, 0xF69799, 0x8F2F55, 0xC26610, 0x69BD45, 0x00AEEF, 0x000108, 0x050008, 0x080000,
    0x565751, 0x320642, 0x00080F, 0x080808, 0x320642, 0x050008, 0x6B0B00, 0x121710, 0x323325, 0x3B352D, 0x706656, 0x2B302B,
    0x414347, 0x6690B5, 0x47391B, 0x47391B, 0xFFD859,
)
# What a colour the palette doesn't hold (a later DLC's, a missing carvariations.meta) is taken for: GTA V's black.
UNKNOWN_COLOUR = 0x080808


def default_colours():
    """The colour indices of the model's first colour combination in carvariations.meta (primary, secondary, pearlescent,
    wheels, interior, dashboard), or an empty list."""
    indices = re.search(r"<indices[^>]*>(.*?)</indices>", first_variation(), flags=re.IGNORECASE | re.DOTALL)
    return [int(v) for v in indices.group(1).split() if v.isdigit()] if indices else []


colour_indices = default_colours()


def layer_tint(material):
    """The tint GTA V gives a material of paint layer 2, 6 or 7 that no paint shader draws (linear), or None. Not an
    emissive shader's: lamps and dials glow from their colour map in GTA VI, and a black interior or dashboard colour would
    leave them dark (whether GTA V tints their glow with it is not known)."""
    shader = shader_of(material).lower()
    layer = paint_layer(material)
    if layer not in (2, 6, 7) or shader.startswith("vehicle_paint") or "emissive" in shader:
        return None
    slot = {2: 1, 6: 4, 7: 5}[layer]
    index = colour_indices[slot] if len(colour_indices) > slot else -1
    value = GTA5_COLOURS[index] if 0 <= index < len(GTA5_COLOURS) else UNKNOWN_COLOUR
    return tuple((((value >> shift) & 255) / 255) ** 2.2 for shift in (16, 8, 0))


livery_cache = {}
visible_cache = {}


def has_visible(image):
    """Whether any of an image's pixels is drawn (its alpha above zero), every pixel looked at."""
    if image.name not in visible_cache:
        pixels = numpy.empty(image.size[0] * image.size[1] * 4, dtype=numpy.float32)
        image.pixels.foreach_get(pixels)
        visible_cache[image.name] = bool((pixels[3::4] > 1 / 255).any())
    return visible_cache[image.name]


def livery_of(material):
    """The livery a painted material draws over its paint: (image, the texture layout it lies on), or None."""
    if material is None or not material.use_nodes or category_of(material) != "paint":
        return None
    if material.name not in livery_cache:
        found = None
        node = material.node_tree.nodes.get("DiffuseSampler2")
        image = node.image if node is not None and node.type == "TEX_IMAGE" else None
        if image is not None and livery_index is not None:
            numbered = re.match(r"^(.*_sign_)(\d+)$", key(image.name))
            if numbered and key(numbered.group(1) + str(livery_index + 1)) in known:
                image = known[key(numbered.group(1) + str(livery_index + 1))]
        if image is not None and image.size[0] > 0 and has_visible(image):
            links = node.inputs["Vector"].links if "Vector" in node.inputs else []
            uv = links[0].from_node.uv_map if links and links[0].from_node.type == "UVMAP" else ""
            found = (image, uv)
        livery_cache[material.name] = found
        if found is not None:
            print("LIVERY", repr(material.name), found[0].name, "on texture layout", repr(found[1]), "(carvariations livery", livery_index, ")")
    return livery_cache[material.name]


def fixed_livery(material):
    """A fixed paint material's second colour map (see fixed_paint): GTA V draws it over the tinted colour map, blended by its
    alpha, as it draws a livery over the paint; (image, its sampler node), or None. The F-22's whole skin is so: a
    vehicle_paint6 tinted (0.68, 0.82, 1) with the game's white vehicle_generic_smallspecmap under its own opaque
    lazer_sign_1 (grey panels and markings), and baked as the tint alone it lost every panel line (2026-12-17)."""
    if material is None or not material.use_nodes or not fixed_paint(material):
        return None
    node = material.node_tree.nodes.get("DiffuseSampler2")
    image = node.image if node is not None and node.type == "TEX_IMAGE" else None
    if image is not None and livery_index is not None:
        numbered = re.match(r"^(.*_sign_)(\d+)$", key(image.name))
        if numbered and key(numbered.group(1) + str(livery_index + 1)) in known:
            image = known[key(numbered.group(1) + str(livery_index + 1))]
    if image is None or image.size[0] == 0 or not has_visible(image):
        return None
    return image, node


def colour_image(material):
    """The colour map a material's baked look mostly comes from: a fixed paint's second map (see fixed_livery), else its
    colour map."""
    second = fixed_livery(material)
    if second is not None:
        return second[0]
    diffuse = material.node_tree.nodes.get("DiffuseSampler") if material is not None and material.use_nodes else None
    return diffuse.image if diffuse is not None else None


# The livery materials made (by source material and texture layout), and each one's source material and livery's name.
livery_materials = {}
livery_sources = {}


def livery_material(material, mesh):
    """A material of the livery alone (its colour map on its own texture layout of `mesh`), for the decal bake."""
    image, uv = livery_of(material)
    if uv not in mesh.uv_layers:
        uv = mesh.uv_layers[1].name if len(mesh.uv_layers) > 1 else mesh.uv_layers[0].name if len(mesh.uv_layers) > 0 else ""
    if (material.name, uv) not in livery_materials:
        new = bpy.data.materials.new("opensix_livery")
        new.use_nodes = True
        tree = new.node_tree
        bsdf = next((n for n in tree.nodes if n.type == "BSDF_PRINCIPLED"), None)
        if bsdf is None:
            bsdf = tree.nodes.new("ShaderNodeBsdfPrincipled")
            output = next((n for n in tree.nodes if n.type == "OUTPUT_MATERIAL"), None) or tree.nodes.new("ShaderNodeOutputMaterial")
            tree.links.new(bsdf.outputs[0], output.inputs["Surface"])
        texture = tree.nodes.new("ShaderNodeTexImage")
        texture.name = "DiffuseSampler"
        texture.image = image
        layout = tree.nodes.new("ShaderNodeUVMap")
        layout.uv_map = uv
        tree.links.new(layout.outputs["UV"], texture.inputs["Vector"])
        tree.links.new(texture.outputs["Color"], bsdf.inputs["Base Color"])
        livery_materials[(material.name, uv)] = new
        livery_sources[new.name] = (material, image.name)
    return livery_materials[(material.name, uv)]

meshes = [o for o in bpy.data.objects if o.type == "MESH" and not is_collision(o)]
if not wheels:
    meshes = [o for o in meshes if not (bone_of(o).startswith(("wheel_", "hub_")) or o.name.startswith(("wheel_", "hub_")))]
for obj in [o for o in bpy.data.objects if o not in meshes]:
    obj.hide_render = True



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
    image = colour_image(material)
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


def write_part(mesh, triangles, bone, name, material, category, uv_layer, livery=None):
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
    if livery is not None:
        parts[-1]["livery"] = livery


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
        if category_of(material) not in ("textured", "decal", "glow"):
            groups.setdefault(triangle.material_index, []).append(triangle)
    for material_index, triangles in sorted(groups.items()):
        material = mesh.materials[material_index] if material_index < len(mesh.materials) else None
        write_part(mesh, triangles, bone_of(meshes[index]), meshes[index].name, material, category_of(material), mesh.uv_layers.active)

# Everything else: one new texture layout over all of it, its look baked into one colour map.
tile_list = []
textured = []
occluders = []
# The see-through decals: copies of their own (with the index of the mesh they come from), laid out and baked apart into
# a second map that keeps their alpha (below). Hidden from the colour map's occlusion bake: lying on a surface, they
# darkened it under their whole quad, which shows now that their clear pixels are clear.
decals = []
liveries = []
for index, copy in enumerate(copies):
    mesh = copy.data
    categories = [category_of(mesh.materials[p.material_index] if p.material_index < len(mesh.materials) else None) for p in mesh.polygons]
    if any(c == "decal" for c in categories):
        sheet = mesh.copy()
        bm = bmesh.new()
        bm.from_mesh(sheet)
        bmesh.ops.delete(bm, geom=[f for f, c in zip(bm.faces, categories) if c != "decal"], context="FACES")
        bm.to_mesh(sheet)
        bm.free()
        if len(sheet.uv_layers) == 0:
            sheet.uv_layers.new(name="UVMap")
        decal = bpy.data.objects.new(copy.name + ".decal", sheet)
        bpy.context.scene.collection.objects.link(decal)
        decal.hide_render = True
        decals.append((decal, index))
    # The liveries over the paint (see livery_of): the painted faces again, the livery material (its colour map on its own
    # texture layout) in their place, for the decal map.
    painted = [c == "paint" and livery_of(mesh.materials[p.material_index] if p.material_index < len(mesh.materials) else None) is not None
               for c, p in zip(categories, mesh.polygons)]
    if any(painted):
        sheet = mesh.copy()
        bm = bmesh.new()
        bm.from_mesh(sheet)
        bmesh.ops.delete(bm, geom=[f for f, k in zip(bm.faces, painted) if not k], context="FACES")
        bm.to_mesh(sheet)
        bm.free()
        for slot, material in enumerate(sheet.materials):
            if material is not None and category_of(material) == "paint" and livery_of(material) is not None:
                sheet.materials[slot] = livery_material(material, sheet)
        livery = bpy.data.objects.new(copy.name + ".livery", sheet)
        bpy.context.scene.collection.objects.link(livery)
        livery.hide_render = True
        liveries.append((livery, index))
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

import math


def material_of(mesh, face):
    return mesh.materials[face.material_index] if face.material_index < len(mesh.materials) else None


def material_name(material):
    return material.name if material else ""


class Unwrap:
    """The objects' faces unwrapped together at one scale (unwraps: each object with its welded copy; origins: each
    welded face's own face; twins: the faces welding dropped that take another's corners; unwrapped: the welded copies'
    texture coordinates before any packing)."""


def unwrap_all(objects):
    """Gives every object an "atlas" texture layout (its first one stays what the materials sample) and unwraps their
    faces together, at one scale (the same texture space per metre everywhere)."""

    # One shared layout: every copy gets an "atlas" texture layout (its first one stays what the materials sample).
    for copy in objects:
        mesh = copy.data
        mesh.uv_layers[0].active_render = True
        atlas = mesh.uv_layers.new(name="atlas")
        mesh.uv_layers.active = atlas

    # Sollumz imports every face apart (a vertex per corner), which would make each face its own island, mostly margin.
    # Each layout is made on a welded copy (same faces, same order, nothing but positions and the layout), then copied
    # back corner by corner; all copies are unwrapped together so their islands share one texture.
    # Welding drops a face that collapses (corners closer than the weld distance) and the back of a double-sided face
    # (its corners the same as its front's); the others keep their own face's index (opensix_face). Such a copy used to be
    # unwrapped unwelded instead, every face its own island with its own margin: sierra25's tyre (44,000 faces) filled
    # the colour map with margins and left the patterned parts 100-150 px/m (2026-12-15). A dropped back takes its
    # front's texture coordinates corner by corner (twins, below); a collapsed face, having no area, one point.
    unwraps = []
    origins = []
    twins = []
    collapsed = 0
    for copy in objects:
        welded = copy.data.copy()
        for attribute in [a for a in welded.attributes if not a.name.startswith(".") and a.name not in ("position", "atlas", "material_index")]:
            try:
                welded.attributes.remove(attribute)
            except (RuntimeError, ReferenceError):
                pass
        origin = welded.attributes.new("opensix_face", "INT", "FACE")
        origin.data.foreach_set("value", list(range(len(welded.polygons))))
        bm = bmesh.new()
        bm.from_mesh(welded)
        bmesh.ops.remove_doubles(bm, verts=bm.verts, dist=0.00002)
        bm.to_mesh(welded)
        bm.free()
        faces = [0] * len(welded.polygons)
        welded.attributes["opensix_face"].data.foreach_get("value", faces)
        collapsed += len(copy.data.polygons) - len(faces)
        origins.append(faces)
        # The dropped faces' twins: a kept face on the same corners (positions to 0.1 mm), and which of its corners each
        # of the dropped face's is.
        mesh = copy.data
        corners = lambda face: [tuple(round(c, 4) for c in mesh.vertices[v].co) for v in face.vertices]
        kept_by_corners = {}
        for original in faces:
            kept_by_corners.setdefault(frozenset(corners(mesh.polygons[original])), original)
        pairs = []
        for original in sorted(set(range(len(mesh.polygons))) - set(faces)):
            mine = corners(mesh.polygons[original])
            twin = kept_by_corners.get(frozenset(mine))
            if twin is not None:
                theirs = corners(mesh.polygons[twin])
                if len(theirs) == len(mine):
                    pairs.append((original, twin, [theirs.index(c) for c in mine]))
        twins.append(pairs)
        welded.uv_layers.active = welded.uv_layers["atlas"]
        unwrap = bpy.data.objects.new(copy.name + ".unwrap", welded)
        bpy.context.scene.collection.objects.link(unwrap)
        # Kept out of the bakes: they lie on the faces being baked.
        unwrap.hide_render = True
        unwraps.append((copy, unwrap))
    print("WELDED", len(unwraps), "objects,", collapsed, "faces dropped,", sum(len(t) for t in twins), "of them backs of others")
    bpy.ops.object.select_all(action="DESELECT")
    for _, unwrap in unwraps:
        unwrap.select_set(True)
    bpy.context.view_layer.objects.active = unwraps[0][1]
    bpy.ops.object.mode_set(mode="EDIT")
    bpy.ops.mesh.select_all(action="SELECT")
    bpy.ops.uv.smart_project(angle_limit=1.15, island_margin=0.001, area_weight=0.0, scale_to_bounds=False)
    bpy.ops.object.mode_set(mode="OBJECT")
    result = Unwrap()
    result.unwraps, result.origins, result.twins = unwraps, origins, twins
    result.unwrapped = [[loop.uv.copy() for loop in unwrap.data.uv_layers["atlas"].data] for _, unwrap in unwraps]
    return result


def remove_unwrap(layout):
    for _, unwrap in layout.unwraps:
        welded = unwrap.data
        bpy.data.objects.remove(unwrap)
        bpy.data.meshes.remove(welded)


def pack(layout, faces, scale, size):
    """Packs the given faces ((object index, face index), each scaled by scale(object index, material)) into one layout of
    the map's lower left size x size; returns each face's corners' texture coordinates."""
    unwraps, origins, twins, unwrapped = layout.unwraps, layout.origins, layout.twins, layout.unwrapped
    temporary = []
    for index, (copy, unwrap) in enumerate(unwraps):
        kept = [face.index for face in unwrap.data.polygons if (index, origins[index][face.index]) in faces]
        if not kept:
            continue
        mesh = unwrap.data.copy()
        uvs = mesh.uv_layers["atlas"].data
        for face in mesh.polygons:
            w = scale(index, material_name(material_of(mesh, face)))
            for loop in face.loop_indices:
                uvs[loop].uv = unwrapped[index][loop] * w
        # Only these faces: the others are taken out (bmesh keeps the remaining faces in their order).
        keep = set(kept)
        bm = bmesh.new()
        bm.from_mesh(mesh)
        bm.faces.ensure_lookup_table()
        bmesh.ops.delete(bm, geom=[f for f in bm.faces if f.index not in keep], context="FACES")
        bm.to_mesh(mesh)
        bm.free()
        if len(mesh.polygons) != len(kept) or any((face.center - unwrap.data.polygons[original].center).length > 1e-5
                                                  for face, original in zip(mesh.polygons, kept)):
            raise RuntimeError(f"packing {copy.name}: the faces left ({len(mesh.polygons)} of {len(kept)}) are not the ones kept")
        obj = bpy.data.objects.new(copy.name + ".pack", mesh)
        bpy.context.scene.collection.objects.link(obj)
        obj.hide_render = True
        temporary.append((index, obj, kept))
    coordinates = {}
    if not temporary:
        return coordinates
    bpy.ops.object.select_all(action="DESELECT")
    for _, obj, _ in temporary:
        obj.select_set(True)
    bpy.context.view_layer.objects.active = temporary[0][1]
    bpy.ops.object.mode_set(mode="EDIT")
    bpy.ops.mesh.select_all(action="SELECT")
    bpy.ops.uv.select_all(action="SELECT")
    bpy.ops.uv.pack_islands(rotate=True, scale=True, margin=0.003)
    bpy.ops.object.mode_set(mode="OBJECT")
    for index, obj, kept in temporary:
        uvs = obj.data.uv_layers["atlas"].data
        for face, original in zip(obj.data.polygons, kept):
            coordinates[(index, origins[index][original])] = [uvs[loop].uv.copy() * size for loop in face.loop_indices]
        mesh = obj.data
        bpy.data.objects.remove(obj)
        bpy.data.meshes.remove(mesh)
    for index, pairs in enumerate(twins):
        for original, twin, order in pairs:
            if (index, original) in faces and (index, twin) in coordinates:
                coordinates[(index, original)] = [coordinates[(index, twin)][k] for k in order]
    return coordinates


def place(layout, coordinates, elsewhere):
    """Sets every object's layout: the given faces' coordinates, every other face's corners on one point (elsewhere)."""
    for index, (copy, _) in enumerate(layout.unwraps):
        target = copy.data.uv_layers["atlas"].data
        for face in copy.data.polygons:
            corners = coordinates.get((index, face.index))
            for i, loop in enumerate(face.loop_indices):
                target[loop].uv = corners[i] if corners is not None else elsewhere(index, face)


def lay_out(objects, scale):
    """One shared texture layout ("atlas", in the lower left scale x scale of the map) over every face of `objects`, each
    material's islands sized by its detail (a flat colour needs few pixels; a pattern, a logo or text many more);
    returns the materials' weights."""
    layout = unwrap_all(objects)
    weights = {}
    for copy in objects:
        for material in copy.data.materials:
            weights.setdefault(material_name(material), detail_of(material))
    faces = {(index, face.index) for index, (copy, _) in enumerate(layout.unwraps) for face in copy.data.polygons}
    place(layout, pack(layout, faces, lambda index, name: weights.get(name, 1.0), scale), lambda index, face: (0.0, 0.0))
    remove_unwrap(layout)
    print("WEIGHTS", ", ".join(f"{k}={v:.2g}" for k, v in sorted(weights.items(), key=lambda kv: -kv[1])))
    return weights


# Each textured material's baked look (metalness, roughness, colour), written to the json as "looks".
material_looks = {}
if textured:
    layout = unwrap_all(textured)
    unwraps, origins = layout.unwraps, layout.origins
    print("UNWRAPPED", len(textured), "objects")

    # Flat colours (black plastic, chrome, grey: a material whose colour map is one colour) and patterned materials (a
    # pattern, a logo or text: grille mesh, badges, lights, dials, upholstery).
    # The wheels' faces: the port leaves the model's wheels out (Gta6VehicleBody.OwnRims, the tyres always; GTA VI fits its
    # own), so they take swatches like flat colours and no space in the map: packed even at the least density, the tread's
    # thousands of small islands (sierra25's tyre is 10 m2), each with its margin, left a third of the map empty
    # (2026-12-15). Give the rims their own islands again with OwnRims.
    wheel_copy = [bone_of(meshes[copies.index(copy)]).startswith(("wheel_", "hub_")) or meshes[copies.index(copy)].name.startswith(("wheel_", "hub_"))
                  for copy in textured]
    flat = {}
    for copy in textured:
        for material in copy.data.materials:
            if material_name(material) not in flat:
                flat[material_name(material)] = detail_of(material) <= 0.3

    # Texture space by texel density (2026-12-15). The layout used to scale each face by how busy its material's colour map
    # was and pack every face, flat ones too, into the one map; the flat faces then moved to swatches (below), leaving
    # their islands unused: 96% of the AMG One's map and 99.6% of the Sierra's went to them, and the patterned parts got
    # 40-260 pixels a metre. A grille or carbon texture that repeats every 1-2 cm (sierra25's "grille" 256 px tiled over
    # 0.23 m2 wants 3,150 px/m, the AMG One's grille mesh 29,000) came out a blurry zig-zag at that. Now the flat faces are
    # baked on their own (stage 1, for their swatch colours) and only the patterned faces share the map (stage 2), each
    # material sized by the density its own texture has on the model (its texels over its area: a repeating texture asks
    # for its repeats), up to one limit for all, the limit set so the lot fills the map.
    # Repeating materials (2026-12-15). A weave or mesh that repeats every centimetre or two can't keep its detail in any
    # shared map: the AMG One's carbon (a 128-pixel weave 1.3 cm across, repeated 119,000 times over 21 m2) would need
    # 1.9 billion texels, so it was a flat grey swatch in game, its occlusion shading faceted. GTA VI repeats textures
    # itself: its vehicles' own textured geometry reaches texture coordinates of 12 (banshee's exhaust, 5A693BBE) to 441
    # (coastguard, 412DA645), so their samplers wrap. Such a material keeps its colour map and its own coordinates, and
    # the port draws it with a copy of the textured shader that takes it (see Gta6VehicleBody's tiled parts). A material
    # repeats when its map is a real picture (16 pixels or more each way, not one colour, no cut-out) laid over the model
    # four times or more; of those the ones needing the most texels (area x density squared) are taken, up to MAX_TILES
    # (each takes a shader record and a geometry of the donor's).
    MAX_TILES = 6

    def tile_image(material):
        diffuse = material.node_tree.nodes.get("DiffuseSampler") if material is not None and material.use_nodes else None
        image = diffuse.image if diffuse is not None and diffuse.image is not None else None
        if image is None or image.size[0] < 16 or image.size[1] < 16 or has_cutout(image):
            return None
        rgba = sample(image)
        return image if float(rgba[:, :3].std(axis=0).max()) > 0.01 else None

    repeats, tile_area, tile_span = {}, {}, {}
    for index, copy in enumerate(textured):
        if wheel_copy[index]:
            continue
        mesh = copy.data
        first = mesh.uv_layers[0].data
        for face in mesh.polygons:
            material = material_of(mesh, face)
            name = material_name(material)
            if material is None or "emissive" in shader_of(material).lower():
                continue
            points = [first[loop].uv for loop in face.loop_indices]
            covered = sum(abs((points[i][0] - points[0][0]) * (points[i + 1][1] - points[0][1])
                              - (points[i + 1][0] - points[0][0]) * (points[i][1] - points[0][1])) / 2 for i in range(1, len(points) - 1))
            repeats[name] = repeats.get(name, 0.0) + covered
            tile_area[name] = tile_area.get(name, 0.0) + face.area
            span = max(max(p[0] for p in points) - min(p[0] for p in points), max(p[1] for p in points) - min(p[1] for p in points))
            tile_span[name] = max(tile_span.get(name, 0.0), span)
    tile_candidates = []
    for name, count in repeats.items():
        material = bpy.data.materials.get(name)
        image = tile_image(material) if count >= 4 and tile_area[name] > 0 else None
        if image is not None:
            # (Up to 4,096 px/m counts: finer detail than a pixel a quarter-millimetre across is not seen, and sierra25's
            # door speaker cloth, 31,600 px/m over 0.14 m2, outranked its 2 m2 floor mat and its grille.)
            density_ = min(4096.0, math.sqrt(count * image.size[0] * image.size[1] / tile_area[name]))
            tile_candidates.append((tile_area[name] * density_ ** 2, name, image))
    tiles = {}
    for _, name, image in sorted(tile_candidates, key=lambda c: -c[0])[:MAX_TILES]:
        # The repeat: the map repeated so that every face spans under 3.5 of the embedded texture's width (the textured
        # program reads texture coordinates as 16-bit numbers of 1/8192, -4 to 4), up to 2048 pixels.
        repeat = 1
        while tile_span[name] / repeat > 3.5 and image.size[0] * repeat * 2 <= 2048 and image.size[1] * repeat * 2 <= 2048:
            repeat *= 2
        tiles[name] = {"image": image, "repeat": repeat}
        print("TILE", f"{name!r} {image.size[0]}x{image.size[1]} repeated {repeats[name]:.0f} times over {tile_area[name]:.2f} m2, "
              f"faces up to {tile_span[name]:.1f} repeats across, embedded {repeat}x{repeat}")

    need, area = {}, {}
    for index, copy in enumerate(textured):
        if wheel_copy[index]:
            continue
        mesh = copy.data
        first = mesh.uv_layers[0].data
        for face in mesh.polygons:
            material = material_of(mesh, face)
            name = material_name(material)
            if flat[name] or name in tiles:
                continue
            points = [first[loop].uv for loop in face.loop_indices]
            covered = sum(abs((points[i][0] - points[0][0]) * (points[i + 1][1] - points[0][1])
                              - (points[i + 1][0] - points[0][0]) * (points[i][1] - points[0][1])) / 2 for i in range(1, len(points) - 1))
            area[name] = area.get(name, 0.0) + face.area
            need[name] = need.get(name, 0.0) + covered
    for name in list(need):
        material = bpy.data.materials.get(name)
        image = colour_image(material) if material is not None and material.use_nodes else None
        texels = image.size[0] * image.size[1] if image is not None else 0
        # Texels a metre: the texture's texels over the source layout's area, per square metre of the model.
        need[name] = math.sqrt(need[name] * texels / area[name]) if area[name] > 0 else 0.0
    side = atlas_size * SWATCH_SCALE
    # The share of the map islands are taken to fill. The pack scales them all to fit anyway (a third of the map is
    # island, the rest margins and gaps: 0.36 on the AMG One, 0.28 on the Sierra), so this only sets which materials
    # reach the limit; the rest keep their texture's own density relative to it.
    budget = 0.6 * side * side
    limit = max(need.values(), default=0.0)
    if sum(area[n] * need[n] ** 2 for n in need) > budget:
        low, high = 0.0, limit
        for _ in range(50):
            limit = (low + high) / 2
            if sum(area[n] * min(need[n], limit) ** 2 for n in need) > budget:
                high = limit
            else:
                low = limit
        limit = low
    # A material whose texture is spread thin (a 512-pixel map over the underbody) gets no more than it has; none gets
    # less than 64 px/m (or the limit) for its own detail.
    floor = min(limit, 64.0) if limit > 0 else 1.0
    density = {n: max(min(need[n], limit), floor) for n in need}
    top = max(density.values(), default=1.0)

    # The map's lower 15/16: its top sixteenth is kept for the flat colours' swatches (below).
    def pack_textured(faces, scale):
        return pack(layout, faces, scale, SWATCH_SCALE)

    flat_faces = set()
    patterned_faces = set()
    for index, (copy, _) in enumerate(unwraps):
        for face in copy.data.polygons:
            name = material_name(material_of(copy.data, face))
            swatched = wheel_copy[index] or flat[name] or name in tiles
            (flat_faces if swatched else patterned_faces).add((index, face.index))

    # Specular (2026-12-15). GTA VI's textured vehicle program 5A693BBE (standard_vehicle_emissive_layer, named in
    # shaders.rpf's effect database) reads SpecularTex as R metalness, G roughness, B (left white): the game's own maps
    # show it (dodo's MAMMOTH badge: chrome plate R 255 G 16 under painted letters R 0 G 255; the police laptop: aluminium
    # R 204 G 75, keys R 0, trackpad G 225; the wheelchair's plastic R 0 G 162, all B 255). The port kept the engine's
    # default map, which is glossy, so black plastic, the bed liner and rubber mirrored the street in screen-space
    # reflections (sierra25's bed floor showed the tailgate's inner panel, popping as the view moved); a plain grey map
    # (G 64, roughness 0.25) was no better. Now every texel gets the GTA V material's look: a vehicle spec map is
    # R intensity, G glossiness (nickel R 223 G 245, leather R 35 G 0, wheel_sp2 R 90 G 203), times the shader's
    # specularIntensityMult / specularFalloffMult where it has them. Smoothness is the glossiness where the intensity is
    # half or more (less intensity, less gloss: a dull surface reads matte), roughness 0.92 - 0.87 x smoothness; chrome
    # (a strong, glossy reflection: see METAL_FROM) turns metal, its colour lightened towards 0.55 x intensity (GTA V draws
    # chrome as a grey colour map under a strong reflection; a metal reflects in its colour).
    # The game's shared maps aren't in the mod's dictionaries (Sollumz leaves them empty): their stored values by name, read
    # from GTA V's vehshare.ytd (2026-12-16; they were guesses before). As a spec map (R, G): vehicle_generic_smallspecmap
    # is white (255 255 255), so intensity and glossiness 1, not the 0.6 and 0.7 guessed; dinghyblack_spec 58 125 37,
    # carbon_mesh_shader_spec 90 204 33, dinghyblack a grey 27. "black" and vehicle_generic_black_plastic are A8 maps
    # (alpha only), which the GPU samples as black: as spec maps no intensity, as colour maps black.
    GAME_SPECS = {"vehicle_generic_smallspecmap": (1.0, 1.0), "dinghyblack_spec": (58 / 255, 125 / 255),
                  "carbon_mesh_shader_spec": (90 / 255, 204 / 255), "dinghyblack": (27 / 255, 27 / 255),
                  "black": (0.0, 0.0), "vehicle_generic_black_plastic": (0.0, 0.0),
                  "vehicle_generic_alloy_silver_spec": (238 / 255, 238 / 255), "vehicle_generic_detail_spec": (56 / 255, 55 / 255),
                  "vehicle_generic_tyrewall_spec": (49 / 255, 50 / 255)}
    UNKNOWN_SPEC = (0.4, 0.5)
    # Shared colour maps (stored sRGB values, one colour each), for a material whose colour map is one of them: before,
    # every such map was a mid grey (0.25 linear, 137 stored), so the 300SL's chrome bumpers ("black") and the V-Class's
    # black plastic (vehicle_generic_black_plastic) both came out light grey.
    GAME_COLOURS = {"black": 0.0, "vehicle_generic_black_plastic": 0.0, "dinghyblack": 27 / 255,
                    "vehicle_generic_smallspecmap": 1.0, "vehicle_generic_tyrewallblack": 24 / 255}
    # The game's script render targets (script_rt_dials..., script_rt_tvscreen): drawn into by its scripts as it runs (the
    # dials' needles and numbers), so no dictionary has them. Their faces are the dark face of the dial or screen: as the
    # unknown map's mid grey, under the dashboard's glow, the R6's speedometer shone pure white (2026-12-20).
    RENDER_TARGET_COLOUR = 8 / 255
    MATTE = (0.0, 0.92, 1.0)
    # Metal from GTA V's reflection (2026-12-16). GTA V draws a vehicle_mesh (and the other vehicle shaders with an
    # environment reflection) as its colour map plus the reflection of the world scaled by the specular intensity (spec
    # map R x specularIntensityMult; vehicle_mesh has no multiplier of its own, so the map alone) and reflectivePower, as
    # sharp as the glossiness (spec map G x specularFalloffMult) lets it: mods make chrome so, a black or grey colour map
    # under a strong, glossy spec map (the 300SL's bumpers: "black" with vehicle_generic_smallspecmap, 1 and 1; its trim
    # "mesh_spec", a grey under a 195 195 195 map, 0.76 and 0.76; the Sierra's "nickel", 0.87 and 0.96), and plastics a
    # weak one (dinghyblack_spec 0.23, carbon_mesh_shader_spec 0.35). GTA VI's metalness is that reflection: full metal
    # where both the reflection (intensity x reflectivePower over its default 0.45) and the glossiness reach 0.75, none
    # up to 0.65 (from 0.5, the S 500's dark grey trim "black ff333333a", 166 grey spec map 0.65, came out half metal
    # over the cabin and steering wheel; GTA V paints a gloss car body with only 0.15). Shaders without the vehicle's environment reflection (interior, lights, dashboard, plate) stay dielectric:
    # the S 500's leather has the white spec map too. Before, metal needed intensity and gloss past 0.65 and rose 4x as
    # fast, with the shared maps' guessed values: the bumpers came out metalness 0, the trim 0.44.
    METAL_FROM, METAL_FULL = 0.65, 0.75
    UNREFLECTIVE = ("interior", "light", "emissive", "dash", "licenseplate", "glass")
    # Chrome by name (2026-12-16): many mods draw their chrome with a generic spec map and the shader's defaults, the
    # V-Class's "chromgry" (grille, headlight rims, trim strips) with carbon_mesh_shader_spec and no intensity or falloff
    # of its own, as dull as its plastics (metalness 0, roughness 0.71): GTA V made it read as chrome with its colour map
    # (a light streaked grey) under the vehicle's environment reflection, which GTA VI's program doesn't add. A material or
    # colour map named for chrome ("chrome", "chrom", "chromgry", "vehicle_generic_chrome...") takes chrome's look: full
    # intensity and gloss, so metal, smooth, and its colour lightened as any chrome's (see spec_nodes' caller).
    CHROME = (1.0, 1.0)

    def is_chrome(material):
        diffuse = material.node_tree.nodes.get("DiffuseSampler") if material.node_tree else None
        image = diffuse.image if diffuse is not None and diffuse.type == "TEX_IMAGE" else None
        return any("chrom" in key(n) for n in [material.name] + ([image.name] if image is not None else []))

    def colourful(material):
        """Whether a material's colour map is mostly coloured: its drawn, not near-black pixels' saturation over 0.3 on
        average (a black outline round a badge doesn't count)."""
        image = colour_image(material)
        if image is None or image.size[0] == 0:
            return False
        rgba = sample(image)
        lit = rgba[(rgba[:, 3] > 0.5) & (rgba[:, :3].max(axis=1) > 0.05)][:, :3]
        if len(lit) == 0:
            return False
        high = lit.max(axis=1)
        return float(((high - lit.min(axis=1)) / high).mean()) > 0.3

    def parameter(tree, name, count):
        node = tree.nodes.get(name)
        if node is None or node.bl_idname != "SOLLUMZ_NT_SHADER_Parameter" or len(node.outputs) == 0:
            return None
        return [node.outputs[i].default_value for i in range(min(count, len(node.outputs)))]

    def spec_nodes(material):
        """The material's GTA VI spec colour (R metalness, G roughness, B 1) as an emission, and its intensity and
        metalness sockets."""
        tree = material.node_tree
        nodes, links = tree.nodes, tree.links

        def math_node(operation, a, b=None, c=None, clamp=False):
            node = nodes.new("ShaderNodeMath")
            node.operation = operation
            node.use_clamp = clamp
            for i, value in enumerate((a, b, c)):
                if value is None:
                    continue
                if isinstance(value, (int, float)):
                    node.inputs[i].default_value = value
                else:
                    links.new(value, node.inputs[i])
            return node.outputs[0]

        sampler = nodes.get("SpecSampler")
        image = sampler.image if sampler is not None and sampler.type == "TEX_IMAGE" else None
        mask = parameter(tree, "specMapIntMask", 3) or [1.0, 0.0, 0.0]
        mult = parameter(tree, "specularIntensityMult", 1)
        falloff = parameter(tree, "specularFalloffMult", 1)
        intensity_scale = min(1.0, max(0.0, mult[0])) if mult else 1.0
        # A falloff (Phong exponent) of 512 is a mirror, 8 a broad sheen.
        gloss_scale = min(1.0, max(0.0, math.log2(max(falloff[0], 1.0)) / 9)) if falloff else 1.0
        # The environment reflection's share (see METAL_FROM): reflectivePower over the vehicle shaders' 0.45, none for a
        # shader that draws no reflection.
        power = parameter(tree, "reflectivePower", 1)
        reflective = 0.0 if any(word in shader_of(material).lower() for word in UNREFLECTIVE) else \
            min(1.0, max(0.0, power[0] / 0.45)) if power else 1.0
        if is_chrome(material):
            print("SPEC_CHROME", repr(material.name))
            reflective = 1.0
            intensity = math_node("MULTIPLY", CHROME[0], 1.0, clamp=True)
            gloss = math_node("MULTIPLY", CHROME[1], 1.0, clamp=True)
        elif image is not None and image.size[0] > 0:
            colour = sampler.outputs["Color"]
            if not image.colorspace_settings.is_data:
                # A map Sollumz reads as sRGB comes out decoded: back to its stored values.
                gamma = nodes.new("ShaderNodeGamma")
                links.new(colour, gamma.inputs[0])
                gamma.inputs[1].default_value = 1 / 2.2
                colour = gamma.outputs[0]
            dot = nodes.new("ShaderNodeVectorMath")
            dot.operation = "DOT_PRODUCT"
            links.new(colour, dot.inputs[0])
            dot.inputs[1].default_value = (mask[0], mask[1], mask[2])
            intensity = math_node("MULTIPLY", dot.outputs["Value"], intensity_scale, clamp=True)
            separate = nodes.new("ShaderNodeSeparateColor")
            links.new(colour, separate.inputs[0])
            gloss = math_node("MULTIPLY", separate.outputs["Green"], gloss_scale, clamp=True)
        else:
            i, g = GAME_SPECS.get(key(image.name) if image is not None else "", UNKNOWN_SPEC)
            intensity = math_node("MULTIPLY", i * intensity_scale, 1.0, clamp=True)
            gloss = math_node("MULTIPLY", g * gloss_scale, 1.0, clamp=True)
        # Smoothness: the glossiness, less where the intensity is weak (a faint highlight reads matte; full from 0.65): the
        # plastics' shared maps, now read at their real glossiness (carbon_mesh_shader_spec 0.8, was 0.4), stay as rough
        # as before (the Sierra's bed liner 0.60, was 0.71; a glossier one mirrored the street in screen-space reflections).
        smooth = math_node("MULTIPLY", gloss, math_node("MULTIPLY_ADD", intensity, 1 / 0.55, -0.1 / 0.55, clamp=True))
        if reflective == 0:
            # No reflection in GTA V, so no mirror in GTA VI either: at most as smooth as the white spec map's guessed value
            # made it before (roughness 0.31), so lamps and interior trim under vehicle_generic_smallspecmap don't turn
            # mirror-smooth now that the map reads as the full intensity and gloss it is.
            smooth = math_node("MINIMUM", smooth, 0.7)
        rough = math_node("MULTIPLY_ADD", smooth, -0.87, 0.92, clamp=True)
        reflection = math_node("MULTIPLY", intensity, reflective, clamp=True)
        metal = math_node("MULTIPLY", math_node("SUBTRACT", math_node("MINIMUM", reflection, gloss), METAL_FROM),
                          1 / (METAL_FULL - METAL_FROM), clamp=True)
        # A coloured surface under a strong, glossy spec map is glossy paint or enamel, not chrome (GTA V draws chrome as a
        # black or grey map under one): the 458 Spider's yellow side shields (logo_side, under the game's white
        # vehicle_generic_smallspecmap) turned metal, their colour lightened to grey, and showed white (2026-12-20).
        if colourful(material):
            print("SPEC_COLOURFUL", repr(material.name))
            metal = math_node("MULTIPLY", metal, 0.0)
        print("SPEC_PARAMS", f"{material.name!r} shader {shader_of(material)} spec map "
              f"{(image.name if image is not None else None)!r} intensity x{intensity_scale:.2f} gloss x{gloss_scale:.2f} reflective {reflective:.2f}")
        combine = nodes.new("ShaderNodeCombineColor")
        links.new(metal, combine.inputs[0])
        links.new(rough, combine.inputs[1])
        combine.inputs[2].default_value = 1.0
        emission = nodes.new("ShaderNodeEmission")
        links.new(combine.outputs[0], emission.inputs["Color"])
        emission.inputs["Strength"].default_value = 1.0
        return emission.outputs[0], reflection, metal

    bake_nodes = []
    spec_switches = []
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
            emission, intensity, metal = spec_nodes(material)
            if bsdf is not None:
                base = bsdf.inputs["Base Color"]
                for link in list(base.links):
                    tree.links.remove(link)
                diffuse = tree.nodes.get("DiffuseSampler")
                if diffuse is not None and diffuse.image is not None and diffuse.image.size[0] > 0:
                    if has_cutout(diffuse.image) and any(word in shader_of(material).lower() for word in SEE_THROUGH_SHADERS):
                        # A cut-out map (grille mesh, decals): its pattern over a dark backing, as it reads from outside.
                        mix = tree.nodes.new("ShaderNodeMix")
                        mix.data_type = "RGBA"
                        mix.inputs[6].default_value = (0.02, 0.02, 0.02, 1.0)
                        tree.links.new(diffuse.outputs["Alpha"], mix.inputs[0])
                        tree.links.new(diffuse.outputs["Color"], mix.inputs[7])
                        colour = mix.outputs[2]
                    else:
                        colour = diffuse.outputs["Color"]
                else:
                    colour = None
                # A shared colour map of the game's (see GAME_COLOURS): its colour, linear.
                game_colour = GAME_COLOURS.get(key(diffuse.image.name), RENDER_TARGET_COLOUR if key(diffuse.image.name).startswith("script_rt_") else None) \
                    if colour is None and diffuse is not None and diffuse.image is not None else None
                # A paint shader's part none of the vehicle's colours reach (see fixed_paint), or a secondary, interior trim
                # or dashboard part (see layer_tint): its colour map tinted as GTA V tints it; without one of the mod's, the
                # tint alone (a paint shader's own map is near white).
                tint = fixed_tint(material) or layer_tint(material)
                if tint is not None and colour is not None:
                    tinted = tree.nodes.new("ShaderNodeMix")
                    tinted.data_type = "RGBA"
                    tinted.blend_type = "MULTIPLY"
                    tinted.inputs[0].default_value = 1.0
                    tree.links.new(colour, tinted.inputs[6])
                    tinted.inputs[7].default_value = (*tint, 1.0)
                    colour = tinted.outputs[2]
                # And its second map over that, by its alpha, on the second map's own texture layout (see fixed_livery).
                second = fixed_livery(material)
                if second is not None:
                    image_, sampler = second
                    texture = tree.nodes.new("ShaderNodeTexImage")
                    texture.image = image_
                    vector = sampler.inputs["Vector"].links if "Vector" in sampler.inputs else []
                    if vector:
                        tree.links.new(vector[0].from_socket, texture.inputs["Vector"])
                    over = tree.nodes.new("ShaderNodeMix")
                    over.data_type = "RGBA"
                    tree.links.new(texture.outputs["Alpha"], over.inputs[0])
                    if colour is not None:
                        tree.links.new(colour, over.inputs[6])
                    else:
                        over.inputs[6].default_value = (*(tint or (1.0, 1.0, 1.0)), 1.0)
                    tree.links.new(texture.outputs["Color"], over.inputs[7])
                    colour = over.outputs[2]
                    print("FIXED_LIVERY", repr(material.name), image_.name)
                # The colour alone is baked (its metalness is the spec map's): GTA V's paint shaders come in from Sollumz
                # fully metallic, and a metal's diffuse colour bakes black (the F-22's tinted skin did, 2026-12-17).
                if "Metallic" in bsdf.inputs:
                    for link in list(bsdf.inputs["Metallic"].links):
                        tree.links.remove(link)
                    bsdf.inputs["Metallic"].default_value = 0.0
                # Chrome's colour lightened (see above): mixed by the metalness towards 0.55 x intensity.
                lighten = tree.nodes.new("ShaderNodeMix")
                lighten.data_type = "RGBA"
                lighten.blend_type = "LIGHTEN"
                tree.links.new(metal, lighten.inputs[0])
                if colour is not None:
                    tree.links.new(colour, lighten.inputs[6])
                elif tint is not None:
                    lighten.inputs[6].default_value = (*tint, 1.0)
                elif game_colour is not None:
                    level_ = game_colour ** 2.2
                    lighten.inputs[6].default_value = (level_, level_, level_, 1.0)
                else:
                    lighten.inputs[6].default_value = (0.25, 0.25, 0.25, 1.0)
                grey = tree.nodes.new("ShaderNodeCombineColor")
                level = tree.nodes.new("ShaderNodeMath")
                level.operation = "MULTIPLY"
                tree.links.new(intensity, level.inputs[0])
                level.inputs[1].default_value = 0.55
                for i in range(3):
                    tree.links.new(level.outputs[0], grey.inputs[i])
                tree.links.new(grey.outputs[0], lighten.inputs[7])
                tree.links.new(lighten.outputs[2], base)
            output = next((n for n in tree.nodes if n.type == "OUTPUT_MATERIAL" and n.is_active_output), None)
            if output is not None:
                surface = output.inputs["Surface"]
                spec_switches.append((tree, surface, surface.links[0].from_socket if surface.links else None, emission))
            node = tree.nodes.new("ShaderNodeTexImage")
            tree.nodes.active = node
            bake_nodes.append(node)
    scene = bpy.context.scene
    scene.render.engine = "CYCLES"
    scene.render.bake.margin = 16
    if scene.world is None:
        scene.world = bpy.data.worlds.new("opensix_world")

    def read(image, size):
        values = numpy.empty(size * size * 4, dtype=numpy.float32)
        image.pixels.foreach_get(values)
        return values.reshape(size, size, 4)

    def bake(size, spec_size):
        """Bakes the textured copies' look at their current layout: the colour (occlusion multiplied in) at size and the
        GTA VI spec colours at spec_size, as float arrays (rows from the bottom)."""
        # Baked as one object, a joined copy of them all: Cycles bakes the selected objects one by one, syncing the scene
        # for each, and the AMG One's 42 took most of an hour over the six bakes (2026-12-15). The copies themselves are
        # kept out of the render meanwhile (their twin would shade itself in the occlusion bake).
        bpy.ops.object.select_all(action="DESELECT")
        parts_ = []
        for copy in textured:
            part = bpy.data.objects.new(copy.name + ".bake", copy.data.copy())
            bpy.context.scene.collection.objects.link(part)
            part.select_set(True)
            parts_.append(part)
            copy.hide_render = True
        bpy.context.view_layer.objects.active = parts_[0]
        if len(parts_) > 1:
            bpy.ops.object.join()
        target = bpy.context.view_layer.objects.active
        target.data.uv_layers.active = target.data.uv_layers["atlas"]
        image = bpy.data.images.new(f"opensix_atlas_{size}", size, size, alpha=False)
        for node in bake_nodes:
            node.image = image
        scene.cycles.samples = 1
        cycles_bake(type="DIFFUSE", pass_filter={"COLOR"}, use_clear=True)
        colour = read(image, size)
        bpy.data.images.remove(image)
        # Ambient occlusion: GTA V shades a vehicle's enclosed parts (engine bay, the cab's corners) when it draws them; the
        # donor's plain textured material doesn't, so a bright engine showed through the grille. Baked here, with the
        # painted body shading what it encloses, and multiplied in (never below a quarter, so dark corners keep some colour).
        ao = None
        if not no_ao:
            occlusion = bpy.data.images.new(f"opensix_ao_{size}", size, size, alpha=False)
            for node in bake_nodes:
                node.image = occlusion
            scene.world.light_settings.distance = ao_distance
            scene.cycles.samples = ao_samples
            cycles_bake(type="AO", use_clear=True)
            ao = numpy.clip(read(occlusion, size)[:, :, :1], 0, 1)
            bpy.data.images.remove(occlusion)
            colour[:, :, :3] *= 0.25 + 0.75 * ao
            print("OCCLUSION", f"mean {float(ao.mean()):.2f}", f"distance {ao_distance}", f"samples {ao_samples}", f"size {size}")
        # The spec colours, on a matte background (what lies between islands).
        spec_image = bpy.data.images.new(f"opensix_spec_{spec_size}", spec_size, spec_size, alpha=False, float_buffer=True, is_data=True)
        background = numpy.empty((spec_size * spec_size, 4), dtype=numpy.float32)
        background[:] = (*MATTE, 1.0)
        spec_image.pixels.foreach_set(background.ravel())
        for node in bake_nodes:
            node.image = spec_image
        for tree, surface, _, emission in spec_switches:
            tree.links.new(emission, surface)
        scene.cycles.samples = 1
        cycles_bake(type="EMIT", use_clear=False)
        for tree, surface, original, _ in spec_switches:
            if original is not None:
                tree.links.new(original, surface)
            else:
                for link in list(surface.links):
                    tree.links.remove(link)
        spec = read(spec_image, spec_size)
        bpy.data.images.remove(spec_image)
        joined = target.data
        bpy.data.objects.remove(target)
        bpy.data.meshes.remove(joined)
        for copy in textured:
            copy.hide_render = False
        return colour, spec, ao

    def texel(map_, u, v):
        size = map_.shape[0]
        x = min(size - 1, max(0, int(u * size)))
        y = min(size - 1, max(0, int(v * size)))
        return map_[y, x, :3]

    # Stage 1: the flat faces alone, for their colours (occlusion included) and spec colours.
    flat_layout = pack_textured(flat_faces, lambda index, name: 1.0)
    place(layout, flat_layout, lambda index, face: (0.0, 0.0))
    colour1, spec1, ao1 = bake(atlas_size, atlas_size // 2)
    print("BAKED", atlas_size, "flat colours")

    # Flat colours get no islands of their own: thousands of tiny ones packed side by side bled into one another in the
    # map's smaller mip levels, so black trim sparkled with its neighbours' colours and edges shimmered as the camera moved
    # (sierra25, 2026-12-13). Each such face takes a solid swatch of the colour baked for it (occlusion included), 32 pixels
    # square in the strip kept at the top; faces of one colour and look (metalness, roughness: matte and glossy black
    # trim apart) share a swatch, and swatches go darkest to lightest so neighbours stay alike.
    # Its occlusion (2026-12-15): each face's swatch is one shade, so a face's occlusion, from a few noisy 16-sample texels,
    # stood out from its neighbours' and the AMG One's carbon sills and black trim looked faceted, coarse triangles of
    # light and dark. Now it is the mean over more of the face (its middle and three rings towards its corners), and
    # pulled halfway to its material's median: enclosed parts still come out darker, a face no longer differs from the
    # next by its samples' noise.
    flat_colours = []
    for index, face_index in sorted(flat_layout):
        uvs = flat_layout[(index, face_index)]
        centre = (sum(uv[0] for uv in uvs) / len(uvs), sum(uv[1] for uv in uvs) / len(uvs))
        points = [centre] + [(t * uv[0] + (1 - t) * centre[0], t * uv[1] + (1 - t) * centre[1]) for t in (0.3, 0.55, 0.8) for uv in uvs]
        shade = float(numpy.mean([texel(ao1, *p)[0] for p in points])) if ao1 is not None else 1.0
        flat_colours.append(((index, face_index), numpy.mean([texel(colour1, *p) for p in points], axis=0),
                             numpy.mean([texel(spec1, *p) for p in points], axis=0), shade))
    if ao1 is not None:
        shades = {}
        for face, _, _, shade in flat_colours:
            shades.setdefault(material_name(material_of(unwraps[face[0]][0].data, unwraps[face[0]][0].data.polygons[face[1]])), []).append(shade)
        median_shade = {name: float(numpy.median(values)) for name, values in shades.items()}
        evened = []
        for face, colour, spec_, shade in flat_colours:
            target = median_shade[material_name(material_of(unwraps[face[0]][0].data, unwraps[face[0]][0].data.polygons[face[1]]))]
            ratio = (0.25 + 0.75 * (0.5 * shade + 0.5 * target)) / max(0.25 + 0.75 * shade, 1e-3)
            evened.append((face, numpy.clip(colour * ratio, 0, 1), spec_))
        flat_colours = evened
    else:
        flat_colours = [(face, colour, spec_) for face, colour, spec_, _ in flat_colours]
    del colour1, spec1, ao1
    # A flat material's look is its spec map's, the same over it: each face takes its material's median (a small face's
    # samples catch its neighbours' islands: the AMG One's black trim came out a tenth metal from the chrome beside it).
    by_material = {}
    for face, _, spec_ in flat_colours:
        name = material_name(material_of(unwraps[face[0]][0].data, unwraps[face[0]][0].data.polygons[face[1]]))
        by_material.setdefault(name, []).append(spec_)
    medians = {name: numpy.median(values, axis=0) for name, values in by_material.items()}
    flat_colours = [(face, colour, medians[material_name(material_of(unwraps[face[0]][0].data, unwraps[face[0]][0].data.polygons[face[1]]))])
                    for face, colour, _ in flat_colours]
    cell = 32
    cells = (atlas_size // cell) * max(1, int(atlas_size * (1 - SWATCH_SCALE)) // cell)
    levels = 64

    def look(spec):
        return (int(spec[0] * 2 + 0.5), int(spec[1] * 11 + 0.5))

    while True:
        keys = {}
        for _, colour, spec in flat_colours:
            keys.setdefault(tuple((colour * (levels - 1) + 0.5).astype(int)) + look(spec), []).append((colour, spec))
        if len(keys) <= cells or levels <= 4:
            break
        levels //= 2
    order = sorted(keys, key=lambda k: (sum(k[:3]), k[3:]))
    swatch_of = {}
    per_row = atlas_size // cell
    strip = int(atlas_size * SWATCH_SCALE)
    swatches = []
    for i, key_ in enumerate(order[:cells]):
        x0, y0 = (i % per_row) * cell, strip + (i // per_row) * cell
        swatches.append((x0, y0, numpy.mean([c for c, _ in keys[key_]], axis=0), numpy.mean([s for _, s in keys[key_]], axis=0)))
        swatch_of[key_] = ((x0 + cell / 2) / atlas_size, (y0 + cell / 2) / atlas_size)
    swatch_face = {}
    material_swatch = {}
    for face, colour, spec in flat_colours:
        key_ = tuple((colour * (levels - 1) + 0.5).astype(int)) + look(spec)
        swatch_face[face] = swatch_of.get(key_, swatch_of[order[0]] if order else (0.0, 0.0))
        material_swatch.setdefault(material_name(material_of(unwraps[face[0]][0].data, unwraps[face[0]][0].data.polygons[face[1]])), swatch_face[face])
    # A flat face with no layout of its own (the back of a patterned face): a swatch of its material.
    for index, face_index in flat_faces:
        if (index, face_index) not in swatch_face:
            name = material_name(material_of(unwraps[index][0].data, unwraps[index][0].data.polygons[face_index]))
            swatch_face[(index, face_index)] = material_swatch.get(name, (0.0, 0.0))

    # Stage 2: the patterned faces alone, each material at its density, at full size; the flat faces on their swatches.
    patterned_layout = pack_textured(patterned_faces, lambda index, name: density.get(name, floor) / top)
    place(layout, patterned_layout, lambda index, face: swatch_face.get((index, face.index), (0.0, 0.0)))
    pixels, spec, _ = bake(atlas_size, atlas_size // 2)
    print("BAKED", atlas_size)
    for x0, y0, colour, look_ in swatches:
        pixels[y0:y0 + cell, x0:x0 + cell, :3] = colour
        spec[y0 // 2:(y0 + cell) // 2, x0 // 2:(x0 + cell) // 2, :3] = look_
    print("SWATCHES", len(flat_colours), "faces", len(order), "colours")

    # What each patterned material got: texels a metre (the map's, over the model's area) against what its texture has.
    got = {}
    for (index, face_index), corners in patterned_layout.items():
        if wheel_copy[index]:
            continue
        name = material_name(material_of(unwraps[index][0].data, unwraps[index][0].data.polygons[face_index]))
        got[name] = got.get(name, 0.0) + sum(abs((corners[i][0] - corners[0][0]) * (corners[i + 1][1] - corners[0][1])
                                                 - (corners[i + 1][0] - corners[0][0]) * (corners[i][1] - corners[0][1])) / 2 for i in range(1, len(corners) - 1))
    for name in sorted(need, key=lambda n: -area[n]):
        achieved = math.sqrt(got.get(name, 0.0) * atlas_size * atlas_size / area[name]) if area[name] > 0 else 0.0
        print("DENSITY", f"{name!r} {area[name]:.3f} m2, texture {need[name]:.0f} px/m, map {achieved:.0f} px/m")

    rgba = (numpy.clip(pixels, 0, 1) ** (1 / 2.2) * 255 + 0.5).astype(numpy.uint8)[::-1]
    bgra = rgba[:, :, [2, 1, 0, 3]].copy()
    bgra[:, :, 3] = 255
    with open(stem + "_atlas.bgra", "wb") as f:
        f.write(struct.pack("<II", atlas_size, atlas_size))
        f.write(bgra.tobytes())
    # The spec map (R metalness, G roughness, B 1; linear values), at half the colour map's size and in its layout.
    spec_bytes = (numpy.clip(spec, 0, 1) * 255 + 0.5).astype(numpy.uint8)[::-1]
    spec_bgra = spec_bytes[:, :, [2, 1, 0, 3]].copy()
    spec_bgra[:, :, 3] = 255
    with open(stem + "_spec.bgra", "wb") as f:
        f.write(struct.pack("<II", spec.shape[1], spec.shape[0]))
        f.write(spec_bgra.tobytes())
    # Each material's spec colour (mean over its faces: a swatch's, or the map's at a patterned face's middle).
    looks = {}
    for face, _, look_ in flat_colours:
        name = material_name(material_of(unwraps[face[0]][0].data, unwraps[face[0]][0].data.polygons[face[1]]))
        looks.setdefault(name, []).append(look_)
    for (index, face_index), corners in patterned_layout.items():
        name = material_name(material_of(unwraps[index][0].data, unwraps[index][0].data.polygons[face_index]))
        looks.setdefault(name, []).append(texel(spec, sum(c[0] for c in corners) / len(corners), sum(c[1] for c in corners) / len(corners)))
    for name, values in sorted(looks.items(), key=lambda kv: -len(kv[1])):
        mean = numpy.mean(values, axis=0)
        print("SPEC", f"{name!r} {'flat' if flat[name] else 'patterned'} faces {len(values)} metalness {mean[0]:.2f} roughness {mean[1]:.2f}")
        material_looks.setdefault(name, {})["metalness"] = round(float(mean[0]), 3)
        material_looks[name]["roughness"] = round(float(mean[1]), 3)
    # And its colour (mean, sRGB): with the metalness, what the port compares the model's rims by (a chrome or painted rim).
    tints = {}
    for face, colour, _ in flat_colours:
        tints.setdefault(material_name(material_of(unwraps[face[0]][0].data, unwraps[face[0]][0].data.polygons[face[1]])), []).append(colour)
    for (index, face_index), corners in patterned_layout.items():
        name = material_name(material_of(unwraps[index][0].data, unwraps[index][0].data.polygons[face_index]))
        tints.setdefault(name, []).append(texel(pixels, sum(c[0] for c in corners) / len(corners), sum(c[1] for c in corners) / len(corners)))
    for name, values in tints.items():
        mean = numpy.clip(numpy.mean(values, axis=0), 0, 1) ** (1 / 2.2)
        material_looks.setdefault(name, {})["colour"] = [round(float(v), 3) for v in mean[:3]]

    # The repeating materials' textures (rows from the top, as the colour map) and their entry: the swatch the port falls
    # back on (the one most of the material's faces have) and the look of the material's faces.
    tile_list = []
    for n, (name, tile) in enumerate(sorted(tiles.items())):
        image = tile["image"]
        width, height = image.size[0], image.size[1]
        values = numpy.empty(width * height * 4, dtype=numpy.float32)
        image.pixels.foreach_get(values)
        rgba = (numpy.clip(values.reshape(height, width, 4), 0, 1) * 255 + 0.5).astype(numpy.uint8)[::-1]
        file = os.path.basename(stem) + f"_tile{n}.bgra"
        with open(os.path.join(os.path.dirname(stem), file), "wb") as f:
            f.write(struct.pack("<II", width, height))
            f.write(rgba[:, :, [2, 1, 0, 3]].tobytes())
        mine = [swatch_face[face] for face in swatch_face
                if material_name(material_of(unwraps[face[0]][0].data, unwraps[face[0]][0].data.polygons[face[1]])) == name]
        common = max(set(mine), key=mine.count) if mine else (0.0, 0.0)
        look_ = medians.get(name, numpy.array(MATTE))
        tile_list.append({"material": name, "file": file, "width": width, "height": height, "repeat": tile["repeat"],
                          "swatch": [common[0], 1.0 - common[1]], "metalness": round(float(look_[0]), 3), "roughness": round(float(look_[1]), 3)})

    remove_unwrap(layout)
    for copy in textured:
        index = copies.index(copy)
        mesh = copy.data
        # The repeating materials' own coordinates, divided by their repeat ("tiled": GTA's v, 1 - Blender's, over the
        # repeat; write_part turns it back).
        if any(material_name(m) in tiles for m in mesh.materials):
            own = mesh.uv_layers.new(name="tiled")
            first, atlas_ = mesh.uv_layers[0].data, mesh.uv_layers["atlas"].data
            for face in mesh.polygons:
                tile = tiles.get(material_name(material_of(mesh, face)))
                for loop in face.loop_indices:
                    if tile is None:
                        own.data[loop].uv = atlas_[loop].uv
                    else:
                        u, v = first[loop].uv
                        own.data[loop].uv = (u / tile["repeat"], 1.0 - (1.0 - v) / tile["repeat"])
        mesh.calc_loop_triangles()
        groups = {}
        for triangle in mesh.loop_triangles:
            groups.setdefault(triangle.material_index, []).append(triangle)
        for material_index, triangles in sorted(groups.items()):
            material = mesh.materials[material_index] if material_index < len(mesh.materials) else None
            if material_name(material) in tiles and not wheel_copy[textured.index(copy)]:
                write_part(mesh, triangles, bone_of(meshes[index]), meshes[index].name, material, "tiled", mesh.uv_layers["tiled"])
            else:
                write_part(mesh, triangles, bone_of(meshes[index]), meshes[index].name, material, "textured", mesh.uv_layers["atlas"])


def fill_clear(rgb, alpha):
    """The colour of the fully clear pixels from their visible neighbours (pull-push over halved copies): sampled between
    mip levels and texels, clear pixels' own colour (often black or the sheet's backdrop) would ring the decals' edges."""
    h, w = alpha.shape
    if h < 2 or w < 2 or (alpha > 0).all():
        return rgb
    weight = alpha[: h // 2 * 2, : w // 2 * 2]
    summed = (rgb[: h // 2 * 2, : w // 2 * 2] * weight[:, :, None]).reshape(h // 2, 2, w // 2, 2, 3).sum(axis=(1, 3))
    total = weight.reshape(h // 2, 2, w // 2, 2).sum(axis=(1, 3))
    smaller = fill_clear(summed / numpy.maximum(total, 1e-6)[:, :, None], numpy.minimum(total, 1.0))
    larger = numpy.repeat(numpy.repeat(smaller, 2, axis=0), 2, axis=1)
    larger = numpy.pad(larger, ((0, h - larger.shape[0]), (0, w - larger.shape[1]), (0, 0)), mode="edge")
    return numpy.where((alpha > 0)[:, :, None], rgb, larger)


# The decals: a layout of their own over a map of their own, half the colour map's size, <stem>_decals.bgra (as the
# colour map, with its alpha): the colour of their colour map, then its alpha baked the same way (the map's alpha as the
# base colour, into a map read as numbers), then the occlusion (as the colour map's). The port draws them with GTA VI's
# own decal program (see Gta6VehicleBody), which takes the alpha. The liveries (see livery_of) share the map, first, and
# take no occlusion: they lie on the paint, which the game shades itself (and baked on a surface they lie exactly on,
# the occlusion came out dark all over); a third bake (1 on a livery, 0.5 on a decal) tells their pixels apart, and a
# livery's alpha is carried on around its islands (see LIVERY_REACH). Every bake is of emission, the values as they are.
decal_size = max(256, atlas_size // 2)
decals = liveries + decals
if decals:
    sheets = [decal for decal, _ in decals]
    for sheet in sheets:
        sheet.hide_render = False
    lay_out(sheets, 1.0)
    decal_colour = bpy.data.images.new("opensix_decals", decal_size, decal_size, alpha=False)
    decal_alpha = bpy.data.images.new("opensix_decals_alpha", decal_size, decal_size, alpha=False)
    decal_alpha.colorspace_settings.name = "Non-Color"
    decal_nodes = []
    decal_inputs = []
    done = set()
    for sheet in sheets:
        for material in sheet.data.materials:
            if material is None or material.name in done or not material.use_nodes:
                continue
            done.add(material.name)
            tree = material.node_tree
            if is_decal(material) or material.name in livery_sources:
                # Baked as emission, the values exactly as the colour map has them. A diffuse bake of the base colour
                # comes out scaled by the surface's shading (Blender's principled shader keeps the light its specular
                # layer reflects off the diffuse): the police Mustang's opaque livery baked alpha 245 (0.96), and 198 on
                # its left rear quarter, whose faces wind against their normals; GTA VI's decal program dithers what
                # isn't opaque, and the black showed white specks of the paint under it (2026-12-16).
                diffuse = tree.nodes.get("DiffuseSampler")
                output = next((n for n in tree.nodes if n.type == "OUTPUT_MATERIAL" and n.is_active_output), None)                     or next((n for n in tree.nodes if n.type == "OUTPUT_MATERIAL"), None)
                if diffuse is not None and output is not None:
                    emission = tree.nodes.new("ShaderNodeEmission")
                    emission.inputs["Strength"].default_value = 1.0
                    for link in list(output.inputs["Surface"].links):
                        tree.links.remove(link)
                    tree.links.new(emission.outputs[0], output.inputs["Surface"])
                    base = emission.inputs["Color"]
                    tree.links.new(diffuse.outputs["Color"], base)
                    decal_inputs.append((tree, diffuse, base, material.name in livery_sources))
            node = tree.nodes.new("ShaderNodeTexImage")
            node.image = decal_colour
            tree.nodes.active = node
            decal_nodes.append(node)
    bpy.ops.object.select_all(action="DESELECT")
    for sheet in sheets:
        sheet.select_set(True)
    bpy.context.view_layer.objects.active = sheets[0]
    scene = bpy.context.scene
    scene.render.engine = "CYCLES"
    scene.cycles.samples = 1
    scene.render.bake.margin = 16
    cycles_bake(type="EMIT", use_clear=True)
    for tree, diffuse, base, _ in decal_inputs:
        for link in list(base.links):
            tree.links.remove(link)
        tree.links.new(diffuse.outputs["Alpha"], base)
    for node in decal_nodes:
        node.image = decal_alpha
    cycles_bake(type="EMIT", use_clear=True)
    colour = numpy.empty(decal_size * decal_size * 4, dtype=numpy.float32)
    decal_colour.pixels.foreach_get(colour)
    colour = colour.reshape(decal_size, decal_size, 4)
    alpha = numpy.empty(decal_size * decal_size * 4, dtype=numpy.float32)
    decal_alpha.pixels.foreach_get(alpha)
    alpha = numpy.clip(alpha.reshape(decal_size, decal_size, 4)[:, :, 0], 0, 1)
    shaded = numpy.ones((decal_size, decal_size, 1), dtype=numpy.float32)
    livery_islands = None
    if liveries:
        # Which pixels are a livery's (1), a decal's (0.5) or neither (0, cleared), without margins.
        decal_mask = bpy.data.images.new("opensix_decals_livery", decal_size, decal_size, alpha=False)
        decal_mask.colorspace_settings.name = "Non-Color"
        for tree, diffuse, base, livery in decal_inputs:
            for link in list(base.links):
                tree.links.remove(link)
            base.default_value = (1.0, 1.0, 1.0, 1.0) if livery else (0.5, 0.5, 0.5, 1.0)
        for node in decal_nodes:
            node.image = decal_mask
        scene.render.bake.margin = 0
        cycles_bake(type="EMIT", use_clear=True)
        scene.render.bake.margin = 16
        mask = numpy.empty(decal_size * decal_size * 4, dtype=numpy.float32)
        decal_mask.pixels.foreach_get(mask)
        mask = mask.reshape(decal_size, decal_size, 4)[:, :, 0]
        livery_islands = mask > 0.75
        decal_islands = (mask > 0.25) & ~livery_islands
        # (A livery's pixels and the cleared ones go unshaded.)
        shaded = decal_islands[:, :, None].astype(numpy.float32)
    if not no_ao:
        decal_ao = bpy.data.images.new("opensix_decals_ao", decal_size, decal_size, alpha=False)
        for node in decal_nodes:
            node.image = decal_ao
        if scene.world is None:
            scene.world = bpy.data.worlds.new("opensix_world")
        scene.world.light_settings.distance = ao_distance
        scene.cycles.samples = ao_samples
        cycles_bake(type="AO", use_clear=True)
        ao = numpy.empty(decal_size * decal_size * 4, dtype=numpy.float32)
        decal_ao.pixels.foreach_get(ao)
        occlusion = 0.25 + 0.75 * numpy.clip(ao.reshape(decal_size, decal_size, 4)[:, :, :1], 0, 1)
        colour[:, :, :3] *= shaded * occlusion + (1 - shaded)
    rgb = fill_clear(numpy.clip(colour[:, :, :3], 0, 1), numpy.where(alpha >= 1 / 255, alpha, 0))
    if livery_islands is not None:
        # A livery's alpha carried LIVERY_REACH pixels on into the clear space around its islands (not within that of a
        # decal's, whose edge should fade): the margin alone (16 pixels) left the map's smaller levels see-through along
        # the islands' edges, 7% of the police Mustang's livery under alpha 250 at the 128-pixel level and 26% at the
        # 64-pixel one, and the decal program dithers what isn't opaque (white specks of the paint, from afar).
        LIVERY_REACH = max(8, decal_size // 64)

        def grow(region, steps):
            region = region.copy()
            for _ in range(steps):
                grown = region.copy()
                grown[1:, :] |= region[:-1, :]
                grown[:-1, :] |= region[1:, :]
                grown[:, 1:] |= region[:, :-1]
                grown[:, :-1] |= region[:, 1:]
                region = grown
            return region

        near_livery = grow(livery_islands, LIVERY_REACH)
        near_decal = grow(decal_islands, LIVERY_REACH)
        carried = fill_clear(numpy.repeat(numpy.where(livery_islands, alpha, 0)[:, :, None], 3, axis=2), livery_islands.astype(numpy.float32))[:, :, 0]
        around = near_livery & ~near_decal & ~livery_islands & ~decal_islands
        alpha = numpy.where(around, numpy.maximum(alpha, carried), alpha)
    rgba = numpy.empty((decal_size, decal_size, 4), dtype=numpy.uint8)
    rgba[:, :, :3] = (rgb ** (1 / 2.2) * 255 + 0.5).astype(numpy.uint8)
    rgba[:, :, 3] = (alpha * 255 + 0.5).astype(numpy.uint8)
    rgba = rgba[::-1]
    with open(stem + "_decals.bgra", "wb") as f:
        f.write(struct.pack("<II", decal_size, decal_size))
        f.write(rgba[:, :, [2, 1, 0, 3]].tobytes())
    print("DECALS", len(sheets), "objects", f"{decal_size}x{decal_size}", f"clear {float((alpha < 1 / 255).mean()) * 100:.0f}%",
          ", ".join(sorted({m.name for s in sheets for m in s.data.materials if m is not None and is_decal(m)}
                           | {f"{livery_sources[m.name][0].name} (livery {livery_sources[m.name][1]})" for s in sheets for m in s.data.materials
                              if m is not None and m.name in livery_sources})))
    for decal, index in decals:
        mesh = decal.data
        mesh.calc_loop_triangles()
        groups = {}
        for triangle in mesh.loop_triangles:
            groups.setdefault(triangle.material_index, []).append(triangle)
        for material_index, triangles in sorted(groups.items()):
            material = mesh.materials[material_index] if material_index < len(mesh.materials) else None
            # A livery's part names its paint material (shader, layer) and its livery.
            source_material, livery = livery_sources.get(material.name, (material, None)) if material is not None else (None, None)
            write_part(mesh, triangles, bone_of(meshes[index]), meshes[index].name, source_material, "decal", mesh.uv_layers["atlas"], livery)


# Bone positions in the vehicle's space (the armature's rest pose): the port picks the GTA VI vehicle whose wheels and seats
# sit where these do.
bones = {}
# The bones that slide rather than turn (2026-12-16): GTA V's bone flags (Sollumz's bone_properties.flags) give a sliding
# door translation limits and no rotation limits (the V-Class's door_dside_r and door_pside_r: RotX-Z, TransX-Z,
# LimitTranslation; its front doors RotX-Z and LimitRotation). GTA VI flags its own the same way (minivan's door_*_r and
# shifter's door_pside_m 0xF7, hinged doors 0x7F), so the port can say when the donor's door of that name swings instead.
sliding = []
# The axis each panel turns about as it opens (2026-12-16): GTA V and GTA VI both turn a door about its bone's own axis
# that its rotation limit names (Sollumz's LIMIT_ROTATION constraint, in the bone's space: a door's z, a bonnet's x), so
# which way a door opens is the bone's orientation. A car's door bone stands square (its z up); the 300 SL's gullwing
# door bone lies on its side (z along the car, at the roof), the AMG One's butterfly doors lean along the A-pillar, and
# GTA VI's own scissor doors (vitello's) tilt their z across the car. Written as that axis in the vehicle's space, signed
# so the panel opens turning positively about it (right hand), with the angle it opens to in degrees.
hinges = {}
# Each bone's axes in the vehicle's space (its x, y and z, 2026-12-16): GTA V turns a plane's aileron, elevator or flap about
# its bone's x, its rudder about its z and spins a propeller about its y, none with a rotation limit, so the bone's
# orientation is the line the part turns about.
axes = {}
# And each bone's parent: a part on a bone the donor lacks can follow the nearest of its bone's ancestors the donor has
# (the F-22's canopy glass, on window_lf under its canopy door_dside_f).
parents = {}
for obj in bpy.data.objects:
    if obj.type == "ARMATURE":
        for bone in obj.data.bones:
            head = obj.matrix_world @ bone.head_local
            bones.setdefault(bone.name, [round(head.x, 4), round(head.y, 4), round(head.z, 4)])
            frame = obj.matrix_world @ bone.matrix_local
            axes.setdefault(bone.name, [[round(c, 4) for c in frame.col[k].xyz.normalized()] for k in range(3)])
            if bone.parent is not None:
                parents.setdefault(bone.name, bone.parent.name)
            properties = getattr(bone, "bone_properties", None)
            flags = {flag.name for flag in getattr(properties, "flags", [])} if properties is not None else set()
            if "LimitTranslation" in flags and "LimitRotation" not in flags and bone.name not in sliding:
                sliding.append(bone.name)
            pose = obj.pose.bones.get(bone.name)
            limit = next((c for c in pose.constraints if c.type == "LIMIT_ROTATION"), None) if pose is not None else None
            if limit is not None and bone.name not in hinges:
                ranges = [(limit.min_x, limit.max_x) if limit.use_limit_x else (0.0, 0.0),
                          (limit.min_y, limit.max_y) if limit.use_limit_y else (0.0, 0.0),
                          (limit.min_z, limit.max_z) if limit.use_limit_z else (0.0, 0.0)]
                k = max(range(3), key=lambda i: ranges[i][1] - ranges[i][0])
                low, high = ranges[k]
                if high - low > 1e-3:
                    sign = 1.0 if abs(high) >= abs(low) else -1.0
                    axis = (obj.matrix_world @ bone.matrix_local).col[k].xyz.normalized() * sign
                    hinges[bone.name] = {"axis": [round(axis.x, 4), round(axis.y, 4), round(axis.z, 4)],
                                         "angle": round(math.degrees(max(abs(high), abs(low))), 1)}

with open(stem + ".bin", "wb") as f:
    f.write(blob)
used = {p["material"] for p in parts}
absent = {}
for material, names in missing.items():
    if material in used:
        for name, colour in names:
            absent[name] = absent.get(name, False) or colour
if absent:
    print("TEXTURES_MISSING", ", ".join(f"{name}{' (colour)' if colour else ''}" for name, colour in sorted(absent.items())))
with open(stem + ".json", "w", encoding="utf-8") as f:
    json.dump({"source": source, "wheels": wheels, "atlas": os.path.basename(stem) + "_atlas.bgra" if textured else None,
               "decals": os.path.basename(stem) + "_decals.bgra" if decals else None, "tiles": tile_list, "bones": bones, "axes": axes, "parents": parents, "sliding": sliding, "hinges": hinges,
               "looks": material_looks, "missing": absent, "parts": parts}, f, indent=1)
print("EXPORT_OK", len(parts), "parts", sum(p["indices"] for p in parts) // 3, "triangles")
