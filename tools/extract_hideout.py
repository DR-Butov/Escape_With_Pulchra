"""Extracts the hideout's visible geometry from the game files for posing her in Blender.

Usage (UnityPy 1.25, numpy):
  extract_hideout.py <EscapeFromTarkov_Data> <output.npz> [area levels as name=level ...]
  extract_hideout.py <EscapeFromTarkov_Data> <output.npz> --only <area=level,level ...>

With --only, nothing but the given levels of the given areas is kept, e.g. --only 10=0,1,2 09=0,1,2 03=1,2,3 for the
levels of the workbench, the rest space and the stash the user does not have (tools/add_hideout_levels.py puts them
into the scene beside the hideout).

The hideout scene is level161 (Assets/Content/Locations/bunker/bunker_2.unity). Every area holds all of its levels as
children named level0, level1 ...; only the level given for each area is kept, default 3. Only the most detailed LOD
of each renderer is kept, and colliders, shadow and ballistic meshes are skipped.
Output stays in Unity space: positions and matrices as the game has them, y up.
"""
import json
import os
import re
import sys

import numpy as np
import UnityPy
from UnityPy.helpers import MeshHelper

SCENE = "level161"
SKIPPED_ROOTS = {"--_HalloweenIllumination", "Decals_Hideout", "BaseOpticCamera(Clone)", "CameraController", "21_christmas_illumination"}
SKIPPED_NAME = re.compile(r"_LOD[1-9]|SHADOW|BALLISTIC|collider|trigger", re.IGNORECASE)
AREA_ROOT = re.compile(r"^(\d\d)_")
LEVEL_NODE = re.compile(r"^level(\d+)$")
# The user's area levels as logged in game on 2026-11-08, by the number that starts each area's root name.
DEFAULT_LEVELS = {"00": 3, "01": 3, "02": 3, "03": 4, "04": 3, "05": 3, "06": 3, "07": 3, "08": 3, "09": 3, "10": 3,
                  "11": 3, "12": 3, "13": 1, "14": 1, "15": 3, "16": 1, "17": 1, "18": 1, "19": 1, "20": 3, "21": 1,
                  "22": 6, "23": 1, "24": 0, "25": 0, "26": 0, "27": 0}


def trs(t):
    p, r, s = t["m_LocalPosition"], t["m_LocalRotation"], t["m_LocalScale"]
    x, y, z, w = r["x"], r["y"], r["z"], r["w"]
    rot = np.array([
        [1 - 2 * (y * y + z * z), 2 * (x * y - z * w), 2 * (x * z + y * w)],
        [2 * (x * y + z * w), 1 - 2 * (x * x + z * z), 2 * (y * z - x * w)],
        [2 * (x * z - y * w), 2 * (y * z + x * w), 1 - 2 * (x * x + y * y)]])
    m = np.eye(4)
    m[:3, :3] = rot * np.array([s["x"], s["y"], s["z"]])
    m[:3, 3] = [p["x"], p["y"], p["z"]]
    return m


def main():
    data, out = sys.argv[1], sys.argv[2]
    levels = dict(DEFAULT_LEVELS)
    only = None
    args = sys.argv[3:]
    if args and args[0] == "--only":
        only = {}
        for arg in args[1:]:
            key, value = arg.split("=")
            only[key] = {int(v) for v in value.split(",")}
    else:
        for arg in args:
            key, value = arg.split("=")
            levels[key] = int(value)

    scene_path = os.path.join(data, SCENE)
    env = UnityPy.load(scene_path)
    externals = [os.path.join(data, e.path) for e in list(env.files.values())[0].externals]
    env = UnityPy.load(scene_path, *[p for p in externals if os.path.exists(p)])
    scene = next(f for name, f in env.files.items() if name.endswith(SCENE))

    gos, transforms, filters, renderers, lod_skip = {}, {}, {}, {}, set()
    for obj in scene.objects.values():
        kind = obj.type.name
        if kind == "GameObject":
            gos[obj.path_id] = obj.read_typetree()
        elif kind == "Transform":
            transforms[obj.path_id] = obj.read_typetree()
        elif kind == "MeshFilter":
            filters[obj.read_typetree()["m_GameObject"]["m_PathID"]] = obj
        elif kind == "MeshRenderer":
            tree = obj.read_typetree()
            renderers[tree["m_GameObject"]["m_PathID"]] = (obj, tree)
        elif kind == "LODGroup":
            for index, lod in enumerate(obj.read_typetree()["m_LODs"]):
                if index > 0:
                    for entry in lod["renderers"]:
                        lod_skip.add(entry["renderer"]["m_PathID"])

    go_of = {pid: t["m_GameObject"]["m_PathID"] for pid, t in transforms.items()}
    name_of = {pid: gos[go]["m_Name"] for pid, go in go_of.items()}
    parent_of = {pid: t["m_Father"]["m_PathID"] for pid, t in transforms.items()}

    def kept(pid):
        chain = []
        while pid in transforms:
            chain.append(name_of[pid])
            pid = parent_of[pid]
        chain.reverse()
        if not chain or chain[0] in SKIPPED_ROOTS or any(SKIPPED_NAME.search(n) for n in chain):
            return None
        area = AREA_ROOT.match(chain[0])
        if only is not None:
            level = LEVEL_NODE.match(chain[1]) if area and len(chain) > 1 else None
            if not level or int(level.group(1)) not in only.get(area.group(1), ()):
                return None
            return "/".join(chain)
        if area:
            level = LEVEL_NODE.match(chain[1]) if len(chain) > 1 else None
            if not level or int(level.group(1)) != levels.get(area.group(1), 3):
                return None
        return "/".join(chain)

    world_cache = {}

    def world(pid):
        if pid not in world_cache:
            father = parent_of[pid]
            local = trs(transforms[pid])
            world_cache[pid] = world(father) @ local if father in transforms else local
        return world_cache[pid]

    mesh_index, vertices, triangles, vertex_offsets, triangle_offsets = {}, [], [], [0], [0]
    instances, matrices, names, materials = [], [], [], []
    failed = 0
    for pid in transforms:
        go = go_of[pid]
        if go not in filters or go not in renderers:
            continue
        renderer_obj, renderer = renderers[go]
        if not renderer["m_Enabled"] or renderer_obj.path_id in lod_skip:
            continue
        path = kept(pid)
        if path is None:
            continue
        pointer = filters[go].read_typetree()["m_Mesh"]
        if pointer["m_PathID"] == 0:
            continue
        batch = renderer["m_StaticBatchInfo"]
        key = (pointer["m_FileID"], pointer["m_PathID"], batch["firstSubMesh"], batch["subMeshCount"])
        if key not in mesh_index:
            try:
                mesh = filters[go].read().m_Mesh.read()
                handler = MeshHelper.MeshHandler(mesh)
                handler.process()
                submeshes = handler.get_triangles()
                if batch["subMeshCount"] > 0:
                    submeshes = submeshes[batch["firstSubMesh"]:batch["firstSubMesh"] + batch["subMeshCount"]]
                tris = np.array([t for sub in submeshes for t in sub], dtype=np.int32).reshape(-1, 3)
                verts = np.array(handler.m_Vertices, dtype=np.float32).reshape(-1, 3)
            except Exception as error:
                failed += 1
                print("@@ skipped mesh", path, error)
                continue
            mesh_index[key] = len(vertex_offsets) - 1
            vertices.append(verts)
            triangles.append(tris)
            vertex_offsets.append(vertex_offsets[-1] + len(verts))
            triangle_offsets.append(triangle_offsets[-1] + len(tris))
        instances.append(mesh_index[key])
        # A statically batched mesh is already in world space.
        matrices.append(np.eye(4) if batch["subMeshCount"] > 0 else world(pid))
        names.append(path)
        material = "none"
        if renderer["m_Materials"] and renderer["m_Materials"][0]["m_PathID"] != 0:
            try:
                material = renderer_obj.read().m_Materials[0].read().m_Name
            except Exception:
                pass
        materials.append(material)

    np.savez_compressed(out, vertices=np.concatenate(vertices), triangles=np.concatenate(triangles),
                        vertex_offsets=np.array(vertex_offsets), triangle_offsets=np.array(triangle_offsets),
                        instances=np.array(instances), matrices=np.array(matrices, dtype=np.float32),
                        names=np.array(json.dumps(names)), materials=np.array(json.dumps(materials)))
    print("@@" + json.dumps({"objects": len(instances), "meshes": len(mesh_index), "failed": failed,
                             "triangles": int(sum(len(triangles[i]) for i in instances))}))


if __name__ == "__main__":
    main()
