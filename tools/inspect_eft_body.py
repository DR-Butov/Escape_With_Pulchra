"""Lists what an EFT body-part bundle contains: objects, skins, meshes and bone names.

Run it with a Python that has UnityPy. Reads game files only and writes nothing to the game folder.
Usage: inspect_eft_body.py <bundle> [<bundle> ...]
"""
import sys
from collections import Counter

import UnityPy


def describe(path):
    env = UnityPy.load(path)
    print(f"== {path}")
    print(Counter(o.type.name for o in env.objects).most_common(12))
    for obj in env.objects:
        if obj.type.name == "SkinnedMeshRenderer":
            renderer = obj.read()
            mesh = renderer.m_Mesh.read() if renderer.m_Mesh else None
            name = renderer.m_GameObject.read().m_Name
            bones = [b.read().m_GameObject.read().m_Name for b in renderer.m_Bones] if renderer.m_Bones else []
            print(f"SMR {name}: mesh={mesh.m_Name if mesh else None} "
                  f"verts={mesh.m_VertexCount if mesh else 0} bones={len(bones)} "
                  f"bindposes={len(mesh.m_BindPose) if mesh else 0} first={bones[:6]}")
            mats = [m.read() for m in renderer.m_Materials if m]
            print(f"   materials={[(m.m_Name, m.m_Shader.read().m_ParsedForm.m_Name if m.m_Shader else None) for m in mats]}")
    for obj in env.objects:
        if obj.type.name == "MonoBehaviour":
            tree = obj.read_typetree()
            keys = [k for k in tree if k not in ("m_ObjectHideFlags", "m_CorrespondingSourceObject", "m_PrefabInstance",
                                                 "m_PrefabAsset", "m_GameObject", "m_Enabled", "m_EditorHideFlags",
                                                 "m_Script", "m_EditorClassIdentifier")]
            script = obj.read().m_Script.read().m_ClassName if obj.read().m_Script else "?"
            print(f"MB {tree.get('m_Name')!r} {script}: {keys[:12]}")


if __name__ == "__main__":
    for bundle_path in sys.argv[1:]:
        try:
            describe(bundle_path)
        except Exception as error:  # keep going so one odd bundle still reports the others
            print(f"failed {bundle_path}: {error}")
