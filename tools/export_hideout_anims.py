"""Exports her hideout animations from the animation scene to a file the mod plays.

Usage:
  blender -b assets_private/hideout/hideout_anim.blend --python tools/export_hideout_anims.py -- <output.anim>

Every action that animates PulchraRig becomes one clip, named after the action. Each frame stores every bone's
position and rotation in her own space: the rig object's space taken back to Unity (C M C, C swapping y and z), which
is the space the mod's skeleton is built in. The rig object's place and facing at the clip's first frame become the
clip's anchor: where the mod puts her in the hideout. Key the rig object's location and rotation in each action, so
every clip keeps its own place; without such keys the clip takes wherever the rig stands at export. Scale is not
exported.

File format "PLAN" version 1, little endian:
  int clip count; per clip: string name, float fps, int frame count, float3 anchor position (Unity), float anchor yaw
  (degrees, Unity), int bone count, bone paths as strings, then frame count x bone count x (float3 position,
  float4 rotation x y z w). A string is an int byte length and UTF-8 bytes.
"""
import json
import struct
import sys

import bpy
import numpy as np
from mathutils import Matrix

RIG = "PulchraRig"
C = Matrix(((1, 0, 0, 0), (0, 0, 1, 0), (0, 1, 0, 0), (0, 0, 0, 1)))
SCALE_TOLERANCE = 0.01
LOOP_TOLERANCE = 0.001


def text(value):
    data = value.encode("utf8")
    return struct.pack("<i", len(data)) + data


def unity_quaternion(matrix):
    """Rotation of a proper Unity-space matrix as Unity's x y z w."""
    q = matrix.to_3x3().normalized().to_quaternion()
    return q.x, q.y, q.z, q.w


def export_clip(rig, action, paths, names):
    rig.animation_data.action = action
    slot = pose_slot(action)
    if slot is not None:
        rig.animation_data.action_slot = slot
    start, end = (int(round(f)) for f in action.frame_range)
    scene = bpy.context.scene
    frames = []
    warnings = set()
    if not any(c.data_path in ("location", "rotation_euler", "rotation_quaternion") for c in all_curves(action)):
        warnings.add("no key for the rig object's place: the anchor is wherever the rig stands now")
    anchor = None
    for frame in range(start, end + 1):
        scene.frame_set(frame)
        if anchor is None:
            anchor = rig.matrix_world.copy()
        values = []
        for name in names:
            bone = rig.pose.bones[name]
            if any(abs(s - 1) > SCALE_TOLERANCE for s in bone.matrix.to_scale()):
                warnings.add("scaled bone " + name)
            unity = C @ bone.matrix @ C
            values.extend(unity.to_translation())
            values.extend(unity_quaternion(unity))
        frames.append(values)
    moved = rig.matrix_world.copy()
    if max(abs(a - b) for row_a, row_b in zip(anchor, moved) for a, b in zip(row_a, row_b)) > LOOP_TOLERANCE:
        warnings.add("the rig object moves during the clip; only its place at the first frame is used")
    first, last = np.array(frames[0]), np.array(frames[-1])
    if np.abs(first - last).max() > LOOP_TOLERANCE:
        warnings.add("last frame differs from the first: the loop will jump")
    position = anchor.to_translation()
    forward = anchor.to_3x3().col[1]
    # Blender +y towards +x is Unity +z towards +x: the Unity yaw of the rig's facing.
    yaw = float(np.degrees(np.arctan2(forward.x, forward.y)))
    if anchor.to_3x3().col[2].z < 0.999:
        warnings.add("rig object is tilted; only its turn about the vertical is used")
    out = text(action.name) + struct.pack("<fi", scene.render.fps / scene.render.fps_base, len(frames))
    out += struct.pack("<4f", position.x, position.z, position.y, yaw)
    out += struct.pack("<i", len(paths)) + b"".join(text(p) for p in paths)
    out += np.array(frames, dtype="<f4").tobytes()
    return out, {"name": action.name, "frames": len(frames), "anchor": [round(position.x, 2), round(position.z, 2), round(position.y, 2)],
                 "yaw": round(yaw), "warnings": sorted(warnings)}


def main():
    output = sys.argv[sys.argv.index("--") + 1]
    rig = bpy.data.objects[RIG]
    if rig.animation_data is None:
        rig.animation_data_create()
    bone_paths = json.loads(rig["unity_bone_paths"])
    # Parents before children, which is the order the mod writes them in.
    names = sorted(bone_paths, key=lambda n: bone_paths[n].count("/"))
    paths = [bone_paths[n] for n in names]
    clips = []
    # NLA strips would be mixed into every clip's pose.
    use_nla = rig.animation_data.use_nla
    rig.animation_data.use_nla = False
    try:
        for action in bpy.data.actions:
            if pose_slot(action) is not None or (not has_slots(action) and any(c.data_path.startswith("pose.bones") for c in all_curves(action))):
                clips.append(export_clip(rig, action, paths, names))
    finally:
        rig.animation_data.use_nla = use_nla
    with open(output, "wb") as f:
        f.write(b"PLAN" + struct.pack("<ii", 1, len(clips)))
        for data, _ in clips:
            f.write(data)
    print("@@" + json.dumps([info for _, info in clips], ensure_ascii=False))


def has_slots(action):
    return hasattr(action, "slots")


def all_curves(action):
    if hasattr(action, "layers"):
        return [c for layer in action.layers for strip in layer.strips for bag in strip.channelbags for c in bag.fcurves]
    return list(getattr(action, "fcurves", []))


def pose_slot(action):
    """The slot whose curves animate bones, so a clip never plays another object's slot."""
    if not has_slots(action):
        return None
    for layer in action.layers:
        for strip in layer.strips:
            for bag in strip.channelbags:
                if any(c.data_path.startswith("pose.bones") for c in bag.fcurves):
                    return bag.slot
    return None


main()
