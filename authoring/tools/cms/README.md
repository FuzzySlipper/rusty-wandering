# Authoring CMS

How to run it, and what it shows, is in [authoring/README.md](../../README.md). This file is for changing it.

- `server.py` composes the workspace and the route table (`router.py`); `library.py` holds every root the CMS reads
  and the browser mounts that serve them (`/media/content/`, `/media/authoring/`, `/media/golden/`).
- `catalog.py` sorts `content/game/` into records, one builder per category, and indexes the provenance files. A
  record id is `<category>-<key>`; keep keys stable, since marks and notes are stored by id.
- `reviews.py` keeps marks, ratings and notes (category and id); `golden.py` serves the golden-seed export: its layers,
  its region tiles (gzip pages, sent as they are) and cave views, which it asks of the exporter
  (`authoring/tools/golden-seed`, `cave poi:CX:CZ`), one at a time.
- `worldsketch.py` runs WorldSketch (`authoring/tools/WorldSketch`, by `dotnet run`, one sketch at a time) into
  `authoring/assets/worldsketch-out/` and lists its runs; it reads the designs as the tool does (comments and trailing
  commas allowed) and saves an edited one only as a working design under `authoring/assets/worldsketch/designs/`.
- `cache.py` caches parsed files by mtime and size; the catalog is rebuilt when anything under `content/` or
  `authoring/assets/creatures/` changes.

The web app is Preact and TypeScript under `web/src/`, bundled by esbuild into `web/dist/` (tracked):

```bash
pnpm --dir authoring/tools/cms/web install
pnpm --dir authoring/tools/cms/web run check
pnpm --dir authoring/tools/cms/web run test
pnpm --dir authoring/tools/cms/web run build
python3 -m unittest discover -s authoring/tools/cms
```

A page is a component under `web/src/pages/` with a hash route in `web/src/router.ts` and an entry in
`web/src/App.tsx`. The atlas draws the export on a 2D canvas (`web/src/atlas/`), loading the region tiles about the view once it is close
enough to show places; the cave pages are `web/src/pages/CavesPage.tsx`, their 3D view `web/src/viewer/CaveScene.ts` (its own chunk, with the
model viewer's three.js, pinned to an exact version); the 3D view loads three.js as its
own chunk (`web/src/viewer/`). The relief page (`web/src/pages/ReliefPage.tsx`) reads the export's rasters straight from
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
`farmland.json`; `golden-seed farmland --out EXPORT` writes them into an export in a minute or two, without a full export. To test against scratch data, pass `--repo`, `--reviews` and `--golden`, and `--exporter` for a scratch build of the
exporter.
