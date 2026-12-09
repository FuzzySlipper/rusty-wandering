# WorldSketch

A coarse planning sketch of Wandering Years' whole globe (#11494): the old country across the ocean, the wider
continent beyond the neck, and where the peninsula sits on it. It is never used by the game and shares no code with
the product generator (`src/CraftSurvive.Game/Modules/WorldGen/`); it reads the peninsula's own design file only to
place it. Placeholder quality: it is for trying baselines, not for settling anything.

```bash
dotnet run --project authoring/tools/WorldSketch -c Release
```

A run takes a few seconds. It builds on its own (no `rusty install`, no submodules). The CMS's Globe sketch page
(`#globe`) runs it too, with the options below, and keeps designs edited there in `authoring/assets/worldsketch/designs/`.

- `--design FILE`: a world design (default `designs/wandering-globe.json` beside this file); `--design none` sketches
  five seeded continents and nothing else.
- `--seed N`: the coast and relief noise and the seeded continents (default the design's `Seed`).
- `--random N`: how many seeded continents to add beside the designed land.
- `--width N`: grid columns (rows are half); 1024 is about 40 km a cell on an Earth-size globe.
- `--radius KM`: the planet's radius (default the design's `RadiusKm`, 6371).
- `--no-peninsula`: leave the peninsula, its sites and its wards out.
- `--scale N`: the world pictures' pixels per cell (default 2).
- `--out DIR`: default `authoring/assets/worldsketch-out/<name>-seed<seed>/` (ignored, regenerable).

## Output

- `relief.png`: biomes, rock and snow, sea depth and sea ice under a north-west hillshade, with lakes, salt pans and
  rivers (over 800 m³/s from a basin over 60,000 km²). Coasts and heights are drawn at the picture's own resolution;
  climate and water come from the grid.
- `design.png`: the relief with the design over it: outlines (chaos land pink), forced zones, range belts (brown),
  peaks (ancient tower peaks gold), large areas, the peninsula's box (red) with its outline, neck (orange) and frontier,
  wards (violet), the chaos field (tint and lines at 0.25, 0.5, 0.75), blackout bands (magenta hatching), sea crossings
  (yellow dashes) and sites.
- `climate.png`: annual mean temperature with the 0, 10 and 20 °C lines and the warm (orange) and cold (blue)
  currents; annual rain with the prevailing winds.
- `chaos.png`: the chaos field with the wards holding, and with no wards at all (geography alone).
- `peninsula.png`: 1,400 km about the peninsula, with its design, the sketch's winds and the chaos lines.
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
- `Sites`: named places at `At`, or at the peninsula design's `[x, z]` as `Design`. `Crossings` join two sites by sea, calling at the
  sites in `Via` in order (a harbour on the way, a cape to coast round).
- `Climate`: `EquatorC`, `PoleC`, `Bands` (the trade-wind and westerly belts' edges, 30° and 60° on Earth), `Recycle`
  (how much rain the land gives back, so how far rain carries inland), `GlobalRainMm`, `ContinentalKm`, `Currents`.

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
- **Crossings:** the quickest sea path, a fair wind speeding a day's run and a foul one slowing it.
