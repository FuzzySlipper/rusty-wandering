# WorldSketch

A coarse planning sketch of Wandering Years' whole globe (#11494): the old country across the ocean, the wider
continent beyond the neck, and where the peninsula sits on it. It is never used by the game and shares no code with
the product generator (`src/CraftSurvive.Game/Modules/WorldGen/`); it reads the peninsula's own design file only to
place it. Placeholder quality: it is for trying baselines, not for settling anything.

```bash
dotnet run --project authoring/tools/WorldSketch -c Release
```

A run takes a few seconds. It builds on its own (no `rusty install`, no submodules). The CMS's Globe sketch page
(the Globe tab in Asset Studio) runs it too, as a Studio tool job with the options below, and keeps designs edited there in `authoring/assets/worldsketch/designs/`.

- `--design FILE`: a world design (default `designs/wandering-globe.json` beside this file); `--design none` sketches
  five seeded continents and nothing else.
- `--seed N`: the coast and relief noise and the seeded continents (default the design's `Seed`).
- `--random N`: how many seeded continents to add beside the designed land.
- `--width N`: grid columns (rows are half); 1024 is about 40 km a cell on an Earth-size globe.
- `--radius KM`: the planet's radius (default the design's `RadiusKm`, 6371).
- `--no-peninsula`: leave the peninsula, its sites and its wards out.
- `--scale N`: the world pictures' pixels per cell (default 2).
- `--freedom X`: how far the world may stray from the design, 0 to 2 (default the design's `Freedom`).
- `--detail N`: also make the detailed globe, `N` columns wide (5120 is about 8 km a cell: some 40 s, 80 s smudged, and 3.5 GB; the
  CMS offers 2048, 4096 and 5120).
- `--out DIR`: default `authoring/assets/worldsketch-out/<name>-seed<seed>/` (ignored, regenerable).
- `--names FILE|none`: the names file (default the design's `Names`); `none` draws the design's own names.
- `--check-names FILE`: read a names file against the design (`--design`) and print `{"problems": [...]}`, as Studio's
  Globe names entry does before it saves; nothing is sketched.

## Output

- `relief.png`: biomes, rock and snow, sea depth and sea ice under a north-west hillshade, with lakes, salt pans and
  rivers (over 800 m³/s from a basin over 60,000 km²), named as the names file says (below) with no design lines. Coasts
  and heights are drawn at the picture's own resolution; climate and water come from the grid.
- `design.png`: the relief with the design over it: outlines (chaos land pink), forced zones, range belts (brown),
  peaks (ancient tower peaks gold), large areas, the peninsula's box (red) with its outline, neck (orange) and frontier,
  wards (violet), the chaos field (tint and lines at 0.25, 0.5, 0.75), blackout bands (magenta hatching), sea crossings
  (yellow dashes) and sites.
- `climate.png`: annual mean temperature with the 0, 10 and 20 °C lines and the warm (orange) and cold (blue)
  currents; annual rain with the prevailing winds; each panel named as the world map is.
- `chaos.png`: the chaos field with the wards holding, and with no wards at all (geography alone), each panel named.
- `peninsula.png`: 1,400 km about the peninsula, with its design, the sketch's winds and the chaos lines.
- With `--detail`: `detail.png`, the detailed globe at a pixel a cell; `detail-map.png`, the same with the graticule,
  ancient tower peaks, crossings, names and sites; `detail-height.f32`, its heights (little-endian float32 metres, rows
  from the north, columns east from 180°W; `run.json`'s `Detail` gives the size). `stats.txt` adds its fit to the
  design, its highest summits and its largest river mouths.
- `stats.txt`: land share and landmasses, each outline's area, climate, biomes and chaos; the peninsula's check (does the
  sketch's wind there blow the way the design's does, is the nearer pole its cold side, how much drier the east of the
  spine is than the west, chaos on it and in the neck with and without wards); each crossing's length, sailing days each
  way, its longest stretch on open ocean (over 150 km from land), blackout share and chaos; the largest river mouths and
  lakes. `run.json` lists the files.

## A world design

Points are `[latitude, longitude]` in degrees, north and east positive; belt points add a crest height in metres. Widths
and radii are kilometres. The vocabulary follows the product's continent designs (`ContinentDesign.cs`):

- `Land`: outlines (`Points`) whose coasts noise moves within `CoastBandKm` (default the world's). `Chaos` makes an
  outline's interior a source of the bad country's chaos. An outline whose points run once round the globe is a polar
  cap. `"Label": false` leaves its name off the map; land narrower than its name is named beside it.
- `Freedom` (0 to 2, default 0): how far the world may stray from the design so it reads less drawn. The land, belts
  and areas are read through a smooth warp (up to about 320 km at 1), so outlines and belts bend; coasts are rougher;
  belts vary in crest and width along their length; shelves vary in width; the detailed globe fits the design over a
  wider span (90 km at 0, 350 km at 1) on more unevenly hard rock; and biome edges are ragged. Peaks stay where they
  are placed, and every freedom term fades out about the peninsula and each site, so the peninsula's own land, belts,
  peaks and areas draw as at 0 and ports stay on their coasts. Past 1 the world
  is smudged, giving up more of the design for land that looks grown rather than placed: the coast is read from the
  same field as the heights, so ranges on land push headlands out, a broad upland field raises some land and floods
  low ground near the coast into gulfs, and a rough fractal frays what is left (less on land with a narrow
  `CoastBandKm`, so isles stay isles); belts widen, wander into spurs and break into massifs with a skirt of foothills;
  peaks' and areas' footprints go ragged (a peak's summit stays put); shelves vary more and end in a sharper break;
  the drainage cuts through rims up to 450 m high rather than filling every hollow into a lake (closed basins keep
  theirs); and the detailed globe fits the design over up to 700 km. 1 draws as before.
- `Fixed`: forced land (`"Land": true`) or sea.
- `Belts`: range belts, `[lat, lon, crest]` points, with `HalfWidthKm`, `Sharpness` and `Ruggedness`; belts blend where
  they meet. Under the sea a belt only raises the floor.
- `Peaks`: summits (`At`, `Height`, `RadiusKm`, `Flank`); `"Kind": "AncientTower"` marks an ancient tower peak.
- `Areas`: `Lift` raises or lowers the lowland by that share of `LowlandPeak`, `Height` makes a plateau, `Dryness`
  (-1 wetter to 1 drier) scales the rain.
- `Random`: `Count` seeded continents of `MinRadiusKm` to `MaxRadiusKm`, at least `ClearKm` of sea from the designed
  land, each with a range along it.
- `Peninsula`: the product design (`Design`, relative to the repository root) placed as a box `SizeKm` across about
  `At`, its north at `Bearing`. Its land, mainland (a chaos source of `MainlandChaos`), forced zones, belts, peaks and
  areas are drawn on the globe; belts narrower than the grid are widened to what it resolves.
- `Chaos`: sources grow to full strength `InlandKm` from open water; chaos spreads about `LandReachKm` over land,
  `SeaReachKm` over the sea and `LakeReachKm` over lakes. `Wards` hold it back along a line (`Points`, or the
  peninsula design's `[x, z]` as `DesignPoints`), `Strength` 1 as strongly as the open sea does.
- `Blackouts`: bands along a line, `HalfWidthKm` wide, over open water only, uneven like weather, and fading toward
  coasts over `CoastFadeKm` (350; 0 for a band that lies on its own islands).
- `Names`: the names file (see Names).
- `Sites`: named places at `At`, or at the peninsula design's `[x, z]` as `Design`. `Crossings` join two sites by sea, calling at the
  sites in `Via` in order (a harbour on the way, a cape to coast round).
- `Climate`: `EquatorC`, `PoleC`, `Bands` (the trade-wind and westerly belts' edges, 30° and 60° on Earth), `Recycle`
  (how much rain the land gives back, so how far rain carries inland), `GlobalRainMm`, `ContinentalKm`, `Currents`.

## Names

What the maps and stats call each feature comes from a names file (#11520), the design's `Names` (relative to the
repository root): `designs/wandering-globe.names.json` holds the gazetteer den-wiki `wandering-years/naming-and-culture`
settles, and Studio edits it as its Globe names sidebar entry. The design's own names stay the features' ids, so renaming
one never touches its geometry. `labels` is keyed by kind and id:

- `land:`, `site:`, `belt:`, `peak:`, `area:`, `blackout:`, `ward:` and `crossing:` with the design's name for the
  feature: `name` (the map name) and `everyday` (what people say; the stats show both). `label: false` keeps a name off
  the pictures. Every picture of the world (relief, design, climate, chaos, the peninsula close-up and the detail map)
  draws the same names. A land, site or blackout band is named whether or not it has a label; a mountain belt, ward,
  peak, area or crossing only where the file labels it, so the design's working names never crowd the maps. A line (a
  belt, ward or band) is named at its middle, a peak or site beside itself, an area at its centre, a crossing at the
  middle of its way; `at` sets any of them where it says.
- `sea:` and `group:` with an id of their own: a sea's name stands at `at` (`[latitude, longitude]`); a group names its
  `members` (the design's land names) once, at `at` or beside their middle, in place of each member's design name.
- `peninsula:` names the red box on the world map; `random:` gives the seeded continents names (`names`, in order),
  else they are "Seeded continent n".

A label for a feature the design does not have is a note in `stats.txt` (and a problem to `--check-names`), so a renamed
feature is caught. A feature with no label keeps its design name. The file is plain JSON so Studio saves it byte for byte.

## The model

- **Relief:** the land is where an outline's signed distance plus coast noise is positive; the lowland rises steadily
  inland under rolling hills, so interiors drain to their coasts; belts, peaks and areas add to it. The sea floor falls
  off a shelf.
- **Climate:** winds by latitude band (trade winds, westerlies, polar easterlies). Air carries moisture, the sea's
  warmth or chill, and how far it has lately sunk down lee slopes, along them a cell at a time. It rains in the rising
  air of the equator and along the polar front, little in the subtropics' sinking air, more where it climbs ground and
  less just past a range (the rain shadow). The land gives most of its rain back to the air. Near a basin's eastern shore
  the subtropical sea runs cold and the subpolar sea warm, and the other way near its western shore. There are no
  seasons, monsoons or storms: every figure is an annual mean, and rain is relative, scaled to `GlobalRainMm`.
- **Water:** priority-flood drainage; hollows fill into lakes, and a lake whose evaporation outweighs its inflow shrinks
  to a salt lake in a basin of salt pans. Runoff follows a Budyko curve.
- **Chaos:** a screened diffusion: it spreads from its sources and dies over open water within `SeaReachKm`.
- **Detailed globe:** the relief model's coasts and sea floor at the finer cells, and land worn by rivers to a steady
  state: each cell stands above the cell it drains to by a steepness times its drainage area to the power -0.45. The
  first drainage is a priority-flood over the design's heights made rough, so the networks branch; later passes take
  each cell's steepest way down. The steepness (varied by unevenly hard rock) is fitted over 24 passes until the land,
  averaged over 90 km, stands as high as the design, so belts, peaks and plateaus keep their place and height at that
  scale while ridges and valleys are the erosion's own; heights are then pressed so the highest summit stands no more
  than 5% over the design's. Closed basins stay sinks and open lakes stay flat. Rivers carry the sketch's runoff down
  the finer drainage; lakes, salt pans, biomes and climate are still the sketch's.
- **Crossings:** the quickest sea path, a fair wind speeding a day's run and a foul one slowing it.
