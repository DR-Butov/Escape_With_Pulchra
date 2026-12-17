---
tags: [hideout-pulchra, status]
updated: 2026-12-02
---

# Status

Installed version: client plugin 0.70.1, folder `BepInEx\plugins\EscapeWithPulchra`; server mod 0.9.1, folder `user\mods\EscapeWithPulchraServer`. See [[Dev Log]] for how it got here.

## Confirmed in game

### Raid

| Feature | Evidence |
|---|---|
| Spawns beside the player, follows, never targets the player | Log and screenshots |
| Enemies and she treat each other as enemies | Log |
| Fights through SAIN; kills logged with her as the killer | Log |
| She opens fire first | User |
| She joins in when someone opens fire on the player, also on a hold order | User and log |
| Order menu, all orders, text on screen | Log and screenshots |
| Order keys 1 follow, 2 hold, 3 scout, 4 report, 5 search, 6 gear, 7 self-search (0.52.4); the key no longer uses the quick slot (0.56.0) | User |
| A fresh order breaks her out of SAIN combat | Log, 3 of 3 |
| Overtaking: she runs on past the player instead of stopping level with him (0.52.9) | User |
| Raider health values | Log |
| Treats her own wounds, searches bodies and containers, no freezing at containers (0.27.0) | User and log |
| Shared inventory, items move both ways | User |
| She reloads from ammunition the player gives her through the shared inventory | User |
| The player can take the weapon out of her hands through the shared inventory | User |
| A weapon given back through the shared inventory is taken into her hands (0.48.0) | User |
| The player dies while she lives | User |
| Her voice | User and log |
| SAIN personality set (Chad from 0.12.0) | Log |
| Her ammunition is used up; she refills magazines from her own rounds (0.32.0) | User and log |
| She shoots while orders move her, also at 20 m and more (0.61.0-0.62.3) | User and log |
| With her gun dry she takes another gun she can fire, also one moved to her back slot (0.62.3) | User |
| Shortcuts by his footsteps: the leaning-panel fence, up the panels and over (0.63.1) | User and log |
| Footsteps: crouching through a hole (0.63.2) | User |
| Her lines' box fits the text (0.64.0) | User |
| Footsteps through passages the navmesh is cut at, the brick wall passage (0.66.1) | User |
| Her special slots in her raid inventory: shown, items moved to and from them (0.66.1) | User |
| Probe: vault over a concrete block and a pipe, crouch through a hole, a chain of climbs without a teleport back (0.62.3) | User and log |

### Model

| Feature | Evidence |
|---|---|
| Proportions after bone shortening; weapon height; hands on the weapon, placed by the user in Blender | User |
| Hidden worn gear, except fitted backpacks and glasses | User |
| Her shooting and animation with the lowered weapon | User |
| Hitbox scale 0.85 improved the fit | User |
| Hair, coat and tail physics, 0.43.0: tail sway and leg clearance | User ("Хорошо") |
| Blinking with the user's `Blink` key | User |
| Her dogtag with its texture and normal map; her silhouette in the gear panel (0.44.x) | User |
| Backpacks pressed to her body, all 38 (0.58.0, 0.59.0) | User |
| Glasses on her in raid, on the confirmation screen and in the hideout, 20 models (0.59.0-0.60.1) | User |

### Gear and menus

| Feature | Evidence |
|---|---|
| Automatic gear matched to the player's tier | Log |
| Gear tab "НАПАРНИК": her gear beside the player's inventory, locked in raid | User |
| Her gear goes into raids; loot kept on extraction; gear lost on death | User and log |
| Her pockets: what the player put in them is kept (0.54.0) | User |
| Through a transit: she arrives (0.45.1), her loot is carried and kept at the final extraction (0.45.2), her armour and rig stay on (0.52.8) | User |
| Dead before a transit: she does not come into the rest of the chain (0.48.0) | User |
| Insurance tabs; her items insurable and shown insured in raid (0.32.1) | User |
| Her insured items returned by the insurer after her death (0.32.0, 0.54.0) | User |
| Her dogtag: cannot be taken while she lives, inspectable in the stash, worn in raid | User |
| "ЗДОРОВЬЕ" tab: style, size, returning by "ДОБЫЧА", list of visible medicine | User |
| Her health panel scrolls with her gear list (0.52.4) | User |
| Stash health panel raised, raid health tab head plate centred (0.45.1) | User |
| Loading screen: her row under the player's, her name, rank mark, eye opening her gear (0.49.1) | User |
| Her preview on the confirmation screen shows at once (0.53.2) | User |
| "Take into raid" switch under her preview (0.56.0) | User |
| Physics, hand, model and menu settings fixed and out of F12 (0.50.0) | User ("Всё работает") |

| Burnice's glasses: sold by Ragman, worn by the player and by her, dark frame, red see-through lenses, new description (0.70.4, server 0.9.1) | User ("теперь всё работает как надо") |

### Other mods

| Mod | Evidence |
|---|---|
| DynamicMaps, Raid Review (0.55.0) | User |
| PitFireTeam 1.1.3, with MoreBotsAPI updated past 2.1.1 (0.57.0) | User |

### Hideout

| Feature | Evidence |
|---|---|
| She appears upright without the mask, the greeting plays, F7 records spots | User and log |
| Navmesh from the floor drawn by hand (0.29.0), shown with F8 | User |
| Wandering and spots (0.30.0) | User ("работает") |
| Her original ZZZ model without the mask, with her own walk and idle (0.47.0) | User ("модель перенесена отлично, проблем нет") |
| Her face: expressions with her lines, mouth with her voice (0.51.0) | User ("Мимика работает") |
| Toon shader with lights chosen by the mod and the light squeeze (0.51.3); no pink or black materials | User |
| Her weapons and mask placed per area level (0.52.0) | User |
| Her things in the water closet, generator and kitchen, levels 0 to 3; the redrawn floor (2026-12-02) | User |

## Installed, not yet confirmed

| Item | What to check |
|---|---|
| Bring-near after her spawn (0.52.8, 0.53.3) | Spawned more than 30 m away, she is teleported behind the player once, and not after an order |
| Insured marks: in her gear seen from the loading screen (0.52.5), after a raid where the player died (0.52.7) | Insured items show the mark at once |
| 0.54.0 fixes besides pockets | An item that does not fit her stays in its slot; her items the player carried out are not also returned by the insurer; she leaves neutral groups alone until they attack |
| First start message in the companion tab (0.56.1) | On a fresh profile the tab says to restart the game |
| Loot target fixes | She should no longer stand at a box on another floor |
| Order fire details (0.61.0) | Not through the player, holding fire for a friend in the line |
| Server 0.7.1 | No "Random gear" request at every start once she wears gear |
| Review fixes (0.69.0, server 0.8.0) | Her item in his secure container, he dies: it stays his and leaves her gear (server log `Her gear stays, less what the player took off her`); bring-near after a far spawn holds; order fire holds for a friend on the line; Therapist still heals; she never walks off to an exit |
| Treatment, all her own (0.66.3) | Bleeding with a bandage or tourniquet, a destroyed leg with one surgical kit use, a splint on a fracture, health with her medical kit; the tab asks only for what she lacks. Log `Meds:` |

## Open issues

| Issue | Note |
|---|---|
| No activities in the hideout since 0.47.0 | New clips are to be made on her ZZZ skeleton |
| No physics solver in the hideout | Her ZZZ clips move her ponytail, tail, hair and coat bones themselves; a solver would only add sway at starts, stops and turns |
| Ctrl+click moves items to her while "ЗДОРОВЬЕ" is open | Known and not critical, per the user |
| Shoulders are wider than her model | Narrowing them would pull the hands off the weapon |
| Hitboxes may be taller than the model | The user's impression, not measured |

## Waiting for the user

- **Hideout animations:** new clips for the activities, made in `assets_private/hideout/hideout_anim.blend`.

## Dropped

- 0.45.0 joints from the hideout rig: rejected by the user, undone in 0.45.1.
- Rule-made blinks (0.41): both looked wrong to the user.
- The old rig's sofa and stove clip sets, after the ZZZ model replaced it (0.47.0).
