"""Import one outfit of a GTA V add-on ped (its .ydd parts, skinned to the ped's .yft skeleton) through Sollumz and
save it as a .blend and a skinned .glb.

    blender --background --python import_gtav_ped.py -- <ped folder> <output stem> <part,part,...> [part=variant,...] [dictionary.ydd]

e.g. ... -- work/cj/source work/cj/cj_gtav head_000_r,uppr_000_u,lowr_000_u,feet_000_u,hand_000_r,teef_000_u,hair_002_u

Two layouts: a file per component (head_000_r.ydd, head_diff_000_a_whi.ytd...), or a single-file ped (one .ydd holding
every component, named by hash, and one .ytd), given as the last argument. Each kept component's meshes are named
<component>_mesh. Needs Sollumz with PyMateria (binary formats). The skeleton is the first .yft in the ped folder.
"""
import os
import sys

import bpy

KINDS = ["head", "berd", "hair", "uppr", "lowr", "hand", "feet", "teef", "accs", "task", "decl", "jbib"]


def addon_prefs():
    for name, addon in bpy.context.preferences.addons.items():
        if name.endswith("sollumz"):
            return addon.preferences
    raise SystemExit("Sollumz is not enabled")


def joaat(text):
    h = 0
    for c in text.lower().encode():
        h = (h + c) & 0xFFFFFFFF
        h = (h + (h << 10)) & 0xFFFFFFFF
        h ^= h >> 6
    h = (h + (h << 3)) & 0xFFFFFFFF
    h ^= h >> 11
    return (h + (h << 15)) & 0xFFFFFFFF


# Component names by hash (a single-file ped's drawables import as hash_XXXXXXXX).
COMPONENTS = {joaat(f"{k}_{n:03}_{s}"): f"{k}_{n:03}_{s}" for k in KINDS for n in range(200) for s in "ur"}


def component_name(name):
    base = name.split(".")[0]
    if base.lower().startswith("hash_"):
        try:
            return COMPONENTS.get(int(base[5:], 16))
        except ValueError:
            return None
    return base if base in COMPONENTS.values() else None


def colour_set(folder, part, variant):
    """The colour texture set of a drawable (uppr_001_u, variant a): uppr_diff_001_a_<any>.ytd; None when there is none."""
    kind, number = part.split("_")[0], part.split("_")[1]
    prefix = f"{kind}_diff_{number}_{variant}_"
    found = sorted(f for f in os.listdir(folder) if f.lower().startswith(prefix) and f.lower().endswith(".ytd"))
    return found[0] if found else None


def armature_of(mesh):
    return next((m.object for m in mesh.modifiers if m.type == "ARMATURE" and m.object), None)


def rebind_to_ped_skeleton(meshes):
    """A ped's parts can import skinned to different skeletons (the ped's .yft, or one a drawable brings of its own) that
    don't list the bones alike: Mai S's head brings 111 bones where her .yft has 107, and read in its own skeleton her
    face followed her right forearm (RB_R_ForeArmRoll for SKEL_Head) and stood behind her head once the arms were posed.
    A part's weights are bone numbers; each part whose skeleton differs from another's is read with each skeleton's
    bone of the same number and keeps the reading that puts its vertices nearest their bones."""
    from collections import Counter
    skeletons = list(dict.fromkeys(a for a in (armature_of(m) for m in meshes) if a is not None))
    if len(skeletons) < 2:
        return
    lists = {a: [b.name for b in a.data.bones] for a in skeletons}
    for mesh in meshes:
        own = armature_of(mesh)
        if own is None or all(lists[a] == lists[own] for a in skeletons):
            continue
        number = {name: i for i, name in enumerate(lists[own])}
        groups = {g.index: g.name for g in mesh.vertex_groups}
        step = max(1, len(mesh.data.vertices) // 2000)
        sample = [mesh.data.vertices[i] for i in range(0, len(mesh.data.vertices), step)]

        def cost(skeleton):
            total, count = 0.0, 0
            for v in sample:
                if not v.groups:
                    continue
                name = groups.get(max(v.groups, key=lambda g: g.weight).group)
                if name not in number or number[name] >= len(lists[skeleton]):
                    continue
                at = skeleton.matrix_world @ skeleton.data.bones[number[name]].head_local
                total += ((mesh.matrix_world @ v.co) - at).length
                count += 1
            return total / count if count else float("inf")

        costs = {a: cost(a) for a in skeletons}
        best = min(skeletons, key=lambda a: costs[a])
        if best == own or not costs[best] < costs[own] * 0.8 or lists[best] == lists[own]:
            continue
        renamed = {name: lists[best][number[name]] for name in groups.values() if name in number and number[name] < len(lists[best])}
        for g in mesh.vertex_groups:   # through temporary names: the new names may be the old ones of others
            if g.name in renamed:
                g.name = "__rebind__" + g.name
        for g in mesh.vertex_groups:
            if g.name.startswith("__rebind__"):
                g.name = renamed[g.name[len("__rebind__"):]]
        next(m for m in mesh.modifiers if m.type == "ARMATURE").object = best
        # The glTF export skins a mesh with its parent armature, not its modifier's: the old skeleton, never posed by the fit
        # once no part used it, became the build's rig and Mai S's arms and fingers were measured on it (2026-12-14).
        world = mesh.matrix_world.copy()
        mesh.parent = best
        mesh.matrix_world = world
        print(f"rebound {mesh.name} from {own.name} ({len(lists[own])} bones, vertices {costs[own]:.2f} m from their bones) "
              f"to {best.name} ({len(lists[best])} bones, {costs[best]:.2f} m)")
        if not any(armature_of(m) == own for m in meshes) and not any(c.type == "MESH" for c in own.children_recursive):
            skeletons.remove(own)
            bpy.data.objects.remove(own)


def main():
    args = sys.argv[sys.argv.index("--") + 1:] if "--" in sys.argv else []
    if len(args) < 3:
        raise SystemExit(__doc__)
    folder, stem, parts = os.path.abspath(args[0]), os.path.abspath(args[1]), args[2].split(",")
    # Optional: part=variant,... (texture variant letters; a by default), then a single-file ped's dictionary.
    variants = dict(pair.split("=") for pair in args[3].split(",") if "=" in pair) if len(args) > 3 else {}
    dictionary = args[4] if len(args) > 4 and args[4] else None
    files = [dictionary] if dictionary else [f"{part}.ydd" for part in parts]
    missing = [f for f in files if not os.path.isfile(os.path.join(folder, f))]
    if missing:
        raise SystemExit(f"missing in {folder}: {missing}")

    for obj in list(bpy.data.objects):   # an empty scene (factory settings would also switch Sollumz off)
        bpy.data.objects.remove(obj)
    settings = addon_prefs().import_settings
    settings.dwd_import_external_skeleton = "FROM_DIR"
    bpy.ops.sollumz.import_assets(directory=folder + os.sep, files=[{"name": f} for f in files])

    def drawable_of(obj):
        """The component an object belongs to: its nearest ancestor (or itself) named after one, else its top parent."""
        top = obj
        while obj is not None:
            if component_name(obj.name) in parts:
                return component_name(obj.name)
            top = obj
            obj = obj.parent
        return top.name

    if dictionary:
        # Keep the chosen components only (and no cloth or bounds), and name their meshes after them.
        unwanted = set()
        for obj in bpy.data.objects:
            name = component_name(obj.name)
            if name is not None and name not in parts:
                unwanted.update(o.name for o in [obj] + list(obj.children_recursive))
            elif obj.type == "MESH" and (".cloth" in obj.name or "Bound" in obj.name or drawable_of(obj) not in parts):
                unwanted.add(obj.name)
        for name in unwanted:
            if name in bpy.data.objects:
                bpy.data.objects.remove(bpy.data.objects[name])
        for mesh in [o for o in bpy.data.objects if o.type == "MESH"]:
            mesh.name = drawable_of(mesh) + "_mesh"
    rebind_to_ped_skeleton([o for o in bpy.data.objects if o.type == "MESH"])

    # A ped's colour maps are in separate dictionaries named after them (uppr_diff_000_a_uni.ytd), or, for a single-file
    # ped, all in its own .ytd; the parts only reference them, so they import empty. As the game picks them, each drawable
    # wears the set of its own number and the chosen variant (uppr_001_u -> uppr_diff_001_a_*), whatever its shader names
    # (mods keep stale names: this CJ's tank top names the tee's set), else the set its shader names. Resolved per
    # drawable, so parts sharing a texture name still get their own.
    loaded = {}

    def images_of(ytd):
        if ytd not in loaded:
            before = set(bpy.data.images)
            bpy.ops.sollumz.import_assets(directory=folder + os.sep, files=[{"name": ytd}])
            loaded[ytd] = [i for i in set(bpy.data.images) - before if i.size[0] > 0]
        return loaded[ytd]

    def colour_in(images, *wanted):
        named = next((i for i in images for w in wanted if w and i.name.split(".")[0].lower().startswith(w.lower())), None)
        return named or next((i for i in sorted(images, key=lambda i: -i.size[0] * i.size[1])
                              if not any(t in i.name.lower() for t in ("normal", "spec", "n.dds", "s.dds"))), None)

    shared = sorted(f for f in os.listdir(folder) if f.lower().endswith(".ytd") and dictionary and
                    f.lower() == os.path.splitext(dictionary)[0].lower() + ".ytd")
    empty, found = 0, 0
    for mesh in [o for o in bpy.data.objects if o.type == "MESH"]:
        drawable = drawable_of(mesh)
        for slot in mesh.material_slots:
            if slot.material is None or not slot.material.use_nodes:
                continue
            for node in slot.material.node_tree.nodes:
                image = getattr(node, "image", None)
                if node.type != "TEX_IMAGE" or image is None or image.size[0] != 0 or image.name == "givemechecker":
                    continue
                if any(t in image.name.lower() for t in ("normal", "spec")):
                    continue
                empty += 1
                name = image.name.split(".")[0]
                colour = None
                if drawable in parts:
                    kind, number = drawable.split("_")[0], drawable.split("_")[1]
                    prefix = f"{kind}_diff_{number}_{variants.get(drawable, 'a')}_"
                    ytd = colour_set(folder, drawable, variants.get(drawable, "a"))
                    if ytd is not None:
                        colour = colour_in(images_of(ytd), name, ytd[:-4])
                    elif shared:
                        # A single-file ped: the set's texture by name in the ped's own .ytd.
                        colour = next((i for i in images_of(shared[0]) if i.name.lower().startswith(prefix)), None) or \
                            next((i for i in images_of(shared[0]) if i.name.split(".")[0].lower() == name.lower()), None)
                if colour is None and os.path.isfile(os.path.join(folder, f"{name}.ytd")):
                    colour = colour_in(images_of(f"{name}.ytd"), name)
                if colour is not None:
                    node.image = colour
                    found += 1
    print(f"textures: {found} of {empty} colour maps found")
    for image in bpy.data.images:
        if image.source == "FILE" and image.size[0] > 0 and not image.packed_file:
            image.pack()

    meshes = [o for o in bpy.data.objects if o.type == "MESH"]
    armatures = [o for o in bpy.data.objects if o.type == "ARMATURE"]
    print(f"imported {len(meshes)} meshes, {len(armatures)} armatures, "
          f"{sum(len(m.data.vertices) for m in meshes)} vertices: {', '.join(sorted(m.name for m in meshes))}")

    os.makedirs(os.path.dirname(stem), exist_ok=True)
    bpy.ops.wm.save_as_mainfile(filepath=stem + ".blend")
    bpy.ops.export_scene.gltf(filepath=stem + ".glb", export_format="GLB", export_skins=True, export_yup=True,
                              export_apply=False)
    print(f"saved {stem}.blend and {stem}.glb")


main()
