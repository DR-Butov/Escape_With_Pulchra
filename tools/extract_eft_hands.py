"""Takes the BEAR PMC's hands (hands/bear/bear_hands_skin.bundle, the "Hands" part of a player's body, forearms and
hands) from the user's own game files, posed on the EFT skeleton's rest pose, for tools/make_eft_aim_blend.py.

Usage (UnityPy 1.25, numpy):
  extract_eft_hands.py <EscapeFromTarkov_Data> <eft_aim_clips.json> <output json> [eft_fp_clips.json]

The bundle's SkinnedMeshRenderer holds no bones of its own: EFT's skin component gives them as paths below the
body's skeleton (_bonePaths, "Base HumanPelvis/.../Base HumanLPalm"), in the order of the mesh's bone indices, and
the body binds them at run time. So the mesh is skinned here onto the skeleton's rest pose as eft_aim_clips.json
gives it (rest local transforms below "Skeleton"): v = sum of w_i W_i B_i v, W_i the bone's rest world matrix, B_i the
mesh's bind pose for it. That puts the hands where the skeleton's rest arms are, which is what an armature modifier in
Blender expects. Output, in Unity's space: vertices, triangles, and per vertex up to four (bone name, weight). With
eft_fp_clips.json (tools/extract_eft_fp_clips.py) also fp_vertices: per gun, the hands on its first-person rig's rest
(the rig's root, Base HumanRibcage, at the origin).
"""
import json
import os
import sys

import numpy as np
import UnityPy
from UnityPy.helpers.MeshHelper import MeshHandler

BUNDLE = ("hands", "bear", "bear_hands_skin.bundle")


def matrix(position, rotation, scale=(1, 1, 1)):
    x, y, z, w = rotation
    r = np.array([[1 - 2 * (y * y + z * z), 2 * (x * y - z * w), 2 * (x * z + y * w)],
                  [2 * (x * y + z * w), 1 - 2 * (x * x + z * z), 2 * (y * z - x * w)],
                  [2 * (x * z - y * w), 2 * (y * z + x * w), 1 - 2 * (x * x + y * y)]])
    m = np.eye(4)
    m[:3, :3] = r * np.array(scale)
    m[:3, 3] = position
    return m


def rest_world(bones):
    world = {}
    for b in bones:   # parents first
        local = matrix(b["position"], b["rotation"], b.get("scale", (1, 1, 1)))
        world[b["name"]] = world[b["parent"]] @ local if b["parent"] in world else local
    return world


def skin(world, names, binds, v, weights, indices):
    """The vertices posed on the rest pose world gives, and how far the bind poses stray from it."""
    missing = [n for n in names if n not in world]
    if missing:
        raise SystemExit(f"bones not in the skeleton: {missing}")
    skinning = [world[n] @ binds[i] for i, n in enumerate(names)]
    homogeneous = np.c_[v, np.ones(len(v))]
    posed = np.zeros((len(v), 3))
    for k in range(4):
        for i, m in enumerate(skinning):
            sel = (indices[:, k] == i) & (weights[:, k] > 0)
            posed[sel] += weights[sel, k, None] * (homogeneous[sel] @ m.T)[:, :3]
    # Each bone's bind pose against its rest world: equal when the mesh was bound in that rest pose.
    spread = max(np.abs(skinning[i] - skinning[0]).max() for i in range(len(skinning)))
    return posed, spread


def main():
    data, clips_path, out_path = sys.argv[1:4]
    world = rest_world(json.load(open(clips_path, encoding="utf8"))["bones"])

    path = os.path.join(data, "StreamingAssets", "Windows", "assets", "content", *BUNDLE)
    env = UnityPy.load(path)
    mesh = next(o.read() for o in env.objects if o.type.name == "Mesh")
    component = next(t for t in (o.read_typetree() for o in env.objects if o.type.name == "MonoBehaviour") if "_bonePaths" in t)
    names = [p.split("/")[-1] for p in component["_bonePaths"]]

    handler = MeshHandler(mesh)
    handler.process()
    v = np.array(handler.m_Vertices)[:, :3]
    weights = np.array(handler.m_BoneWeights, dtype=float)
    indices = np.array(handler.m_BoneIndices, dtype=int)
    binds = [np.array([[getattr(bp, f"e{r}{c}") for c in range(4)] for r in range(4)]) for bp in mesh.m_BindPose]
    posed, spread = skin(world, names, binds, v, weights, indices)
    fp, fp_spread = {}, {}
    if len(sys.argv) > 4:
        for kind, rig in json.load(open(sys.argv[4], encoding="utf8"))["rigs"].items():
            fp_posed, fp_spread[kind] = skin(rest_world(rig["bones"]), names, binds, v, weights, indices)
            fp[kind] = fp_posed.round(5).tolist()

    tris = [list(map(int, t)) for sub in handler.get_triangles() for t in sub]
    groups = [[[names[indices[j, k]], round(float(weights[j, k]), 4)] for k in range(4) if weights[j, k] > 0]
              for j in range(len(v))]
    json.dump({"name": mesh.m_Name, "bones": names, "vertices": posed.round(5).tolist(), "triangles": tris,
               "weights": groups, "fp_vertices": fp}, open(out_path, "w", encoding="utf8"))
    print(json.dumps({"mesh": mesh.m_Name, "vertices": len(v), "triangles": len(tris), "bones": len(names),
                      "bind_vs_rest_spread": round(float(spread), 4),
                      "fp_spread": {k: round(float(x), 4) for k, x in fp_spread.items()},
                      "bounds": [posed.min(0).round(3).tolist(), posed.max(0).round(3).tolist()]}))


main()
