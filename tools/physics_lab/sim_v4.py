"""Fourth design, the whole set, measured on a raid record.

- Short chains (hair, ears, breasts, coat): a point per bone in its anchor bone's space (sim_anchor.py), fixed 1/90 s
  steps with interpolation, inertia from a smoothed copy of the anchor. The coat ignores the backpack capsule.
- Long chains (tail, braid) are one pendulum each, whose swing is spread along the chain as a bend: a chain of many
  light links whips on her stepped animation, one pendulum cannot.
- The braid's shape is kinematic first (as 0.39.1's BraidFollow): each link between where her head carries it and
  where her chest carries it, so a head tilt does not drive it into her back; the pendulum swings it from her chest.

  python sim_v4.py <motion.bin> <pulchra.mesh> [design] [frames] [start]
"""
import os
import sys

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import numpy as np  # noqa: E402
import lab  # noqa: E402
from sim import unit  # noqa: E402
from sim_anchor import AnchorSolver, BASE, axis_angle_matrix, log_rotation  # noqa: E402

SWING = {
    "Tail": dict(anchor=lab.B + "Pelvis", k=30, c=5, g=0.0, inertia=0.7, r=0.02, limit=50, power=1.5,
                 capsules=("left thigh", "right thigh", "left calf", "right calf", "hips")),
    "Braid": dict(anchor=lab.B + "Spine3", k=25, c=5, g=3.0, inertia=0.7, r=0.03, limit=40, power=1.5,
                  capsules=("chest", "waist", "hips", "left thigh", "right thigh"), blend_links=5, clearance=0.03),
}
SHORT = {g: dict(v) for g, v in BASE.items() if g in ("Hair", "Ears", "Breasts", "Coat")}
SHORT["Coat"].update(k=40, c=8, g=4, limit=60)
DESIGNS = {"v4": dict(swing=SWING, short=SHORT, tau=0.12, fixed=1 / 90)}
DESIGNS["v4-nc"] = dict(DESIGNS["v4"], swing={g: dict(v, capsules=()) for g, v in SWING.items()})
DESIGNS["v4-nolimit"] = dict(DESIGNS["v4"], swing={g: dict(v, limit=180) for g, v in SWING.items()})
DESIGNS["v4-soft"] = dict(DESIGNS["v4"], swing={g: dict(v, soft=400.0) for g, v in SWING.items()})
DESIGNS["v4-soft2"] = dict(DESIGNS["v4"], swing={g: dict(v, soft=150.0, c=8) for g, v in SWING.items()})
SHORT5 = {g: dict(v) for g, v in SHORT.items()}
SHORT5["Hair"].update(k=200, g=0.5)
DESIGNS["v5"] = dict(DESIGNS["v4"], short=SHORT5, swing={g: dict(v, soft=150.0, c=8) for g, v in SWING.items()})
DESIGNS["v4-calm"] = dict(DESIGNS["v4"], tau=0.2, swing={g: dict(v, inertia=0.5, c=7) for g, v in SWING.items()})
MAX_STEPS = 4


def smoothstep(t):
    t = np.clip(t, 0, 1)
    return t * t * (3 - 2 * t)


class Swing:
    """One pendulum for a long chain."""

    def __init__(self, rec, skel, joints, group, cfg, caps):
        self.rec, self.cfg, self.group = rec, cfg, group
        self.chain = [j for j in joints if j["group"] == group]
        self.chain.sort(key=lambda j: j["depth"])
        W = skel["world"]
        names = [j["name"] for j in self.chain]
        self.rest_tail_model = []
        for j in self.chain:
            Wj = W[j["name"]]
            self.rest_tail_model.append((Wj @ np.append(j["tail"], 1))[:3])
        self.rest_tail_model = np.array(self.rest_tail_model)
        self.rest_head_model = np.array([W[n][:3, 3] for n in names])
        self.anchor = cfg["anchor"]
        A = W[self.anchor]
        # Shape in the swing anchor's space (from rest), and for the braid also in its head's space.
        to_local = lambda Wa, pts: (np.linalg.inv(Wa) @ np.c_[pts, np.ones(len(pts))].T).T[:, :3]
        self.shape_anchor = to_local(A, self.rest_tail_model)
        self.base_anchor = to_local(A, self.rest_head_model[:1])[0]
        first_parent = self.chain[0]["parent"]
        self.first_parent = first_parent
        self.shape_parent = to_local(W[first_parent], self.rest_tail_model)
        self.base_parent = to_local(W[first_parent], self.rest_head_model[:1])[0]
        n = len(self.chain)
        if "blend_links" in cfg:
            t = np.arange(n) / cfg["blend_links"]
            self.blend = smoothstep(t)
            # The back targets a little further off her back, square to the chest's up.
            up = to_local(A, np.array([W[lab.B + "Neck"][:3, 3]]))[0]
            up = unit(up[None])[0]
            off = self.shape_anchor - np.outer(self.shape_anchor @ up, up)
            self.shape_anchor = self.shape_anchor + unit(off) * cfg["clearance"]
        else:
            self.blend = np.ones(n)
        lengths = np.linalg.norm(np.diff(np.vstack([self.rest_head_model[:1], self.rest_tail_model]), axis=0), axis=1)
        s = np.cumsum(lengths)
        self.along = (s / s[-1]) ** cfg["power"]
        self.caps = [c for c in caps if c[0] in cfg["capsules"]]
        self.q = None
        self.push = np.zeros(3)
        self.v = np.zeros(3)
        self.prev_q = None

    def shape(self, f):
        """Kinematic tail points and base in the swing anchor's real space, this frame."""
        rec = self.rec
        PA, RA = rec["pos"][self.anchor][f], rec["rot"][self.anchor][f]
        PP, RP = rec["pos"][self.first_parent][f], rec["rot"][self.first_parent][f]
        from_parent = PP + self.shape_parent @ RP.T
        base_root = PP + RP @ self.base_parent
        from_anchor = PA + self.shape_anchor @ RA.T
        pts_root = from_parent + (from_anchor - from_parent) * self.blend[:, None]
        to_a = lambda x: (x - PA) @ RA
        return to_a(pts_root), to_a(base_root[None])[0]


def run(rec, skel, design):
    joints = lab.chains(skel)
    short_joints = [j for j in joints if j["group"] in design["short"]]
    base_design = dict(groups={**BASE, **design["short"]}, tau=design["tau"], backpack=True, collide=True, fixed=design["fixed"])
    caps_all = lab.capsules(rec) + lab.capsules(rec, [("backpack", lab.B + "Spine2", (-0.0513, -0.1640, 0.0044), lab.B + "Spine3", (-0.1526, -0.1717, -0.0018), 0.15)])
    swings = [Swing(rec, skel, joints, g, cfg, caps_all) for g, cfg in design["swing"].items()]
    F = len(rec["dt"])
    tau, fixed = design["tau"], design["fixed"]
    results = {}
    # Swing chains.
    down_root = np.array([0, -1.0, 0])
    for sw in swings:
        cfg = sw.cfg
        n = len(sw.chain)
        pts_out = np.zeros((F, n, 3))
        shape_out = np.zeros((F, n, 3))
        sp = sR = None
        acc = 0.0
        for f in range(F):
            dt = rec["dt"][f]
            reset = f == 0 or np.linalg.norm(rec["root_p"][f] - rec["root_p"][f - 1]) > 1.0
            PA, RA = rec["pos"][sw.anchor][f], rec["rot"][sw.anchor][f]
            shape, base = sw.shape(f)
            tip_rest = shape[-1]
            length = np.linalg.norm(tip_rest - base)
            if reset or sw.q is None:
                sp, sR = PA.copy(), RA.copy()
                sw.q = tip_rest.copy()
                sw.prev_q = sw.q.copy()
                sw.v = np.zeros(3)
                acc = 0.0
            else:
                blend = 1 - np.exp(-dt / tau)
                nR = sR @ axis_angle_matrix(log_rotation(sR.T @ RA) * blend)
                np_ = sp + (PA - sp) * blend
                M, t = nR.T @ sR, nR.T @ (sp - np_)
                s = cfg["inertia"]
                for name in ("q", "prev_q"):
                    x = getattr(sw, name)
                    setattr(sw, name, x + ((M @ x + t) - x) * s)
                sw.v = sw.v + (M @ sw.v - sw.v) * s
                sp, sR = np_, nR
            g_dir = sR.T @ down_root
            caps_local = [(nm, (ca[f] - PA) @ RA, (cb[f] - PA) @ RA, r) for nm, ca, cb, r in sw.caps]
            acc = min(acc + dt, fixed * MAX_STEPS)
            steps = int(acc // fixed)
            acc -= steps * fixed
            for _ in range(steps):
                sw.prev_q = sw.q.copy()
                force = cfg["k"] * (tip_rest - sw.q) + cfg["g"] * g_dir
                soft = cfg.get("soft")
                if soft:
                    force = force + soft * sw.push
                    sw.v = sw.v - unit(sw.push[None])[0] * min(0.0, sw.v @ unit(sw.push[None])[0]) * (np.linalg.norm(sw.push) > 0) * cfg.get("contact_damping", 0.0) * fixed
                sw.v = sw.v * np.exp(-cfg["c"] * fixed) + force * fixed
                nq = sw.q + sw.v * fixed
                nq = base + unit((nq - base)[None])[0] * length
                # Angle limit on the whole swing.
                rd, nd = unit((tip_rest - base)[None])[0], unit((nq - base)[None])[0]
                ang = np.arccos(np.clip(rd @ nd, -1, 1))
                lim = np.radians(cfg["limit"])
                if ang > lim:
                    axis = unit(np.cross(rd, nd)[None])[0]
                    nq = base + (rd * np.cos(lim) + np.cross(axis, rd) * np.sin(lim)) * length
                # Collision: the most any link is inside, moved back onto the swing's tip by its share of the bend.
                pts = bend(shape, base, tip_rest, nq, sw.along)
                push = np.zeros(3)
                for nm, ca, cb, r in caps_local:
                    ab = cb - ca
                    t_ = np.clip(((pts - ca) @ ab) / max(ab @ ab, 1e-9), 0, 1)
                    near = ca + t_[:, None] * ab
                    away = pts - near
                    d = np.linalg.norm(away, axis=1)
                    depth = r + cfg["r"] - d
                    for i in np.nonzero((depth > 0) & (d > 1e-5) & (sw.along > 0.05))[0]:
                        want = away[i] / d[i] * depth[i] / sw.along[i]
                        if np.linalg.norm(want) > np.linalg.norm(push):
                            push = want
                sw.push = push
                if np.linalg.norm(push) > 0 and not cfg.get("soft"):
                    nq = nq + push
                    nq = base + unit((nq - base)[None])[0] * length
                sw.v = (nq - sw.q) / fixed
                sw.q = nq
            alpha = acc / fixed
            qi = sw.prev_q + (sw.q - sw.prev_q) * alpha
            pts = bend(shape, base, tip_rest, qi, sw.along)
            pts_out[f] = PA + pts @ RA.T
            shape_out[f] = PA + shape @ RA.T
        results[sw.group] = (pts_out, shape_out, sw)
    # Short chains with the anchor solver, without the swing groups and the coat's backpack.
    solver = AnchorSolver(rec, skel, dict(base_design))
    keep = [i for i, j in enumerate(solver.joints) if j["group"] in design["short"]]
    solver.param["k"][[i for i, j in enumerate(solver.joints) if j["group"] not in design["short"]]] = 0
    solver.collide[[i for i, j in enumerate(solver.joints) if j["group"] not in design["short"]]] = False
    solver.caps = [c for c in solver.caps if c[0] != "backpack"]
    _, _, tails = lab.rest_pose(rec, solver.joints)
    solver.tie_rest = {(a, b): float(np.linalg.norm(tails[solver.joints[a]["name"]][0] - tails[solver.joints[b]["name"]][0])) for a, b in solver.ties}
    short = solver.run()
    return results, solver, short, caps_all


def bend(shape, base, tip_rest, tip, along):
    """The shape's points, each turned about the base by its share of the turn from the rest tip to the tip."""
    a, b = unit((tip_rest - base)[None])[0], unit((tip - base)[None])[0]
    axis = np.cross(a, b)
    s = np.linalg.norm(axis)
    angle = np.arctan2(s, a @ b)
    if s < 1e-9:
        return shape.copy()
    axis = axis / s
    out = np.empty_like(shape)
    for i, p in enumerate(shape):
        out[i] = base + axis_angle_matrix(axis * angle * along[i]) @ (p - base)
    return out


def report(rec, results, solver, short, caps_all):
    F = len(rec["dt"])
    print("group    jitter mm p50/p99/max   from shape deg p50/p95/max   inside body mm p95/max")
    for g, (pts, shape, sw) in results.items():
        dev = pts - shape
        e = dev[1:-1] - (dev[:-2] + dev[2:]) / 2
        jit = np.linalg.norm(e, axis=2) * 1000
        base = pts[:, :1] * 0
        ang = np.degrees(np.arccos(np.clip(np.einsum("fni,fni->fn", unit(pts - pts[:, :1]), unit(shape - shape[:, :1]))[:, 1:], -1, 1))).max(1)
        depth = np.zeros(F)
        for i in range(pts.shape[1]):
            if sw.along[i] <= 0.05:
                continue
            for nm, ca, cb, r in caps_all:
                if nm in sw.cfg["capsules"]:
                    depth = np.maximum(depth, r - lab.segment_distance(pts[:, i], ca, cb))
        print(f"{g:8s} {np.percentile(jit, 50):6.2f} {np.percentile(jit, 99):6.2f} {jit.max():7.1f}     "
              f"{np.percentile(ang, 50):5.1f} {np.percentile(ang, 95):5.1f} {ang.max():5.1f}        "
              f"{np.percentile(depth, 95) * 1000:6.1f} {depth.max() * 1000:6.1f}")
    J = solver.joints
    dev = short["tail"] - short["rest"]
    e = dev[1:-1] - (dev[:-2] + dev[2:]) / 2
    jitter = np.linalg.norm(e, axis=2) * 1000
    for g in ("Hair", "Ears", "Breasts", "Coat"):
        cols = [i for i, j in enumerate(J) if j["group"] == g]
        jit = jitter[:, cols]
        ang = short["angle"][:, cols].max(1)
        depth = np.zeros(F)
        if g in ("Hair", "Coat"):
            for i in cols:
                a = J[i]["anchor"]
                world = rec["pos"][a] + np.einsum("fij,fj->fi", rec["rot"][a], short["tail"][:, i])
                for nm, ca, cb, r in solver.caps:
                    depth = np.maximum(depth, r - lab.segment_distance(world, ca, cb))
        print(f"{g:8s} {np.percentile(jit, 50):6.2f} {np.percentile(jit, 99):6.2f} {jit.max():7.1f}     "
              f"{np.percentile(ang, 50):5.1f} {np.percentile(ang, 95):5.1f} {ang.max():5.1f}        "
              f"{np.percentile(depth, 95) * 1000:6.1f} {depth.max() * 1000:6.1f}")


def main():
    rec = lab.read_record(sys.argv[1])
    skel = lab.read_skeleton(sys.argv[2])
    name = sys.argv[3] if len(sys.argv) > 3 else "v4"
    start = int(sys.argv[5]) if len(sys.argv) > 5 else 0
    frames = int(sys.argv[4]) if len(sys.argv) > 4 else len(rec["dt"]) - start
    sl = slice(start, start + frames)
    for key in ("dt", "root_p", "root_q", "backpack"):
        rec[key] = rec[key][sl]
    for key in ("pos", "rot"):
        rec[key] = {k: v[sl] for k, v in rec[key].items()}
    results, solver, short, caps = run(rec, skel, DESIGNS[name])
    print(f"design {name}, frames {start}..{start + frames}")
    report(rec, results, solver, short, caps)


if __name__ == "__main__":
    main()
