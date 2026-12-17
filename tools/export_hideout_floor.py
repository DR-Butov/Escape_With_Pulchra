"""Exports the floor she may walk on in the hideout, drawn by hand in the animation scene, for the mod's navmesh.

Usage:
  blender -b assets_private/hideout/hideout_anim.blend --python tools/export_hideout_floor.py -- <output hideout_floor.bin> [object]

The floor is the mesh object named NavFloor (or the object given: NavFloor1 for hideout_floor.bin, the hideout until
the emergency wall is fully cleared, NavFloor2 for hideout_floor_open.bin, after): faces over the floor where she may walk, drawn over the hideout geometry
of the scene. It need not be exact: the navmesh keeps her a body's radius from its edges and from walls, and the
colliders of furniture still stand on it. Holes and separate pieces are fine, and so are sloped faces for stairs or
ramps (up to 35 degrees). Modifiers and the object's transform are applied.

Space: Blender z up becomes Unity y up by swapping y and z (C), as for the animations.

File format "PLNF" version 1, little endian:
  int vertex count, vertex count x float3 (Unity), int index count, index count x int (triangles).
"""
import struct
import sys

import bpy

OBJECT = "NavFloor"


def main():
    args = sys.argv[sys.argv.index("--") + 1:]
    output = args[0]
    name = args[1] if len(args) > 1 else OBJECT
    obj = bpy.data.objects.get(name)
    if obj is None or obj.type != "MESH":
        raise SystemExit(f"@@ no mesh object named {name} in the scene")
    evaluated = obj.evaluated_get(bpy.context.evaluated_depsgraph_get())
    mesh = evaluated.to_mesh()
    mesh.calc_loop_triangles()
    world = obj.matrix_world
    vertices = []
    for v in mesh.vertices:
        p = world @ v.co
        vertices.append((p.x, p.z, p.y))
    indices = [i for tri in mesh.loop_triangles for i in tri.vertices]
    area = sum(tri.area for tri in mesh.loop_triangles)
    with open(output, "wb") as f:
        f.write(b"PLNF" + struct.pack("<ii", 1, len(vertices)))
        for p in vertices:
            f.write(struct.pack("<3f", *p))
        f.write(struct.pack("<i", len(indices)))
        f.write(struct.pack(f"<{len(indices)}i", *indices))
    evaluated.to_mesh_clear()
    xs = [p[0] for p in vertices]
    zs = [p[2] for p in vertices]
    ys = [p[1] for p in vertices]
    print(f"@@ {OBJECT}: {len(vertices)} vertices, {len(indices) // 3} triangles, about {area:.0f} m2 (unscaled), "
          f"x {min(xs):.1f}..{max(xs):.1f}, y {min(ys):.2f}..{max(ys):.2f}, z {min(zs):.1f}..{max(zs):.1f} (Unity)")


if __name__ == "__main__":
    main()
