---
tags: [hideout-pulchra, reference]
---

# Game Internals

Versions: EFT client 0.16.9.5.40743, SPT 4.1, Unity 2022.3.43f1 Mono, BepInEx 5.4.23.5. Decompiled reference code is kept outside the repository in `D:\spt_vaib_mods\decomp`. Never commit it.

## Bots

- Spawn: `IBotCreator.ActivateBot(data, zone, shallBeGroup, groupAction, callback, ct)`. `groupAction` runs before `PreActivate`. Afterwards `BotSpawner.ActivateBotCallback` must run.
- `GetGroupAndSetEnemies` merges bots by zone, side and role, so she needs her own group.
- PMC profiles must be requested as `EPlayerSide.Savage`. SPT's `PmcBotSidePatch` sets the real side later. Otherwise `ChooseProfile` returns null.
- MoreBots crashes on an empty `SpawnParams.Id_spawn`. Do not put `hunt` in the id: MoreBots and ORBIT both read it.
- The health controller is built from `Profile.Health`, so change it between `BotCreationData.Create` and `ActivateBot`.
- `BotOwner.ManualUpdate` already updates doors and medicine, but something must start medicine.

## Skeleton and IK

- `Player.IsVisible` reads `PlayerBody.IsVisible`, which reads EFT's skins. IK is skipped when false.
- Weapon placement and arm IK happen in `VisualPass`, inside `Player.LateUpdate`.
- `HandPoser` sets finger rotations only.
- Unity skins before `Camera.onPreCull`.
- `Weapon_root` is a child of `Base HumanRibcage`.
- Hands and body share one transform hierarchy under `Root_Joint`, with two sets of path keys.

## Inventory

- The stash is detached from the session profile during a raid.
- `Slot.Examined` asks the item owner's controller.
- `CanModifyItem` and `CanTransferTo` ask the acting controller's `SearchController`.
- `ItemManipulator.QuickFindAppropriatePlace` plus `TryRunNetworkTransaction` moves items.
- Bot secure containers hold thousands of rounds, so ignore them in reports.

## SAIN

Layer priorities: flashed 85, avoid threat 80, extract 24, squad 22, solo 20. Its combat layer stays active with no enemy in sight. `BotProfile.NickName` is declared but never filled in.

## ORBIT and licences

ORBIT uses layer priority 19, and `OrbitBrainLayer.IsExcludedRole` decides exclusion. SAIN is MIT. ORBIT and HideoutCat ship no licence file, so they are studied only and no code is copied. PBS's data is read at run time from the user's install.

## Server

C#, .NET 10, `IOnLoad.OnLoadAsync`. `CustomItemService.CreateItemFromClone` adds items. Routes derive from `StaticRouter` with `RouteAction<T>`. Profiles save about once a minute.

## SAIN combat flag

A SAIN layer clears `BotComponent.ActiveLayer` only from its own `IsActive`, and BigBrain stops asking layers once a higher one is active. If a higher layer takes over mid-fight, the mark stays set, `SAINLayersActive` stays true, and SAIN's patches skip `BotMover.ManualUpdate` and `ManualFixedUpdate`. The bot then gets paths but never walks. `SainControl.ReleaseCombat` clears the mark whenever orders have control.

## Bot ammunition and aim

`BotReload.AddAmmoToMagazines` and `AddAmmoToPockets` top up a bot's ammunition for free. `FirearmController.Shot` fires along `WeaponDirection` from the barrel unless `IsAIShootFromEyes` returns true, when it uses `LookDirection` from `LookSensor.ShootStartPos`.

## Audio

`LocalGame` calls `AudioUtils.ResetAudioBuffer` as a raid starts, which calls `AudioSettings.Reset`. Any `AudioClip` made earlier, even from `AudioClip.Create`, then reports zero length and plays nothing, with no error. Keep samples in managed memory and build the clip after the reset. See [[Voice]].
