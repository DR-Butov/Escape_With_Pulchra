"""Exports her ZZZ model and clips for the hideout from pulchra_zzz.blend (made by clean_zzz_fbx.py).

Run headless from Blender 5.3:
  blender -b assets_private/zzz/pulchra_zzz.blend --python tools/export_zzz_hideout.py -- <texture folder> <output folder>

Writes into the output folder, which must not hold the files yet:
  pulchra_hideout.mesh   her body and face on her own ZZZ skeleton; no mask, no hair-shadow mesh;
  pulchra_hideout.anim   her loops (see CLIPS), travel taken out;
  hideout_*.png          the diffuse textures the mesh names.

Her own space is Unity's (y up, left-handed), origin between her feet on the floor, facing +z. In Blender she
faces -y, so world is first turned 180 degrees about z (H), then taken to Unity with C, which swaps y and z.
A point p becomes C H p; a bone matrix M (world) becomes C H M C, as tools/export_hideout_anims.py does. C is a
mirror, so triangle winding is flipped. The skinning works out: (C H M C)(C H R C)^-1 (C H p) = C H M R^-1 p.

Mesh format "PLHM" version 1, little endian (a string is an int byte length and UTF-8 bytes):
  int bone count; per bone: string path ("Bip001/Bip001 Pelvis/..."), float[16] bind pose row-major
  int vertex count; float3 positions; float3 normals; float2 uvs; per vertex int4 bone indices, float4 weights
  int submesh count; per submesh: string texture file, int index count, int indices
  int shape count; per shape: string name, float3 offset per vertex

Clips: "PLAN" version 2, as version 1 (export_hideout_anims.py) but with a float after the anchor yaw, the clip's own
travel speed in m/s (taken out of it, so the mod can play it at the pace she moves), and per bone and frame
float3 position, float4 rotation, float3 scale. Her ZZZ helper bones (Skn_*) scale to keep elbows and knees full.
"""
import os
import shutil
import struct
import sys

import bpy
import numpy as np
from mathutils import Matrix, Vector

MESHES = ("Pulchra_Body", "Pulchra_Face")
CLIPS = {  # action suffix -> clip name
    "MainCity_Walk_Loop": "Walk",
    "MainCity_Idle01_Loop": "Idle",
}
TEXTURES = {  # Blender image name -> installed file
    "Pulchra_Body_Map1_D.png": "hideout_body1.png",
    "Pulchra_Body_Map2_D.png": "hideout_body2.png",
    "Pulchra_Face_D.png": "hideout_face.png",
}
MAX_INFLUENCES = 4
C = Matrix(((1, 0, 0, 0), (0, 0, 1, 0), (0, 1, 0, 0), (0, 0, 0, 1)))
H = Matrix.Rotation(np.pi, 4, "Z")
TO_UNITY = C @ H
LOOP_TOLERANCE = 0.002
TRAVEL_BONE = "Bip001"  # carries her travel in the town clips
STRIDE = 10


def text(value):
    data = value.encode("utf8")
    return struct.pack("<i", len(data)) + data


def matrix_bytes(m):
    return struct.pack("<16f", *[m[r][c] for r in range(4) for c in range(4)])


def bone_paths(arm):
    paths = {}
    for bone in arm.data.bones:
        chain = []
        b = bone
        while b is not None:
            chain.append(b.name)
            b = b.parent
        paths[bone.name] = "/".join(reversed(chain))
    # Parents first: the mod builds and writes them in this order.
    return sorted(paths.items(), key=lambda kv: kv[1].count("/"))


def texture_of(material):
    for node in material.node_tree.nodes:
        if node.type == "TEX_IMAGE" and node.image is not None:
            name = node.image.name
            for source in TEXTURES:
                if name.startswith(source):
                    return source
    raise SystemExit(f"No known texture on material {material.name}")


def gather_mesh(arm, bone_index):
    positions, normals, uvs, weights = [], [], [], []
    submeshes = {}  # texture -> triangle list
    shapes = {}
    for name in MESHES:
        obj = bpy.data.objects[name]
        mesh = obj.data
        to_unity = TO_UNITY @ obj.matrix_world
        rot = to_unity.to_3x3()
        normal_matrix = rot.inverted().transposed()
        uv_layer = mesh.uv_layers.active.data
        mesh.calc_loop_triangles()
        groups = {g.index: g.name for g in obj.vertex_groups}
        keys = mesh.shape_keys.key_blocks if mesh.shape_keys else []
        basis = keys[0] if len(keys) else None
        index_of = {}
        first = len(positions)
        local_keys = []
        for tri in mesh.loop_triangles:
            texture = texture_of(mesh.materials[tri.material_index])
            out = []
            for loop in tri.loops:
                v = mesh.loops[loop].vertex_index
                n = mesh.corner_normals[loop].vector
                uv = uv_layer[loop].uv
                key = (v, round(uv.x, 5), round(uv.y, 5), round(n.x, 4), round(n.y, 4), round(n.z, 4))
                if key not in index_of:
                    index_of[key] = len(positions)
                    local_keys.append(v)
                    positions.append(to_unity @ mesh.vertices[v].co)
                    normals.append((normal_matrix @ n).normalized())
                    uvs.append((uv.x, uv.y))
                    influences = []
                    for g in mesh.vertices[v].groups:
                        bone = groups.get(g.group)
                        if bone in bone_index and g.weight > 0:
                            influences.append((bone_index[bone], g.weight))
                    influences.sort(key=lambda x: -x[1])
                    influences = influences[:MAX_INFLUENCES]
                    total = sum(w for _, w in influences)
                    if total <= 0:
                        raise SystemExit(f"{name}: vertex {v} has no bone weight")
                    influences = [(i, w / total) for i, w in influences]
                    influences += [(0, 0.0)] * (MAX_INFLUENCES - len(influences))
                    weights.append(influences)
                out.append(index_of[key])
            # C mirrors: flip the winding.
            submeshes.setdefault(texture, []).extend((out[0], out[2], out[1]))
        for kb in keys[1:]:
            offsets = shapes.setdefault(kb.name, {})
            for i, v in enumerate(local_keys):
                d = kb.data[v].co - basis.data[v].co
                if d.length_squared > 0:
                    offsets[first + i] = rot @ d
    return positions, normals, uvs, weights, submeshes, shapes


def write_mesh(path, bones, rest, positions, normals, uvs, weights, submeshes, shapes):
    with open(path, "wb") as f:
        f.write(b"PLHM" + struct.pack("<ii", 1, len(bones)))
        for (name, bone_path), m in zip(bones, rest):
            f.write(text(bone_path) + matrix_bytes(m.inverted()))
        n = len(positions)
        f.write(struct.pack("<i", n))
        f.write(np.array([tuple(p) for p in positions], dtype="<f4").tobytes())
        f.write(np.array([tuple(v) for v in normals], dtype="<f4").tobytes())
        f.write(np.array(uvs, dtype="<f4").tobytes())
        for influences in weights:
            f.write(struct.pack("<4i", *[i for i, _ in influences]))
            f.write(struct.pack("<4f", *[w for _, w in influences]))
        f.write(struct.pack("<i", len(submeshes)))
        for texture, tris in submeshes.items():
            f.write(text(TEXTURES[texture]) + struct.pack("<i", len(tris)) + np.array(tris, dtype="<i4").tobytes())
        f.write(struct.pack("<i", len(shapes)))
        for name, offsets in shapes.items():
            data = np.zeros((n, 3), dtype="<f4")
            for i, d in offsets.items():
                data[i] = tuple(d)
            f.write(text(name) + data.tobytes())


def export_clip(arm, action, clip_name, bones):
    arm.animation_data.action = action
    arm.animation_data.action_slot = action.slots[0]
    scene = bpy.context.scene
    fps = scene.render.fps / scene.render.fps_base
    start, end = (int(round(f)) for f in action.frame_range)
    frames, warnings = [], set()
    root = next(i for i, (name, _) in enumerate(bones) if name == TRAVEL_BONE)
    roots = []
    for frame in range(start, end + 1):
        scene.frame_set(frame)
        mats = []
        for name, _ in bones:
            pb = arm.pose.bones[name]
            mats.append(TO_UNITY @ arm.matrix_world @ pb.matrix @ C)
        roots.append(mats[root].to_translation())
        frames.append(mats)
    # Travel: the root's flat move from the first frame to the last, taken out evenly. Bones that stay put in the
    # world (her weapon's, held nowhere in town) keep their place.
    travel = roots[-1] - roots[0]
    travel.y = 0
    count = len(frames)
    duration = (count - 1) / fps
    travels = []
    for b in range(len(bones)):
        own = frames[-1][b].to_translation() - frames[0][b].to_translation()
        own.y = 0
        travels.append((own - travel).length < 0.1 * travel.length + 1e-4)
    values = []
    for i, mats in enumerate(frames):
        shift = travel * (i / (count - 1))
        row = []
        for b, m in enumerate(mats):
            p = m.to_translation() - (shift if travels[b] else Vector())
            q = m.to_3x3().normalized().to_quaternion()
            s = m.to_scale()
            row.extend((p.x, p.y, p.z, q.x, q.y, q.z, q.w, s.x, s.y, s.z))
        values.append(row)
    arr = np.array(values, dtype="<f4")
    # Quaternions may differ only in sign at the ends; compare positions for the warning.
    pos = arr.reshape(count, len(bones), STRIDE)[:, :, :3]
    if np.abs(pos[0] - pos[-1]).max() > LOOP_TOLERANCE:
        worst = int(np.abs(pos[0] - pos[-1]).max(axis=1).argmax())
        warnings.add(f"last frame differs from the first by up to {np.abs(pos[0] - pos[-1]).max():.3f} m ({bones[worst][0]})")
    still = [bones[b][0] for b in range(len(bones)) if not travels[b]]
    if still:
        warnings.add(f"{len(still)} bones stay put in the world, travel kept: {still[:4]}")
    speed = travel.length / duration if duration > 0 else 0.0
    # Her facing must be the travel direction (+z), else the walk would slide sideways.
    if travel.length > 0.05 and travel.normalized().z < 0.98:
        warnings.add(f"travel is not along her facing: {tuple(round(x, 3) for x in travel.normalized())}")
    out = text(clip_name) + struct.pack("<fi", fps, count) + struct.pack("<5f", 0, 0, 0, 0, speed)
    out += struct.pack("<i", len(bones)) + b"".join(text(p) for _, p in bones)
    out += arr.tobytes()
    return out, {"name": clip_name, "frames": count, "fps": fps, "speed": round(speed, 3), "warnings": sorted(warnings)}


def main():
    args = sys.argv[sys.argv.index("--") + 1:]
    texture_folder, output = os.path.abspath(args[0]), os.path.abspath(args[1])
    os.makedirs(output, exist_ok=True)
    targets = ["pulchra_hideout.mesh", "pulchra_hideout.anim"] + list(TEXTURES.values())
    existing = [t for t in targets if os.path.exists(os.path.join(output, t))]
    if existing:
        raise SystemExit(f"Already in {output}: {existing}; not overwritten")
    arm = next(o for o in bpy.data.objects if o.type == "ARMATURE")
    if any(abs(s - 1) > 1e-6 for s in arm.scale):
        raise SystemExit(f"Armature scale {tuple(arm.scale)}: run clean_zzz_fbx.py first")
    bones = bone_paths(arm)
    bone_index = {name: i for i, (name, _) in enumerate(bones)}

    # Rest pose, with no action, for the bind poses.
    actions = arm.animation_data.action if arm.animation_data else None
    arm.animation_data.action = None
    for pb in arm.pose.bones:
        pb.matrix_basis = Matrix.Identity(4)
    bpy.context.view_layer.update()
    rest = [TO_UNITY @ arm.matrix_world @ arm.data.bones[name].matrix_local @ C for name, _ in bones]

    positions, normals, uvs, weights, submeshes, shapes = gather_mesh(arm, bone_index)
    ys = [p.y for p in positions]
    zs = [p.z for p in positions]
    print(f"EXPORT mesh {len(positions)} vertices, {sum(len(t) for t in submeshes.values()) // 3} triangles, "
          f"{len(submeshes)} submeshes, {len(shapes)} shapes, height {min(ys):.3f}..{max(ys):.3f}, depth {min(zs):.3f}..{max(zs):.3f}")
    write_mesh(os.path.join(output, "pulchra_hideout.mesh"), bones, rest, positions, normals, uvs, weights, submeshes, shapes)

    clips = []
    for suffix, clip_name in CLIPS.items():
        action = next((a for a in bpy.data.actions if a.name.startswith(arm.name + "|") and a.name.split("|")[1].endswith(suffix)), None)
        if action is None:
            raise SystemExit(f"No action for {suffix}")
        clips.append(export_clip(arm, action, clip_name, bones))
    arm.animation_data.action = actions
    with open(os.path.join(output, "pulchra_hideout.anim"), "wb") as f:
        f.write(b"PLAN" + struct.pack("<ii", 2, len(clips)))
        for data, _ in clips:
            f.write(data)
    for _, info in clips:
        print("EXPORT clip", info)

    for source, target in TEXTURES.items():
        shutil.copyfile(os.path.join(texture_folder, source), os.path.join(output, target))
    print("EXPORT written to", output)


main()
