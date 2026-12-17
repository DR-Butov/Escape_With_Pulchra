"""Imports her ZZZ FBX (AnimeStudio export), drops unwanted meshes, applies the 0.01 object scale and saves a .blend.

Run headless from Blender 5.3:
  blender -b --factory-startup --python tools/clean_zzz_fbx.py -- <in.fbx> <out.blend>

The armature comes in at object scale 0.01, but its rest, the meshes and the location keys are already in metres
(head at about 1.45 m), so she stands 1.7 cm tall. The fix is to set the object scale to 1, not to apply 0.01:
nothing else changes. Checked by comparing every bone's world position on sample frames of every armature action
before and after, which must grow by exactly 1/scale. An existing output is never overwritten.
"""
import os
import sys

import bpy
from mathutils import Vector

DROP_PREFIXES = ("Pulchra_Weapon", "Avatar_Female_Size03_Pulchra_LOD3")
TOLERANCE = 1e-4  # metres


def sample(arm, actions):
    """World positions of all bone heads on a few frames of each action."""
    out = {}
    scene = bpy.context.scene
    for act in actions:
        arm.animation_data.action = act
        if act.slots:
            arm.animation_data.action_slot = act.slots[0]
        start, end = (int(f) for f in act.frame_range)
        for frame in sorted({start, (start + end) // 2, end}):
            scene.frame_set(frame)
            for pb in arm.pose.bones:
                out[(act.name, frame, pb.name)] = (arm.matrix_world @ pb.head).copy()
    return out


def main():
    args = sys.argv[sys.argv.index("--") + 1:]
    src, dst = os.path.abspath(args[0]), os.path.abspath(args[1])
    if os.path.exists(dst):
        raise SystemExit(f"{dst} exists; not overwritten")
    bpy.ops.wm.read_factory_settings(use_empty=True)
    bpy.ops.import_scene.fbx(filepath=src, automatic_bone_orientation=False)

    arm = next(o for o in bpy.data.objects if o.type == "ARMATURE")
    dropped = [o.name for o in bpy.data.objects if o.type == "MESH" and o.name.startswith(DROP_PREFIXES)]
    for name in dropped:
        bpy.data.objects.remove(bpy.data.objects[name])

    if arm.animation_data is None:
        arm.animation_data_create()
    arm_actions = [a for a in bpy.data.actions if a.name.startswith(arm.name + "|")]
    before = sample(arm, arm_actions)

    factor = arm.scale.x
    if not all(abs(s - factor) < 1e-6 for s in arm.scale):
        raise SystemExit(f"Non-uniform armature scale {tuple(arm.scale)}")
    print("CLEAN armature scale", tuple(arm.scale), "location", tuple(arm.location))

    arm.scale = (1.0, 1.0, 1.0)
    for o in bpy.data.objects:
        if o.parent == arm and any(abs(s - 1.0) > 1e-6 for s in o.scale):
            raise SystemExit(f"{o.name} has its own scale {tuple(o.scale)}")

    after = sample(arm, arm_actions)
    worst = max((before[k] / factor - after[k]).length for k in before)
    print(f"CLEAN worst bone drift {worst:.6f} m over {len(before)} samples")
    if worst > TOLERANCE:
        raise SystemExit("Bone positions did not scale uniformly; not saved")

    arm.animation_data.action = next((a for a in arm_actions if "Walk_Loop" in a.name), None)
    for act in bpy.data.actions:
        act.use_fake_user = True
    print("CLEAN dropped", dropped)
    print("CLEAN kept", sorted(o.name for o in bpy.data.objects if o.type == "MESH"))
    print("CLEAN rotation", tuple(round(r, 4) for r in arm.rotation_euler))
    print("CLEAN height", round(max((arm.matrix_world @ b.head_local).z for b in arm.data.bones), 3), "m (top bone head)")
    meshes = [o for o in bpy.data.objects if o.type == "MESH"]
    bpy.context.view_layer.update()
    top = max((o.matrix_world @ Vector(c)).z for o in meshes for c in o.bound_box)
    print("CLEAN mesh top", round(top, 3), "m")
    bpy.ops.wm.save_as_mainfile(filepath=dst, compress=True)
    print("CLEAN saved", dst)


main()
