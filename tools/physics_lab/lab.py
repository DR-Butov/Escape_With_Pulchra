"""Offline physics lab: her recorded motion (MotionRecorder, PMR1) and her mesh's skeleton (pulchra.mesh).

Run with Blender's Python (it has numpy). Everything is in her root's space, as in the game.
"""
import re
import struct

import numpy as np

B = "Base Human"
GROUPS = [("Tail", r"^尾_\d+_1$"), ("Ears", r"^Ctr_[LR]_Ear_0[12]$"), ("Hair", r"^Ctr_[LR]_Hair_\d\d$"),
          ("Braid", r"^F_\d+_1$"), ("Coat", r"^外套_\d+_\d+$"), ("Breasts", r"^[左右]胸(上2|先)$")]


def quat_to_matrix(q):
    """Unity quaternions (x, y, z, w), any leading shape, to 3x3 matrices."""
    x, y, z, w = q[..., 0], q[..., 1], q[..., 2], q[..., 3]
    m = np.empty(q.shape[:-1] + (3, 3))
    m[..., 0, 0] = 1 - 2 * (y * y + z * z)
    m[..., 0, 1] = 2 * (x * y - z * w)
    m[..., 0, 2] = 2 * (x * z + y * w)
    m[..., 1, 0] = 2 * (x * y + z * w)
    m[..., 1, 1] = 1 - 2 * (x * x + z * z)
    m[..., 1, 2] = 2 * (y * z - x * w)
    m[..., 2, 0] = 2 * (x * z - y * w)
    m[..., 2, 1] = 2 * (y * z + x * w)
    m[..., 2, 2] = 1 - 2 * (x * x + y * y)
    return m


def read_record(path):
    data = open(path, "rb").read()
    assert data[:4] == b"PMR1"
    o = 4
    (n,) = struct.unpack_from("<i", data, o)
    o += 4
    names = []
    for _ in range(n):
        (k,) = struct.unpack_from("<i", data, o)
        o += 4
        names.append(data[o:o + k].decode("utf8"))
        o += k
    frame = 4 + 12 + 16 + 1 + n * 28
    count = (len(data) - o) // frame
    raw = np.frombuffer(data, np.uint8, count * frame, o).reshape(count, frame)
    floats = lambda a, b: raw[:, a:b].copy().view("<f4").astype(float)
    dt = floats(0, 4)[:, 0]
    root_p = floats(4, 16)
    root_q = floats(16, 32)
    pack = raw[:, 32] == 1
    bones = floats(33, frame).reshape(count, n, 7)
    return dict(names=names, dt=dt, root_p=root_p, root_q=root_q, backpack=pack,
                pos={nm: bones[:, j, :3] for j, nm in enumerate(names)},
                rot={nm: quat_to_matrix(bones[:, j, 3:]) for j, nm in enumerate(names)})


def read_skeleton(path):
    """Bone names, parents and model-space rest matrices from pulchra.mesh."""
    data = open(path, "rb").read()
    o = 4
    version, nv, nb = struct.unpack_from("<iii", data, o)
    o += 12
    paths, worlds = [], []
    for _ in range(nb):
        (k,) = struct.unpack_from("<i", data, o)
        o += 4
        paths.append(data[o:o + k].decode("utf8"))
        o += k
        bind = np.array(struct.unpack_from("<16f", data, o)).reshape(4, 4)
        o += 64
        worlds.append(np.linalg.inv(bind))
    names = [p.split("/")[-1] for p in paths]
    parent = {p.split("/")[-1]: (p.split("/")[-2] if "/" in p else None) for p in paths}
    return dict(names=names, parent=parent, world=dict(zip(names, worlds)))


def chains(skel):
    """Every chain joint: name, group, parent, rest local matrix against its parent, local tail; parents first."""
    W = skel["world"]
    joints = []
    for name in skel["names"]:
        group = next((g for g, p in GROUPS if re.match(p, name)), None)
        if group is None:
            continue
        pattern = dict(GROUPS)[group]
        par = skel["parent"][name]
        local = np.linalg.inv(W[par]) @ W[name]
        kids = [k for k in skel["names"] if skel["parent"].get(k) == name and re.match(pattern, k)]
        tail = (np.linalg.inv(W[name]) @ W[kids[0]])[:3, 3] if kids else np.array([0, 0, 0.04])
        joints.append(dict(name=name, group=group, parent=par, local=local, tail=tail,
                           start=not re.match(pattern, par)))
    depth = {}

    def d(n):
        if n not in depth:
            p = skel["parent"].get(n)
            depth[n] = 0 if p is None else d(p) + 1
        return depth[n]

    joints.sort(key=lambda j: d(j["name"]))
    for j in joints:
        j["depth"] = d(j["name"])
    return joints


def rest_pose(rec, joints):
    """Each joint's rest head, rotation and tail per frame, carried rigidly by its recorded anchor."""
    pos, rot = {}, {}
    for j in joints:
        par = j["parent"]
        P, R = (rec["pos"][par], rec["rot"][par]) if par in rec["pos"] else (pos[par], rot[par])
        L = j["local"]
        rot[j["name"]] = R @ L[:3, :3]
        pos[j["name"]] = P + np.einsum("fij,j->fi", R, L[:3, 3])
    tails = {j["name"]: pos[j["name"]] + np.einsum("fij,j->fi", rot[j["name"]], j["tail"]) for j in joints}
    return pos, rot, tails


COLLIDERS = [
    ("head", B + "Head", (-0.1014, 0.0208, -0.0001), B + "Head", (-0.1014, 0.0208, -0.0001), 0.08),
    ("neck", B + "Neck", (0, 0, 0), B + "Head", (0, 0, 0), 0.05),
    ("chest", B + "Spine3", (-0.0229, 0.0313, 0.0016), B + "Spine3", (-0.1809, 0.0061, 0.0002), 0.10),
    ("waist", B + "Spine1", (-0.0329, -0.0245, 0), B + "Spine2", (-0.0951, 0.0094, 0.0009), 0.08),
    ("hips", B + "Pelvis", (-0.0451, 0.0164, 0.0700), B + "Pelvis", (-0.0451, 0.0164, -0.0700), 0.11),
    ("shoulders", B + "LCollarbone", (-0.0910, -0.0163, 0.0003), B + "RCollarbone", (-0.0733, -0.0564, -0.0024), 0.065),
    ("left thigh", B + "LThigh1", (0, 0, 0), B + "LThigh1", (-0.4562, 0, 0), 0.085),
    ("right thigh", B + "RThigh1", (0, 0, 0), B + "RThigh1", (-0.4562, 0, 0), 0.085),
    ("left calf", B + "LCalf", (0, 0, 0), B + "LCalf", (-0.4603, 0, 0), 0.055),
    ("right calf", B + "RCalf", (0, 0, 0), B + "RCalf", (-0.4603, 0, 0), 0.055),
    ("left upper arm", B + "LUpperarm", (0, 0, 0), B + "LUpperarm", (-0.2965, 0, 0), 0.055),
    ("right upper arm", B + "RUpperarm", (0, 0, 0), B + "RUpperarm", (-0.2965, 0, 0), 0.055),
]


def capsules(rec, defs=COLLIDERS):
    out = []
    for name, ba, la, bb, lb, r in defs:
        a = rec["pos"][ba] + np.einsum("fij,j->fi", rec["rot"][ba], np.array(la, float))
        b = rec["pos"][bb] + np.einsum("fij,j->fi", rec["rot"][bb], np.array(lb, float))
        out.append((name, a, b, r))
    return out


def segment_distance(p, a, b):
    ab = b - a
    t = np.clip(np.einsum("...i,...i->...", p - a, ab) / np.maximum(np.einsum("...i,...i->...", ab, ab), 1e-9), 0, 1)
    return np.linalg.norm(p - (a + t[..., None] * ab), axis=-1)
