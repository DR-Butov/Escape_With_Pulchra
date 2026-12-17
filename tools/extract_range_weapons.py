"""Extracts reference guns for the shooting range scene from the user's own game files: an AK-74M and a Glock 17.

Usage (UnityPy 1.25, numpy):
  extract_range_weapons.py <EscapeFromTarkov_Data> <SPT database folder> <output json>

Each gun as its default preset in the SPT database: the gun's own meshes (nearest detail only), then each part's
(grip, stock, magazine, handguard...), from the part's bundle, its root put at the slot transform of the same name
(mod_pistol_grip...) of what holds it, as the game does; and the gun's markers (weapon_R_hand_marker,
weapon_L_IK_marker, fireport). All in the space of its "weapon" transform, Unity's. Output
stays in assets_private (gitignored). tools/add_range_to_hideout_blend.py puts them into hideout_anim.blend.
"""
import json
import os
import sys

import numpy as np
import UnityPy
from UnityPy.helpers.MeshHelper import MeshHandler

GUNS = {
    "rifle": ("5ac4cd105acfc40016339859", "ak74m"),   # AK-74M
    "pistol": ("5a7ae0c351dfba0017554310", "glock_17"),   # Glock 17
}
MARKERS = ("weapon_R_hand_marker", "weapon_L_IK_marker", "fireport")
PART_TURN = np.array([[1.0, 0, 0, 0], [0, 0, -1.0, 0], [0, 1.0, 0, 0], [0, 0, 0, 1.0]])   # +90 degrees about x


def quat_matrix(q):
    x, y, z, w = q.x, q.y, q.z, q.w
    return np.array([
        [1 - 2 * (y * y + z * z), 2 * (x * y - z * w), 2 * (x * z + y * w)],
        [2 * (x * y + z * w), 1 - 2 * (x * x + z * z), 2 * (y * z - x * w)],
        [2 * (x * z - y * w), 2 * (y * z + x * w), 1 - 2 * (x * x + y * y)]])


def local(t):
    m = np.eye(4)
    s = t.m_LocalScale
    m[:3, :3] = quat_matrix(t.m_LocalRotation) * np.array([s.x, s.y, s.z])
    p = t.m_LocalPosition
    m[:3, 3] = [p.x, p.y, p.z]
    return m


def find(t, name):
    if t.m_GameObject.read().m_Name == name:
        return t
    for child in t.m_Children:
        found = find(child.read(), name)
        if found is not None:
            return found
    return None


def walk(t, matrix, out):
    out.append((t, matrix))
    for child in t.m_Children:
        c = child.read()
        walk(c, matrix @ local(c), out)


def bundle_path(data, bundle):
    return os.path.join(data, "StreamingAssets", "Windows", *bundle.split("/"))


_MANIFEST = {}


def load(data, bundle):
    """The bundle with what it depends on (its meshes and textures sit apart), from the game's Windows.json; the
    shared shaders and cubemaps are left out (not needed for meshes)."""
    if not _MANIFEST:
        with open(os.path.join(data, "StreamingAssets", "Windows", "Windows.json"), encoding="utf8") as f:
            _MANIFEST.update(json.load(f))
    deps = [d for d in _MANIFEST.get(bundle, {}).get("Dependencies", []) if d not in ("shaders", "cubemaps")]
    paths = [bundle_path(data, bundle)] + [bundle_path(data, d) for d in deps if os.path.isfile(bundle_path(data, d))]
    return UnityPy.load(*paths)


def preset(database, tpl):
    """The gun's default preset: its items, each with its template's name and bundle, and children by slot."""
    with open(os.path.join(database, "globals.json"), encoding="utf8") as f:
        presets = json.load(f)["ItemPresets"]
    with open(os.path.join(database, "templates", "items.json"), encoding="utf8") as f:
        items = json.load(f)
    found = [p for p in presets.values() if p.get("_encyclopedia") == tpl]
    if not found:
        raise SystemExit(f"@@ no default preset for {tpl}")
    parts = found[0]["_items"]
    for item in parts:
        template = items[item["_tpl"]]
        item["name"] = template["_name"]
        item["bundle"] = template["_props"]["Prefab"]["path"]
    root = next(i for i in parts if "parentId" not in i or i["_id"] == found[0].get("_parent"))
    return root, parts


def children(parts, item):
    return [i for i in parts if i.get("parentId") == item["_id"] and i.get("slotId", "").startswith("mod_")]


def attach(data, parts, item, nodes, out, depth=1):
    """Each part on the item: its bundle's model, root at the holder's slot transform, then its own parts."""
    for part in children(parts, item):
        slot = next((m for t, m in nodes if t.m_GameObject.read().m_Name == part["slotId"]), None)
        if slot is None:
            print(f"@@   {'  ' * depth}{part['slotId']}: no slot transform on {item['name']}, {part['name']} left out")
            continue
        env = load(data, part["bundle"])
        roots = [o.read() for o in env.objects if o.type.name == "Transform" and not o.read().m_Father.path_id]
        named = [r for r in roots if r.m_GameObject.read().m_Name == part["name"]] or roots
        if not named:
            print(f"@@   {'  ' * depth}{part['name']}: no model in {part['bundle']}")
            continue
        # A part's meshes and slots are turned -90 degrees about x inside its prefab (the gun's own are not): its root
        # goes at the slot turned back, +90 degrees about x (at the slot as it is, every part lay 90 degrees off).
        own = []
        walk(named[0], slot @ PART_TURN, own)
        before = len(out["meshes"])
        gather(own, out, True, True)   # a marker may sit on a part (the Glock's fireport on its barrel)
        print(f"@@   {'  ' * depth}{part['slotId']}: {part['name']}, {len(out['meshes']) - before} meshes")
        attach(data, parts, part, own, out, depth + 1)


def extract(data, database, tpl, key):
    root_item, parts = preset(database, tpl)
    bundle = root_item["bundle"]
    # Its meshes and textures may sit in the other bundles of the gun's folder.
    path = bundle_path(data, bundle)
    folder = os.path.dirname(path)
    others = [os.path.join(folder, f) for f in os.listdir(folder) if f.endswith(".bundle") and f != os.path.basename(path)]
    env = UnityPy.load(path, *others)
    roots = [o.read() for o in env.objects if o.type.name == "Transform" and not o.read().m_Father.path_id]
    # The full model for the markers; its meshes, or, when they all sit in other bundles (the Glock's), the simple
    # model's, shown far away, in the same weapon space.
    named = [r for r in roots if key in r.m_GameObject.read().m_Name.lower()]
    full = [r for r in named if "simple" not in r.m_GameObject.read().m_Name.lower()]
    if not named:
        raise SystemExit(f"@@ no root with {key} in {bundle}: {[r.m_GameObject.read().m_Name for r in roots]}")
    out = {"root": (full or named)[0].m_GameObject.read().m_Name, "meshes": [], "markers": {}}
    slots = None
    for root in (full or named)[:1] + [r for r in named if r not in full][:1]:
        if out["meshes"] and out["markers"]:
            break
        weapon = find(root, "weapon")
        nodes = []
        walk(weapon, np.eye(4), nodes)
        take_markers = not out["markers"]
        take_meshes = not out["meshes"]
        gather(nodes, out, take_markers, take_meshes)
        if slots is None:
            slots = nodes   # the full model's: its slot transforms where the parts go
    print(f"@@ {key}: {len(out['meshes'])} meshes of its own")
    attach(data, parts, root_item, slots, out)
    return out


def gather(nodes, out, take_markers, take_meshes):
    for t, matrix in nodes:
        go = t.m_GameObject.read()
        if take_markers and go.m_Name in MARKERS and go.m_Name not in out["markers"]:
            out["markers"][go.m_Name] = matrix.tolist()
        if not take_meshes or "lod0" not in go.m_Name.lower():
            continue
        filt = next((c for c in go.m_Components if c.type.name == "MeshFilter"), None)
        if filt is None or not any(c.type.name == "MeshRenderer" for c in go.m_Components):
            continue
        pointer = filt.read().m_Mesh
        if not pointer.path_id:
            continue
        mesh = pointer.read()
        handler = MeshHandler(mesh)
        handler.process()
        v = np.array(handler.m_Vertices)[:, :3]
        v = v @ matrix[:3, :3].T + matrix[:3, 3]
        tris = [list(map(int, t)) for sub in handler.get_triangles() for t in sub]
        out["meshes"].append({"name": go.m_Name, "vertices": v.round(5).tolist(), "triangles": tris})


def main():
    data, database, output = sys.argv[1], sys.argv[2], sys.argv[3]
    result = {}
    for kind, (tpl, key) in GUNS.items():
        result[kind] = extract(data, database, tpl, key)
        g = result[kind]
        print(f"@@ {kind}: {g['root']}, {len(g['meshes'])} meshes, {sum(len(m['vertices']) for m in g['meshes'])} vertices, markers {sorted(g['markers'])}")
    os.makedirs(os.path.dirname(output), exist_ok=True)
    with open(output, "w", encoding="utf8") as f:
        json.dump(result, f)


main()
