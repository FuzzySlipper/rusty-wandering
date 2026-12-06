# The diggers' props

The editable source of the diggers' works in the ruin canyons' excavations: the bronze dress of an excavation's way
in, the sluice gate, a flume section, the hydraulic monitor, the valve stand and the torch standard, in cast bronze,
hardwood and leather. The design is on den-wiki under
[Wandering Years](https://wiki.dragonden.stream/wiki/wandering-years); the round-three works sheet in
`authoring/assets/creatures/digger/concept/round3/works.png` is the reference each piece is painted after.

## Contents

- `props.py` (Blender) authors each piece's shape in glTF Y-up metres, its front facing -z and its origin at its
  foot, with one material per surface kind (bronze, wood, leather, stone, shard, glow). A torch's flame is a
  separate `-glow` piece, drawn emissive.
- `paint.py` (Blender) lays UVs at one density and bakes each material's plain paint.
- `lit_views.py` (Blender) renders the lit views Qwen repaints, the light following each camera so a piece's front
  is lit.
- `build.sh` runs the pipeline, one step or all, for some pieces or all. Its texturing follows the dungeon kit's
  mesh texturing pillar in asset-pipeline (`legacy/experiments/dungeon-kit`):
  1. Qwen repaints each lit view after the piece's crop of the works sheet.
  2. The light is divided back out and the paint is baked onto the same UVs.
  3. The result is reduced as pixel art at 32 texels/m.
- `materials.txt` (one line per piece), `repaint-prompt.txt` and `straighten-prompt.txt` are the Qwen prompts;
  `crops.json` places each piece in the works sheet; `portal-cameras.json` holds the way in's views.
- `preview.py` and `sheet.py` render quick looks and a contact sheet for iterating. The game is where a look is
  judged.

## Running

From the repository root, with Blender on PATH and asset-pipeline beside this repository (or `ASSET_PIPELINE` set).
Qwen runs on Patch's 5090 through asset-pipeline's `tools/texture-edit/qwen_edit.py`: check `art-tools status`
first.

```sh
authoring/tools/diggers/build.sh all digger-monitor
```

Each piece runs these steps in order: `author`, `paint`, `views`, `refs`, `qwen`, `bake`, `game`.

- New UVs (`paint`) clear the piece's Qwen work, so every later step must run again.
- `refs` runs once per piece. Qwen first redraws the crop's curling wave ornament as straight grooves, because a
  repaint copies the reference's curls whatever its prompt says.
- To leave a view Qwen got wrong out of the bake, move its `edit_N.png` into `left-out/` beside it.

The working files land in `authoring/assets/props/diggers/`, which is ignored; back them up with
`authoring/tools/assets-sync.sh push`.

The `game` step writes the runtime files:

- `content/game/textures/dungeon-kit/<piece>.png`;
- `content/game/models/dungeon-kit/<piece>.prop-mesh.json`, and `<piece>.collider.json` for a piece that collides.

A new piece also needs its entry in `content/game/models/dungeon-kit/kit.json` and in `DungeonKit`.
