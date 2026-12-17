"""Reads the user's backpacks from the backpack scene into the files the mod shows on her.

  blender -b assets_private/backpack_fit_all.blend --python tools/read_backpack_fit.py -- <backpack folder> <out folder> [--check]
Every object with a "mesh" property is a backpack. Each is taken as placed in the world (the object may have been
moved), without the armature. Only backpacks that differ from the game's by over 1 mm get a file. Each game vertex gets
the position of the vertex it was welded to, carried back to the backpack's bind pose, and its normal turned as the
surface there turned. With --check nothing is written.
File: "PBFT", int 1, string mesh name, int count, count x 3 floats position, count x 3 floats normal (game space).
A mesh the game keeps unreadable (mod backpacks, WTT) cannot be changed in place, so its file is version 2 and carries the
whole mesh after the normals: count x 2 floats uv, int 1 or 0 and count x 2 floats second uv, count x 4 ints bone index and
count x 4 floats bone weight (heaviest first), int bind pose count and 16 floats each (row by row), int submesh count and
for each an int index count and its indices.
"""
import json
import os
import struct
import sys

import bpy
import numpy as np


def vertex_normals(positions, faces):
    normals = np.zeros_like(positions)
    a, b, c = positions[faces[:, 0]], positions[faces[:, 1]], positions[faces[:, 2]]
    face = np.cross(b - a, c - a)  # its length weights by area
    for i in range(3):
        np.add.at(normals, faces[:, i], face)
    return normals / np.maximum(np.linalg.norm(normals, axis=1, keepdims=True), 1e-12)


def turn(a, b):
    """Rotation taking unit a to unit b (Rodrigues)."""
    v = np.cross(a, b)
    c = float(np.dot(a, b))
    if c < -0.9999:
        return -np.eye(3)
    k = np.array([[0, -v[2], v[1]], [v[2], 0, -v[0]], [-v[1], v[0], 0]])
    return np.eye(3) + k + k @ k / (1 + c)


def read(obj, folder):
    name = obj["mesh"]
    pack = json.load(open(os.path.join(folder, name + ".json"), encoding="utf8"))
    m = json.load(open(os.path.join(folder, name + "_map.json"), encoding="utf8"))
    for md in obj.modifiers:
        if md.type == "ARMATURE":
            md.show_viewport = False
    mesh = obj.evaluated_get(bpy.context.evaluated_depsgraph_get()).to_mesh()
    if len(mesh.vertices) != m["vertices"]:
        raise SystemExit(f"{obj.name} has {len(mesh.vertices)} vertices, {m['vertices']} expected: they cannot be matched")
    world = np.array(obj.matrix_world)
    placed = np.array([v.co for v in mesh.vertices]) @ world[:3, :3].T + world[:3, 3]
    obj.to_mesh_clear()
    faces = []
    for polygon in obj.data.polygons:  # the user may have joined triangles: split each face as a fan
        corners = polygon.vertices[:]
        faces += [(corners[0], corners[k], corners[k + 1]) for k in range(1, len(corners) - 1)]
    faces = np.array(faces)
    before = vertex_normals(np.array(m["shown"]), faces)
    after = vertex_normals(placed, faces)

    to_welded = np.array(m["to_welded"])
    shown = placed[to_welded].copy()
    shown[:, 0] *= -1  # back to the game's space
    indices, weights = np.array(pack["bone_indices"]), np.array(pack["bone_weights"])
    to_rest = np.array(m["to_rest"])
    skin = (to_rest[indices] * weights[..., None, None]).sum(1)
    inverse = np.linalg.inv(skin)
    positions = np.einsum("nij,nj->ni", inverse, np.c_[shown, np.ones(len(shown))])[:, :3]
    moved = np.linalg.norm(positions - np.array(pack["vertices"]), axis=1)

    mirror = np.diag([-1.0, 1.0, 1.0])
    normals = []
    for i, n in enumerate(np.array(pack["normals"])):
        w = to_welded[i]
        rotation = mirror @ turn(before[w], after[w]) @ mirror
        turned = inverse[i][:3, :3] @ rotation @ skin[i][:3, :3] @ n
        normals.append(turned / max(np.linalg.norm(turned), 1e-12))
    return name, positions, normals, moved


def write_mesh(f, pack):
    """The rest of an unreadable mesh, as extract_backpack.py read it from the bundle."""
    count = len(pack["vertices"])
    f.write(np.asarray(pack["uvs"], "<f4").reshape(count, 2).tobytes())
    second = pack.get("uvs1")
    f.write(struct.pack("<i", 1 if second else 0))
    if second:
        f.write(np.asarray(second, "<f4").reshape(count, 2).tobytes())
    indices = np.asarray(pack["bone_indices"], int).reshape(count, 4)
    weights = np.asarray(pack["bone_weights"], float).reshape(count, 4)
    order = np.argsort(-weights, axis=1, kind="stable")
    f.write(np.take_along_axis(indices, order, 1).astype("<i4").tobytes())
    f.write(np.take_along_axis(weights, order, 1).astype("<f4").tobytes())
    f.write(struct.pack("<i", len(pack["bindposes"])))
    f.write(np.asarray(pack["bindposes"], "<f4").reshape(-1, 16).tobytes())
    triangles = np.asarray(pack["triangles"], "<i4").reshape(-1, 3)
    sizes = pack.get("submeshes") or [len(triangles)]
    if sum(sizes) != len(triangles):
        raise SystemExit(f"{pack['mesh']}: submeshes hold {sum(sizes)} triangles, the mesh {len(triangles)}")
    f.write(struct.pack("<i", len(sizes)))
    start = 0
    for size in sizes:
        f.write(struct.pack("<i", size * 3))
        f.write(triangles[start:start + size].tobytes())
        start += size


def main():
    args = sys.argv[sys.argv.index("--") + 1:]
    folder, out = args[:2]
    check = "--check" in args
    report = []
    for obj in bpy.data.objects:
        if "mesh" not in obj:
            continue
        name, positions, normals, moved = read(obj, folder)
        changed = bool((moved > 0.001).any())
        report.append({"object": obj.name, "mesh": name, "changed": changed, "max_cm": round(float(moved.max()) * 100, 2)})
        path = os.path.join(out, name + ".fit")
        if check:
            continue
        if not changed:
            if os.path.exists(path):
                os.remove(path)  # back as the game made it
            continue
        pack = json.load(open(os.path.join(folder, name + ".json"), encoding="utf8"))
        whole = not pack.get("readable", True)
        with open(path, "wb") as f:
            data = name.encode("utf8")
            f.write(b"PBFT" + struct.pack("<ii", 2 if whole else 1, len(data)) + data + struct.pack("<i", len(positions)))
            f.write(np.asarray(positions, "<f4").tobytes())
            f.write(np.asarray(normals, "<f4").tobytes())
            if whole:
                write_mesh(f, pack)
    print("@@", json.dumps([r for r in report if r["changed"]], ensure_ascii=False))
    print("@@", json.dumps({"backpacks": len(report), "changed": sum(r["changed"] for r in report), "written": not check}))


main()
