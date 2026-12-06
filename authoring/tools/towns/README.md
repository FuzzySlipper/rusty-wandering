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
  canopy, garden patches, wattle fence and the offline preview stage).
- `stalls.py` builds the market stalls and `fittings.py` the fittings interior blocks stand in a
  room (shelves, rails, the butcher's block, the inn's hearth and tables); `goods.py` paints the goods
  sheet their shelves and rails show (see Interior blocks below).
- `garden_pieces.py` lays each block's gardens as kit pieces (see Gardens below).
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

Re-running the exporter rewrites every piece and does not reproduce the GLBs byte for byte. It does not write the door
buildings' keeper spots either, which were added to `kit.json` by hand (#10027). So to add or change a piece, export just it:
`--only stall-timber,hearth` writes those pieces' GLBs and merges their entries into the existing `kit.json`, keeping the
fields added there by hand and every texture file already written. Timber palettes
are not baked into separate files: `content/game/towns/palettes.json` tints a material
slot at runtime.

## The rest of a town is product data

Blocks and plans (below), services and their lines (`services.json`), the people who keep them
(`people.json`) and palettes are authored content, read by `Modules/Towns/TownContent.cs`. A town's frame
has +X toward the water, the waterfront at 12 m, and +Z across the town, the way its plan's rows run. The
terrain recipe lays each town's pad as a grid of 32 m blocks, each flattened to its own ground's level, a
metre at most from its neighbours (`Modules/WorldGen/TownGround.cs`, #11402). The grid's size is drawn
from the town's key (`TownGround.Sized`): the port is three blocks toward the water by four across, the
size of its hand-laid plan; a river town is two or three blocks each way. A steep site drops its landward
column or a side row, down to two columns of two; at two columns only its waterfront is held to the span, the
landward blocks cut down into the slope a step at most over their neighbours.

A piece stands on the level of the block under it (`Modules/Towns/TownStanding.cs`).
Where two blocks step, the town stands `terrace-wall` pieces along the step and
`terrace-steps` at its street join (`Modules/Towns/TownEdges.cs`). A plan's ground tiles are the terrain's
own ground (#11403): street tiles are the `paving` block, drawn in the kit's masonry as a terrain layer;
lane, yard and garden tiles are `trodden-earth` (#11423), drawn in the cave silt's map but bound as plain
walking ground, since all sixteen layers are taken; grass tiles are the country's topsoil; terrain and water tiles are left
as the country has them (`TownPlanner.Surfaces`, read by `TerrainRecipe.TownTop`). Nothing is draped over
the ground. `tests/Towns` checks the pieces, the levelling, the plans and the tiles. `tests/WorldMap`
checks, on generated continents, the seams, that every town gets a sound plan with its streets paved, its
lanes, yards and gardens trodden earth and its grass the country's topsoil, and
that every town's buildings, doors, keepers and arrival point stand on its ground (`TownStanding.Problems`).

## Town blocks

Towns are built from authored blocks laid on a grid, Daggerfall-style (#11401; design: den-wiki
[Towns and fellow explorers](https://wiki.dragonden.stream/wiki/wandering-years/towns-and-explorers),
"Town blocks"). A block is one JSON file, `content/game/towns/blocks/<key>.json`, read by
`Modules/Towns/TownBlocks.cs`. `tests/Towns` runs the block validator over every block, and the CMS's
Town blocks page shows them (`#town-blocks`).

- **Frame.** Metres from the block's north-west corner: +X east, +Z south, +Y up from the block's own
  level. In a town, east is toward the water and south is across the town, along its plan's rows. A piece's front faces +Z (south) at yaw
  0; yaw is degrees about +Y, so 90 faces east, 180 north and 270 west.
- **`size`** `[wide, deep]` in blocks: 1 or 2 each. A block is 32 m (four 8 m cells of the dungeon
  lattice).
- **`edges`** per side (`north`, `east`, `south`, `west`): `street` joins a neighbour, `open` does not,
  `water` is the town's water and `rim` a canyon's rim.
- **`ground`**: 16 rows of 16 letters a block (row 0 is north, letter 0 west), each a 2 m tile:
  `S` street (cobbles), `L` lane (an earthen way off a street), `Y` yard, `G` garden, `R` grass, `T` terrain
  (the natural ground shows), `W` water. Lanes, yards and gardens are worked town ground; grass is for a
  block's edges, a verge or a green.
- **Sockets.** Each side has a street socket at its middle: tiles 7 and 8 of each block's length of it.
  A `street` side has street there, an `open` side has none, so any two blocks join by convention.
  A `water` side's border row is all water; a `rim` side's is ground (`T` or `R`).
- **`buildings`**: typed slots, `{slot, type, at: [x, z], yaw, footprint: [across, deep], fill, service?}`.
  `fill` lists the kit buildings that may stand there (a town picks one); the slot's footprint is
  what an interior block will fill (#11406). A building's front is its footprint's +Z side.
- **`pieces`**: loose kit pieces, `{piece, at: [x, z], yaw, attached?, pier?}`. `attached` marks a piece fixed
  to the quay: the quay wall that is the paving's edge, a pier on it, a crane. It may touch other
  placements and stand on the street, since it is part of the quay's edge rather than in the way.
  `pier` marks a pier. A plan lays quay blocks on the waterfront with their water edge on the measured
  shore; the town then slides each pier along the shore, up to 6 m, until its far end is over water deep
  enough to tie up at, or drops it (#10004, `TownSite.FitPier`).
- **`markers`**: `{kind, at: [x, z], yaw}`, where kind is `arrival`, `counter`, `lamp` or `camera`.
  Keepers stand where their kit building says.
- **Snap.** Positions are on a 0.5 m grid and yaws are multiples of 15 degrees.

The validator (`TownBlock.Problems`) holds every block to these rules, and also checks that:
- every street tile is joined to a street socket, and every lane tile to the street;
- each building fits its slot, stands off street, lane and water, and its door opens onto a street or
  lane tile 1 m past its footprint;
- no piece leaves the block, except out over its water by up to a pier's length;
- no piece blocks a socket or a doorway, and no loose piece stands on a street or lane: a market stall
  or a barrel stands on yard, off the ways people walk;
- no two placements overlap unless one is `attached`. Overlapping placements are where faces fight,
  rusty-dagger's z-fighting lesson;
- markers stand on walkable ground, outside buildings, and a counter faces a street tile: the tile
  1 m in front of it, along its yaw, is street, where the customer stands.

Each problem names its block and what is wrong.

### Gardens

```sh
python3 authoring/tools/towns/garden_pieces.py [block-key ...]
```

Gardens are placed kit pieces on trodden earth, not terrain. The script replaces a block's `garden-*` and
`wattle-fence` pieces with a patch per 4 m cell of its garden tiles that are clear of buildings, other
pieces and markers (cut into the largest rectangles first, so patches stand in rows), each patch's crop
drawn from the block's key, and a wattle fence along each side that faces a yard or lane. Run it after
changing a block's ground or its other pieces; `tests/Towns` validates the result.

## Interior blocks

A building may have a room (#11406; design: den-wiki
[Towns and fellow explorers](https://wiki.dragonden.stream/wiki/wandering-years/towns-and-explorers), "Interiors and
shops"): a market stall's, behind its counter, or the inn's, seen through its open door. Its `kit.json` entry names the
room as `space` (a box in the building's frame) and the places in it an interior must leave empty as `clear` (the keeper
behind a counter, a doorway and its swung doors). The room is filled by an interior block, one JSON file
`content/game/towns/interiors/<key>.json`, read by `Modules/Towns/TownInteriors.cs`:

- **`trade`**: the service it is for (`provisioner`, `butcher`, `goods`, `inn`).
- **`space`** `[across, high, deep]`: the room it needs. It fits any building whose room is at least that big.
- **`pieces`**: kit fittings, `{piece, at: [x, z], yaw?}`, in the room's frame: x across from the middle of
  its back wall, z out from that wall toward the front, on the room's floor. Positions are on a 0.1 m snap
  and yaws multiples of 15 degrees.

A shop is two draws: a town draws a slot's building from its `fill`, then an interior of the slot's service from those
that fit that building's room (`TownPlanner`), both from its key. The validator (`TownInterior.Problems`) holds each
interior's pieces to the kit's fittings, inside its room and clear of each other, and `ProblemsIn` clear of what each
building it fits keeps clear; the block validator names a service slot whose building has a room no interior of its
trade fits. The CMS's Town blocks page shows each block's rooms filled, and each interior standing in every building
it fits.

**Market stalls** (`stalls.py`) are the ordinary shop: a counter the traveller walks up to, the keeper behind it, no door.
All three stand in a 6.5 x 5 m slot with the same counter line, keeper spot and room depth, so any interior that fits one
fits them all: a timber booth under a pent roof, a stone booth with a propped hatch and a front window, and a plastered
lean-to under a striped awning with a window beside its counter. Their `kit.json` entries say `counter: true`; the
entrance is where the customer stands.

**Goods** on shelves and rails are cutout cards on one sheet, `kit/textures/goods.png`, painted by `goods.py` as
pixel-art strips (`goods.json` says where each strip lies). Each run of goods stands 12 cm in front of its shelf's
back with two darker slices of itself behind it for a thickness edge: rusty-dagger's faked depth (#10847, the
shelving remodels in its art pack's `payload.json`, `"alpha": "mask"` goods slots). The cards are `MASK` materials
with nearest filtering and no mipmaps.

```sh
python3 authoring/tools/towns/goods.py
blender -b --factory-startup --python-exit-code 1 --python authoring/tools/towns/export_kit.py -- \
  --output content/game/towns --only shelves-pantry,shelves-wares,shelves-butcher,shelves-inn,rail-butcher,rail-pantry,rail-wares
```

## Town plans

A town's plan names the block in each cell of its grid (#11403, `Modules/Towns/TownPlans.cs`), like a
Daggerfall location record. Its cells run column by column from the land to the water, rows across the
town from the grid's first row. Everything in it is drawn from the town's key, so a revisit, a saved game
and another session find the same town.

- **Turns and flips.** A plan lays a square block turned by quarters about its middle and flipped north to
  south (`TownBlock.Turned`); a variant's key is the block's, then `@` the turn in degrees and `f` when
  flipped (`houses-tee@90f`). A flip keeps a building's front facing the mirrored way (meshes are never
  mirrored) and mirrors a pier along its length, so it still reaches over the water. Only turns that keep a
  quay's water to the east are laid. Every variant passes the block validator.
- **Hand-laid plans** are `content/game/towns/plans/<key>.json`: `{key, for, arrival, cells}`, `for` the
  kinds of settlement it is for, `arrival` the side the traveller comes in from (`north` or `south`), and
  `cells` rows across the town, north to south, of variants from the land to the water. The start port is
  hand-laid. A grid its ground cut down takes the plan's waterside columns and the rows nearest its seat.
- **Rule-laid plans** (every other town) are a search over the grid's few cells, each cell's order of
  variants drawn from the key. They keep the rules every plan keeps (`TownPlanner.Problems`): quays on the
  waterfront with their water east and no water or rim inland, neighbours meeting street to street and
  open to open, one inn and one provisioner, a market once the town has three cells of land, and every
  street joined to the street the traveller comes in on. They also keep the roles (`TownPlanner.RoleProblems`):
  the market in the arrival row, the inn on the arrival side, houses behind the arrival row and gardens on
  the landward column.
- **Slots.** Each building slot's kit building is drawn from its `fill`.

The traveller arrives just outside the arrival row's market (or inn) street and walks in (#11405).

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
