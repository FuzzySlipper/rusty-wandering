"""The generated buildings' textures (#11468): each chosen Z-Image swatch made to tile and, where the palette tints it,
made neutral, then written to content/game/towns/kit/textures/<name>.png for palette.json to name.

python3 authoring/tools/towns/textures.py          # every swatch (needs the asset store's swatches)
python3 authoring/tools/towns/textures.py --moss   # just the moss the wear overlays use (#11486), drawn from noise

The swatches, their prompts and graphs are in authoring/assets/towns/buildings/textures/ (the asset store; prompts in git).
A swatch drawn with the seamless-tiling graph already tiles; the others are rolled by half and their seam band crossfaded
with the unrolled image. A tinted texture is pulled toward grey and lifted to one brightness, so its tint names its colour.
"""

from __future__ import annotations

import sys
from pathlib import Path

import numpy as np
from PIL import Image

ROOT = Path(__file__).resolve().parents[3]
SOURCE = ROOT / "authoring/assets/towns/buildings/textures"
TARGET = ROOT / "content/game/towns/kit/textures"
SIZE = 1024
BAND = 72  # pixels either side of a seam crossfaded

# name: (swatch, already seamless, neutral brightness or None to keep its own colour)
CHOSEN = {
    "limewash": ("limewash-1", True, 0.9),
    "fieldstone": ("fieldstone-2", False, None),
    "shakes": ("shakes-1", False, 0.62),
    "tile": ("tile-2", False, None),
    "thatch": ("thatch-1", False, None),
    "planks": ("planks-1", False, 0.72),
}


def seamless(image):
    """Rolls the seams into the middle and crossfades a band either side of them with the unrolled image."""
    h, w = image.shape[:2]
    rolled = np.roll(image, (h // 2, w // 2), axis=(0, 1))
    ys, xs = np.abs(np.arange(h) - h / 2)[:, None], np.abs(np.arange(w) - w / 2)[None, :]
    weight = np.clip(1 - np.minimum(ys, xs) / BAND, 0, 1)  # 1 on the seam cross, 0 a band away
    weight = weight * weight * (3 - 2 * weight)
    return rolled * (1 - weight[..., None]) + image * weight[..., None]


def neutral(image, brightness):
    """Mostly grey, at one mean brightness (sRGB), keeping its value pattern."""
    grey = image.mean(axis=2, keepdims=True)
    mixed = grey + (image - grey) * 0.25
    return np.clip(mixed * (brightness / mixed.mean()), 0, 1)


MOSS_SIZE, MOSS_SEED, MOSS_BRIGHTNESS = 512, 11486, 0.62


def tiling_noise(rng, size, cells):
    """Value noise that tiles: a random grid of `cells` a side, wrapped and smoothly interpolated up to `size`."""
    grid = rng.random((cells, cells))
    t = np.arange(size) * cells / size
    i = t.astype(int)
    f = t - i
    f = f * f * (3 - 2 * f)
    rows = grid[i % cells] * (1 - f)[:, None] + grid[(i + 1) % cells] * f[:, None]
    return rows[:, i % cells] * (1 - f)[None, :] + rows[:, (i + 1) % cells] * f[None, :]


def moss():
    """The wear overlays' moss and weeds (#11486): clumped, mottled noise that tiles, made neutral so its tint is its
    colour. Drawn, not photographed, so it needs no swatch; at 1.2 m a tile it is about 430 texels a metre."""
    rng = np.random.default_rng(MOSS_SEED)
    value = sum(tiling_noise(rng, MOSS_SIZE, cells) * weight for cells, weight in ((8, 0.4), (32, 0.3), (128, 0.3)))
    value = (value - value.min()) / (value.max() - value.min())
    clumps = np.clip((tiling_noise(rng, MOSS_SIZE, 64) - 0.35) * 3, 0, 1)
    shade = 0.55 + 0.45 * value * (0.6 + 0.4 * clumps)
    image = np.repeat(shade[..., None], 3, axis=2)
    image = np.clip(image * (MOSS_BRIGHTNESS / image.mean()), 0, 1)
    rgba = np.concatenate([image, np.ones(image.shape[:2] + (1,))], axis=2)
    TARGET.mkdir(parents=True, exist_ok=True)
    Image.fromarray((rgba * 255 + 0.5).astype(np.uint8), "RGBA").save(TARGET / "moss.png")
    print("TEXTURE moss from noise")


def main():
    if "--moss" in sys.argv:
        moss()
        return
    TARGET.mkdir(parents=True, exist_ok=True)
    for name, (swatch, tiles, brightness) in CHOSEN.items():
        image = np.asarray(Image.open(SOURCE / f"{swatch}.png").convert("RGB").resize((SIZE, SIZE), Image.LANCZOS), dtype=np.float64) / 255
        if not tiles:
            image = seamless(image)
        if brightness is not None:
            image = neutral(image, brightness)
        rgba = np.concatenate([image, np.ones(image.shape[:2] + (1,))], axis=2)
        Image.fromarray((rgba * 255 + 0.5).astype(np.uint8), "RGBA").save(TARGET / f"{name}.png")
        print("TEXTURE", name, "from", swatch)
    moss()


if __name__ == "__main__":
    main()
