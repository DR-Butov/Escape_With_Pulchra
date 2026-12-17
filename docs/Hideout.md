---
tags: [hideout-pulchra, plan, hideout]
---

# Hideout

Requested by the user: in the hideout she warms herself by the fire, shoots at the range, cooks and rests on the sofa. She wears no mask here. A first probe is built (0.17.0), see below. This page records what the decompiled game and HideoutCat show, read on 2026-11-07, and the plan that follows from it.

## How the hideout runs

- The hideout is its own game session: `HideoutGame : BaseLocalGame<HideoutPlayerOwner>` with a `HideoutGameWorld`. The player is a `HideoutPlayer : LocalPlayer`, a full `Player` with a `PlayerBody`, created with `aiControl: false`.
- Nothing in the hideout code creates bots, and no hideout code uses `NavMesh`. Whether the scene has a navmesh at all is unknown until a probe runs in game.
- `HideoutController.HideoutAwake` runs when the hideout loads. `Singleton<HideoutRepresentation>.Instance.AreaDatas` lists the areas with `Template.Type` (`EAreaType`) and `CurrentLevel`. `AreaData.LevelUpdated` fires on an upgrade.
- Areas we need: `RestSpace` (sofa), `Heating` (stove), `Kitchen`, `ShootingRange`.
- Interaction menus come from `InteractionContextHelper.GetAvailableHideoutActions(HideoutPlayerOwner, IInteractive)`. An `InteractableObject` with a collider on layer 22 shows up there.

## Mannequins

The equipment stand shows full EFT bodies without a player. `InventoryEquipmentStashLoader` builds one with `PlayerModelLoader.Load` from an `InventoryEquipment`, gives its animator `Resources` asset `Hideout/EquipmentPresetsStand/Mannequin_animator_controller` and calls `Animator.Play(poseName)`. The poses are static: `standing`, `t_pose`, `boxing`, `democracy`, `fingerguns`, `fingerguns2`, `gopnik`, `jojo`, `muscles_flex`, `praise`, `spreadinghands`, `preorder_1_right`, `preorder_2_left`, `preorder_3_center`. None of them sits, cooks or warms hands.

## HideoutCat, for reference only

HideoutCat has no licence, so nothing is copied. Its approach:

- the cat is its own `GameObject` from its own asset bundle, with its own `Animator` and clips, not a bot;
- it moves along a hand-made graph of points (`CatNodeGraph.json`), each point tied to an area type and level, with pose parameters for that spot, and does not use a navmesh;
- it spawns on `HideoutAwake`, only once the kitchen is built, and picks a spot in a built area;
- it is an `InteractableObject` with a sphere collider on layer 22, so the player gets "Pet" and "Wake up".

## What this means for her

Her model only needs a skeleton with EFT bone names: `CompanionModel` binds the mesh to `PlayerBody.SkeletonRootJoint.Bones` and nothing else. In the hideout she does not need a bot or a `Player`:

1. Build a skeleton with EFT bone names, either a copy of the player's own `Root_Joint` hierarchy or one rebuilt from `eft_skeleton.json`, and bind her mesh to it as in raid, with the `mask.png` submesh left out.
2. Play her animations ourselves: keyframes exported from Blender into our own file, like the mesh, and applied to the bones in `LateUpdate`. No Unity bundle is needed. The game's animator has no sitting, cooking or warming clips, so these animations must come from outside.
3. Place her at hand-measured spots per area and level. A debug key logs the player's position and facing relative to the area, so the user can stand on a spot and record it.
4. Walking between spots comes later, through a navmesh if the probe finds one, otherwise through our own graph of points.

## Probe, 0.17.0

`HideoutCompanion` watches `Singleton<GameWorld>.Instance`. In a `HideoutGameWorld` with a main player in first person (`HideoutPlayerOwner.FirstPersonMode`; in the overview the game moves the player to y = -500) it builds her with `CompanionModel.CreateHideoutModel` 2 m in front of the player, facing him, and removes her when the world changes. The skeleton is rebuilt from the mesh's bind poses, so she stands in the model's rest pose. Model space is turned upright from the rest positions of the head and the middle of both feet and both toes. One foot alone tilts her about 7° and turns her about 8°, as the review found. The mask submesh gets a cutout material that discards every pixel.

On arrival it logs the areas (type, level, position), the navmesh (`NavMesh.CalculateTriangulation`, and `SamplePosition` within 3 m of the player) and plays `hideout_greeting` (`Assist_14`) through `BetterAudio` 2 s later. `Hideout/Spot key` (F7) logs the player's position and facing, also against the nearest built area, and moves her there.

Log lines to look for: `Hideout model:`, `Hideout: she stands at`, `Hideout areas:`, `Hideout navmesh:`, `Pulchra voice [hideout_greeting] at a point`, `Hideout spot:`.

### Probe results, 2026-11-08

Confirmed by the user: she appears, without tilt, and says her greeting. From the log:

- **No navmesh at all:** `CalculateTriangulation` returns 0 vertices. Walking needs our own graph of points.
- **Area objects are no anchor:** Kitchen, RestSpace, Library, ScavCase, Illumination, AirFilteringUnit, SolarPower, BoozeGenerator and BitcoinFarm all sit at the same point (-8.77, 0, -7.88), EmergencyWall and EquipmentPresetsStand at the origin. Spots are therefore stored in world coordinates, with the area and level they need. Heating (15.50, 0.54, -4.67), ShootingRange (-0.87, 0, 14.29) and Workbench (0, 0, 8.13) have positions of their own.
- **Spots measured by the user:** stove (14.95, 0.06, -4.28) facing 172°; sofa (14.25, 0.08, -1.35) facing 177°; shooting range (-3.27, 0.00, 8.99) facing 1°. Kept in `assets_private/hideout/spots.json`.

## Animating in Blender

`assets_private/hideout/hideout_anim.blend` (Blender 5.2) holds the hideout, her rig and the spots, for the user to animate in place. Built by two scripts, both offline:

1. `tools/extract_hideout.py` (UnityPy, in the scratchpad's `up_venv`) reads the scene `level161` (`bunker_2.unity`, found through `BuildSettings` in `globalgamemanagers`; the preset `bunker.scenespreset.bundle` names it) and its 72 `sharedassets` files. Every area root (`05_heating`, `09_rest_space`, ...) holds all its levels as children `level0` ... `levelN`; only the user's current level is kept. LOD 1 and lower (from `LODGroup`), colliders, triggers, shadow and ballistic meshes are skipped. The scene is not statically batched. Result: 2318 objects, 680 meshes, 1.4 million triangles, 37 s, written to `assets_private/hideout/hideout.npz`. UnityPy's raw vertices are not mirrored (checked against `m_LocalAABB`).
2. `tools/build_hideout_blend.py` builds the scene: the hideout in grey and not selectable, `PulchraRig` with the game's EFT bone names in her proportions with her mesh skinned to it (mask left out), and an empty `spot_<activity>` per spot. She stands at the origin facing +Y, the empties' green Y arrow is her facing.

Space: Unity is y up and left-handed, Blender z up and right-handed. A Unity point p becomes C p and a matrix M becomes C M C, with C swapping y and z. The animation exporter will use the same C to go back. Animating `PulchraRig` needs no retargeting, since its bones are the ones the game plays. Checked in Blender: feet at z = 0, toes towards +Y, left foot at -X, and the objects near each spot fit (carpet and gamepad by the sofa, firewood by the stove, the range's control panel by the range).

Rebuild after new spots or a new model export. Back the scene up and pass the backup last: its actions and the rig's place carry into the new scene. Paths must be absolute, or the textures are not found:
`blender -b --factory-startup --python tools/build_hideout_blend.py -- <abs>/hideout.npz <abs model folder> <abs>/spots.json <abs>/hideout_anim.blend [<abs>/old.blend]`

Since 0.19.0 the rig also has her own bones: the tail chain `尾_0_1` ... `尾_20_1` under `Base HumanPelvis` and `Ctr_L_Ear_01/02`, `Ctr_R_Ear_01/02` under `Base HumanHead`. Each points along its chain. They export and play like the EFT bones.

## Playing the animations, 0.18.0

`tools/export_hideout_anims.py` runs in Blender on `hideout_anim.blend` and writes `hideout.anim` (format in its docstring), installed into the plugin's `model` folder:
`blender -b assets_private/hideout/hideout_anim.blend --python tools/export_hideout_anims.py -- assets_private/hideout/hideout.anim`

- Every action with bone curves is a clip. Each frame holds every bone's (56 before 0.19.0, 81 since) position and rotation in her own space (C M C of the armature-space pose), parents first.
- The anchor is the rig object's place and facing at the clip's first frame. Each action keys the rig object's location and rotation at its first frame, so every clip keeps its own place; the export warns when an action has no such key, or when the rig moves during the clip.
- NLA is switched off during export, so pushed-down strips do not mix into a clip. The slot used is the one with bone curves.
- It warns when the last frame differs from the first, since the mod loops from the last frame straight to the first.

In game `HideoutClipPlayer` plays clip sets in `LateUpdate`, each clip at its anchor, interpolating between frames (0.21.0). `hideout_sequence.json` beside `hideout.anim` lists the sets: `{"sets": [["SittingDownSofaLvl3", "SittingSofaLvl3", "StandUpSofaLvl3"], [...]]}`. A set plays in order, then a random set follows, so clips of different sets never mix. A plain array is one set; without the file, every clip in the file's order is one set. A clip runs from its first frame to its last and the next starts on its first, so clips whose ends meet run on without a jump. The file is read again on every hideout visit. Frame 0 of the user's test clip matches the rest pose exactly for bones it does not move.

The user's first test clip, at the stove: 31 frames, head and left upper arm, last frame differs from the first.

## Navmesh, 0.22.0

At the user's request, the first step towards her walking about the hideout on her own and starting an activity when she comes near its spot. The hideout has no navmesh, so `HideoutNavMesh` builds one on entry, in the background:

- Sources: physics colliders on `LayersMaskController.PlayerStaticCollisionsMask` (what the player collides with, other players excluded) inside fixed bounds around the hideout, centre (2, 3, 7), size (50, 16, 80). Triggers and the player's own colliders are dropped. Mesh colliders without Read/Write are skipped by the builder in a built game, and the first test (0.22.0) found 507 of 638 such: the walls were missing and paths crossed them by the gym, in Security and by the range. Since 0.23.0 each is given a readable copy of its mesh from `hideout_colliders.bin` in the plugin's `model` folder, made offline by `tools/extract_hideout_colliders.py` (UnityPy): every enabled, non-trigger mesh collider of `level161` on every area level, 914 meshes, 320 thousand triangles, 7 MB, 45 s. A copy is found by mesh name and vertex count, and by the nearest bounds when several share both (37 keys are shared). The log counts the replaced ones and warns about any left without a copy.
- Agent: settings of agent type 0 with radius 0.25 m, height 1.7 m, slope 35 degrees, step 0.25 m, smallest region 1 m2. Until 0.24.0 slope 45 and step 0.4: she stepped onto a bench and the firewood, and walked up a sloped collider behind the range table.
- A collider whose bounds cover the whole build area horizontally is left out (0.25.0): `SceneContent/Quad`, a 94 x 128 m plane on layer Default under the hideout. The 0.24.0 dump showed the navmesh spread over it across the whole 50 x 80 m area outside the walls and joined to the rooms through the openings, which is why the main piece was 3743 m2.
- But that plane is what the player walks on in the rooms: without it 0.25.0 had 140 m2 and nothing under the player. The hideout has floor, wall and ceiling styles (`EHideoutCustomizationType`); the scene's `STYLE/Floor/Floor_Default` has a walking collider, but the chosen style's floor seems to have only the ballistic one. Since 0.26.0 the floor is the ballistic (`HighPolyCollider`) collider found by a ray under the player, whatever the style, read back with `Collider.Raycast` on a 0.2 m grid into a readable mesh of squares, both windings. It lies only under the rooms.
- Small things on the floor are obstacles as a whole (0.25.0): a collider at most 3 m wide whose bounds are 0.05 to 1.3 m tall gets a not-walkable box over its world bounds, reaching 0.2 m below. She neither stands on them (firewood, benches, boxes, dumbbells, tables) nor under or inside them. Mats under 5 cm stay walkable.
- Door colliders (`DoorLowPolyCollider`) are left out since 0.24.0, so the navmesh is the layout whatever the doors' state; whether a door is open is for her walking to handle.
- Two passes since 0.24.0: pieces under 6 m2 that a path from the player cannot reach (tops of tables, boxes, shelves) are covered by not-walkable modifier boxes, 0.3 m past their edge and from 0.1 m below to 0.3 m above, and the navmesh is built again. Pieces are found by welded vertices, but tile seams can split one surface, so a path decides what is apart. Larger pieces apart are kept and logged.
- After the build the navmesh is written to `navmesh_dump.obj` in the plugin folder. `tools/plot_navmesh.py` draws it from above, coloured by height, over the hideout cut at 1 m from `hideout.npz`.
- Removed when the hideout world changes and when the plugin is destroyed, before anything else, and a running build is cancelled: raid bots path on Unity's navmesh, so ours must never reach a raid. Going to a raid waits for `UnloadHideout`, which releases the hideout world first (checked in `TarkovApplication.LoadMapAndData`).
- The log reports build time, triangles, walkable area, connected pieces and the path from the player to each clip anchor.
- `Navmesh view key` (F8) shows it see-through green, with her path to the point the player looks at in pink.

Not tested in game yet. Doors are baked as they stand on entry.

### The floor drawn by hand, 0.28.0 to 0.29.0

The colliders never gave a clean floor: the player walks on the scene-sized Quad, the style's floor has no collider in game (`HideoutCustomizationItemsInstaller.Init` switches off the scene's `STYLE/Floor/Floor_Default`), and some walls on the plan have no collider either, so a flood over the Quad got out (0.27.0). So the user draws the floor she may walk on as the mesh `NavFloor` in `hideout_anim.blend`, `tools/export_hideout_floor.py` writes it to `hideout_floor.bin` in the `model` folder, and since 0.29.0 the navmesh is that floor alone, one to one: no colliders, edge margin 0.05 m on 0.025 m voxels, no island pass. Without the file, the flood with colliders is the fallback. Confirmed by the user in game.

## Wandering, 0.30.0

`HideoutWander` drives her once the navmesh is ready; `HideoutClipPlayer` plays one set when told and holds a still frame between sets, so she stands as the last clip of a set leaves her (each set ends on her feet). No walk cycle yet: she glides at 1.1 m/s, turning at 300 degrees a second.

- A spot is where its sets start: sets whose first clip has the same anchor (to 0.1 m) are one spot, named after that clip. The spots and their sets are logged.
- She stands 2 to 6 s, walks to a random navmesh point (any square metre equally likely, preferably 2.5 m away), stands again, and so on.
- When her wander time (20 to 45 s) is up, at the end of a stand or a walk, she picks one of the free spots, all equally likely, walks to the navmesh point nearest its anchor, glides onto the anchor turning to its facing, and plays one of its sets at random.
- After the set, half the time she goes straight on to another spot, otherwise she wanders again.
- A spot she has used sits out the next two picks: each pick counts down every resting spot, and when none is free she wanders on.
- `hideout_sequence.json` lists the sets; since 0.30.0 it has the two sofa sets and the stove set.

## Walk cycle from Mixamo, 2026-11-16

The user's `assets_private/Walking.blend` holds a Mixamo walk (`mixamo.com`, frames 1-30 at 30 fps, 33 `mixamorig:` bones, T-pose rest, walking forward). `tools/retarget_walk.py` carries it onto `PulchraRig` as a new action `PulchraWalk` in `hideout_anim.blend` (backup before: `hideout_anim_before_walk.blend`; saved in Blender 5.3 from Steam, the version the scene is in).

- Spine, legs and arms follow the Mixamo bones' directions and twist, calibrated per bone, so the two rests (T-pose, EFT arms forward) do not matter. Feet and toes take the Mixamo turn from their own rest instead: Mixamo's foot points 40 degrees down at rest and EFT's 15, and copying the direction stood her on her toes.
- Twist bones, fingers, tail, ears, hair, coat and breasts are keyed at rest every frame. Mixamo has only the index finger, so her hands keep their rest grip.
- The walk's travel is taken out (the mod moves her). Each frame the pelvis is raised or lowered (by 0.1 to 2.1 cm) so the lower foot stands at its rest height.
- 30 frames, frame 29 is frame 0 (a closed loop for the clip player). Travel per cycle at her size: 1.56 m in 0.97 s, about 1.6 m/s. She glides at 1.1 m/s, so the walk wants playing at about 0.68 of its speed, or her speed raised.
- Checked by numbers in Blender, not by eye: the stance ankle at rest height, knees forward, elbows back, palms beside her hips swinging ±0.3 m. Her pelvis rides about 5 cm below rest, as the Mixamo walk bends its knees.
- Not exported or used in game yet. The clip exporter takes every action of the rig, so `PulchraWalk` and the user's own `Walking` (0-64, 11 keys) would both become clips; the mod needs code to play a walk while she moves, separate from clip sets.

## Tail during clip sets, 0.46.0

While a clip set plays at a spot, `HideoutClipPlayer` sets `SecondaryMotion.TailStill`: the tail takes the clip's own tail keys, or its modelled pose where the clip has none, with no swing, push out of her legs, idle sway or holding back. Between sets, standing and walking, the tail swings again and starts afresh. The hair, braid, ears, coat and breasts keep their physics. A clip without tail keys shows the tail in its modelled pose, 35 degrees further forward than in raid, so it may pass through a leg while she sits; keying the tail in the clip fixes that.

## Her original ZZZ model, 0.47.0

At the user's request the hideout no longer uses the raid model. Since 0.47.0 she is her original model from Zenless Zone Zero, on its own skeleton; see [[Dev Log#2026-11-18]] for how it was extracted.

- `tools/clean_zzz_fbx.py` turns the AnimeStudio FBX into `assets_private/zzz/pulchra_zzz.blend`:
  - drops the weapon meshes and LOD3;
  - sets the armature scale to 1 (her rest, meshes and keys are in metres);
  - she stands 1.695 m tall.
- `tools/export_zzz_hideout.py` writes into the plugin's `model` folder:
  - `pulchra_hideout.mesh`: format `PLHM` 1, body and face, 224 bones, 20,391 vertices, 3 textures, 33 face shapes. The mask and the hair-shadow mesh are not exported, so she wears no mask.
  - `pulchra_hideout.anim`: `PLAN` 2, with scale per bone and the clip's travel speed. Clips `Walk` (`MainCity_Walk_Loop`, 74 frames at 60 fps, 1.115 m/s, travel taken out) and `Idle` (`MainCity_Idle01_Loop`, 242 frames).
  - `hideout_body1.png`, `hideout_body2.png`, `hideout_face.png`, the diffuse maps on the Standard shader.
- Her space is Unity's, facing +z. Blender's world is first turned 180° about z, since she faces -y there, then taken through C.
- `HideoutModel` builds her and blinks with `Fac_Eye_L_Close` and `Fac_Eye_R_Close`.
- `HideoutClipPlayer` loops `Walk` while she walks or lines up with a spot, at 1.1 / 1.115 of its pace, and `Idle` while she stands. Changes fade over 0.25 s. Set playing at spots is unchanged.
- The raid physics is not attached in the hideout: it is built for the raid skeleton. Her ZZZ clips key her `Ctr_*` hair, tail, ear and jacket bones themselves.
- The sofa and stove sets were made on the old `PulchraRig` (EFT bones) and do not fit her skeleton. They were moved from the plugin folder to `assets_private/hideout/old_rig_installed_0.46`. Until activities are made or carried over onto her skeleton, she only wanders. The sequence file is now `pulchra_hideout_sequence.json`.
- `CompanionModel.CreateHideoutModel` and its mask cutout are gone.

Confirmed by the user in game: "модель перенесена отлично, проблем нет". The user decided not to carry the old rig's activity clips over; new activities are to be made on her ZZZ skeleton.

## Her ZZZ model in the animation scene, 2026-11-29

At the user's request, to make her hideout activities on her own skeleton: `tools/add_zzz_to_hideout_blend.py` put her hideout model into `assets_private/hideout/hideout_anim.blend` (backup before: `hideout_anim_before_zzz.blend`):
- collection `Pulchra (hideout model)`: the armature `Avatar_Female_Size03_Pulchra_MainCity` (224 bones, `Bip001 ...` and her `Ctr_*`/`Skn_*` bones) with `Pulchra_Body` and `Pulchra_Face` (33 face shapes), from `pulchra_zzz.blend`; no mask, no hair-shadow mesh, as in game;
- her in-game walk and idle as actions with a fake user, for reference; the armature itself has no action and stands in rest;
- she stands at the origin facing +Y (left foot at -X), feet on z = 0: the armature carries H (180 degrees about z) on top of its place in `pulchra_zzz.blend`, so the scene's C alone takes her to the game's space, like the spots.

The old `PulchraRig` is no longer in the scene; the Mixamo `Armature` and the old rig's actions are. `export_hideout_anims.py` still looks for `PulchraRig`: clips made on her ZZZ armature need an exporter of their own (PLAN 2 with scale, like `export_zzz_hideout.py`) and a player for them at spots, not written yet.

## Open questions

- The shooting range needs a weapon in her hands and shots, which is the hardest activity and comes last.

## Her face, 0.51.0

`HideoutFace` drives her ZZZ face's 33 blend shapes: `Fac_Eye_L/R_` Close, Wink, Open, Angry, Sad, HalfClose; `Fac_Mth_` AaTalk, Ii, Uu, Ee, Oo, BPM, Aa2 and the corners L/R Out, In, Up, Down; `Fac_Ebr_L/R_` Angry, Sad, Relax.

- An expression is a mix of shapes, faded in (0.2 s), held for its time or its line, faded out (0.4 s), with a voice situation said with it. Built in: smile, laugh, surprised, excited. The weights are first guesses, to be judged in game.
- While she speaks, `Fac_Mth_AaTalk` follows the loudness of the line, on top of the expression.
- Blinks still come from `EyeBlink`, which now only reports its weight there; the face mixes it in: eye-close shapes take the larger of the blink and the expression, other eye shapes give way to the blink.
- Triggers: the greeting (smile with "Sleepyhead."); the player looking at her face within 10 degrees from 4 m or closer for 1.5 s (smile, laugh or excited, 25 s apart); the player running at more than 2.5 m/s to within 1.3 m of her (surprised, 40 s apart).
- All of it is in `hideout_face.json` beside the model (source `src/client/hideout_face.json`), read on each hideout visit; without it the same values are built in. Unknown shape names are logged and ignored.

## Her look, 0.51.0

- **Physics:** her ZZZ walk and idle already move her `Ctr_*` bones (ponytail, tail, hair, sleeves, jacket, by up to 80 degrees in the walk), so the clips carry the secondary motion ZZZ bakes into them. A solver on top is left out for now; it would only add sway when she starts, stops and turns.
- **Materials:** her ZZZ maps hold, as far as can be told by looking: `_D` colour; `_A` G a shadow threshold, B a mask over parts of the coat and jacket; `_M` R material groups, G metal, B specular; `_N` a normal map in R and G. The Standard shader cannot use them. `unity/PulchraToon` holds a toon shader (`Pulchra/Toon`: a soft light and shadow split moved by `_A` G, tinted shadow, specular from `_M`, rim, an inverted-hull outline, shadow casting) and an editor script that builds it into `pulchra_toon.bundle`. `HideoutModel` uses it when the bundle is beside the model and the shader runs, with `X_a.png` and `X_m.png` beside each colour map `X.png`; otherwise Standard as before. Built with the user's consent on 2026-11-18 (Unity 2022.3.43f1, batch mode, `BuildToonBundle.Build`; the legacy `LIGHTING_COORDS` macros failed to compile and were replaced by `UNITY_LIGHTING_COORDS` and `UNITY_TRANSFER_LIGHTING`). The shader's settings are its property defaults, so changing them means a rebuild.

## Her things about the hideout, 0.52.0

The user places her ZZZ weapons and mask in `hideout_anim.blend`, per area level:

- Under the Hideout collection each level of the workbench, the rest space and the stash is a collection of its own (`Workbench level 0` ... `3`, `RestSpace level 0` ... `3`, `Stash level 1` ... `4`). The user's levels are shown; switch a level's eye on and the user's off to place things for it. Made by `tools/add_hideout_levels.py` from `hideout_levels.npz` (`extract_hideout.py --only ...`).
- Since 2026-11-30 also the water closet, the generator and the kitchen, levels 0 to 3 (`WaterCloset level 0` ... `Kitchen level 3`, the user's level 3 shown), from `hideout_levels_2.npz` (`extract_hideout.py --only 02=0,1,2 04=0,1,2 08=0,1,2`) and `add_hideout_levels.py -- <npz> 02,04,08`, which touches only the given areas.
- A mesh in `Props <EAreaType> level <n>` (under `Props`) is shown in game only while that area is at that level. One object can be linked into several of them (Ctrl+L, Link to Collection), for instance when it fits two levels.
- Export, then copy the output folder's files into the plugin's `model` folder:
  `blender -b assets_private/hideout/hideout_anim.blend --python tools/export_hideout_props.py -- <abs>/assets_private/hideout/props_out`
  Writes `hideout_props.bin` (format in the script) and the maps as `hideout_prop_*.png`, `_a.png`, `_m.png`.
- In game `HideoutProps` loads them once, checks the area levels every 2 s and shows or removes each thing; drawn with the toon shader and their own `HideoutLights` when their map has an `X_a.png` (her ZZZ things), otherwise (since 0.73.3) with Unity's Standard shader lit by the game; no colliders. Log lines: `Hideout props file:`, `Hideout props: ... shown`.
- Only materials named `..._T` are cut out by the colour map's alpha; the others are opaque, since their alpha holds something else.

## Her activities on her ZZZ skeleton, petting and the range, 0.71.0

- `tools/export_hideout_activities.py` writes every action that keys her ZZZ armature's bones in `hideout_anim.blend` (not the town loops) to `pulchra_activities.anim` (PLAN 3: version 2 plus an anchored flag), read beside `pulchra_hideout.anim`. A bone's pose in her own space is C BASE P C, BASE the armature's 180 degrees about z and 90 about x, checked against the installed town idle (0.00000 m on all 224 bones). An action that keys the armature object's location or rotation is anchored at the armature's place on its first frame; any other plays where she stands, facing as she faces.
  `blender -b assets_private/hideout/hideout_anim.blend --python tools/export_hideout_activities.py -- <abs output folder>`, then copy `pulchra_activities.anim` and `hideout_range.json` into `model`.
- **Petting** (`HideoutPet`): a capsule on the game's `Interactive` layer goes with her (a trigger when `Physics.queriesHitTriggers`); looking at her from close by brings the game's action menu with "Погладить" (a prefix on `InteractionContextHelper.GetAvailableHideoutActions`). Only while she stands or walks about. She turns to the player, plays `Pulchra_Gets_Pet` in place with the face expression `pet` (eyes shut, smile; voice group `hideout_purr`, empty until the user brings her purr), then wanders again.
- **Range** (`HideoutRange`), an activity of `HideoutWander` (a spot run by code): usable while she has a gun (first primary slot, else the second, else the holster), its aim clip and its reference. She walks to the stand (the aim clip's anchor, else the `spot_range` empty), takes the gun as a model in her right hand, loops `Range_Rifle_Aim` or `Range_Pistol_Aim` (with `Range_..._Raise` before and `Range_..._Lower` after when they exist), and for 15 to 40 s turns so the gun's line (hand marker to fireport) meets one target after another and fires strings at it: full-auto guns 3 to 6 rounds at their rate, others 1 to 3 at 0.3 to 0.6 s, a breath of 0.6 to 1.5 s between. A shot is the gun's own muzzle flash (`FirearmsEffects`, added when the gun has none), its sound (`WeaponSoundPlayer.Body` through `BetterAudio`), and the hit effect of what a ray to the target meets (`Effects.Emit` with its `BallisticCollider` material). Nothing is spent.
- **Holding the gun**: EFT guns carry `weapon_R_hand_marker`, `weapon_L_IK_marker` and `fireport` under `weapon`. `tools/extract_range_weapons.py` takes an AK-74M and a Glock 17 as their default presets in the SPT database (each mod from its bundle and the bundles `Windows.json` lists for it, at its holder's slot transform) into `assets_private/hideout/range_weapons.json`; `tools/add_range_to_hideout_blend.py` put them into the scene's `Range` collection as `Range_Rifle` and `Range_Pistol` (hidden), held by `Bip001 R Hand`, each with its markers as empties, and six `Range_Target_NN` empties at the target boards (backup `hideout_anim_before_range.blend`). The user places each reference in her hand in its aim clip; in game the real gun's own hand marker goes where the reference's sits in the hand bone's space, so guns of other sizes sit the same way. The left hand follows the clip. Run again, the scene script swaps only the references' meshes and adds missing markers. EFT's own third-person aim, for reference: `tools/extract_eft_aim_clips.py` and `tools/make_eft_aim_blend.py` make `assets_private/hideout/eft_aim_reference.blend` (EFT's skeleton with both guns, see the Dev Log of 2026-12-03); since 2026-12-04 with the BEAR PMC's hands on each skeleton (`tools/extract_eft_hands.py` → `eft_hands.json`, passed as a fourth argument), and EFT's first-person rigs with their clips (`tools/extract_eft_fp_clips.py` → `eft_fp_clips.json`, a fifth argument; see the Dev Log of 2026-12-04). The file itself was deleted on 2026-12-04; its first-person rigs live on in `hideout_anim.blend`, collection `EFT First Person`.
