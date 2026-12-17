"""Puts her hideout model (the ZZZ one the mod shows there) with its skeleton into the hideout animation scene.

Run headless from Blender 5.3 (the version both scenes are in), on a backed-up hideout scene:
  blender -b assets_private/hideout/hideout_anim.blend --python tools/add_zzz_to_hideout_blend.py -- <abs>/assets_private/zzz/pulchra_zzz.blend

What comes over from pulchra_zzz.blend (made by clean_zzz_fbx.py, the source of export_zzz_hideout.py):
  - her armature and the meshes the game shows (Pulchra_Body, Pulchra_Face, with their face shapes); not the mask or
    the hair-shadow mesh, which the hideout does not show;
  - her in-game walk and idle (MainCity_Walk_Loop, MainCity_Idle01_Loop) as actions with a fake user, for reference.
Into a new collection "Pulchra (hideout model)". Nothing else in the scene is changed.

Place: the hideout scene is Unity's space through C alone (export_hideout_anims.py), while pulchra_zzz.blend has her
facing -y, which export_zzz_hideout.py turns with H (180 degrees about z) before C. So the armature here gets H on top
of its own place: she stands at the origin facing +Y, like the scene's spot empties' green arrow, and a pose here goes
to the game as C M C, the same as a pose there through C H M C.
"""
import os
import sys

import bpy
import numpy as np
from mathutils import Matrix

MESHES = ("Pulchra_Body", "Pulchra_Face")
CLIPS = ("MainCity_Walk_Loop", "MainCity_Idle01_Loop")
COLLECTION = "Pulchra (hideout model)"
H = Matrix.Rotation(np.pi, 4, "Z")


def main():
    source = os.path.abspath(sys.argv[sys.argv.index("--") + 1])
    if COLLECTION in bpy.data.collections:
        raise SystemExit(f"{COLLECTION} is already in this scene; not added twice")
    taken = [n for n in MESHES if n in bpy.data.objects]
    if taken:
        raise SystemExit(f"Objects named {taken} are already in this scene")

    with bpy.data.libraries.load(source, link=False) as (src, dst):
        dst.objects = list(MESHES)
        dst.actions = [a for a in src.actions if a.split("|")[1:2] and any(a.split("|")[1].endswith(c) for c in CLIPS)
                       and not a.startswith(("FX_Root|", "Root|"))]
    meshes = [o for o in dst.objects if o is not None]
    if len(meshes) != len(MESHES):
        raise SystemExit("Her meshes were not found in the source")
    arm = meshes[0].parent
    if arm is None or arm.type != "ARMATURE" or any(m.parent != arm for m in meshes):
        raise SystemExit("Her meshes are not children of one armature")

    collection = bpy.data.collections.new(COLLECTION)
    bpy.context.scene.collection.children.link(collection)
    for obj in [arm] + meshes:
        collection.objects.link(obj)
        for modifier in getattr(obj, "modifiers", []):
            if modifier.type == "ARMATURE" and modifier.object is not arm:
                raise SystemExit(f"{obj.name}: its armature modifier does not use her armature")

    for action in dst.actions:
        action.use_fake_user = True
    if arm.animation_data is None:
        arm.animation_data_create()
    arm.animation_data.action = None
    for pb in arm.pose.bones:
        pb.matrix_basis = Matrix.Identity(4)
    # From its own (parentless) transform: a just-loaded object's world matrix is not yet worked out.
    arm.matrix_basis = H @ arm.matrix_basis

    missing = []
    for image in bpy.data.images:
        if image.source == "FILE" and not image.packed_file and image.filepath:
            path = bpy.path.abspath(image.filepath, library=image.library)
            if not os.path.exists(path):
                missing.append(f"{image.name}: {path}")
    bpy.context.view_layer.update()
    lowest = min((arm.matrix_world @ b.head_local).z for b in arm.data.bones)
    print(f"@@ armature {arm.name}, {len(arm.data.bones)} bones, meshes {[m.name for m in meshes]}, "
          f"shapes {[len(m.data.shape_keys.key_blocks) - 1 if m.data.shape_keys else 0 for m in meshes]}, "
          f"actions {[a.name for a in dst.actions]}, lowest bone z {lowest:.3f}")
    head = next(b for b in arm.data.bones if b.name.endswith("Head"))
    print(f"@@ head at {tuple(round(v, 3) for v in arm.matrix_world @ head.head_local)}")
    for b in arm.data.bones:
        if b.name.endswith(("L Foot", "L Toe0", "R Foot")):
            print(f"@@ {b.name} at {tuple(round(v, 3) for v in arm.matrix_world @ b.head_local)}")
    if missing:
        print("@@ textures not found:", missing)
    bpy.ops.wm.save_mainfile()
    print("@@ saved", bpy.data.filepath)


main()
