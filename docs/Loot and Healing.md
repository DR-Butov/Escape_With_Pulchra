---
tags: [hideout-pulchra, ai]
---

# Loot and Healing

## Healing

Outside combat nothing starts her medicine, because her own layer replaces the logic that would. `FollowLogic.TreatWounds` checks once a second and uses first aid or a surgical kit. In combat, SAIN does it. She needs medicine in her gear: automatic gear may not include any, so give it to her through [[Gear#Shared inventory]].

The medicine list of the health tab counts only her rig, backpack and pockets. SPT's generator adds forced medical items to a PMC bot's secure container (`AddForcedMedicalItemsToPmcSecure`), which is the likely source of the many AFAKs the earlier list showed. The tab logs `Health tab: medicine by slot` to confirm it.

## Looting

Takes up to 8 of the most valuable loose items per search, by the database price. From a body that means rig, pockets and backpack, not worn gear, weapons or the secure container. Containers must be unlocked.

Loot stays in her inventory. The player takes it through the shared inventory or from her body. Nothing moves to the kit case automatically, so anything not taken by the end of the raid is lost.

## Searching on her own

On by default, switch with menu order 8 or [[Configuration]]. She goes when she has seen no enemy for 10 s and the target is within 15 m of her and 25 m of the player.

Limits that stop her getting stuck:

- Every target is tried only once, reached or not.
- Targets more than 2.5 m above or below her, or without a complete path, are skipped.
- Her own errand ends after 20 s, or when the player is over 35 m away.
- Any order from the player replaces it.
