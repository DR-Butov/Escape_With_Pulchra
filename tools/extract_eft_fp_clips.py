"""Decodes EFT's first-person clips of the AK-74M and the Glock 17 on their whole arms rig, from the user's own game
files, for tools/make_eft_aim_blend.py.

Usage (UnityPy 1.25, numpy):
  extract_eft_fp_clips.py <EscapeFromTarkov_Data> <output json>

A gun's prefab is also its first-person rig: its root stands for Base HumanRibcage, with the arms (collarbones down to
the fingers) and Weapon_root below it, and the clips of its client_assets.bundle move all of them (unlike the
third-person body, whose aim pose is held still and whose hands the game brings to the gun by IK). Decoding as in
tools/extract_eft_aim_clips.py, whose functions this uses. Output: per gun, the rig's bones (their parents up to the
root, which is left out) and the clips with every bone's track.
"""
import json
import os
import sys

import UnityPy

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import extract_eft_aim_clips as aim  # noqa: E402

CLIPS = {
    "rifle": ("ak74m_hands_in", "ak74m_idle_armed", "ak74m_fire", "ak74m_mag_out_0", "ak74m_mag_in_0",
              "ak74m_reload_charge_0", "ak74m_look", "ak74m_patrol"),
    "pistol": ("glock_hands_in", "glock_idle", "glock_fire", "glock_mag_out_0", "glock_mag_in_0",
               "glock_reload_charge_0", "glock_look", "glock_patrol"),
}


def main():
    data, output = sys.argv[1], sys.argv[2]
    result = {"fps": aim.FPS, "rigs": {}}
    for kind, (folder, bundle, key, _) in aim.GUNS.items():
        path = aim.content(data, *folder.split("/"))
        prefab = next(r for r in aim.roots(UnityPy.load(os.path.join(path, bundle)))
                      if key in r.m_GameObject.read().m_Name.lower()
                      and "simple" not in r.m_GameObject.read().m_Name.lower())
        bones, by_hash = aim.rig(prefab, aim.RIBCAGE)
        names = CLIPS[kind]
        clips = []
        for o in UnityPy.load(os.path.join(path, "client_assets.bundle")).objects:
            if o.type.name == "AnimationClip" and o.peek_name() in names:
                clips.append(aim.decode(o.read(), by_hash))
        clips.sort(key=lambda c: names.index(c["name"]))
        for c in clips:
            print(f"@@ {kind} {c['name']}: {c['frames']} frames, {len(c['tracks'])} bones keyed")
        missing = set(names) - {c["name"] for c in clips}
        if missing:
            print(f"@@ {kind}: no clip {sorted(missing)}")
        result["rigs"][kind] = {"bones": bones, "clips": clips}
    os.makedirs(os.path.dirname(output), exist_ok=True)
    with open(output, "w", encoding="utf8") as f:
        json.dump(result, f)


main()
