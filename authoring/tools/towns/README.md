# Town kit sources

The editable source of the town kit: Blender scripts that build the buildings, landmarks
and quayside pieces from recipes, and the exporter that writes them as runtime content.
The design source is
[Towns and fellow explorers](https://wiki.dragonden.stream/wiki/wandering-years/towns-and-explorers) on den-wiki;
the approved town references on [Visual direction](https://wiki.dragonden.stream/wiki/wandering-years/visual-direction) guide the art.

## Contents

- `recipes.json`: building dimensions (storeys, projection, roof, porch, woodshed, sign),
  the shared material vocabulary (colour, roughness, texture and metres per tile) and the
  offline preview scenes' placements and cameras.
- `geometry.py` (mesh, UV and material helpers), `buildings.py` (walls, windows, roofs,
  porches, lanterns, signs and whole buildings), `landmarks.py` (beacon, landing bell),
  `scenery.py` (pier, quay wall, terrace wall and steps, crane, ferry shelter, market
  canopy and the offline preview stage).
- `export_kit.py` writes the runtime kit; `export_runtime.py` holds its glTF helpers.
- `build.py` renders offline previews of a single building or a preview scene. Previews
  are art studies; they are not product UI and do not establish in-game presentation.
- `source/inn-concept.png` is the reference image behind the material prompts.
  [provenance.json](provenance.json) records every generated image's prompt and references.

## The runtime kit

```sh
blender -b --factory-startup --python-exit-code 1 \
  --python authoring/tools/towns/export_kit.py -- --output content/game/towns
```

This writes, under `content/game/towns`:

- `kit/<piece>.glb`: each building, landmark and quayside piece at its own origin, glTF
  Y-up, front facing +Z. A building's hanging sign is a separate `<piece>-sign.glb`
  pivoted at its suspension point.
- `kit/textures/<material>.png`: one 1024 px RGBA copy of each material image, shared
  by every piece through relative image URIs (the Engine packs them when it opens a GLB).
- `kit.json`: every piece's mesh, material slots, bounds, entrance, selection box,
  lamps, chimneys and sign pivot, in the piece's own frame.

Re-running the exporter rewrites every piece and does not reproduce the GLBs byte for byte. It does not write the keeper
spots either, which were added to `kit.json` by hand (#10027). So to add a piece, export to a scratch directory and copy just
the new piece's GLB and `kit.json` entry across. Timber palettes
are not baked into separate files: `content/game/towns/palettes.json` tints a material
slot at runtime.

## The rest of a town is product data

Layouts (`content/game/towns/layouts/`), services and their lines
(`services.json`), the people who keep them (`people.json`) and palettes are authored
content, read by `Modules/Towns/TownContent.cs`. A layout places kit pieces in a town's
frame: +X toward the water, the waterfront at 12 m, the arrival view on +Z. The
terrain recipe lays each town's pad as a grid of 32 m blocks, each flattened to its own
level, a metre at most from its neighbours (`Modules/WorldGen/TownGround.cs`, #11402).
The waterfront column's blocks share one level, because a layout stands across them. A
layout must keep its pieces within that column: along the frame from -20 m to the
waterfront.

A piece stands on the level of the block under it (`Modules/Towns/TownStanding.cs`).
Where two blocks step, the town stands `terrace-wall` pieces along the step and
`terrace-steps` at its street join (`Modules/Towns/TownEdges.cs`). `tests/Towns` checks
the pieces and the levelling. `tests/WorldMap` checks the seams on generated continents,
and checks that every town's buildings, doors, keepers and arrival point stand on its
ground (`TownStanding.Problems`).

## Town blocks

Towns are built from authored blocks laid on a grid, Daggerfall-style (#11401; design: den-wiki
[Towns and fellow explorers](https://wiki.dragonden.stream/wiki/wandering-years/towns-and-explorers),
"Town blocks"). A block is one JSON file, `content/game/towns/blocks/<key>.json`, read by
`Modules/Towns/TownBlocks.cs`. `tests/Towns` runs the block validator over every block, and the CMS's
Town blocks page shows them (`#town-blocks`).

- **Frame.** Metres from the block's north-west corner: +X east, +Z south, +Y up from the block's own
  level. In a town, east is toward the water, as in a layout. A piece's front faces +Z (south) at yaw
  0; yaw is degrees about +Y, so 90 faces east, 180 north and 270 west.
- **`size`** `[wide, deep]` in blocks: 1 or 2 each. A block is 32 m (four 8 m cells of the dungeon
  lattice).
- **`edges`** per side (`north`, `east`, `south`, `west`): `street` joins a neighbour, `open` does not,
  `water` is the town's water and `rim` a canyon's rim.
- **`ground`**: 16 rows of 16 letters a block (row 0 is north, letter 0 west), each a 2 m tile:
  `S` street, `Y` yard, `G` garden, `R` grass, `T` terrain (the natural ground shows), `W` water.
- **Sockets.** Each side has a street socket at its middle: tiles 7 and 8 of each block's length of it.
  A `street` side has street there, an `open` side has none, so any two blocks join by convention.
  A `water` side's border row is all water; a `rim` side's is ground (`T` or `R`).
- **`buildings`**: typed slots, `{slot, type, at: [x, z], yaw, footprint: [across, deep], fill, service?}`.
  `fill` lists the kit buildings that may stand there (a town picks one); the slot's footprint is
  what an interior block will fill (#11406). A building's front is its footprint's +Z side.
- **`pieces`**: loose kit pieces, `{piece, at: [x, z], yaw, attached?, pier?}`. `attached` marks a piece fixed
  to the quay: the quay wall that is the paving's edge, a pier on it, a crane. It may touch other
  placements and stand on the street, since it is part of the quay's edge rather than in the way.
  `pier` marks a pier. A town stands a block with a water edge so that edge lies on its measured shore,
  then slides each pier along the shore, up to 6 m, until its far end is over water deep enough to tie
  up at, or drops it (#10004, `Modules/Towns/BlockPlacement.cs`).
- **`markers`**: `{kind, at: [x, z], yaw}`, where kind is `arrival`, `counter`, `lamp` or `camera`.
  Keepers stand where their kit building says.
- **Snap.** Positions are on a 0.5 m grid and yaws are multiples of 15 degrees.

The validator (`TownBlock.Problems`) holds every block to these rules, and also checks that:
- every street tile is joined to a street socket;
- each building fits its slot, stands off street and water, and its door opens onto a street tile 1 m
  past its footprint;
- no piece leaves the block, except out over its water by up to a pier's length;
- no piece blocks a socket or a doorway, and no loose piece stands on the street: a market stall or
  a barrel stands on yard, off the paving people walk;
- no two placements overlap unless one is `attached`. Overlapping placements are where faces fight,
  rusty-dagger's z-fighting lesson;
- markers stand on walkable ground, outside buildings, and a counter faces a street tile: the tile
  1 m in front of it, along its yaw, is street, where the customer stands.

Each problem names its block and what is wrong.

## Audio

The four loops (river wash, hearth, off-frame activity and a plucked-string piece) are
original synthesis from `authoring/tools/generators/generate-town-audio.mjs`; their seed and method are in
`content/game/towns/audio-provenance.json`.

```sh
node authoring/tools/generators/generate-town-audio.mjs
```

## Portraits

Keepers' portraits are made as described in `authoring/tools/people/README.md`; `people.json` names
which keeper uses which portrait.
