"""Builds a Blender reference of EFT's third-person standing aim: its player skeleton holding an AK-74M and a Glock 17,
posed by the game's own clips (decoded by tools/extract_eft_aim_clips.py), the guns from tools/extract_range_weapons.py.

Run headless from Blender 5.3; writes a new file:
  blender -b --factory-startup --python tools/make_eft_aim_blend.py -- <eft_aim_clips.json> <range_weapons.json> <out.blend> [eft_hands.json [eft_fp_clips.json]]

Two armatures, EFT_Rifle and EFT_Pistol (a metre apart): the body skeleton with the gun's own bones under its
Weapon_root (Weapon_root_anim/weapon/moving parts), the grey gun mesh on the "weapon" bone, and the gun's markers
as empties on it (weapon_R_hand_marker.rifle...). The palms reach the hand markers by IK constraints, as the game
brings the hands to the gun (for the AK the body's own pose is already within 4 cm; a pistol's grip is 20 cm off).
Actions (kept with a fake user), each the body's idle_aim (looped) with the gun's clip on the gun's bones:
EFT_Rifle_Aim (ak74m_idle_armed), EFT_Rifle_Fire (ak74m_fire), EFT_Pistol_Aim (glock_idle), EFT_Pistol_Fire
(glock_fire). With eft_hands.json (tools/extract_eft_hands.py), each armature also gets the BEAR PMC's hands
(EFT_Rifle_Hands...), skinned to it by an armature modifier, so they follow the clips and the hands' IK.
With eft_fp_clips.json (tools/extract_eft_fp_clips.py) also the first-person rigs, EFT_FP_Rifle and EFT_FP_Pistol
(the gun's prefab: its root, Base HumanRibcage, 1.4 m up, the arms and the gun), with the gun and the hands, and an
action per clip (EFT_FP_Rifle_ak74m_fire...): the clips move the arms themselves, so no IK.

Space: a Unity point p is C p in Blender (Unity's +z forward is Blender's +y, its +y up Blender's +z). A bone's rest
matrix is C W C, W its Unity rest matrix below Skeleton (rotation and position; scale left out), so its pose is
(C L_rest C)^-1 (C L C) for a local Unity transform L. The arm bones are turned to point at the next (rest C W C K),
their pose K^-1 (C L_rest C)^-1 (C L C) K. Nothing hangs on them, so only the gun bones' frames matter for children.
"""
import json
import sys

import bpy
from mathutils import Matrix, Quaternion, Vector

C = Matrix(((1, 0, 0, 0), (0, 0, 1, 0), (0, 1, 0, 0), (0, 0, 0, 1)))
MIN_LENGTH = 0.03
FP_HEIGHT = 1.4   # the first-person rig's root (the ribcage) above the ground
ACTIONS = {"rifle": ("EFT_Rifle", ("EFT_Rifle_Aim", "EFT_Rifle_Fire")),
           "pistol": ("EFT_Pistol", ("EFT_Pistol_Aim", "EFT_Pistol_Fire"))}
HANDS = (("Base HumanRPalm", "weapon_R_hand_marker"), ("Base HumanLPalm", "weapon_L_IK_marker"))
ARM_CHAIN = 5   # the palm, Forearm3, Forearm2, Forearm1, Upperarm
# Each arm bone pointed at the next, so its tail is the next one's head: Blender's IK brings a bone's tail to the
# target, and with the bones along Unity's axes the forearm's tail missed the wrist by 10 cm.
AIMED_BONES = {f"Base Human{s}{a}": f"Base Human{s}{b}" for s in "LR" for a, b in
               (("Upperarm", "Forearm1"), ("Forearm1", "Forearm2"), ("Forearm2", "Forearm3"), ("Forearm3", "Palm"))}


def unity(position, rotation):
    x, y, z, w = rotation
    return Matrix.Translation(Vector(position)) @ Quaternion((w, x, y, z)).to_matrix().to_4x4()


def build(name, bones, offset):
    arm_data = bpy.data.armatures.new(name)
    arm = bpy.data.objects.new(name, arm_data)
    bpy.context.scene.collection.objects.link(arm)
    arm.location = offset
    bpy.context.view_layer.objects.active = arm
    bpy.ops.object.mode_set(mode="EDIT")
    world, local = {}, {}
    for b in bones:   # parents first
        local[b["name"]] = unity(b["position"], b["rotation"])
        world[b["name"]] = world[b["parent"]] @ local[b["name"]] if b["parent"] in world else local[b["name"]]
    children = {}
    for b in bones:
        children.setdefault(b["parent"], []).append(b["name"])
    turns = {}   # name: K, the bone's rest frame in its Unity one's (C W C) where it is turned
    for b in bones:
        head = world[b["name"]].to_translation()
        lengths = [(world[c].to_translation() - head).length for c in children.get(b["name"], [])]
        length = max(max(lengths, default=0.0), MIN_LENGTH)
        frame = C @ world[b["name"]] @ C
        aim = AIMED_BONES.get(b["name"])
        if aim in world:
            to = (C @ world[aim] @ C).to_translation() - frame.to_translation()
            length = max(to.length, MIN_LENGTH)
            turn = frame.to_3x3().col[1].rotation_difference(to.normalized()).to_matrix().to_4x4()
            aimed = Matrix.Translation(frame.to_translation()) @ turn @ frame.to_3x3().to_4x4()
            turns[b["name"]] = frame.inverted() @ aimed
            frame = aimed
        eb = arm_data.edit_bones.new(b["name"])
        eb.head = (0, 0, 0)
        eb.tail = (0, length, 0)
        eb.matrix = frame
        if b["parent"] in arm_data.edit_bones:
            eb.parent = arm_data.edit_bones[b["parent"]]
    bpy.ops.object.mode_set(mode="OBJECT")
    for pb in arm.pose.bones:
        pb.rotation_mode = "QUATERNION"
    return arm, local, turns


def key_action(arm, local, turns, body, clip, action_name):
    action = bpy.data.actions.new(action_name)
    action.use_fake_user = True
    arm.animation_data_create()
    arm.animation_data.action = action
    frames = max(body["frames"], clip["frames"])
    for name, rest_local in local.items():
        pb = arm.pose.bones.get(name)
        if name in clip["tracks"]:
            track, count = clip["tracks"][name], clip["frames"]
        elif name in body["tracks"]:
            track, count = body["tracks"][name], body["frames"]
        else:
            continue
        if pb is None:
            continue
        inverse = (C @ rest_local @ C).inverted()
        rest = rest_local.decompose()
        for frame in range(frames):
            i = min(frame, count - 1) if track is clip["tracks"].get(name) else frame % count
            position = Vector(track["position"][i]) if "position" in track else rest[0]
            if "rotation" in track:
                x, y, z, w = track["rotation"][i]
                rotation = Quaternion((w, x, y, z))
            else:
                rotation = rest[1]
            pose = Matrix.Translation(position) @ rotation.to_matrix().to_4x4()
            basis = inverse @ (C @ pose @ C)
            if name in turns:   # its rest frame is C W C K: the same pose is K^-1 basis K
                basis = turns[name].inverted() @ basis @ turns[name]
            pb.matrix_basis = basis
            pb.keyframe_insert("location", frame=frame + 1)
            pb.keyframe_insert("rotation_quaternion", frame=frame + 1)
    return frames


def on_bone(obj, arm, bone_name):
    """Parents obj to the bone so obj's own space is the bone's (a bone child otherwise sits at the bone's tail)."""
    obj.parent = arm
    obj.parent_type = "BONE"
    obj.parent_bone = bone_name
    obj.matrix_parent_inverse = Matrix.Translation((0, -arm.data.bones[bone_name].length, 0))


def gun_mesh(name, gun, arm):
    verts, faces = [], []
    for part in gun["meshes"]:
        base = len(verts)
        verts += [(x, z, y) for x, y, z in part["vertices"]]
        faces += [(base + a, base + c, base + b) for a, b, c in part["triangles"]]
    mesh = bpy.data.meshes.new(name)
    mesh.from_pydata(verts, [], faces)
    mesh.validate()
    grey = bpy.data.materials.get("Gun reference") or bpy.data.materials.new("Gun reference")
    grey.diffuse_color = (0.35, 0.35, 0.38, 1)
    mesh.materials.append(grey)
    obj = bpy.data.objects.new(name, mesh)
    bpy.context.scene.collection.objects.link(obj)
    on_bone(obj, arm, "weapon")   # the mesh is in the gun's "weapon" space
    return obj


def hands_mesh(name, hands, arm, vertices=None):
    """The PMC's hands, in the rig's rest pose, deformed by the armature (vertex groups by bone name)."""
    mesh = bpy.data.meshes.new(name)
    mesh.from_pydata([(x, z, y) for x, y, z in (vertices or hands["vertices"])], [],
                     [(a, c, b) for a, b, c in hands["triangles"]])
    mesh.validate()
    skin = bpy.data.materials.get("Hands reference") or bpy.data.materials.new("Hands reference")
    skin.diffuse_color = (0.55, 0.42, 0.33, 1)
    mesh.materials.append(skin)
    obj = bpy.data.objects.new(name, mesh)
    bpy.context.scene.collection.objects.link(obj)
    groups = {bone: obj.vertex_groups.new(name=bone) for bone in hands["bones"]}
    for index, weights in enumerate(hands["weights"]):
        for bone, weight in weights:
            groups[bone].add([index], weight, "REPLACE")
    obj.parent = arm
    obj.modifiers.new("Armature", "ARMATURE").object = arm
    for polygon in mesh.polygons:
        polygon.use_smooth = True
    return obj


def markers(gun, kind, arm):
    made = {}
    for marker, m in gun["markers"].items():
        empty = bpy.data.objects.new(f"{marker}.{kind}", None)
        empty.empty_display_type = "ARROWS"
        empty.empty_display_size = 0.04
        bpy.context.scene.collection.objects.link(empty)
        on_bone(empty, arm, "weapon")
        empty.matrix_basis = C @ Matrix(m) @ C
        made[marker] = empty
    return made


def hands_ik(arm, targets):
    for palm, marker in HANDS:
        if palm not in arm.pose.bones or marker not in targets:
            continue
        ik = arm.pose.bones[palm].constraints.new("IK")
        ik.name = f"IK to {marker}"
        ik.target = targets[marker]
        ik.use_tail = False   # the palm's head (the wrist) goes to the marker
        ik.chain_count = ARM_CHAIN


def main():
    args = sys.argv[sys.argv.index("--") + 1:]
    clips = json.load(open(args[0], encoding="utf8"))
    guns = json.load(open(args[1], encoding="utf8"))
    hands = json.load(open(args[3], encoding="utf8")) if len(args) > 3 else None
    fp = json.load(open(args[4], encoding="utf8")) if len(args) > 4 else None
    scene = bpy.context.scene
    scene.render.fps = clips["fps"]
    body = clips["body"]
    report, longest = [], 1
    for number, (kind, (arm_name, action_names)) in enumerate(ACTIONS.items()):
        gun = clips["guns"][kind]
        arm, local, turns = build(arm_name, clips["bones"] + gun["bones"], (number * 1.0, 0, 0))
        gun_mesh(f"{arm_name}_Gun", guns[kind], arm)
        if hands:
            hands_mesh(f"{arm_name}_Hands", hands, arm)
        hands_ik(arm, markers(guns[kind], kind, arm))
        first = None
        for clip, action_name in zip(gun["clips"], action_names):
            frames = key_action(arm, local, turns, body, clip, action_name)
            longest = max(longest, frames)
            first = first or bpy.data.actions[action_name]
            report.append(f"{action_name} ({clip['name']} over {body['name']}, {frames} frames)")
        arm.animation_data.action = first
    if fp:
        still = {"frames": 1, "tracks": {}}
        for number, (kind, rig) in enumerate(fp["rigs"].items()):
            arm_name = f"EFT_FP_{kind.capitalize()}"
            arm, local, turns = build(arm_name, rig["bones"], (2.0 + number * 1.0, 0, FP_HEIGHT))
            gun_mesh(f"{arm_name}_Gun", guns[kind], arm)
            if hands and kind in hands.get("fp_vertices", {}):
                hands_mesh(f"{arm_name}_Hands", hands, arm, hands["fp_vertices"][kind])
            first = None
            for clip in rig["clips"]:
                action_name = f"{arm_name}_{clip['name']}"
                frames = key_action(arm, local, turns, still, clip, action_name)
                longest = max(longest, frames)
                first = first or bpy.data.actions[action_name]
                report.append(f"{action_name} ({frames} frames)")
            arm.animation_data.action = first
    scene.frame_start, scene.frame_end = 1, longest
    print("@@" + json.dumps(report))
    bpy.ops.wm.save_as_mainfile(filepath=args[2])


main()
