#!/usr/bin/env python3
"""Turns a town kit piece (content/game/towns/kit/*.glb, as authoring/tools/towns/export_kit.py writes it: Y up, metres, one
textured material per primitive) into a prop mesh (content/game/models/<folder>/<name>.prop-mesh.json), so it can be drawn as
vegetation copies, which take only static mesh appearances (#11428: the farmland's wattle fences along field edges).

Every primitive becomes one "solid" part with its UVs and white, windless vertex colours; the piece's first texture is the
prop's "solid" texture. --centre moves the piece's footprint centre (x and z) to the origin, so a copy stands on its point.

    python3 authoring/tools/generators/kit-to-prop-mesh.py wattle-fence --folder farm --centre
"""

from __future__ import annotations

import argparse
import json
import struct
from pathlib import Path

ROOT = Path(__file__).resolve().parents[3]
GAME = ROOT / "content" / "game"
KIT = GAME / "towns" / "kit"
COMPONENTS = {"SCALAR": 1, "VEC2": 2, "VEC3": 3, "VEC4": 4}
FORMATS = {5126: "f", 5125: "I", 5123: "H", 5121: "B"}


def read_glb(path: Path):
    data = path.read_bytes()
    length = struct.unpack_from("<I", data, 12)[0]
    document = json.loads(data[20:20 + length])
    binary_start = 20 + length
    binary_length = struct.unpack_from("<I", data, binary_start)[0]
    binary = data[binary_start + 8:binary_start + 8 + binary_length]
    return document, binary


def accessor(document, binary, index):
    acc = document["accessors"][index]
    view = document["bufferViews"][acc["bufferView"]]
    count, width = acc["count"], COMPONENTS[acc["type"]]
    fmt = FORMATS[acc["componentType"]]
    size = struct.calcsize(fmt)
    stride = view.get("byteStride", size * width)
    start = view.get("byteOffset", 0) + acc.get("byteOffset", 0)
    return [list(struct.unpack_from("<" + fmt * width, binary, start + i * stride)) for i in range(count)]


def main():
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("piece", help="the kit piece's name (its GLB is content/game/towns/kit/<piece>.glb)")
    parser.add_argument("--folder", required=True, help="the models folder to write into (content/game/models/<folder>)")
    parser.add_argument("--centre", action="store_true", help="move the footprint's centre to the origin")
    args = parser.parse_args()

    document, binary = read_glb(KIT / f"{args.piece}.glb")
    parts, texture = [], None
    for mesh in document["meshes"]:
        for primitive in mesh["primitives"]:
            attributes = primitive["attributes"]
            positions = accessor(document, binary, attributes["POSITION"])
            normals = accessor(document, binary, attributes["NORMAL"])
            uvs = accessor(document, binary, attributes["TEXCOORD_0"]) if "TEXCOORD_0" in attributes else None
            indices = [i[0] for i in accessor(document, binary, primitive["indices"])]
            material = document["materials"][primitive.get("material", 0)]
            base = material.get("pbrMetallicRoughness", {}).get("baseColorTexture")
            if base is not None and texture is None:
                image = document["images"][document["textures"][base["index"]]["source"]]
                texture = (KIT / image["uri"]).relative_to(GAME).as_posix()
            parts.append((positions, normals, uvs, indices))

    every = [p for positions, _, _, _ in parts for p in positions]
    low = [min(p[k] for p in every) for k in range(3)]
    high = [max(p[k] for p in every) for k in range(3)]
    shift = [(low[0] + high[0]) / 2, 0, (low[2] + high[2]) / 2] if args.centre else [0, 0, 0]

    def flat(rows, digits=5):
        return [round(v, digits) for row in rows for v in row]

    out_parts = []
    for positions, normals, uvs, indices in parts:
        moved = [[p[k] - shift[k] for k in range(3)] for p in positions]
        part = {"role": "solid", "positions": flat(moved), "normals": flat(normals),
                "colors": [1.0, 1.0, 1.0, 0.0] * len(positions), "indices": indices}
        if uvs is not None:
            part["uvs"] = flat(uvs)
        out_parts.append(part)

    prop = {
        "name": args.piece,
        "height": round(high[1] - low[1], 4),
        "bounds": {"min": [round(low[k] - shift[k], 4) for k in range(3)], "max": [round(high[k] - shift[k], 4) for k in range(3)]},
        "parts": out_parts,
    }
    if texture is not None:
        prop["textures"] = {"solid": texture}
    folder = GAME / "models" / args.folder
    folder.mkdir(parents=True, exist_ok=True)
    target = folder / f"{args.piece}.prop-mesh.json"
    target.write_text(json.dumps(prop, separators=(",", ":")) + "\n")
    print(f"{target.relative_to(ROOT)}: {sum(len(p['indices']) // 3 for p in out_parts)} triangles, {prop['bounds']}, texture {texture}")


if __name__ == "__main__":
    main()
