"""The tail alone (0.43.0 tries): its real thickness per link, idle sway, and a push of the drawn links out of her legs.

  python sim_tail.py <motion.bin> <pulchra.mesh> [design] [frames] [start]

Depth inside her body is measured with each link's real thickness, so it shows fur through a leg, not just the bone.
"""
import os
import sys

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import numpy as np  # noqa: E402
import lab  # noqa: E402
from sim import unit  # noqa: E402
from sim_anchor import axis_angle_matrix, log_rotation  # noqa: E402
from sim_v4 import Swing, bend, SWING  # noqa: E402

# Median distance of each link's vertices from its bone (tail_radius.py), in metres; the tip link has none of its own.
MESH_RADIUS = [0.054, 0.028, 0.053, 0.035, 0.052, 0.051, 0.055, 0.063, 0.075, 0.079, 0.088, 0.092, 0.105, 0.108,
               0.115, 0.113, 0.104, 0.088, 0.070, 0.101, 0.090]
FUR = 0.8   # fur gives a little: the share of that thickness kept out of a leg
LEGS = ("left thigh", "right thigh", "left calf", "right calf", "hips")

BASE = dict(SWING["Tail"], soft=150.0, c=8)
DESIGNS = {
    "v5": dict(BASE, radii=None, sway=0.0, kinematic=False),
    "thick": dict(BASE, radii=FUR, sway=0.0, kinematic=False),
    "thick-kin": dict(BASE, radii=FUR, sway=0.0, kinematic=True),
    "thick-kin-sway": dict(BASE, radii=FUR, sway=18.0, kinematic=True),
}
for lift in (15, 25, 35):
    DESIGNS[f"lift{lift}"] = dict(BASE, radii=FUR, sway=18.0, kinematic=True, lift=lift)
    DESIGNS[f"lift{lift}-smooth"] = dict(BASE, radii=FUR, sway=18.0, kinematic=True, lift=lift, smooth=0.05)
    DESIGNS[f"lift{lift}-smooth2"] = dict(BASE, radii=FUR, sway=18.0, kinematic=True, lift=lift, smooth=0.1)
    DESIGNS[f"lift{lift}-dyn"] = dict(BASE, radii=FUR, sway=18.0, kinematic=False, lift=lift)
FIXED = 1 / 90
TAU = 0.12


class Sway:
    """Now and then a few seconds of swaying, and a faint slow sway always."""

    def __init__(self, amplitude, seed=1):
        self.rng = np.random.default_rng(seed)
        self.amplitude = amplitude
        self.time = 0.0
        self.next_at = self.rng.uniform(2, 6)
        self.start = self.length = self.freq = self.size = 0.0

    def angle(self, dt):
        self.time += dt
        if self.amplitude <= 0:
            return 0.0
        t = self.time
        if self.length == 0.0 and t >= self.next_at:
            self.start, self.length = t, self.rng.uniform(2.5, 5.0)
            self.freq, self.size = self.rng.uniform(0.6, 1.0), self.amplitude * self.rng.uniform(0.7, 1.2)
        out = np.radians(3.0) * np.sin(2 * np.pi * 0.23 * t)
        if self.length > 0:
            u = (t - self.start) / self.length
            if u >= 1:
                self.length = 0.0
                self.next_at = t + self.rng.uniform(4, 10)
            else:
                out += np.radians(self.size) * np.sin(np.pi * u) ** 2 * np.sin(2 * np.pi * self.freq * (t - self.start))
        return out


def out_of(point, caps, radius):
    for nm, ca, cb, r in caps:
        ab = cb - ca
        t = np.clip((point - ca) @ ab / max(ab @ ab, 1e-9), 0, 1)
        near = ca + t * ab
        away = point - near
        d = np.linalg.norm(away)
        if 1e-5 < d < r + radius:
            point = near + away / d * (r + radius)
    return point


def run(rec, skel, cfg):
    joints = lab.chains(skel)
    caps = [c for c in lab.capsules(rec) if c[0] in LEGS]
    sw = Swing(rec, skel, joints, "Tail", dict(cfg, capsules=LEGS), caps)
    n = len(sw.chain)
    radii = np.full(n, cfg["r"]) if cfg["radii"] is None else np.array(MESH_RADIUS[:n]) * cfg["radii"]
    sway = Sway(cfg["sway"])
    F = len(rec["dt"])
    out = np.zeros((F, n, 3))
    heads = np.zeros((F, n, 3))
    shape_out = np.zeros((F, n, 3))
    sp = sR = None
    acc = 0.0
    q = prev_q = v = push = None
    lengths = None
    for f in range(F):
        dt = rec["dt"][f]
        reset = f == 0 or np.linalg.norm(rec["root_p"][f] - rec["root_p"][f - 1]) > 1.0
        PA, RA = rec["pos"][sw.anchor][f], rec["rot"][sw.anchor][f]
        shape, base = sw.shape(f)
        if cfg.get("lift"):
            # Held a little back from her legs: turned about the base, towards behind her.
            a = shape[-1] - base
            fwd = sR.T @ np.array([0, 0, 1.0]) if sR is not None else RA.T @ np.array([0, 0, 1.0])
            axis = unit(np.cross(a, fwd)[None])[0]
            turn = axis_angle_matrix(axis * -np.radians(cfg["lift"]))
            shape = base + (shape - base) @ turn.T
        if lengths is None:
            pts0 = np.vstack([base[None], shape])
            lengths = np.linalg.norm(np.diff(pts0, axis=0), axis=1)
        caps_local = [(nm, (ca[f] - PA) @ RA, (cb[f] - PA) @ RA, r) for nm, ca, cb, r in caps]
        tip_shape = shape[-1]
        length = np.linalg.norm(tip_shape - base)
        if reset or q is None:
            sp, sR = PA.copy(), RA.copy()
            q = prev_q = tip_shape.copy()
            v = np.zeros(3)
            push = np.zeros(3)
            acc = 0.0
        else:
            blend = 1 - np.exp(-dt / TAU)
            nR = sR @ axis_angle_matrix(log_rotation(sR.T @ RA) * blend)
            np_ = sp + (PA - sp) * blend
            M, t = nR.T @ sR, nR.T @ (sp - np_)
            s = cfg["inertia"]
            q = q + ((M @ q + t) - q) * s
            prev_q = prev_q + ((M @ prev_q + t) - prev_q) * s
            v = v + (M @ v - v) * s
            sp, sR = np_, nR
        # The sway turns the target about her front-back axis, seen in the pelvis.
        forward = sR.T @ np.array([0, 0, 1.0])
        target = base + axis_angle_matrix(unit(forward[None])[0] * sway.angle(dt)) @ (tip_shape - base)
        acc = min(acc + dt, FIXED * 4)
        steps = int(acc // FIXED)
        acc -= steps * FIXED
        for _ in range(steps):
            prev_q = q.copy()
            force = cfg["k"] * (target - q) + cfg["g"] * (sR.T @ np.array([0, -1.0, 0])) + cfg["soft"] * push
            v = v * np.exp(-cfg["c"] * FIXED) + force * FIXED
            nq = base + unit((q + v * FIXED - base)[None])[0] * length
            rd, nd = unit((tip_shape - base)[None])[0], unit((nq - base)[None])[0]
            ang = np.arccos(np.clip(rd @ nd, -1, 1))
            lim = np.radians(cfg["limit"])
            if ang > lim:
                axis = unit(np.cross(rd, nd)[None])[0]
                nq = base + (rd * np.cos(lim) + np.cross(axis, rd) * np.sin(lim)) * length
            pts = bend(shape, base, tip_shape, nq, sw.along)
            push = np.zeros(3)
            for i in range(n):
                if sw.along[i] <= 0.05:
                    continue
                moved = out_of(pts[i], caps_local, radii[i])
                want = (moved - pts[i]) / sw.along[i]
                if np.linalg.norm(want) > np.linalg.norm(push):
                    push = want
            v = (nq - q) / FIXED
            q = nq
        qi = prev_q + (q - prev_q) * (acc / FIXED)
        pts = bend(shape, base, tip_shape, qi, sw.along)
        if cfg["kinematic"]:
            # Follow the leader: each link's end out of her legs, then back to its length from the link before.
            previous = base
            if f == 0 or reset:
                corr = np.zeros((n, 3))
            k = 1 - np.exp(-dt / cfg["smooth"]) if cfg.get("smooth") else 1.0
            for i in range(n):
                wanted = (out_of(pts[i], caps_local, radii[i]) - pts[i]) if sw.along[i] > 0.05 else np.zeros(3)
                corr[i] = corr[i] + (wanted - corr[i]) * k
                p = pts[i] + corr[i]
                p = previous + unit((p - previous)[None])[0] * lengths[i]
                pts[i] = p
                previous = p
        hd = np.vstack([base[None], pts[:-1]])
        out[f] = PA + pts @ RA.T
        heads[f] = PA + hd @ RA.T
        shape_out[f] = PA + shape @ RA.T
    return out, heads, shape_out, radii, caps, sw


def main():
    rec = lab.read_record(sys.argv[1])
    skel = lab.read_skeleton(sys.argv[2])
    name = sys.argv[3] if len(sys.argv) > 3 else "thick-kin-sway"
    start = int(sys.argv[5]) if len(sys.argv) > 5 else 0
    frames = int(sys.argv[4]) if len(sys.argv) > 4 else len(rec["dt"]) - start
    sl = slice(start, start + frames)
    for key in ("dt", "root_p", "root_q", "backpack"):
        rec[key] = rec[key][sl]
    for key in ("pos", "rot"):
        rec[key] = {k: v[sl] for k, v in rec[key].items()}
    pts, heads, shape, radii, caps, sw = run(rec, skel, DESIGNS[name])
    dev = pts - shape
    e = dev[1:-1] - (dev[:-2] + dev[2:]) / 2
    jit = np.linalg.norm(e, axis=2) * 1000
    ang = np.degrees(np.arccos(np.clip(np.einsum("fni,fni->fn", unit(pts[:, -1:] - heads[:, :1]), unit(shape[:, -1:] - heads[:, :1])), -1, 1)))[:, 0]
    real = np.array(MESH_RADIUS[:pts.shape[1]]) * FUR
    depth = np.zeros(len(rec["dt"]))
    for i in range(pts.shape[1]):
        if sw.along[i] <= 0.05:
            continue
        for nm, ca, cb, r in caps:
            # Along the link, not just its end: three points.
            for s in (0.0, 0.5, 1.0):
                p = heads[:, i] + (pts[:, i] - heads[:, i]) * s
                depth = np.maximum(depth, r + real[i] - lab.segment_distance(p, ca, cb))
    print(f"tail {name}, frames {start}..{start + frames}: jitter p50/p99/max {np.percentile(jit, 50):.2f} / {np.percentile(jit, 99):.2f} / {jit.max():.1f} mm; "
          f"swing p50/p95/max {np.percentile(ang, 50):.1f} / {np.percentile(ang, 95):.1f} / {ang.max():.1f} deg; "
          f"fur inside a leg in {np.mean(depth > 0.005) * 100:.1f}% of frames, p95/max {np.percentile(depth, 95) * 1000:.0f} / {depth.max() * 1000:.0f} mm")


if __name__ == "__main__":
    main()
