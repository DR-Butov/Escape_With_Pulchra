"""Puts PulchraRig's bones back where another copy of the scene has them, in Edit Mode, leaving the mesh, and saves.

  blender -b assets_private/hideout/hideout_anim.blend --python tools/restore_rig_bones.py -- <reference.blend>

Used 2026-11-16 to undo the user's joint edit (knees, ankles, toes, left forearm), at the user's request, from
hideout_anim_before_anchor_keys.blend. Only bones whose head or tail differs by over 0.01 mm are touched; the actions
and everything else in the scene stay.
"""
import sys

import bpy

RIG = "PulchraRig"


def rest_of(path):
    with bpy.data.libraries.load(path) as (source, target):
        target.armatures = [name for name in source.armatures]
    armatures = list(target.armatures)
    rest = {}
    for armature in armatures:
        if armature.name.startswith(RIG) or len(armatures) == 1:
            rest = {b.name: (b.head_local.copy(), b.tail_local.copy()) for b in armature.bones}
            break
    for armature in armatures:
        bpy.data.armatures.remove(armature)
    return rest


def main():
    reference = sys.argv[sys.argv.index("--") + 1]
    rest = rest_of(reference)
    if not rest:
        raise SystemExit(f"No {RIG} armature in {reference}")
    rig = bpy.data.objects[RIG]
    bpy.context.view_layer.objects.active = rig
    bpy.ops.object.mode_set(mode="EDIT")
    moved = []
    for bone in rig.data.edit_bones:
        if bone.name not in rest:
            continue
        head, tail = rest[bone.name]
        if (bone.head - head).length > 1e-5 or (bone.tail - tail).length > 1e-5:
            roll = bone.roll
            bone.head, bone.tail = head, tail
            bone.roll = roll
            moved.append(bone.name)
    bpy.ops.object.mode_set(mode="OBJECT")
    worst = max(((b.head_local - rest[b.name][0]).length for b in rig.data.bones if b.name in rest), default=0.0)
    print(f"@@restored {len(moved)} bones: {moved}; largest difference left {worst * 1000:.3f} mm")
    bpy.ops.wm.save_mainfile()
    print("@@saved " + bpy.data.filepath)


main()
