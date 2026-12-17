---
tags: [hideout-pulchra, gear]
---

# Gear

Removed: the kit case, at the user's request. See [[Gear Window]] for what replaces it.

## Automatic gear

With an empty case or no case, she gets a generated PMC. Progressive Bot System chooses gear by bot level but picks the level with weights, so bots can land a tier off. `CompanionGear` asks again, up to 6 times, until the bot's tier matches the player's, reading tier ranges from PBS's `TierData.json`.

Without PBS she simply takes the first profile.

## Worn gear is hidden

Headwear, face cover, headset, armor and rig are invisible on her model but stay equipped and work. Weapons, holster and scabbard stay visible.

- **Backpacks** (0.58.0, 0.59.0): all 38 backpack meshes were pressed to her body by the user in `assets_private/backpack_fit_all.blend`; `tools/apply_backpack_fit.sh` writes `backpacks/<bare-body mesh>.fit`, and `BackpackFit` gives her that mesh whatever she wears. Couturier's recoloured backpacks use the same meshes and get the same fit. WTT - Content Backport's 3 backpacks (scene `backpack_fit_wtt.blend`, `apply_backpack_fit.sh wtt`) are unreadable in the game, so their files (version 2) carry the whole mesh; fitted by the user and installed 2026-11-28.
- **Glasses** (0.59.0, 0.60.0): 20 eyewear models placed by the user in `assets_private/eyewear_fit_all.blend`; `read_eyewear_fit.py` writes `eyewear/<first LOD0 base mesh>.fit`, and `EyewearFit` places them on her head. Glasses without a file stay hidden. In the hideout `HideoutEyewear` puts them on her ZZZ head (Hideout / Show her glasses).

## Burnice's glasses, 0.70.0

A new eyewear item, "Очки Бёрнис": a clone of the ESS "Crossbow" with its properties, sold by Ragman at loyalty level 1 for 5,000 roubles, for the player and for her. The game builds it from the Crossbow's model and the mod puts her mesh and texture on it (`BerniGlasses` in client and server; see [[Dev Log]] 2026-12-02). To move them: open `assets_private/berni_glasses/berni_glasses_fit.blend`, place `Berni_glasses` over the wireframe Crossbow, then
`blender -b assets_private/berni_glasses/berni_glasses_fit.blend --python tools/export_berni_glasses.py -- <abs output folder>`
and copy `berni_glasses.mesh`, `berni_glasses.png` and `berni_glasses_n.png` (the normal map) into the plugin's `items` folder. The lenses are a second submesh (red-orange in her map), drawn see-through in Unity's Standard shader (0.70.4). On her they sit by the Crossbow's fit.

## Shared inventory

Menu order 6, within 3 m, opens the game's loot screen with her equipment on the other side. Items move both ways. Three things make it work:

- Her items report as known and searched to the player (`SharedInventoryPatches`).
- `_examined` is set on her controller, because `Slot.Examined` asks the item's owner.
- Her dogtag refuses to move while she lives. It can be taken from her body.

What the player takes off her is his. When her gear is saved at an extraction it no longer holds those items. When it is not saved (he dies, goes missing or leaves, she dies, or the save fails), the client reports them at the raid's end (`/pulchra/gear/taken`, 0.69.0): what he keeps leaves her gear, and what he lost with his death goes to the insurer where insured, then leaves it too. Known limit: ammunition merged into his own stack, or split off hers, gets another id and is not found, so those rounds stay hers as well.

## Health tab

A "ЗДОРОВЬЕ" tab sits to the right of the "ДОБЫЧА" header of her inventory, sized and coloured from that header. Clicking it opens her health; only clicking "ДОБЫЧА" returns. Inside, laid out like the PMC's health screen: a labelled bar per body part with wounds below it, total health at the bottom, what to give her and the medicine in her rig, backpack and pockets. Her secure container is left out because the player cannot see it. Her silhouette is the user's `ui/silhouette_inventory.png`. It fills her inventory's `ScrollRect` frame, scrollbar included, from just below the tabs. While it is open, a `CanvasGroup` on the panel stops clicks, drags and scrolling from reaching her inventory. Drawn with IMGUI over the game's screen and anchored to the header (`ComplexStashPanel._complexGridName`), not a native game tab.

Passing her health controller to the screen, as tried in the reverted 0.7.0, only changed the player's own Health tab, and no tab appeared beside "ДОБЫЧА".

Related: [[Loot and Healing]], [[Gear Window]].
