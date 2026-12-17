"""Says what the user changed in the backpack scene, without writing anything.

  blender -b assets_private/backpack_fit.blend --python tools/inspect_backpack_fit.py -- <backpack>_map.json
"""
import json
import sys

import bpy
import numpy as np

m = json.load(open(sys.argv[sys.argv.index("--") + 1], encoding="utf8"))
obj = bpy.data.objects["Backpack"]
print("@@ object location", tuple(round(x, 4) for x in obj.location), "rotation", tuple(round(x, 4) for x in obj.rotation_euler),
      "scale", tuple(round(x, 4) for x in obj.scale), "parent", obj.parent.name if obj.parent else None)
print("@@ modifiers", [(md.name, md.type, md.show_viewport) for md in obj.modifiers])
print("@@ shape keys", [k.name for k in obj.data.shape_keys.key_blocks] if obj.data.shape_keys else None)
skeleton = bpy.data.objects["Skeleton"]
posed = [b.name for b in skeleton.pose.bones if not np.allclose(np.array(b.matrix_basis), np.eye(4), atol=1e-5)]
print("@@ skeleton", tuple(round(x, 4) for x in skeleton.location), "posed bones", posed)
co = np.array([v.co for v in obj.data.vertices])
print("@@ vertices", len(co), "expected", m["vertices"])
if len(co) == m["vertices"]:
    world = np.array(obj.matrix_world)
    placed = co @ world[:3, :3].T + world[:3, 3]
    moved = np.linalg.norm(placed - np.array(m["shown"]), axis=1)
    mesh_moved = np.linalg.norm(co - np.array(m["shown"]), axis=1)
    print("@@ moved in the world: max cm", round(moved.max() * 100, 2), "over 1 mm:", int((moved > 0.001).sum()),
          "median cm", round(float(np.median(moved)) * 100, 2))
    print("@@ moved in the mesh only: max cm", round(mesh_moved.max() * 100, 2), "over 1 mm:", int((mesh_moved > 0.001).sum()))
    shift = placed - np.array(m["shown"])
    print("@@ mean shift cm", (shift.mean(0) * 100).round(2))
