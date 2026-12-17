"""Exports Burnice's glasses, placed over the ESS "Crossbow" in berni_glasses_fit.blend, for the mod.

Run headless from Blender 5.3:
  blender -b assets_private/berni_glasses/berni_glasses_fit.blend --python tools/export_berni_glasses.py -- <abs output folder>

Writes berni_glasses.mesh, berni_glasses.png (the colour map of its material) and berni_glasses_n.png (its normal
map, when there is one) into the folder; all go into the
plugin's items folder. The object "Berni_glasses" is written as it stands, modifiers applied, in the Crossbow model's
root space (tools/make_berni_glasses_blend.py): a Blender point p is Unity's C p, C swapping y and z, a mirror, so
triangle winding is flipped.

The lenses (triangles whose colour in her map is red-orange) are a second submesh, for the Crossbow's glass material.

Format "PLGL" version 2, little endian (version 1 had one submesh and no count):
  int vertex count; float3 positions; float3 normals; float2 uvs;
  int submesh count (2: frame, lenses); per submesh: int index count, int indices
"""
import os
import re
import struct
import sys

import bpy
import numpy as np

OBJECT = "Berni_glasses"


def colour_image(obj):
    for slot in obj.material_slots:
        material = slot.material
        if material is None or material.node_tree is None:
            continue
        for link in material.node_tree.links:
            if link.to_socket.name == "Base Color" and link.from_node.type == "TEX_IMAGE" and link.from_node.image:
                return link.from_node.image
        for node in material.node_tree.nodes:
            if node.type == "TEX_IMAGE" and node.image:
                return node.image
    return None


def copy(image, target):
    if image.packed_file is not None:
        with open(target, "wb") as f:
            f.write(image.packed_file.data)
    else:
        with open(bpy.path.abspath(image.filepath), "rb") as f, open(target, "wb") as dst:
            dst.write(f.read())


def main():
    folder = os.path.abspath(sys.argv[sys.argv.index("--") + 1])
    os.makedirs(folder, exist_ok=True)
    obj = bpy.data.objects.get(OBJECT)
    if obj is None or obj.type != "MESH":
        raise SystemExit(f"@@ no mesh object named {OBJECT}")
    depsgraph = bpy.context.evaluated_depsgraph_get()
    evaluated = obj.evaluated_get(depsgraph)
    mesh = evaluated.to_mesh()
    mesh.calc_loop_triangles()
    world = obj.matrix_world
    normal_matrix = world.to_3x3().inverted().transposed()
    uv_layer = mesh.uv_layers.active.data if mesh.uv_layers.active else None
    image = colour_image(obj)
    if image is None:
        raise SystemExit("@@ Berni_glasses has no colour map")
    width, height = image.size
    pixels = np.array(image.pixels[:], dtype=np.float32).reshape(height, width, 4)
    positions, normals, uvs, lookup = [], [], [], {}
    submeshes = ([], [])  # frame, lenses
    for tri in mesh.loop_triangles:
        # A lens is red-orange in her map; the frame is dark grey and the arms beige.
        u = sum(uv_layer[loop].uv[0] for loop in tri.loops) / 3 if uv_layer else 0.0
        v = sum(uv_layer[loop].uv[1] for loop in tri.loops) / 3 if uv_layer else 0.0
        r, g, b, _ = pixels[min(height - 1, max(0, int(v % 1.0 * height))), min(width - 1, max(0, int(u % 1.0 * width)))]
        lens = r > 0.45 and g < 0.35 and r - g > 0.25
        corners = []
        for loop in tri.loops:
            v = mesh.loops[loop].vertex_index
            n = (normal_matrix @ mesh.corner_normals[loop].vector).normalized()
            uv = uv_layer[loop].uv if uv_layer else (0.0, 0.0)
            key = (v, round(uv[0], 5), round(uv[1], 5), round(n.x, 4), round(n.y, 4), round(n.z, 4))
            if key not in lookup:
                lookup[key] = len(positions)
                p = world @ mesh.vertices[v].co
                positions.append((p.x, p.z, p.y))
                normals.append((n.x, n.z, n.y))
                uvs.append((uv[0], uv[1]))
            corners.append(lookup[key])
        submeshes[1 if lens else 0].extend((corners[0], corners[2], corners[1]))
    evaluated.to_mesh_clear()
    out = bytearray(b"PLGL" + struct.pack("<ii", 2, len(positions)))
    for values in (positions, normals, uvs):
        for value in values:
            out += struct.pack("<%df" % len(value), *value)
    out += struct.pack("<i", len(submeshes))
    for indices in submeshes:
        out += struct.pack("<i", len(indices)) + struct.pack("<%di" % len(indices), *indices)
    with open(os.path.join(folder, "berni_glasses.mesh"), "wb") as f:
        f.write(out)
    copy(image, os.path.join(folder, "berni_glasses.png"))
    # Her normal map beside the colour map (ZZZ keeps the normal in R and G, B holds something else and A is 1, which
    # Unity's normal unpacking reads as it is): an image named _N in the material, or the file next to the colour map.
    normal = next((n.image for s in obj.material_slots if s.material and s.material.node_tree
                   for n in s.material.node_tree.nodes
                   if n.type == "TEX_IMAGE" and n.image and re.search(r"_N(\.png)?(\.\d+)?$", n.image.name, re.IGNORECASE)), None)
    normal_target = os.path.join(folder, "berni_glasses_n.png")
    if normal is not None:
        copy(normal, normal_target)
    elif image.packed_file is None:
        beside = re.sub(r"_D(\.png)$", r"_N\1", bpy.path.abspath(image.filepath), flags=re.IGNORECASE)
        if beside != bpy.path.abspath(image.filepath) and os.path.exists(beside):
            with open(beside, "rb") as f, open(normal_target, "wb") as dst:
                dst.write(f.read())
    print(f"@@ normal map: {os.path.exists(normal_target)}")
    xs = [p[0] for p in positions]
    print(f"@@ wrote berni_glasses.mesh: {len(positions)} vertices, frame {len(submeshes[0]) // 3} triangles, "
          f"lenses {len(submeshes[1]) // 3} triangles, width {max(xs) - min(xs):.3f} m; colour map {image.name}")


main()
