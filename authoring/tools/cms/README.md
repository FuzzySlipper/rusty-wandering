# Authoring CMS

How to open it, and what it shows, is in [authoring/README.md](../../README.md). This file is for changing it.

The CMS is Asset Studio's project `rusty-wandering` (`asset-studio.json` at the repository root). Studio owns the
catalog, provenance and reviews; this folder holds the project's own pages, as Studio plugins, and the backend they share.

- `server.py` is that backend, the service `wandering-api` Studio starts on loopback and proxies at
  `/api/v1/p/rusty-wandering/ext/<plugin>/`. It composes the workspace and the route table (`router.py`), serves the
  plugin bundles under `/plugin/` and the file mounts `library.py` names (`/media/content/`, `/media/authoring/`,
  `/media/golden/`), listed at `/api/mounts`. It serves nothing else: no page of its own.
- `golden.py` serves the golden-seed export: its layers, its region tiles (gzip pages, sent as they are) and cave views,
  which it asks of the exporter (`authoring/tools/golden-seed`, `cave poi:CX:CZ`), one at a time. `traversal.py` serves
  the traversal spots.
- `towns.py` serves the town blocks and kit, and saves an edited block (`POST /api/towns/blocks/KEY`) only once
  `authoring/tools/towns/BlockCheck` passes it (`POST /api/towns/blocks/KEY/check` runs the check alone); it builds the
  check first when the validator has changed. Pieces `garden_pieces.py` lays stay as the file has them. A save goes to the
  checkout the service reads: a worktree's, or on the shared main checkout only when the editor unlocks it (`allowMain`).
- `worldsketch.py` plans WorldSketch runs (`authoring/tools/WorldSketch`) and lists them from
  `authoring/assets/worldsketch-out/`; it reads the designs as the tool does (comments and trailing commas allowed) and
  saves an edited one only as a working design under `authoring/assets/worldsketch/designs/`. Studio runs the tool, as
  the `worldsketch` tool job in `asset-studio.json` (one at a time, refusing a second): the Globe page asks the service to
  plan a run (`POST /api/worldsketch/plan` checks the values and names the folder), starts the job with plugin-kit's
  `runStudioToolJob` and follows its log (`followStudioJob` in `web/src/host/kit.ts`). The job's `args` and the
  service's `FLAGS` and limits must agree; `test_cms.py` holds them together.
- `data.py` checks a save from Studio's data editor (#11519). The game-data collections (`dataCollections` in
  `asset-studio.json`: Settlement names, Globe names, Town keepers, Town services) are Studio's own sidebar entries, edited and saved by
  Studio byte for byte into the checkout it reads (a worktree's with `&wt=`). Each names `validate: {"service":
  "wandering-api", "endpoint": "/api/data/validate"}`, so before a save Studio sends the file here, and the product's own
  reader for it (`DataCheck/`, which compiles `TownContent` and `SettlementNames` as the test lanes do) refuses what the game
  would; the globe's names (#11520) answer to WorldSketch's own reader (`--check-names`, against `wandering-globe.json`).
  A dry run sends one record, which is put into the file as it stands first. `checks.py` builds a check on demand,
  for this and the town block check alike. A new collection on a checked file adds the file to `COLLECTIONS` in `data.py`
  with its checker (and a product file to `DataCheck/Program.cs`); `test_cms.py` holds the manifest and the list together.
- Culture (#11565) is two sidebar entries in the Culture group: the catalog (`content/game/culture/catalog.json`, the
  `culture` data collection, checked by the product's `TownCulture` reader) and the Culture map plugin (`culture/`,
  `pages/CulturePage.tsx`), which reads `/api/culture/preview` from `data.py`: DataCheck's `culture` mode places the
  golden seed's settlements in their valleys from the export's `drainage.json` and draws their traditions by the
  product's own rules, so the map shows what the game would. The building spread per settlement is the preview's estimate.
  A tradition links its made pieces with Studio's asset fields (`assetRef`: emblemArt and muralArt images, altarArt,
  displayArt and waysideArt meshes), which show an image's thumbnail and open any asset's preview; `data.py` holds each
  link to a catalog asset of its kind, and a draft leaves them out.
- Wildlife (#10616) adds the **Wildlife** tab to the World plugin (`pages/WildlifePage.tsx`, `wildlife/paint.ts`) and
  checked Studio data collections for `content/game/wildlife/kinds.json` (`wildlife`, read by `WildlifeKinds.Parse`) and
  `content/game/birds/birds.json` (`birds`, read by `BirdCatalog.Parse` and `PartyCatalog.Parse`). DataCheck's `wildlife`
  and `wildlife-herds` modes (`/api/wildlife/preview`, `/api/wildlife/herds`) run the product's `WildlifeSeeding.Seed`
  over the golden seed's continent rasters, town sanctuaries and shaped wet river banks (`drainage-shape.bin`, written by
  the golden-seed export or `golden-seed drainage-shape`, falling back to `drainage.json` with its dry intervals) so the
  map shows species/group ranges, neutral vs hostile overlap, canyons, rivers, towns, hostile homes and zoomed-in seeded
  herds with roam circles.
- `inspect_asset.py` answers the inspector (`/api/inspect?path=`): the game data that names a file (wildlife kind,
  species, flora species, kit piece, block) and the provenance entries that name it.
- `cache.py` caches parsed files by mtime and size.

To test against scratch data, pass `--repo` and `--golden`, and `--exporter` for a scratch build of the exporter. A
worktree opened in Studio with `&wt=` gets `--golden` and `--exporter` from Studio's worktree settings.

Studio watches the export's staleness itself (`freshness` in `asset-studio.json`: the manifest's commit against the
generator paths, the config keys, the exporter build). Its paths are `{serviceArg:golden}` and `{serviceArg:exporter}`, so
it measures the export and exporter the service reads, main's in a worktree without its own; the World tabs show its
banner, and the service's own drift only without Studio (the service run by hand).

The plugins are Preact and TypeScript under `web/src/`, bundled by esbuild into `web/dist/` (tracked), one entry each.
They build on Asset Studio's shared packages (`@asset-studio/plugin-kit`, `viewer-block`, `viewer-atlas`,
`viewer-relief`), compiled from an asset-studio checkout's sources (`ASSET_STUDIO_ROOT`, else `~/dev/asset-studio`;
`web/scripts/build.mjs` says how), so a build needs that checkout:

```bash
pnpm --dir authoring/tools/cms/web install
pnpm --dir authoring/tools/cms/web run check
pnpm --dir authoring/tools/cms/web run test
pnpm --dir authoring/tools/cms/web run build
python3 -m unittest discover -s authoring/tools/cms
```

- `web/src/host/` is the Studio side, shared by every plugin: `mount.ts` mounts a tree into Studio's container with the
  stylesheet (`web/style.css`, scoped under `.wandering-cms`) and attaches plugin-kit's API base and route host;
  `kit.ts` gives the pages plugin-kit's view, session store and flick keys as Preact hooks. Notes are plugin-kit's
  `<as-review-bar>`, kept as Studio reviews.
- `web/src/world/`, `globe/`, `towns/` and `inspector/` are the entries (`plugin.tsx`, exporting `mount` or
  `mountInspector`), each with its pages. `web/src/router.ts` parses a view and says which plugin owns it
  (`pluginOf`); a plugin given a view it does not own hands it to the owner (`web/src/views.tsx`), so old hash links
  keep working.
- Every plugin loads as its own module instance (Studio imports each from its own path), so state in `host/` is per
  plugin.

A page is a component under `web/src/pages/` with a route in `web/src/router.ts`, an owner in `pluginOf`, and a case in
its plugin's `plugin.tsx`. The town blocks' 3D view is viewer-block's host and placement editor
(`web/src/viewer/TownBlockScene.ts`); `web/src/viewer/townBlockAdapter.ts` says what a block means to it (placements,
overlays, the validator's snap as edit constraints), and `web/src/pages/TownBlockEdit.tsx` is the editor's panel. The atlas
draws the export on viewer-atlas's canvas (`web/src/atlas/`: the rasters as its layers, the rest as one overlay), loading the region tiles about the view once it is close
enough to show places; the cave pages are `web/src/pages/CavesPage.tsx`, their 3D view `web/src/viewer/CaveScene.ts` (three.js, pinned to an exact version, loads as its own chunk). The relief page (`web/src/pages/ReliefPage.tsx`) reads the export's rasters straight from
`/media/golden/` and drapes them (`web/src/relief/drapes.ts`) over a grid its scene (`web/src/viewer/ReliefScene.ts`)
displaces in the shader, so switching the ground swaps one float texture; it needs no server route of its own. A rule's
`off.elevation` raster is a difference, not a height, so the switched-off ground is the game's design moved by it
(`web/src/relief/grounds.ts`, tested by `run test`). The walked relief (`relief/`, from `golden-seed relief`) is served a
region tile at a time by `/api/golden/relief/X/Z` as the gzip file it is; the scene loads the tiles near the camera, gives
nearer ones finer grids, cuts the raster away under them through a one-texel-a-tile mask, and joins each tile's edge to
the raster with a wall. The atlas's canyon census overlay reads `canyon-census.json` from the export folder, which
`golden-seed canyon-census` writes there in a minute without a full export: each crossing and town pad a canyon reaches,
coloured by where it stands against it. The atlas's settled land (#11425) reads every settlement of every kind from
`places.json` and the village's settlement field from `continent/settled.f32` (its base layer); an export older than the
field shows neither. Its trails (#11454), also from `places.json`, draw each path as the walked ground treads it, wider and
darker where more routes merge, with the crossroads marked. Its farmland (#11428) reads each pixel's band from
`continent/farmland.u8` and each walking-detail window's finer bands from `windows/ID.farmland.u8`, with the hinterlands in
`farmland.json`; `golden-seed farmland --out EXPORT` writes them into an export in a minute or two, without a full export.
