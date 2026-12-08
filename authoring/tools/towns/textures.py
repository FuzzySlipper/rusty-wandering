"""The generated buildings' textures (#11468): each chosen Z-Image swatch made to tile and, where the palette tints it,
made neutral, then written to content/game/towns/kit/textures/<name>.png for palette.json to name.

python3 authoring/tools/towns/textures.py

The swatches, their prompts and graphs are in authoring/assets/towns/buildings/textures/ (the asset store; prompts in git).
A swatch drawn with the seamless-tiling graph already tiles; the others are rolled by half and their seam band crossfaded
with the unrolled image. A tinted texture is pulled toward grey and lifted to one brightness, so its tint names its colour.
"""

from __future__ import annotations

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


def main():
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


if __name__ == "__main__":
    main()
