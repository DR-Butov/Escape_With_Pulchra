---
tags: [hideout-pulchra, voice]
---

# Voice

Her voice plays separately from her on-screen text, by the user's choice: the clips are in English and the text is in Russian, and they share a situation, not wording. Since 0.73.0 a phrase can have its own recording: `"group#index"` in `voice.json` (index: the phrase's place in the group in `lines.*.json`, the same in both languages) plays with that phrase; other phrases of the group play any clip of the group. `CompanionVoice` plays clips through the game's own `BetterAudio.PlayAtPoint`, in its speech group, and keeps the sound on her head while she moves. She can be heard within 40 m.

## Files

`BepInEx/plugins/EscapeWithPulchra/voice/` holds the clips and `voice.json`, which maps each situation to its clips. Both can change without a rebuild, but are read once at game start. The audio belongs to HoYoverse and stays out of git. Transcripts are in `assets_private/voice/transcripts.json`, from `tools/transcribe_voice.py`.

At load, each clip is decompressed and its samples kept in managed memory. The game calls `AudioSettings.Reset` as each raid starts (`AudioUtils.ResetAudioBuffer`, from `LocalGame`), which empties every clip made earlier, so `VoiceClip` rebuilds an `AudioClip` from the samples when it finds one empty.

## Situations

A situation with text plays whenever that text is shown, sharing its cooldown. These have no text:

| Situation | When | Cooldown |
|---|---|---|
| `shooting` | She fires | 30 s |
| `enemy_close` | A visible enemy within 8 m of her | 20 s |
| `player_kill` | The player kills someone within 30 m of her | 30 s |
| `long_look` | Crosshair within 10 degrees of her head for 4 s, within 8 m, line clear, no enemy visible | 120 s |
| `player_far` | The player is over 30 m from her while she follows, no enemy visible | 90 s |
| `player_idle` | The player has stayed within 1 m of one place for 90 s, no enemy visible | 300 s |
| `player_hit` | The player loses 3 % of his health or more within one 0.5 s check | 60 s |
| `player_in_way` | Under an order, the player steps into her line of fire and she holds fire (`OrderFire`) | 20 s |
| `enemy_more` | A new enemy is announced within 15 s of the last one (the text still says where) | 30 s |
| `no_ammo` | None of her guns can shoot any more, not even after a reload (`CompanionAmmo.CanFireAny`) | 60 s |
| `reload` | The game has her say `OnWeaponReload` | 20 s |
| `grenade_throw` | `OnGrenade` | 10 s |
| `grenade_warning` | `OnEnemyGrenade` (`BotBewareGrenade`), or the player's own grenade (not smoke) coming down within 15 m of her (`BotsController.OnGrenadeThrow`, its danger point by `AIGrenadeHelper.FindDangerPoint`) | 10 s |
| `player_aims` | The player aims down his sights at her for 1 s: within 60 m, his line of sight within 0.5 m of her chest, line clear ("Getting feisty.", "Get away from me!", "Why are you looking at me like that?") | 60 s |
| `under_fire` | `BotMemory.SetUnderFire`, not from the player or herself | 45 s |
| `leg_broken` | `BotMemory.EffectStartedEvent`: a fracture on a leg | 60 s |
| `bleeding` | `BotMemory.EffectStartedEvent`: a bleeding | 60 s |
| `extraction` | The player's exfil timer starts (`EndByExitTrigerScenario.StartExtraction`; a shared countdown such as a car does not come through it) | 60 s |
| `extraction_car` | A car's countdown starts with the player in its zone (`EndByExitTrigerScenario.OnStatusChangedHandler`: a shared-timer exit with a fare turns to `Countdown`); "Are you sure he can be trusted?", "So, you pay for the car" | 60 s |

`heal_splint` (with text) replaces `heal_start` when `CompanionMeds` starts treating a fracture. The player's death has no line, at the user's word (0.73.0 removed `player_death`).

Only one clip plays at a time. A new one is skipped while she is speaking, except `death`, which cuts in. The same clip does not repeat twice in a row when a situation has several.

## Game's bot voice

`BotVoicePatches` silences `Play`, `Queue` and `PlayExternal` on her `BaseSpeaker`, including breathing and pain. Since 0.73.0 `SituationPatches` catches what the game has her say (`Player.Say`, `BotTalk.Say`, `BotTalk.TrySay`) and plays her own clips for the reload and grenade triggers instead.

## Kept for later

Unassigned: `Chain_Attack_10` ("All right, together now!").

## Hideout

Since 0.51.0 the hideout lines are in `voice.json` and said with her expressions (see [[Hideout#Her face, 0.51.0]]): `hideout_greeting` (`Assist_14`, "Sleepyhead."), `hideout_smile` (`Quality_Time_Smile_03`), `hideout_laugh` (`Quality_Time_Laugh_01`, `_02`), `hideout_surprised` (`Quality_Time_Surprised_01`, `_02`), `hideout_excited` (`Quality_Time_Excited_03`). Since 0.72.0 also `hideout_doubt` and `hideout_embarrassed` (expressions `doubt` and `embarrassed`, both among the looked-at reactions), more variants of the four above, and `hideout_eat`, played when a clip set starts whose clip name has the word `Eat` between underscores (such as `Pulchra_Kitchen_Eat`; no such clip yet).

Since 0.72.0 some clips come from a second source the user found (`D:\spt_vaib_mods\VS_Wav`: WAV with a JSON per file giving the game's file name and its transcription). Taken, at the user's choice, converted to mono Vorbis and named `VO_Pulchra_Fellini_<Accompany|Level|Ongoing|GalGame>_...` in `D:\spt_vaib_mods\Voice`: `DistanceFar` (player far), `Turn` (player idle), `FollowStop_02/03` (hold), `MenuHello_01..03` (raid start), `GameShop_Kill`, `GameShop_Win` (her kills), `GameShop_Die` (player death), `Level_Chapter4_01..03` (hit, heavily wounded, boss), `Ongoing_Ride_Loot_01` (loot), `GalGame_903_025` (friendly fire), `Eyek_02` (long look), the wordless `Doubt`, `Embarrassed`, `Excited`, `Laugh`, `Smile`, `Surprised` and `Eat`. Six of the wordless ones were the same recordings as `Quality_Time_*` clips already in use (correlation above 0.99) and were not added. Not used at the user's word: `FollowStop_01`, `Ongoing_..._001` ("let's hurry"), photo lines, greeting, petting and drink candidates, the story dialogues, and 63 files without name or transcription. `CompanionVoice.PlayAt` returns the line playing with its loudness envelope (60 a second, peak 1), which moves her mouth.

Related: [[Text Lines]], [[Configuration]], [[Roadmap]].

0.73.0 adds the rest of the user's choices. From `VS_Wav`'s untitled clips (transcribed, see [[Dev Log#2026-12-03]]), named `VO_Pulchra_Fellini_VS_<id>.ogg`: "Payment received" (raid start), "Let's go" (follow), "Go for it" and "This'll cost extra" (scout), "This is gonna cost extra" (hold), "Worthy prey" and "another lesson" (PMC), "This one won't be easy" (boss), "Since when does this happen?" (enemy close), "Tch, more?" (more enemies), three kill taunts, "Move, will ya?", "Get out of the way!", "Don't stand there!" (player in the way), "Is our prey giving you trouble?" (player hit), "Here it goes" (grenade), "Not great" (heavily wounded), "What a mess" and "Don't get your hopes up" (empty body or loot), "What a hassle!" (no path, timeout), "Get away from me!" (friendly fire), four shooting grunts. From `D:\spt_vaib_mods\Voice samples\Raid` (the user's recordings, named by their line), `VO_Pulchra_Raid_<words>.ogg`: phrases of the lines files voiced word for word (autoloot on and off, check body, loot, backpack full, three idle lines, "I've been hit hard", "I'm under fire", "Look what I found", and `heal_start#1`, whose English text now reads "Cover up, I'm bandaging" as recorded), and new situations (reload, no ammo, under fire, broken leg, bleeding, splint, extraction, both grenade lines, player hit). The basement line ("you seriously chose to live in a damp basement") is a `hideout_greeting`. Four purrs from `Voice samples\Hideout` (`Pulchra_Purr_01..04`, raised to peaks near -8 dB) are `hideout_purr`, said with the `pet` expression, whose `Talks: false` keeps her mouth still.

Since 0.74.0 `hideout_range_blocked` (three lines of the user's, `VO_Pulchra_Hideout_*`): said at the range with the `doubt` expression when the player steps into her line of fire, at most every 15 s.
