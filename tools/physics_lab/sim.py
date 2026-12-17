"""Runs a chain solver over a recorded raid and measures it: jitter, depth inside her body, swing from the pose.

  python sim.py <motion.bin> <pulchra.mesh> [design]

The solver mirrors SecondaryMotion.cs; DESIGNS holds the variants tried. Joints of one depth are solved together.
"""
import os
import sys

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import numpy as np  # noqa: E402
import lab  # noqa: E402

# Per group: stiffness, damping, gravity, inertia, angle limit (deg), radius (m), collide,
# and how stiffness falls along the chain (1: the same everywhere; 0: none at the far end).
V041 = {
    "Tail": dict(k=60, c=4, g=1, inertia=0.5, limit=12, r=0.02, collide=True, keep=0.65),
    "Ears": dict(k=300, c=12, g=0, inertia=0.3, limit=15, r=0.01, collide=False, keep=0.65),
    "Hair": dict(k=150, c=8, g=2, inertia=0.5, limit=30, r=0.015, collide=True, keep=0.65),
    "Braid": dict(k=50, c=5, g=6, inertia=0.5, limit=20, r=0.04, collide=True, keep=0.65),
    "Coat": dict(k=25, c=6, g=8, inertia=0.5, limit=60, r=0.015, collide=True, keep=0.65),
    "Breasts": dict(k=250, c=10, g=0, inertia=0.3, limit=8, r=0.0, collide=False, keep=0.65),
}
DESIGNS = {"0.41.0": dict(groups=V041, collider_scale=1.0, backpack=True, order="limit-collide")}

# Rope braid, wide limits only as a safety net, collision last.
V2 = {
    "Tail": dict(k=40, c=6, g=2, inertia=0.4, limit=45, r=0.02, collide=True, keep=0.5),
    "Ears": dict(k=300, c=14, g=0, inertia=0.2, limit=20, r=0.01, collide=False, keep=1.0),
    "Hair": dict(k=200, c=10, g=2, inertia=0.4, limit=40, r=0.015, collide=True, keep=0.8),
    "Braid": dict(k=60, c=6, g=9.8, inertia=0.4, limit=80, r=0.03, collide=True, keep=0.02),
    "Coat": dict(k=30, c=8, g=6, inertia=0.4, limit=80, r=0.015, collide=True, keep=0.6),
    "Breasts": dict(k=300, c=14, g=0, inertia=0.2, limit=8, r=0.0, collide=False, keep=1.0),
}
DESIGNS["v2"] = dict(groups=V2, collider_scale=1.0, backpack=True, order="limit-collide")
DESIGNS["v2-nocollide"] = dict(groups=V2, collider_scale=1.0, backpack=True, order="none")
V3 = {g: dict(v, inertia=0.0) for g, v in V2.items()}
DESIGNS["v3"] = dict(groups=V3, collider_scale=1.0, backpack=True, order="limit-collide")
DESIGNS["v3-nocollide"] = dict(groups=V3, collider_scale=1.0, backpack=True, order="none")

MAX_STEP = 1 / 60
MAX_STEPS = 4
MAX_SPEED = 8.0
BODY_SMOOTH = 0.06


def from_to(a, b):
    """Rotation matrices turning unit vectors a onto b (k x 3 each)."""
    v = np.cross(a, b)
    c = np.einsum("ki,ki->k", a, b)
    s = np.linalg.norm(v, axis=1)
    k = np.zeros((len(a), 3, 3))
    k[:, 0, 1], k[:, 0, 2], k[:, 1, 0] = -v[:, 2], v[:, 1], v[:, 2]
    k[:, 1, 2], k[:, 2, 0], k[:, 2, 1] = -v[:, 0], -v[:, 1], v[:, 0]
    factor = np.where(s > 1e-9, (1 - c) / np.maximum(s * s, 1e-18), 0.5)
    return np.eye(3)[None] + k + np.einsum("kij,kjl->kil", k, k) * factor[:, None, None]


def unit(v):
    n = np.linalg.norm(v, axis=-1, keepdims=True)
    return v / np.maximum(n, 1e-9)


def out_of_capsule(p, a, b, reach):
    ab = b - a
    t = np.clip(((p - a) @ ab) / max(ab @ ab, 1e-9), 0, 1)
    nearest = a + t[:, None] * ab
    away = p - nearest
    d = np.linalg.norm(away, axis=1)
    inside = (d < reach) & (d > 1e-5)
    p = p.copy()
    p[inside] = nearest[inside] + away[inside] / d[inside, None] * reach[inside, None]
    return p, inside


class Solver:
    def __init__(self, rec, skel, design):
        self.rec, self.design = rec, design
        self.joints = lab.chains(skel)
        J = self.joints
        self.index = {j["name"]: i for i, j in enumerate(J)}
        self.levels = sorted({j["depth"] for j in J})
        self.by_level = {d: np.array([i for i, j in enumerate(J) if j["depth"] == d]) for d in self.levels}
        self.length = np.array([np.linalg.norm(j["tail"]) for j in J])
        self.tail_dir = np.array([j["tail"] / np.linalg.norm(j["tail"]) for j in J])
        groups = design["groups"]
        self.param = {key: np.array([groups[j["group"]][key] for j in J], float) for key in ("k", "c", "g", "inertia", "limit", "r")}
        self.collide = np.array([groups[j["group"]]["collide"] and not (j["group"] == "Tail" and j["start"]) for j in J])
        # Stiffness falls along each chain by the group's keep share (C#: 1 - 0.35 above / (length - 1)).
        above = np.zeros(len(J))
        chain_len = np.zeros(len(J))
        for i, j in enumerate(J):
            n, p = 0, j["parent"]
            while p in self.index:
                n += 1
                p = J[self.index[p]]["parent"]
            above[i] = n
        for i, j in enumerate(J):
            below, cur = 1, j["name"]
            while True:
                kids = [k for k in J if k["parent"] == cur and k["group"] == j["group"]]
                if not kids:
                    break
                cur = kids[0]["name"]
                below += 1
            chain_len[i] = above[i] + below
        keep = np.array([groups[j["group"]]["keep"] for j in J])
        self.param["k"] = self.param["k"] * (1 - (1 - keep) * above / np.maximum(chain_len - 1, 1))
        self.above = above
        self.ties = []
        grid = {}
        for i, j in enumerate(J):
            if j["group"] == "Coat":
                _, row, col = j["name"].split("_")
                grid[(int(row), int(col))] = i
        for (row, col), i in grid.items():
            if (row, col + 1) in grid:
                self.ties.append((i, grid[(row, col + 1)]))
        self.caps = lab.capsules(rec)
        if design.get("backpack"):
            back = ("backpack", lab.B + "Spine2", (-0.0513, -0.1640, 0.0044), lab.B + "Spine3", (-0.1526, -0.1717, -0.0018), 0.15)
            self.caps += lab.capsules(rec, [back])

    def run(self):
        rec, J = self.rec, self.joints
        F, N = len(rec["dt"]), len(J)
        root_R = lab.quat_to_matrix(rec["root_q"])
        out = np.zeros((F, N, 3))
        rest = np.zeros((F, N, 3))
        pose_angle = np.zeros((F, N))
        pushed = np.zeros(F, bool)
        limited = np.zeros(F, bool)
        tail = None
        vel = np.zeros((N, 3))
        body_v = body_w = body_a = body_wa = np.zeros(3)
        primed = False
        for f in range(F):
            dt = rec["dt"][f]
            reset = f == 0 or np.linalg.norm(rec["root_p"][f] - rec["root_p"][f - 1]) > 1.0
            Rr = root_R[f]
            to_body = Rr.T
            # Body acceleration, as in TrackBody: world velocity differenced, change turned into body space.
            if reset:
                body_v = np.zeros(3)
                body_w = np.zeros(3)
                body_a = np.zeros(3)
                body_wa = np.zeros(3)
                primed = False
            else:
                v = (rec["root_p"][f] - rec["root_p"][f - 1]) / dt
                dR = Rr @ root_R[f - 1].T
                w_world = np.array([dR[2, 1] - dR[1, 2], dR[0, 2] - dR[2, 0], dR[1, 0] - dR[0, 1]]) / 2 / dt
                w = to_body @ w_world
                smooth = 1 - np.exp(-dt / BODY_SMOOTH)
                if primed:
                    a = to_body @ (v - body_v) / dt
                    a *= min(1, 30 / max(np.linalg.norm(a), 1e-9))
                    wa = (w - body_w) / dt
                    wa *= min(1, 60 / max(np.linalg.norm(wa), 1e-9))
                    body_a = body_a + (a - body_a) * smooth
                    body_wa = body_wa + (wa - body_wa) * smooth
                body_v, body_w, primed = v, w, True
            down = to_body @ np.array([0, -1.0, 0])  # Unity world down is -Y
            caps = [(name, a[f], b[f], r * self.design["collider_scale"]) for name, a, b, r in self.caps]
            steps = int(np.clip(np.ceil(dt / MAX_STEP - 1e-6), 1, MAX_STEPS))
            h = min(dt, MAX_STEP * MAX_STEPS) / steps
            R = np.zeros((N, 3, 3))
            P = np.zeros((N, 3))
            for step in range(steps):
                for d in self.levels:
                    idx = self.by_level[d]
                    PP = np.zeros((len(idx), 3))
                    PR = np.zeros((len(idx), 3, 3))
                    for n, i in enumerate(idx):
                        par = J[i]["parent"]
                        if par in self.index:
                            PP[n], PR[n] = P[self.index[par]], R[self.index[par]]
                        else:
                            PP[n], PR[n] = rec["pos"][par][f], rec["rot"][par][f]
                    L = np.array([J[i]["local"] for i in idx])
                    head = PP + np.einsum("kij,kj->ki", PR, L[:, :3, 3])
                    rest_R = np.einsum("kij,kjl->kil", PR, L[:, :3, :3])
                    rest_dir = np.einsum("kij,kj->ki", rest_R, self.tail_dir[idx])
                    length = self.length[idx]
                    if reset and step == 0:
                        if tail is None:
                            tail = np.zeros((N, 3))
                        tail[idx] = head + rest_dir * length[:, None]
                        vel[idx] = 0
                    p = {k: v[idx] for k, v in self.param.items()}
                    target = head + rest_dir * length[:, None]
                    force = (p["k"][:, None] * (target - tail[idx]) + p["g"][:, None] * down
                             - p["inertia"][:, None] * (body_a + np.cross(body_wa, tail[idx])))
                    v_new = vel[idx] * np.exp(-p["c"] * h)[:, None] + force * h
                    nxt = tail[idx] + v_new * h
                    nxt = head + unit(nxt - head) * length[:, None]
                    nxt, lim = self.limit(head, nxt, rest_dir, length, p["limit"])
                    limited[f] |= lim.any()
                    if self.ties:
                        nxt = self.tie(idx, head, nxt, length, tail)
                    col = self.collide[idx]
                    if col.any() and self.design["order"] != "none":
                        moved, hit = self.collide_points(nxt[col], p["r"][col], caps)
                        nxt[col] = head[col] + unit(moved - head[col]) * length[col, None]
                        pushed[f] |= hit
                        if self.design["order"] == "collide-limit":
                            nxt, _ = self.limit(head, nxt, rest_dir, length, p["limit"])
                    vel[idx] = np.clip(np.linalg.norm((nxt - tail[idx]) / h, axis=1), 0, MAX_SPEED)[:, None] * unit((nxt - tail[idx]) / h)
                    tail[idx] = nxt
                    new_dir = unit(nxt - head)
                    R[idx] = np.einsum("kij,kjl->kil", from_to(rest_dir, new_dir), rest_R)
                    P[idx] = head
                    if step == steps - 1:
                        rest[f, idx] = target
                        pose_angle[f, idx] = np.degrees(np.arccos(np.clip(np.einsum("ki,ki->k", rest_dir, new_dir), -1, 1)))
            out[f] = tail
        return dict(tail=out, rest=rest, angle=pose_angle, pushed=pushed, limited=limited)

    def limit(self, head, point, rest_dir, length, limit_deg):
        d = unit(point - head)
        cos = np.clip(np.einsum("ki,ki->k", d, rest_dir), -1, 1)
        angle = np.arccos(cos)
        lim = np.radians(limit_deg)
        over = angle > lim + 1e-6
        if over.any():
            axis = unit(np.cross(rest_dir[over], d[over]))
            ang = lim[over]
            r = rest_dir[over]
            rotated = r * np.cos(ang)[:, None] + np.cross(axis, r) * np.sin(ang)[:, None]
            point = point.copy()
            point[over] = head[over] + rotated * length[over, None]
        return point, over

    def tie(self, idx, head, point, length, tail):
        where = {i: n for n, i in enumerate(idx)}
        shift = np.zeros_like(point)
        count = np.zeros(len(idx))
        for a, b in self.ties:
            for me, other in ((a, b), (b, a)):
                if me in where:
                    n = where[me]
                    way = tail[other] - point[n]
                    size = np.linalg.norm(way)
                    rest = self.tie_rest.get((a, b)) if hasattr(self, "tie_rest") else None
                    if rest is None:
                        continue
                    if size > 1e-6:
                        shift[n] += way / size * (size - rest) * 0.5
                        count[n] += 1
        has = count > 0
        point = point.copy()
        point[has] = point[has] + shift[has] / count[has, None]
        return head + unit(point - head) * length[:, None]

    def collide_points(self, points, radius, caps):
        hit = False
        for name, a, b, r in caps:
            points, inside = out_of_capsule(points, a, b, r + radius)
            hit |= inside.any()
        return points, hit


def measure(solver, result):
    rec, J = solver.rec, solver.joints
    tail, rest, angle = result["tail"], result["rest"], result["angle"]
    dev = tail - rest
    # Jitter: what is left after taking out the straight line through each frame's neighbours.
    e = dev[1:-1] - (dev[:-2] + dev[2:]) / 2
    jitter = np.linalg.norm(e, axis=2) * 1000
    # Sign flips of the deviation's speed along its main direction, per second, where it moves at least 1 mm a frame.
    caps = solver.caps
    print(f"frames with pushes {result['pushed'].mean() * 100:.0f}%, with limits {result['limited'].mean() * 100:.0f}%")
    print("group    jitter mm p50/p99/max   from pose deg p50/p95/max   inside body mm p95/max")
    for g, _ in lab.GROUPS:
        cols = [i for i, j in enumerate(J) if j["group"] == g]
        jit = jitter[:, cols]
        ang = angle[:, cols].max(1)
        depth = np.zeros(len(rec["dt"]))
        if g != "Breasts":
            for name, a, b, r in caps:
                for i in cols:
                    if J[i]["group"] == "Tail" and J[i]["start"]:
                        continue
                    depth = np.maximum(depth, r - lab.segment_distance(tail[:, i], a, b))
        print(f"{g:8s} {np.percentile(jit, 50):6.2f} {np.percentile(jit, 99):6.2f} {jit.max():7.1f}     "
              f"{np.percentile(ang, 50):5.1f} {np.percentile(ang, 95):5.1f} {ang.max():5.1f}        "
              f"{np.percentile(depth, 95) * 1000:6.1f} {depth.max() * 1000:6.1f}")


def main():
    rec = lab.read_record(sys.argv[1])
    skel = lab.read_skeleton(sys.argv[2])
    name = sys.argv[3] if len(sys.argv) > 3 else "0.41.0"
    frames = int(sys.argv[4]) if len(sys.argv) > 4 else len(rec["dt"])
    for key in ("dt", "root_p", "root_q", "backpack"):
        rec[key] = rec[key][:frames]
    for key in ("pos", "rot"):
        rec[key] = {k: v[:frames] for k, v in rec[key].items()}
    solver = Solver(rec, skel, DESIGNS[name])
    # Coat tie lengths from the rest pose of the first frame.
    _, _, tails = lab.rest_pose(rec, solver.joints)
    solver.tie_rest = {(a, b): float(np.linalg.norm(tails[solver.joints[a]["name"]][0] - tails[solver.joints[b]["name"]][0])) for a, b in solver.ties}
    result = solver.run()
    print(f"design {name}, {frames} frames")
    measure(solver, result)
    np.savez_compressed(os.path.join(os.path.dirname(os.path.abspath(__file__)), f"result_{name}.npz"), **{k: v for k, v in result.items()})


if __name__ == "__main__":
    main()
