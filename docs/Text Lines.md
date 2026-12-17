---
tags: [hideout-pulchra, ui]
---

# Text Lines

Her speech is in `lines.ru.json` (Russian) and `lines.eng.json` (English) next to the plugin, written by the user; both have the same groups and placeholders. Edit them freely and restart the game; no rebuild is needed. Source copies: `src/client/lines.*.json`.

The rest of the mod's text (order menu, tabs, health panels, notifications) is in `ui.ru.json` and `ui.eng.json`, in the same way. Counted nouns are written as forms separated by `|`: three for Russian (`патрон|патрона|патронов`), two for English (`round|rounds`).

The language follows the game: Russian when the game is in Russian, English otherwise. There is no setting for it since 0.53.4. Her voice clips are English either way.

Each group holds variants, and one is chosen at random. Placeholders are filled in:

| Placeholder | Meaning |
|---|---|
| `{dir}` | Direction relative to the player |
| `{distance}` | Metres from the player |
| `{enemy}` | Enemy name |
| `{items}` | List of items |
| `{count}` | A number |
| `{hp}`, `{ammo}`, `{order}`, `{visible}` | Report values |

Groups cover orders, enemy sightings by type, kills, wounds, friendly fire, reports, looting, treatment, idle talk and death. A dead companion stays silent: only the `death` group may speak after she dies.

Lines appear at the left of the screen for 12 s, and at most 6 at a time.

Voice: see [[Voice]].
