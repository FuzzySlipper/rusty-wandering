"""Paint the shop goods sheet (#11406): pixel-art goods for the shelves and rails of the town's counter shops.

python3 authoring/tools/towns/goods.py

Writes `content/game/towns/kit/textures/goods.png` (RGBA, alpha cut out round each item) and `goods.json` beside this
script: each strip's rectangle on the sheet and its size in metres. A strip is a shelf's run of goods standing on its
bottom edge, or a rail's run hanging from its top edge. The fittings (fittings.py) stand each strip as a cutout card in front
of its shelf's back with two darker slices behind it for a thickness edge, rusty-dagger's faked depth (#10847). Everything
is drawn from fixed seeds, so the sheet repeats exactly.
"""

from __future__ import annotations

import json
import random
from pathlib import Path

from PIL import Image, ImageDraw

HERE = Path(__file__).resolve().parent
ROOT = HERE.parents[2]
SHEET = ROOT / "content/game/towns/kit/textures/goods.png"
MANIFEST = HERE / "goods.json"

TEXELS_PER_METRE = 64
SHEET_SIZE = 512
STRIP_WIDTH = 128  # 2 m
SHELF_HEIGHT = 24  # 0.375 m
RAIL_HEIGHT = 44  # 0.69 m
GAP = 1
OUTLINE = (34, 26, 22, 255)

# Each colour as (light, mid, dark).
CLAY = ((196, 136, 92), (160, 102, 66), (112, 70, 46))
GLAZE = ((126, 150, 128), (92, 116, 98), (62, 80, 68))
STONEWARE = ((214, 200, 168), (178, 162, 130), (128, 114, 90))
BLUE = ((120, 146, 170), (84, 108, 136), (58, 74, 96))
SACKING = ((206, 182, 134), (172, 146, 100), (124, 102, 68))
BREAD = ((222, 170, 98), (186, 128, 64), (132, 86, 42))
CHEESE = ((238, 204, 112), (214, 170, 72), (160, 120, 44))
WAX = ((200, 70, 56), (160, 48, 40), (110, 32, 28))
PAPER = ((216, 204, 170), (184, 170, 134), (136, 122, 92))
GLASS = ((150, 178, 120), (108, 138, 86), (72, 96, 58))
AMBER = ((214, 160, 72), (176, 118, 44), (120, 78, 28))
ROPE = ((196, 176, 128), (160, 140, 96), (112, 96, 62))
LINEN = ((232, 226, 208), (204, 196, 174), (156, 148, 128))
IRON = ((104, 108, 106), (72, 76, 76), (46, 50, 50))
WICKER = ((196, 150, 86), (158, 114, 60), (110, 78, 40))
TALLOW = ((238, 228, 196), (214, 202, 164), (168, 156, 118))
TIMBER = ((156, 114, 72), (120, 86, 52), (84, 58, 34))
MEAT = ((206, 96, 86), (170, 64, 58), (118, 40, 38))
FAT = ((240, 222, 196), (220, 196, 164), (176, 150, 120))
HAM = ((184, 104, 72), (150, 76, 50), (104, 50, 34))
SAUSAGE = ((178, 88, 64), (142, 62, 46), (98, 40, 30))
HERB = ((132, 156, 84), (98, 122, 60), (66, 86, 40))
FISH = ((190, 200, 196), (150, 162, 160), (100, 112, 112))
CLOTHS = [
    ((176, 84, 70), (140, 60, 50), (98, 40, 34)),
    ((88, 126, 120), (64, 98, 94), (44, 68, 66)),
    ((206, 182, 120), (172, 148, 90), (124, 104, 60)),
    ((120, 110, 150), (92, 82, 120), (64, 56, 86)),
    ((150, 150, 96), (118, 118, 70), (84, 84, 48)),
]


class Sprite:
    """A small item drawn on its own canvas, outlined, then stood or hung in a strip."""

    def __init__(self, width: int, height: int):
        self.image = Image.new("RGBA", (width, height), (0, 0, 0, 0))
        self.draw = ImageDraw.Draw(self.image)

    def fill(self, box, colour):
        self.draw.rectangle(box, fill=colour + (255,))

    def ellipse(self, box, colour):
        self.draw.ellipse(box, fill=colour + (255,))

    def pixel(self, x, y, colour):
        if 0 <= x < self.image.width and 0 <= y < self.image.height:
            self.image.putpixel((x, y), colour + (255,))

    def outlined(self) -> Image.Image:
        """The sprite with a one-texel dark outline round its filled pixels, the pixel-art edge."""
        width, height = self.image.width + 2, self.image.height + 2
        out = Image.new("RGBA", (width, height), (0, 0, 0, 0))
        alpha = self.image.getchannel("A")
        for y in range(height):
            for x in range(width):
                if any(
                    0 <= x - 1 + dx < self.image.width and 0 <= y - 1 + dy < self.image.height and alpha.getpixel((x - 1 + dx, y - 1 + dy)) > 0
                    for dx in (-1, 0, 1)
                    for dy in (-1, 0, 1)
                ):
                    out.putpixel((x, y), OUTLINE)
        out.alpha_composite(self.image, (1, 1))
        return out


def shaded_column(sprite: Sprite, x0, y0, x1, y1, tone):
    """A rounded vessel's body: lit on the left third, shadowed on the right."""
    light, mid, dark = tone
    width = x1 - x0 + 1
    for x in range(x0, x1 + 1):
        t = (x - x0) / max(1, width - 1)
        colour = light if t < 0.3 else (mid if t < 0.75 else dark)
        sprite.fill((x, y0, x, y1), colour)


def jar(rng, tone=None):
    tone = tone or rng.choice([CLAY, GLAZE, STONEWARE, BLUE])
    w, h = rng.randint(7, 10), rng.randint(9, 13)
    s = Sprite(w, h)
    shaded_column(s, 0, 2, w - 1, h - 1, tone)
    s.fill((1, 0, w - 2, 2), PAPER[1] if rng.random() < 0.5 else tone[2])
    s.fill((1, 2, w - 2, 2), ROPE[2])
    s.pixel(1, 4, (255, 246, 220))
    return s


def crock(rng):
    tone = rng.choice([STONEWARE, GLAZE, CLAY])
    w, h = rng.randint(10, 13), rng.randint(8, 10)
    s = Sprite(w, h)
    s.ellipse((0, 1, w - 1, h - 1), tone[1])
    shaded_column(s, 1, 2, w - 2, h - 2, tone)
    s.fill((2, 0, w - 3, 1), tone[2])
    s.pixel(2, 3, (255, 246, 220))
    return s


def bottle(rng):
    tone = rng.choice([GLASS, AMBER, GLASS, BLUE])
    w, h = rng.randint(5, 6), rng.randint(13, 16)
    s = Sprite(w, h)
    shaded_column(s, 0, 5, w - 1, h - 1, tone)
    s.fill((w // 2 - 1, 0, w // 2, 5), tone[1])
    s.fill((w // 2 - 1, 0, w // 2, 0), WAX[1])
    s.pixel(1, 7, (236, 244, 226))
    return s


def sack(rng):
    tone = SACKING
    w, h = rng.randint(11, 15), rng.randint(12, 16)
    s = Sprite(w, h)
    s.ellipse((0, 3, w - 1, h - 1), tone[1])
    shaded_column(s, 1, 4, w - 2, h - 2, tone)
    s.fill((w // 2 - 2, 0, w // 2 + 1, 3), tone[1])
    s.fill((w // 2 - 2, 3, w // 2 + 1, 3), ROPE[2])
    if rng.random() < 0.5:
        s.fill((w // 2 - 1, 7, w // 2 + 1, 9), rng.choice([WAX, BLUE, GLAZE])[1])
    return s


def loaf(rng):
    w, h = rng.randint(10, 13), rng.randint(6, 8)
    s = Sprite(w, h)
    s.ellipse((0, 0, w - 1, h * 2), BREAD[1])
    s.fill((0, h - 1, w - 1, h - 1), BREAD[2])
    for x in range(2, w - 2, 3):
        s.pixel(x, 2, BREAD[0])
        s.pixel(x + 1, 1, BREAD[0])
    return s


def cheese(rng):
    w, h = rng.randint(12, 15), rng.randint(6, 8)
    s = Sprite(w, h)
    s.fill((0, 2, w - 1, h - 1), CHEESE[1])
    s.ellipse((0, 0, w - 1, 4), CHEESE[0])
    s.fill((w - 3, 2, w - 1, h - 1), CHEESE[2])
    if rng.random() < 0.5:
        s.fill((0, h - 2, w - 1, h - 1), WAX[1])
    return s


def parcel(rng):
    w, h = rng.randint(9, 12), rng.randint(6, 8)
    s = Sprite(w, h)
    s.fill((0, 0, w - 1, h - 1), PAPER[1])
    s.fill((0, 0, w - 1, 0), PAPER[0])
    s.fill((w - 2, 0, w - 1, h - 1), PAPER[2])
    s.fill((w // 2, 0, w // 2, h - 1), ROPE[2])
    s.fill((0, h // 2, w - 1, h // 2), ROPE[2])
    return s


def cloth_stack(rng):
    w = rng.randint(12, 16)
    layers = rng.randint(3, 5)
    s = Sprite(w, layers * 3)
    for i in range(layers):
        tone = rng.choice(CLOTHS)
        y = i * 3
        s.fill((0, y, w - 1, y + 2), tone[1])
        s.fill((0, y, w - 1, y), tone[0])
        s.fill((w - 2, y, w - 1, y + 2), tone[2])
    return s


def bolt(rng):
    tone = rng.choice(CLOTHS)
    w, h = rng.randint(6, 8), rng.randint(15, 19)
    s = Sprite(w, h)
    shaded_column(s, 0, 0, w - 1, h - 1, tone)
    for y in range(2, h, 4):
        s.fill((0, y, w - 1, y), tone[2])
    return s


def coil(rng):
    w = rng.randint(11, 14)
    s = Sprite(w, w - 2)
    s.ellipse((0, 0, w - 1, w - 3), ROPE[1])
    s.ellipse((2, 2, w - 3, w - 5), ROPE[2])
    s.ellipse((4, 3, w - 5, w - 6), ROPE[1])
    for x in range(1, w - 1, 3):
        s.pixel(x, 1, ROPE[0])
    # The coil's eye shows the shelf's back through it.
    s.draw.rectangle((w // 2 - 1, (w - 2) // 2 - 1, w // 2, (w - 2) // 2), fill=(0, 0, 0, 0))
    return s


def candles(rng):
    count = rng.randint(4, 6)
    s = Sprite(count * 2 + 1, 13)
    for i in range(count):
        x = 1 + i * 2
        top = rng.randint(1, 3)
        s.fill((x, top, x, 12), TALLOW[1 if i % 2 else 0])
        s.pixel(x, top - 1, IRON[2])
    s.fill((0, 8, count * 2, 8), ROPE[2])
    return s


def roll(rng):
    w, h = rng.randint(6, 8), rng.randint(6, 8)
    s = Sprite(w, h)
    shaded_column(s, 0, 0, w - 1, h - 1, LINEN)
    s.fill((0, h // 2, w - 1, h // 2), LINEN[2])
    return s


def pot(rng):
    w, h = rng.randint(11, 14), rng.randint(7, 9)
    s = Sprite(w + 4, h)
    s.ellipse((2, -h // 2, w + 1, h - 1), IRON[1])
    s.fill((2, 0, w + 1, 1), IRON[0])
    s.fill((0, 1, 2, 2), IRON[2])
    s.fill((w + 1, 1, w + 3, 2), IRON[2])
    return s


def basket(rng):
    w, h = rng.randint(12, 16), rng.randint(7, 9)
    s = Sprite(w, h)
    s.fill((0, 1, w - 1, h - 1), WICKER[1])
    for y in range(2, h, 2):
        for x in range(y % 4 // 2, w, 2):
            s.pixel(x, y, WICKER[2])
    s.fill((0, 1, w - 1, 1), WICKER[0])
    if rng.random() < 0.6:
        fill = rng.choice([BREAD, HERB, CHEESE, FISH])
        for x in range(2, w - 2, 3):
            s.pixel(x, 0, fill[1])
            s.pixel(x + 1, 0, fill[0])
    return s


def torches(rng):
    count = rng.randint(3, 5)
    s = Sprite(count * 3, 17)
    for i in range(count):
        x = i * 3
        s.fill((x, 4, x + 1, 16), TIMBER[1 if i % 2 else 0])
        s.fill((x, 0, x + 1, 4), (58, 44, 36))
        s.pixel(x, 1, (96, 74, 50))
    return s


def lantern(rng):
    s = Sprite(7, 12)
    s.fill((0, 2, 6, 11), IRON[1])
    s.fill((1, 4, 5, 10), (226, 196, 128))
    s.fill((3, 4, 3, 10), IRON[1])
    s.fill((2, 0, 4, 1), IRON[2])
    return s


def mug(rng):
    tone = rng.choice([STONEWARE, CLAY, TIMBER])
    s = Sprite(8, 8)
    shaded_column(s, 0, 0, 5, 7, tone)
    s.fill((6, 2, 7, 2), tone[2])
    s.fill((7, 2, 7, 5), tone[2])
    s.fill((6, 5, 7, 5), tone[2])
    return s


def plate(rng):
    tone = rng.choice([STONEWARE, BLUE, CLAY])
    s = Sprite(12, 12)
    s.ellipse((0, 0, 11, 11), tone[1])
    s.ellipse((2, 2, 9, 9), tone[0])
    return s


def ham(rng):
    w, h = rng.randint(11, 14), rng.randint(18, 24)
    s = Sprite(w, h + 6)
    s.fill((w // 2, 0, w // 2, 6), ROPE[2])
    s.ellipse((0, 5, w - 1, h + 5), HAM[1])
    shaded_column(s, 2, 8, w - 3, h + 1, HAM)
    s.fill((w // 2 - 2, 5, w // 2 + 1, 8), FAT[1])
    return s


def side(rng):
    w, h = rng.randint(9, 12), rng.randint(24, 30)
    s = Sprite(w, h + 4)
    s.fill((w // 2 - 1, 0, w // 2, 4), IRON[2])
    s.fill((0, 4, w - 1, h + 3), MEAT[1])
    shaded_column(s, 0, 4, w - 1, h + 3, MEAT)
    for y in range(8, h, 5):
        s.fill((1, y, w - 2, y), FAT[1])
    s.fill((0, 4, 1, h + 3), FAT[0])
    return s


def links(rng):
    count = rng.randint(5, 8)
    s = Sprite(5, count * 4 + 3)
    s.fill((2, 0, 2, 3), ROPE[2])
    for i in range(count):
        s.ellipse((0, 3 + i * 4, 4, 7 + i * 4), SAUSAGE[1 if i % 2 else 0])
    return s


def herbs(rng):
    w, h = rng.randint(8, 11), rng.randint(14, 18)
    s = Sprite(w, h + 3)
    s.fill((w // 2, 0, w // 2, 4), ROPE[2])
    s.draw.polygon([(w // 2 - 1, 3), (w // 2 + 1, 3), (w - 1, h + 2), (0, h + 2)], fill=HERB[1] + (255,))
    for y in range(6, h, 3):
        s.pixel(rng.randint(1, w - 2), y, HERB[0])
        s.pixel(rng.randint(1, w - 2), y + 1, HERB[2])
    return s


def fish(rng):
    w, h = rng.randint(6, 8), rng.randint(18, 22)
    s = Sprite(w, h + 3)
    s.fill((w // 2, 0, w // 2, 3), ROPE[2])
    s.ellipse((0, 3, w - 1, h - 2), FISH[1])
    shaded_column(s, 1, 5, w - 2, h - 4, FISH)
    s.draw.polygon([(w // 2, h - 3), (w - 1, h + 2), (0, h + 2)], fill=FISH[2] + (255,))
    s.pixel(w // 2, 6, OUTLINE[:3])
    return s


def strip(rng, makers, height, hang=False, weights=None) -> Image.Image:
    """A 2 m run of goods: items side by side, each stood on the strip's bottom or hung from its top."""
    out = Image.new("RGBA", (STRIP_WIDTH, height), (0, 0, 0, 0))
    x = rng.randint(1, 4)
    while True:
        maker = rng.choices(makers, weights=weights)[0]
        item = maker(rng).outlined()
        if item.height > height:
            item = item.crop((0, 0, item.width, height)) if hang else item.crop((0, item.height - height, item.width, item.height))
        if x + item.width > STRIP_WIDTH - 1:
            break
        out.alpha_composite(item, (x, 0 if hang else height - item.height))
        # Goods stand close together, now and then a gap where something sold.
        x += item.width + (GAP if rng.random() < 0.88 else rng.randint(3, 6))
    return out


# Each strip's goods, by name: the shelf runs and the rails, drawn from their own seeds.
STRIPS = {
    "pantry-jars": (SHELF_HEIGHT, False, [jar, crock, bottle, jar]),
    "pantry-dry": (SHELF_HEIGHT, False, [sack, parcel, cheese, loaf]),
    "pantry-bread": (SHELF_HEIGHT, False, [loaf, cheese, basket, parcel]),
    "pantry-oil": (SHELF_HEIGHT, False, [bottle, crock, jar]),
    "dry-goods-cloth": (SHELF_HEIGHT, False, [cloth_stack, bolt, roll]),
    "dry-goods-wares": (SHELF_HEIGHT, False, [coil, candles, lantern, pot, roll]),
    "dry-goods-baskets": (SHELF_HEIGHT, False, [basket, torches, coil, candles]),
    "butcher-crocks": (SHELF_HEIGHT, False, [crock, jar, parcel]),
    "inn-cups": (SHELF_HEIGHT, False, [mug, plate, bottle, mug]),
    "inn-crocks": (SHELF_HEIGHT, False, [crock, jar, bottle, plate]),
    "rail-butcher": (RAIL_HEIGHT, True, [ham, side, links, side]),
    "rail-pantry": (RAIL_HEIGHT, True, [herbs, links, fish, herbs]),
    "rail-wares": (RAIL_HEIGHT, True, [lantern, coil, herbs, bolt]),
}


def main():
    sheet = Image.new("RGBA", (SHEET_SIZE, SHEET_SIZE), (0, 0, 0, 0))
    manifest = {
        "about": "Strips on content/game/towns/kit/textures/goods.png (#11406), written by goods.py: each strip's rectangle "
        "[x, y, width, height] in texels (y down) and its size in metres. A shelf strip stands on its bottom edge, a rail strip hangs from its top.",
        "texelsPerMetre": TEXELS_PER_METRE,
        "sheet": SHEET_SIZE,
        "strips": {},
    }
    columns = SHEET_SIZE // STRIP_WIDTH
    x = y = row_height = 0
    for index, (name, (height, hang, makers)) in enumerate(STRIPS.items()):
        if x // STRIP_WIDTH >= columns:
            x, y, row_height = 0, y + row_height + GAP, 0
        image = strip(random.Random(11406 * 100 + index), makers, height, hang)
        sheet.alpha_composite(image, (x, y))
        manifest["strips"][name] = {
            "rect": [x, y, STRIP_WIDTH, height],
            "metres": [STRIP_WIDTH / TEXELS_PER_METRE, height / TEXELS_PER_METRE],
            "hangs": hang,
        }
        row_height = max(row_height, height)
        x += STRIP_WIDTH
    SHEET.parent.mkdir(parents=True, exist_ok=True)
    sheet.save(SHEET)
    MANIFEST.write_text(json.dumps(manifest, indent=1) + "\n")
    print("GOODS", len(STRIPS), "strips ->", SHEET.relative_to(ROOT))


if __name__ == "__main__":
    main()
