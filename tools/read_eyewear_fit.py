"""Reads the user's glasses from the eyewear scene into the files the mod uses to place them on her.

  blender -b assets_private/eyewear_fit_all.blend --python tools/read_eyewear_fit.py -- <pulchra.mesh> <out folder> [--check]
Every object with a "key" property is a pair of glasses; only where the object stands counts (moved, turned, scaled),
edits of its vertices do not reach the game. Pairs placed over 0.5 mm from where the game puts them get a <key>.fit;
the files of the others are removed from <out folder>. With --check nothing is written.
"""
import json
import os
import sys

import bpy
import numpy as np

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import eyewear_fit  # noqa: E402
from make_backpack_blend import read_model  # noqa: E402


def main():
    args = sys.argv[sys.argv.index("--") + 1:]
    model, out = args[:2]
    check = "--check" in args
    bones, binds = read_model(model)[:2]
    head = eyewear_fit.head_rest(bones, binds)
    report = []
    for obj in bpy.data.objects:
        if "key" not in obj:
            continue
        local = np.linalg.inv(head) @ eyewear_fit.from_blender(np.array(obj.matrix_world))
        moved = eyewear_fit.difference(local, eyewear_fit.GAME)
        changed = moved > 0.5
        eyewear_fit.decompose(local)  # refuses mirrored or sheared glasses before anything is written
        report.append({"object": obj.name, "key": obj["key"], "changed": changed, "max_mm": round(moved, 1)})
        path = os.path.join(out, obj["key"] + ".fit")
        if check:
            continue
        if changed:
            eyewear_fit.write(path, local)
        elif os.path.exists(path):
            os.remove(path)  # back where the game puts them
    print("@@", json.dumps([r for r in report if r["changed"]], ensure_ascii=False))
    print("@@", json.dumps({"glasses": len(report), "changed": sum(r["changed"] for r in report), "written": not check}))


main()
