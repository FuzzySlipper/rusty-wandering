"""Draw the farmland's crop sprite atlases (#11428): side views of field crops for the flora catalog's crop clumps.

Each atlas is 2x2 cells of upright sprites standing on the cell's bottom edge, drawn from the palette's ramps
(content/style/palette.json) with seeded strokes, on a clear background with a hard alpha for a masked material, the
way generate-flora.py's flower clumps use make-grass-atlas.py's painted sprites. The flora catalog's crop species
(content/game/flora/catalog.json) show one cell each, and a season shows one species per crop (CropTiles):

    crop-grain:  0 green ears (early summer), 1 ripe gold ears bowing (late summer), 2 stubble (autumn), 3 shoots (spring)
    crop-roots:  0 young leaves (spring), 1 full leafy tops (summer), 2 yellowing tops (autumn), 3 fallow weeds
    crop-hay:    0 tall green hay grass in seed (early summer), 1 ripe buff hay (late summer), 2 fallow weeds in flower, 3 cut hay

    python3 authoring/tools/generators/make-crop-atlas.py            # every atlas, into content/game/textures/trees/
    python3 authoring/tools/generators/make-crop-atlas.py --sheet crops.png   # and a contact sheet
"""
import argparse
import json
import math
import random
from pathlib import Path

from PIL import Image, ImageDraw

ROOT = Path(__file__).resolve().parents[3]
PALETTE = ROOT / "content" / "style" / "palette.json"
OUTPUT = ROOT / "content" / "game" / "textures" / "trees"
CELL = 256
# Strokes are drawn at this many times the cell and reduced, then the alpha is cut hard.
SUPERSAMPLE = 3
ALPHA_CUT = 110


def ramps():
    return {name: [tuple(int(h[i:i + 2], 16) for i in (1, 3, 5)) for h in stops] for name, stops in json.loads(PALETTE.read_text())["ramps"].items()}


def tone(ramp, t, rng, jitter=0.08):
    """A colour along a ramp (0 dark to 1 light), jittered a little per stroke."""
    t = min(0.999, max(0.0, t + rng.uniform(-jitter, jitter))) * (len(ramp) - 1)
    i = int(t)
    f = t - i
    a, b = ramp[i], ramp[min(i + 1, len(ramp) - 1)]
    return tuple(int(a[k] + (b[k] - a[k]) * f) for k in range(3)) + (255,)


def mix(a, b, f):
    return tuple(int(a[k] + (b[k] - a[k]) * f) for k in range(3)) + (255,)


class Cell:
    """One cell's canvas, drawn supersampled: x across 0..1, y up from the bottom edge 0..1."""

    def __init__(self):
        self.size = CELL * SUPERSAMPLE
        self.image = Image.new("RGBA", (self.size, self.size), (0, 0, 0, 0))
        self.draw = ImageDraw.Draw(self.image)

    def point(self, x, y):
        return (x * self.size, (1 - y) * self.size)

    def stroke(self, points, colour, width):
        self.draw.line([self.point(x, y) for x, y in points], fill=colour, width=max(1, int(width * self.size)), joint="curve")

    def blob(self, x, y, rx, ry, colour, angle=0.0):
        """A leaf: an ellipse turned by an angle (radians), as a polygon."""
        pts = []
        for k in range(14):
            a = 2 * math.pi * k / 14
            px, py = math.cos(a) * rx, math.sin(a) * ry
            pts.append(self.point(x + px * math.cos(angle) - py * math.sin(angle), y + px * math.sin(angle) + py * math.cos(angle)))
        self.draw.polygon(pts, fill=colour)

    def finish(self):
        small = self.image.resize((CELL, CELL), Image.LANCZOS)
        r, g, b, a = small.split()
        a = a.point(lambda v: 255 if v >= ALPHA_CUT else 0)
        return Image.merge("RGBA", (r, g, b, a))


def curve(x0, height, bend, steps=8):
    """A stalk from (x0, 0) up to height, bending sideways by bend at its top."""
    return [(x0 + bend * (k / steps) ** 2, height * k / steps) for k in range(steps + 1)]


def stalks(rng, palette, count, height, stalk, head, head_len, bow, width=0.012, spread=0.9):
    cell = Cell()
    for _ in range(count):
        x0 = 0.5 + rng.uniform(-spread / 2, spread / 2) * 0.9
        h = height * rng.uniform(0.82, 1.0)
        bend = rng.uniform(-0.06, 0.06) + bow * rng.choice((-1, 1)) * rng.uniform(0.5, 1.0)
        path = curve(x0, h, bend)
        cell.stroke(path, stalk(rng), width)
        if head:
            # The ear: a fat stroke along the stalk's last stretch, bowing further where ripe.
            tx, ty = path[-1]
            dx, dy = path[-1][0] - path[-2][0], path[-1][1] - path[-2][1]
            n = math.hypot(dx, dy) or 1
            dx, dy = dx / n, dy / n
            if bow:
                droop = rng.uniform(0.4, 1.0) * bow * 6
                dx, dy = dx + math.copysign(droop, bend or 1), dy - droop
                n = math.hypot(dx, dy)
                dx, dy = dx / n, dy / n
            ear = [(tx + dx * head_len * k / 4, ty + dy * head_len * k / 4) for k in range(5)]
            cell.stroke(ear, head(rng), width * 3.2)
            # Awns: fine bristles off the ear.
            for k in range(1, 5):
                ex, ey = ear[k]
                for side in (-1, 1):
                    cell.stroke([(ex, ey), (ex + (dx * 0.4 - dy * side) * 0.05, ey + (dy * 0.4 + dx * side) * 0.05)], head(rng), width * 0.5)
    return cell.finish()


def leaves(rng, palette, count, height, colour, rib, spread=0.8, broad=0.07):
    """Leafy tops of root crops: broad leaves fanning up and out from a crown at the bottom."""
    cell = Cell()
    for crown in range(rng.randint(2, 3)):
        cx = 0.5 + rng.uniform(-spread / 2, spread / 2) * 0.7
        for _ in range(count):
            a = rng.uniform(-1.1, 1.1)
            length = height * rng.uniform(0.6, 1.0)
            mx, my = cx + math.sin(a) * length * 0.55, math.cos(a) * length * 0.55
            cell.stroke([(cx, 0.0), (mx, my)], rib(rng), 0.012)
            cell.blob(mx, my, broad * rng.uniform(0.7, 1.1), length * 0.42, colour(rng), -a)
            cell.stroke([(cx, 0.0), (cx + math.sin(a) * length * 0.95, math.cos(a) * length * 0.95)], rib(rng), 0.006)
    return cell.finish()


def weeds(rng, palette, flowers):
    """Fallow ground's weeds: grass, docks and thistles, some in flower."""
    cell = Cell()
    for _ in range(26):
        x0 = rng.uniform(0.05, 0.95)
        h = rng.uniform(0.25, 0.8)
        path = curve(x0, h, rng.uniform(-0.12, 0.12))
        cell.stroke(path, tone(palette["meadow"], rng.uniform(0.3, 0.75), rng), 0.01)
    for _ in range(5):
        cx = rng.uniform(0.15, 0.85)
        for _ in range(4):
            a = rng.uniform(-1.0, 1.0)
            cell.blob(cx + math.sin(a) * 0.08, 0.1 + math.cos(a) * 0.08, 0.035, 0.11, tone(palette["foliage"], rng.uniform(0.3, 0.7), rng), -a)
    if flowers:
        for _ in range(9):
            x0, h = rng.uniform(0.1, 0.9), rng.uniform(0.45, 0.85)
            cell.stroke(curve(x0, h, rng.uniform(-0.05, 0.05)), tone(palette["meadow"], 0.4, rng), 0.01)
            colour = rng.choice([tone(palette["cloth"], 0.75, rng), tone(palette["autumn"], 0.95, rng), tone(palette["snow"], 0.95, rng), (150, 120, 190, 255)])
            cell.blob(x0, h, 0.03, 0.03, colour)
    return cell.finish()


def cut_hay(rng, palette):
    """Cut hay lying in swathes: short stubble with straw laid over it."""
    cell = Cell()
    for _ in range(40):
        x0 = rng.uniform(0.05, 0.95)
        cell.stroke(curve(x0, rng.uniform(0.08, 0.16), rng.uniform(-0.02, 0.02)), tone(palette["autumn"], rng.uniform(0.55, 0.85), rng), 0.01)
    for _ in range(30):
        x0, y0 = rng.uniform(0.0, 0.8), rng.uniform(0.02, 0.14)
        cell.stroke([(x0, y0), (x0 + rng.uniform(0.15, 0.3), y0 + rng.uniform(-0.03, 0.05))], mix(tone(palette["autumn"], 0.8, rng), tone(palette["meadow"], 0.6, rng), 0.35), 0.012)
    return cell.finish()


def atlas(cells):
    image = Image.new("RGBA", (CELL * 2, CELL * 2), (0, 0, 0, 0))
    for k, cell in enumerate(cells):
        image.paste(cell, ((k % 2) * CELL, (k // 2) * CELL))
    return image


def build():
    palette = ramps()
    meadow, autumn, foliage, sage = palette["meadow"], palette["autumn"], palette["foliage"], palette["sage"]
    out = {}
    rng = random.Random("crop-grain")
    out["crop-grain"] = atlas([
        stalks(rng, palette, 60, 0.92, lambda r: tone(meadow, r.uniform(0.35, 0.7), r), lambda r: tone(meadow, r.uniform(0.55, 0.85), r), 0.13, 0.0),
        stalks(rng, palette, 60, 0.92, lambda r: tone(autumn, r.uniform(0.6, 0.85), r), lambda r: tone(autumn, r.uniform(0.7, 0.98), r), 0.14, 0.035),
        stalks(rng, palette, 70, 0.3, lambda r: tone(autumn, r.uniform(0.55, 0.9), r), None, 0, 0.0, width=0.014),
        stalks(rng, palette, 34, 0.45, lambda r: tone(meadow, r.uniform(0.45, 0.85), r), None, 0, 0.0, width=0.016, spread=0.8),
    ])
    rng = random.Random("crop-roots")
    out["crop-roots"] = atlas([
        leaves(rng, palette, 5, 0.55, lambda r: tone(meadow, r.uniform(0.45, 0.8), r), lambda r: tone(meadow, 0.7, r), broad=0.06),
        leaves(rng, palette, 8, 0.95, lambda r: tone(foliage, r.uniform(0.35, 0.8), r), lambda r: tone(sage, 0.75, r), broad=0.08),
        leaves(rng, palette, 7, 0.75, lambda r: mix(tone(foliage, 0.6, r), tone(autumn, 0.85, r), r.uniform(0.3, 0.7)), lambda r: tone(autumn, 0.6, r), broad=0.08),
        weeds(rng, palette, False),
    ])
    rng = random.Random("crop-hay")
    out["crop-hay"] = atlas([
        stalks(rng, palette, 50, 0.95, lambda r: tone(meadow, r.uniform(0.3, 0.75), r), lambda r: tone(sage, r.uniform(0.6, 0.9), r), 0.06, 0.012, width=0.01),
        stalks(rng, palette, 50, 0.9, lambda r: mix(tone(meadow, 0.7, r), tone(autumn, 0.85, r), r.uniform(0.4, 0.8)), lambda r: tone(autumn, r.uniform(0.6, 0.9), r), 0.06, 0.02, width=0.01),
        weeds(rng, palette, True),
        cut_hay(rng, palette),
    ])
    return out


def main():
    parser = argparse.ArgumentParser(description=__doc__.split("\n")[0])
    parser.add_argument("--sheet", help="also write a contact sheet of every atlas, side by side on a field-earth ground")
    args = parser.parse_args()
    atlases = build()
    OUTPUT.mkdir(parents=True, exist_ok=True)
    for name, image in atlases.items():
        image.save(OUTPUT / f"{name}-leaves.png")
        print(f"make-crop-atlas {name}-leaves.png")
    if args.sheet:
        sheet = Image.new("RGBA", (CELL * 2 * len(atlases), CELL * 2), (107, 74, 50, 255))
        for k, image in enumerate(atlases.values()):
            sheet.alpha_composite(image, (k * CELL * 2, 0))
        sheet.save(args.sheet)


if __name__ == "__main__":
    main()
