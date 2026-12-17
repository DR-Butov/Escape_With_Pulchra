---
tags: [hideout-pulchra, model]
---

# Model Pipeline

No Unity project is used. The mesh is exported from Blender into a small binary file and built in game.

## Source

`D:\spt_vaib_mods\Models\Жены.blend`. Pulchra is `Armature.001` (379 MMD bones) with 22 meshes. Excluded: the gunblade meshes `武器2`, `武器3`, `武器3_1`. All assets stay in the gitignored `assets_private`.

## Steps

1. `tools/extract_eft_skeleton.py`: reads bone paths and bind poses from the user's own game bundles.
2. `tools/export_pulchra.py`: maps each MMD bone to an EFT bone, walks up the hierarchy for hair and cloth, keeps the tail and ear bones as bones of her own (format 3, made by the game under `Pelvis` and `Head`), then moves each body segment onto its EFT segment.
3. `src/client/CompanionModel.cs`: builds the mesh and renderer, binds them to her real skeleton, hides EFT's body and worn gear.

Export takes about 10 s and does not need a client rebuild.

```
blender -b Models/Жены.blend --factory-startup --python tools/export_pulchra.py -- assets_private/eft_ref/eft_skeleton.json assets_private/model
```

Copy `pulchra.mesh` and the textures to `EscapeWithPulchra\model`.

## Coordinates

EFT bind poses are left-handed: Z up, facing -Y, right side at +X. Blender differs by the sign of X.

## Bone shortening

Her legs match the EFT man, but her torso is 11 cm shorter, and her neck far shorter. Stretching the mesh made her look drawn out, so her real skeleton shrinks in game instead.

| Bone | Factor | Effect |
|---|---|---|
| `Spine2`, `Spine3` | 0.64 | Lower spine |
| `Head` | 0.64 | Neck |

The export shifts bind poses to match, in file format 2. Finger bones are no longer shortened: the weapon grips are posed for EFT's finger lengths.

**Timing matters.** Everything happens around `Player.LateUpdate`: the torso before it, so the weapon and arm IK are placed for the new shoulder height, and fingers after it. Doing this at `Camera.onPreCull` caused jerking, because Unity skins earlier than that.

The weapon root hangs from the ribcage, so it moves down with the torso.

## Joints moved by hand

Tried once (0.45.0) and undone at the user's request; the tools stay. 
Where her knees, ankles and other joints sit can be changed in the hideout scene: move the bones of `PulchraRig` in Edit Mode, without the mesh, and save. Then:

```
blender -b assets_private/hideout/hideout_anim.blend --python tools/read_rig_rest.py -- assets_private/hideout/rig_rest.json
blender -b Models/Жены.blend --factory-startup --python tools/export_pulchra.py -- assets_private/eft_ref/eft_skeleton.json assets_private/model
blender -b assets_private/hideout/hideout_anim.blend --python tools/export_hideout_anims.py -- assets_private/hideout/hideout.anim
```

The export moves those joints in the bind poses (the mesh stays) and writes, in mesh format 5, how far each affected bone's place under its parent changes; the game adds that to the bone's local position every frame. Use the Blender version the scene was saved in (5.3 since 2026-11-16).

## Hands

Took the most attempts. What each attempt taught:

| Attempt | Result | Lesson |
|---|---|---|
| Stretch along EFT finger bones | Thin ribs | Partly hidden by the IK bug below |
| Scale uniformly | Sausages | |
| Her own size, joints off the bones | Long tubes | Mesh joints must sit on bones, or bending stretches the mesh |
| Short bones plus short palm | Hand sits behind the grip | Finger bases must stay at EFT's positions |
| 0.6.3: bases on EFT bones, short joints, claws halved | Length better, but the hand sits wrong and fingers stay straight like a rake | Geometry alone does not fix the grip |
| EFT's own hand skin (rejected, reverted) | Hands invisible | Cause not investigated; the user wants her own hands anyway |
| 0.8.0: live tuning of the hand bones | Position better, per the user | The grip itself still needs geometry |
| 0.9.0: finger bones at EFT length, per-bone automatic shift onto EFT's inner surface | Worse, per the user: claws apart | Phalanges moved by very different amounts |
| 0.9.1: automatic shift removed, placement by the user in Blender | Works, per the user | See below |

Measure instead of guessing, with `tools/inspect_hand_fit.py`, which draws the exported hand over the EFT hand. In 0.6.3 finger bases match EFT exactly, and the hand reaches 0.18 m from the wrist against 0.19 m for EFT.

### Tuning the hands live (removed in 0.50.0)

0.6.x to 0.49.x had `HandTuning`: per-hand position, rotation, finger and thumb curl and scale in F12, applied every frame after arm IK and hand posing. The user's values were all at rest (0, scale 1), so removing it changed nothing. It is in git history if needed again.

## Visibility

The game skips arm IK and finger posing when `PlayerBody.IsVisible()` is false, and that reads EFT's skins, which are hidden. `VisibilityPatch` answers from her own renderer. Without it the hands never reach the weapon.

## Hitboxes

`BodyPartCollider`s sit on her bones and follow the shortening. Body and limb colliders are scaled by the `Hitbox scale` setting; the head is left alone.

## Placing the hands in Blender

EFT's bones cannot move, because animations and weapon grips depend on them. What is placed is where her hand mesh sits around them, which is the user's work in `assets_private/hand_fit.blend`:

- `体.001`: her hands, split from the source mesh `体` and keeping its vertex coordinates. The user made it.
- `Арматура`: the user's armature, which poses `体.001` over the EFT hand. Its weights decide which EFT bone carries each vertex: `Кисть-П` is `RPalm`, and `Средний-2Л1` is `LDigit31`, since her joints count from 2.
- `EftHand` and `HandFit`: the EFT hand and its bones, for reference only.

To change the placement, pose `Арматура`, save, close the game and run `tools/apply_hand_fit.bat`. `read_hand_fit.py` writes `assets_private/hand_fit.json` with each vertex's posed position and weights. The export finds the vertices at the same coordinates in every source mesh, which are `体` and `毛1`, and replaces their position, weights and normals. The rest of the model uses the old fit. The script installs the mesh and keeps the old one as `pulchra.mesh.bak`.

The scene cannot be rebuilt from code: it is the user's work, kept only in `assets_private` with a copy in `hand_fit_backup.blend`.
