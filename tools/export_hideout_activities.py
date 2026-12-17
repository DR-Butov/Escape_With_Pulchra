"""Exports her activity clips made on her ZZZ skeleton in hideout_anim.blend, and the shooting range's data, for the mod.

Run headless from Blender 5.3:
  blender -b assets_private/hideout/hideout_anim.blend --python tools/export_hideout_activities.py -- <abs output folder>

Writes into the folder (then copied into the plugin's model folder):
  pulchra_activities.anim  every action that keys her ZZZ armature's bones (Avatar_Female_Size03_Pulchra_MainCity),
                           except the town loops and shape key actions, as "PLAN" version 3;
  hideout_range.json       the range: targets and the weapon references (made by tools/add_range_to_hideout_blend.py).

Space. The armature carries H (180 degrees about z) and the import's 90 degrees about x on top of its place in the
scene (BASE), so with the armature at the origin, C alone takes the scene to the game, as for the spots. A bone's
pose in her own space is C BASE P C, P the pose bone's armature-space matrix; that is what her town loops hold
(tools/export_zzz_hideout.py: C H M0 P C with M0 the import's turn). The armature's place in the scene, without
BASE, is the clip's anchor.

A clip whose action keys the armature object's location or rotation is anchored: the mod moves her to the anchor
(the armature's place at its first frame) when it starts, as at a spot. Any other clip plays where she stands,
facing as she faces (Pulchra_Gets_Pet).

Format "PLAN" version 3, little endian, as version 2 (tools/export_zzz_hideout.py) with an int after the speed:
  1 when the clip is anchored, 0 when it plays in place.

hideout_range.json:
  {"targets": [[x, y, z], ...],                             Unity world points she shoots at
   "stand": {"position": [x, y, z], "yaw": degrees},         the spot_range empty, used when her aim clip has no anchor
   "weapons": {"rifle": {...}, "pistol": {...}}}            per reference: the bone it is held by, and where the
     {"bone": "Bip001/.../Bip001 R Hand", "hand": [16]}     reference's right hand marker sits in that bone's space
                                                            (Unity, row-major); the mod puts the real weapon's own
                                                            weapon_R_hand_marker there.
"""
import json
import os
import struct
import sys

import bpy
import numpy as np
from mathutils import Matrix

ARMATURE = "Avatar_Female_Size03_Pulchra_MainCity"
SKIPPED_PREFIXES = (ARMATURE + "|", "Key|")
C = Matrix(((1, 0, 0, 0), (0, 0, 1, 0), (0, 1, 0, 0), (0, 0, 0, 1)))
BASE = Matrix.Rotation(np.pi, 4, "Z") @ Matrix.Rotation(np.pi / 2, 4, "X")
STRIDE = 10
TARGET_PREFIX = "Range_Target"
REFERENCES = {"rifle": "Range_Rifle", "pistol": "Range_Pistol"}
HAND_MARKER = "weapon_R_hand_marker"
MAX_MARKER_OFF = 0.25   # metres from the hand bone's head to the reference's hand marker
STAND = "spot_range"


def text(value):
    data = value.encode("utf8")
    return struct.pack("<i", len(data)) + data


def bone_paths(arm):
    """Every bone, parents first, with its path from the root, as tools/export_zzz_hideout.py writes them."""
    out = []

    def walk(bone, path):
        out.append((bone.name, path))
        for child in bone.children:
            walk(child, path + "/" + child.name)

    for bone in arm.data.bones:
        if bone.parent is None:
            walk(bone, bone.name)
    return out


def armature_slot(action):
    """The action's slot that keys bones, with its data paths (Blender 5's layered actions); an action may also hold
    slots of other objects (keys on a reference gun), which must neither play nor make the clip anchored."""
    for layer in action.layers:
        for strip in layer.strips:
            for bag in strip.channelbags:
                paths = {f.data_path for f in bag.fcurves}
                if any(p.startswith('pose.bones["') for p in paths):
                    return bag.slot, paths
    return None, set()


def placement(arm):
    """The armature's place in the scene, without BASE: a turn about z and a move."""
    return arm.matrix_world @ BASE.inverted()


def export_clip(arm, action, slot, bones, anchored):
    arm.animation_data.action = action
    arm.animation_data.action_slot = slot
    scene = bpy.context.scene
    fps = scene.render.fps / scene.render.fps_base
    start, end = (int(round(f)) for f in action.frame_range)
    scene.frame_set(start)
    anchor = placement(arm)
    warnings = []
    if abs(anchor.to_3x3().col[2].z) < 0.999:
        warnings.append("the armature is tilted: only its turn about z is kept")
    values = []
    for frame in range(start, end + 1):
        scene.frame_set(frame)
        if anchored and max(abs(a - b) for ra, rb in zip(placement(arm), anchor) for a, b in zip(ra, rb)) > 1e-4:
            warnings.append(f"the armature moves during the clip (frame {frame}): only its first place counts")
        row = []
        for name, _ in bones:
            m = C @ BASE @ arm.pose.bones[name].matrix @ C
            p, q, s = m.to_translation(), m.to_3x3().normalized().to_quaternion(), m.to_scale()
            row.extend((p.x, p.y, p.z, q.x, q.y, q.z, q.w, s.x, s.y, s.z))
        values.append(row)
    position = anchor.to_translation()
    forward = anchor.to_3x3().col[1]
    # Blender +y towards +x is Unity +z towards +x: the Unity yaw of her facing (tools/export_hideout_anims.py).
    yaw = float(np.degrees(np.arctan2(forward.x, forward.y)))
    count = len(values)
    out = text(action.name) + struct.pack("<fi", fps, count)
    out += struct.pack("<5f", position.x, position.z, position.y, yaw, 0.0) + struct.pack("<i", 1 if anchored else 0)
    out += struct.pack("<i", len(bones)) + b"".join(text(p) for _, p in bones)
    out += np.array(values, dtype="<f4").tobytes()
    info = {"name": action.name, "frames": count, "fps": fps, "anchored": anchored,
            "anchor": [round(position.x, 2), round(position.z, 2), round(position.y, 2)] if anchored else None,
            "yaw": round(yaw) if anchored else None, "warnings": sorted(set(warnings))}
    return out, info


def range_data(arm, bones):
    paths = dict(bones)
    targets = sorted((o for o in bpy.data.objects if o.name.startswith(TARGET_PREFIX)), key=lambda o: o.name)
    data = {"targets": [[round(v, 4) for v in (o.matrix_world.translation.x, o.matrix_world.translation.z,
                                               o.matrix_world.translation.y)] for o in targets], "weapons": {}}
    # Where she stands to shoot when her aim clip is not anchored: the spot_range empty (its green y arrow her facing).
    stand = bpy.data.objects.get(STAND)
    if stand is not None:
        p = stand.matrix_world.translation
        forward = stand.matrix_world.to_3x3().col[1]
        data["stand"] = {"position": [round(p.x, 4), round(p.z, 4), round(p.y, 4)],
                         "yaw": round(float(np.degrees(np.arctan2(forward.x, forward.y))), 2)}
    for kind, name in REFERENCES.items():
        ref = bpy.data.objects.get(name)
        marker = next((c for c in ref.children if c.name.startswith(HAND_MARKER)), None) if ref else None
        if ref is None or marker is None or ref.parent != arm or ref.parent_type != "BONE":
            if ref is not None:
                print(f"@@ {name} is not held by a bone of {ARMATURE} or has no {HAND_MARKER}: left out")
            continue
        bone = arm.pose.bones[ref.parent_bone]
        # A reference left away from the hand (hidden, so not seen) would put every gun of its kind in the air.
        off = (marker.matrix_world.translation - arm.matrix_world @ bone.head).length
        if off > MAX_MARKER_OFF:
            print(f"@@ {name}: its {HAND_MARKER} is {off:.2f} m from {bone.name}, not in her hand: left out")
            continue
        bone_game = C @ arm.matrix_world @ bone.matrix @ C
        marker_game = C @ marker.matrix_world @ C
        local = bone_game.inverted() @ marker_game
        # The reference's own frame is its gun's "weapon" transform (its mesh and markers are in that space): where
        # every EFT gun sits alike, as the game holds any gun by it; the hand marker is not on the grip in all guns.
        weapon = bone_game.inverted() @ (C @ ref.matrix_world @ C)
        data["weapons"][kind] = {"bone": paths[bone.name], "hand": [round(local[r][c], 6) for r in range(4) for c in range(4)],
                                 "weapon": [round(weapon[r][c], 6) for r in range(4) for c in range(4)]}
    return data, len(targets)


def main():
    folder = os.path.abspath(sys.argv[sys.argv.index("--") + 1])
    os.makedirs(folder, exist_ok=True)
    arm = bpy.data.objects[ARMATURE]
    bones = bone_paths(arm)
    names = {name for name, _ in bones}
    keep = arm.animation_data.action if arm.animation_data else None
    keep_slot = arm.animation_data.action_slot if arm.animation_data else None
    if arm.animation_data is None:
        arm.animation_data_create()
    clips = []
    for action in bpy.data.actions:
        if action.name.startswith(SKIPPED_PREFIXES) or not action.slots:
            continue
        slot, paths = armature_slot(action)
        keyed = {p.split('"')[1] for p in paths if p.startswith('pose.bones["')}
        if slot is None or not keyed <= names:
            continue  # not made on her ZZZ skeleton (the old rig's actions)
        anchored = any(p in ("location", "rotation_euler", "rotation_quaternion") for p in paths)
        clips.append(export_clip(arm, action, slot, bones, anchored))
    arm.animation_data.action = keep
    if keep is not None and keep_slot is not None:
        arm.animation_data.action_slot = keep_slot
    with open(os.path.join(folder, "pulchra_activities.anim"), "wb") as f:
        f.write(b"PLAN" + struct.pack("<ii", 3, len(clips)))
        for data, _ in clips:
            f.write(data)
    for _, info in clips:
        print("@@ clip", json.dumps(info, ensure_ascii=False))
    data, targets = range_data(arm, bones)
    with open(os.path.join(folder, "hideout_range.json"), "w", encoding="utf8") as f:
        json.dump(data, f, indent=1)
    print(f"@@ range: {targets} targets, weapons {sorted(data['weapons'])}")


main()
