"""Carries a Mixamo walk onto PulchraRig as a new action, leaving every other action as it is.

Run headless from Blender 5.3 (the version the scene is saved in) with the hideout scene open:
  blender -b assets_private/hideout/hideout_anim.blend --python tools/retarget_walk.py -- <Walking.blend> [action name]

How:
  - Each mapped rig bone takes its Mixamo bone's turn from that bone's rest: R(f) = D(f) K R_rest, where D(f) is the
    Mixamo bone's world turn from its own rest and K turns the rig bone's rest frame onto the Mixamo bone's. A frame is
    the bone's segment (its joint to the next joint) plus a side: forward for the spine and legs, up for the collarbone
    and upper arm, the thumb side for the forearm and hand. So the rig follows the Mixamo pose, whatever either rest is
    (Mixamo's T-pose, the rig's EFT pose with arms forward). Feet and toes ("rest") take the Mixamo turn from rest
    as it is (K = 1): Mixamo's foot points 40 degrees down at rest and EFT's 15, and copying that direction stood her
    on her toes.
  - The pelvis moves as the hips do, scaled by the hip heights, with the walk's travel taken out (the mod moves her).
    Her legs are not Mixamo's, so each frame the pelvis is then raised or lowered until the lower foot (its ankle or
    toe joint, whichever is lower against its rest height) stands where it stands at rest.
  - Every rig bone is keyed each frame; unmapped bones (twist bones, fingers, tail, ears, hair, coat) at rest, so
    nothing is left over from another clip. The rig object's place is keyed as it stands, as the clip exporter asks.
  - The source's last frame repeats its first (a Mixamo loop). The clip player runs a loop from its last frame onto
    its first, so the last frame is kept and made exactly the first when they match.

Bone lengths stay the rig's; only rotations and the pelvis position are written.
"""
import sys

import bpy
import numpy as np
from mathutils import Matrix, Quaternion, Vector

RIG = "PulchraRig"
SOURCE = "Armature"
P = "mixamorig:"

# rig bone: (Mixamo bone, rig joint the segment runs to, Mixamo joint it runs to, side)
MAP = {
    "Base HumanPelvis": ("Hips", "Base HumanSpine1", "Spine", "forward"),
    "Base HumanSpine1": ("Spine", "Base HumanSpine2", "Spine1", "forward"),
    "Base HumanSpine2": ("Spine1", "Base HumanSpine3", "Spine2", "forward"),
    "Base HumanSpine3": ("Spine2", "Base HumanNeck", "Neck", "forward"),
    "Base HumanNeck": ("Neck", "Base HumanHead", "Head", "forward"),
    "Base HumanHead": ("Head", None, "HeadTop_End", "forward"),
}
for side, mixamo in (("L", "Left"), ("R", "Right")):
    MAP.update({
        f"Base Human{side}Thigh1": (f"{mixamo}UpLeg", f"Base Human{side}Calf", f"{mixamo}Leg", "forward"),
        f"Base Human{side}Calf": (f"{mixamo}Leg", f"Base Human{side}Foot", f"{mixamo}Foot", "forward"),
        f"Base Human{side}Foot": (f"{mixamo}Foot", f"Base Human{side}Toe", f"{mixamo}ToeBase", "rest"),
        f"Base Human{side}Toe": (f"{mixamo}ToeBase", None, f"{mixamo}Toe_End", "rest"),
        f"Base Human{side}Collarbone": (f"{mixamo}Shoulder", f"Base Human{side}Upperarm", f"{mixamo}Arm", "up"),
        f"Base Human{side}Upperarm": (f"{mixamo}Arm", f"Base Human{side}Forearm1", f"{mixamo}ForeArm", "up"),
        f"Base Human{side}Forearm1": (f"{mixamo}ForeArm", f"Base Human{side}Palm", f"{mixamo}Hand", "thumb"),
        f"Base Human{side}Palm": (f"{mixamo}Hand", f"Base Human{side}Digit21", f"{mixamo}HandIndex1", "thumb"),
    })
MATCH_TOLERANCE = 1e-3  # quaternion components: the last frame repeats the first


def frame(primary, secondary):
    """Rotation whose y is the primary direction and whose z is the side, made orthogonal."""
    y = primary.normalized()
    z = (secondary - secondary.dot(y) * y).normalized()
    x = y.cross(z)
    return Matrix((x, y, z)).transposed()


def flat(v):
    return Vector((v.x, v.y, 0.0)).normalized()


def main():
    args = sys.argv[sys.argv.index("--") + 1:]
    source_path = args[0]
    name = args[1] if len(args) > 1 else "PulchraWalk"
    if name in bpy.data.actions:
        raise SystemExit(f"Action {name} exists; not overwritten")
    scene = bpy.context.scene
    rig = bpy.data.objects[RIG]
    kept_action = rig.animation_data.action if rig.animation_data else None
    kept_slot = rig.animation_data.action_slot if rig.animation_data else None

    with bpy.data.libraries.load(source_path, link=False) as (data_from, data_to):
        data_to.objects = [SOURCE]
    src = data_to.objects[0]
    scene.collection.objects.link(src)
    src_action = src.animation_data.action
    start, end = (int(round(f)) for f in src_action.frame_range)
    fps = scene.render.fps / scene.render.fps_base

    # Rest, in rig armature space for the rig and world space for the source.
    rig_rest = {b.name: b.matrix_local.copy() for b in rig.data.bones}
    rig_head = {n: m.to_translation() for n, m in rig_rest.items()}
    bpy.context.view_layer.update()
    src_rest = {b.name[len(P):]: src.matrix_world @ b.matrix_local for b in src.data.bones}
    src_head = {n: m.to_translation() for n, m in src_rest.items()}

    # Her facing in each: from the feet to the toes, on the ground; up is world (rig) z in both.
    rig_forward = flat(sum((rig_head[f"Base Human{s}Toe"] - rig_head[f"Base Human{s}Foot"] for s in "LR"), Vector()))
    src_forward = flat(sum((src_head[f"{s}ToeBase"] - src_head[f"{s}Foot"] for s in ("Left", "Right")), Vector()))
    up = Vector((0, 0, 1))
    align = frame(rig_forward, up) @ frame(src_forward, up).transposed()  # source world -> rig space
    src_rest = {n: align.to_4x4() @ m for n, m in src_rest.items()}
    src_head = {n: m.to_translation() for n, m in src_rest.items()}

    def side_vector(kind, heads, forward, bone_side):
        if kind == "forward":
            return forward
        if kind == "up":
            return up
        if heads is rig_head:  # the thumb side: from the little finger's base to the index finger's
            return rig_head[f"Base Human{bone_side}Digit21"] - rig_head[f"Base Human{bone_side}Digit51"]
        return forward  # Mixamo's T-pose: palms down, thumbs forward

    calibration = {}
    for bone, (sbone, joint, sjoint, kind) in MAP.items():
        if kind == "rest":
            calibration[bone] = Matrix.Identity(3)
            continue
        bone_side = "L" if "HumanL" in bone else "R"
        if joint is None:  # the last bone of a chain: along its parent's segment
            parent = rig.data.bones[bone].parent.name
            rig_dir = rig_head[bone] - rig_head[parent]
            if bone.endswith("Toe"):
                rig_dir = rig_forward
            elif bone.endswith("Head"):
                rig_dir = up
        else:
            rig_dir = rig_head[joint] - rig_head[bone]
        src_dir = src_head[sjoint] - src_head[sbone]
        f_rig = frame(rig_dir, side_vector(kind, rig_head, rig_forward, bone_side))
        f_src = frame(src_dir, side_vector(kind, src_head, rig_forward, bone_side))
        calibration[bone] = f_src @ f_rig.transposed()

    hip_ratio = rig_head["Base HumanPelvis"].z / src_head["Hips"].z

    # Pose per frame in rig armature space.
    def depth(b):
        return 0 if b.parent is None else 1 + depth(b.parent)
    order = sorted(rig.data.bones, key=depth)
    poses = []
    pelvis_shift = []
    for f in range(start, end + 1):
        scene.frame_set(f)
        world = {b.name[len(P):]: align.to_4x4() @ src.matrix_world @ b.matrix for b in src.pose.bones}
        arm = {}
        for bone in order:
            n = bone.name
            if n in MAP:
                sbone = MAP[n][0]
                turn = world[sbone].to_3x3().normalized() @ src_rest[sbone].to_3x3().normalized().inverted()
                rot = turn @ calibration[n] @ rig_rest[n].to_3x3().normalized()
            else:
                parent = bone.parent.name if bone.parent else None
                rel = (rig_rest[parent].inverted() @ rig_rest[n]) if parent else rig_rest[n]
                rot = (arm[parent].to_3x3().normalized() @ rel.to_3x3().normalized()) if parent else rig_rest[n].to_3x3()
            if bone.parent is None:
                pos = rig_head[n] + (world["Hips"].to_translation() - src_head["Hips"]) * hip_ratio
                pelvis_shift.append(pos - rig_head[n])
            else:
                parent = bone.parent.name
                rel = rig_rest[parent].inverted() @ rig_rest[n]
                pos = arm[parent] @ rel.to_translation()
            m = rot.to_4x4()
            m.translation = pos
            arm[n] = m
        poses.append(arm)

    # Take out the travel: a straight line from the first frame to the last, along her facing.
    root = "Base HumanPelvis"
    travel = (pelvis_shift[-1] - pelvis_shift[0])
    steps = len(poses) - 1
    for i, arm in enumerate(poses):
        arm[root].translation -= travel * (i / steps)

    # On the ground: every bone moves with the pelvis, so one vertical shift per frame.
    contacts = ["Base HumanLFoot", "Base HumanLToe", "Base HumanRFoot", "Base HumanRToe"]
    lifts = []
    for arm in poses:
        lowest = min(arm[n].translation.z - rig_head[n].z for n in contacts)
        lifts.append(-lowest)
        for m in arm.values():
            m.translation.z -= lowest

    # Local values, sign-continuous quaternions.
    rows = []
    previous = {}
    for arm in poses:
        row = {}
        for bone in order:
            n = bone.name
            if bone.parent:
                rest_rel = rig_rest[bone.parent.name].inverted() @ rig_rest[n]
                pose_rel = arm[bone.parent.name].inverted() @ arm[n]
            else:
                rest_rel = rig_rest[n]
                pose_rel = arm[n]
            basis = rest_rel.inverted() @ pose_rel
            loc, q, _ = basis.decompose()
            if n in previous and previous[n].dot(q) < 0:
                q = -q
            previous[n] = q
            row[n] = (loc, q)
        rows.append(row)
    last, first = rows[-1], rows[0]
    worst = max(max(abs(a - b) for a, b in zip(last[n][1], first[n][1])) for n in MAP)
    looped = worst < MATCH_TOLERANCE
    if looped:
        rows[-1] = dict(first)

    action = bpy.data.actions.new(name)
    action.use_fake_user = True
    rig.animation_data_create()
    rig.animation_data.action = action
    place_loc, place_rot = rig.location.copy(), rig.rotation_euler.copy()
    for i, row in enumerate(rows):
        for bone in order:
            pb = rig.pose.bones[bone.name]
            pb.rotation_mode = "QUATERNION"
            loc, q = row[bone.name]
            pb.location = loc if bone.parent is None else Vector()
            pb.rotation_quaternion = q
            pb.scale = Vector((1, 1, 1))
            for path in ("location", "rotation_quaternion", "scale"):
                pb.keyframe_insert(path, frame=i)
    rig.location, rig.rotation_euler = place_loc, place_rot
    rig.keyframe_insert("location", frame=0)
    rig.keyframe_insert("rotation_euler", frame=0)

    # Checks: the feet on the ground, the travel.
    feet = []
    for i in range(len(rows)):
        scene.frame_set(i)
        feet.append(min(rig.pose.bones[f"Base Human{s}Toe"].head.z for s in "LR"))
    stride = travel.length
    print(f"WALK {name}: {len(rows)} frames at {fps:g} fps from {src_action.name} {start}-{end}"
          f", last frame {'made the first (differed by ' if looped else 'NOT the first: the loop jumps (by '}{worst:.4f})")
    print(f"WALK travel per cycle {stride:.3f} m ({stride / (len(rows) / fps):.2f} m/s), hip scale {hip_ratio:.3f}, "
          f"travel off-axis {abs(travel.normalized().dot(rig_forward.cross(up))):.3f}")
    print(f"WALK ground lift per frame: {min(lifts):.3f} to {max(lifts):.3f} m")
    print(f"WALK lowest toe per frame: min {min(feet):.3f}, max {max(feet):.3f} (rest {min(rig_head['Base HumanLToe'].z, rig_head['Base HumanRToe'].z):.3f})")

    # Put the scene back as it was, apart from the new action.
    if any(b.parent is None for b in rig.data.bones if b.name != root):
        print("WALK warning: another root bone besides the pelvis; it is held at rest")
    if kept_action is not None:
        rig.animation_data.action = kept_action
        if kept_slot is not None:
            rig.animation_data.action_slot = kept_slot
    bpy.data.objects.remove(src)
    bpy.data.actions.remove(src_action)
    for mesh in [m for m in bpy.data.armatures if m.users == 0]:
        bpy.data.armatures.remove(mesh)
    scene.frame_set(scene.frame_start)
    bpy.ops.wm.save_mainfile()
    print("WALK saved", bpy.data.filepath)


main()
