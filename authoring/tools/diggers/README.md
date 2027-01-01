# The diggers' props

Editable Blender and Python sources for the diggers' excavation props and barricade pieces.
Design lives on den-wiki ([Wandering Years](https://wiki.dragonden.stream/wiki/wandering-years)).
Use Asset Studio tools (`https://asset-studio.dragonden.stream/?p=rusty-wandering`) for concept art,
image editing, and texture reduction rather than legacy external pipeline scripts.

## Contents

- `props.py` (Blender): authors each piece in glTF Y-up metres (front facing `-z`, origin at foot) with one
  material per surface kind. Emissive parts (such as a torch flame) export as separate `-glow` pieces.
- `paint.py` (Blender): lays UVs and bakes flat base paint per material.
- `lit_views.py` (Blender): renders lit reference views for texture repainting.
- `preview.py` and `sheet.py`: quick offline preview renders and contact sheets.
- `robbed_socket.py` (plain Python): derives `wall-roundel-robbed` from the ruin kit's `wall-roundel` mesh,
  sharing its texture and emission map (`python3 -I authoring/tools/diggers/robbed_socket.py`).
- `build.sh`: runs the local build steps (`author`, `paint`, `views`, `refs`, `qwen`, `bake`, `game`) for one
  or all pieces. New UVs (`paint`) invalidate prior repainted views, so downstream steps must rerun.

## Outputs and runtime wiring

Working files land in `authoring/assets/props/diggers/` (gitignored; back up with
`authoring/tools/assets-sync.sh push`). Finished runtime files are written to:

- `content/game/textures/dungeon-kit/<piece>.png`
- `content/game/models/dungeon-kit/<piece>.prop-mesh.json` (plus `<piece>.collider.json` when solid)

Register new pieces in `content/game/models/dungeon-kit/kit.json` and `DungeonKit`.
