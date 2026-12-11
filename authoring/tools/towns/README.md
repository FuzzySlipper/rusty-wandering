# Town kit sources

The editable source of the town kit: Blender scripts that build the buildings, landmarks
and quayside pieces from recipes, and the exporter that writes them as runtime content.
The design source is
[Towns and fellow explorers](https://wiki.dragonden.stream/wiki/wandering-years/towns-and-explorers) on den-wiki;
the approved town references on [Visual direction](https://wiki.dragonden.stream/wiki/wandering-years/visual-direction) guide the art.

## Contents

- `designs.json`, `palette.json` and `generate.py`: the town's buildings, built from parameters (see Buildings
  from parameters below).
- `recipes.json`: the shared material vocabulary (colour, roughness, texture and metres per tile), the older
  hand-shaped buildings the offline preview scenes stand, and those scenes' placements and cameras.
- `geometry.py` (mesh, UV and material helpers), `buildings.py` (walls, windows, roofs,
  porches, lanterns, signs and whole buildings), `landmarks.py` (beacon, landing bell),
  `scenery.py` (pier, quay wall, terrace wall and steps, crane, ferry shelter, market
  canopy, garden patches, wattle fence and the offline preview stage).
- `fittings.py` builds the fittings interior blocks stand in a
  room (shelves, rails, the butcher's block, the inn's hearth and tables); `goods.py` paints the goods
  sheet their shelves and rails show (see Interior blocks below).
- `garden_pieces.py` lays each block's gardens as kit pieces (see Gardens below).
- `farm.py` builds the walked farmland's pieces: a dry-stone wall run, a field gate, a hayrick and a scarecrow
  (see Farm pieces below).
- `export_kit.py` writes the runtime kit; `export_runtime.py` holds its glTF helpers.
- `build.py` renders offline previews of a single building or a preview scene, and `preview.py` a row of the generated
  buildings in each palette set. Previews are art studies; they are not product UI and do not establish in-game
  presentation.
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

Re-running the exporter rewrites every piece and does not reproduce the GLBs byte for byte, so to add or change a piece,
export just it: `--only booth-grey-slate,hearth` writes those pieces' GLBs and merges their entries into the existing
`kit.json`, keeping any field added there by hand and every texture file already written. A new texture is re-encoded
on its first export and refused by the second piece that uses it ("differs between pieces"); run the export again.
`content/game/towns/palettes.json` still tints the older pieces' `painted-timber` at run time; the generated buildings'
colours are baked (below).

## Buildings from parameters

The town's buildings (#11468; design: den-wiki
[Towns and fellow explorers](https://wiki.dragonden.stream/wiki/wandering-years/towns-and-explorers), "Buildings") are
generated, not modelled one by one:

- **`designs.json`** describes each building type: footprint and storeys, each storey's construction (masonry, timber
  frame or planks), the roof form (a gable along the street or facing it, or a pent roof), the ground storey's bays
  left to right (windows, doors and counter bays), upper windows, the ground-floor room an interior block fills, a
  hanging sign, a chimney, props, how far the body stands back in its slot, and the settlement types it is for.
- **`palette.json`** is the central palette: Patch's named finishes (paints, wall finishes, roofs, planks, trim), each a
  shared texture and an sRGB tint, and the **sets** a building is made in, each choosing one finish for every material
  slot (`lower`, `upper`, `paint`, `roof`, `planks`, `trim`) and naming the settlement types it suits.
- **`generate.py`** builds a design in a set and computes every anchor from the numbers that placed the geometry: the
  entrance (a door's threshold, or where a customer stands at a counter bay), the keeper's spot (outside a door, or
  behind the counter), the room's `space` and `clear` boxes, lamps, chimney tops and the sign's pivot. The room runs
  from the wall or partition it ends at to behind the counter or in front of the open door's leaves, and up to the
  joists; Towns reads each room building's triangles and fails if a wall, partition, ceiling or joist crosses its room.

Every design is built in every set whose settlement types it shares, as kit piece `<design>-<set>`; its `kit.json`
entry adds `design`, `set`, `variant` and `settlements`. A design's `vary` (#11488) builds it again as
`<design>-<set>-2`, `-3` and so on, each with the next entry of its lists (front, upper windows, chimney, props, jetty),
a step through its width, depth and roof-rise ranges, and the set's next `alternates` paint or planks; the front stays
on its street. A block's `fill` lists the buildings a slot may take, every variant included, and a town draws from those
built for its settlement type (`TownPlanner.Suited`), leaving out any already standing next door
(`TownPlanner.NextDoorMetres`) while another remains. Changing a colour or a material is an offline
rebuild: edit `palette.json` or `designs.json`, look at `preview.py`, then re-export the buildings:

```sh
blender -b --factory-startup --python-exit-code 1 --python authoring/tools/towns/preview.py -- --out /tmp/previews
blender -b --factory-startup --python-exit-code 1 --python authoring/tools/towns/export_kit.py -- --output content/game/towns \
  --only "$(python3 -c "import json;print(','.join(k for k,v in json.load(open('content/game/towns/kit.json'))['pieces'].items() if 'design' in v))")"
```

A new design, set or variant adds pieces: list them with `--only` too, and add them to the blocks' fills. A variant
must still fit every slot that lists it; the block validator in the Towns lane says which does not. `textures.py` makes
the finishes' textures (limewash, fieldstone, shakes, tile, thatch, planks) from Z-Image swatches kept in the asset
store under `authoring/assets/towns/buildings/textures/` with their prompts and graphs, tiling them and making the
tinted ones neutral.

### Wealth and upkeep

Wealth and upkeep are separate settings (#11486, settled by Patch on crew board `wandering-years`). **Wealth** is
what a building was built with: each palette set names the wealth it is built for (`modest`, `comfortable`, `rich`),
and its kit entries carry it as `wealth`. A settlement's wealth is fixed from its type and site (`TownWealth.Of`):
the capital is rich, ports comfortable or rich, towns on boat rivers comfortable or rich, towns on smaller water modest
or comfortable, villages and hamlets modest or comfortable, trading posts modest. A town's centre (its market, and the
inn's block) stands a step above its edges. A slot draws from its suited fills those built for its block's wealth, or
for the nearest wealth any of them is built for (`TownPlanner.Worthy`).

**Upkeep** is how a building is kept now: `kept`, `worn` or `neglected`. Each slot draws a care of its own, and its
town's fortune (declining, steady or thriving; the capital thrives) sets how much care keeps a building kept or only
worn (`TownWealth.UpkeepOf`), so a good street still has a shabby house, and a town whose fortune turns later wears
its least-cared-for buildings first. A worn or neglected building stands under a wear overlay, `<piece>-worn` or
`<piece>-neglected` in its entry's `wear`, laid by `generate.wear()` over the same faces and roof planes that built it
(`wall_faces`, `roof_planes`): moss clumped low on the roof; lime-wash fallen off in patches (the stone under it, or a
frame's daub); damp rising up a stone wall's foot; mended and greyed boards on plank walls; a new plank in a shut door;
and, neglected, a slipped course and its gap (on thatch, a hollow worn dark), a window boarded over and weeds along the
front. The neglected overlay keeps every mark the worn one has. The overlays are offline geometry under the `wear`
finishes, a few tens of KB each, and have no collision. A hanging shutter and a sagging roof line would change the
building itself, so they are not drawn. `preview.py --upkeep kept,worn,neglected` draws a set's row at each level;
`export_kit.py --wear-only` re-exports every overlay (about 15 s) without touching the buildings, and
`textures.py --moss` redraws the moss the overlays use from noise.

### Mills

A river town keeps a bank mill and a village beside its water may keep a race mill (#11487, settled by Patch on crew
board `wandering-years`). Both are designs in `designs.json` built in the palette sets of their settlement type. A
mill design adds three things to a building: a `footing` (a masonry block under its footprint, metres deep, so its back
wall can stand out over the water), a `hoist` (a loading door in the top storey's front with a beam, pulley and rope)
and a `wheel` (`undershot` or `breast`, its radius, width, floats and where it stands along the back wall). The
generator builds the wheel under two roots: `mill.wheel`, which turns, and `mill.pit`, which stays still (bearings,
and a stone pier, or a race wall with breast boards and a sluice). `export_kit.py` leaves both out of the building and
writes them as `<piece>-wheel.glb` and `<piece>-pit.glb`, each about the axle, named in the entry's `wheel` with the
axle, axis, radius, dip and spin. The generator draws the water `WHEEL_WATER` below the ground for the preview;
`preview.py --behind` looks at a row from behind, over its bank.

A mill stands in a block's `water` slot (`mill-quay` for towns, `mill-yard` for villages), whose footprint may reach
`TownBlock.WaterBuildingMetres` out over the block's water side. The validator keeps a wheeled fill in such a slot,
with its axle out over the water. When a town's ground is levelled, the depth of its water `TownGround.WheelReachMetres`
past each 2 m tile of the waterfront is measured (`TownGround.WheelWater`), and the planner lays a mill only where the tile
under its axle has water at least `TownGround.WheelWaterMetres` deep (`TownPlanner.WheelFits`); a place with none lays no
mill. When a town is stood, `TownSite.FitWheel` lifts the wheel and pit so the lowest float
dips `dip` into the town's water (`water - level + radius - dip`), and the wheel turns only where the water at its axle
is at least `TownSite.WheelWaterMetres` deep; inland it stands still. So that every laid mill's wheel turns, the walked
ground cuts a pit under each wheel (`TownGround.Pit`, from the plan's `TownPlanner.WheelsOf`): the bed there is lowered
`TownGround.PitMetres` under the water and eased back into the bed around it, and the river fills it. The wheel turns through its
appearance facts, as a hanging sign swings, and neither the wheel nor the pit collides. A village cannot cut a race
into its ground, so the race mill's race is a walled channel at the stream's edge.

### Barns

A barn (#11483) is a plank building on a low plinth with tall double doors (`door_height`, which defaults to the
2.2 m house door) under a steep gable and no chimney. It suits villages, hamlets and farmsteads, so its palette sets are
the fieldstone and tarred-thatch sets that name `Farmstead`. It is built and validated like any other kit building;
the farmstead blocks place it (#11453).

## Farm pieces

The walked fields (`CropTiles`, #11428) draw their boundaries and their own pieces from `farm.py`'s kit pieces,
exported with the kit and converted to prop meshes with one role per material:

```sh
blender -b --factory-startup --python authoring/tools/towns/export_kit.py -- --output content/game/towns \
  --only dry-stone-wall,field-gate,hayrick,scarecrow
python3 authoring/tools/generators/kit-to-prop-mesh.py dry-stone-wall --folder farm --centre --roles
python3 authoring/tools/generators/kit-to-prop-mesh.py field-gate --folder farm --roles
python3 authoring/tools/generators/kit-to-prop-mesh.py hayrick --folder farm --centre --roles
python3 authoring/tools/generators/kit-to-prop-mesh.py scarecrow --folder farm --centre --roles
```

A dry-stone wall is laid as 2.4 m runs end to end along its field's edge. Where a field lane breaks a boundary, a
gate hangs on a post at the gap's side, swung open into the field; the gate keeps its pivot on the hanging post, so
it is converted without `--centre`. A hay meadow stands one to three hayricks while the hay is in (late summer and
autumn, `FarmCalendar.Ricks`), and about one grain field in two a scarecrow. `preview.py --farm` stands the pieces
before a row of buildings.

A trading post's palisade (#11453) is a 3 m run of sharpened split logs on two inside rails, also from `farm.py`
(`--only palisade`). It is a town kit piece the `trading-post` block places along its edges, not a prop mesh. Each
log's lean is laid into its vertices rather than its object's turn, because the kit's bounds are each object's box
and the walked collision must fill them.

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
Town blocks page shows them (Towns in Asset Studio, `view=/town-blocks`).

- **Frame.** Metres from the block's north-west corner: +X east, +Z south, +Y up from the block's own
  level. In a town, east is toward the water and south is across the town, along its plan's rows. A piece's front faces +Z (south) at yaw
  0; yaw is degrees about +Y, so 90 faces east, 180 north and 270 west.
- **`size`** `[wide, deep]` in blocks: 1 or 2 each. A block is 32 m (four 8 m cells of the dungeon
  lattice).
- **`settlements`** (optional): the settlement types a plan may lay the block in. Without it a block is for
  the ports and river towns; the village blocks (`village-*`, #11452) say `["Village"]`, the farmstead blocks
  (`farmstead-*`, #11453) `["Farmstead", "Hamlet"]` and the `trading-post` block `["TradingPost"]`.
- **`swaps`** (optional, #11407): the block this one swaps with as its town changes. Such a block is never laid
  by the rules; it keeps that block's sides, ground and slots (see "Growth by swaps" below).
- **`edges`** per side (`north`, `east`, `south`, `west`): `street` joins a neighbour, `open` does not,
  `water` is the town's water and `rim` a canyon's rim.
- **`ground`**: 16 rows of 16 letters a block (row 0 is north, letter 0 west), each a 2 m tile:
  `S` street (cobbles), `L` lane (an earthen way off a street), `Y` yard, `G` garden, `R` grass, `T` terrain
  (the natural ground shows), `W` water. Lanes, yards and gardens are worked town ground; grass is for a
  block's edges, a verge or a green.
- **Sockets.** Each side has a street socket at its middle: tiles 7 and 8 of each block's length of it.
  A `street` side has street there, or lane on both (a village's ways are trodden lanes, #11452); an `open`
  side has neither, so any two blocks join by convention.
  A `water` side's border row is all water; a `rim` side's is ground (`T` or `R`).
- **`buildings`**: typed slots, `{slot, type, at: [x, z], yaw, footprint: [across, deep], fill, service?}`.
  `fill` lists the kit buildings that may stand there (a town picks one); the slot's footprint is
  what an interior block will fill (#11406). A building's front is its footprint's +Z side.
  A slot of type `lot` (#11407) is filled by the kit's `building-lot` (`farm.py` `building_lot`, exported
  with `"lot": true`): a staked, railed plot with timber and footing stones, where a building is still to be
  raised. Only a lot slot takes a lot.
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

`BlockCheck` runs the same reading and checks quickly, without the rest of `tests/Towns`: the Towns page's
block editor checks a candidate block with it before it saves, and CI runs it over every authored block.

```sh
dotnet build -c Release authoring/tools/towns/BlockCheck
dotnet authoring/tools/towns/BlockCheck/bin/Release/net10.0/BlockCheck.dll content/game [<block key> <candidate.json>]
```

With a candidate, it reads the town content with the candidate in place of `towns/blocks/<key>.json` and checks
that block; without one, every block. It prints `{"problems": [...], "checked": [...]}`: what `TownContent`
refuses to read (an unknown piece or service, a swap that changes a block's slots), the town and village roles,
and `TownBlock.Problems`.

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
shops"): a shop's, behind its counter bay, or the inn's, seen through its open door. Its `kit.json` entry names the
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

**Counter shops** are the ordinary shop: a counter bay the traveller walks up to, its plank shutter propped up on two
poles high enough to walk under, the keeper behind it. Any design with a counter bay is one: the market's booths
(6.5 x 5 m slots), the two-storey shop and the trading house (9 x 9 m provisioner slots), whose doors stay shut. Their
`kit.json` entries say `counter: true`; the entrance is where the customer stands.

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
  hand-laid; its plan says `"capital": true`. A further port (#11452) takes the same plan as laid or mirrored
  north to south, drawn from its key, with its own buildings drawn into the slots. A grid its ground cut down
  takes the plan's waterside columns and the rows nearest its seat.
- **Rule-laid plans** (every other town) are a search over the grid's few cells, each cell's order of
  variants drawn from the key. They keep the rules every plan keeps (`TownPlanner.Problems`): quays on the
  waterfront with their water east and no water or rim inland, neighbours meeting street to street and
  open to open, one inn and one provisioner, a market once the town has three cells of land, and every
  street joined to the street the traveller comes in on. They also keep the roles (`TownPlanner.RoleProblems`):
  the market in the arrival row, the inn on the arrival side, houses behind the arrival row and gardens on
  the landward column.
- **Villages** (#11452) are laid by the same search over the village blocks, on a grid of one or two blocks
  each way drawn from the key (a village on steep ground drops to one block). A village keeps no quay: its
  waterside column stands on the measured shore like a town's, but turns no lane into the water, and a
  crossroads village with no water stands inland, its pad eased into the country on every side. It keeps
  an inn or a provisioner or both, a working yard (`yard`) once it has two blocks, and, once it has three,
  a market in one village of two, drawn from its key. Its ways are trodden lanes; only a market is paved.
- **Hamlets, farmsteads and trading posts** (#11453) are laid by the village search too (`TownPlan.Rural`):
  every cell land, no quay, no lane into the water. A farmstead and a post are one block; a hamlet is two
  to four farmstead blocks about their shared lanes (one or two each way, never one alone unless steep
  ground drops it). A farmstead block is a house, a barn, a working yard and a kitchen garden. A post keeps
  its trader, a provisioner in the trading house, inside a palisade with its gate on the lane
  (`TownPlanner.LeastKept`). None keeps a market, a working yard or a mill.
  `authoring/tools/golden-seed` `towns` ends with a line for each kind: laid, shrunk, passed over, and how many
  stand a piece over water or off the pad.
- **Mills** (#11487). Every river town lays one `mill-quay` on its waterfront; a village beside its water
  with two cells lays a `mill-yard` in one village of two, drawn from its key (`TownPlanner.WantsMill`), each
  only where its wheel's water was measured. A port and a place inland lay none. The search tries both arrival sides with the mill first and falls back
  to a plan without one.
- **Slots.** Each building slot's kit building is drawn from its `fill`.

The traveller arrives just outside the arrival row's market (or inn, or provisioner) street and walks in (#11405).

## Growth by swaps

A town changes by swapping a block of its plan for another of its **swap group** (#11407; design: den-wiki
[Town development](https://wiki.dragonden.stream/wiki/wandering-years/town-development), "How a town visibly
changes"), as Daggerfall's location variants swap blocks. A group is the variants of different blocks with the
same **slot signature** (`TownBlock.SlotSignature`): the same sides, ground tiles, and building slots by name,
place, turn, footprint, service and water. So a swap keeps the plan sound, every service where it was, and the
walked ground under the town as laid (the terrain never changes for a swap, so no golden moves). What it changes
is a slot's type and building, and the block's loose pieces. A slot whose type and fills stay keeps its building;
any other draws its building (and interior) from the town's key and the block swapped in
(`TownDevelopment.Developed`).

- **The swap blocks.** Each town house block (`houses*-lot`), the village houses and the croft farmstead
  (`farmstead-croft-lot`) has a twin with one house or the barn as a building lot. Written from their blocks by
  copying the block and turning a slot into a lot; `tests/Towns` and `TownContent.Check` hold each to its
  block's signature. The quays with a crane and with a beacon share a signature too, so they swap as well.
- **The record.** A town's development is its swaps: `(column, row, variant, since)`, the day of the world's
  clock. The plan is laid from the town's key as ever, and the swaps over it, so the same key and swaps give the
  same town. The game saves them under `towns/development` (`TownDevelopmentStore`).
- **What decides a swap** is still open design. For now it is by hand: `craft.town.swaps <town>` lists each
  cell's block as laid and now and what it may swap to, and `craft.town.swap <town> <column> <row> <block>`
  swaps it (`back` undoes it); the town is stood again at once. The CMS Towns page (`golden-seed towns`
  exports each cell's swaps) has a swap chooser per cell and a before/after toggle.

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
