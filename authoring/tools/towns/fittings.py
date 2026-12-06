"""A shop's fittings (#11406): what interior blocks stand behind a counter or in the inn's common room.

Each fitting is built in Blender's frame (Z up, front toward -Y) at its own origin: a wall piece (shelves, rails, the
hearth) with its back against the wall at y = 0 and its front toward -Y, a floor piece (a table, the block, sacks) about
its middle. Goods on shelves and rails are cutout cards painted on the goods sheet (goods.py): each run of goods stands
GOODS_FORWARD in front of its bay's back with two darker slices of itself behind it for a thickness edge, rusty-dagger's
faked depth (#10847, its art pack's shelving remodels).
"""

from __future__ import annotations

import json
import math
import random
from pathlib import Path

from geometry import beam, box, empty, mesh, rock
from buildings import barrel, bench

HERE = Path(__file__).resolve().parent
GOODS = json.loads((HERE / "goods.json").read_text())
SHEET = GOODS["sheet"]

GOODS_FORWARD = 0.12  # how far a run of goods stands in front of its shelf's back
SHADE_STEP = 0.012  # each darker slice behind it
SHELF_WIDTH, SHELF_DEPTH, SHELF_HEIGHT = 2.0, 0.42, 2.1
SHELF_BOARDS = (0.1, 0.62, 1.14, 1.66)


def card(name, strip, x0, x1, y, z, root, material="goods"):
    """A strip of goods as a card facing -Y, standing on z (or hung from z for a rail strip)."""
    rect = GOODS["strips"][strip]["rect"]
    width_m, height_m = GOODS["strips"][strip]["metres"]
    hangs = GOODS["strips"][strip]["hangs"]
    # Show as much of the strip as the card's width holds, from its left.
    shown = min(1.0, (x1 - x0) / width_m)
    z0, z1 = (z - height_m, z) if hangs else (z, z + height_m)
    obj = mesh(name, [(x0, y, z0), (x1, y, z0), (x1, y, z1), (x0, y, z1)], [(0, 1, 2, 3)], material, root)
    u0, u1 = rect[0] / SHEET, (rect[0] + rect[2] * shown) / SHEET
    v_top, v_bottom = 1 - rect[1] / SHEET, 1 - (rect[1] + rect[3]) / SHEET
    uvs = [(u0, v_bottom), (u1, v_bottom), (u1, v_top), (u0, v_top)]
    for loop in obj.data.loops:
        obj.data.uv_layers.active.data[loop.index].uv = uvs[loop.vertex_index]
    return obj


def goods_run(strip, x0, x1, y, z, root):
    """A run of goods with its thickness edge: the card and two darker slices behind it."""
    card("goods", strip, x0, x1, y, z, root)
    for i in (1, 2):
        card("goods.shade", strip, x0, x1, y + i * SHADE_STEP, z, root, material="goods-shade")


def shelves(strips, frame="wood", back="interior"):
    """An open shelf unit against a wall, four bays, each a run of goods before its back."""
    root = empty("shelves")
    w, d, h = SHELF_WIDTH, SHELF_DEPTH, SHELF_HEIGHT
    box("shelf.back", (0, -0.02, h / 2), (w, 0.04, h), back, root, bevel=0)
    for side in (-1, 1):
        box("shelf.side", (side * (w / 2 - 0.03), -d / 2, h / 2), (0.06, d, h), frame, root)
    box("shelf.top", (0, -d / 2, h - 0.03), (w, d, 0.06), frame, root)
    box("shelf.plinth", (0, -d + 0.03, 0.05), (w - 0.06, 0.04, 0.1), frame, root)
    for z, strip in zip(SHELF_BOARDS, strips):
        box("shelf.board", (0, -d / 2, z), (w - 0.06, d, 0.04), frame, root)
        goods_run(strip, -w / 2 + 0.07, w / 2 - 0.07, -0.04 - GOODS_FORWARD, z + 0.02, root)
    return root


def rail(strip, under=None):
    """A rail on two wall brackets with its goods hanging from hooks: meat, herbs, lanterns."""
    root = empty("rail")
    w, z = SHELF_WIDTH, 2.15
    box("rail.board", (0, -0.02, z - 0.1), (w + 0.1, 0.04, 0.3), "wood", root)
    for side in (-1, 1):
        beam("rail.bracket", (side * (w / 2 - 0.1), -0.02, z - 0.2), (side * (w / 2 - 0.1), -0.3, z), 0.06, "wood", root)
    beam("rail.bar", (-w / 2, -0.28, z), (w / 2, -0.28, z), 0.05, "iron", root)
    goods_run(strip, -w / 2 + 0.05, w / 2 - 0.05, -0.28 + GOODS_FORWARD / 4, z - 0.03, root)
    if under:
        under(root)
    return root


def butcher_block():
    """A butcher's block: a round of elm on three short legs, a cleaver in it."""
    root = empty("block")
    sides, radius = 14, 0.33
    for top, bottom, material in ((0.86, 0.3, "wood"),):
        vertices = [(math.cos(i * math.tau / sides) * radius, math.sin(i * math.tau / sides) * radius, z) for z in (bottom, top) for i in range(sides)]
        faces = [tuple(range(sides - 1, -1, -1)), tuple(range(sides, 2 * sides))]
        faces += [(i, (i + 1) % sides, (i + 1) % sides + sides, i + sides) for i in range(sides)]
        mesh("block.round", vertices, faces, material, root)
    for i in range(3):
        angle = i * math.tau / 3
        beam("block.leg", (math.cos(angle) * 0.2, math.sin(angle) * 0.2, 0.32), (math.cos(angle) * 0.3, math.sin(angle) * 0.3, 0), 0.09, "wood", root)
    box("cleaver.blade", (0.05, 0, 0.94), (0.2, 0.012, 0.12), "iron", root, bevel=0)
    beam("cleaver.haft", (0.15, 0, 0.98), (0.32, 0, 1.0), 0.03, "wood", root)
    return root


def table(width, depth, top_z, root, material="wood"):
    box("table.top", (0, 0, top_z), (width, depth, 0.07), material, root)
    for x in (-width / 2 + 0.1, width / 2 - 0.1):
        for y in (-depth / 2 + 0.08, depth / 2 - 0.08):
            beam("table.leg", (x, y, 0), (x, y, top_z - 0.03), 0.07, "wood", root)
    box("table.stretcher", (0, 0, 0.18), (width - 0.2, 0.05, 0.05), "wood", root)


def cutting_table():
    """A butcher's table: a scrubbed top with joints laid out on boards."""
    root = empty("cutting-table")
    table(1.4, 0.7, 0.88, root)
    rng = random.Random(114061)
    for i in range(4):
        x = -0.5 + i * 0.33
        box("cut.board", (x, 0, 0.93), (0.28, 0.4, 0.03), "wood", root, bevel=0)
        joint = rock("joint", (x, rng.uniform(-0.05, 0.05), 0.99), (0.11, 0.13 + rng.uniform(0, 0.03), 0.05), "meat")
        joint.parent = root
        fat = rock("joint.fat", (x - 0.06, 0, 1.0), (0.04, 0.1, 0.04), "linen")
        fat.parent = root
    return root


def sacks():
    """Sacks of meal and beans leant together on the floor."""
    root = empty("sacks")
    rng = random.Random(114062)
    for i, (x, y) in enumerate(((-0.45, 0), (0, 0.05), (0.45, -0.02), (-0.22, -0.32), (0.25, -0.3))):
        height = rng.uniform(0.32, 0.4)
        sack = rock("sack", (x, y, height), (0.24, 0.2, height), "sacking")
        sack.parent = root
        tie = rock("sack.tie", (x, y, height * 2 - 0.02), (0.06, 0.06, 0.06), "rope")
        tie.parent = root
    return root


def crates():
    """Crates stacked by the wall: two below, one across them."""
    root = empty("crates")
    for x, z, size in ((-0.28, 0.25, (0.55, 0.5, 0.5)), (0.3, 0.25, (0.55, 0.5, 0.5)), (0.02, 0.73, (0.6, 0.45, 0.45))):
        box("crate", (x, 0, z), size, "wood", root)
        for dz in (-size[2] / 2 + 0.06, size[2] / 2 - 0.06):
            box("crate.slat", (x, -size[1] / 2 - 0.01, z + dz), (size[0] + 0.02, 0.03, 0.07), "painted-timber", root, bevel=0)
    return root


def cloth_table():
    """A draper's table: bolts and folded lengths of cloth."""
    root = empty("cloth-table")
    table(1.4, 0.7, 0.85, root)
    rng = random.Random(114063)
    for i in range(5):
        x = -0.52 + i * 0.26
        for j in range(rng.randint(2, 4)):
            box("cloth.fold", (x, rng.uniform(-0.05, 0.05), 0.92 + j * 0.06), (0.22, 0.34, 0.055), "cloth" if (i + j) % 2 == 0 else "linen", root, bevel=0.01)
    return root


def hearth():
    """The inn's hearth against its back wall: a stone breast, an arched firebox with its fire, a mantel with pots."""
    root = empty("hearth")
    w, d, h = 1.9, 0.7, 2.55
    box("hearth.breast.left", (-w / 2 + 0.25, -d / 2, h / 2), (0.5, d, h), "stone", root, bevel=0)
    box("hearth.breast.right", (w / 2 - 0.25, -d / 2, h / 2), (0.5, d, h), "stone", root, bevel=0)
    box("hearth.breast.top", (0, -d / 2, 1.3 + (h - 1.3) / 2), (w - 1.0, d, h - 1.3), "stone", root, bevel=0)
    box("hearth.back", (0, -0.06, 0.65), (w - 1.0, 0.12, 1.3), "iron", root, bevel=0)
    box("hearth.floor", (0, -d / 2 - 0.15, 0.04), (w + 0.2, d + 0.3, 0.08), "stone", root, bevel=0)
    box("mantel", (0, -d - 0.05, 1.42), (w + 0.2, 0.3, 0.12), "wood", root)
    for x in (-0.6, -0.15, 0.4):
        barrel("mantel.pot", (x, -d - 0.05, 1.48), root, scale=0.22)
    box("embers", (0, -0.3, 0.14), (0.7, 0.35, 0.08), "embers", root, bevel=0)
    for i, (x, angle) in enumerate(((-0.18, 0.5), (0.05, -0.4), (0.2, 0.3))):
        beam("log", (x - 0.25, -0.3 + angle * 0.2, 0.2), (x + 0.25, -0.3 - angle * 0.2, 0.25), 0.11, "wood", root)
    for x in (-0.22, 0.0, 0.2):
        flame = mesh("flame", [(x - 0.09, -0.32, 0.22), (x + 0.09, -0.32, 0.22), (x, -0.32, 0.62)], [(0, 1, 2)], "embers", root)
        flame.modifiers.new("FlameThickness", "SOLIDIFY").thickness = 0.02
    beam("crane.arm", (w / 2 - 0.55, -0.15, 1.0), (0.05, -0.15, 1.0), 0.04, "iron", root)
    barrel("kettle", (0.05, -0.15, 0.62), root, scale=0.3)
    empty("interior.lamp", (0, -d - 0.3, 0.6), parent=root)
    return root


def inn_table():
    """A trestle table with a bench either side, mugs and a jug on it."""
    root = empty("inn-table")
    table(1.6, 0.8, 0.78, root)
    for y in (-0.72, 0.72):
        box("bench.seat", (0, y, 0.45), (1.5, 0.3, 0.06), "wood", root)
        for x in (-0.6, 0.6):
            box("bench.leg", (x, y, 0.21), (0.06, 0.26, 0.42), "wood", root)
    for x, y in ((-0.5, -0.2), (-0.1, 0.18), (0.45, -0.1)):
        barrel("mug", (x, y, 0.81), root, scale=0.12)
    barrel("jug", (0.15, -0.05, 0.81), root, scale=0.2)
    return root


def settle():
    """A high-backed settle, the seat by the fire."""
    root = empty("settle")
    bench("settle.bench", (0, 0, 0), 1.5, root)
    box("settle.back.high", (0, 0.31, 1.3), (1.5, 0.08, 0.8), "wood", root)
    for x in (-0.76, 0.76):
        box("settle.end", (x, 0.08, 0.7), (0.06, 0.5, 1.4), "wood", root)
    return root


def keg_rack():
    """Two kegs on their sides in a cradle, taps out."""
    root = empty("keg-rack")
    box("cradle.rail", (0, -0.2, 0.25), (1.4, 0.08, 0.08), "wood", root)
    box("cradle.rail", (0, 0.2, 0.25), (1.4, 0.08, 0.08), "wood", root)
    for x in (-0.6, 0.6):
        box("cradle.leg", (x, 0, 0.12), (0.08, 0.5, 0.24), "wood", root)
    for x in (-0.36, 0.36):
        keg = barrel("keg", (x, 0.3, 0.52), root, scale=0.62)
        keg.rotation_euler.x = math.radians(90)
        beam("keg.tap", (x, -0.33, 0.52), (x, -0.42, 0.45), 0.03, "iron", root)
    return root


# Every fitting by its kit key.
FITTINGS = {
    "shelves-pantry": lambda: shelves(["pantry-jars", "pantry-dry", "pantry-bread", "pantry-oil"]),
    "shelves-wares": lambda: shelves(["dry-goods-wares", "dry-goods-cloth", "dry-goods-baskets", "dry-goods-wares"]),
    "shelves-butcher": lambda: shelves(["butcher-crocks", "pantry-jars", "butcher-crocks", "pantry-oil"]),
    "shelves-inn": lambda: shelves(["inn-cups", "inn-crocks", "inn-cups", "inn-crocks"]),
    "rail-butcher": lambda: rail("rail-butcher"),
    "rail-pantry": lambda: rail("rail-pantry"),
    "rail-wares": lambda: rail("rail-wares"),
    "butcher-block": butcher_block,
    "cutting-table": cutting_table,
    "sacks": sacks,
    "crates": crates,
    "cloth-table": cloth_table,
    "hearth": hearth,
    "inn-table": inn_table,
    "settle": settle,
    "keg-rack": keg_rack,
}
