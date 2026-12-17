"""Compares the two Skeleton components of the EFT player prefab: do body and hands share bones?

Usage: inspect_player_skeletons.py <player.bundle>
"""
import sys

import UnityPy


def main():
    env = UnityPy.load(sys.argv[1])
    skeletons = []
    transforms = {o.path_id: o for o in env.objects if o.type.name == "Transform"}
    for obj in env.objects:
        if obj.type.name != "MonoBehaviour":
            continue
        try:
            tree = obj.read_typetree()
        except Exception:
            continue
        if "_keys" in tree and "_values" in tree and tree["_keys"] and "Base Human" in " ".join(tree["_keys"][:5]):
            owner = obj.read().m_GameObject.read().m_Name
            values = [v["m_PathID"] for v in tree["_values"]]
            skeletons.append((owner, tree["_keys"], values))
            print(f"Skeleton on '{owner}': {len(values)} bones; first keys {tree['_keys'][:2]}")

    for i, (name_a, keys_a, values_a) in enumerate(skeletons):
        for name_b, keys_b, values_b in skeletons[i + 1:]:
            shared = set(values_a) & set(values_b)
            print(f"'{name_a}' and '{name_b}' share {len(shared)} transforms")

    def path_of(path_id):
        names = []
        while path_id in transforms:
            t = transforms[path_id].read()
            names.append(t.m_GameObject.read().m_Name)
            if not t.m_Father or t.m_Father.m_PathID == 0:
                break
            path_id = t.m_Father.m_PathID
        return "/".join(reversed(names))

    for name, keys, values in skeletons:
        by_key = dict(zip(keys, values))
        for key in keys:
            if key.endswith("Base HumanLPalm"):
                print(f"{name}: key '{key}'\n   actual transform path: {path_of(by_key[key])}")


if __name__ == "__main__":
    main()
