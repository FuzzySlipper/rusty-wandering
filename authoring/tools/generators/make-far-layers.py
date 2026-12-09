"""Make the far field's own ground layers: ice (#11455) and ripe crops (#11498).

The far field (src/CraftSurvive.Game/Modules/Terrain/FarField.cs) draws its ground as one terrain layer material, one layer per
ground (FarPalette in FarGround.cs). Two of its layers have no walking ground of their own, so they are made here:

- far-ice: frozen water, a layer weighted per vertex by how far the ice reaches, so its shore is the pixel contour where the
  bank crosses it rather than the edge of whole eight-metre triangles. Liquid water is the heightfield's water channel
  (#11496), drawn with the near water's look, and has no map. The ice's colour is the matte ice's (IceLook.MatteColour): a
  layer is as rough as the ground, so the glossy ice's darker colour would read as water.
- far-ripe: ripe and cut crops from afar (#11428's outfield patchwork), where the crop sprites are not drawn. It is the
  meadow's map (sage-ground) recoloured, in linear light, to the mean of the ripe and cut crops' own atlas cells (the flora
  catalog's grain-ripe, grain-stubble, hay-ripe and hay-cut), so a ripe field reads from afar as its crops do near.

Deterministic: run again to reproduce the checked-in images.

    python3 authoring/tools/generators/make-far-layers.py
"""
import hashlib
import json
from pathlib import Path

from PIL import Image

ROOT = Path(__file__).resolve().parents[3]
FOLDER = ROOT / "content/game/textures/terrain-studies"
CATALOG = ROOT / "content/game/flora/catalog.json"
ATLASES = ROOT / "content/game/textures/trees"
ICE_SIZE = 16
# The ice's colour in linear light, as IceLook.MatteColour is written.
ICE_LINEAR = (0.62, 0.72, 0.8)
# A flat map has nothing to tile or project; these only keep the manifest's shape.
ICE_METRES_PER_TILE, TRIPLANAR_SHARPNESS = 12, 4
# The ripe crops' map takes the meadow's pattern and tiling.
RIPE_SOURCE = "sage-ground"
RIPE_SPECIES = ["grain-ripe", "grain-stubble", "hay-ripe", "hay-cut"]
# A crop atlas is two cells by two (FloraCatalog's clump cells, 0 to 3, left to right then down); a texel counts where it is opaque.
ATLAS_CELLS, OPAQUE = 2, 128
# The far water's map, retired with #11496: dropped from the manifest if it is still there.
RETIRED = {"far-water"}


def linear(byte):
    value = byte / 255
    return value / 12.92 if value <= 0.04045 else ((value + 0.055) / 1.055) ** 2.4


def srgb(value):
    """One linear channel (0 to 1) as an sRGB byte."""
    value = value * 12.92 if value <= 0.0031308 else 1.055 * (value ** (1 / 2.4)) - 0.055
    return round(max(0.0, min(1.0, value)) * 255)


def mean_linear(pixels):
    pixels = list(pixels)
    return tuple(sum(linear(p[k]) for p in pixels) / len(pixels) for k in range(3))


def entry(name, image, metres_per_tile):
    target = FOLDER / f"{name}.png"
    image.save(target, optimize=True)
    digest = hashlib.sha256(target.read_bytes()).hexdigest()
    width, height = image.size
    return {"id": name, "width": width, "height": height, "sha256": digest,
            "metresPerTile": metres_per_tile, "triplanarSharpness": TRIPLANAR_SHARPNESS}


def ripe_colour():
    """The ripe and cut crops' mean colour in linear light, over the opaque texels of each species' atlas cells."""
    species = json.loads(CATALOG.read_text())["species"]
    texels = []
    for name in RIPE_SPECIES:
        atlas = Image.open(ATLASES / f"{species[name]['leaves']}-leaves.png").convert("RGBA")
        width, height = atlas.size
        cell_width, cell_height = width // ATLAS_CELLS, height // ATLAS_CELLS
        for cell in species[name]["clump"]["cells"]:
            x, y = (cell % ATLAS_CELLS) * cell_width, (cell // ATLAS_CELLS) * cell_height
            texels += [p for p in atlas.crop((x, y, x + cell_width, y + cell_height)).get_flattened_data() if p[3] >= OPAQUE]
    return mean_linear(texels)


def main():
    manifest_path = FOLDER / "materials.json"
    manifest = json.loads(manifest_path.read_text())
    by_id = {item["id"]: item for item in manifest}

    ice = Image.new("RGBA", (ICE_SIZE, ICE_SIZE), tuple(srgb(c) for c in ICE_LINEAR) + (255,))
    source = Image.open(FOLDER / f"{RIPE_SOURCE}.png").convert("RGB")
    source_mean, target = mean_linear(source.get_flattened_data()), ripe_colour()
    scale = [t / s for t, s in zip(target, source_mean)]
    ripe = Image.new("RGBA", source.size)
    ripe.putdata([tuple(srgb(linear(p[k]) * scale[k]) for k in range(3)) + (255,) for p in source.get_flattened_data()])

    entries = [entry("far-ice", ice, ICE_METRES_PER_TILE), entry("far-ripe", ripe, by_id[RIPE_SOURCE]["metresPerTile"])]
    names = {item["id"] for item in entries} | RETIRED
    manifest = [item for item in manifest if item["id"] not in names] + entries
    manifest.sort(key=lambda item: item["id"])
    manifest_path.write_text(json.dumps(manifest, indent=2) + "\n")
    print("make-far-layers ripe colour (sRGB): " + ", ".join(str(srgb(c)) for c in target))
    for item in entries:
        print(f"make-far-layers {item['id']}.png: {item['width']}x{item['height']} sha256 {item['sha256']}")


if __name__ == "__main__":
    main()
