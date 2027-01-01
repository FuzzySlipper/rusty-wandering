# Creature authoring tools

Local rigging, clip generation, ragdoll, and preview tools for Wandering Years' wildlife and ruin creatures.
Design and roster live on den-wiki ([Wildlife](https://wiki.dragonden.stream/wiki/wandering-years/wildlife),
[Ruins wildlife](https://wiki.dragonden.stream/wiki/wandering-years/ruins-wildlife)); provenance is recorded in
[`content/creatures.sources.json`](../../../content/creatures.sources.json).

For concept art, reference sheets, mesh generation, texture reduction, and image editing, use the shared
Asset Studio tools (`https://asset-studio.dragonden.stream/?p=rusty-wandering`) rather than legacy external scripts.

## Procedural rig & clip families

Because animal proportions vary widely, each rig **family** in `families.py` (`plantigrade`, `ungulate`,
`ungulate-eared`, `graviportal`, `low-slung`, `saurian`, `bird`, `theropod`, `percher`, `flyer`, `serpent`,
`strider`, `strider-bladed`, `tripod`) defines a skeleton and procedural clip generator in code:

- A species spec (`authoring/assets/creatures/<kind>/species.json`) places the family's joints in metres
  (`[side, forward, up]`, left side mirrored) and configures gait parameters (`stride`, duty factor, footfall
  phases, foot lift, bob/sway) plus optional blocks (`shell`, `mouth`, `mouthCut`, `ears`, `crest`, `tongue`,
  `dome`, `ruff`, `pins`, `shells`).
- Legs follow foot trajectories (`gait.py`) through Blender IK; spine, neck, head, jaw, and tail are keyed
  directly and baked to plain joint keys on export.
- Clips are in-place; each gait's `speed` in `<species>.manifest.json` gives the ground speed at which planted
  feet do not slide. Each species GLB carries its own clips.

## Local scripts

| Script | Purpose |
| --- | --- |
| `build_creature.py` (Blender) | Builds rig, body (proxy or `--mesh` + `--texture` / `--emission`), skinning, clips, `<out>.glb`, and `<out>.manifest.json` |
| `families.py` (Blender) | Family skeletons, IK leg tables, and procedural clips |
| `gait.py` | Pure-Python gait math (`python3 -I authoring/tools/creatures/gait.py` self-checks) |
| `prepare_mesh.py` (Blender) | Welds split vertices, aligns orientation (`--head`), scales to length, decimates, charts UVs, and bakes master paint |
| `fit.py` (Blender) | Overlays species joint points onto a prepared mesh for fitting |
| `preview.py` (Blender) | Renders exported GLB clips (`--frames`, `--sequence`, `--top`, `--front`, `--clips`, `--view`) |
| `montage.py`, `sequence.py` | Combines `preview.py` renders into contact sheets or animated GIFs |
| `ragdoll.py` | Writes `<species>.ragdoll.json` beside the GLB (plain Python; run after every body rebuild) |
| `make_shells.py` | Builds rigid joint-attached worn shells/implements (`*.prop-mesh.json`, `pieces.json`) |
| `emission_mask.py`, `keep_band.py`, `tone_band.py`, `mirror_paint.py`, `young_paint.py`, `paint_from_views.py` | Texture helpers for emission masks, band adjustments, mirroring, and juvenile coat variants |
| `cut_views.py`, `cut_flyer_views.py`, `prepare_flyer.py`, `sheet_flyer.py`, `drop_limbs.py`, `open_mouth.py`, `split_dome.py`, `add_crest.py`, `add_ruff.py`, `add_tongue.py`, `margin_paint.py`, `sheet_membrane.py`, `make_gulper.py`, `make_fixture.py` | Geometry preparation and species-specific mesh detail helpers |

## Usage

```sh
blender -b --factory-startup --python-exit-code 1 --python authoring/tools/creatures/build_creature.py -- \
    authoring/assets/creatures/<kind>/species.json content/game/creatures/<kind>/<kind>.glb \
    [--mesh body.glb --texture body.png] [--emission emission.png] [--blend review.blend]

python3 authoring/tools/creatures/ragdoll.py <kind>

blender -b --factory-startup --python-exit-code 1 --python authoring/tools/creatures/preview.py -- \
    content/game/creatures/<kind>/<kind>.glb <frames-dir> --frames 5
python3 -I authoring/tools/creatures/montage.py <frames-dir> sheet.png
```

## Technical export & runtime contracts

- **Engine export rules:** Clip IDs are lowercase; a `rest` clip is always present; samplers use nearest filtering;
  textures are RGBA PNGs; prop-mesh vertices must have valid non-zero normals.
- **Skinning validation:** `build_creature.py` falls back to nearest-bone weights for unreached vertices (and a
  watertight voxel transfer when heat weighting fails outright), aborting if more than 5% of vertices are missed.
- **Runtime wiring:** Wildlife species register in `content/game/wildlife/kinds.json` (with `mesh`, optional
  `young`, `variety`, `worn`, and `ragdoll` blocks) and aerial/perching birds in `content/game/birds/birds.json`.
  In-game style inspection uses `craft.creature.*` debug commands (see `scripts/README.md`).
