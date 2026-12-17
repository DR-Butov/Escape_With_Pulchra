---
tags: [hideout-pulchra, architecture]
---

# Architecture

## Parts

| Part | Location | Runs in | Purpose |
|---|---|---|---|
| Client plugin | `src/client` | BepInEx 5, game client | Everything in raid |
| Server mod | `src/server` | SPT server, .NET 10 | The item holding her gear, for the gear window |
| Model tools | `tools/` | Blender 5.2, Python | Fit the model to the EFT skeleton |
| Lines | `src/client/lines.ru.json` | Client | Her speech, editable |

Installed to `D:\SPT\BepInEx\plugins\EscapeWithPulchra` and `D:\SPT\SPT_Runtime\user\mods\EscapeWithPulchraServer`.

## Client files

| File | Responsibility |
|---|---|
| `Plugin.cs` | Settings, Harmony patches, BigBrain layers |
| `Companion.cs` | Who she and the player are this raid; hostility mirroring |
| `CompanionDirector.cs` | Spawning, health, rolling for gear, diagnostics |
| `FollowLayer.cs` | Decides between orders and SAIN |
| `FollowLogic.cs` | Carries out orders, treats wounds, looks around |
| `CompanionOrders.cs` | Issuing and completing orders, body reports, shared inventory |
| `CompanionReporter.cs` | Turns what she sees and suffers into lines |
| `CompanionChat.cs`, `CompanionLines.cs`, `CompanionUi.cs` | Speech and menu |
| `CompanionGear.cs` | Tier matching and main weapon choice |
| `CompanionLoot.cs` | Finding and taking loot |
| `CompanionModel.cs` | Building the mesh, hiding EFT's body, shortening bones, hitboxes; her standalone model for the hideout |
| `HideoutCompanion.cs` | Her in the hideout: placing her, spot key, probe logs. See [[Hideout]] |
| `HideoutColliderMeshes.cs` | Readable copies of the hideout's collider meshes for the navmesh |
| `HideoutNavMesh.cs` | Building the hideout navmesh on entry, removing it on leaving, its debug view |
| `HideoutAnimation.cs` | Reading `hideout.anim` and looping a clip on her hideout skeleton |
| `HostilityPatches.cs` | Enemy rules |
| `SharedInventoryPatches.cs` | Lets the player handle her items, protects her dogtag |
| `VisibilityPatch.cs` | Keeps IK running, runs bone shortening |
| `SainPersonality.cs` | Fixes SAIN's personality for her |
| `OrbitCompat.cs` | Keeps ORBIT's brain layer off her |
| `CombatLogPatches.cs`, `InputPatches.cs`, `TestPatches.cs` | Combat log, number keys in the menu, test invulnerability |
| `SainControl.cs` | Clears SAIN's "active" mark when orders take over mid-fight |
| `OrderFire.cs` | Aims and shoots at enemies she sees while an order moves her |
| `PlayerTrail.cs` | The player's recent steps: position, pose, vaults, on the navmesh or not |
| `Footsteps.cs` | Goes the player's way off the navmesh where the way round is long, vaulting and crouching where he did |
| `NavMeshHold.cs` | Keeps the bot mover from pulling her back to the navmesh while she is off it on purpose |
| `MoveProbe.cs` | Test keys F11 and F6: vault or crouch straight towards the player, with a log |
| `CompanionAmmo.cs` | Fills her spare magazines from her own loose rounds (free ammunition off) |
| `CompanionWeapons.cs` | Makes the weapon selector see a weapon given back through the shared inventory |
| `CompanionHealth.cs`, `CompanionHealthTab.cs`, `MenuHealthPanel.cs` | Her health between raids (kept by the server), the "ЗДОРОВЬЕ" tab in raid, her health in the gear window |
| `CompanionVoice.cs`, `Loc.cs` | Her voice clips; the two languages of the interface and her lines |
| `CompanionGearScreen.cs`, `GearProbe.cs`, `EquipmentSilhouette.cs` | The "НАПАРНИК" tab, the gear item from the server and her first random set, her silhouette in the gear panel. See [[Gear Window]] |
| `InsuranceTabs.cs`, `HerInsurance.cs` | Her gear on the insurance screen, her insured marks in the menu |
| `MenuCompanionPreview.cs`, `HerMenuBundles.cs`, `TakeAlongSwitch.cs` | Her beside the player on the confirmation screen and her loading-screen row; their bundles kept loaded; the "Take into raid" switch |
| `BackpackFit.cs`, `EyewearFit.cs` | Backpacks and glasses fitted to her from `backpacks/` and `eyewear/` |
| `DogtagSkin.cs`, `UiImages.cs` | Her dogtag's textures; pictures from the `ui` folder |
| `SecondaryMotion.cs`, `EyeBlink.cs` | Hair, coat and tail physics; blinking. See [[Secondary Motion]] |
| `HideoutModel.cs`, `HideoutClipPlayer.cs`, `HideoutWander.cs` | Her ZZZ model in the hideout, its clip sets, wandering and spots |
| `HideoutFace.cs`, `HideoutLights.cs`, `HideoutProps.cs`, `HideoutEyewear.cs` | Her face, the lights of her toon shader, her things per area level, her glasses in the hideout |
| `ModCompat.cs`, `PitFireTeamCompat.cs` | DynamicMaps, Raid Review, PBT; PitFireTeam. See [[Compatibility]] |
| `SilhouetteProbe.cs` | One-off probe of the health screen's silhouette |

The server mod (`src/server`): `GearItem.cs` creates her gear item and dogtag and answers `/pulchra/gear/*` (ensure, fill, save, lost, remove); `HealthRouter.cs` keeps her health between raids.

## Raid flow

2. Once the raid starts, `CompanionDirector` asks for a bot profile, re-rolling for the player's tier.
3. Health is set on the profile.
4. The bot is activated with her own group, and the hostility patches recognise her.
5. `CompanionModel` builds the mesh and takes over her look.
6. `FollowLayer` and SAIN share control for the rest of the raid.

## Dependencies

Required: BepInEx, BigBrain, SPT 4.1. Optional and detected at run time: SAIN, ORBIT, Progressive Bot System, and the mods in [[Compatibility]].

Related: [[Game Internals]], [[Decisions]].
