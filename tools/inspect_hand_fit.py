"""Draws the exported hand at rest over the EFT hand and prints real finger extents. No game or render needed.

Usage: inspect_hand_fit.py <pulchra.mesh> <eft_skeleton.json> <output.png>
"""
import json
import struct
import sys

import matplotlib
import numpy as np

matplotlib.use("Agg")
import matplotlib.pyplot as plt


def read_mesh(path):
    with open(path, "rb") as f:
        assert f.read(4) == b"PLCH"
        version, vertex_count, bone_count = struct.unpack("<iii", f.read(12))

        def read_string():
            length = struct.unpack("<i", f.read(4))[0]
            return f.read(length).decode("utf8")

        bones = []
        for _ in range(bone_count):
            name = read_string()
            bind = np.array(struct.unpack("<16f", f.read(64))).reshape(4, 4)
            bones.append((name.split("/")[-1].replace("Base Human", ""), bind))
        for _ in range(struct.unpack("<i", f.read(4))[0]):
            read_string()
            f.read(4)
        if version >= 5:  # joint offsets
            for _ in range(struct.unpack("<i", f.read(4))[0]):
                read_string()
                f.read(12)
        positions = np.frombuffer(f.read(12 * vertex_count), "<f4").reshape(-1, 3)
        f.read(12 * vertex_count + 8 * vertex_count)
        raw = np.frombuffer(f.read(32 * vertex_count), dtype=np.dtype([("i", "<4i4"), ("w", "<4f4")]))
    return bones, positions, raw["i"], raw["w"]


def main():
    mesh_path, skeleton_path, output = sys.argv[1:4]
    bones, positions, indices, weights = read_mesh(mesh_path)
    rest = {name: np.linalg.inv(bind)[:3, 3] for name, bind in bones}
    names = [name for name, _ in bones]
    dominant = np.array([names[i[np.argmax(w)]] for i, w in zip(indices, weights)])

    side = "L"
    palm = rest[side + "Palm"]
    print("rest palm", np.round(palm, 3))
    for digit in range(1, 6):
        mask = np.array([d.startswith(f"{side}Digit{digit}") for d in dominant])
        base = rest[f"{side}Digit{digit}1"]
        if not mask.any():
            continue
        extent = float(np.linalg.norm(positions[mask] - base, axis=1).max())
        reach = float(np.linalg.norm(positions[mask] - palm, axis=1).max())
        chain = [rest.get(f"{side}Digit{digit}{i}") for i in (1, 2, 3)]
        bone_length = sum(float(np.linalg.norm(chain[i + 1] - chain[i])) for i in range(2))
        print(f"digit {digit}: vertices {mask.sum():5d}  mesh from base {extent:.3f} m  from wrist {reach:.3f} m  bones 1-3 {bone_length:.3f} m")
    hand_mask = np.array([d == side + "Palm" or d.startswith(side + "Digit") for d in dominant])
    print("palm-weighted farthest from wrist", round(float(np.linalg.norm(positions[dominant == side + "Palm"] - palm, axis=1).max()), 3))

    data = json.load(open(skeleton_path, encoding="utf8"))
    body = next(s for s in data["tshirt_bear_turtleneck.bundle"] if "lod0" in s["object"].lower())
    hands = data["usec_hands_skin.bundle"][0]
    eft = np.array(hands["vertices_obj_space"])
    # UnityPy's OBJ export negates X, so flip it back into the raw space of the bind poses.
    eft[:, 0] = -eft[:, 0]
    eft_palm = np.linalg.inv(np.array(hands["bindposes"][hands["bones"].index(next(b for b in hands["bones"] if b.endswith("LPalm")))]))[:3, 3]
    eft_near = eft[np.linalg.norm(eft - eft_palm, axis=1) < 0.25]
    print("EFT hand farthest from wrist", round(float(np.linalg.norm(eft_near - eft_palm, axis=1).max()), 3), "vertices", len(eft_near))

    hers = positions[hand_mask] - palm
    other = eft_near - eft_palm
    figure, axes = plt.subplots(1, 3, figsize=(15, 5))
    for axis, (a, b, title) in zip(axes, ((0, 1, "top"), (1, 2, "side"), (0, 2, "front"))):
        axis.scatter(other[:, a], other[:, b], s=0.4, c="tab:blue", label="EFT hand")
        axis.scatter(hers[:, a], hers[:, b], s=0.6, c="tab:red", label="Pulchra")
        for digit in range(1, 6):
            joints = [rest[f"{side}Digit{digit}{i}"] - palm for i in (1, 2, 3)]
            axis.plot([0] + [j[a] for j in joints], [0] + [j[b] for j in joints], "k-", linewidth=0.8)
        axis.set_title(title)
        axis.set_aspect("equal")
        axis.legend(markerscale=8)
    figure.savefig(output, dpi=110)
    print("written", output)


if __name__ == "__main__":
    main()
