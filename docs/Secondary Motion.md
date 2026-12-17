---
tags: [hideout-pulchra, model]
updated: 2026-11-13
---

# Secondary motion: hair, braid, coat, tail; blinking

Fourth design, from 0.42.0, tuned offline against her motion recorded in a raid. The first three (world-space springs 0.37-0.38, angular springs 0.40, body-space points 0.41) failed in game; see `MODLOG.md`.

## What the model has

| Part | Bones | Notes |
|---|---|---|
| Tail | `尾_0_1` … `尾_20_1`, one chain under `Pelvis` | 21 links, hangs to 0.26 m above the ground |
| Braid | `F_0_1` … `F_14_1`, one chain under `Head` | Lies down her back; its lower part rests 1-2 cm inside her back |
| Hair | 24 bones in 13 chains `Ctr_L/R_Hair_NN` under `Head` | 2-14 cm |
| Ears | `Ctr_L/R_Ear_01/02` | |
| Coat | `外套_row_column`, 11 columns of 5 under `Spine3` | Hangs around her hips |
| Breasts | `左胸上2`/`右胸上2` with tips | |

No MMD rigid bodies, no shape keys. Extracting the model or physics from ZZZ was declined.

## The lab

`tools/physics_lab/` (run with Blender's Python, which has numpy):

- `MotionRecorder` (F6 in raid, removed in 0.50.0, in git history) wrote her root and 18 body bones in her root's space, per frame, up to 3 min, to `EscapeWithPulchra/records`.
- `lab.py` reads a record and the skeleton of `pulchra.mesh`. `rest_conflicts.py` measures how far the unmoved chains sit inside each body capsule. `sim.py` replays the 0.41.0 solver; `sim_anchor.py` and `sim_v4.py` the fourth design. Each reports per part: jitter (what is left of the swing after removing the straight line through each frame's neighbours, mm), swing from the pose (degrees) and depth inside her body (mm).

### What the record showed (180 s, 8823 frames, 2026-11-13)

- **Her animation is stepped.** A bone stands still for frames, then jumps (pelvis per frame: median 0.04 degrees, p99 6.4); her root moves 0 to 18 cm a frame; frame times run from 5 to 39 ms. Any spring tied to such a support kicks.
- **0.41.0 replayed** gives what the user saw: pushes and limits in every frame, coat 118 degrees and braid 79 off the pose.
- **The head-carried braid** sits 10-14 cm inside her chest, waist and hips in 60-70% of frames: she tilts her head to aim.
- **The backpack capsule** swallows the braid's rest place (16 cm) and the coat's (14 cm).
- **The tail's rest pose** is inside a calf in 21% of frames, up to 7.5 cm.
- **Long chains whip.** A point per link on the tail or braid jitters at p99 30-100 mm whatever the values.

### Results of the chosen design (frames 5000-6500, the hardest part)

| Part | Jitter p50 / p99 mm | Inside her body p95 / max mm |
|---|---|---|
| Tail | 0.07 / 7.4 | 25 / 53 (the pose itself goes 75 into a calf) |
| Braid | 0.06 / 5.7 | 0 / 0 |
| Hair | 0.5 / 8 | 0 |
| Ears | 0.4 / 4.7 | - |
| Coat | 0.6 / 15 | 0 |

0.41.0 on the same frames: tail p99 24-43 mm; hair and ears at their limits in every frame.

## How it works (0.42.0)

`SecondaryMotion`, one per model (raid, menu, hideout):

- **Anchors.** Every chain lives in its anchor bone's space: pelvis (tail), chest `Spine3` (braid, coat, breasts), head (hair, ears). The anchor's jerks pass through rigidly, as with no physics. A smoothed copy of each anchor (0.12 s) gives inertia: each step, points follow a share (`Inertia`) of how a point fixed in her root moves in that copy. Gravity's direction comes from the copy too.
- **Time.** Fixed 1/90 s steps (at most 4 a frame), drawn interpolated between the last two.
- **Short chains** (hair, ears, breasts, coat): a point per bone, a spring to the pose (from the parent as simulated, weaker down a chain), damping, gravity, fixed length, an angle limit, then a push out of the body capsules. Coat columns are tied to their neighbours. The coat does not touch the backpack.
- **Tail and braid**: one pendulum each. Its tip has a spring to the chain's pose, damping, gravity and inertia, and an angle limit for the whole swing. The swing is spread along the chain, `along = (length share)^1.5`. Body capsules push softly (150 per metre inside, as a force on the next step), since hard pushes on her stepped legs threw the tail about.
- **The tail** (0.43.0) is turned 35 degrees back from its modelled pose (`Held back`), sways now and then (`Idle sway`: every 4-10 s for 2.5-5 s, 0.6-1 Hz, about 18 degrees each way, plus a faint 3 degrees always), keeps each link's own thickness (80% of the median distance of its vertices from its bone, 2-9 cm) out of her legs, and its drawn links are pushed out of her legs by a push that follows over 50 ms, keeping their lengths. Measured with that thickness: fur in a leg in 6% of frames (p95 6 mm), against 61% (p95 118 mm) in 0.42.0.
- **The braid's shape** is set before it swings: links blend from where her head carries them (top) to where her chest carries them (from the fifth link down), from the mesh's rest pose, 3 cm further off her back. A head tilt no longer drives it into her back. With a backpack on, the braid goes under it.
- **Pose restore.** Each frame the chain bones get their pose back first; a hideout clip's keys become the pose.
- **Resets.** A jump of over 1 m, a hideout clip moving her root, re-enabling, her renderer coming back on screen.

### Body capsules

Measured from the 0.40.0 `pulchra.mesh`, stored in bone space:

| Capsule | Bones | Radius |
|---|---|---|
| head | `Head`, centre 10 cm up, 1 cm forward | 0.08 |
| neck | `Neck` to `Head` | 0.05 |
| chest | along `Spine3`, axis 3 cm forward of the spine | 0.10 |
| waist | `Spine1` to `Spine2`, axis 5 cm back | 0.08 |
| hips | across the pelvis, ±7 cm | 0.11 |
| shoulders | collarbone to collarbone | 0.065 |
| thighs, calves, upper arms | along the bone | 0.085, 0.055, 0.055 |

The tail is kept out of the thighs, calves and hips; the braid out of the chest, waist, hips and thighs; hair and coat out of all of them.

## Settings

The tail also has `Idle sway` (18 degrees) and `Held back` (35 degrees). Since 0.50.0 these are fixed in `SecondaryMotion.Groups` at the values the user had set in F12, which are those below; physics is always on.

| Part | Stiffness | Damping | Gravity | Inertia | Limit | Thickness |
|---|---|---|---|---|---|---|
| Tail (swing) | 30 | 8 | 5 | 0.7 | 50, whole chain | per link, from the mesh |
| Braid (swing) | 25 | 8 | 3 | 0.7 | 40, whole chain | 0.03 |
| Hair | 200 | 10 | 0.5 | 0.6 | 45 | 0.015 |
| Ears | 250 | 14 | 0 | 0.5 | 25 | - |
| Breasts | 300 | 14 | 0 | 0.5 | 10 | - |
| Coat | 40 | 8 | 4 | 0.6 | 60 | 0.015 |

## Blinking

The rule-made blinks of 0.41 (an ellipse squashed to a line; then the upper lid laid along the eye hole's edge) both looked wrong to the user, who is making a shape key by hand instead.

- **Where:** `assets_private/shapes/pulchra_shapes.blend`, made by `tools/make_shape_blend.py` from `Жены.blend` (2026-11-16), so the model file stays untouched. It holds copies of her face meshes (face `颜`, lashes `睫`, eyes `白目`, `目`, `目光`, `目影`, brows `眉`) in her rest shape, each with a `Basis` key and an empty `Blink` key, and her hair, mouth, teeth and body as a reference that cannot be selected. Textures are packed.
- **Rules:** sculpt only the `Blink` key (edit mode with the key active, or sculpt mode). Do not rename the objects, and do not add vertices or move the basis. Merging vertices (Merge by Distance, to sculpt across split seams) is allowed: the export then carries each key back to the model's vertices by basis position, within 1e-4 local units, and stops if a vertex has no match or two different ones. More keys for expressions can be added beside `Blink` once their names are in `SHAPE_KEYS`.
- `export_pulchra.py` exports every shape key named in `SHAPE_KEYS` (now only `Blink`) as a blend shape, its offsets fitted like the vertices, into mesh format 4. A key in the shape file wins over one of the same name in `Жены.blend`; meshes without the key add zeros. An untouched `Blink` exports as zeros, so she would "blink" without moving.
- `EyeBlink` looks for `Blink`; the installed mesh's old `blink` is ignored, so she does not blink until a new export. It blinks every 2-6 s (15% twice): close 0.06 s, hold 0.04 s, open 0.1 s, and keeps her eyes shut when she is dead. Switch: `Model / Blinking`.

## Risks

- One record, one map, always with a backpack. Crouching, prone and vaulting are not measured.
- The tail's fur still touches a leg by over 5 mm in 6% of frames.
- A vest is not a capsule.
