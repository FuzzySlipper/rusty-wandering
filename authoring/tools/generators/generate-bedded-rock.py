"""Draw the bedded rock's map (#11288): the one calm map a canyon's walls draw.

A canyon's walls are bedded sandstone or limestone (BlockId.BeddedSandstone, BlockId.BeddedLimestone). Both draw this
map as one terrain layer, and their materials (bedded-rock.wgsl) colour it by the beds at each height: the map carries
only what is the same in every bed, so it stays calm and near flat (props look preference: authored detail, never an
obvious tile). It has a soft broad mottle and faint lamination lines along the beds; no joints or cracks, which would
repeat with the tile. The shader adds the mottle, varnish streaks and grain at the world's scale.

Its colour is a light, warm buff, so that where the ground beside a wall blends into it unshaded (sand, dry meadow) it
reads as pale rock dust. Its alpha is 0: the bedded rock's shader reads one less the blended alpha as how much bedded
rock a point holds (every other ground map is opaque), and bands only that share.

Writes content/game/textures/terrain-studies/bedded-rock.png (RGBA, the Engine admits only RGBA PNGs) and its entry in
that folder's materials.json, with its hash, metres per tile and triplanar sharpness; and each rock's palette, the eight
colours its beds take, as bedded-rock-palette.png: a row of eight texels per rock, sandstone's first, then limestone's
(BeddedRock.PaletteRow).

    python3 authoring/tools/generators/generate-bedded-rock.py
"""

import hashlib
import json
import math
import random
from pathlib import Path

from PIL import Image

ROOT = Path(__file__).resolve().parents[3]
OUT = ROOT / "content/game/textures/terrain-studies"
NAME = "bedded-rock"
SIZE = 256
METRES_PER_TILE = 12
TRIPLANAR_SHARPNESS = 4
SEED = 11288

# The base colour (sRGB) and how far each feature moves its value.
BASE = (198, 172, 138)
MOTTLE = 0.07
LAMINATION = 0.035
LAMINATIONS = 9

# Each bedded rock's beds (sRGB), sun-faded: sandstone's ochre, cream-buff, rust and faded red; limestone's creams, buffs
# and tans, kept warm so a wall in shade under the blue sky still reads as warm rock, not grey (visual direction, "High dry
# country and canyons").
PALETTES = {
    "bedded-sandstone": [(198, 146, 98), (208, 180, 140), (178, 108, 74), (188, 124, 100),
                         (204, 150, 96), (206, 168, 138), (150, 108, 80), (196, 158, 112)],
    "bedded-limestone": [(204, 172, 124), (184, 150, 108), (214, 190, 150), (168, 138, 100),
                         (198, 164, 116), (156, 128, 96), (220, 198, 160), (186, 148, 104)],
}
# Sun-fading: each colour moves this far toward its own grey, then lightens a little.
FADE, LIFT = 0.2, 1.0


def value_noise(seed, cells):
    """A tiling value noise over the map, `cells` lattice cells across, -1 to 1."""
    rnd = random.Random(seed)
    lattice = [[rnd.random() * 2 - 1 for _ in range(cells)] for _ in range(cells)]

    def at(x, y):
        fx, fy = x * cells / SIZE, y * cells / SIZE
        x0, y0 = int(math.floor(fx)) % cells, int(math.floor(fy)) % cells
        x1, y1 = (x0 + 1) % cells, (y0 + 1) % cells
        tx, ty = fx - math.floor(fx), fy - math.floor(fy)
        tx, ty = tx * tx * (3 - 2 * tx), ty * ty * (3 - 2 * ty)
        top = lattice[y0][x0] * (1 - tx) + lattice[y0][x1] * tx
        bottom = lattice[y1][x0] * (1 - tx) + lattice[y1][x1] * tx
        return top * (1 - ty) + bottom * ty

    return at


def main():
    broad, fine = value_noise(SEED, 4), value_noise(SEED + 1, 11)
    rnd = random.Random(SEED + 3)
    lamination_rows = [rnd.uniform(0, SIZE) for _ in range(LAMINATIONS)]
    image = Image.new("RGBA", (SIZE, SIZE))
    pixels = image.load()
    for y in range(SIZE):
        for x in range(SIZE):
            value = 1 + MOTTLE * (0.7 * broad(x, y) + 0.3 * fine(x, y))
            for row in lamination_rows:
                d = min(abs(y - row), SIZE - abs(y - row))
                value -= LAMINATION * max(0.0, 1 - d / 1.5) * (0.6 + 0.4 * broad(x * 2, row))
            r, g, b = (max(0, min(255, round(channel * value))) for channel in BASE)
            pixels[x, y] = (r, g, b, 0)
    path = OUT / f"{NAME}.png"
    image.save(path)
    digest = hashlib.sha256(path.read_bytes()).hexdigest()
    manifest_path = OUT / "materials.json"
    manifest = [entry for entry in json.loads(manifest_path.read_text()) if entry["id"] != NAME]
    manifest.append({"id": NAME, "width": SIZE, "height": SIZE, "sha256": digest,
                     "metresPerTile": METRES_PER_TILE, "triplanarSharpness": TRIPLANAR_SHARPNESS})
    manifest.sort(key=lambda entry: entry["id"])
    manifest_path.write_text(json.dumps(manifest, indent=2) + "\n")
    print(f"wrote {path} sha256 {digest}")
    palette = Image.new("RGBA", (8, len(PALETTES)))
    for row, colours in enumerate(PALETTES.values()):
        for i, colour in enumerate(colours):
            grey = 0.2126 * colour[0] + 0.7152 * colour[1] + 0.0722 * colour[2]
            faded = tuple(min(255, round((c + (grey - c) * FADE) * LIFT)) for c in colour)
            palette.putpixel((i, row), (*faded, 255))
    palette.save(OUT / "bedded-rock-palette.png")
    print(f"wrote {OUT / 'bedded-rock-palette.png'}")


if __name__ == "__main__":
    main()
