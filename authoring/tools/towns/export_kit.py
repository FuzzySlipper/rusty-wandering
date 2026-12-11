"""Export the town kit as separately placeable runtime pieces with shared textures.

blender -b --factory-startup --python authoring/tools/towns/export_kit.py -- \
  --output content/game/towns

Writes `kit/<piece>.glb` (each at its own origin, glTF Y-up, front facing +Z),
`kit/textures/<material>.png` (one shared copy per material image) and `kit.json`
(each piece's mesh, material slots, bounds and anchors). Layouts, palettes and
services are authored product data; this script only produces the kit.

With `--only piece,piece` it exports just those pieces and merges their entries into
the output's existing `kit.json`, keeping the fields added there by hand (a keeper's spot)
and every texture file already written: how to add or change a piece without rewriting the kit.

A generated building also exports its wear overlays (#11486), `kit/<piece>-worn.glb` and `kit/<piece>-neglected.glb`,
named in its entry's `wear`. `--wear-only` exports just those (every building's, or the `--only` ones) and leaves the
buildings' own meshes as they are.

A mill (#11487) exports its wheel apart from the building: `kit/<piece>-wheel.glb`, which turns, and `kit/<piece>-pit.glb`,
its still bearings, pier or race, each about the axle and named in the entry's `wheel` with the axle, axis, radius, dip
and spin.
"""

from __future__ import annotations

import argparse
import copy
import hashlib
import json
import re
import struct
import sys
from pathlib import Path

import bpy
from mathutils import Vector

HERE = Path(__file__).resolve().parent
sys.path.insert(0, str(HERE))
from buildings import barrel
from export_runtime import bake, export_runtime, game_point
from geometry import MATERIALS, materials
from landmarks import beacon, landing_bell
from fittings import FITTINGS
import generate
from scenery import ferry_shelter, garden_patch, harbour_crane, market_canopy, pier, quay_wall, terrace_steps, terrace_wall, wattle_fence
from farm import building_lot, dry_stone_wall, field_gate, hayrick, palisade, scarecrow

# Shared material images are downscaled once; the fixed town camera never sees
# a texel of the 1254 px sources at its working distances.
TEXTURE_SIZE = 1024
GLB_MAGIC, JSON_CHUNK, BIN_CHUNK = b"glTF", 0x4E4F534A, 0x004E4942
LAMP_NAMES = ("lantern", "porch.lamp", "interior.lamp", "interior.side.lamp", "ferry.lamp", "beacon.lantern")

# Pieces other than buildings, each built at its own origin.
LANDMARKS = {
    "crane": lambda: harbour_crane((0, 0, 0)),
    "beacon": lambda: beacon((0, 0, 0), 0),
    "ferry-shelter": lambda: ferry_shelter((0, 0, 0), 0, lights=False),
    "landing-bell": lambda: landing_bell((0, 0, 0), 0),
}
DRESSING = {
    "pier-short": lambda: pier("pier", (0, 0, 0), 7, 3.0),
    "pier-long": lambda: pier("pier", (0, 0, 0), 9, 3.3),
    "quay-wall": lambda: quay_wall((0, 0, 0)),
    "terrace-wall": lambda: terrace_wall((0, 0, 0)),
    "terrace-steps": lambda: terrace_steps((0, 0, 0)),
    "market-canopy": lambda: market_canopy((0, 0, 0), 0),
    "barrel": lambda: barrel("barrel", (0, 0, 0.04), scale=0.95),
    # A town's gardens (#11423): patches of one crop each, and the wattle fencing them from the lanes.
    "garden-greens": lambda: garden_patch((0, 0, 0), "greens", 11),
    "garden-roots": lambda: garden_patch((0, 0, 0), "roots", 12),
    "garden-beans": lambda: garden_patch((0, 0, 0), "beans", 13),
    "wattle-fence": lambda: wattle_fence((0, 0, 0)),
    # The walked farmland's pieces (#11483), drawn along and in the fields as prop meshes (kit-to-prop-mesh.py --roles).
    "dry-stone-wall": lambda: dry_stone_wall((0, 0, 0)),
    "field-gate": lambda: field_gate((0, 0, 0)),
    "hayrick": lambda: hayrick((0, 0, 0)),
    "scarecrow": lambda: scarecrow((0, 0, 0)),
    # A trading post's stockade (#11453), laid as runs along its block's edges.
    "palisade": lambda: palisade((0, 0, 0)),
}
# Buildings not generated from designs: a building lot (#11407), which fills a building slot where nothing is raised yet.
LOTS = {
    "building-lot": lambda: building_lot((0, 0, 0)),
}
# The settlement types a lot is laid in: every type whose blocks have a lot to swap in.
LOT_SETTLEMENTS = ["Port", "Town", "Village", "Hamlet", "Farmstead"]


def reset(config, extra=None):
    bpy.ops.object.select_all(action="SELECT")
    bpy.ops.object.delete(use_global=False)
    # Each piece names its material slots exactly as the recipe does; no ".001" copies.
    for material in list(bpy.data.materials):
        bpy.data.materials.remove(material)
    for data in list(bpy.data.meshes):
        bpy.data.meshes.remove(data)
    MATERIALS.clear()
    materials(copy.deepcopy(config["materials"]) | (extra or {}), wet=False)


def meshes_of(root):
    return [obj for obj in [root, *root.children_recursive] if obj.type == "MESH"]


def bounds(objects):
    corners = [game_point(obj.matrix_world @ Vector(corner)) for obj in objects for corner in obj.bound_box]
    return {
        "min": [round(min(point[i] for point in corners), 4) for i in range(3)],
        "max": [round(max(point[i] for point in corners), 4) for i in range(3)],
    }


def lamps_of(root):
    return [
        game_point(obj.matrix_world.translation)
        for obj in root.children_recursive
        if obj.type == "EMPTY" and (obj.name.startswith(LAMP_NAMES) or "lantern" in obj.name)
    ]


class Textures:
    """Moves each GLB's embedded images out to one shared, downscaled file per material."""

    def __init__(self, directory: Path, keep_existing=False):
        self.directory = directory
        self.keep_existing = keep_existing
        self.written: dict[str, str] = {}

    def externalize(self, path: Path) -> list[str]:
        data = path.read_bytes()
        json_length = struct.unpack_from("<I", data, 12)[0]
        document = json.loads(data[20 : 20 + json_length])
        bin_offset = 20 + json_length + 8
        binary = data[bin_offset : bin_offset + struct.unpack_from("<I", data, 20 + json_length)[0]]
        views = document.get("bufferViews", [])
        image_views = set()
        for image in document.get("images", []):
            view = views[image.pop("bufferView")]
            image_views.add(views.index(view))
            start = view.get("byteOffset", 0)
            name = image["name"]
            self.write(name, binary[start : start + view["byteLength"]])
            image.pop("mimeType", None)
            image["uri"] = f"textures/{name}.png"
        # Repack the remaining views without the image bytes and renumber references.
        remap, packed, kept = {}, bytearray(), []
        for index, view in enumerate(views):
            if index in image_views:
                continue
            start = view.get("byteOffset", 0)
            packed += b"\0" * (-len(packed) % 4)
            remap[index] = len(kept)
            view = dict(view, byteOffset=len(packed))
            packed += binary[start : start + view["byteLength"]]
            kept.append(view)
        document["bufferViews"] = kept
        for accessor in document.get("accessors", []):
            if "bufferView" in accessor:
                accessor["bufferView"] = remap[accessor["bufferView"]]
        packed += b"\0" * (-len(packed) % 4)
        document["buffers"] = [{"byteLength": len(packed)}]
        encoded = json.dumps(document, separators=(",", ":")).encode()
        encoded += b" " * (-len(encoded) % 4)
        total = 12 + 8 + len(encoded) + 8 + len(packed)
        path.write_bytes(
            struct.pack("<4sII", GLB_MAGIC, 2, total)
            + struct.pack("<II", len(encoded), JSON_CHUNK)
            + encoded
            + struct.pack("<II", len(packed), BIN_CHUNK)
            + bytes(packed)
        )
        return [material["name"] for material in document.get("materials", [])]

    def write(self, name: str, encoded: bytes):
        digest = hashlib.sha256(encoded).hexdigest()
        if name in self.written:
            if self.written[name] != digest:
                raise SystemExit(f"texture {name} differs between pieces; one material, one image")
            return
        self.written[name] = digest
        self.directory.mkdir(parents=True, exist_ok=True)
        target = self.directory / f"{name}.png"
        if self.keep_existing and target.exists():
            return
        target.write_bytes(encoded)
        image = bpy.data.images.load(str(target))
        if image.size[0] > TEXTURE_SIZE:
            image.scale(TEXTURE_SIZE, TEXTURE_SIZE)
        # The Engine's texture resources admit 8-bit RGBA PNGs only; copy into an opaque RGBA image.
        rgba = bpy.data.images.new(name + ".rgba", image.size[0], image.size[1], alpha=True)
        rgba.colorspace_settings.name = image.colorspace_settings.name
        rgba.pixels.foreach_set(image.pixels[:])
        rgba.filepath_raw = str(target)
        rgba.file_format = "PNG"
        rgba.save()
        bpy.data.images.remove(rgba)
        bpy.data.images.remove(image)


def export_piece(output: Path, textures: Textures, name: str, objects, config, pivot=Vector((0, 0, 0))):
    baked = bake(name, objects, pivot)
    path = output / "kit" / f"{name}.glb"
    path.parent.mkdir(parents=True, exist_ok=True)
    export_runtime(path, [baked], config["materials"])
    return f"towns/kit/{name}.glb", textures.externalize(path)


def wear_pieces(output, textures, config, built, finishes):
    """A building's wear overlays (#11486), one a level below kept: `<key>-worn`, `<key>-neglected`, each standing in the
    building's own frame over it."""
    result = {}
    for level in generate.UPKEEP[1:]:
        root = generate.wear(built.key, built.design, built.finishes, level)
        bpy.context.view_layer.update()
        mesh, materials = export_piece(output, textures, f"{built.key}-{level}", meshes_of(root), config | {"materials": config["materials"] | finishes})
        result[level] = {"mesh": mesh, "materials": materials}
    return result


def generated_piece(output, textures, config, built, palette, wear_only=False):
    """A building from parameters (#11468): its design built in its palette set, every anchor computed by generate.py, with
    the wealth its set is built for and its wear overlays (#11486). `wear_only` exports the overlays and leaves the building."""
    finishes = generate.definitions(palette)
    reset(config, finishes)
    wealth = palette["sets"][built.set_name]["wealth"]
    if wear_only:
        return {"wealth": wealth, "wear": wear_pieces(output, textures, config, built, finishes)}
    root, anchors, tops = generate.generate(built.key, built.design, built.finishes)
    bpy.context.view_layer.update()
    sign = next((obj for obj in root.children_recursive if obj.type == "EMPTY" and obj.name.startswith("service.sign.")), None)
    moving = [
        obj
        for obj in (sign.children_recursive if sign else [])
        if obj.type == "MESH" and not obj.name.startswith(("sign.bracket", "sign.brace"))
    ]
    # A mill's wheel and its pit (#11487) stand apart from the building, about the axle: the town lifts both to its water.
    turning = next((obj for obj in root.children if obj.type == "EMPTY" and obj.name.startswith("mill.wheel")), None)
    pit = next((obj for obj in root.children if obj.type == "EMPTY" and obj.name.startswith("mill.pit")), None)
    if turning:
        moving += [obj for obj in (*turning.children_recursive, *pit.children_recursive) if obj.type == "MESH"]
    architecture = [obj for obj in meshes_of(root) if obj not in moving]
    piece = {
        "kind": "building",
        "design": built.design_name,
        "set": built.set_name,
        "variant": built.index,
        "settlements": built.suits,
        "wealth": wealth,
        "bounds": bounds(architecture),
        **anchors,
        "lamps": lamps_of(root),
        "chimneys": [game_point(Vector(top)) for top in tops],
    }
    piece["mesh"], piece["materials"] = export_piece(output, textures, built.key, architecture, config | {"materials": config["materials"] | finishes})
    if sign:
        pivot = sign.matrix_world @ Vector((0, -0.19, 0.4))
        axis = sign.matrix_world.to_3x3() @ Vector((0, -1, 0))
        swinging = [obj for obj in moving if obj in sign.children_recursive]
        sign_mesh, sign_materials = export_piece(output, textures, built.key + "-sign", swinging, config | {"materials": config["materials"] | finishes}, pivot)
        piece["sign"] = {"mesh": sign_mesh, "materials": sign_materials, "pivot": game_point(pivot), "axis": game_point(axis)}
    if turning:
        spec = built.design["wheel"]
        axle = turning.matrix_world.translation.copy()
        axis = turning.matrix_world.to_3x3() @ Vector((0, 1, 0))
        finished = config | {"materials": config["materials"] | finishes}
        wheel_mesh, wheel_materials = export_piece(output, textures, built.key + "-wheel", [o for o in turning.children_recursive if o.type == "MESH"], finished, axle)
        pit_mesh, pit_materials = export_piece(output, textures, built.key + "-pit", [o for o in pit.children_recursive if o.type == "MESH"], finished, axle)
        piece["wheel"] = {
            "mesh": wheel_mesh, "materials": wheel_materials, "pit": {"mesh": pit_mesh, "materials": pit_materials},
            "axle": game_point(axle), "axis": game_point(axis), "radius": spec["radius"], "dip": generate.WHEEL_DIP,
            "spin": generate.WHEEL_SPIN[spec["kind"]],
        }
    piece["wear"] = wear_pieces(output, textures, config, built, finishes)
    return piece


def simple_piece(output, textures, config, key, build, kind):
    reset(config)
    root = build()
    bpy.context.view_layer.update()
    objects = meshes_of(root)
    piece = {"kind": kind, "bounds": bounds(objects), "lamps": lamps_of(root), "chimneys": []}
    piece["mesh"], piece["materials"] = export_piece(output, textures, key, objects, config)
    return piece


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--output", type=Path, required=True)
    parser.add_argument("--only", help="comma-separated pieces to export and merge into the existing kit.json")
    parser.add_argument("--wear-only", action="store_true", help="export only the buildings' wear overlays and wealth (#11486), merged into kit.json")
    args = parser.parse_args(sys.argv[sys.argv.index("--") + 1 :])
    config = json.loads((HERE / "recipes.json").read_text())
    only = set(args.only.split(",")) if args.only else None
    if args.wear_only:
        only = only or {built.key for built in generate.variants(*generate.load())}
    textures = Textures(args.output / "kit" / "textures", keep_existing=only is not None)
    wanted = lambda key: only is None or key in only
    # The buildings come from parameters (#11468): every design in every palette set it suits.
    palette, designs = generate.load()
    pieces = {
        built.key: generated_piece(args.output, textures, config, built, palette, args.wear_only)
        for built in generate.variants(palette, designs)
        if wanted(built.key)
    }
    pieces |= {key: simple_piece(args.output, textures, config, key, build, "landmark") for key, build in LANDMARKS.items() if wanted(key)}
    pieces |= {key: simple_piece(args.output, textures, config, key, build, "dressing") for key, build in DRESSING.items() if wanted(key)}
    pieces |= {key: simple_piece(args.output, textures, config, key, build, "building") | {"lot": True, "settlements": LOT_SETTLEMENTS}
               for key, build in LOTS.items() if wanted(key)}
    pieces |= {key: simple_piece(args.output, textures, config, key, build, "fitting") for key, build in FITTINGS.items() if wanted(key)}
    if only is not None:
        unknown = only - pieces.keys()
        if unknown:
            raise SystemExit(f"no such pieces: {', '.join(sorted(unknown))}")
        kit = json.loads((args.output / "kit.json").read_text())
        for key, piece in pieces.items():
            kit["pieces"][key] = {**kit["pieces"].get(key, {}), **piece}
    else:
        kit = {
            "source": "authoring/tools/towns/export_kit.py from authoring/tools/towns/recipes.json; Blender Z-up converted to glTF Y-up, front facing +Z",
            "pieces": pieces,
        }
    # A keeper's spot stays on one line, as it was first added by hand.
    text = re.sub(r'"keeper": \[\s*([^\]]*?)\s*\]', lambda m: '"keeper": [' + ", ".join(v.strip() for v in m.group(1).split(",")) + "]", json.dumps(kit, indent=2))
    (args.output / "kit.json").write_text(text + "\n")
    print("TOWN_KIT_EXPORTED", len(pieces), "pieces", len(textures.written), "textures")


if __name__ == "__main__":
    main()
