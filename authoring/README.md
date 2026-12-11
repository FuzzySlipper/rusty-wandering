# Authoring

Everything that makes the game's content and is not itself loaded by the game. The product stages only
`content/game/`; nothing here is staged. Generic image, mesh and texture tooling stays in the asset-pipeline
checkout (`../asset-pipeline`); what is specific to CraftSurvive is here. Each tool's usage is in its own header.

```
authoring/
  tools/        tracked
    generators/   procedural content: textures, sky, flora, boats, sounds, decals, the terrain atlas
    characters/   the 3D character studies (MakeHuman cast, Quaternius test, traveller)
    creatures/    the wildlife pipeline: species specs to rigged, animated GLBs and ragdolls
    people/       the town's people (2D parts rigs) and their palettes
    towns/        the town kit: Blender recipes to the kit GLBs
    MapLab/       world maps offline from a seed, size and recipe (dotnet run --project authoring/tools/MapLab)
    WorldSketch/  a coarse planning sketch of the whole globe from a world design (dotnet run --project authoring/tools/WorldSketch)
    cms/          the CMS's Studio plugins (world, globe, towns, inspector) and the backend they share
    golden-seed/  the golden seed (golden-seed.json) and its exporter (an Engine tool host running the product's generator)
    assets-sync.sh
  imggen/       tracked; Asset Studio Image Gen workflows, LoRA training models and dataset manifests
  assets/       ignored, backed up to the den NAS; mirrors tools/ by area
    creatures/<species>/   concept sheets, reference views, species.json, prompts
    characters/            traveller concept and faces, cast face sheets, Quaternius cloth textures
    towns/source/          the inn concept
    textures/, terrain-studies/   the generated source images behind content/game/textures
    maplab-out/            MapLab's default output (regenerable; not backed up)
    worldsketch-out/       WorldSketch's default output (regenerable; not backed up)
    worldsketch/designs/   world designs edited in the CMS (backed up)
    golden-seed/           the golden-seed export (regenerable; not backed up)
    golden-seed-cache/     the exporter's tiles and cave views, by generator identity (regenerable; not backed up)
```

## Assets

- Binary files under `authoring/assets/` are not in git. Their text (prompts, specs, provenance, READMEs: `*.txt`,
  `*.json`, `*.md`) is, beside them.
- After adding or changing assets, back them up: `authoring/tools/assets-sync.sh push` (adds and updates on
  `/mnt/den-nas-backup/data/rusty-craftsurvive/assets`, deletes nothing).
- A fresh checkout fills them with `authoring/tools/assets-sync.sh pull`.
- A finished file the game loads goes to `content/game/`, which stays in git, with its provenance in the matching
  `content/*.sources.json`.

## Running tools

- Run tools from the repository root; they find the root from their own place, and take their inputs and outputs as
  arguments.
- Blender tools: `blender -b --factory-startup --python-exit-code 1 --python authoring/tools/<area>/<tool>.py -- ...`.
- Python tools that read downloaded or generated files run with `python3 -I`.
- Older Den tasks name tools by their earlier homes: `art/<area>/` is now `authoring/tools/<area>/` (its images in
  `authoring/assets/<area>/`), `scripts/generate-*`, `make-*`, `stylise-*` and `prepare-*` are in
  `authoring/tools/generators/`, and `tools/MapLab` is `authoring/tools/MapLab`.

## The CMS

The content CMS is this project in Asset Studio: on the hub at `http://192.168.1.10:7860/?p=rusty-wandering`, from any
machine on the LAN. `asset-studio.json` at the repository root declares it; `authoring/style.json` is its style (the
palette ramps of `content/style/palette.json`, which stays the file the stylisers read). It reads files in place and
writes nothing in git.

Studio itself gives the generic pages:

- **Assets**: every file under `content/game/` sorted into records (creatures, characters, models, textures, towns,
  audio, flora and game data). A creature's record also carries its working files under `authoring/assets/creatures/`.
  A record shows its images, its model in 3D (GLB or prop mesh), its sound and the provenance entries that name its files.
- **Provenance**: what `content/*.sources.json` and `content/game/towns/audio-provenance.json` record, the paths they
  name that are gone, and the files no entry names.
- **Reviews**: ratings, marks and notes, kept in `.asset-studio/studio.sqlite3` (ignored). A rating goes stale when the
  record's files change.
- **Image Gen**: versioned ComfyUI workflows, LoRA training models, and dataset manifests under `authoring/imggen/`
  (tracked), with featured example outputs in `.asset-studio/imggen-examples/` (ignored). Run workflows from the UI or
  via `studio imggen run <workflow-id>`.

The project's own pages are Studio plugins, served by one backend Studio starts (`wandering-api`,
`authoring/tools/cms/server.py`):

- **World**: the golden-seed atlas, the relief in 3D (see [Relief](#relief) below), terrain influences, caves and their
  views, the underground plan, the buried towers, the ruin canyons' structures and the traversal spots (where a live cave
  walk stalled, `authoring/assets/traversal-spots/`, written by `node scripts/live.mjs cavewalk`; see
  `scripts/README.md`). Notes on an atlas element are reviews in the scope `golden`; they go stale when the export's
  fingerprint changes.
- **Globe**: runs WorldSketch on a tracked or working world design, with a seed, radius, grid width, seeded continents
  and the peninsula as asked, and shows its pictures and stats; past sketches stay listed. A design edited there is saved
  under `authoring/assets/worldsketch/designs/`, never over a tracked one.
- **Towns**: the golden-seed towns and the town blocks.
- **Game data** in an asset's inspector: the wildlife kind, species, kit piece or block that names the file, and links
  to the plugin page that shows it.

A page's address is `?p=rusty-wandering&tab=plugin:<world|globe|towns>&view=/<page>`, where `<page>` is the old CMS's
hash path (`atlas/…`, `relief/X,Z,KM`, `caves`, `cave/poi:CX:CZ`, `golden-towns/<slug>`, `town-blocks/<key>`, `globe`).
A view opened in the wrong tab moves to its own, so an old `http://<host>:8790/#X` link becomes
`http://192.168.1.10:7860/?p=rusty-wandering&tab=plugin:world&view=/X`.

A git worktree opens with `&wt=<worktree>`: Studio starts a second backend rooted there, reading the worktree's own
golden-seed export (or main's, if the worktree has none) and the exporter build chosen in Studio's top bar. Reviews are
read-only there.

Heavy exports and censuses stay command-line jobs; the CMS only shows their output. The plugins are built into
`authoring/tools/cms/web/dist/`, which is tracked, so Studio runs them without a build. After changing `web/src/`,
rebuild it (`pnpm --dir authoring/tools/cms/web install` once). See `authoring/tools/cms/README.md`.

## The golden seed

The world is generated per seed. The golden seed is one seed and size the authoring tools return to, so the
generator's output can be watched as it changes, and its parts named in a task by a stable current reference. It is
set in `authoring/tools/golden-seed/golden-seed.json`, with the walking-detail windows to export (one about each town,
plus any named there).

```bash
dotnet run --project authoring/tools/golden-seed -c Release
```

The exporter is an Engine tool host (`RustyEngineToolHost`): it compiles the product's own generator, as the test lanes
do, and draws with the Engine's keyed draws, so its places, crossings and caves are the game's without running the game.
It writes `authoring/assets/golden-seed/`, replacing the old export once the new one is complete:

- `continent/`: the map raster at `pixels` a side (elevation, temperature, moisture and rock as float32; biome and
  water codes as bytes), row-major from the north-west corner.
- `map-rivers.json` (the 1 km map rivers), `drainage.json` (the 250 m walked drainage, with flow, navigability and
  channel form) and `places.json` (towns as the game builds them, lakes and representative sites).
- `tiles/`: every place (standing stones, ruins, cave mouths, dungeon entrances, vantage points), cave way and crossing
  of the continent, a 16 km region tile a file, and `tiles/index.json` with each tile's counts; `caves.json` lists
  every cave mouth that has a way underground.
- `windows/`: the walking ground's height and biome about each town.
- `manifest.json`: the world's identity (seed, size, generator version, fingerprint), the generator identity the tiles
  were made under, the commit, whether the tree was dirty, and the Engine pair.

A whole continent takes under half an hour the first time (the log and the manifest's `timings` give each tile stage's
share: the places, caves among them, and the crossings). Each tile is cached under the
generator's identity (`authoring/assets/golden-seed-cache/<identity>/`: the map and terrain fingerprints, a build-time
hash of the product sources the exporter compiles, and the Engine pair), so a rerun with the generator unchanged
reuses every tile and takes a minute or two. `--workers N` sets the threads deciding crossings; `--limit N` builds at
most N new tiles. `--carry-from IDENTITY` copies the tiles of an earlier identity of the same generator version that
stand well above the sea (a change reaching only ground near the water leaves them as they were), and makes every 25th
again to check; a generator version bump redraws every place, cave and crossing, so nothing carries across one. A tile the generator cannot make is recorded in the index with its error and the export goes on.
`dotnet run --project authoring/tools/golden-seed -c Release -- tile X Z` prints one tile's page.

The atlas names each element as the game does (`town:Kelpmouth`, `poi:-459:128`, `crossing:-459:128`,
`lake:-54000:-25000` at a lake's deepest node, `reach:-142750:27500` at the node a walked reach starts from) and
offers a full reference to copy, with the export's date and fingerprint. It warns when commits since the export touch
the product, its content or the Engine pair, or when `golden-seed.json` has changed.

### Terrain influences

The CMS's Terrain influences page lists every rule that decides where the golden world's terrain does what (the
design's outlines, ranges, passes and areas, the rock model, the climate, the lakes, the walked detail's families),
with the settings it runs at. Pick a rule to see where it acts and what it makes: each rule the generator can run
without is generated again without it, and the page shows the height, moisture and biomes it changes. Click the map to
trace a place, or drag to trace an area: every rule that acted there, how much it weighs and what it changed. It reads
its own export, written in about a minute without region tiles:

```bash
dotnet run --project authoring/tools/golden-seed -c Release -- influences
```

Switching a rule off reroutes some rivers far from it, and the valleys move with them, so a rule's page says how much
of its change lies inside its own footprint. `--design FILE` exports a proposed design instead of the game's, beside it
as `influences-NAME` (`--name`, else the design's own name); the page offers each export, to compare a proposal before
it is adopted. Canyons have a source each, natural and ruin, each with its own strength: the page draws each source's
canyons apart, natural in yellow to red and ruin in pale blue to violet, with a census by region for natural canyons and
by buried city for ruin canyons, each city ringed and listed with its depth and cover. It also shows canyon country,
which of the natural rule's conditions each place meets. A design pins a buried city with a site of kind `BuriedCity`.

### Relief

The CMS's relief view (World, Relief (3D), or "This view in 3D relief" on the atlas) shows the continent in 3D. It has its own
look, not the game's, and uses only what the exports already hold.

- **Ground:** the export's continent raster (1024²), the influences export's design (512²), the same with any rule
  switched off (the design moved by the rule's off difference), or a proposed design (`influences-NAME`).
- **Drapes:** biomes, height bands, rock kinds, a rule's footprint, a rule's effect, or a proposal's change against the
  game's design.
- **On top:** the map rivers, the canyons and the ancient tower crowns.
- **Controls:** vertical exaggeration goes up to 30×, and T swaps the game's design with what it is compared to.
- **Links:** the address follows the camera (`view=/relief/X,Z,KM`), so a view can be linked.
- **Grid references:** the continent is cut into squares, one region tile (16,384 m) each, numbered 0-34 from the
  west and from the north: `5,2`. A place inside a square adds its position across it as digits, east then south. The
  digit count sets the precision: `5,2-1,3` is a 1.6 km cell, `5,2-19,32` a 164 m cell, `5,2-192,325` a 16 m cell.
  - **In the relief view:** the grid is drawn, finer as the camera nears, with the squares named. The reference under
    the pointer and at the centre is read at a precision that suits the zoom; a click copies it, and "Go" flies to a
    reference.
  - **In the atlas:** "Grid squares" draws the squares, and the readout shows the reference.
  - **In code:** `web/src/atlas/gridRef.ts`.
- **Walked ground:** near the camera, over the game's continent, the view draws the walked ground from `relief/`. That
  layer comes from its own command, so the regular export stays lean and the layer can be rerun alone:

  ```bash
  dotnet run --project authoring/tools/golden-seed -c Release -- relief
  ```

  It samples the walking ground every 32 m (`--step`) over every region tile with land. It takes about half an hour and
  up to 10 GB of memory, mostly sampling; the region tiles are built as the export builds them.
  - **Seam:** the walked ground stands on average 3-32 m below the 538 m raster. Where a walked tile meets the raster, a
    wall joins the two, marked in violet unless "Mark the seam" is off. The seam is shown, not blended.
  - **Level of detail:** tiles nearer the camera use a finer grid, from every sample down to every eighth.
  - **Staleness:** the page warns when the relief was baked from another generator than the export.

### Buried ancient towers

The CMS's Buried ancient towers page shows each tower's interior as planned (`WorldGen/TowerInteriors.cs`): its column
of tiers from the crown down to the ground floor, what became of each tier, the stair, lift shafts and drops between
them, the walk check, and the mountain in section along the gate's heading (the gate stands sealed until the underworld, #11260). It
reads `towers.json`, written into the export folder in about a minute, with the census on stdout:

```bash
dotnet run --project authoring/tools/golden-seed -c Release -- towers
```

### Golden-seed towns

The CMS's Golden-seed towns page (Towns, `view=/golden-towns`) shows every town on the golden seed as the game lays it: a list to flick
through with the arrow keys (or j and k), each town's plan from above (its blocks' ground tiles, names and levels, steps
between blocks, building footprints and the arrival point; a block opens on the Town blocks page), the town in 3D with
its pieces where the game stands them on a 1 m patch of the walked ground and water, and its census. It reads `towns/`,
written into the export folder in about a minute, with the census also in `towns/census.txt` and on stdout:

```bash
dotnet run --project authoring/tools/golden-seed -c Release -- towns
```

A town's census line gives its key, kind and grid (shrunk from the size drawn for it, if rows were dropped), each row's
blocks from land to water with their levels, the largest step between two blocks, how far the water's edge stands past
the waterfront the measured shore set, by row (+ a dry strip beyond the quay, - water on the grid), the pad's clearance
from a canyon's walls, the pieces (piers aside) with a corner over water or off the grid, and the plan's and standing's
problems; sites passed over follow. In a running game, `craft.town.goto <key|name|slug>` stands the traveller at a town's
arrival point, `craft.town.blocks <town|near>` prints the same rows, and `craft.town.probe <x> <z>` names the block,
level, ground tile and drawn ground at a point.

### Caves

The CMS's Caves page lists every cave mouth with a way underground; a cave's page (or Open the cave view from a cave
mouth on the atlas) generates its cave as the walking session admits it - the same seed, setting and preparation
(`Dungeons/UnderCaves.cs`), the way down from the tendril included - through the exporter
(`... -- cave poi:CX:CZ`, cached beside the tiles), and simplifies it:

- a plan and two sections of its open space, coloured by whether a body fits through from where the way down joins
  the cave (standing or crawling, by the karst generator's own radii, measured to the rock's surface), lies beyond a
  pinch narrower than a crawl, or is cut off by rock;
- the cave in three dimensions (three.js, orbit with the mouse): each metre of open space beside rock as a block in its
  reach colour, the route, the way in and the features over it, with layer toggles and a cut-away and a slice to see
  inside;
- the main route's profile, its climbs against a full stamina bar;
- its chambers, sinks, spring, water, ruin and the generator's own dead ends;
- what stands out: cut-off spaces, a bottom out of reach, climbs too tall for one bar, a mostly vertical route.

The first view of a cave takes about ten seconds; the exporter must be built (`dotnet build authoring/tools/golden-seed -c Release`).

`... -- formations [singles] [multis]` samples the plan's systems of each style (single boxes and multi-box systems, from
the export's `underground/fine/summary.json.gz`) and prints, as tab-separated rows, each box's formations, conduits and
chambers as planned and with one planned switch put back to the landmark caves' at a time (no water table target, no
planned spring, the landmark settings).

When a cave is mostly out of reach, `... -- pinch poi:CX:CZ` says which stage of the generator closed it: the same reach
fill on the cave's field as the passages were checked, with its fine forms, and with its ruin, against the generator's
own clearance along the main route, and what of the ruin closed the cave's air near the route. With `--summary` it
prints one line per cave (each stage's reached share of the room a body fits in, and of the route), for sampling many. The
exporter's `check` (run by CI) generates three of the golden seed's caves the generator once left mostly out of reach
(a ruin across the main route; passages one sample wide read as a crawl) and requires each reached through most of its
room and along its main route.
