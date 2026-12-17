"""Extracts glasses' nearest level of detail and textures from the user's own game files, for the eyewear scene.

Glasses are rigid: the game hangs the whole model on the head bone. Output stays in assets_private (gitignored).
One <key>.json per model (key: the name of its first LOD0 mesh, base variant; colour variants that share it are written
once), and one <key>_<n>.png per material. Points are in the model root's space (Unity's).
Usage (UnityPy 1.25, numpy, Pillow): extract_eyewear.py <output folder> <texture size> <bundle> [<bundle> ...]
"""
import json
import os
import sys

import numpy as np
import UnityPy
from UnityPy.helpers.MeshHelper import MeshHandler


def quat_matrix(q):
    x, y, z, w = q.x, q.y, q.z, q.w
    return np.array([
        [1 - 2 * (y * y + z * z), 2 * (x * y - z * w), 2 * (x * z + y * w)],
        [2 * (x * y + z * w), 1 - 2 * (x * x + z * z), 2 * (y * z - x * w)],
        [2 * (x * z - y * w), 2 * (y * z + x * w), 1 - 2 * (x * x + y * y)]])


def local(transform):
    m = np.eye(4)
    s = transform.m_LocalScale
    m[:3, :3] = quat_matrix(transform.m_LocalRotation) * np.array([s.x, s.y, s.z])
    p = transform.m_LocalPosition
    m[:3, 3] = [p.x, p.y, p.z]
    return m


def walk(transform, matrix, out):
    """Every GameObject under the root with its matrix to the root."""
    go = transform.m_GameObject.read()
    out.append((go, matrix))
    for child in transform.m_Children:
        c = child.read()
        walk(c, matrix @ local(c), out)


def extract(bundle, folder, size):
    env = UnityPy.load(bundle)
    by_id = {o.path_id: o for o in env.objects}
    custom, roots = {}, []
    for o in env.objects:
        if o.type.name == "MonoBehaviour":
            try:
                tree = o.read_typetree()
            except Exception:
                continue
            if "_meshFilter" in tree and "_data" in tree:
                custom[tree["_meshFilter"]["m_PathID"]] = tree["_data"]
        elif o.type.name == "Transform":
            t = o.read()
            if not t.m_Father.path_id:
                roots.append(t)
    if len(roots) != 1:
        return None, f"{len(roots)} root objects"
    nodes = []
    walk(roots[0], np.eye(4), nodes)
    parts = []
    for go, matrix in nodes:
        if "lod0" not in go.m_Name.lower():
            continue
        filt = rend = None
        for comp in go.m_Components:
            kind = comp.type.name
            if kind == "MeshFilter":
                filt = comp
            elif kind == "MeshRenderer":
                rend = comp.read()
        if filt is None or rend is None:
            continue
        data = custom.get(filt.path_id)
        if data and data["Base"]["m_PathID"]:
            mesh = by_id[data["Base"]["m_PathID"]].read()
        else:
            mesh = filt.read().m_Mesh.read()
        parts.append((go.m_Name, mesh, matrix, rend))
    if not parts:
        return None, "no LOD0 mesh"
    key = parts[0][1].m_Name
    if os.path.exists(os.path.join(folder, key + ".json")):
        return key, "same mesh as an earlier bundle"
    out = {"key": key, "bundle": bundle, "root": roots[0].m_GameObject.read().m_Name, "parts": []}
    for number, (name, mesh, matrix, rend) in enumerate(parts):
        handler = MeshHandler(mesh)
        handler.process()
        v = np.array(handler.m_Vertices)[:, :3]
        n = np.array(handler.m_Normals)[:, :3] if handler.m_Normals else np.zeros_like(v)
        uv = np.array(handler.m_UV0)[:, :2] if handler.m_UV0 else np.zeros((len(v), 2))
        v = v @ matrix[:3, :3].T + matrix[:3, 3]
        n = n @ np.linalg.inv(matrix[:3, :3])
        triangles = handler.get_triangles()
        materials = []
        for index, sub in enumerate(triangles):
            image = None
            if index < len(rend.m_Materials) and rend.m_Materials[index].path_id:
                for tex_key, env_texture in rend.m_Materials[index].read().m_SavedProperties.m_TexEnvs:
                    if tex_key == "_MainTex" and env_texture.m_Texture.path_id:
                        try:
                            image = env_texture.m_Texture.read().image.convert("RGBA")
                        except Exception:
                            image = None
            png = ""
            if image is not None:
                if max(image.size) > size:
                    image = image.resize((size, size))
                png = f"{key}_{number}_{index}.png"
                image.save(os.path.join(folder, png))
            materials.append({"texture": png, "triangles": [list(map(int, t)) for t in sub]})
        out["parts"].append({"name": name, "mesh": mesh.m_Name, "vertices": v.tolist(), "normals": n.tolist(),
                             "uvs": uv.tolist(), "materials": materials})
    with open(os.path.join(folder, key + ".json"), "w", encoding="utf8") as file:
        json.dump(out, file)
    return key, f"{len(parts)} parts, {sum(len(p['vertices']) for p in out['parts'])} vertices"


def main():
    folder, size, bundles = sys.argv[1], int(sys.argv[2]), sys.argv[3:]
    os.makedirs(folder, exist_ok=True)
    for bundle in bundles:
        try:
            name, note = extract(bundle, folder, size)
        except Exception as error:
            name, note = None, f"failed: {type(error).__name__}: {error}"
        print(f"@@ {os.path.basename(bundle)}\t{name}\t{note}")


main()
