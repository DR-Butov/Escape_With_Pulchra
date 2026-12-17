"""How deep the rest pose's chain points sit inside each body capsule, over a recorded raid.

  python rest_conflicts.py <motion.bin> <pulchra.mesh>
"""
import os
import sys

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import numpy as np  # noqa: E402
import lab  # noqa: E402

RADIUS = {"Tail": 0.02, "Ears": 0.01, "Hair": 0.015, "Braid": 0.04, "Coat": 0.015, "Breasts": 0.0}


def main():
    rec = lab.read_record(sys.argv[1])
    skel = lab.read_skeleton(sys.argv[2])
    joints = lab.chains(skel)
    dt = rec["dt"]
    print(f"{len(dt)} frames, {dt.sum():.0f} s, backpack in {rec['backpack'].mean() * 100:.0f}% of frames, "
          f"dt median {np.median(dt) * 1000:.1f} ms, max {dt.max() * 1000:.0f} ms")
    speed = np.linalg.norm(np.diff(rec["root_p"], axis=0), axis=1) / np.maximum(dt[1:], 1e-4)
    print(f"root speed: median {np.median(speed):.2f}, p95 {np.percentile(speed, 95):.2f}, max {speed.max():.2f} m/s")
    _, _, tails = lab.rest_pose(rec, joints)
    print("group / capsule: frames with a rest point inside, depth p50 / p95 / max in mm, deepest joint")
    for g, _ in lab.GROUPS:
        js = [j for j in joints if j["group"] == g and not (g == "Tail" and j["start"])]
        for name, a, b, r in lab.capsules(rec):
            depth = np.stack([r + RADIUS[g] - lab.segment_distance(tails[j["name"]], a, b) for j in js], 1)
            worst = depth.max(1)
            hit = worst > 0.002
            if hit.mean() > 0.01:
                print(f"  {g:7s} {name:16s} {hit.mean() * 100:5.1f}%  {np.percentile(worst[hit], 50) * 1000:5.1f} / "
                      f"{np.percentile(worst[hit], 95) * 1000:5.1f} / {worst.max() * 1000:5.1f}  {js[int(np.argmax(depth.max(0)))]['name']}")


main()
