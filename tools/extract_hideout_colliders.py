"""Extracts the meshes of the hideout's mesh colliders, which the built game will not let a script read.

Usage (UnityPy 1.25, numpy):
  extract_hideout_colliders.py <EscapeFromTarkov_Data> <output hideout_colliders.bin>

The navmesh is built in game from the colliders the player walks against, but most of them are mesh colliders
without Read/Write, which the navmesh builder skips. The mod puts a readable copy from this file in place of each,
found by mesh name and vertex count, with the bounds telling apart meshes that share both. Every enabled,
non-trigger mesh collider of the scene level161 is taken, on every area level, so upgrades need no new extraction.
Positions stay in the mesh's own space, as the game has them.

File format "PLCC" version 1, little endian:
  int mesh count; per mesh: string name, int vertex count, float3 bounds centre, float3 bounds extents,
  vertex count x float3, int index count, index count x int. A string is an int byte length and UTF-8 bytes.
"""
import json
import os
import struct
import sys

import numpy as np
import UnityPy
from UnityPy.helpers import MeshHelper

SCENE = "level161"


def text(value):
    data = value.encode("utf8")
    return struct.pack("<i", len(data)) + data


def main():
    data, out = sys.argv[1], sys.argv[2]
    scene_path = os.path.join(data, SCENE)
    env = UnityPy.load(scene_path)
    externals = [os.path.join(data, e.path) for e in list(env.files.values())[0].externals]
    env = UnityPy.load(scene_path, *[p for p in externals if os.path.exists(p)])
    scene = next(f for name, f in env.files.items() if name.endswith(SCENE))

    seen, meshes, failed = set(), [], 0
    for obj in scene.objects.values():
        if obj.type.name != "MeshCollider":
            continue
        tree = obj.read_typetree()
        if not tree.get("m_Enabled", 1) or tree.get("m_IsTrigger", 0):
            continue
        pointer = tree["m_Mesh"]
        if pointer["m_PathID"] == 0:
            continue
        key = (pointer["m_FileID"], pointer["m_PathID"])
        if key in seen:
            continue
        seen.add(key)
        try:
            mesh = obj.read().m_Mesh.read()
            handler = MeshHelper.MeshHandler(mesh)
            handler.process()
            vertices = np.array(handler.m_Vertices, dtype=np.float32).reshape(-1, 3)
            indices = np.array([i for sub in handler.get_triangles() for tri in sub for i in tri], dtype=np.int32)
        except Exception as error:
            failed += 1
            print("@@ skipped", key, error)
            continue
        low, high = vertices.min(0), vertices.max(0)
        meshes.append((mesh.m_Name, vertices, indices, (low + high) / 2, (high - low) / 2))

    with open(out, "wb") as f:
        f.write(b"PLCC" + struct.pack("<ii", 1, len(meshes)))
        for name, vertices, indices, centre, extents in meshes:
            f.write(text(name) + struct.pack("<i", len(vertices)))
            f.write(struct.pack("<6f", *centre.tolist(), *extents.tolist()))
            f.write(vertices.astype("<f4").tobytes())
            f.write(struct.pack("<i", len(indices)) + indices.astype("<i4").tobytes())
    print("@@" + json.dumps({"meshes": len(meshes), "failed": failed, "triangles": int(sum(len(m[2]) for m in meshes) // 3),
                             "bytes": os.path.getsize(out)}))


if __name__ == "__main__":
    main()
