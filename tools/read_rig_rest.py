"""Writes PulchraRig's rest bone positions from the hideout animation scene, for export_pulchra.py.

  blender -b assets_private/hideout/hideout_anim.blend --python tools/read_rig_rest.py -- assets_private/hideout/rig_rest.json

The user may move bones of the rig in Edit Mode, without moving the mesh, to put her joints where her body bends
(2026-11-16: knees, ankles, toes). The export then moves those joints in her bind poses and in game. Positions are in
the rig's own space (Blender axes, the rig built upright by build_hideout_blend.py); the export turns them back.
"""
import json
import sys

import bpy

RIG = "PulchraRig"


def main():
    out = sys.argv[sys.argv.index("--") + 1]
    rig = bpy.data.objects[RIG]
    paths = json.loads(rig["unity_bone_paths"])
    # In the rig object's own space: the object itself stands wherever the hideout scene put it.
    data = {b.name: {"path": paths.get(b.name), "head": list(b.head_local)} for b in rig.data.bones}
    with open(out, "w", encoding="utf8") as f:
        json.dump(data, f, ensure_ascii=False, indent=1)
    print(f"@@{len(data)} bones written to {out}")


main()
