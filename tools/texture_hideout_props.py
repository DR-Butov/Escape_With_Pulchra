"""Gives props the user copied from the hideout their game UVs and colour map, in hideout_anim.blend (saved in place).

Run headless from Blender 5.3, on a backed-up scene:
  blender -b assets_private/hideout/hideout_anim.blend --python tools/texture_hideout_props.py -- <abs folder>

The folder holds what tools/extract_hideout_object.py wrote: <name>.npz and <material>_D.png. Every object in a
"Props ..." collection whose "unity_path" ends in <name> and whose mesh has no UVs gets the game's UVs on its own
mesh (the topology must match; moved vertices are kept, as the user shortened a shelf) and a material with that
colour map on Base Color, so tools/export_hideout_props.py can export it. The object's own placement is kept.
"""
import json
import os
import re
import sys

import bpy
import numpy as np


def main():
    folder = os.path.abspath(sys.argv[sys.argv.index("--") + 1])
    sources = {f[:-4]: os.path.join(folder, f) for f in os.listdir(folder) if f.endswith(".npz")}
    built = {}
    done = []
    for coll in bpy.data.collections:
        if not re.match(r"^Props \w+ level \d+$", coll.name):
            continue
        for obj in coll.objects:
            path = obj.get("unity_path")
            if obj.type != "MESH" or not path or obj.data.uv_layers:
                continue
            stem = re.sub(r"[^\w.-]+", "_", path.rsplit("/", 1)[-1])
            if stem not in sources:
                print(f"@@ {obj.name}: nothing extracted for {path}")
                continue
            data = np.load(sources[stem])
            info = json.loads(str(data["info"]))
            tris = data["triangles"][:, [0, 2, 1]]
            uvs = data["uvs"]
            mesh = obj.data
            # The user may have moved vertices (the shelf was shortened): only the topology must be the game's.
            mesh.calc_loop_triangles()
            mine = sorted(tuple(sorted(t.vertices)) for t in mesh.loop_triangles)
            game = sorted(tuple(sorted(t)) for t in tris.tolist())
            if len(mesh.vertices) != len(uvs) or mine != game:
                print(f"@@ {obj.name}: its mesh is not the extracted one's topology, left as it is")
                continue
            if mesh.users > 1:
                mesh = obj.data = mesh.copy()
            layer = mesh.uv_layers.new(name="UVMap")
            for loop in mesh.loops:
                layer.data[loop.index].uv = uvs[loop.vertex_index].tolist()
            if stem not in built:
                material = bpy.data.materials.new(info["material"])
                material.use_nodes = True
                nodes = material.node_tree.nodes
                bsdf = next(n for n in nodes if n.type == "BSDF_PRINCIPLED")
                # A game material without _MainTex gives no map: the material stays plain, and the exporter says so.
                if info["texture"]:
                    image = nodes.new("ShaderNodeTexImage")
                    image.image = bpy.data.images.load(os.path.join(folder, info["texture"]))
                    material.node_tree.links.new(image.outputs["Color"], bsdf.inputs["Base Color"])
                else:
                    print(f"@@ {info['material']} has no colour map in the game; {obj.name} gets a plain material")
                built[stem] = material
            mesh.materials.clear()
            mesh.materials.append(built[stem])
            done.append(obj.name)
    print("@@" + json.dumps({"textured": done}))
    bpy.ops.wm.save_mainfile()


main()
