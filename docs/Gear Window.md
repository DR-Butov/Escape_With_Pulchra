---
tags: [hideout-pulchra, plan, gear]
---

# Gear Window

Requested by the user: a "НАПАРНИК" tab in the bottom menu, with her equipment on the left and the player's stash on the right. Her gear starts out random, then the player equips her. What she loots stays with her after a successful extraction, if she lives. Nothing here is built yet.

## Idea

Her gear stays as real items in the player's profile, so the server's own validation covers every move:

1. **Storage:** a server-side custom item cloned from the equipment template `55d7217a4bdc2d86028b456d`, which the client should build as an `InventoryEquipment`, with all the equipment slots. It sits under the player's inventory like the kit case does.
2. **Screen:** `EquipmentTab.Show` and `ContainersPanel.Show` take an `InventoryEquipment`, so the game's own panels can draw it. `ScavengerInventoryScreen` already has this kind of two-sided layout with a `SimpleStashPanel`.
3. **Tab:** a copy of a `MenuTaskBar` toggle, opening the screen.
4. **First gear:** a server route generates a PMC bot at the player's level and copies its items into the storage item with new ids.
5. **In raid:** `ApplyKit` copies the storage item onto her bot, slot for slot, as it does for the kit case.
6. **After raid:** on extraction, the client sends her current items to a server route, which replaces the stored ones. On death, the existing route clears them.

## Risks to prove first

These are assumptions from reading the code. They decide whether the idea holds, so the first step tests them:

- The client and server accept a second equipment-class item in the profile, and it does not confuse code that looks for "the" equipment item.
- Where it is stored. The spike uses the hidden 8x40 quest stash (`Inventory.QuestStashItems`), which needs no space in the player's stash and never shows there.
- Whether the end-of-raid save leaves it alone. The kit case survives today because the stash is untouched, which suggests it will.

If the first fails, the fallback is a custom item with named slots, drawn with the game's slot views. The screen then takes more work, but the storage stays simple.

## Findings

The spike passed: the client builds the item as `InventoryEquipment` with 15 slots, in the quest stash, and the player's profile, equipment and stash load normally.

`ItemsPanel.Show` takes an optional `equipment` argument, which the panels draw instead of the controller's own. `CompanionGearScreen` opens the player's own inventory screen (`MainMenuShowOperation.method_31`) and passes her gear item as `equipment` while it is open. Moves stay inside the player's own profile, so the normal server checks apply.

Opening the scav transfer screen with the player's controller on both sides made the stash disappear from the player's own inventory screen afterwards. The exact cause was not found, so that route was dropped.

The game refuses ordinary items in the quest stash (`NonQuestItemInQuestStashError`, in `ItemManipulator.Add`). A postfix on `IsChildOf` had no effect in game, for a reason not found. So during a move into her gear, a prefix on `Add` clears `Inventory.QuestStashItems` and a finalizer restores it, which lapses only that rule. Do not use `Add`'s `ignoreRestrictions` for this: it also skips whether the item fits the slot.

The character tab's `ToggleScreen` closes an open inventory screen, which from her view lands in the main menu, so her view closes first and the character tab then opens normally. The view hides the player's quick access, health and weight panels. The tab is a copy of the character button, left of it, and lights up in place of it.

Her pockets are the standard 1x4 item with special slots, from `/pulchra/gear/ensure`. It is unlootable from the slot, so it stays fixed. `IsAllowedToSeeSlot` hides her secure container slot.

## Decisions

Random gear is given once only. After her death the player equips her, so gear has a cost and she is no source of free items.

## Steps

1. Spike: server creates the storage item, client logs how it loads, nothing visible yet. Done.
2. Tab and screen, showing the storage item and stash, with moves working. Done.
3. Random first gear: the client asks `/client/game/bot/generate` for a PMC, so bot mods apply, and `/pulchra/gear/fill` copies the items onto her once, marked by a tag on the gear item. Her permanent dogtag, her own item `pulchra_dogtag` with a custom description, comes from `/pulchra/gear/ensure`, which cannot be dragged, moved or used, only inspected. `EquipmentTab` gives every dogtag an `EmptyItemContext`, which answers clicks with nothing, so hers gets the real context. In raids she wears a copy with a new id.
4. Raid: `CompanionGear.ApplyGear` copies the slots onto her bot. On extraction, `/pulchra/gear/save` replaces her gear with what she carries. On her death, `/pulchra/gear/lost` clears it and, with the F12 option, clears the tag so a new set comes on the next game start. If the player dies or goes missing while she lives, her gear stays as it was. With nothing worn in the window she uses generated gear, which is not saved.
4a. Transit (0.45.2): what she wears is carried to the next raid in memory and saved at the final extraction; see [[Dev Log]] 2026-11-16.
5. Old kit case: removed ahead of the rest, at the user's request. Until step 4, she uses automatic gear.

Related: [[Gear]], [[Roadmap]].
