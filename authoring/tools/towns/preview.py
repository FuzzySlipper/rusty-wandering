"""Offline previews of the generated town buildings (#11468): one picture per palette set, its designs in a row.

blender -b --factory-startup --python-exit-code 1 --python authoring/tools/towns/preview.py -- \
  --out /tmp/previews [--sets grey-slate,tarred-thatch] [--designs inn,shop] [--upkeep kept,neglected] [--samples 24] [--behind]

With `--upkeep`, each set's row is drawn once a level, each building under that level's wear overlay (#11486):
`<set>.png` kept, `<set>-worn.png`, `<set>-neglected.png`.

With `--farm`, the walked farmland's pieces (#11483, farm.py) stand before the row: a dry-stone wall of runs laid end to
end with a field gate hung at its end, a hayrick and a scarecrow.

With `--behind`, the row is seen from behind, standing at a bank with water under it as the kit builds a mill for (#11487):
`<set>-behind.png`.

A study for judging the generator and the palette, not in-game presentation: Cycles on the CPU under a plain sun and sky.
"""

from __future__ import annotations

import argparse
import copy
import json
import math
import sys
from pathlib import Path

import bpy
from mathutils import Vector

HERE = Path(__file__).resolve().parent
sys.path.insert(0, str(HERE))
import generate
from farm import dry_stone_wall, field_gate, hayrick, scarecrow
from geometry import MATERIALS, ROOT, box, materials

SPACING = 2.0  # metres between neighbours in a row


def scene_setup(samples, size):
    scene = bpy.context.scene
    scene.render.engine = "CYCLES"
    scene.cycles.device = "CPU"
    scene.cycles.samples = samples
    scene.render.resolution_x, scene.render.resolution_y = size
    scene.view_settings.view_transform = "AgX"
    world = bpy.data.worlds.new("Sky")
    world.use_nodes = True
    world.node_tree.nodes["Background"].inputs["Color"].default_value = (0.55, 0.65, 0.78, 1)
    world.node_tree.nodes["Background"].inputs["Strength"].default_value = 0.9
    scene.world = world
    sun = bpy.data.lights.new("Sun", "SUN")
    sun.energy = 3.2
    sun.angle = math.radians(3)
    obj = bpy.data.objects.new("Sun", sun)
    obj.rotation_euler = (math.radians(50), 0, math.radians(-35))
    bpy.context.collection.objects.link(obj)


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("--out", type=Path, required=True)
    parser.add_argument("--sets")
    parser.add_argument("--designs")
    parser.add_argument("--upkeep", default="kept", help="comma-separated upkeep levels to draw (#11486)")
    parser.add_argument("--samples", type=int, default=24)
    parser.add_argument("--behind", action="store_true", help="look from behind, over a bank and its water (#11487)")
    parser.add_argument("--farm", action="store_true", help="stand the farmland's pieces before the row (#11483)")
    args = parser.parse_args(sys.argv[sys.argv.index("--") + 1 :])
    palette, designs = generate.load()
    config = json.loads((HERE / "recipes.json").read_text())
    finishes = generate.definitions(palette)
    for definition in finishes.values():
        if not (ROOT / definition["texture"]).exists():
            print("PREVIEW_PLACEHOLDER", definition["texture"])
            definition["texture"] = "content/game/towns/kit/textures/plaster.png"
    wanted_sets = args.sets.split(",") if args.sets else list(palette["sets"])
    wanted_designs = args.designs.split(",") if args.designs else list(designs)
    args.out.mkdir(parents=True, exist_ok=True)
    for set_name, level in [(s, u) for s in wanted_sets for u in args.upkeep.split(",")]:
        bpy.ops.wm.read_factory_settings(use_empty=True)
        MATERIALS.clear()
        materials(copy.deepcopy(config["materials"]) | finishes)
        scene_setup(args.samples, (1600, 800))
        x = 0.0
        built = []
        for variant in generate.variants(palette, designs):
            if variant.set_name != set_name or variant.design_name not in wanted_designs:
                continue
            w = variant.design["width"]
            root, _, _ = generate.generate(variant.key, variant.design, variant.finishes)
            root.location.x = x + w / 2
            overlay = generate.wear(variant.key, variant.design, variant.finishes, level)
            if overlay:
                overlay.location.x = root.location.x
            x += w + SPACING
            built.append(variant.key)
        if not built:
            continue
        if args.farm:
            # A field's wall before the row, its gate hung at the wall's end, and a hayrick and a scarecrow in the field.
            run = 2.4
            for k in range(5):
                dry_stone_wall((1.2 + k * run, -7.5, 0), seed=21 + k)
            field_gate((1.2 + 5 * run - run / 2 + 0.1, -7.5, 0))
            hayrick((x - 4.5, -12, 0))
            scarecrow((x / 2 + 1, -13, 0))
        if args.behind:
            # A bank along the buildings' backs, the water the kit builds a mill's wheel for below it.
            bank = max(d["depth"] / 2 for d in designs.values() if d.get("wheel")) - 0.5
            box("ground", (x / 2, bank - 20, -0.05), (x + 30, 40, 0.1), "ground", None, bevel=0)
            box("water", (x / 2, bank + 15, -generate.WHEEL_WATER - 0.05), (x + 30, 30, 0.1), "water", None, bevel=0)
        else:
            box("ground", (x / 2, 0, -0.05), (x + 30, 40, 0.1), "ground", None, bevel=0)
        data = bpy.data.cameras.new("Camera")
        data.lens = 35
        camera = bpy.data.objects.new("Camera", data)
        bpy.context.collection.objects.link(camera)
        target = Vector((x / 2 - SPACING / 2, 0, 3.0))
        camera.location = target + Vector((-0.28 * x, (-1 if not args.behind else 1) * (0.95 * x + 6), 0.25 * x + 3))
        camera.rotation_euler = (target - camera.location).to_track_quat("-Z", "Y").to_euler()
        bpy.context.scene.camera = camera
        path = args.out / (f"{set_name}{'-behind' if args.behind else ''}.png" if level == "kept" else f"{set_name}-{level}.png")
        bpy.context.scene.render.filepath = str(path)
        bpy.ops.render.render(write_still=True)
        print("PREVIEW", path, ",".join(built))


if __name__ == "__main__":
    main()
