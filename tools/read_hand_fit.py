"""Reads the user's hand mesh from the hand fit scene into the file that export_pulchra.py applies.

The scene holds `体.001`, a copy of her hands from the source mesh `体`, posed by the armature `Арматура` over the EFT hand.
Run headless:
  blender -b assets_private/hand_fit.blend --python tools/read_hand_fit.py -- <hand_fit.json>
"""
import json
import re
import sys

import bpy
import numpy as np

HAND_OBJECT = "体.001"
ARMATURE = "Арматура"
DIGITS = {"Большой": 1, "Указательный": 2, "Средний": 3, "Безымянный": 4, "Мизинец": 5}
BONE_NAME = re.compile(r"^(Кисть|Большой|Указательный|Средний|Безымянный|Мизинец)(?:-(\d))?-?([ПЛ])\d*$")
SIDES = {"П": "R", "Л": "L"}


def eft_bone(name):
    """Кисть-П is RPalm, Средний-2Л1 is LDigit31: her joints count from 2. Other groups are the source model's, unused here."""
    match = BONE_NAME.match(name)
    if not match:
        return None
    part, joint, side = match.groups()
    if part == "Кисть":
        return SIDES[side] + "Palm"
    return f"{SIDES[side]}Digit{DIGITS[part]}{int(joint) - 1}"


def main():
    output = sys.argv[sys.argv.index("--") + 1]
    hand = bpy.data.objects[HAND_OBJECT]
    armature = bpy.data.objects[ARMATURE]
    evaluated = hand.evaluated_get(bpy.context.evaluated_depsgraph_get())
    mesh = evaluated.to_mesh()
    if len(mesh.vertices) != len(hand.data.vertices):
        raise SystemExit("The modifiers changed the vertex count, so positions cannot be matched")

    world = np.array(evaluated.matrix_world)
    groups = {g.index: eft_bone(g.name) for g in hand.vertex_groups}
    vertices = []
    for original, posed in zip(hand.data.vertices, mesh.vertices):
        weights = {}
        for g in original.groups:
            bone = groups[g.group]
            if bone and g.weight > 0:
                weights[bone] = weights.get(bone, 0.0) + g.weight
        if not weights:
            raise SystemExit(f"Vertex {original.index} has no weight on a hand bone")
        position = world[:3, :3] @ np.array(posed.co) + world[:3, 3]
        vertices.append({"co": list(original.co), "position": position.tolist(), "weights": weights})

    # How each bone turns the source mesh, for its normals. The scale is dropped, leaving the rotation.
    arm_world = np.array(armature.matrix_world)
    rotations = {}
    lowest_determinant = 1.0
    for pose_bone in armature.pose.bones:
        bone = eft_bone(pose_bone.name)
        if not bone:
            raise SystemExit(f"Unknown bone name: {pose_bone.name}")
        move = arm_world @ np.array(pose_bone.matrix) @ np.linalg.inv(np.array(pose_bone.bone.matrix_local)) @ np.linalg.inv(arm_world)
        turn = move[:3, :3] @ world[:3, :3]
        lowest_determinant = min(lowest_determinant, float(np.linalg.det(turn)))
        u, _, vt = np.linalg.svd(turn)
        rotations[bone] = (u @ vt).tolist()
    if lowest_determinant < 0:
        raise SystemExit("A bone mirrors the mesh (negative scale), which would turn it inside out")

    with open(output, "w", encoding="utf8") as file:
        json.dump({"vertices": vertices, "rotations": rotations}, file)
    print("@@" + json.dumps({"hand_vertices": len(vertices), "bones": len(rotations), "written": output}))


main()
