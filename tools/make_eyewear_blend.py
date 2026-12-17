"""Builds the scene where the user places glasses on her head: her body and every pair of glasses in one file.

Glasses are rigid: the game hangs the whole model on the head bone, turned by a fixed rotation. Each pair stands where
the game puts it on her (or as its <key>.fit says, if one was made); the user moves, turns and scales the object.
  blender -b --factory-startup --python tools/make_eyewear_blend.py -- <pulchra.mesh> <texture folder> <out.blend> <eyewear folder> [shown key]
The folder holds extract_eyewear.py's <key>.json and .png files and names.json (key -> Russian short and full name).
Only the shown pair is visible. Blender is the game's space with x mirrored.
"""
import json
import os
import sys

import bpy
import mathutils
import numpy as np

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import eyewear_fit  # noqa: E402
from make_backpack_blend import add_mesh, entries, mirror, read_model, short  # noqa: E402  (main runs only as a script)


def material(name, image):
    mat = bpy.data.materials.new(name)
    mat.use_nodes = True
    shader = next(n for n in mat.node_tree.nodes if n.type == "BSDF_PRINCIPLED")
    shader.inputs["Roughness"].default_value = 0.4
    if image and os.path.exists(image):
        node = mat.node_tree.nodes.new("ShaderNodeTexImage")
        node.image = bpy.data.images.load(image)
        mat.node_tree.links.new(node.outputs["Color"], shader.inputs["Base Color"])
        mat.node_tree.links.new(node.outputs["Alpha"], shader.inputs["Alpha"])
    return mat


def add_glasses(pack, folder, names, start, collection):
    vertices, faces, corner_uvs, face_materials, materials = [], [], [], [], []
    for part in pack["parts"]:
        base = len(vertices)
        vertices += part["vertices"]
        uvs = part["uvs"]
        for sub in part["materials"]:
            materials.append(material(pack["key"] + " " + str(len(materials)),
                                      os.path.join(folder, sub["texture"]) if sub["texture"] else ""))
            for a, b, c in sub["triangles"]:
                faces.append((base + a, base + c, base + b))  # mirroring flips the winding
                corner_uvs += [uvs[a], uvs[c], uvs[b]]
                face_materials.append(len(materials) - 1)
    mesh = bpy.data.meshes.new(pack["key"])
    mesh.from_pydata(mirror(vertices).tolist(), [], faces)
    mesh.validate(clean_customdata=False)  # Blender drops repeated faces; the mesh is only looked at
    layer = mesh.uv_layers.new(name="UV")
    if len(mesh.polygons) == len(faces):
        layer.data.foreach_set("uv", np.array(corner_uvs, dtype=np.float32).ravel())
        mesh.polygons.foreach_set("material_index", face_materials)
    for mat in materials:
        mesh.materials.append(mat)
    mesh.polygons.foreach_set("use_smooth", [True] * len(mesh.polygons))
    mesh.update()
    name = names.get(pack["key"], {})
    obj = bpy.data.objects.new(name.get("short") or pack["key"], mesh)
    collection.objects.link(obj)
    obj.matrix_world = mathutils.Matrix(eyewear_fit.to_blender(start).tolist())  # a plain list would be read as columns
    obj["key"] = pack["key"]
    obj["name"] = name.get("name", "")
    return obj


def main():
    args = sys.argv[sys.argv.index("--") + 1:]
    model, textures, out, folder = args[:4]
    shown_key = args[4] if len(args) > 4 else None
    if os.path.exists(out):
        raise SystemExit(f"{out} exists: it may hold the user's work")
    for obj in list(bpy.data.objects):
        bpy.data.objects.remove(obj)
    bones, binds, vertices, uvs, indices, weights, parts = read_model(model)
    head = eyewear_fit.head_rest(bones, binds)
    names = json.load(open(os.path.join(folder, "names.json"), encoding="utf8"))
    packs = [json.load(open(os.path.join(folder, f), encoding="utf8")) for f in sorted(os.listdir(folder))
             if f.endswith(".json") and f != "names.json"]

    faces, corner_uvs, face_materials, materials = [], [], [], []
    from make_backpack_blend import material as body_material
    for number, (texture, triangles) in enumerate(parts):
        materials.append(body_material("Pulchra " + texture, os.path.join(textures, texture)))
        for a, b, c in triangles:
            faces.append((int(a), int(c), int(b)))
            corner_uvs += [uvs[a], uvs[c], uvs[b]]
            face_materials.append(number)
    arm_data = bpy.data.armatures.new("Skeleton")
    armature = bpy.data.objects.new("Skeleton", arm_data)  # empty: the body needs a modifier target only
    bpy.context.collection.objects.link(armature)
    body = add_mesh("Pulchra", mirror(vertices), faces, corner_uvs, materials, face_materials,
                    entries(indices, weights, bones), armature, bpy.context.scene.collection)
    body.modifiers.clear()
    bpy.data.objects.remove(armature)
    body.hide_select = True

    collection = bpy.data.collections.new("Очки")
    bpy.context.scene.collection.children.link(collection)
    listing, active = [], None
    for pack in sorted(packs, key=lambda p: names.get(p["key"], {}).get("short", p["key"]).lower()):
        fit = os.path.join(folder, pack["key"] + ".fit")
        local = eyewear_fit.read(fit) if os.path.exists(fit) else eyewear_fit.GAME
        obj = add_glasses(pack, folder, names, head @ local, collection)
        listing.append(f"{obj.name}: {obj['name']} ({pack['key']}){' - уже подогнаны' if os.path.exists(fit) else ''}")
        if pack["key"] == shown_key or (shown_key is None and active is None):
            active = obj
        else:
            obj.hide_set(True)
            obj.hide_render = True
    text = bpy.data.texts.new("Очки")
    text.write("\n".join(listing) + "\n")
    if active:
        active.select_set(True)
        bpy.context.view_layer.objects.active = active
    for screen in bpy.data.screens:
        for area in screen.areas:
            if area.type == "VIEW_3D":
                area.spaces[0].shading.type = "MATERIAL"
                area.spaces[0].region_3d.view_location = tuple(eyewear_fit.to_blender(head)[:3, 3])
                area.spaces[0].region_3d.view_distance = 0.5
    bpy.ops.wm.save_as_mainfile(filepath=out)
    print("@@", json.dumps({"glasses": len(packs), "shown": active.name if active else None}, ensure_ascii=False))


main()
