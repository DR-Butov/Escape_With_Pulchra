"""Builds the scene where the user places Burnice's glasses over the ESS "Crossbow" they replace in game.

Run headless from Blender 5.3:
  blender -b --factory-startup --python tools/make_berni_glasses_blend.py -- <abs crossbow json> <abs Berni_glasses.blend> <abs output .blend>

The crossbow json comes from tools/extract_eyewear.py (assets_private/eyewear/item_equipment_glasses_ess_LOD0_base.json):
its points are in the glasses model's root space, Unity's. In Blender a Unity point p is C p, C swapping y and z, so the
Crossbow's front looks along +Y, up is +Z. Its mesh is grey and not selectable; the object "Berni_glasses" is the
user's, appended from Berni_glasses.blend and first set on the Crossbow by its bounds (turned 180 degrees about Z: it
came facing -Y, as she stands). tools/export_berni_glasses.py writes Berni_glasses as it stands, in that root space.
In game the mod swaps the Crossbow's mesh for it on every Burnice's glasses, so wherever the game puts the Crossbow
(on the player, on her with the Crossbow's fit, on the ground, in the inspect window), it puts these.
"""
import json
import math
import sys

import bpy
from mathutils import Matrix, Vector


def main():
    crossbow_json, source_blend, output = sys.argv[sys.argv.index("--") + 1:][:3]
    for obj in list(bpy.data.objects):
        bpy.data.objects.remove(obj)
    scene = bpy.context.scene
    scene.unit_settings.length_unit = "CENTIMETERS"

    data = json.load(open(crossbow_json, encoding="utf8"))
    crossbow_points = []
    for part in data["parts"]:
        verts = [(x, z, y) for x, y, z in part["vertices"]]
        faces = [(t[0], t[2], t[1]) for m in part["materials"] for t in m["triangles"]]
        mesh = bpy.data.meshes.new(part["name"])
        mesh.from_pydata(verts, [], faces)
        mesh.validate()
        grey = bpy.data.materials.new("Crossbow grey")
        grey.diffuse_color = (0.5, 0.5, 0.5, 0.5)
        mesh.materials.append(grey)
        obj = bpy.data.objects.new("Crossbow_" + part["name"], mesh)
        obj.hide_select = True
        obj.display_type = "WIRE"
        scene.collection.objects.link(obj)
        crossbow_points += verts
    lo = Vector([min(p[i] for p in crossbow_points) for i in range(3)])
    hi = Vector([max(p[i] for p in crossbow_points) for i in range(3)])
    target = (lo + hi) / 2

    with bpy.data.libraries.load(source_blend, link=False) as (src, dst):
        dst.objects = list(src.objects)
    berni = next(o for o in dst.objects if o is not None and o.type == "MESH")
    scene.collection.objects.link(berni)
    berni.name = "Berni_glasses"
    # matrix_basis: a just-loaded object's matrix_world is not worked out yet (Dev Log 2026-11-29).
    world = [berni.matrix_basis @ v.co for v in berni.data.vertices]
    b_lo = Vector([min(p[i] for p in world) for i in range(3)])
    b_hi = Vector([max(p[i] for p in world) for i in range(3)])
    centre = (b_lo + b_hi) / 2
    berni.matrix_world = (Matrix.Translation(target) @ Matrix.Rotation(math.pi, 4, "Z")
                          @ Matrix.Translation(-centre) @ berni.matrix_basis)
    print("@@" + json.dumps({"crossbow_size_cm": [round((hi - lo)[i] * 100, 1) for i in range(3)],
                             "berni_size_cm": [round((b_hi - b_lo)[i] * 100, 1) for i in range(3)],
                             "target": [round(c, 4) for c in target]}))
    bpy.ops.wm.save_as_mainfile(filepath=output)


main()
