#!/bin/bash
# The diggers' props (#11397), authored geometry to game content, by the dungeon kit's mesh texturing pillar (asset-pipeline
# legacy/experiments/dungeon-kit): the plain paint from geometry (paint.py), views and lit views of it (lit_views.py),
# Qwen repainting each lit view after the piece's crop of the round-three works sheet (repaint-prompt.txt, led by the
# piece's materials from materials.txt) with the light divided back out, baked onto the same UVs, then reduced as pixel
# art at 32 texels/m. Qwen first redraws each crop with its curling wave ornament made straight grooves
# (straighten-prompt.txt, refs/ to refs-straight/): a repaint copies the reference's curls whatever its prompt says.
# Writes content/game/textures/dungeon-kit/<piece>.png and
# content/game/models/dungeon-kit/<piece>.prop-mesh.json (and .collider.json for a colliding piece).
#
# Run from the repository root, one step or all of them, for some pieces or all:
#   authoring/tools/diggers/build.sh [author|paint|views|refs|qwen|bake|game|all] [PIECE ...]
# Qwen runs on Patch's 5090 (asset-pipeline tools/texture-edit/qwen_edit.py; check `art-tools status` first). A view Qwen
# got wrong is left out of the bake by moving its edit_N.png into left-out/ (the bake skips a view with no edit).
# Its work lands in authoring/assets/props/diggers/ (ignored; back it up with authoring/tools/assets-sync.sh push).
set -euo pipefail
ROOT=$(cd "$(dirname "${BASH_SOURCE[0]}")/../../.." && pwd)
TOOLS=$ROOT/authoring/tools/diggers
A=$ROOT/authoring/assets/props/diggers
C=$ROOT/content/game
AP=${ASSET_PIPELINE:-$ROOT/../asset-pipeline}
[ -d "$AP/tools/texture-edit" ] || AP=/home/agent/dev/asset-pipeline
KIT=$AP/legacy/experiments/dungeon-kit
STELE=$AP/live-evidence/stele-place-study-20261017/scripts
BLENDER="blender -b --factory-startup --python-exit-code 1 --python"

STEP=${1:-all}; shift || true
ALL="digger-portal digger-sluice-gate digger-flume digger-monitor digger-valve-stand digger-torch-standard digger-barricade"
PIECES=${*:-$ALL}

# Per piece: the paint master's size, the views (view_paint.py render options), the reduction's target luminance and
# whether it collides.
size() { case $1 in digger-portal|digger-sluice-gate) echo 4096 ;; *) echo 2048 ;; esac; }
views() {
  case $1 in
    digger-portal) echo "--camera-list $TOOLS/portal-cameras.json" ;;
    digger-flume|digger-valve-stand|digger-monitor) echo "--views 4 --elevation 20 --top" ;;
    *) echo "--views 4 --elevation 15" ;;
  esac
}
luminance() { case $1 in digger-sluice-gate) echo 0.4 ;; *) echo 0.33 ;; esac; }
# The Den task a piece's Qwen work is ledgered under.
task() { case $1 in digger-barricade) echo 11399 ;; *) echo 11397 ;; esac; }

for X in $PIECES; do
  W=$A/work/$X; Q=$W/qwen; mkdir -p "$W" "$Q"
  if [[ $STEP == author || $STEP == all ]]; then
    $BLENDER "$TOOLS/props.py" -- "$A/authored" "$X" 2>&1 | grep AUTHORED
  fi
  if [[ $STEP == paint || $STEP == all ]]; then
    # New UVs: every later step must run again.
    rm -rf "$Q"; mkdir -p "$Q"
    $BLENDER "$TOOLS/paint.py" -- "$A/authored/$X.glb" "$W/$X-painted.glb" "$W/master.png" --size "$(size "$X")" 2>&1 | grep -E "PAINTED|fit"
  fi
  if [[ $STEP == views || $STEP == all ]]; then
    # shellcheck disable=SC2046
    (cd "$AP" && $BLENDER tools/texture-edit/view_paint.py -- render "$W/$X-painted.glb" "$Q" $(views "$X") --size 1024 2>&1 | grep VIEWS)
    $BLENDER "$TOOLS/lit_views.py" -- "$W/$X-painted.glb" "$Q" 2>&1 | grep -c SHADED
  fi
  if [[ $STEP == refs || $STEP == all ]] && [[ ! -f $A/refs-straight/$X.png ]]; then
    mkdir -p "$A/refs" "$A/refs-straight"
    # A crop is a box of the round-three works sheet, or {"sheet", "box", "straight"} for another sheet's piece.
    straight=$(python3 -I -c 'import json, sys; from PIL import Image
crop = json.load(open(sys.argv[1]))[sys.argv[2]]
crop = crop if isinstance(crop, dict) else {"box": crop}
Image.open(sys.argv[3] + "/" + crop.get("sheet", "round3/works.png")).convert("RGB").crop(tuple(crop["box"])).save(sys.argv[4])
print("yes" if crop.get("straight", True) else "no")' "$TOOLS/crops.json" "$X" "$ROOT/authoring/assets/creatures/digger/concept" "$A/refs/$X.png")
    if [[ $straight == yes ]]; then
      (cd "$AP" && python3 tools/texture-edit/qwen_edit.py --image "$A/refs/$X.png" --prompt "$(cat "$TOOLS/straighten-prompt.txt")" \
        --out "$A/refs-straight/$X.png" --seed "$(task "$X")" --ledger craftsurvive --ledger-tag project=craftsurvive --ledger-tag "task=$(task "$X")" \
        --ledger-tag family=digger-bronze --ledger-tag role=reference-edit --ledger-tag "subject=$X" | tail -1)
    else
      cp "$A/refs/$X.png" "$A/refs-straight/$X.png"
    fi
  fi
  if [[ $STEP == qwen || $STEP == all ]]; then
    (cd "$AP" && QWEN_TASK=$(task "$X") QWEN_FAMILY=digger-bronze QWEN_PROMPT="$(grep "^$X:" "$TOOLS/materials.txt" | cut -d: -f2-) $(cat "$TOOLS/repaint-prompt.txt")" \
      python3 "$KIT/qwen_views.py" "$Q" "$A/refs-straight/$X.png" "$(task "$X")" | grep -c edited)
  fi
  if [[ $STEP == bake || $STEP == all ]]; then
    (cd "$AP" && $BLENDER tools/texture-edit/view_paint.py -- bake "$W/$X-painted.glb" "$Q" "$Q/$X-qwen.glb" --uv keep --mode replace \
      --threshold 0 --keep-global-shift --view-weight-power 8 2>&1 | tail -1)
    python3 "$STELE/glb_image.py" "$Q/$X-qwen.glb" "$Q/master.png"
    python3 -I "$STELE/dilate.py" "$Q/master.png" "$Q/master-dilated.png"
  fi
  if [[ $STEP == game || $STEP == all ]]; then
    mkdir -p "$C/textures/dungeon-kit" "$C/models/dungeon-kit"
    python3 -I "$STELE/pixel_reduce.py" "$Q/master-dilated.png" "$C/textures/dungeon-kit/$X.png" --factor 4 --colors 16 --accent-colors 3 \
      --luminance "$(luminance "$X")" | tail -1
    $BLENDER "$KIT/to_prop_mesh.py" -- "$Q/$X-qwen.glb" "$C/models/dungeon-kit/$X.prop-mesh.json" "$X" "textures/dungeon-kit/$X.png" 2>&1 | grep PROPMESH
    $BLENDER "$KIT/to_collider.py" -- "$A/authored/$X.glb" "$C/models/dungeon-kit/$X.collider.json" "$X" 400 2>&1 | grep -iE "collider|rror" | tail -1
    glow=$A/authored/$X-glow.glb; [[ $X == digger-torch-standard ]] && glow=$A/authored/digger-torch-glow.glb
    if [[ -f $glow ]]; then
      # A flame draws in a plain emissive material (kit.json's emission): its paint only lays the UVs a prop mesh carries.
      g=$(basename "$glow" .glb); mkdir -p "$A/work/$g"
      $BLENDER "$TOOLS/paint.py" -- "$glow" "$A/work/$g/$g-painted.glb" "$A/work/$g/master.png" --size 256 2>&1 | grep -E "PAINTED|fit"
      $BLENDER "$KIT/to_prop_mesh.py" -- "$A/work/$g/$g-painted.glb" "$C/models/dungeon-kit/$g.prop-mesh.json" "$g" "textures/dungeon-kit/relic-glow.png" 2>&1 | grep PROPMESH
    fi
  fi
done
