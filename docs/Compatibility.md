---
tags: [hideout-pulchra, reference]
updated: 2026-11-27
---

# Compatibility

Other mods that need to know she is the player's ally. All are optional and found by name; a version that lacks a patched method goes without that part. Code: `ModCompat.cs`, `PitFireTeamCompat.cs`, `OrbitCompat.cs`, `SainPersonality.cs`. Read decompiled, as reference only.

| Mod | Version read | What the mod does about her | Checked in game |
|---|---|---|---|
| SAIN | | Her combat AI. Personality fixed, its extract layer off for her; see [[AI and Orders]] | Yes |
| ORBIT | | Its brain layer is kept off her | |
| Progressive Bot System | | Her random gear matched to the player's tier; see [[Gear]] | Yes |
| DynamicMaps | 1.3.0 | It decides by group id, hers is the bot's: `GameUtils.IsGroupedWithMainPlayer` and `DidTeammateKill` count her in, so friendly marker and corpse, her kills as friendly-killed | Yes (0.55.0) |
| Raid Review | 1.10.0 | Her record is sent as type `HUMAN`, brain `PLAYER`, group 0, as a co-op teammate; old raids stay as they were | Yes (0.55.0) |
| PBT | 2.0.0 | Gives every PMC bot a career account and may play it as a cheater with its own brain layer: her account id is "0" before she is activated. Its simulated lag can still move her | No |
| MenuOverhaul | 1.3.0 | Changes only the main menu: nothing to do | |
| Couturier | | Recoloured game gear: its backpacks use the game's own meshes, so her fitted straps apply as they are | No |
| WTT - Content Backport | | Its 3 backpacks have unreadable meshes: fitted in `backpack_fit_wtt.blend`, whole-mesh fit files (version 2) | No |
| Fika | 2.4.6 (Fika.Core decompiled) | With `PulchraCompanion.Fika.dll` (all players): she spawns only with the host, as a `FikaBot`, and takes the host's orders only; the other players see her model and get her lines and voice by our own packets; other human players are her allies; raid end caught on `CoopGame.Stop`; no companion on a headless host. Lines in the host's language | No |
| PitFireTeam | 1.1.3 | She and the switch stand right of its last member slot; she and its members are never enemies, whoever hits whom; it cannot recruit her, greet through her or count her for PMC karma. Needs MoreBotsAPI newer than 2.1.1 | Yes (0.57.0) |

`Companion.ProfileId` and her nickname are set before `ActivateBot`, so other mods see her registered before the bot has its group.
