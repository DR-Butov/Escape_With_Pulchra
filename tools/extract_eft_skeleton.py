"""Extracts the EFT character's bone paths, bind poses and reference meshes from the user's own game files.

Output stays in assets_private (gitignored) and is never shipped.
Usage: extract_eft_skeleton.py <output.json> <bundle> [<bundle> ...]
"""
import json
import sys

import UnityPy


def matrix_rows(m):
    return [[m.e00, m.e01, m.e02, m.e03], [m.e10, m.e11, m.e12, m.e13],
            [m.e20, m.e21, m.e22, m.e23], [m.e30, m.e31, m.e32, m.e33]]


def extract(path):
    env = UnityPy.load(path)
    renderers = {}
    for obj in env.objects:
        if obj.type.name == "SkinnedMeshRenderer":
            renderers[obj.path_id] = obj

    skins = []
    for obj in env.objects:
        if obj.type.name != "MonoBehaviour":
            continue
        try:
            tree = obj.read_typetree()
        except Exception:
            continue
        if "_bonePaths" not in tree:
            continue
        renderer_ref = tree.get("_skinnedMeshRenderer", {})
        renderer_obj = renderers.get(renderer_ref.get("m_PathID"))
        if renderer_obj is None:
            continue
        renderer = renderer_obj.read()
        mesh = renderer.m_Mesh.read()
        bind = [matrix_rows(m) for m in mesh.m_BindPose]
        go = renderer.m_GameObject.read()
        vertices = []
        try:
            raw = mesh.export()
            for line in raw.splitlines():
                if line.startswith("v "):
                    vertices.append([float(x) for x in line.split()[1:4]])
        except Exception as error:
            print(f"  no vertices for {mesh.m_Name}: {error}")
        skins.append({
            "object": go.m_Name,
            "mesh": mesh.m_Name,
            "root": tree.get("_rootBonePath"),
            "bones": tree["_bonePaths"],
            "bindposes": bind,
            "vertices_obj_space": vertices,
        })
    return skins


def main():
    output, bundles = sys.argv[1], sys.argv[2:]
    result = {}
    for bundle in bundles:
        name = bundle.replace("\\", "/").split("/")[-1]
        skins = extract(bundle)
        result[name] = skins
        for skin in skins:
            print(f"{name}: {skin['object']} mesh={skin['mesh']} bones={len(skin['bones'])} "
                  f"bind={len(skin['bindposes'])} verts={len(skin['vertices_obj_space'])} root={skin['root']}")
            print(f"   e.g. {skin['bones'][:3]}")
    with open(output, "w", encoding="utf8") as file:
        json.dump(result, file)
    print("written", output)


if __name__ == "__main__":
    main()
