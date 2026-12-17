"""Decodes EFT's third-person standing aim with a rifle (AK-74M) and a pistol (Glock 17), with its player skeleton,
from the user's own game files, for a reference in Blender (tools/make_eft_aim_blend.py).

Usage (UnityPy 1.25, numpy):
  extract_eft_aim_clips.py <EscapeFromTarkov_Data> <output json>

How EFT poses a player holding a gun seen from outside, as found in its files and checked by numbers:
- The body: the clip idle_aim of characters/animations/character_animations.bundle, bound to the "Skeleton" prefab
  of characters/character/skeleton.bundle. There are 33 copies of it, one per stance of the player's standing aim
  state (its blend tree takes the parameters Tilt, leaning, and Level, crouching): they differ by the pelvis
  (height, sideways) and all hold a rifle alike. Taken: the copy standing up straight (the pelvis highest, the head
  most nearly above it), of those the shortest (others of the same pose are turns).
- The gun: its prefab goes on the body's Weapon_root bone (with it there, the barrel points straight ahead and the
  body's palms sit within 2 and 4 cm of the AK's hand markers; a pistol's lie 20 cm off, so the game must bring the
  hands to the gun by IK, which tools/make_eft_aim_blend.py does with constraints). The gun's own bones are the
  prefab's from Weapon_root_anim down (Weapon_root_anim/weapon/its moving parts).
- The gun's clips, in its client_assets.bundle (ak74m_idle_armed, ak74m_fire, glock_idle, glock_fire), are made for
  the first-person arms rig (the prefab: its root stands for Base HumanRibcage, with the arms and Weapon_root); only
  their tracks on the gun's own bones are taken, so the bolt and the recoil play on the gun the body holds.

Clips are generic: a curve binds to a transform by the CRC32 of its path below the rig's root. The curves sit in
three parts, in this order of curve index: streamed (cubic keys), dense (sampled), constant; the bindings, each 3
(position, scale, euler in degrees) or 4 (rotation) curves on a transform or 1 on anything else, give them in the
same order. Each clip is sampled at 30 fps into local position and rotation per bone and frame. Bones are in Unity's
space: parent, rest local position, rotation (x, y, z, w), scale. Output stays in assets_private (gitignored).
"""
import json
import os
import struct
import sys
import zlib

import numpy as np
import UnityPy

FPS = 30
TRANSFORM = 4
CURVES = {1: 3, 2: 4, 3: 3, 4: 3}   # position, rotation, scale, euler on a transform
RIBCAGE = "Base HumanRibcage"
GUN_ROOT = "Weapon_root"
BODY_CLIP = "idle_aim"
GUNS = {
    "rifle": ("weapons/ak74m", "weapon_izhmash_ak74m_545x39_container.bundle", "ak74m",
              ("ak74m_idle_armed", "ak74m_fire")),
    "pistol": ("weapons/glock17", "weapon_glock_glock_17_gen3_9x19_container.bundle", "glock_17",
               ("glock_idle", "glock_fire")),
}


def content(data, *parts):
    return os.path.join(data, "StreamingAssets", "Windows", "assets", "content", *parts)


def bone(t, parent):
    q, v, s = t.m_LocalRotation, t.m_LocalPosition, t.m_LocalScale
    return {"name": t.m_GameObject.read().m_Name, "parent": parent, "position": [v.x, v.y, v.z],
            "rotation": [q.x, q.y, q.z, q.w], "scale": [s.x, s.y, s.z]}


def rig(root, root_name):
    """The transforms below root as bones (root itself named root_name), and their path hashes."""
    bones, by_hash = [], {}

    def walk(t, path, parent):
        for child in t.m_Children:
            c = child.read()
            name = c.m_GameObject.read().m_Name
            p = f"{path}/{name}" if path else name
            bones.append(bone(c, parent))
            by_hash[zlib.crc32(p.encode())] = name
            walk(c, p, name)

    by_hash[zlib.crc32(b"")] = root_name
    walk(root, "", root_name)
    return bones, by_hash


def roots(env):
    return [o.read() for o in env.objects if o.type.name == "Transform" and not o.read().m_Father.path_id]


def streamed(words, count):
    """The streamed part's keys: per curve, a list of (time, cubic coefficients a, b, c, d)."""
    raw = struct.pack(f"<{len(words)}I", *words)
    keys = [[] for _ in range(count)]
    pos = 0
    while pos + 8 <= len(raw):
        time, n = struct.unpack_from("<fi", raw, pos)
        pos += 8
        for _ in range(n):
            index, a, b, c, d = struct.unpack_from("<i4f", raw, pos)
            pos += 20
            if 0 <= index < count:
                keys[index].append((time, a, b, c, d))
    return keys


def sample_streamed(keys, t):
    value = 0.0
    for time, a, b, c, d in keys:
        if time > t:
            break
        dt = t - time if np.isfinite(time) else 0.0
        value = ((a * dt + b) * dt + c) * dt + d
    return value


def euler_quat(e):
    """A clip's euler curves (degrees; applied x, then y, then z: so the arms rig's hands land on the gun's markers,
    where Unity's own z-x-y order misses them by 0.4 m) as a quaternion (x, y, z, w)."""
    def axis(i, degrees):
        half = np.radians(degrees) / 2
        q = np.zeros(4)
        q[i], q[3] = np.sin(half), np.cos(half)
        return q

    def mul(a, b):
        ax, ay, az, aw = a
        bx, by, bz, bw = b
        return np.array([aw * bx + ax * bw + ay * bz - az * by, aw * by - ax * bz + ay * bw + az * bx,
                         aw * bz + ax * by - ay * bx + az * bw, aw * bw - ax * bx - ay * by - az * bz])

    return mul(mul(axis(2, e[2]), axis(1, e[1])), axis(0, e[0]))


def decode(clip, by_hash):
    data = clip.m_MuscleClip.m_Clip.data
    s, dense, const = data.m_StreamedClip, data.m_DenseClip, data.m_ConstantClip
    keys = streamed(list(s.data), s.curveCount)
    start = float(clip.m_MuscleClip.m_StartTime)
    length = max(float(clip.m_MuscleClip.m_StopTime) - start, 0.0)
    frames = max(int(round(length * FPS)) + 1, 1)
    times = [start + i / FPS for i in range(frames)]
    samples = np.array(dense.m_SampleArray, dtype=np.float64)
    dense_n, dense_frames = dense.m_CurveCount, dense.m_FrameCount

    def curve(index, t):
        if index < s.curveCount:
            return sample_streamed(keys[index], t)
        index -= s.curveCount
        if index < dense_n:
            if dense_frames <= 0:
                return 0.0
            f = (t - dense.m_BeginTime) * dense.m_SampleRate
            f0 = int(np.clip(np.floor(f), 0, dense_frames - 1))
            f1 = min(f0 + 1, dense_frames - 1)
            w = float(np.clip(f - f0, 0.0, 1.0))
            return (1 - w) * samples[f0 * dense_n + index] + w * samples[f1 * dense_n + index]
        return float(const.data[index - dense_n])

    tracks, missed, index = {}, 0, 0
    for b in clip.m_ClipBindingConstant.genericBindings:
        n = CURVES.get(b.attribute, 1) if b.typeID == TRANSFORM else 1
        if b.typeID == TRANSFORM and b.attribute in (1, 2, 4):   # position, rotation as a quaternion or as euler
            name = by_hash.get(b.path)
            if name is None:
                missed += 1
            else:
                values = [[curve(index + k, t) for k in range(n)] for t in times]
                if b.attribute == 2:
                    values = [list(np.array(q) / (np.linalg.norm(q) or 1.0)) for q in values]
                elif b.attribute == 4:
                    values = [list(euler_quat(e)) for e in values]
                tracks.setdefault(name, {})["position" if b.attribute == 1 else "rotation"] = values
        index += n
    return {"name": clip.m_Name, "frames": frames, "tracks": tracks, "unbound": missed}


def quat_matrix(q):
    x, y, z, w = q
    return np.array([
        [1 - 2 * (y * y + z * z), 2 * (x * y - z * w), 2 * (x * z + y * w)],
        [2 * (x * y + z * w), 1 - 2 * (x * x + z * z), 2 * (y * z - x * w)],
        [2 * (x * z - y * w), 2 * (y * z + x * w), 1 - 2 * (x * x + y * y)]])


def first_pose(bones, clip):
    """World matrices of the bones in the clip's first frame."""
    world = {}
    for b in bones:   # parents first
        track = clip["tracks"].get(b["name"], {})
        m = np.eye(4)
        m[:3, :3] = quat_matrix(track["rotation"][0] if "rotation" in track else b["rotation"])
        m[:3, 3] = track["position"][0] if "position" in track else b["position"]
        world[b["name"]] = world[b["parent"]] @ m if b["parent"] in world else m
    return world


def standing(bones, copies, gun_in_root):
    """The copy standing up straight with a gun: the gun on its Weapon_root pointing ahead (within 10 degrees of
    Unity +z; the grenade's copies do not), the pelvis within 5 cm of the highest, then the head most nearly above
    it, then the fewest frames."""
    def ahead(w):
        barrel = w[GUN_ROOT][:3, :3] @ gun_in_root @ np.array([0.0, -1.0, 0.0])   # the barrel is the gun's -y
        return barrel[2] > np.cos(np.radians(10))

    poses = [(w, c) for w, c in ((first_pose(bones, c), c) for c in copies) if ahead(w)]
    if not poses:
        raise SystemExit("@@ no copy holds the gun ahead")
    top = max(w["Base HumanPelvis"][1, 3] for w, _ in poses)

    def lean(w):
        head, pelvis = w["Base HumanHead"][:3, 3], w["Base HumanPelvis"][:3, 3]
        return float(np.hypot(head[0] - pelvis[0], head[2] - pelvis[2]))

    upright = [(round(lean(w), 2), c["frames"], c) for w, c in poses if w["Base HumanPelvis"][1, 3] > top - 0.05]
    return min(upright, key=lambda u: (u[0], u[1]))[2]


def main():
    data, output = sys.argv[1], sys.argv[2]
    skeleton_env = UnityPy.load(content(data, "characters", "character", "skeleton.bundle"))
    skeleton = next(r for r in roots(skeleton_env) if r.m_GameObject.read().m_Name == "Skeleton")
    body_bones, body_hash = rig(skeleton, "Skeleton")

    env = UnityPy.load(content(data, "characters", "animations", "character_animations.bundle"))
    copies = []
    for o in env.objects:
        if o.type.name == "AnimationClip" and o.peek_name() == BODY_CLIP:
            clip = decode(o.read(), body_hash)
            clip["id"] = str(o.path_id)
            copies.append(clip)
    if not copies:
        raise SystemExit(f"@@ no clip {BODY_CLIP}")
    result = {"fps": FPS, "bones": body_bones, "body": None, "guns": {}}

    for kind, (folder, bundle, key, clip_names) in GUNS.items():
        path = content(data, *folder.split("/"))
        prefab = next(r for r in roots(UnityPy.load(os.path.join(path, bundle)))
                      if key in r.m_GameObject.read().m_Name.lower()
                      and "simple" not in r.m_GameObject.read().m_Name.lower())
        bones, by_hash = rig(prefab, RIBCAGE)
        # The gun's own bones: below Weapon_root, which is the body's.
        own, keep = [], {GUN_ROOT}
        for b in bones:
            if b["parent"] in keep:
                own.append(b)
                keep.add(b["name"])
        names = {b["name"] for b in own}
        env = UnityPy.load(os.path.join(path, "client_assets.bundle"))
        clips = []
        for o in env.objects:
            if o.type.name == "AnimationClip" and o.peek_name() in clip_names:
                clip = decode(o.read(), by_hash)
                clip["tracks"] = {n: t for n, t in clip["tracks"].items() if n in names}
                clips.append(clip)
        clips.sort(key=lambda c: clip_names.index(c["name"]))
        for c in clips:
            print(f"@@ {kind} {c['name']}: {c['frames']} frames, {len(c['tracks'])} gun bones keyed")
        missing = set(clip_names) - {c["name"] for c in clips}
        if missing:
            print(f"@@ {kind}: no clip {sorted(missing)}")
        result["guns"][kind] = {"bones": own, "clips": clips}
        print(f"@@ {kind}: {len(own)} bones of the gun")

    # The rifle's weapon frame in Weapon_root's, at rest, for choosing the body's copy.
    by_name = {b["name"]: b for b in result["guns"]["rifle"]["bones"]}
    gun_in_root, name = np.eye(3), "weapon"
    while name in by_name:   # up the chain to Weapon_root
        gun_in_root = quat_matrix(by_name[name]["rotation"]) @ gun_in_root
        name = by_name[name]["parent"]
    body = standing(body_bones, copies, gun_in_root)
    result["body"] = body
    print(f"@@ body {body['name']} ({body['id']}, of {len(copies)} copies): {body['frames']} frames,"
          f" {len(body['tracks'])} bones")
    os.makedirs(os.path.dirname(output), exist_ok=True)
    with open(output, "w", encoding="utf8") as f:
        json.dump(result, f)


if __name__ == "__main__":
    main()
