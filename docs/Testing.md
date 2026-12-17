---
tags: [hideout-pulchra, testing]
---

# Testing

The running game is the only real test. Builds, renders and automated in-game tests need the user's agreement first: see `CLAUDE.md`.

## Build and install

```
cd src/client && dotnet build -c Release
cd src/server && dotnet build -c Release
```

Back up `SPT_Runtime\user\profiles` and `BepInEx\config`, then copy:

- `PulchraCompanion.dll`, `lines.ru.json`, `lines.eng.json`, `ui.ru.json`, `ui.eng.json` to `BepInEx\plugins\EscapeWithPulchra`
- the user's pictures: `ui\silhouette_inventory.png`, `ui\silhouette_health.png`, `dogtag\dogtag.png`, `dogtag\dogtag_spec.png` (sources in `D:\spt_vaib_mods\Models\Силуэт Пульхры` and `Жетон Пульхры`)
- `assets_private\model\*` to `BepInEx\plugins\EscapeWithPulchra\model`
- `PulchraServer.dll` to `SPT_Runtime\user\mods\EscapeWithPulchraServer`

Client-only changes need a game restart, not a server restart.

## Reading the log

`D:\SPT\BepInEx\LogOutput.log` is overwritten at each game start, so read it before launching again.

| Line | Tells you |
|---|---|
| `Companion spawned: ... head=35 chest=160` | Spawn and health |
| `Gear roll`, `Main weapon` | Gear choice |
| `Model applied`, `Hitboxes scaled` | Model |
| `Control: orders/SAIN (reason)` | Who controls her, and why |
| `Order:` | Orders given |
| `Pulchra says [group]:` | Her speech |
| `Companion fired`, `Companion killed`, `Companion was killed by` | Real combat. A nearby enemy dying proves nothing: check the killer |
| `Treating herself`, `Looted` | Medicine and loot |
| `SAIN personality fixed at Normal` | Personality |

## Automated driving

Tools from the Universal Modder plugin: `um win drive`, `um win shot`.

- Game click points at 1920x1080: Escape 960,642; next and ready 960,942; Factory 695,392; Customs 780,432. Launcher start 965,32.
- One full camera turn is about 4900 units of `rel`. Positive Y looks down.
- `mdown` needs coordinates, `mup` does not.
- `um win shot` hangs on a static window such as the launcher.
- Keep Customs for looks: spawn points can be dark, so run `F10` and check several.

## Lessons

- Invulnerability on: a stray bullet ends the raid and costs the gear. It is `Debug/Invulnerable player`.
- Restore a profile from `C:\Users\User\.universal-modder\backups`, using the full snapshot path.
- Commit only after a build succeeded. One script committed code that did not compile.
