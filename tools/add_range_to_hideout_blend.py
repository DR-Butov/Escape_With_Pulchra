"""Puts the shooting range's pieces into hideout_anim.blend for the user: targets and the reference guns.

Run headless from Blender 5.3, on a backed-up scene (it is saved in place):
  blender -b assets_private/hideout/hideout_anim.blend --python tools/add_range_to_hideout_blend.py -- <abs range_weapons.json>

range_weapons.json comes from tools/extract_range_weapons.py. In a collection "Range":
- Range_Target_01 ... : empties she shoots at, first set at the middle of the range's target boards (the
  Shooting_range_target and Target_white objects); move them, add more (any object named Range_Target...), or delete.
- Range_Rifle (an AK-74M) and Range_Pistol (a Glock 17): grey meshes held by her right hand bone (parented to it),
  each with its markers as empties: weapon_R_hand_marker (where the hand holds it), weapon_L_IK_marker, fireport.
  First set with the hand marker at the hand, barrel along her facing. Place each in her hand in its aim clip
  (Range_Rifle_Aim, Range_Pistol_Aim); the pistol starts hidden. In game the real gun's own weapon_R_hand_marker goes
  where the reference's sits in the hand bone's space, so any gun sits as the reference does.
Run again on a scene that has them, it only swaps each reference's mesh for the new one (same gun space): where it
sits, its keys and its markers stay as the user left them.
tools/export_hideout_activities.py writes them, with spot_range as where she stands, into hideout_range.json.

Space: a Unity point p is C p in the scene. The guns' points are in their "weapon" transform's space, so a mesh
holds C p and a marker's local matrix is C M C. Their barrel is Unity -y and their top +z, Blender's -z and +y.
"""
import json
import math
import sys

import bpy
from mathutils import Matrix, Vector

ARMATURE = "Avatar_Female_Size03_Pulchra_MainCity"
HAND = "Bip001 R Hand"
C = Matrix(((1, 0, 0, 0), (0, 0, 1, 0), (0, 1, 0, 0), (0, 0, 0, 1)))
TARGET_SOURCES = ("Shooting_range_target_LOD0", "Target_white_LOD0")
NAMES = {"rifle": "Range_Rifle", "pistol": "Range_Pistol"}


def collection(name):
    found = bpy.data.collections.get(name)
    if found is None:
        found = bpy.data.collections.new(name)
        bpy.context.scene.collection.children.link(found)
    return found


def centre(obj):
    corners = [obj.matrix_world @ Vector(c) for c in obj.bound_box]
    return sum(corners, Vector()) / 8


def add_markers(obj, gun, kind, group):
    """The gun's markers as empties under it, those not in the scene yet."""
    made = []
    for marker, m in gun["markers"].items():
        name = f"{marker}.{kind}"
        if bpy.data.objects.get(name) is not None:
            continue
        empty = bpy.data.objects.new(name, None)
        empty.empty_display_type = "ARROWS"
        empty.empty_display_size = 0.03
        group.objects.link(empty)
        empty.parent = obj
        empty.matrix_parent_inverse = Matrix.Identity(4)
        empty.matrix_basis = C @ Matrix(m) @ C
        made.append(name)
    return made


def main():
    data = json.load(open(sys.argv[sys.argv.index("--") + 1], encoding="utf8"))
    arm = bpy.data.objects[ARMATURE]
    if HAND not in arm.pose.bones:
        raise SystemExit(f"@@ no bone {HAND} on {ARMATURE}")
    group = collection("Range")
    bpy.context.view_layer.update()

    sources = sorted((o for o in bpy.data.objects if o.name.startswith(TARGET_SOURCES)), key=lambda o: o.name)
    made = 0
    if not any(o.name.startswith("Range_Target") for o in bpy.data.objects):
        for number, source in enumerate(sources, start=1):
            target = bpy.data.objects.new(f"Range_Target_{number:02d}", None)
            target.empty_display_type = "SPHERE"
            target.empty_display_size = 0.08
            target.location = centre(source)
            group.objects.link(target)
            made += 1

    hand = arm.matrix_world @ arm.pose.bones[HAND].head
    grey = bpy.data.materials.get("Range reference") or bpy.data.materials.new("Range reference")
    grey.diffuse_color = (0.35, 0.35, 0.38, 1)
    guns = []
    for kind, gun in data.items():
        name = NAMES[kind]
        verts, faces = [], []
        for part in gun["meshes"]:
            base = len(verts)
            verts += [(x, z, y) for x, y, z in part["vertices"]]
            faces += [(base + a, base + c, base + b) for a, b, c in part["triangles"]]
        mesh = bpy.data.meshes.new(name)
        mesh.from_pydata(verts, [], faces)
        mesh.validate()
        mesh.materials.append(grey)
        existing = bpy.data.objects.get(name)
        if existing is not None:
            old = existing.data
            existing.data = mesh
            if old.users == 0:
                bpy.data.meshes.remove(old)
            mesh.name = name
            added = add_markers(existing, gun, kind, group)
            guns.append(f"{name}: mesh swapped ({len(verts)} vertices, {len(gun['meshes'])} parts), placement kept,"
                        f" markers added {added}")
            continue
        obj = bpy.data.objects.new(name, mesh)
        group.objects.link(obj)
        markers = add_markers(obj, gun, kind, group)
        # Barrel along her facing (+y), top up: the gun's -z to +y, its +y to +z.
        turn = Matrix.Rotation(math.radians(90), 4, "X")
        hand_local = C @ Matrix(gun["markers"]["weapon_R_hand_marker"]) @ C
        world = Matrix.Translation(hand) @ turn @ Matrix.Translation(-hand_local.to_translation())
        obj.parent = arm
        obj.parent_type = "BONE"
        obj.parent_bone = HAND
        bpy.context.view_layer.update()
        obj.matrix_world = world
        if kind == "pistol":
            obj.hide_set(True)
            obj.hide_render = True
        guns.append(f"{name} ({len(verts)} vertices, markers {sorted(markers)})")
    print("@@" + json.dumps({"targets made": made, "guns": guns}))
    bpy.ops.wm.save_mainfile()


main()
