"""Builds the scene where the user presses backpacks' straps to her body: her body and every backpack in one file.

All stand as in the game with her shortened skeleton at rest; the armature only helps to see them in other poses.
  blender -b --factory-startup --python tools/make_backpack_blend.py -- <pulchra.mesh> <texture folder> <out.blend> <backpack folder> [shown mesh]
The folder holds extract_backpack.py's <mesh>.json and .png, names.json (mesh -> Russian short and full name), and
any <mesh>.fit already made, which that backpack starts from. Only the shown mesh is visible. Vertices at one place
with the same weights are one vertex here; which game vertex became which is kept in <mesh>_map.json.
Blender is the game's space with x mirrored.
"""
import json
import os
import struct
import sys

import bpy
import numpy as np


def read_model(path):
    f = open(path, "rb")
    if f.read(4) != b"PLCH":
        raise SystemExit("Not a model file")

    def ints(n):
        return struct.unpack(f"<{n}i", f.read(4 * n))

    def floats(n):
        return np.frombuffer(f.read(4 * n), "<f4").astype(float)

    def text():
        return f.read(ints(1)[0]).decode("utf8")

    version, count, bone_count = ints(3)
    bones, binds = [], []
    for _ in range(bone_count):
        bones.append(text())
        binds.append(floats(16).reshape(4, 4))
    for _ in range(ints(1)[0]):
        text()
        floats(1)
    for _ in range(ints(1)[0] if version >= 5 else 0):
        text()
        floats(3)
    vertices = floats(count * 3).reshape(-1, 3)
    floats(count * 3)  # normals
    uvs = floats(count * 2).reshape(-1, 2)
    indices, weights = np.zeros((count, 4), int), np.zeros((count, 4))
    for i in range(count):
        indices[i] = ints(4)
        weights[i] = floats(4)
    parts = []
    for _ in range(ints(1)[0]):
        texture = text()
        _, n = ints(2)
        parts.append((texture, np.array(ints(n)).reshape(-1, 3)))
    return bones, binds, vertices, uvs, indices, weights, parts


def mirror(v):
    v = np.array(v, dtype=float)
    v[..., 0] *= -1
    return v


def material(name, image, pack=True):
    mat = bpy.data.materials.new(name)
    mat.use_nodes = True
    shader = next(n for n in mat.node_tree.nodes if n.type == "BSDF_PRINCIPLED")
    shader.inputs["Roughness"].default_value = 0.9
    if os.path.exists(image):
        node = mat.node_tree.nodes.new("ShaderNodeTexImage")
        node.image = bpy.data.images.load(image)
        if pack:
            node.image.pack()
        mat.node_tree.links.new(node.outputs["Color"], shader.inputs["Base Color"])
    else:
        print("no texture", image)
    return mat


def add_mesh(name, vertices, faces, corner_uvs, materials, face_materials, groups, armature, collection):
    """groups: for each vertex a dict bone -> weight."""
    mesh = bpy.data.meshes.new(name)
    mesh.from_pydata(vertices.tolist(), [], faces)
    if len(mesh.polygons) != len(faces):
        raise SystemExit(f"Blender dropped faces of {name}")
    layer = mesh.uv_layers.new(name="UV")
    layer.data.foreach_set("uv", np.array(corner_uvs, dtype=np.float32).ravel())
    for mat in materials:
        mesh.materials.append(mat)
    mesh.polygons.foreach_set("material_index", face_materials)
    mesh.polygons.foreach_set("use_smooth", [True] * len(faces))
    mesh.update()
    obj = bpy.data.objects.new(name, mesh)
    collection.objects.link(obj)
    by_bone = {}
    for i, entry in enumerate(groups):
        for bone, weight in entry.items():
            by_bone.setdefault((bone, round(weight, 5)), []).append(i)
    for (bone, weight), members in by_bone.items():
        group = obj.vertex_groups.get(bone) or obj.vertex_groups.new(name=bone)
        group.add(members, weight, "REPLACE")
    modifier = obj.modifiers.new("Armature", "ARMATURE")
    modifier.object = armature
    return obj


def short(path):
    return path.split("/")[-1].replace("Base Human", "")


def entries(indices, weights, names):
    result = []
    for index, weight in zip(indices, weights):
        entry = {}
        for i, w in zip(index, weight):
            if w > 0:
                name = short(names[i])
                entry[name] = entry.get(name, 0.0) + float(w)
        result.append(entry)
    return result


def skin_matrices(pack, rest):
    """For each of the backpack's bones, its bind pose to her rest. Bones she lacks follow their parent rigidly."""
    own = {p: np.linalg.inv(np.array(b)) for p, b in zip(pack["bones"], pack["bindposes"])}
    for path in sorted(pack["bones"], key=lambda p: p.count("/")):
        if path not in rest:
            parent = path.rsplit("/", 1)[0]
            if parent not in rest or parent not in own:
                raise SystemExit(f"{pack['mesh']}: bone {path} has no known parent")
            rest[path] = rest[parent] @ np.linalg.inv(own[parent]) @ own[path]
    return np.array([rest[p] @ np.array(b) for p, b in zip(pack["bones"], pack["bindposes"])])


def read_fit(path, count):
    with open(path, "rb") as f:
        if f.read(4) != b"PBFT":
            raise SystemExit(f"{path} is not a fit file")
        f.read(4)
        f.read(struct.unpack("<i", f.read(4))[0])
        if struct.unpack("<i", f.read(4))[0] != count:
            raise SystemExit(f"{path} has another vertex count")
        return np.frombuffer(f.read(12 * count), "<f4").reshape(-1, 3).astype(float)


def skin(matrices, indices, weights, points):
    out = np.zeros_like(points)
    homogeneous = np.c_[points, np.ones(len(points))]
    for slot in range(indices.shape[1]):
        out += weights[:, slot, None] * np.einsum("nij,nj->ni", matrices[indices[:, slot]], homogeneous)[:, :3]
    return out


def add_backpack(pack, folder, names, rest, armature, collection):
    v = np.array(pack["vertices"])
    fit = os.path.join(folder, pack["mesh"] + ".fit")
    start = read_fit(fit, len(v)) if os.path.exists(fit) else v
    indices, weights = np.array(pack["bone_indices"]), np.array(pack["bone_weights"])
    to_rest = skin_matrices(pack, rest)
    game, shown = skin(to_rest, indices, weights, v), skin(to_rest, indices, weights, start)
    pack_groups = entries(indices, weights, pack["bones"])
    welded, to_welded, keys = [], [], {}
    for i in range(len(v)):
        key = (tuple(np.round(v[i], 5)), tuple(sorted((b, round(w, 3)) for b, w in pack_groups[i].items())))
        if key not in keys:
            keys[key] = len(welded)
            welded.append(i)
        to_welded.append(keys[key])
    faces, corner_uvs, face_materials, seen = [], [], [], set()
    pack_uvs = np.array(pack["uvs"])
    # The submesh of each triangle (older extractions have none: all in one).
    submesh = np.repeat(np.arange(len(pack.get("submeshes", [len(pack["triangles"])]))),
                        pack.get("submeshes", [len(pack["triangles"])]))
    for number, (a, b, c) in enumerate(pack["triangles"]):
        face = (to_welded[a], to_welded[c], to_welded[b])
        if len(set(face)) < 3 or frozenset(face) in seen:
            continue  # the other side of a two-sided strap: its vertices move all the same
        seen.add(frozenset(face))
        faces.append(face)
        corner_uvs += [pack_uvs[a], pack_uvs[c], pack_uvs[b]]
        face_materials.append(int(submesh[number]))
    name = names.get(pack["mesh"], {})
    materials = [material(pack["mesh"] + (f"_{n}" if n else ""), os.path.join(folder, pack["mesh"] + (f"_{n}" if n else "") + ".png"),
                          pack=False) for n in range(max(face_materials, default=0) + 1)]
    obj = add_mesh(name.get("short") or pack["mesh"], mirror(shown[welded]), faces, corner_uvs,
                   materials, face_materials, [pack_groups[i] for i in welded], armature, collection)
    obj["mesh"] = pack["mesh"]
    obj["name"] = name.get("name", "")
    with open(os.path.join(folder, pack["mesh"] + "_map.json"), "w", encoding="utf8") as file:
        json.dump({"vertices": len(welded), "to_welded": to_welded, "to_rest": to_rest.tolist(),
                   "shown": mirror(game[welded]).tolist()}, file)
    return obj, os.path.exists(fit)


def main():
    args = sys.argv[sys.argv.index("--") + 1:]
    model, textures, out, folder = args[:4]
    shown_mesh = args[4] if len(args) > 4 else None
    if os.path.exists(out):
        raise SystemExit(f"{out} exists: it may hold the user's work")
    for obj in list(bpy.data.objects):
        bpy.data.objects.remove(obj)
    bones, binds, vertices, uvs, indices, weights, parts = read_model(model)
    rest = {p: np.linalg.inv(b) for p, b in zip(bones, binds)}
    names = json.load(open(os.path.join(folder, "names.json"), encoding="utf8"))
    packs = []
    for file in sorted(os.listdir(folder)):
        if file.endswith(".json") and not file.endswith("_map.json") and file != "names.json":
            pack = json.load(open(os.path.join(folder, file), encoding="utf8"))
            skin_matrices(pack, rest)
            packs.append(pack)

    arm_data = bpy.data.armatures.new("Skeleton")
    armature = bpy.data.objects.new("Skeleton", arm_data)
    bpy.context.collection.objects.link(armature)
    bpy.context.view_layer.objects.active = armature
    bpy.ops.object.mode_set(mode="EDIT")
    made = {}
    for path in sorted(rest, key=lambda p: p.count("/")):
        bone = arm_data.edit_bones.new(short(path))
        head = mirror(rest[path][:3, 3])
        bone.head = head
        bone.tail = head + np.array([0, 0, 0.04])
        parent = path.rsplit("/", 1)[0] if "/" in path else None
        if parent in made:
            bone.parent = made[parent]
        made[path] = bone
    bpy.ops.object.mode_set(mode="OBJECT")
    armature.show_in_front = True
    armature.hide_set(True)

    faces, corner_uvs, face_materials, materials = [], [], [], []
    for number, (texture, triangles) in enumerate(parts):
        materials.append(material("Pulchra " + texture, os.path.join(textures, texture)))
        for a, b, c in triangles:
            faces.append((int(a), int(c), int(b)))  # mirroring flips the winding
            corner_uvs += [uvs[a], uvs[c], uvs[b]]
            face_materials.append(number)
    body = add_mesh("Pulchra", mirror(vertices), faces, corner_uvs, materials, face_materials,
                    entries(indices, weights, bones), armature, bpy.context.scene.collection)
    body.hide_select = True

    collection = bpy.data.collections.new("Рюкзаки")
    bpy.context.scene.collection.children.link(collection)
    listing, active = [], None
    for pack in sorted(packs, key=lambda p: names.get(p["mesh"], {}).get("short", p["mesh"]).lower()):
        obj, fitted = add_backpack(pack, folder, names, rest, armature, collection)
        listing.append(f"{obj.name}: {obj['name']} ({pack['mesh']}){' - уже подогнан' if fitted else ''}")
        if pack["mesh"] == shown_mesh:
            active = obj
        else:
            obj.hide_set(True)
            obj.hide_render = True
    text = bpy.data.texts.new("Рюкзаки")
    text.write("\n".join(listing) + "\n")
    if active:
        active.select_set(True)
        bpy.context.view_layer.objects.active = active
    for screen in bpy.data.screens:
        for area in screen.areas:
            if area.type == "VIEW_3D":
                area.spaces[0].shading.type = "MATERIAL"
                area.spaces[0].region_3d.view_location = (0, 0.05, 1.2)
                area.spaces[0].region_3d.view_distance = 1.6
    bpy.ops.wm.save_as_mainfile(filepath=out)
    print("@@", json.dumps({"backpacks": len(packs), "fitted": sum("уже" in line for line in listing),
                            "shown": active.name if active else None}, ensure_ascii=False))


if __name__ == "__main__":
    main()
