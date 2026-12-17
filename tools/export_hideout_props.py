"""Exports her things placed in the hideout (the "Props ..." collections of hideout_anim.blend) for the mod.

Run headless from Blender 5.3:
  blender -b assets_private/hideout/hideout_anim.blend --python tools/export_hideout_props.py -- <output folder>

Every mesh in a collection "Props <EAreaType> level <n>" (made by tools/add_hideout_levels.py) is written as it
stands in the scene, modifiers applied, for that area at that level; an object linked into several such collections
is written once for each. Its colour map and the ZZZ threshold and material maps go beside it as
hideout_prop_<map>.png, _a.png and _m.png, the names the mod's toon materials look for. Other things (the user's
own, game items) have only the colour map: the image feeding Base Color (2026-12-02). A material ending in "_T", or
one whose shader takes its alpha from a map (stickers), is cut out by the colour map's alpha; the others are opaque
(her other maps' alpha holds something else).

Space: the scene is the hideout's own (tools/build_hideout_blend.py), so a point p in Unity is C p, C swapping y and
z; C is a mirror, so triangle winding is flipped.

Format "PLPR" version 1, little endian (a string is an int byte length and UTF-8 bytes):
  int material count; per material: string colour map file, int cutout (1 or 0)
  int prop count; per prop: string name, string area (EAreaType name), int level,
    int vertex count; float3 positions (world, Unity); float3 normals; float2 uvs;
    int submesh count; per submesh: int material index, int index count, int indices
"""
import os
import re
import struct
import sys

import bpy

COLLECTION = re.compile(r"^Props (\w+) level (\d+)$")
MAPS = {"_D": "", "_A": "_a", "_M": "_m"}  # image node label -> suffix of the installed file


def text(value):
    data = value.encode("utf8")
    return struct.pack("<i", len(data)) + data


def to_unity(v):
    return (v[0], v[2], v[1])


STEMS = {}  # source of a colour map -> its stem, so two files of one name from two folders stay apart


def image_source(image):
    """One key for one picture: copies of a packed map (X_D.png.001, .002) are the same, and so are relative and
    absolute paths to one file."""
    if image.packed_file is not None:
        return "packed:" + re.sub(r"\.png.*$", "", image.name, flags=re.IGNORECASE)
    return os.path.normcase(os.path.normpath(bpy.path.abspath(image.filepath)))


def colour_image(material, labelled):
    """Her ZZZ materials label the colour map "_D". Others (the user's own things, Substance Painter exports, game
    items) do not: the image that feeds the shader's Base Color is taken, then one whose name ends in _D or BaseColor."""
    if "_D" in labelled:
        return labelled["_D"]
    for link in material.node_tree.links:
        if link.to_node.type == "BSDF_PRINCIPLED" and link.to_socket.name == "Base Color" \
                and link.from_node.type == "TEX_IMAGE" and link.from_node.image:
            return link.from_node.image
    for node in material.node_tree.nodes:
        if node.type == "TEX_IMAGE" and node.image and re.search(r"(_D|BaseColor)(\.png)?(\.\d+)?$", node.image.name, re.IGNORECASE):
            return node.image
    return None


def cut_out(material):
    """A "_T" material of hers, or one whose shader takes its alpha from a map (stickers)."""
    if material.name.split(".")[0].endswith("_T"):
        return 1
    for node in material.node_tree.nodes:
        if node.type == "BSDF_PRINCIPLED" and node.inputs["Alpha"].is_linked:
            return 1
    return 0


def copy_image(image, path):
    if image.packed_file is not None:
        with open(path, "wb") as f:
            f.write(image.packed_file.data)
    else:
        with open(bpy.path.abspath(image.filepath), "rb") as f, open(path, "wb") as out:
            out.write(f.read())


def write_maps(material, folder):
    """The material's maps beside the props; returns the colour map's file name."""
    labelled = {n.label: n.image for n in material.node_tree.nodes if n.type == "TEX_IMAGE" and n.image}
    colour = colour_image(material, labelled)
    if colour is None:
        raise SystemExit(f"@@ {material.name} has no colour map")
    source = image_source(colour)
    if source not in STEMS:
        base = re.sub(r"\.png.*$", "", colour.name, flags=re.IGNORECASE)
        base = re.sub(r"(_D|_BaseColor)$", "", base, flags=re.IGNORECASE).lower().replace("pulchra_", "")
        base = "hideout_prop_" + re.sub(r"[^a-z0-9_]+", "_", base).strip("_")
        stem, n = base, 2
        while stem in STEMS.values():
            stem, n = f"{base}_{n}", n + 1
        STEMS[source] = stem
    stem = STEMS[source]
    copy_image(colour, os.path.join(folder, stem + ".png"))
    for label, suffix in MAPS.items():
        image = labelled.get(label)
        if label != "_D" and image is not None:
            copy_image(image, os.path.join(folder, stem + suffix + ".png"))
    return stem + ".png"


def gather(obj, depsgraph, material_index):
    evaluated = obj.evaluated_get(depsgraph)
    mesh = evaluated.to_mesh()
    try:
        mesh.calc_loop_triangles()
        world = obj.matrix_world
        normal_matrix = world.to_3x3().inverted().transposed()
        uv_layer = mesh.uv_layers.active.data if mesh.uv_layers.active else None
        corner_normals = mesh.corner_normals
        positions, normals, uvs, lookup = [], [], [], {}
        submeshes = {}
        for tri in mesh.loop_triangles:
            slot = obj.material_slots[tri.material_index].material if tri.material_index < len(obj.material_slots) else None
            if slot is None:
                continue
            target = submeshes.setdefault(material_index(slot), [])
            corners = []
            for loop in tri.loops:
                v = mesh.loops[loop].vertex_index
                n = (normal_matrix @ corner_normals[loop].vector).normalized()
                uv = uv_layer[loop].uv if uv_layer else (0.0, 0.0)
                key = (v, round(uv[0], 5), round(uv[1], 5), round(n.x, 4), round(n.y, 4), round(n.z, 4))
                if key not in lookup:
                    lookup[key] = len(positions)
                    positions.append(to_unity(world @ mesh.vertices[v].co))
                    normals.append(to_unity(n))
                    uvs.append((uv[0], uv[1]))
                corners.append(lookup[key])
            # The mirror into Unity flips the winding.
            target.extend((corners[0], corners[2], corners[1]))
        return positions, normals, uvs, submeshes
    finally:
        evaluated.to_mesh_clear()


def main():
    folder = os.path.abspath(sys.argv[sys.argv.index("--") + 1])
    os.makedirs(folder, exist_ok=True)
    depsgraph = bpy.context.evaluated_depsgraph_get()
    materials, material_ids = [], {}

    # Copies of a material (MAT_X.001, .002 from duplicating a thing) become one: same maps, same cutout.
    def material_index(material):
        if material.name not in material_ids:
            entry = (write_maps(material, folder), cut_out(material))
            if entry not in materials:
                materials.append(entry)
            material_ids[material.name] = materials.index(entry)
        return material_ids[material.name]

    props = []
    for coll in bpy.data.collections:
        match = COLLECTION.match(coll.name)
        if not match:
            continue
        for obj in coll.objects:
            if obj.type != "MESH":
                continue
            positions, normals, uvs, submeshes = gather(obj, depsgraph, material_index)
            props.append((obj.name, match.group(1), int(match.group(2)), positions, normals, uvs, submeshes))
            print(f"@@ prop {obj.name} for {match.group(1)} level {match.group(2)}: {len(positions)} vertices, "
                  f"{sum(len(i) for i in submeshes.values()) // 3} triangles")

    out = bytearray(b"PLPR" + struct.pack("<i", 1))
    out += struct.pack("<i", len(materials))
    for file, cutout in materials:
        out += text(file) + struct.pack("<i", cutout)
    out += struct.pack("<i", len(props))
    for name, area, level, positions, normals, uvs, submeshes in props:
        out += text(name) + text(area) + struct.pack("<ii", level, len(positions))
        for values in (positions, normals, uvs):
            for value in values:
                out += struct.pack("<%df" % len(value), *value)
        out += struct.pack("<i", len(submeshes))
        for index, indices in submeshes.items():
            out += struct.pack("<ii", index, len(indices)) + struct.pack("<%di" % len(indices), *indices)
    path = os.path.join(folder, "hideout_props.bin")
    with open(path, "wb") as f:
        f.write(out)
    print(f"@@ wrote {path}: {len(props)} props, {len(materials)} materials {materials}, {len(out)} bytes")


main()
