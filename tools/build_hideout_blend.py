"""Builds a Blender scene for animating her in the hideout.

Usage:
  blender -b --factory-startup --python tools/build_hideout_blend.py -- <hideout.npz> <model folder> <spots.json> <output.blend> [<old.blend>]

With an old scene given, its actions and the rig's place are carried into the new one, so a rebuild for a new model
keeps the animations made so far. Back the old scene up first when it is also the output.

Contents:
- the hideout geometry from extract_hideout.py, grey, one collection, not selectable;
- her model skinned to an armature with the game's EFT bone names, in her proportions, standing in her rest pose
  at the origin, facing +Y. Animating this armature needs no retargeting: the bones are the ones the game plays;
- an empty for each spot measured with the spot key in game, at the spot and facing where she should face.

Space: Unity is y up and left-handed, Blender z up and right-handed. Every Unity position p becomes C p and every
Unity matrix M becomes C M C, with C swapping y and z. The animation exporter applies the same C to go back.
The mask is left out, as in the hideout.
"""
import json
import os
import struct
import sys

import bpy
import numpy as np
from mathutils import Matrix

C = np.array([[1, 0, 0, 0], [0, 0, 1, 0], [0, 1, 0, 0], [0, 0, 0, 1]], dtype=np.float64)
MASK_TEXTURE = "mask.png"
ARMATURE_NAME = "PulchraRig"
MIN_BONE_LENGTH = 0.03


def read_model(path):
    with open(path, "rb") as f:
        data = f.read()
    pos = 0

    def take(fmt):
        nonlocal pos
        values = struct.unpack_from(fmt, data, pos)
        pos += struct.calcsize(fmt)
        return values

    def text():
        (length,) = take("<i")
        nonlocal pos
        value = data[pos:pos + length].decode("utf8")
        pos += length
        return value

    assert data[:4] == b"PLCH"
    pos = 4
    version, vertex_count, bone_count = take("<iii")
    assert version in (2, 3)
    bones = []
    for _ in range(bone_count):
        name = text()
        bones.append((name, np.array(take("<16f"), dtype=np.float64).reshape(4, 4)))
    (factor_count,) = take("<i")
    for _ in range(factor_count):
        text()
        take("<f")
    verts = np.array(take("<%df" % (vertex_count * 3))).reshape(-1, 3)
    take("<%df" % (vertex_count * 3))
    uvs = np.array(take("<%df" % (vertex_count * 2))).reshape(-1, 2)
    weights = []
    for _ in range(vertex_count):
        values = take("<4i4f")
        weights.append((values[:4], values[4:]))
    submeshes = []
    (submesh_count,) = take("<i")
    for _ in range(submesh_count):
        texture = text()
        (cutout,) = take("<i")
        (count,) = take("<i")
        submeshes.append((texture, cutout == 1, np.array(take("<%di" % count)).reshape(-1, 3)))
    return bones, verts, uvs, weights, submeshes


def upright(bones):
    """Same as CompanionModel.UprightRotation: head up, toes forward, both feet averaged."""
    rest = {path.rsplit("/", 1)[-1]: np.linalg.inv(bind)[:3, 3] for path, bind in bones}
    feet = (rest["Base HumanLFoot"] + rest["Base HumanRFoot"]) / 2
    toes = (rest["Base HumanLToe"] + rest["Base HumanRToe"]) / 2
    up = rest["Base HumanHead"] - feet
    up /= np.linalg.norm(up)
    forward = toes - feet
    forward -= up * forward.dot(up)
    forward /= np.linalg.norm(forward)
    x = np.cross(up, forward)
    x /= np.linalg.norm(x)
    y = np.cross(forward, x)
    rotation = np.eye(4)
    rotation[:3, :3] = np.column_stack([x, y, forward]).T
    return rotation


def to_blender_point(p):
    return np.array([p[0], p[2], p[1]])


def build_hideout(npz_path):
    data = np.load(npz_path)
    vertices, triangles = data["vertices"], data["triangles"]
    vertex_offsets, triangle_offsets = data["vertex_offsets"], data["triangle_offsets"]
    names, materials = json.loads(str(data["names"])), json.loads(str(data["materials"]))
    collection = bpy.data.collections.new("Hideout")
    bpy.context.scene.collection.children.link(collection)
    grey = bpy.data.materials.new("HideoutGrey")
    grey.diffuse_color = (0.6, 0.6, 0.6, 1)
    meshes = {}
    for index, (mesh_id, matrix) in enumerate(zip(data["instances"], data["matrices"])):
        if mesh_id not in meshes:
            v = vertices[vertex_offsets[mesh_id]:vertex_offsets[mesh_id + 1]][:, [0, 2, 1]]
            t = triangles[triangle_offsets[mesh_id]:triangle_offsets[mesh_id + 1]][:, [0, 2, 1]]
            mesh = bpy.data.meshes.new("hideout_mesh_%d" % mesh_id)
            mesh.from_pydata(v.tolist(), [], t.tolist())
            mesh.materials.append(grey)
            mesh.validate()
            meshes[mesh_id] = mesh
        obj = bpy.data.objects.new(names[index].rsplit("/", 1)[-1], meshes[mesh_id])
        obj.matrix_world = Matrix((C @ matrix.astype(np.float64) @ C).tolist())
        obj.hide_select = True
        obj["unity_path"] = names[index]
        obj["material"] = materials[index]
        collection.objects.link(obj)
    return len(data["instances"])


def build_her(model_folder):
    bones, verts, uvs, weights, submeshes = read_model(os.path.join(model_folder, "pulchra.mesh"))
    rotation = upright(bones)
    paths = [path for path, _ in bones]
    short = [path.rsplit("/", 1)[-1] for path in paths]
    assert len(set(short)) == len(short), "bone names are not unique"
    worlds = [C @ rotation @ np.linalg.inv(bind) @ C for _, bind in bones]

    armature = bpy.data.armatures.new(ARMATURE_NAME)
    rig = bpy.data.objects.new(ARMATURE_NAME, armature)
    bpy.context.scene.collection.objects.link(rig)
    bpy.context.view_layer.objects.active = rig
    bpy.ops.object.mode_set(mode="EDIT")
    edit = {}
    positions = {path: world[:3, 3] for path, world in zip(paths, worlds)}
    for path, name, world in zip(paths, short, worlds):
        children = [positions[p] for p in paths if p.startswith(path + "/") and p.count("/") == path.count("/") + 1]
        length = max([np.linalg.norm(c - world[:3, 3]) for c in children] + [MIN_BONE_LENGTH])
        bone = armature.edit_bones.new(name)
        bone.head, bone.tail = (0, 0, 0), (0, length, 0)
        bone.matrix = Matrix(world.tolist())
        edit[path] = bone
    for path, bone in edit.items():
        parent = path.rsplit("/", 1)[0]
        while parent and parent not in edit and "/" in parent:
            parent = parent.rsplit("/", 1)[0]
        if parent in edit:
            bone.parent = edit[parent]
    bpy.ops.object.mode_set(mode="OBJECT")
    rig["unity_bone_paths"] = json.dumps(dict(zip(short, paths)))

    world_verts = (rotation[:3, :3] @ verts.T).T[:, [0, 2, 1]]
    faces, face_material, materials = [], [], []
    for texture, cutout, tris in submeshes:
        if texture == MASK_TEXTURE:
            continue
        materials.append(make_material(model_folder, texture, cutout))
        for tri in tris:
            faces.append((tri[0], tri[2], tri[1]))
            face_material.append(len(materials) - 1)
    mesh = bpy.data.meshes.new("Pulchra")
    mesh.from_pydata(world_verts.tolist(), [], faces)
    for material in materials:
        mesh.materials.append(material)
    uv_layer = mesh.uv_layers.new(name="UV")
    loop_vertices = np.zeros(len(mesh.loops), dtype=np.int64)
    mesh.loops.foreach_get("vertex_index", loop_vertices)
    uv_layer.data.foreach_set("uv", uvs[loop_vertices].astype(np.float32).ravel())
    mesh.polygons.foreach_set("material_index", np.array(face_material, dtype=np.int32))
    mesh.validate()
    body = bpy.data.objects.new("Pulchra", mesh)
    bpy.context.scene.collection.objects.link(body)
    groups = [body.vertex_groups.new(name=name) for name in short]
    for vertex, (indices, amounts) in enumerate(weights):
        for bone_index, amount in zip(indices, amounts):
            if amount > 0:
                groups[bone_index].add([vertex], amount, "REPLACE")
    body.parent = rig
    body.modifiers.new("Armature", "ARMATURE").object = rig
    return rig


def make_material(folder, texture, cutout):
    material = bpy.data.materials.new(texture)
    material.use_nodes = True
    nodes = material.node_tree.nodes
    shader = nodes.get("Principled BSDF")
    image = nodes.new("ShaderNodeTexImage")
    image.image = bpy.data.images.load(os.path.join(folder, texture))
    material.node_tree.links.new(image.outputs["Color"], shader.inputs["Base Color"])
    if cutout:
        material.node_tree.links.new(image.outputs["Alpha"], shader.inputs["Alpha"])
        if hasattr(material, "blend_method"):
            material.blend_method = "CLIP"
    return material


def build_spots(spots_path):
    with open(spots_path, encoding="utf8") as f:
        spots = json.load(f)
    for spot in spots:
        empty = bpy.data.objects.new("spot_" + spot["name"], None)
        empty.empty_display_type = "ARROWS"  # her forward is the green Y arrow
        empty.empty_display_size = 0.5
        empty.location = to_blender_point(spot["position"]).tolist()
        # Unity yaw turns +z towards +x; in Blender that is +y towards +x, a turn of -yaw about z.
        empty.rotation_euler = (0, 0, np.radians(-spot["yaw"]))
        empty["activity"] = spot["name"]
        bpy.context.scene.collection.objects.link(empty)
    return len(spots)


def carry_animation(old_path, rig):
    """Takes the old scene's actions, its rig's place and its active action. Bone names stay the same between models."""
    with bpy.data.libraries.load(old_path, link=False) as (source, target):
        target.actions = list(source.actions)
        target.objects = [name for name in source.objects if name == ARMATURE_NAME]
    old_rig = target.objects[0] if target.objects else None
    if old_rig is not None:
        # An appended object's world matrix is not evaluated until it is in a scene; its own channels are stored.
        rig.matrix_basis = old_rig.matrix_basis
        old_data = old_rig.animation_data
        if old_data is not None and old_data.action is not None:
            rig.animation_data_create()
            rig.animation_data.action = old_data.action
            if hasattr(old_data, "action_slot") and old_data.action_slot is not None:
                rig.animation_data.action_slot = rig.animation_data.action.slots[old_data.action_slot.identifier]
        armature = old_rig.data
        bpy.data.objects.remove(old_rig)
        if armature.users == 0:
            bpy.data.armatures.remove(armature)
    missing = set()
    for action in target.actions:
        action.use_fake_user = True  # an action no object plays would be dropped on save
        for layer in getattr(action, "layers", []):
            for strip in layer.strips:
                for bag in strip.channelbags:
                    for curve in bag.fcurves:
                        if curve.data_path.startswith("pose.bones[\""):
                            name = curve.data_path.split("\"")[1]
                            if name not in rig.pose.bones:
                                missing.add(name)
    return [a.name for a in target.actions], sorted(missing)


def main():
    args = sys.argv[sys.argv.index("--") + 1:]
    npz_path, model_folder, spots_path, output = args[:4]
    bpy.ops.wm.read_factory_settings(use_empty=True)
    count = build_hideout(npz_path)
    rig = build_her(model_folder)
    spots = build_spots(spots_path)
    bpy.context.scene.render.fps = 30
    carried, missing = carry_animation(args[4], rig) if len(args) > 4 else ([], [])
    bpy.ops.wm.save_as_mainfile(filepath=output)
    print("@@" + json.dumps({"hideout_objects": count, "spots": spots, "bones": len(rig.data.bones), "actions": carried,
                             "missing_bones": missing, "output": output}, ensure_ascii=False))


main()
