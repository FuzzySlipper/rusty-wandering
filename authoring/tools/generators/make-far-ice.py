"""Make the far field's ice layer (#11455): the flat colour map the far ground's layer materials blend in for ice.

The far field (src/CraftSurvive.Game/Modules/Terrain/FarField.cs) draws frozen water as a layer of its ground's terrain
layer materials, weighted per vertex by how far the ice reaches, so its shore is the pixel contour where the bank crosses
it rather than the edge of whole eight-metre triangles. Liquid water is the heightfield's water channel (#11496), drawn
with the near water's look, and has no map. The ice's colour is the matte ice's (IceLook.MatteColour): a layer is as
rough as the ground, so the glossy ice's darker colour would read as water. Deterministic: run again to reproduce the
checked-in image.

    python3 authoring/tools/generators/make-far-ice.py
"""
import hashlib
import json
from pathlib import Path

from PIL import Image

ROOT = Path(__file__).resolve().parents[3]
FOLDER = ROOT / "content/game/textures/terrain-studies"
SIZE = 16
# The ice's colour in linear light, as IceLook.MatteColour is written.
ICE_LINEAR = (0.62, 0.72, 0.8)
# A flat map has nothing to tile or project; these only keep the manifest's shape.
METRES_PER_TILE, TRIPLANAR_SHARPNESS = 12, 4
# The far water's map, retired with #11496: dropped from the manifest if it is still there.
RETIRED = {"far-water"}


def srgb(linear):
    """One linear channel (0 to 1) as an sRGB byte."""
    value = linear * 12.92 if linear <= 0.0031308 else 1.055 * (linear ** (1 / 2.4)) - 0.055
    return round(max(0.0, min(1.0, value)) * 255)


def write(name, colour):
    target = FOLDER / f"{name}.png"
    Image.new("RGBA", (SIZE, SIZE), colour + (255,)).save(target, optimize=True)
    digest = hashlib.sha256(target.read_bytes()).hexdigest()
    return {"id": name, "width": SIZE, "height": SIZE, "sha256": digest,
            "metresPerTile": METRES_PER_TILE, "triplanarSharpness": TRIPLANAR_SHARPNESS}


def main():
    entries = [write("far-ice", tuple(srgb(c) for c in ICE_LINEAR))]
    manifest_path = FOLDER / "materials.json"
    manifest = json.loads(manifest_path.read_text())
    names = {entry["id"] for entry in entries} | RETIRED
    manifest = [entry for entry in manifest if entry["id"] not in names] + entries
    manifest.sort(key=lambda entry: entry["id"])
    manifest_path.write_text(json.dumps(manifest, indent=2) + "\n")
    for entry in entries:
        print(f"make-far-ice {entry['id']}.png: {SIZE}x{SIZE} sha256 {entry['sha256']}")


if __name__ == "__main__":
    main()
