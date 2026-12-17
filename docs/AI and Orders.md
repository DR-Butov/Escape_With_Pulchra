---
tags: [hideout-pulchra, ai]
---

# AI and Orders

## Layers

| Layer | Priority | Role |
|---|---|---|
| SAIN Flashed, Avoid Threat | 85, 80 | Always outrank orders, on purpose |
| `PulchraFollow` | 26 | Orders, when `ShouldFight` says no |
| SAIN Extract, Squad, Solo | 24, 22, 20 | Combat; extract is effectively blocked by her layer |
| `PulchraFollowFallback` | 19 | Stops vanilla patrol walking her away |
| ORBIT | 19 | Excluded for her through `IsExcludedRole` |

## When she fights

`FollowLayer.ShouldFight` runs twice a second:

1. A fresh order wins for 6 s, whatever is happening.
2. If someone opened fire on the player in the last 20 s, within 150 m of her, she fights them, whatever her order or distance. She is told who and where through `BotsGroup.ReportAboutEnemy`. A hit counts, and so does a shot from a bot whose goal is the player, even a miss.
3. Past the order's leash, she obeys.
4. Otherwise she fights if she was hit in the last 5 s, or saw a living enemy in the last 5 s within the order's range.

| Order | Leash | Engage range |
|---|---|---|
| Follow | 40 m from the player | 80 m, configurable (beyond it she still shoots on the move, see below) |
| Hold | 20 m from the point | Any distance |
| Scout, check body, loot | None | 25 m |

Each hand-over is logged as `Control: orders|SAIN (reason), order=...`, which is the way to judge this behaviour from a log.

## Shooting under orders, 0.61.0

Before 0.61.0 she held fire whenever orders had control: while a fresh order ran, past the leash, and at enemies beyond the engage range. Now the order keeps moving her and `OrderFire` shoots on the way:

- **Target:** the nearest living enemy she sees and can shoot (`EnemyInfo.IsVisible` and `CanShoot`) within 150 m, rechecked 4 times a second; the current one is kept while it stays shootable.
- **Aim:** the game's own aiming, `CurrentAiming.SetTarget` and `NodeUpdate` each frame. It turns her itself (`BotAimingData.LookTo`), since SAIN's steer patch steps aside when SAIN has no active layer, which `SainControl` ensures while orders run. The order's logic then neither turns her look nor sprints her: a bot cannot aim while sprinting.
- **Fire:** `ShootData.Shoot` once the aim is complete. With SAIN loaded its rate-of-fire patch fires instead, with SAIN's bursts. She holds fire when the player is closer than the target and within 1 m of the line of fire, or when the game's own friendly-fire check says so.
- **Reload:** with an empty magazine she reloads, also under orders.
- **Release:** trigger and aim are let go when the target goes and when SAIN or another layer takes over.

Log lines: `Order fire: at <name>, <m> m, order=...`, `Order fire: shot at ...` (at most every 3 s), `Order fire: holding, a friend is in the line of fire`, `Order fire: stopped`.

## Orders

Menu key `J`, then a number. See [[Configuration]].

| Key | Order | Behaviour |
|---|---|---|
| 1 | Follow | Stays within 5-7 m, runs when more than 12 m behind |
| 2 | Hold | Goes to the player's position, faces the player's view at that moment |
| 3 | Scout | Goes to the aimed point, reports, returns |
| 4 | Report | Health, rounds in the magazine, current order, visible enemies |
| 5 | Search | Takes valuables from the aimed or nearest body or container, see [[Loot and Healing]] |
| 6 | Open gear | Shared inventory within 3 m, see [[Gear]] |
| 7 | Self-search | Switches her own looting on or off |

Since 0.52.4 the menu has no "Check body" (it went to the aimed body and listed weapons, magazines, rounds and medicine): Search covers bodies too (user, 2026-11-20). Its code (`CompanionOrders.CheckBody`) is kept, unused. The menu lines carry no hints in brackets any more.

## Hostility

She gets her own bot group. Any group hostile to the player and she become mutual enemies (`Companion.MirrorPlayerHostility`), since vanilla bot-versus-bot rules do not guarantee it. Her group can never add the player as an enemy, even when shot.

## Idle behaviour

While standing by, she looks in random directions and sometimes at the player, changing every 3-8 s.

## SAIN personality

Always `Normal` at difficulty `hard`, through a last-priority postfix on `PersonalityDictionary.GetPersonality`, which also beats SAIN Personality Mixer.
