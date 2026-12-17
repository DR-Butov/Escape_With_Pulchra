"""Her weapon meshes (Pulchra_Weapon_*) and her mask (Pulchra_Mask) from the ZZZ FBX, on her armature, in a .blend.

Run headless from Blender 5.3:
  blender -b --factory-startup --python tools/make_zzz_props_blend.py -- <in.fbx> <texture folder> <out.blend>

The armature's 0.01 object scale is set to 1, as in tools/clean_zzz_fbx.py (its rest and the meshes are already in
metres). Every other mesh is dropped. Each material gets her maps from the texture folder: _D as base colour (its alpha
only for the transparent "_T" materials), _N through a normal map node, and _M and _A loaded beside them, unconnected,
since what their channels hold is not known yet. The images are packed, so the file stands alone. An existing output
is never overwritten.
"""
import os
import sys

import bpy
from mathutils import Vector

KEEP_PREFIXES = ("Pulchra_Weapon", "Pulchra_Mask")
MAPS = ("D", "N", "M", "A")


def stats(image):
    """Mean of each channel, to tell what a map holds."""
    px = list(image.pixels[:])
    n = len(px) // 4
    step = max(1, n // 20000)
    sums = [0.0] * 4
    count = 0
    for i in range(0, n, step):
        for c in range(4):
            sums[c] += px[i * 4 + c]
        count += 1
    return tuple(round(s / count, 3) for s in sums)


def load(folder, name, colour):
    path = os.path.join(folder, name)
    if not os.path.exists(path):
        return None
    image = bpy.data.images.load(path, check_existing=True)
    image.colorspace_settings.name = "sRGB" if colour else "Non-Color"
    image.pack()
    print(f"PROPS map {name} {image.size[0]}x{image.size[1]} channel means {stats(image)}")
    return image


def build_material(material, base, folder):
    """base: the map name without its suffix, e.g. Pulchra_Weapon_02."""
    material.use_nodes = True
    tree = material.node_tree
    tree.nodes.clear()
    out = tree.nodes.new("ShaderNodeOutputMaterial")
    out.location = (600, 0)
    shader = tree.nodes.new("ShaderNodeBsdfPrincipled")
    shader.location = (300, 0)
    tree.links.new(shader.outputs["BSDF"], out.inputs["Surface"])
    transparent = material.name.endswith("_T")
    y = 300
    for suffix in MAPS:
        image = load(folder, f"{base}_{suffix}.png", suffix == "D")
        if image is None:
            print(f"PROPS no {base}_{suffix}.png")
            continue
        node = tree.nodes.new("ShaderNodeTexImage")
        node.image = image
        node.label = f"_{suffix}"
        node.location = (-400, y)
        y -= 300
        if suffix == "D":
            tree.links.new(node.outputs["Color"], shader.inputs["Base Color"])
            if transparent:
                tree.links.new(node.outputs["Alpha"], shader.inputs["Alpha"])
        elif suffix == "N":
            normal = tree.nodes.new("ShaderNodeNormalMap")
            normal.location = (0, -200)
            tree.links.new(node.outputs["Color"], normal.inputs["Color"])
            tree.links.new(normal.outputs["Normal"], shader.inputs["Normal"])
    if transparent:
        material.surface_render_method = "BLENDED"
    shader.inputs["Roughness"].default_value = 0.6


def main():
    args = sys.argv[sys.argv.index("--") + 1:]
    src, folder, dst = (os.path.abspath(a) for a in args[:3])
    if os.path.exists(dst):
        raise SystemExit(f"{dst} exists; not overwritten")
    bpy.ops.wm.read_factory_settings(use_empty=True)
    bpy.ops.import_scene.fbx(filepath=src, automatic_bone_orientation=False)

    arm = next(o for o in bpy.data.objects if o.type == "ARMATURE")
    dropped = [o.name for o in bpy.data.objects if o.type == "MESH" and not o.name.startswith(KEEP_PREFIXES)]
    for name in dropped:
        bpy.data.objects.remove(bpy.data.objects[name])
    before = {b.name: (arm.matrix_world @ b.head_local).copy() for b in arm.data.bones}
    factor = arm.scale.x
    if not all(abs(s - factor) < 1e-6 for s in arm.scale):
        raise SystemExit(f"Non-uniform armature scale {tuple(arm.scale)}")
    arm.scale = (1.0, 1.0, 1.0)
    bpy.context.view_layer.update()
    worst = max((before[n] / factor - (arm.matrix_world @ b.head_local)).length for n, b in arm.data.bones.items())
    print(f"PROPS bone drift after the scale fix {worst:.6f} m")

    for material in {m for o in bpy.data.objects if o.type == "MESH" for m in o.data.materials if m}:
        # MAT_Pulchra_Weapon_2_T -> Pulchra_Weapon_02
        parts = material.name.replace("MAT_", "").split("_")
        number = next(p for p in parts if p.isdigit())
        build_material(material, f"Pulchra_Weapon_{int(number):02d}", folder)
    for image in [i for i in bpy.data.images if i.users == 0]:
        bpy.data.images.remove(image)
    for act in bpy.data.actions:
        act.use_fake_user = True

    meshes = [o for o in bpy.data.objects if o.type == "MESH"]
    for o in meshes:
        top = max((o.matrix_world @ Vector(c)).z for c in o.bound_box)
        print(f"PROPS kept {o.name}: {len(o.data.vertices)} vertices, materials {[m.name for m in o.data.materials]}, top {top:.3f} m")
    print("PROPS dropped", dropped)
    bpy.ops.wm.save_as_mainfile(filepath=dst, compress=True)
    print("PROPS saved", dst)


main()
