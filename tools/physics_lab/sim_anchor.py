"""Fourth design, tried offline: each chain lives in its anchor bone's space (pelvis, head or chest).

Why (measured on a raid record): her bones jerk from frame to frame (head against pelvis up to 22 mm of second
difference at p99; frame times 5-39 ms; her root moves in steps). Any spring tied to that support amplifies it.
Here the chain rides its anchor rigidly, so jerks pass through as they would with no physics, and only a smoothed
copy of the anchor drives inertia and the direction of gravity. Capsules are taken against the real anchor.

  python sim_anchor.py <motion.bin> <pulchra.mesh> [design] [frames]
"""
import os
import sys

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import numpy as np  # noqa: E402
import lab  # noqa: E402
from sim import from_to, unit, out_of_capsule  # noqa: E402

BASE = {
    "Tail": dict(k=40, c=6, g=3, inertia=0.6, limit=60, r=0.02, collide=True, keep=0.5),
    "Ears": dict(k=250, c=14, g=0, inertia=0.5, limit=25, r=0.01, collide=False, keep=1.0),
    "Hair": dict(k=150, c=10, g=2, inertia=0.6, limit=45, r=0.015, collide=True, keep=0.8),
    "Braid": dict(k=60, c=6, g=9.8, inertia=0.6, limit=90, r=0.03, collide=True, keep=0.02),
    "Coat": dict(k=30, c=8, g=6, inertia=0.6, limit=90, r=0.015, collide=True, keep=0.6),
    "Breasts": dict(k=300, c=14, g=0, inertia=0.5, limit=10, r=0.0, collide=False, keep=1.0),
}
def variant(**groups):
    out = {g: dict(v) for g, v in BASE.items()}
    for g, changes in groups.items():
        out[g].update(changes)
    return out


DESIGNS = {
    "t1": dict(groups=variant(Tail=dict(k=150, c=10, keep=1.0, g=0, inertia=0.3), Braid=dict(k=150, c=10, keep=0.3, g=4, inertia=0.3)), tau=0.12, backpack=True, collide=False, fixed=1 / 90),
    "t2": dict(groups=variant(Tail=dict(k=400, c=20, keep=1.0, g=0, inertia=0.6), Braid=dict(k=400, c=20, keep=0.5, g=4, inertia=0.6)), tau=0.12, backpack=True, collide=False, fixed=1 / 90),
    "t3": dict(groups=variant(Tail=dict(k=400, c=20, keep=1.0, g=0, inertia=0.6), Braid=dict(k=400, c=20, keep=0.5, g=4, inertia=0.6)), tau=0.25, backpack=True, collide=False, fixed=1 / 90),
    "stiff": dict(groups={g: dict(v, k=400, keep=1.0, g=0.0, c=20, inertia=0.0) for g, v in BASE.items()}, tau=0.12, backpack=True, collide=False, fixed=1 / 90),
    "stiff-var": dict(groups={g: dict(v, k=400, keep=1.0, g=0.0, c=20, inertia=0.0) for g, v in BASE.items()}, tau=0.12, backpack=True, collide=False),
    "a2": dict(groups=dict(BASE, Tail=dict(BASE["Tail"], g=0.0, k=60, keep=0.4)), tau=0.12, backpack=True, collide=True, fixed=1 / 90),
    "a2-nocollide": dict(groups=dict(BASE, Tail=dict(BASE["Tail"], g=0.0, k=60, keep=0.4)), tau=0.12, backpack=True, collide=False, fixed=1 / 90),
    "a1": dict(groups=BASE, tau=0.12, backpack=True, collide=True),
    "a1-nocollide": dict(groups=BASE, tau=0.12, backpack=True, collide=False),
}
STEP = 1 / 60
MAX_STEPS = 4


def axis_angle_matrix(axis_angle):
    angle = np.linalg.norm(axis_angle)
    if angle < 1e-9:
        return np.eye(3)
    k = axis_angle / angle
    K = np.array([[0, -k[2], k[1]], [k[2], 0, -k[0]], [-k[1], k[0], 0]])
    return np.eye(3) + np.sin(angle) * K + (1 - np.cos(angle)) * K @ K


def log_rotation(R):
    angle = np.arccos(np.clip((np.trace(R) - 1) / 2, -1, 1))
    if angle < 1e-9:
        return np.zeros(3)
    v = np.array([R[2, 1] - R[1, 2], R[0, 2] - R[2, 0], R[1, 0] - R[0, 1]])
    return v / (2 * np.sin(angle)) * angle


class AnchorSolver:
    def __init__(self, rec, skel, design):
        self.rec, self.design = rec, design
        J = self.joints = lab.chains(skel)
        self.index = {j["name"]: i for i, j in enumerate(J)}
        # Each joint's anchor: the first ancestor that is a game bone.
        for j in J:
            a = j["parent"]
            while a in self.index:
                a = J[self.index[a]]["parent"]
            j["anchor"] = a
        self.anchors = sorted({j["anchor"] for j in J})
        self.levels = sorted({j["depth"] for j in J})
        self.by_level = {d: np.array([i for i, j in enumerate(J) if j["depth"] == d]) for d in self.levels}
        self.length = np.array([np.linalg.norm(j["tail"]) for j in J])
        self.tail_dir = np.array([j["tail"] / np.linalg.norm(j["tail"]) for j in J])
        groups = design["groups"]
        self.param = {key: np.array([groups[j["group"]][key] for j in J], float) for key in ("k", "c", "g", "inertia", "limit", "r")}
        self.collide = np.array([design["collide"] and groups[j["group"]]["collide"] and not (j["group"] == "Tail" and j["start"]) for j in J])
        above = np.zeros(len(J))
        total = np.zeros(len(J))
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
            total[i] = above[i] + below
        keep = np.array([groups[j["group"]]["keep"] for j in J])
        self.param["k"] = self.param["k"] * (1 - (1 - keep) * above / np.maximum(total - 1, 1))
        self.anchor_of = np.array([self.anchors.index(j["anchor"]) for j in J])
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
        tau = self.design["tau"]
        out = np.zeros((F, N, 3))
        rest_out = np.zeros((F, N, 3))
        angle_out = np.zeros((F, N))
        pushed = np.zeros(F, bool)
        tail = np.zeros((N, 3))          # in each joint's anchor space
        vel = np.zeros((N, 3))
        smooth_p = {a: None for a in self.anchors}
        smooth_R = {a: None for a in self.anchors}
        down_root = np.array([0, -1.0, 0])
        rest_local = {}
        for j in J:
            pass
        for f in range(F):
            dt = rec["dt"][f]
            reset = f == 0 or np.linalg.norm(rec["root_p"][f] - rec["root_p"][f - 1]) > 1.0
            # Smoothed anchors (in her root's space) and the carry of points by their motion.
            carry = {}
            gravity = {}
            for a in self.anchors:
                P, R = rec["pos"][a][f], rec["rot"][a][f]
                if reset or smooth_p[a] is None:
                    smooth_p[a], smooth_R[a] = P.copy(), R.copy()
                    carry[a] = (np.eye(3), np.zeros(3))
                else:
                    blend = 1 - np.exp(-dt / tau)
                    old_p, old_R = smooth_p[a], smooth_R[a]
                    new_p = old_p + (P - old_p) * blend
                    new_R = old_R @ axis_angle_matrix(log_rotation(old_R.T @ R) * blend)
                    # A point fixed in her root's space, seen from the smoothed anchor before and after.
                    carry[a] = (new_R.T @ old_R, new_R.T @ (old_p - new_p))
                    smooth_p[a], smooth_R[a] = new_p, new_R
                gravity[a] = smooth_R[a].T @ down_root
            # Capsules in each anchor's real space.
            local_caps = {}
            for a in self.anchors:
                P, R = rec["pos"][a][f], rec["rot"][a][f]
                local_caps[a] = [(name, R.T @ (ca[f] - P), R.T @ (cb[f] - P), r) for name, ca, cb, r in self.caps]
            if not reset:
                share = self.param["inertia"]
                for i in range(N):
                    M, t = carry[self.anchors[self.anchor_of[i]]]
                    moved = M @ tail[i] + t
                    tail[i] = tail[i] + (moved - tail[i]) * share[i]
                    vel[i] = vel[i] + (M @ vel[i] - vel[i]) * share[i]
                    if getattr(self, "prev", None) is not None:
                        self.prev[i] = self.prev[i] + ((M @ self.prev[i] + t) - self.prev[i]) * share[i]
            fixed = self.design.get("fixed")
            if fixed:
                if reset:
                    self.acc = 0.0
                self.acc = min(self.acc + dt, fixed * MAX_STEPS)
                steps = int(self.acc // fixed)
                self.acc -= steps * fixed
                h = fixed
                if reset:
                    steps = max(steps, 1)
                    self.prev = None
            else:
                steps = int(np.clip(np.ceil(dt / STEP - 1e-6), 1, MAX_STEPS))
                h = min(dt, STEP * MAX_STEPS) / steps
            Rl = np.zeros((N, 3, 3))
            Pl = np.zeros((N, 3))
            for step in range(steps):
                if fixed:
                    self.prev = tail.copy()
                for d in self.levels:
                    idx = self.by_level[d]
                    PP = np.zeros((len(idx), 3))
                    PR = np.zeros((len(idx), 3, 3))
                    for n, i in enumerate(idx):
                        par = J[i]["parent"]
                        if par in self.index:
                            PP[n], PR[n] = Pl[self.index[par]], Rl[self.index[par]]
                        else:
                            PP[n], PR[n] = np.zeros(3), np.eye(3)
                    L = np.array([J[i]["local"] for i in idx])
                    head = PP + np.einsum("kij,kj->ki", PR, L[:, :3, 3])
                    rest_R = np.einsum("kij,kjl->kil", PR, L[:, :3, :3])
                    rest_dir = np.einsum("kij,kj->ki", rest_R, self.tail_dir[idx])
                    length = self.length[idx]
                    target = head + rest_dir * length[:, None]
                    if reset and step == 0:
                        tail[idx] = target
                        vel[idx] = 0
                    p = {k: v[idx] for k, v in self.param.items()}
                    g_dir = np.array([gravity[self.anchors[self.anchor_of[i]]] for i in idx])
                    force = p["k"][:, None] * (target - tail[idx]) + p["g"][:, None] * g_dir
                    v_new = vel[idx] * np.exp(-p["c"] * h)[:, None] + force * h
                    nxt = tail[idx] + v_new * h
                    nxt = head + unit(nxt - head) * length[:, None]
                    nxt = self.limit(head, nxt, rest_dir, length, p["limit"])
                    if self.ties:
                        nxt = self.tie(idx, head, nxt, length, tail)
                    col = self.collide[idx]
                    for n in np.nonzero(col)[0]:
                        i = idx[n]
                        point = nxt[n:n + 1]
                        for name, ca, cb, r in local_caps[self.anchors[self.anchor_of[i]]]:
                            point, inside = out_of_capsule(point, ca, cb, np.array([r + p["r"][n]]))
                            pushed[f] |= inside.any()
                        nxt[n] = head[n] + unit(point[0] - head[n]) * length[n]
                    vel[idx] = (nxt - tail[idx]) / h
                    tail[idx] = nxt
                    new_dir = unit(nxt - head)
                    Rl[idx] = np.einsum("kij,kjl->kil", from_to(rest_dir, new_dir), rest_R)
                    Pl[idx] = head
                    if True:
                        rest_out[f, idx] = target
                        angle_out[f, idx] = np.degrees(np.arccos(np.clip(np.einsum("ki,ki->k", rest_dir, new_dir), -1, 1)))
            if steps == 0 and f > 0:
                rest_out[f], angle_out[f] = rest_out[f - 1], angle_out[f - 1]
            if fixed and self.prev is not None:
                alpha = self.acc / fixed
                out[f] = self.prev + (tail - self.prev) * alpha
            else:
                out[f] = tail
        return dict(tail=out, rest=rest_out, angle=angle_out, pushed=pushed)

    def limit(self, head, point, rest_dir, length, limit_deg):
        d = unit(point - head)
        angle = np.arccos(np.clip(np.einsum("ki,ki->k", d, rest_dir), -1, 1))
        lim = np.radians(limit_deg)
        over = angle > lim + 1e-6
        if over.any():
            axis = unit(np.cross(rest_dir[over], d[over]))
            r = rest_dir[over]
            rotated = r * np.cos(lim[over])[:, None] + np.cross(axis, r) * np.sin(lim[over])[:, None]
            point = point.copy()
            point[over] = head[over] + rotated * length[over, None]
        return point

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
                    if size > 1e-6:
                        shift[n] += way / size * (size - self.tie_rest[(a, b)]) * 0.5
                        count[n] += 1
        has = count > 0
        point = point.copy()
        point[has] += shift[has] / count[has, None]
        return head + unit(point - head) * length[:, None]


def measure(solver, result, rec):
    J = solver.joints
    tail, rest, angle = result["tail"], result["rest"], result["angle"]
    dev = tail - rest
    e = dev[1:-1] - (dev[:-2] + dev[2:]) / 2
    jitter = np.linalg.norm(e, axis=2) * 1000
    print(f"frames with pushes {result['pushed'].mean() * 100:.0f}%")
    print("group    jitter mm p50/p99/max   from pose deg p50/p95/max   inside body mm p95/max")
    F = len(rec["dt"])
    for g, _ in lab.GROUPS:
        cols = [i for i, j in enumerate(J) if j["group"] == g]
        jit = jitter[:, cols]
        ang = angle[:, cols].max(1)
        depth = np.zeros(F)
        if g != "Breasts":
            for i in cols:
                if J[i]["group"] == "Tail" and J[i]["start"]:
                    continue
                a = J[i]["anchor"]
                P, R = rec["pos"][a], rec["rot"][a]
                world = P + np.einsum("fij,fj->fi", R, tail[:, i])
                for name, ca, cb, r in solver.caps:
                    depth = np.maximum(depth, r - lab.segment_distance(world, ca, cb))
        print(f"{g:8s} {np.percentile(jit, 50):6.2f} {np.percentile(jit, 99):6.2f} {jit.max():7.1f}     "
              f"{np.percentile(ang, 50):5.1f} {np.percentile(ang, 95):5.1f} {ang.max():5.1f}        "
              f"{np.percentile(depth, 95) * 1000:6.1f} {depth.max() * 1000:6.1f}")


def main():
    rec = lab.read_record(sys.argv[1])
    skel = lab.read_skeleton(sys.argv[2])
    name = sys.argv[3] if len(sys.argv) > 3 else "a1"
    start = int(sys.argv[5]) if len(sys.argv) > 5 else 0
    frames = int(sys.argv[4]) if len(sys.argv) > 4 else len(rec["dt"]) - start
    sl = slice(start, start + frames)
    for key in ("dt", "root_p", "root_q", "backpack"):
        rec[key] = rec[key][sl]
    for key in ("pos", "rot"):
        rec[key] = {k: v[sl] for k, v in rec[key].items()}
    solver = AnchorSolver(rec, skel, DESIGNS[name])
    _, _, tails = lab.rest_pose(rec, solver.joints)
    solver.tie_rest = {(a, b): float(np.linalg.norm(tails[solver.joints[a]["name"]][0] - tails[solver.joints[b]["name"]][0])) for a, b in solver.ties}
    result = solver.run()
    print(f"design {name}, frames {start}..{start + frames}")
    measure(solver, result, rec)
    np.savez_compressed(os.path.join(os.path.dirname(os.path.abspath(__file__)), f"result_{name}.npz"), **result)


if __name__ == "__main__":
    main()
