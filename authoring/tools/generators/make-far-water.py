"""Make the far field's water and ice layers (#11455): flat colour maps the far ground's layer materials blend in.

The far field (src/CraftSurvive.Game/Modules/Terrain/FarField.cs) draws water and ice as layers of its ground's
terrain layer materials, weighted per vertex by how deep the water stands there. The shore is then the pixel contour
where the bank crosses the water, not the edge of whole eight-metre triangles. Each map is one flat colour. The water's
is the one the far water was drawn in as a plain material (#9877), matched by eye to the near water surfaces seen at the
far field's edge (their depth colour and sky), so the hand-over reads as one water. The ice's is the matte ice's
(IceLook.MatteColour): a layer is as rough as the ground, so the glossy far ice's darker colour would read as water.
Deterministic: run again to reproduce the checked-in images.

    python3 authoring/tools/generators/make-far-water.py
"""
import hashlib
import json
from pathlib import Path

from PIL import Image

ROOT = Path(__file__).resolve().parents[3]
FOLDER = ROOT / "content/game/textures/terrain-studies"
SIZE = 16
# The water's colour in sRGB bytes, as the map is read (FarShore.WaterSrgb, which the near water fades into, #11467); the
# ice's in linear light, as IceLook.MatteColour is written.
WATER_SRGB = (0x3B, 0x66, 0x83)
ICE_LINEAR = (0.62, 0.72, 0.8)
# A flat map has nothing to tile or project; these only keep the manifest's shape.
METRES_PER_TILE, TRIPLANAR_SHARPNESS = 12, 4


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
    entries = [write("far-water", WATER_SRGB), write("far-ice", tuple(srgb(c) for c in ICE_LINEAR))]
    manifest_path = FOLDER / "materials.json"
    manifest = json.loads(manifest_path.read_text())
    names = {entry["id"] for entry in entries}
    manifest = [entry for entry in manifest if entry["id"] not in names] + entries
    manifest.sort(key=lambda entry: entry["id"])
    manifest_path.write_text(json.dumps(manifest, indent=2) + "\n")
    for entry in entries:
        print(f"make-far-water {entry['id']}.png: {SIZE}x{SIZE} sha256 {entry['sha256']}")


if __name__ == "__main__":
    main()
