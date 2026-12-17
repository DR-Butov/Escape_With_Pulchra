"""Extracts one object of the hideout scene with its UVs and colour map, for a prop the user copied from the hideout.

Usage (UnityPy 1.25, numpy, Pillow):
  extract_hideout_object.py <EscapeFromTarkov_Data> <unity path> <output folder>

<unity path> is the object's "unity_path" in hideout_anim.blend, e.g.
19_booze_generator/level1/highlight_transform/shelves_3 (3)/shelves. tools/extract_hideout.py keeps only positions
and triangles, so a copied piece of the hideout is grey and has no UVs; this writes <name>.npz (vertices and uvs in
the mesh's own Unity space, triangles, the material name) and <material>_D.png (the material's _MainTex) beside it.
tools/texture_hideout_props.py puts them on the copies in the scene.
"""
import json
import os
import re
import sys

import numpy as np
import UnityPy
from UnityPy.helpers import MeshHelper

SCENE = "level161"


def main():
    data, wanted, out = sys.argv[1], sys.argv[2], sys.argv[3]
    os.makedirs(out, exist_ok=True)
    scene_path = os.path.join(data, SCENE)
    env = UnityPy.load(scene_path)
    externals = [os.path.join(data, e.path) for e in list(env.files.values())[0].externals]
    env = UnityPy.load(scene_path, *[p for p in externals if os.path.exists(p)])
    scene = next(f for name, f in env.files.items() if name.endswith(SCENE))

    gos, transforms, filters, renderers = {}, {}, {}, {}
    for obj in scene.objects.values():
        kind = obj.type.name
        if kind == "GameObject":
            gos[obj.path_id] = obj.read_typetree()
        elif kind == "Transform":
            transforms[obj.path_id] = obj.read_typetree()
        elif kind == "MeshFilter":
            filters[obj.read_typetree()["m_GameObject"]["m_PathID"]] = obj
        elif kind == "MeshRenderer":
            renderers[obj.read_typetree()["m_GameObject"]["m_PathID"]] = obj

    def path_of(pid):
        chain = []
        while pid in transforms:
            chain.append(gos[transforms[pid]["m_GameObject"]["m_PathID"]]["m_Name"])
            pid = transforms[pid]["m_Father"]["m_PathID"]
        return "/".join(reversed(chain))

    match = next((pid for pid in transforms if path_of(pid) == wanted), None)
    if match is None:
        raise SystemExit(f"@@ no object at {wanted}")
    go = transforms[match]["m_GameObject"]["m_PathID"]
    mesh = filters[go].read().m_Mesh.read()
    handler = MeshHelper.MeshHandler(mesh)
    handler.process()
    tris = np.array([t for sub in handler.get_triangles() for t in sub], dtype=np.int32).reshape(-1, 3)
    verts = np.array(handler.m_Vertices, dtype=np.float32).reshape(-1, 3)
    uvs = np.array(handler.m_UV0, dtype=np.float32).reshape(-1, 2) if handler.m_UV0 else np.zeros((len(verts), 2), np.float32)

    material = renderers[go].read().m_Materials[0].read()
    texture_file = ""
    for name, env_tex in material.m_SavedProperties.m_TexEnvs:
        if name == "_MainTex" and env_tex.m_Texture.path_id != 0:
            texture = env_tex.m_Texture.read()
            texture_file = re.sub(r"[^\w.-]+", "_", material.m_Name) + "_D.png"
            texture.image.save(os.path.join(out, texture_file))
            break
    stem = re.sub(r"[^\w.-]+", "_", wanted.rsplit("/", 1)[-1])
    np.savez_compressed(os.path.join(out, stem + ".npz"), vertices=verts, triangles=tris, uvs=uvs,
                        info=np.array(json.dumps({"path": wanted, "material": material.m_Name, "texture": texture_file})))
    print("@@" + json.dumps({"path": wanted, "vertices": len(verts), "triangles": len(tris), "uvs": bool(handler.m_UV0),
                             "material": material.m_Name, "texture": texture_file}))


if __name__ == "__main__":
    main()
