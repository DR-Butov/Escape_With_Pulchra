#!/bin/bash
set -o pipefail
# Carries the saved hand fit scene into the installed model. Run with the game closed.
R="$(cd "$(dirname "$0")/.." && pwd)"
BLENDER="/c/Program Files/Blender Foundation/Blender 5.2/blender.exe"
MODEL="D:/spt_vaib_mods/Models/Жены.blend"
TARGET=/d/SPT/BepInEx/plugins/EscapeWithPulchra/model/pulchra.mesh

if tasklist | grep -qi 'EscapeFromTarkov'; then echo "Close the game first: nothing was changed."; exit 1; fi

NEW="$R/assets_private/model/pulchra.mesh"
LOG="$R/assets_private/apply_hand_fit.log"
STAMP="$(mktemp)"

# --python-exit-code: a script that fails must not end with the old model put back in as if it were new.
"$BLENDER" -b "$R/assets_private/hand_fit.blend" --python-exit-code 1 --python "$R/tools/read_hand_fit.py" -- "$R/assets_private/hand_fit.json" > "$LOG" 2>&1 || { tail -5 "$LOG"; echo "Reading the hand fit failed: nothing was changed."; exit 1; }
"$BLENDER" -b "$MODEL" --factory-startup --python-exit-code 1 --python "$R/tools/export_pulchra.py" -- "$R/assets_private/eft_ref/eft_skeleton.json" "$R/assets_private/model" > "$LOG" 2>&1 || { tail -5 "$LOG"; echo "The export failed: nothing was changed."; exit 1; }
[ "$NEW" -nt "$STAMP" ] || { tail -5 "$LOG"; echo "The export wrote no new model: nothing was changed."; exit 1; }
rm -f "$STAMP"
grep -oE '"hand_fit_vertices": [0-9]+' "$LOG"

BACKUP="$TARGET.$(date +%Y%m%d_%H%M%S).bak"
cp "$TARGET" "$BACKUP" || { echo "Backup failed: nothing was changed."; exit 1; }
cp "$NEW" "$TARGET" || { echo "Copy failed."; exit 1; }
cmp "$NEW" "$TARGET" && echo "Done: the hand fit is in the game. The previous model is $BACKUP."
