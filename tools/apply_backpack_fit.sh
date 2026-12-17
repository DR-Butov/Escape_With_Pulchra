#!/bin/bash
set -o pipefail
# Carries the backpacks pressed in assets_private/backpack_fit_all.blend into the game. Run with the game closed.
R="$(cd "$(dirname "$0")/.." && pwd)"
# The newest Blender: a scene saved by a newer one may not read right in an older one.
BLENDER="/c/Program Files (x86)/Steam/steamapps/common/Blender/blender.exe"
[ -x "$BLENDER" ] || BLENDER="/c/Program Files/Blender Foundation/Blender 5.2/blender.exe"
# The game's backpacks; with "wtt", WTT - Content Backport's in their own scene; with "cag", WTT-CAG's.
SCENE="$R/assets_private/backpack_fit_all.blend"
FOLDER="$R/assets_private/backpacks"
if [ "$1" = "wtt" ]; then
    SCENE="$R/assets_private/backpack_fit_wtt.blend"
    FOLDER="$R/assets_private/backpacks_wtt"
fi
# With "cag", WTT-CAG's backpacks and the armband.
if [ "$1" = "cag" ]; then
    SCENE="$R/assets_private/backpack_fit_cag.blend"
    FOLDER="$R/assets_private/backpacks_cag"
fi
TARGET=/d/SPT/BepInEx/plugins/EscapeWithPulchra/backpacks
LOG="$R/assets_private/apply_backpack_fit.log"

if tasklist | grep -qi 'EscapeFromTarkov'; then echo "Close the game first: nothing was changed."; exit 1; fi

# Read into a fresh folder first: a scene that cannot be read must not leave half the files changed.
NEW="$(mktemp -d)"
PYTHONIOENCODING=utf8 "$BLENDER" -b "$SCENE" --python-exit-code 1 --python "$R/tools/read_backpack_fit.py" -- "$FOLDER" "$NEW" > "$LOG" 2>&1 \
    || { tail -5 "$LOG"; rm -rf "$NEW"; echo "Reading the scene failed: nothing was changed."; exit 1; }
grep "@@" "$LOG"

BACKUP="$R/assets_private/backpacks_installed_$(date +%Y%m%d_%H%M%S)"
mkdir -p "$TARGET" && cp -r "$TARGET" "$BACKUP" || { rm -rf "$NEW"; echo "Backup failed: nothing was changed."; exit 1; }
# Only this scene's backpacks: the other scene's files stay.
for JSON in "$FOLDER"/*.json; do
    MESH="$(basename "$JSON" .json)"
    case "$MESH" in *_map|names) continue ;; esac
    rm -f "$TARGET/$MESH.fit" "$FOLDER/$MESH.fit"
done
cp "$NEW"/*.fit "$TARGET"/ 2>/dev/null
cp "$NEW"/*.fit "$FOLDER"/ 2>/dev/null
rm -rf "$NEW"
echo "Done: $(ls "$TARGET"/*.fit 2>/dev/null | wc -l) fitted backpacks in the game. The previous ones are in $BACKUP."
