"""Extracts backpacks' "on the bare body" meshes (LOD0), weights and textures from the user's own game files; and an
armband's default worn mesh the same way.

Output stays in assets_private (gitignored) and is never shipped. One <mesh name>.json and .png per mesh; colour
variants that share a mesh are written once. Prints a line per bundle, and why one is skipped.
Usage (UnityPy 1.25, numpy, Pillow): extract_backpack.py <output folder> <texture size> <bundle> [<bundle> ...]
A bundle whose mesh or textures sit in bundles it depends on (a mod's bundles.json lists them) is given with them
joined by "|": main.bundle|dependency.bundle.
"""
import json
import os
import sys

import numpy as np
import UnityPy
from UnityPy.helpers.MeshHelper import MeshHandler


ARMBAND_MESH = "bondage_bear_Telnik"


def extract(bundle, folder, size):
    paths = bundle.split("|")
    env = UnityPy.load(*paths)
    by_id = {o.path_id: o for o in env.objects}
    # The backpack is the main bundle's; a dependency (an armour's bundle) may hold a skin of its own.
    own = {o.path_id for o in UnityPy.load(paths[0]).objects}
    data = skin = None
    for o in env.objects:
        if o.type.name != "MonoBehaviour" or o.path_id not in own:
            continue
        try:
            tree = o.read_typetree()
        except Exception:
            continue
        if "Data" in tree and isinstance(tree["Data"], dict) and "Body" in tree["Data"] and "Skin" in tree:
            if data is None or o.read().m_GameObject.read().m_Name.lower().endswith("lod0"):
                data, skin = tree["Data"], by_id[tree["Skin"]["m_PathID"]].read_typetree()
    if data is None:
        # An armband: one skin on the left arm, a mesh per jacket (_customizationIdPair) and a default one (_main),
        # which is taken.
        for o in env.objects:
            if o.type.name != "MonoBehaviour" or o.path_id not in own:
                continue
            try:
                tree = o.read_typetree()
            except Exception:
                continue
            if "_customizationIdPair" in tree and tree.get("_main"):
                # _main is the skin (bone paths, a renderer without a mesh); the game gives it the mesh of the jacket
                # worn. Taken: the one for the thinnest sleeve, the BEAR striped vest, nearest her bare arm.
                skin = by_id[tree["_main"][0]["m_PathID"]].read_typetree()
                meshes = [by_id[m["m_PathID"]] for pair in tree["_customizationIdPair"] for m in pair["Meshes"] if m["m_PathID"] in by_id]
                chosen = next((m for m in meshes if m.peek_name() == ARMBAND_MESH), meshes[0] if meshes else None)
                if chosen is not None:
                    data = {"Body": {"m_PathID": chosen.path_id}}
        if data is None or skin is None:
            return None, "no backpack skin with body variants"
    mesh = by_id[data["Body"]["m_PathID"]].read()
    if os.path.exists(os.path.join(folder, mesh.m_Name + ".json")):
        return mesh.m_Name, "same mesh as an earlier bundle"
    handler = MeshHandler(mesh)
    handler.process()
    renderer = by_id[skin["_skinnedMeshRenderer"]["m_PathID"]].read()
    # <mesh>.png for the first material, <mesh>_<n>.png for each further one (one material per submesh).
    for number, pointer in enumerate(renderer.m_Materials):
        image = None
        for key, env_texture in pointer.read().m_SavedProperties.m_TexEnvs:
            if key == "_MainTex" and env_texture.m_Texture.path_id:
                image = env_texture.m_Texture.read().image.convert("RGB")
        if image is not None:
            if max(image.size) > size:
                image = image.resize((size, size))
            image.save(os.path.join(folder, mesh.m_Name + (f"_{number}" if number else "") + ".png"))
    out = {
        "mesh": mesh.m_Name,
        "bundle": bundle,
        "readable": bool(mesh.m_IsReadable),
        "bones": skin["_bonePaths"],
        "bindposes": [[[getattr(m, f"e{r}{c}") for c in range(4)] for r in range(4)] for m in mesh.m_BindPose],
        "vertices": np.array(handler.m_Vertices)[:, :3].tolist(),
        "normals": np.array(handler.m_Normals)[:, :3].tolist(),
        "uvs": np.array(handler.m_UV0)[:, :2].tolist(),
        "bone_indices": np.array(handler.m_BoneIndices).tolist(),
        "bone_weights": np.array(handler.m_BoneWeights, dtype=float).tolist(),
        "triangles": [list(map(int, t)) for sub in handler.get_triangles() for t in sub],
        # Triangles per submesh, in order: a mesh the game cannot read is rebuilt whole in the mod from these.
        "submeshes": [len(sub) for sub in handler.get_triangles()],
    }
    if handler.m_UV1 is not None and len(handler.m_UV1):
        out["uvs1"] = np.array(handler.m_UV1)[:, :2].tolist()
    with open(os.path.join(folder, mesh.m_Name + ".json"), "w", encoding="utf8") as file:
        json.dump(out, file)
    return mesh.m_Name, f"{len(out['vertices'])} vertices, readable {out['readable']}"


def main():
    folder, size, bundles = sys.argv[1], int(sys.argv[2]), sys.argv[3:]
    os.makedirs(folder, exist_ok=True)
    for bundle in bundles:
        try:
            name, note = extract(bundle, folder, size)
        except Exception as error:
            name, note = None, f"failed: {error}"
        print(f"@@ {os.path.basename(bundle.split('|')[0])}\t{name}\t{note}")


main()
