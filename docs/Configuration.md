---
tags: [hideout-pulchra, reference]
---

# Configuration

File: `D:\SPT\BepInEx\config\pulchra.companion.cfg`. Also available through the in-game configuration manager.

| Section | Setting | Default | Meaning |
|---|---|---|---|
| Controls | Order menu key | `J` | Opens the menu |
| AI | Engage distance while following | 80 | Metres at which she starts a fight while following |
| Gear | Random gear after her death | false | New random set after her death. See [[Gear Window]] |
| Gear | Free ammunition | false | The game tops up her ammunition, as for other bots |
| Audio | Voice volume | 1 | Her voice, 0 to 1. The game's volume setting also applies |
| Hideout | Spot key | `F7` | Logs the player's spot against the nearest built area and moves her there. See [[Hideout]] |
| Hideout | Navmesh view key | `F8` | Shows or hides the navmesh built for her, with her path to the point the player looks at. See [[Hideout#Navmesh, 0.22.0]] |
| Hideout | Show her glasses | `true` | She wears the glasses from her gear in the hideout, if they have a place on her (`eyewear` folder). |
| Debug | Enable test enemy key | false | Enables `F9` and `F10` below, and logs her state every 5 s instead of 30 s |
| Debug | Invulnerable player | false | Keeps a stray bullet from ending a test |
| Debug | Invulnerable companion | false | Lets orders be tested without her dying |

## Fixed since 0.50.0

At the user's request these left the configuration manager, fixed at the values the user had set: hitbox scale 0.85; physics on, with the per-part values in [[Secondary Motion#Settings]]; blinking on; hands untuned; her menu model brightness 1.5; her health panel folded at start (a click still unfolds it, remembered until the game closes). Motion recording (F6) is gone with them. Their old lines stay in the file and are ignored.

At the user's request, 0.53.4: the language always follows the game; walking ahead of the player and shots from her eyes are always on; searching on her own is hidden here, since order 7 switches it, but is still saved in the file.

## Test keys

Only with `Enable test enemy key`:

- `F9`: spawns a hostile scav 8 m in front of the player
- `F10`: stands her 2.5 m in front of the camera, facing the player
- `F11` (0.62.0, probe): she turns to the player, walks straight at him and tries the game's vault each frame, for up to 4 s
- `F6` (0.62.0, probe): she crouches and walks straight at the player, off the navmesh if need be, until 1.5 m from him, stuck for 1.5 s, or 8 s

Both probes log `Move probe ...` lines: the navmesh agent sizes and her vaulting ability once a raid, what a ray at 0.3 to 1.8 m meets towards the player, her player state, pose and distance from the navmesh every 0.5 s, and why a vault was refused. A pull back by the bot mover shows as a `Jump:` warning.
