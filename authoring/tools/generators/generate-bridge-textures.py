"""Draw the canyon bridge kit's own repeating maps from the palette (#11251).

The kit's timber, planks and rim masonry use the construction maps; these are what it adds, at the
construction maps' texel scale (64 texels over 2 m, about 3 cm a texel) and nearest filtering:

- rope: twisted hemp, its strands laid diagonally with dark grooves between them;
- primary-stone: the Primaries' pale cast stone, smooth and broad, with soft mottling, a fine stipple,
  hairline cracks, a faint pour seam and lichen flecks (the wiki's ruin register: pale worn stone);
- primary-insert: a glazed amber insert, as still seated in a deck fascia's recess, with crazing and a
  darker rim.

Writes content/game/textures/bridges/NAME.png (RGBA, the Engine admits only RGBA PNGs) and
materials.json (each map's hash, metresPerTile and nearest filtering).

    python3 authoring/tools/generators/generate-bridge-textures.py
"""
import hashlib
import json
import random
from pathlib import Path

import numpy as np
from PIL import Image

ROOT = Path(__file__).resolve().parents[3]
FOLDER = ROOT / "content" / "game" / "textures" / "bridges"
PALETTE = ROOT / "content" / "style" / "palette.json"
TILE = 64
METRES_PER_TILE = 2.0


def ramps():
    return {name: [np.array([int(h[i:i + 2], 16) for i in (1, 3, 5)], dtype=float) for h in values]
            for name, values in json.loads(PALETTE.read_text())["ramps"].items()}


def ramp(r, value):
    return r[min(len(r) - 1, max(0, int(round(value * (len(r) - 1)))))]


def noise(rng, scale):
    """Tiling value noise in [0, 1)."""
    cells = max(1, TILE // scale)
    lattice = np.array([[rng.random() for _ in range(cells)] for _ in range(cells)])
    ys, xs = np.mgrid[0:TILE, 0:TILE]
    fx, fy = xs / TILE * cells, ys / TILE * cells
    x0, y0 = np.floor(fx).astype(int), np.floor(fy).astype(int)
    tx, ty = fx - x0, fy - y0
    x1, y1, x0, y0 = (x0 + 1) % cells, (y0 + 1) % cells, x0 % cells, y0 % cells
    top = lattice[y0, x0] * (1 - tx) + lattice[y0, x1] * tx
    return top * (1 - ty) + (lattice[y1, x0] * (1 - tx) + lattice[y1, x1] * tx) * ty


def rope(p, rng):
    hemp = [(a * 2 + b) / 3 for a, b in zip(p["sandstone"], p["earth"])]
    image = np.zeros((TILE, TILE, 3))
    grain = noise(rng, 4)
    strand = 6
    for y in range(TILE):
        for x in range(TILE):
            # Strands lie diagonally; each is lit on one side and shadowed in the groove after it.
            phase = ((x + y) % strand) / strand
            tone = 0.75 - 0.55 * phase + 0.2 * (grain[y, x] - 0.5)
            image[y, x] = ramp(hemp, tone)
            if (x + y) % strand == strand - 1:
                image[y, x] = ramp(hemp, 0.05)
    return image


def primary_stone(p, rng):
    # Pale cream: the light end of the sandstone ramp, cooled a little toward the stone ramp in shade.
    pale = [(a * 3 + b) / 4 for a, b in zip(p["sandstone"], p["snow"])]
    shade = p["stone"]
    image = np.zeros((TILE, TILE, 3))
    broad, fine = noise(rng, 16), noise(rng, 4)
    for y in range(TILE):
        for x in range(TILE):
            # Calm: broad painted patches and a light stipple, never a camouflage of blotches.
            value = 0.68 + 0.12 * (broad[y, x] - 0.5) + 0.08 * (fine[y, x] - 0.5)
            image[y, x] = ramp(pale, value)
            if rng.random() < 0.04:
                image[y, x] = ramp(pale, value - 0.12)
    # A faint pour seam across the tile, lit above and shadowed below.
    seam = rng.randrange(8, TILE - 8)
    image[seam, :] = [ramp(shade, 0.65)] * TILE
    image[seam - 1, :] = [ramp(pale, 0.9)] * TILE
    # Hairline cracks wandering down from the seam.
    for _ in range(2):
        x, y = rng.randrange(TILE), seam + 1
        for _ in range(rng.randint(6, 14)):
            image[y % TILE, x % TILE] = ramp(shade, 0.35)
            y += 1
            x += rng.choice((-1, 0, 0, 1))
    # Lichen flecks.
    for _ in range(6):
        x, y = rng.randrange(TILE), rng.randrange(TILE)
        for dx, dy in ((0, 0), (1, 0), (0, 1)):
            if rng.random() < 0.8:
                image[(y + dy) % TILE, (x + dx) % TILE] = ramp(p["sage"], rng.uniform(0.35, 0.6))
    return image


def primary_insert(p, rng):
    amber = [(a + b) / 2 for a, b in zip(p["autumn"], p["sandstone"])]
    image = np.zeros((TILE, TILE, 3))
    glow = noise(rng, 16)
    ys, xs = np.mgrid[0:TILE, 0:TILE]
    for y in range(TILE):
        for x in range(TILE):
            # Brighter toward the middle, like a glaze pooled thick.
            centre = 1 - (abs(x - TILE / 2) + abs(y - TILE / 2)) / TILE
            image[y, x] = ramp(amber, 0.35 + 0.45 * centre + 0.2 * (glow[y, x] - 0.5))
    # Crazing: short dark lines.
    for _ in range(18):
        x, y = rng.randrange(TILE), rng.randrange(TILE)
        dx, dy = rng.choice(((1, 0), (0, 1), (1, 1), (1, -1)))
        for i in range(rng.randint(3, 8)):
            image[(y + dy * i) % TILE, (x + dx * i) % TILE] = ramp(amber, 0.1)
    # A darker rim where the insert meets its frame.
    for i in range(2):
        image[i, :] = image[TILE - 1 - i, :] = image[:, i] = image[:, TILE - 1 - i] = ramp(p["earth"], 0.2)
    return image


MAPS = {"rope": rope, "primary-stone": primary_stone, "primary-insert": primary_insert}


def main():
    palette = ramps()
    FOLDER.mkdir(parents=True, exist_ok=True)
    manifest = []
    for name, draw in MAPS.items():
        image = draw(palette, random.Random(f"bridges-{name}"))
        path = FOLDER / f"{name}.png"
        Image.fromarray(np.clip(image, 0, 255).astype(np.uint8), "RGB").convert("RGBA").save(path)
        manifest.append({"id": name, "width": TILE, "height": TILE,
                         "sha256": hashlib.sha256(path.read_bytes()).hexdigest(),
                         "metresPerTile": METRES_PER_TILE, "filter": "nearest"})
        print(f"generate-bridge-textures {path.name}")
    (FOLDER / "materials.json").write_text(json.dumps(manifest, indent=2) + "\n")


if __name__ == "__main__":
    main()
