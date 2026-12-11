# Authoring CMS

How to open it, and what it shows, is in [authoring/README.md](../../README.md). This file is for changing it.

The CMS is Asset Studio's project `rusty-wandering` (`asset-studio.json` at the repository root). Studio owns the
catalog, provenance and reviews; this folder holds the project's own pages, as Studio plugins, and the backend they share.

- `server.py` is that backend, the service `wandering-api` Studio starts on loopback and proxies at
  `/api/v1/p/rusty-wandering/ext/<plugin>/`. It composes the workspace and the route table (`router.py`), serves the
  plugin bundles under `/plugin/` and the file mounts `library.py` names (`/media/content/`, `/media/authoring/`,
  `/media/golden/`), listed at `/api/mounts`. It serves nothing else: no page of its own.
- `golden.py` serves the golden-seed export: its layers, its region tiles (gzip pages, sent as they are) and cave views,
  which it asks of the exporter (`authoring/tools/golden-seed`, `cave poi:CX:CZ`), one at a time. `towns.py` serves the
  town blocks and kit, `traversal.py` the traversal spots.
- `worldsketch.py` runs WorldSketch (`authoring/tools/WorldSketch`, by `dotnet run`, one sketch at a time) into
  `authoring/assets/worldsketch-out/` and lists its runs; it reads the designs as the tool does (comments and trailing
  commas allowed) and saves an edited one only as a working design under `authoring/assets/worldsketch/designs/`.
- `inspect_asset.py` answers the inspector (`/api/inspect?path=`): the game data that names a file (wildlife kind,
  species, flora species, kit piece, block) and the provenance entries that name it.
- `cache.py` caches parsed files by mtime and size.

To test against scratch data, pass `--repo` and `--golden`, and `--exporter` for a scratch build of the exporter. A
worktree opened in Studio with `&wt=` gets `--golden` and `--exporter` from Studio's worktree settings.

The plugins are Preact and TypeScript under `web/src/`, bundled by esbuild into `web/dist/` (tracked), one entry each:

```bash
pnpm --dir authoring/tools/cms/web install
pnpm --dir authoring/tools/cms/web run check
pnpm --dir authoring/tools/cms/web run test
pnpm --dir authoring/tools/cms/web run build
python3 -m unittest discover -s authoring/tools/cms
```

- `web/src/host/` is the Studio side, shared by every plugin: `mount.ts` mounts a tree into Studio's container with the
  stylesheet (`web/style.css`, scoped under `.wandering-cms`); `api.ts` puts the plugin's API base on requests and on the
  file URLs answers carry; `route.ts` keeps the page in Studio's `view=` and opens a sibling plugin's link in its own tab;
  `reviews.ts` and `ReviewPanel.tsx` keep notes as Studio reviews.
- `web/src/world/`, `globe/`, `towns/` and `inspector/` are the entries (`plugin.tsx`, exporting `mount` or
  `mountInspector`), each with its pages. `web/src/router.ts` parses a view and says which plugin owns it
  (`pluginOf`); a plugin given a view it does not own hands it to the owner (`web/src/views.tsx`), so old hash links
  keep working.
- Every plugin loads as its own module instance (Studio imports each from its own path), so state in `host/` is per
  plugin.

A page is a component under `web/src/pages/` with a route in `web/src/router.ts`, an owner in `pluginOf`, and a case in
its plugin's `plugin.tsx`. The atlas draws the export on a 2D canvas (`web/src/atlas/`), loading the region tiles about the view once it is close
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
