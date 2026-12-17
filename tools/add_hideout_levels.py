"""Puts every level of the workbench, the rest space and the stash into hideout_anim.blend, and the props collections.

Run headless from Blender 5.3, on a backed-up scene (it is saved in place):
  blender -b assets_private/hideout/hideout_anim.blend --python tools/add_hideout_levels.py -- <abs>/hideout_levels.npz [areas]

areas: the numbers of the areas to add, comma separated, such as 02,04,08 for the water closet, the generator and
the kitchen (2026-11-30, from hideout_levels_2.npz). Without it, the workbench, rest space and stash are done and her
things placed, as on 2026-11-19; with it, only the given areas are touched and nothing already placed is moved.

hideout_levels.npz comes from tools/extract_hideout.py with --only (the levels the user does not have). The levels
already in the Hideout collection (the user's own) are moved out of it into their own collections as well, so each
area level is one collection under Hideout, e.g. "Workbench level 2": switch its eye on to see that level, switch the
user's level off. Only the user's own levels are shown at first.

The props: a collection "Props" with one child per area level, "Props Workbench level 3" and so on, named after the
game's EAreaType. A mesh in one of them is shown in game only while that area is at that level
(tools/export_hideout_props.py). One object may be linked into several of them. Her things the user placed by
2026-11-19 are put into the user's levels: Weapon_01, 02, 05, 06 at the workbench, the mask at the rest space,
Weapon_04, 07, 08 at the stash.
"""
import json
import re
import sys

import bpy
import numpy as np
from mathutils import Matrix

C = np.array([[1, 0, 0, 0], [0, 0, 1, 0], [0, 1, 0, 0], [0, 0, 0, 1]], dtype=np.float64)
ALL_AREAS = {"10": "Workbench", "09": "RestSpace", "03": "Stash", "02": "WaterCloset", "04": "Generator", "08": "Kitchen",
             "24": "WeaponStand"}
ALL_LEVELS = {"Workbench": range(0, 4), "RestSpace": range(0, 4), "Stash": range(1, 5),
              "WaterCloset": range(0, 4), "Generator": range(0, 4), "Kitchen": range(0, 4), "WeaponStand": range(0, 4)}
# The user's levels as logged in game on 2026-11-08.
USER_LEVELS = {"Workbench": 3, "RestSpace": 3, "Stash": 4, "WaterCloset": 3, "Generator": 3, "Kitchen": 3, "WeaponStand": 0}
FIRST_AREAS = ["10", "09", "03"]
AREAS = {}
LEVELS = {}
PLACED = {
    "Workbench": ["Pulchra_Weapon_01", "Pulchra_Weapon_02", "Pulchra_Weapon_05", "Pulchra_Weapon_06"],
    "RestSpace": ["Pulchra_Mask"],
    "Stash": ["Pulchra_Weapon_04", "Pulchra_Weapon_07", "Pulchra_Weapon_08"],
}
PATH = re.compile(r"^(\d\d)_[^/]*/level(\d+)(/|$)")


def collection(name, parent):
    found = bpy.data.collections.get(name)
    if found is None:
        found = bpy.data.collections.new(name)
        parent.children.link(found)
    return found


def layer_collection(name, layer=None):
    layer = layer or bpy.context.view_layer.layer_collection
    if layer.collection.name == name:
        return layer
    for child in layer.children:
        found = layer_collection(name, child)
        if found:
            return found
    return None


def area_level(path):
    match = PATH.match(path)
    if not match or match.group(1) not in AREAS:
        return None
    return AREAS[match.group(1)], int(match.group(2))


def main():
    args = sys.argv[sys.argv.index("--") + 1:]
    npz_path = args[0]
    chosen = args[1].split(",") if len(args) > 1 else FIRST_AREAS
    AREAS.update({number: ALL_AREAS[number] for number in chosen})
    LEVELS.update({name: ALL_LEVELS[name] for name in AREAS.values()})
    place = len(args) <= 1
    hideout = bpy.data.collections["Hideout"]
    grey = bpy.data.materials.get("HideoutGrey") or bpy.data.materials.new("HideoutGrey")
    level_collections = {}
    for area, levels in LEVELS.items():
        for level in levels:
            level_collections[(area, level)] = collection(f"{area} level {level}", hideout)

    moved = 0
    for obj in list(hideout.objects):
        key = area_level(obj.get("unity_path", ""))
        if key in level_collections:
            level_collections[key].objects.link(obj)
            hideout.objects.unlink(obj)
            moved += 1

    data = np.load(npz_path)
    vertices, triangles = data["vertices"], data["triangles"]
    vertex_offsets, triangle_offsets = data["vertex_offsets"], data["triangle_offsets"]
    names = json.loads(str(data["names"]))
    materials = json.loads(str(data["materials"]))
    meshes, added, skipped = {}, 0, 0
    for index, (mesh_id, matrix) in enumerate(zip(data["instances"], data["matrices"])):
        key = area_level(names[index])
        if key not in level_collections or key[1] == USER_LEVELS[key[0]]:
            skipped += 1
            continue
        if mesh_id not in meshes:
            v = vertices[vertex_offsets[mesh_id]:vertex_offsets[mesh_id + 1]][:, [0, 2, 1]]
            t = triangles[triangle_offsets[mesh_id]:triangle_offsets[mesh_id + 1]][:, [0, 2, 1]]
            mesh = bpy.data.meshes.new("hideout_level_mesh_%d" % mesh_id)
            mesh.from_pydata(v.tolist(), [], t.tolist())
            mesh.materials.append(grey)
            mesh.validate()
            meshes[mesh_id] = mesh
        obj = bpy.data.objects.new(names[index].rsplit("/", 1)[-1], meshes[mesh_id])
        obj.matrix_world = Matrix((C @ matrix.astype(np.float64) @ C).tolist())
        obj.hide_select = True
        obj["unity_path"] = names[index]
        obj["material"] = materials[index]
        level_collections[key].objects.link(obj)
        added += 1

    for (area, level), coll in level_collections.items():
        layer = layer_collection(coll.name)
        layer.hide_viewport = level != USER_LEVELS[area]
        coll.hide_render = level != USER_LEVELS[area]

    props = collection("Props", bpy.context.scene.collection)
    for area, levels in LEVELS.items():
        for level in levels:
            collection(f"Props {area} level {level}", props)
    placed = 0
    for area, names_placed in (PLACED.items() if place else ()):
        target = bpy.data.collections[f"Props {area} level {USER_LEVELS[area]}"]
        for name in names_placed:
            obj = bpy.data.objects.get(name)
            if obj is None:
                print(f"@@ no {name}")
                continue
            if obj.name not in target.objects:
                target.objects.link(obj)
            for other in list(obj.users_collection):
                if other != target and not other.name.startswith("Props "):
                    other.objects.unlink(obj)
            placed += 1

    counts = {c.name: len(c.objects) for c in level_collections.values()}
    print("@@" + json.dumps({"moved": moved, "added": added, "skipped": skipped, "placed": placed, "levels": counts}))
    bpy.ops.wm.save_mainfile()


main()
