"""Makes a separate .blend for sculpting her shape keys (Blink first), so Жены.blend stays untouched.

Run headless from Blender 5.2 with the model's .blend open:
  blender -b Models/Жены.blend --factory-startup --python tools/make_shape_blend.py -- <output.blend>

Each face mesh of Pulchra is copied with its own mesh data, so the vertex order is the source's, and placed where it
stands in Жены.blend. The armature modifier is dropped: she is shown in her rest shape, the basis the export reads
keys from. Each copy gets a `Basis` key and an empty `Blink` key. The rest of her head is put in as a reference that
cannot be selected.

export_pulchra.py takes keys named in its SHAPE_KEYS from this file by object name: by vertex index when the count
matches, by basis position when vertices were merged. So: do not rename the objects, add vertices or move the basis. An existing output is never overwritten.
"""
import os
import sys

import bpy

ARMATURE = "Armature.001"
# Meshes the keys are made on: face, lashes, eye whites, iris, highlights, eye shadow, brows.
FACE = ("颜", "睫", "白目", "目", "目光", "目影", "眉")
# Shown around them for reference only.
REFERENCE = ("毛1", "毛1_2", "毛2", "毛3", "口线", "口舌", "齿", "体")
NEW_KEYS = ("Blink",)


def main():
    output = os.path.abspath(sys.argv[sys.argv.index("--") + 1])
    if os.path.exists(output):
        raise SystemExit(f"{output} exists; not overwritten")
    arm = bpy.data.objects[ARMATURE]
    sources = {o.name: o for o in bpy.data.objects
               if o.type == "MESH" and any(m.type == "ARMATURE" and m.object == arm for m in o.modifiers)}
    missing = [n for n in FACE if n not in sources]
    if missing:
        raise SystemExit(f"Missing face meshes: {missing}")
    for name in FACE:
        if sources[name].data.shape_keys is not None:
            raise SystemExit(f"{name} already has shape keys in the source; merge by hand instead")

    # Copies keep their source names only once the source file's objects are gone.
    scene = bpy.data.scenes.new("Shapes")
    face_col = bpy.data.collections.new("Face")
    ref_col = bpy.data.collections.new("Reference")
    scene.collection.children.link(face_col)
    scene.collection.children.link(ref_col)
    plan = [(sources[n], face_col, NEW_KEYS) for n in FACE] + [(sources[n], ref_col, ()) for n in REFERENCE if n in sources]
    staged = [(source.name, len(source.data.vertices), source.matrix_world.copy(), source.data.copy(), collection, keys)
              for source, collection, keys in plan]
    for obj in list(bpy.data.objects):
        bpy.data.objects.remove(obj)
    for old in [s for s in bpy.data.scenes if s != scene]:
        bpy.data.scenes.remove(old)
    if bpy.context.window:
        bpy.context.window.scene = scene

    report = []
    for name, count, matrix, mesh, collection, keys in staged:
        obj = bpy.data.objects.new(name, mesh)
        obj.matrix_world = matrix
        collection.objects.link(obj)
        if keys:
            obj.shape_key_add(name="Basis", from_mix=False)
            for key in keys:
                obj.shape_key_add(name=key, from_mix=False).value = 0.0
        else:
            obj.hide_select = True
        if obj.name != name or len(obj.data.vertices) != count:
            raise SystemExit(f"Copy of {name} came out as {obj.name} with {len(obj.data.vertices)} vertices")
        report.append(f"{name}: {count} vertices{' + ' + ', '.join(keys) if keys else ' (reference)'}")
    ref_col.hide_select = True

    bpy.ops.outliner.orphans_purge(do_recursive=True)
    os.makedirs(os.path.dirname(output), exist_ok=True)
    bpy.ops.wm.save_as_mainfile(filepath=output, compress=True)
    print("SHAPES written:", output)
    for line in report:
        print("SHAPES", line)


main()
