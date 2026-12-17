"""Fits Pulchra onto the EFT rest skeleton and writes the runtime mesh file and textures.

Run headless from Blender 5.2 with the model's .blend open:
  blender -b Models/Жены.blend --factory-startup --python tools/export_pulchra.py -- <eft_skeleton.json> <output_dir>

What it does:
  1. Maps every weighted MMD bone to one EFT bone, walking up the hierarchy for hair and cloth. The tail and ear
     bones are kept as bones of her own (EXTRA_BONES), hung under an EFT bone; the game creates them.
  2. Moves each body segment to the matching EFT segment (linear blend skinning with per-bone transforms).
  3. Writes vertices in EFT model space with the game's real bind poses, so no Unity project is needed.

Output is derived from third-party assets and stays in assets_private (gitignored).
"""
import json
import math
import os
import re
import shutil
import struct
import sys

import bpy
import numpy as np
from mathutils import Vector, kdtree

# Blend shapes made by hand in Blender: a shape key with one of these names on any of her meshes is exported, its
# offsets fitted like the vertices. Missing keys are left out. (A blink made by rule, tried in 0.41, looked wrong.)
# The keys are made in assets_private/shapes/pulchra_shapes.blend (tools/make_shape_blend.py), which wins over a key of
# the same name in the model's own file.
SHAPE_KEYS = ("Blink",)

ARMATURE = "Armature.001"
EXCLUDED_MESHES = {"武器2", "武器3", "武器3_1"}  # her gunblade: Tarkov weapons replace it
# Her own bones the game skeleton lacks, kept for animating, with the EFT bone each chain hangs from. A chain starts
# at the bone whose MMD parent is not itself an extra bone. They rest rigidly on that EFT bone until animated.
# Hair chains, the coat's grid and the breasts (with their tip bones) are hers too, for the physics (SecondaryMotion).
EXTRA_BONES = re.compile(r"^(尾_\d+_1|Ctr_[LR]_Ear_0[12]|F_\d+_1|Ctr_[LR]_Hair_\d\d|外套_\d+_\d+|[左右]胸(上2|先))$")
EXTRA_ANCHORS = {"尾_": "Pelvis", "Ctr_": "Head", "F_": "Head", "外套_": "Spine3", "左胸": "Spine3", "右胸": "Spine3"}
# The braid (F chain) hangs from the head. Hung from the spine below its third bone it followed her back but stretched
# at every head turn; the game keeps it off her back with body capsules instead (SecondaryMotion).
# On these meshes every weight that is not on an extra bone goes to the given bone. The tail's base also had weight
# on the spine, which bent it with the stretched spine segment.
MESH_FALLBACK_BONES = {"尾": "Pelvis"}
MAX_INFLUENCES = 4
GROUND_HEIGHT = 0.0
FINGER_THICKNESS = 1.4  # her slim anime fingers look like wires next to EFT's weapons
FINGER_TIP_SCALE = 0.5  # the glove claws reach 4-5 cm past the last joint, which is most of the visible length
PALM_THICKNESS = 1.2
HAND_MATCH_DISTANCE = 1e-3  # the hand mesh was merged by distance, so a few of its vertices moved slightly
WELD_DECIMALS = 5  # the source mesh is an unwelded triangle soup

TEXTURE_NAMES = {"体.png": "body.png", "颜.png": "face.png", "髮.png": "hair.png",
                 "毛.png": "fur.png", "毛2.png": "fur2.png", "武器1.png": "mask.png"}


def side_map():
    """MMD bone name -> EFT bone name, for the bones that define the body."""
    result = {
        "下半身": "Pelvis", "腰": "Pelvis", "上半身": "Spine1", "上半身1": "Spine2", "上半身2": "Spine3",
        "首": "Neck", "頭": "Head",
    }
    fingers = {"親指": (1, ("０", "１", "２")), "人指": (2, ("１", "２", "３")), "中指": (3, ("１", "２", "３")),
               "薬指": (4, ("１", "２", "３")), "小指": (5, ("１", "２", "３"))}
    for mmd, eft in (("左", "L"), ("右", "R")):
        result.update({
            f"腰キャンセル{mmd}": "Pelvis",
            f"{mmd}肩P": f"{eft}Collarbone", f"{mmd}肩": f"{eft}Collarbone", f"{mmd}肩C": f"{eft}Collarbone",
            f"{mmd}腕": f"{eft}Upperarm", f"{mmd}腕捩": f"{eft}Upperarm",
            f"{mmd}腕捩1": f"{eft}Upperarm", f"{mmd}腕捩2": f"{eft}Upperarm", f"{mmd}腕捩3": f"{eft}Upperarm",
            f"{mmd}ひじ": f"{eft}Forearm1", f"{mmd}ひじ補助": f"{eft}Forearm1", f"{mmd}ひじ補助2": f"{eft}Forearm1",
            f"{mmd}手首": f"{eft}Palm",
            f"{mmd}足": f"{eft}Thigh1", f"{mmd}足D": f"{eft}Thigh1",
            f"{mmd}ひざ": f"{eft}Calf", f"{mmd}ひざD": f"{eft}Calf", f"{mmd}ひざ補助": f"{eft}Calf",
            f"{mmd}足首": f"{eft}Foot", f"{mmd}足首D": f"{eft}Foot", f"{mmd}足首補助": f"{eft}Foot",
            f"{mmd}つま先": f"{eft}Toe", f"{mmd}足先EX": f"{eft}Toe",
        })
        for finger, (digit, joints) in fingers.items():
            for i, joint in enumerate(joints):
                result[f"{mmd}{finger}{joint}"] = f"{eft}Digit{digit}{i + 1}"
    return result


def shortened_bones(arm, eft):
    """EFT bone -> factor for its offset from its parent, applied to her skeleton in game every frame.

    Her torso and neck are far shorter than the EFT man's while her legs match. Stretching the mesh
    over those bones makes her look drawn out, so the bones shrink to her size instead.
    """
    def eft_length(a, b):
        return float(np.linalg.norm(eft[b]["pos"] - eft[a]["pos"]))

    def her_length(a, b):
        return float(np.linalg.norm(arm.head(b) - arm.head(a)))

    # Spine3 to neck already fits, so the lower spine absorbs the whole difference in torso length.
    her_torso = her_length("上半身", "首")
    spine_factor = (her_torso - eft_length("Spine3", "Neck")) / (eft_length("Spine1", "Spine2") + eft_length("Spine2", "Spine3"))
    return {"Spine2": spine_factor, "Spine3": spine_factor, "Head": her_length("首", "頭") / eft_length("Neck", "Head")}


def apply_shortening(eft, factors):
    """Moves each bone's rest position and bind pose as if its shortened ancestors had already shrunk."""
    deltas = {}
    for name, info in sorted(eft.items(), key=lambda item: item[1]["path"].count("/")):
        parts = info["path"].split("/")
        parent = None
        for part in reversed(parts[:-1]):
            short = part.replace("Base Human", "")
            if short in eft:
                parent = short
                break
        delta = deltas[parent].copy() if parent else np.zeros(3)
        if name in factors and parent:
            delta += (info["pos"] - eft[parent]["pos"]) * (factors[name] - 1.0)
        deltas[name] = delta
    for name, info in eft.items():
        delta = deltas[name]
        info["pos"] = info["pos"] + delta
        world = np.linalg.inv(info["bind"])
        world[:3, 3] += np.array([-delta[0], delta[1], delta[2]])  # bind poses are in EFT's mirrored space
        info["bind"] = np.linalg.inv(world)


def load_hand_fit(path, eft, before):
    """The user's hand mesh (read_hand_fit.py), which replaces the hand vertices of every mesh that shares them.

    Its positions lie before the torso is shortened, so each hand is carried over to where its bones are now.
    """
    if not os.path.exists(path):
        return None
    data = json.load(open(path, encoding="utf8"))
    if "vertices" not in data:
        raise SystemExit(f"{path} is out of date: run read_hand_fit.py")
    vertices = data["vertices"]
    tree = kdtree.KDTree(len(vertices))
    for index, vertex in enumerate(vertices):
        tree.insert(vertex["co"], index)
    tree.balance()
    return {"tree": tree, "vertices": vertices, "replaced": 0,
            "rotations": {name: np.array(rotation) for name, rotation in data["rotations"].items()},
            "shift": {e: eft[f"{e}Palm"]["pos"] - before[f"{e}Palm"] for e in ("L", "R")}}


def load_eft(path):
    data = json.load(open(path, encoding="utf8"))
    bones = {}
    for bundle, skins in data.items():
        if "hands" in bundle:
            continue  # the hands skin uses another root; the body skin already carries the arm and finger bones
        for skin in skins:
            if "lod0" not in skin["object"].lower():
                continue
            for bone_path, bind in zip(skin["bones"], skin["bindposes"]):
                short = bone_path.split("/")[-1].replace("Base Human", "")
                bind_matrix = np.array(bind)
                world = np.linalg.inv(bind_matrix)
                # EFT is left-handed (right side at +x); Blender coordinates mirror x.
                position = world[:3, 3].copy()
                position[0] = -position[0]
                bones.setdefault(short, {"path": bone_path, "bind": bind_matrix, "pos": position})
    return bones


class Armature:
    def __init__(self, arm):
        self.world = arm.matrix_world
        self.bones = arm.data.bones

    def head(self, name):
        return np.array(self.world @ self.bones[name].head_local)

    def tail(self, name):
        return np.array(self.world @ self.bones[name].tail_local)


def unit(v):
    return v / np.linalg.norm(v)


def rotation_between(a, b):
    a, b = unit(a), unit(b)
    v = np.cross(a, b)
    c = float(np.dot(a, b))
    if c > 0.999999:
        return np.eye(3)
    if c < -0.999999:
        axis = unit(np.cross(a, [1, 0, 0]) if abs(a[0]) < 0.9 else np.cross(a, [0, 1, 0]))
        return 2 * np.outer(axis, axis) - np.eye(3)
    k = np.array([[0, -v[2], v[1]], [v[2], 0, -v[0]], [-v[1], v[0], 0]])
    return np.eye(3) + k + k @ k / (1 + c)


def axis_angle(axis, angle):
    axis = unit(axis)
    k = np.array([[0, -axis[2], axis[1]], [axis[2], 0, -axis[0]], [-axis[1], axis[0], 0]])
    return np.eye(3) + math.sin(angle) * k + (1 - math.cos(angle)) * k @ k


def frame(forward, side):
    """Orthonormal basis from a forward direction and a rough side direction."""
    f = unit(forward)
    s = unit(side - np.dot(side, f) * f)
    return np.column_stack((f, s, np.cross(f, s)))


def segment(a0, a1, b0, b1, rotation=None, across=1.0):
    """Affine map (3x4) taking segment a to segment b, stretching only along the segment."""
    d = unit(a1 - a0)
    stretch = np.linalg.norm(b1 - b0) / np.linalg.norm(a1 - a0)
    scale = across * np.eye(3) + (stretch - across) * np.outer(d, d)
    r = rotation if rotation is not None else rotation_between(a1 - a0, b1 - b0)
    linear = r @ scale
    return linear, b0 - linear @ a0, r


def build_transforms(arm, eft):
    t = {}
    p = lambda name: eft[name]["pos"]

    hips_src = (arm.head("左足") + arm.head("右足")) / 2
    hips_dst = (p("LThigh1") + p("RThigh1")) / 2
    t["Pelvis"] = (np.eye(3), hips_dst - hips_src, np.eye(3))

    t["Spine1"] = segment(arm.head("上半身"), arm.head("上半身1"), p("Spine1"), p("Spine2"))
    t["Spine2"] = segment(arm.head("上半身1"), arm.head("上半身2"), p("Spine2"), p("Spine3"))
    t["Spine3"] = segment(arm.head("上半身2"), arm.head("首"), p("Spine3"), p("Neck"))
    t["Neck"] = segment(arm.head("首"), arm.head("頭"), p("Neck"), p("Head"))
    t["Head"] = (np.eye(3), p("Head") - arm.head("頭"), np.eye(3))  # the large anime head keeps its shape

    fingers = {1: ("親指０", "親指１", "親指２", "親指２_end"), 2: ("人指１", "人指２", "人指３", "人指３_end"),
               3: ("中指１", "中指２", "中指３", "中指３_end"), 4: ("薬指１", "薬指２", "薬指３", "薬指３_end"),
               5: ("小指１", "小指２", "小指３", "小指３_end")}

    for mmd, e in (("左", "L"), ("右", "R")):
        n = lambda x: mmd + x
        t[f"{e}Collarbone"] = segment(arm.head(n("肩")), arm.head(n("腕")), p(f"{e}Collarbone"), p(f"{e}Upperarm"))
        t[f"{e}Upperarm"] = segment(arm.head(n("腕")), arm.head(n("ひじ")), p(f"{e}Upperarm"), p(f"{e}Forearm1"))

        t[f"{e}Thigh1"] = segment(arm.head(n("足")), arm.head(n("ひざ")), p(f"{e}Thigh1"), p(f"{e}Calf"))
        t[f"{e}Calf"] = segment(arm.head(n("ひざ")), arm.head(n("足首")), p(f"{e}Calf"), p(f"{e}Foot"))
        # Foot: rotating it to EFT's flat rest pushes her heels through the floor. Keep its direction and
        # squash the height instead, so the sole stays on the ground under EFT's lower ankle.
        ankle_src, ankle_dst = arm.head(n("足首")), p(f"{e}Foot")
        ground_src = min(float(arm.head(n("つま先"))[2]), GROUND_HEIGHT)
        squash = np.diag([1.0, 1.0, float(ankle_dst[2]) / (float(ankle_src[2]) - ground_src)])
        t[f"{e}Foot"] = (squash, ankle_dst - squash @ ankle_src, np.eye(3))
        t[f"{e}Toe"] = t[f"{e}Foot"]

        # Hand: align the whole frame so the palm faces the way EFT's rest hand does.
        src_frame = frame(arm.head(n("中指１")) - arm.head(n("手首")), arm.head(n("人指１")) - arm.head(n("小指１")))
        dst_frame = frame(p(f"{e}Digit31") - p(f"{e}Palm"), p(f"{e}Digit21") - p(f"{e}Digit51"))
        palm_rotation = dst_frame @ src_frame.T
        # Finger joints must sit on EFT's finger bones. A mesh joint away from its bone turns into a long
        # stretched tube as soon as the hand closes around a weapon.
        t[f"{e}Palm"] = segment(arm.head(n("手首")), arm.head(n("中指１")), p(f"{e}Palm"), p(f"{e}Digit31"), palm_rotation, PALM_THICKNESS)

        # Forearm: three twist stages share the wrist's twist relative to the straight alignment.
        elbow, wrist = arm.head(n("ひじ")), arm.head(n("手首"))
        dst_elbow, dst_wrist = p(f"{e}Forearm1"), p(f"{e}Palm")
        straight = rotation_between(wrist - elbow, dst_wrist - dst_elbow)
        target_dir = unit(dst_wrist - dst_elbow)
        src_side = straight @ src_frame[:, 1]
        dst_side = dst_frame[:, 1]
        src_flat = unit(src_side - np.dot(src_side, target_dir) * target_dir)
        dst_flat = unit(dst_side - np.dot(dst_side, target_dir) * target_dir)
        twist = math.atan2(np.dot(np.cross(src_flat, dst_flat), target_dir), np.dot(src_flat, dst_flat))
        for stage, fraction in ((1, 1 / 6), (2, 1 / 2), (3, 5 / 6)):
            rotation = axis_angle(target_dir, twist * fraction) @ straight
            t[f"{e}Forearm{stage}"] = segment(elbow, wrist, dst_elbow, dst_wrist, rotation)

        for digit, (j0, j1, j2, j3) in fingers.items():
            joints = [arm.head(n(j0)), arm.head(n(j1)), arm.head(n(j2))]
            end_name = n(j3)
            joints.append(arm.head(end_name) if end_name in arm.bones else joints[2] + (joints[2] - joints[1]))
            targets = [p(f"{e}Digit{digit}1"), p(f"{e}Digit{digit}2"), p(f"{e}Digit{digit}3")]
            # EFT has no fingertip bone: the last phalanx keeps her length and the previous direction.
            targets.append(targets[2] + unit(targets[2] - targets[1]) * FINGER_TIP_SCALE * np.linalg.norm(joints[3] - joints[2]))
            carried = palm_rotation
            for i in range(3):
                aligned = rotation_between(carried @ (joints[i + 1] - joints[i]), targets[i + 1] - targets[i]) @ carried
                t[f"{e}Digit{digit}{i + 1}"] = segment(joints[i], joints[i + 1], targets[i], targets[i + 1], aligned, FINGER_THICKNESS)
                carried = aligned
    return t


def resolve_bone_map(arm_obj, arm, mapping, eft):
    """Every bone gets an EFT bone: its own mapping, a twist stage by position, or its nearest mapped ancestor."""
    result = dict(mapping)
    for mmd, e in (("左", "L"), ("右", "R")):
        elbow, wrist = arm.head(mmd + "ひじ"), arm.head(mmd + "手首")
        axis = wrist - elbow
        for name in (mmd + "手捩", mmd + "手捩1", mmd + "手捩2", mmd + "手捩3"):
            if name in arm.bones:
                fraction = float(np.dot(arm.head(name) - elbow, axis) / np.dot(axis, axis))
                stage = 1 if fraction < 1 / 3 else 2 if fraction < 2 / 3 else 3
                result[name] = f"{e}Forearm{stage}"
    missing = sorted({v for v in result.values() if v not in eft})
    if missing:
        raise SystemExit(f"EFT bones missing from the reference: {missing}")

    def find(bone):
        # The belt hangs from the hips, though the MMD rig parents it to the spine.
        if bone.name.startswith("Ctr_Belt"):
            return "Pelvis"
        walker = bone
        while walker is not None:
            if EXTRA_BONES.match(walker.name):
                return walker.name
            if walker.name in result:
                return result[walker.name]
            walker = walker.parent
        return None

    return {bone.name: find(bone) for bone in arm_obj.data.bones}


def extra_anchor(name):
    return next(anchor for prefix, anchor in EXTRA_ANCHORS.items() if name.startswith(prefix))


def add_extra_bones(arm_obj, arm, eft, transforms):
    """Adds her tail and ear bones to the skeleton and the fit, resting where the fit puts them.

    Each moves with the fit of the EFT bone it hangs from, so the mesh fits exactly as before. Its rest turn points
    its z at the next bone of its chain (the last one keeps its parent's direction), which becomes the bone's own axis
    in Blender, and keeps the EFT bone's x where possible. MMD bone tails all point up, so they are not used.
    Returns the extra bone names, parents first.
    """
    names = [b.name for b in arm_obj.data.bones if EXTRA_BONES.match(b.name)]
    paths = {}

    def path_of(name):
        if name not in paths:
            parent = arm_obj.data.bones[name].parent
            base = path_of(parent.name) if parent is not None and EXTRA_BONES.match(parent.name) else eft[extra_anchor(name)]["path"]
            paths[name] = base + "/" + name
        return paths[name]

    for name in names:
        path_of(name)
    names.sort(key=lambda n: paths[n].count("/"))
    mirror = np.array([-1.0, 1.0, 1.0])  # Blender coordinates to EFT's mirrored model space
    directions = {}
    for name in names:
        anchor = extra_anchor(name)
        linear, offset, rotation = transforms[anchor]
        transforms[name] = transforms[anchor]
        bone = arm_obj.data.bones[name]
        head = (linear @ arm.head(name) + offset) * mirror
        child = next((c.name for c in bone.children if EXTRA_BONES.match(c.name)), None)
        if child is not None:
            along = (linear @ (arm.head(child) - arm.head(name))) * mirror
        elif bone.parent is not None and bone.parent.name in directions:
            along = directions[bone.parent.name]
        elif bone.children:
            # A single strand: towards its weight bone (錘) or whatever hangs from it.
            along = (linear @ (arm.head(bone.children[0].name) - arm.head(name))) * mirror
        else:
            # Nothing below it either: its own MMD tail.
            along = (linear @ (np.array(bone.tail_local) - np.array(bone.head_local))) * mirror
        if np.linalg.norm(along) < 1e-6:
            raise SystemExit(f"Extra bone {name} sits on the next bone of its chain")
        directions[name] = along
        anchor_world = np.linalg.inv(eft[anchor]["bind"])
        z = unit(along)
        x = anchor_world[:3, 0] - np.dot(anchor_world[:3, 0], z) * z
        if np.linalg.norm(x) < 1e-3:
            x = anchor_world[:3, 1] - np.dot(anchor_world[:3, 1], z) * z
        x = unit(x)
        world = np.eye(4)
        world[:3, :3] = np.column_stack((x, np.cross(z, x), z))
        world[:3, 3] = head
        eft[name] = {"path": paths[name], "bind": np.linalg.inv(world), "pos": head * mirror}
    return names


def fit_mesh(obj, bone_map, transforms, hand_fit=None, blink=None):
    """Returns vertex-split arrays for one mesh, in Blender coordinates fitted to the EFT rest pose.

    blink: world offsets per source vertex for one blend shape, or None. The last array returned is each output
    vertex's offset, fitted the same way as its position.
    """
    mesh = obj.data
    mesh.calc_loop_triangles()
    uvs = mesh.uv_layers.active.data
    corner_normals = mesh.corner_normals
    world = np.array(obj.matrix_world)
    normal_rotation = np.array(obj.matrix_world.to_3x3().inverted().transposed())

    groups = {g.index: g.name for g in obj.vertex_groups}
    influences = []
    fallback = MESH_FALLBACK_BONES.get(obj.name)
    for vertex in mesh.vertices:
        totals = {}
        for g in vertex.groups:
            eft_bone = bone_map.get(groups[g.group])
            if fallback and eft_bone and not EXTRA_BONES.match(eft_bone):
                eft_bone = fallback
            if eft_bone and g.weight > 0:
                totals[eft_bone] = totals.get(eft_bone, 0.0) + g.weight
        best = sorted(totals.items(), key=lambda kv: -kv[1])[:MAX_INFLUENCES]
        total = sum(w for _, w in best)
        if total <= 0:
            raise SystemExit(f"{obj.name}: vertex {vertex.index} has no usable weights")
        influences.append([(name, w / total) for name, w in best])

    fitted = []
    fitted_blink = []
    for vertex, inf in zip(mesh.vertices, influences):
        p = world[:3, :3] @ np.array(vertex.co) + world[:3, 3]
        q = np.zeros(3)
        moved = np.zeros(3)
        for name, weight in inf:
            linear, offset, _ = transforms[name]
            q += weight * (linear @ p + offset)
            if blink is not None:
                moved += weight * (linear @ blink[vertex.index])
        fitted.append(q)
        fitted_blink.append(moved)

    replaced = set()
    if hand_fit:
        for vertex in mesh.vertices:
            _, index, distance = hand_fit["tree"].find(vertex.co)
            if distance >= HAND_MATCH_DISTANCE:
                continue
            hand_vertex = hand_fit["vertices"][index]
            best = sorted(hand_vertex["weights"].items(), key=lambda kv: -kv[1])[:MAX_INFLUENCES]
            total = sum(w for _, w in best)
            influences[vertex.index] = [(name, w / total) for name, w in best]
            fitted[vertex.index] = np.array(hand_vertex["position"]) + hand_fit["shift"][best[0][0][0]]
            replaced.add(vertex.index)
        hand_fit["replaced"] += len(replaced)

    positions, normals, uv_out, weights, blink_out, tri_out = [], [], [], [], [], {}
    seen = {}
    for tri in mesh.loop_triangles:
        material = mesh.materials[tri.material_index]
        key = texture_key(material)
        indices = []
        for loop in tri.loops:
            vertex_index = mesh.loops[loop].vertex_index
            uv = uvs[loop].uv
            n_world = normal_rotation @ np.array(corner_normals[loop].vector)
            inf = influences[vertex_index]
            n = np.zeros(3)
            for name, weight in inf:
                rotation = hand_fit["rotations"][name] if vertex_index in replaced else transforms[name][2]
                n += weight * (rotation @ n_world)
            n = n / (np.linalg.norm(n) or 1.0)
            position = fitted[vertex_index]
            ident = (round(float(position[0]), WELD_DECIMALS), round(float(position[1]), WELD_DECIMALS),
                     round(float(position[2]), WELD_DECIMALS), round(uv.x, 5), round(uv.y, 5),
                     round(n[0], 3), round(n[1], 3), round(n[2], 3))
            index = seen.get(ident)
            if index is None:
                index = len(positions)
                seen[ident] = index
                positions.append(fitted[vertex_index])
                normals.append(n)
                uv_out.append((uv.x, uv.y))
                weights.append(inf)
                blink_out.append(fitted_blink[vertex_index])
            indices.append(index)
        tri_out.setdefault(key, []).append(indices)
    return positions, normals, uv_out, weights, tri_out, blink_out


def shape_key_offsets(obj, name):
    """World offsets per vertex of the named shape key from the basis, or None when the mesh has no such key."""
    keys = obj.data.shape_keys
    if keys is None or name not in keys.key_blocks:
        return None
    key = keys.key_blocks[name]
    basis = key.relative_key
    rotation = np.array(obj.matrix_world)[:3, :3]
    delta = np.array([k.co - b.co for k, b in zip(key.data, basis.data)])
    return delta @ rotation.T


def load_shape_file(path):
    """
    Shape keys made in the separate shape file (make_shape_blend.py), by object name: {name: {key: local offsets}}.
    The meshes there are copies of hers with the same vertex order. One whose vertices were merged (the user welds
    split seams to sculpt) has its keys carried back by position, see shape_offsets.
    """
    if not os.path.exists(path):
        print(f"Shape file not found, keys only from this file: {path}")
        return {}
    with bpy.data.libraries.load(path, link=False) as (data_from, data_to):
        names = [str(n) for n in data_from.objects]
        data_to.objects = list(names)  # Blender fills this list with the loaded objects
    found = {}
    for name, obj in zip(names, data_to.objects):
        if obj is None or obj.type != "MESH" or obj.data.shape_keys is None:
            continue
        keys = {}
        for key in obj.data.shape_keys.key_blocks:
            if key.name in SHAPE_KEYS:
                basis = key.relative_key
                keys[key.name] = np.array([k.co - b.co for k, b in zip(key.data, basis.data)])
        if keys:
            basis = np.array([b.co for b in obj.data.shape_keys.key_blocks[0].data])
            found[name] = {"count": len(obj.data.vertices), "keys": keys, "basis": basis}
    for obj in [o for o in data_to.objects if o is not None]:
        mesh = obj.data
        bpy.data.objects.remove(obj)
        if mesh is not None and mesh.users == 0:
            bpy.data.meshes.remove(mesh)
    print(f"Shape file {path}: " + (", ".join(f"{n} ({', '.join(v['keys'])})" for n, v in found.items()) or "no keys"))
    return found


def shape_offsets(obj, name, shape_file):
    """World offsets of a key: from the shape file when it has one for this mesh, else from the mesh itself."""
    entry = shape_file.get(obj.name)
    if entry and name in entry["keys"]:
        local = entry["keys"][name]
        if entry["count"] != len(obj.data.vertices):
            local = local[shape_vertex_map(obj, entry)]
        if shape_key_offsets(obj, name) is not None:
            print(f"{obj.name}: '{name}' is in both files, the shape file's is used")
        rotation = np.array(obj.matrix_world)[:3, :3]
        return local @ rotation.T
    return shape_key_offsets(obj, name)


SHAPE_MATCH_TOLERANCE = 1e-4  # local units (the model's object scale is 0.088): a merged vertex stays this close


def shape_vertex_map(obj, entry):
    """
    For a mesh whose copy in the shape file had vertices merged: for each of the model's vertices, the copy's vertex at
    the same basis position. Stops if any vertex has none, or if two copy vertices at different places are both that
    close (then the match would be a guess).
    """
    if "map" in entry:
        return entry["map"]
    basis = entry["basis"]
    tree = kdtree.KDTree(len(basis))
    for i, co in enumerate(basis):
        tree.insert(Vector(co), i)
    tree.balance()
    result, worst = [], 0.0
    for v in obj.data.vertices:
        near = tree.find_n(v.co, 2)
        co, index, distance = near[0]
        if distance > SHAPE_MATCH_TOLERANCE:
            raise SystemExit(f"Shape file's {obj.name}: model vertex {v.index} has no vertex within {SHAPE_MATCH_TOLERANCE} "
                             f"({distance:.6f}); its shape was moved or remodelled, not only merged")
        if len(near) > 1 and near[1][2] <= SHAPE_MATCH_TOLERANCE and (near[1][0] - co).length > 1e-7:
            raise SystemExit(f"Shape file's {obj.name}: model vertex {v.index} lies near two different vertices")
        worst = max(worst, distance)
        result.append(index)
    print(f"{obj.name}: shape file has {entry['count']} vertices against {len(obj.data.vertices)}, keys carried by position "
          f"(farthest {worst:.2e}, {len(set(result))} of {entry['count']} used)")
    entry["map"] = np.array(result)
    return entry["map"]


def texture_key(material):
    for node in material.node_tree.nodes:
        if node.type == "TEX_IMAGE" and node.image:
            return node.image.name, bool(node.outputs["Alpha"].is_linked)
    raise SystemExit(f"Material {material.name} has no texture")


def rig_joints(eft, path):
    """
    Joints the user moved in the hideout scene's rig (read_rig_rest.py writes them). Returns {bone: new position in EFT
    model space} for every bone that moved over half a millimetre. The rig was built upright from the bind poses
    (build_hideout_blend.py: world = C R W C), so a rig position goes back as R^T C p.
    """
    if not path or not os.path.exists(path):
        return {}
    with open(path, encoding="utf8") as f:
        rig = json.load(f)
    rest = {name: np.linalg.inv(info["bind"])[:3, 3] for name, info in eft.items()}
    feet = (rest["LFoot"] + rest["RFoot"]) / 2
    toes = (rest["LToe"] + rest["RToe"]) / 2
    up = unit(rest["Head"] - feet)
    forward = toes - feet
    forward = unit(forward - up * forward.dot(up))
    x = unit(np.cross(up, forward))
    upright = np.column_stack([x, np.cross(forward, x), forward]).T
    by_path = {info["path"]: name for name, info in eft.items()}
    moved = {}
    for bone in rig.values():
        name = by_path.get(bone["path"])
        if name is None:
            continue
        h = bone["head"]
        p = upright.T @ np.array([h[0], h[2], h[1]])
        if np.linalg.norm(p - rest[name]) > 5e-4:
            moved[name] = p
    return moved


def move_joints(eft, moved):
    """
    Puts the moved joints into the bind poses (turns kept) and returns, per bone, how far its place under its parent
    changes, in the parent's space: what the game adds to the bone's local position (format 5).
    """
    before = {name: np.linalg.inv(info["bind"]) for name, info in eft.items()}
    after = {name: w.copy() for name, w in before.items()}
    for name, p in moved.items():
        after[name][:3, 3] = p
    parent_of = {info["path"]: name for name, info in eft.items()}
    deltas = {}
    for name, info in eft.items():
        parent = parent_of.get(info["path"].rsplit("/", 1)[0]) if "/" in info["path"] else None
        if parent is None or (name not in moved and parent not in moved):
            continue
        old = np.linalg.inv(before[parent]) @ np.append(before[name][:3, 3], 1)
        new = np.linalg.inv(after[parent]) @ np.append(after[name][:3, 3], 1)
        if np.linalg.norm(new[:3] - old[:3]) > 1e-5:
            deltas[name] = new[:3] - old[:3]
    for name in moved:
        eft[name]["bind"] = np.linalg.inv(after[name])
    return deltas


def write_mesh(path, bones, positions, normals, uvs, weights, submeshes, factors, eft, shapes, deltas=None):
    def string(file, text):
        data = text.encode("utf8")
        file.write(struct.pack("<i", len(data)))
        file.write(data)

    index_of = {name: i for i, (name, _) in enumerate(bones)}
    with open(path, "wb") as f:
        f.write(b"PLCH")
        # Version 3: bones may be her own (not on the EFT skeleton); the game creates them from the bind poses.
        # Version 4: blend shapes follow the submeshes. Version 5: joint offsets follow the factors.
        f.write(struct.pack("<iii", 5, len(positions), len(bones)))
        for name, info in bones:
            string(f, info["path"])
            f.write(struct.pack("<16f", *info["bind"].flatten().tolist()))
        f.write(struct.pack("<i", len(factors)))
        for name, factor in factors.items():
            string(f, eft[name]["path"])
            f.write(struct.pack("<f", float(factor)))
        deltas = deltas or {}
        f.write(struct.pack("<i", len(deltas)))
        for name, delta in deltas.items():
            string(f, eft[name]["path"])
            f.write(struct.pack("<3f", *[float(v) for v in delta]))
        for v in positions:
            f.write(struct.pack("<3f", -float(v[0]), float(v[1]), float(v[2])))  # to EFT's left-handed space
        for n in normals:
            f.write(struct.pack("<3f", -float(n[0]), float(n[1]), float(n[2])))
        for uv in uvs:
            f.write(struct.pack("<2f", float(uv[0]), float(uv[1])))
        for inf in weights:
            padded = list(inf) + [(None, 0.0)] * (MAX_INFLUENCES - len(inf))
            f.write(struct.pack("<4i", *[index_of[name] if name else 0 for name, _ in padded]))
            f.write(struct.pack("<4f", *[w for _, w in padded]))
        f.write(struct.pack("<i", len(submeshes)))
        for (texture, cutout), triangles in submeshes.items():
            string(f, TEXTURE_NAMES[texture])
            f.write(struct.pack("<ii", 1 if cutout else 0, len(triangles) * 3))
            for a, b, c in triangles:
                f.write(struct.pack("<3i", a, c, b))  # mirroring flips the winding
        f.write(struct.pack("<i", len(shapes)))
        for name, offsets in shapes.items():
            string(f, name)
            for d in offsets:
                f.write(struct.pack("<3f", -float(d[0]), float(d[1]), float(d[2])))


def prepare_fit(skeleton_path):
    """Everything both the export and the hand fit scene need, before any placement by hand."""
    eft = load_eft(skeleton_path)
    arm_obj = bpy.data.objects[ARMATURE]
    arm = Armature(arm_obj)
    factors = shortened_bones(arm, eft)
    before = {name: info["pos"].copy() for name, info in eft.items()}
    apply_shortening(eft, factors)
    bone_map = resolve_bone_map(arm_obj, arm, side_map(), eft)
    transforms = build_transforms(arm, eft)
    extra = add_extra_bones(arm_obj, arm, eft, transforms)
    meshes = [o for o in bpy.data.objects
              if o.type == "MESH" and o.name not in EXCLUDED_MESHES
              and any(m.type == "ARMATURE" and m.object == arm_obj for m in o.modifiers)]
    return {"eft": eft, "arm": arm, "factors": factors, "before": before, "bone_map": bone_map,
            "transforms": transforms, "meshes": meshes, "extra": extra}


def main():
    args = sys.argv[sys.argv.index("--") + 1:]
    output_dir = args[1]
    os.makedirs(output_dir, exist_ok=True)
    fit = prepare_fit(args[0])
    eft, arm, factors, bone_map, transforms, meshes = (fit[key] for key in ("eft", "arm", "factors", "bone_map", "transforms", "meshes"))
    default_fit = os.path.join(os.path.dirname(os.path.dirname(os.path.abspath(args[0]))), "hand_fit.json")
    hand_fit = load_hand_fit(args[2] if len(args) > 2 else default_fit, eft, fit["before"])

    default_shapes = os.path.join(os.path.dirname(os.path.dirname(os.path.abspath(args[0]))), "shapes", "pulchra_shapes.blend")
    shape_file = load_shape_file(default_shapes)

    all_pos, all_nrm, all_uv, all_w, submeshes = [], [], [], [], {}
    shapes = {name: [] for name in SHAPE_KEYS}
    found_keys = {name: [] for name in SHAPE_KEYS}
    lowest_by_mesh = {}
    for obj in meshes:
        offsets = {name: shape_offsets(obj, name, shape_file) for name in SHAPE_KEYS}
        pos, nrm, uv, w, tris, _ = fit_mesh(obj, bone_map, transforms, hand_fit)
        for name, d in offsets.items():
            if d is not None:
                found_keys[name].append(obj.name)
                replaced_before = hand_fit["replaced"] if hand_fit else 0
                shapes[name] += fit_mesh(obj, bone_map, transforms, hand_fit, d)[5]
                if hand_fit:
                    hand_fit["replaced"] = replaced_before  # the second pass is for the shape only
            else:
                shapes[name] += [np.zeros(3)] * len(pos)
        lowest_by_mesh[obj.name] = round(float(np.array(pos)[:, 2].min()), 3)
        base = len(all_pos)
        all_pos += pos
        all_nrm += nrm
        all_uv += uv
        all_w += w
        for key, triangles in tris.items():
            submeshes.setdefault(key, []).extend([[i + base for i in t] for t in triangles])

    # Unweighted extra bones are kept too, so every tail and ear chain is whole for animating.
    # Joints the user moved in the hideout rig: the mesh stays, the joints move in the bind poses and in game.
    default_rig = os.path.join(os.path.dirname(os.path.dirname(os.path.abspath(args[0]))), "hideout", "rig_rest.json")
    moved_joints = rig_joints(eft, default_rig)
    joint_shift_mm = {name: round(float(np.linalg.norm(p - np.linalg.inv(eft[name]["bind"])[:3, 3])) * 1000, 1) for name, p in moved_joints.items()}
    deltas = move_joints(eft, moved_joints)
    used = sorted({name for inf in all_w for name, _ in inf} - set(fit["extra"])) + fit["extra"]
    bones = [(name, eft[name]) for name in used]
    out_mesh = os.path.join(output_dir, "pulchra.mesh")
    shapes = {name: offsets for name, offsets in shapes.items() if found_keys[name]}
    write_mesh(out_mesh, bones, all_pos, all_nrm, all_uv, all_w, submeshes, factors, eft, shapes, deltas)

    # Copy each used texture from the .blend's packed or linked image.
    for (texture, _), _tris in submeshes.items():
        image = bpy.data.images[texture]
        target = os.path.join(output_dir, TEXTURE_NAMES[texture])
        source = os.path.join(os.path.dirname(os.path.dirname(bpy.data.filepath)), "Models", "Пульхра", "textures", texture)
        if not os.path.exists(source):
            source = os.path.join(os.path.dirname(bpy.data.filepath), "Пульхра", "textures", texture)
        if os.path.exists(source):
            shutil.copyfile(source, target)
        else:
            image.save(filepath=target)

    p = np.array(all_pos)
    print("@@LOWEST " + json.dumps(lowest_by_mesh, ensure_ascii=False))
    report = {
        "vertices": len(all_pos),
        "triangles": sum(len(t) for t in submeshes.values()),
        "bones": len(bones),
        "extra_bones": len(fit["extra"]),
        "bounds_min": np.round(p.min(0), 3).tolist(),
        "bounds_max": np.round(p.max(0), 3).tolist(),
        "submeshes": {f"{k[0]}{' cutout' if k[1] else ''}": len(v) for k, v in submeshes.items()},
        "landing": {},
    }
    for mmd, e in (("左", "L"), ("右", "R")):
        for mmd_bone, eft_bone in (("手首", "Palm"), ("足首", "Foot"), ("ひじ", "Forearm1"), ("ひざ", "Calf")):
            linear, offset, _ = transforms[f"{e}{eft_bone}"]
            moved = linear @ arm.head(mmd + mmd_bone) + offset
            report["landing"][f"{e}{eft_bone}"] = round(float(np.linalg.norm(moved - eft[f"{e}{eft_bone}"]["pos"])), 4)
    report["factors"] = {k: round(v, 2) for k, v in factors.items() if k in ("Spine2", "Spine3", "Head", "LDigit32", "LDigit33")}
    report["head_z"] = round(float(eft["Head"]["pos"][2]), 3)
    report["hand_fit_vertices"] = hand_fit["replaced"] if hand_fit else 0
    report["moved_joints_mm"] = joint_shift_mm
    report["joint_offsets_mm"] = {name: [round(float(v) * 1000, 1) for v in d] for name, d in deltas.items()}
    for name, offsets in shapes.items():
        sizes = np.linalg.norm(np.array(offsets), axis=1)
        report["shape " + name] = {"meshes": found_keys[name], "vertices": int((sizes > 1e-5).sum()), "max_mm": round(float(sizes.max()) * 1000, 1)}
    print("@@" + json.dumps(report, ensure_ascii=False))


if __name__ == "__main__":
    main()
