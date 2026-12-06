"""Market-stall buildings (#11406): the ordinary shop, a counter the traveller walks up to with the keeper behind it.

Three stalls of one size, so any interior that fits one fits them all: a timber booth under a pent roof, a stone booth
with a propped hatch and a front window, and a plastered lean-to under a striped awning with a front window beside its
counter. Each is built in Blender's frame (Z up, front toward -Y) about the middle of its 6.5 x 5 m slot: its counter's
front at y = -COUNTER_FRONT, its back wall's inside face at y = BACK, its floor a few centimetres over the ground so the
keeper stands on it. `SPACE` and `CLEAR` describe, in the game's frame, the room behind the counter an interior block
fills and the keeper's place it must leave clear (export_kit.py writes them into kit.json).
"""

from __future__ import annotations

import math

from geometry import beam, box, empty, mesh
from buildings import lantern

# The shared plan, in Blender metres (front toward -Y).
COUNTER_FRONT = 2.2  # the counter's front face, toward the street
COUNTER_DEPTH = 0.55
COUNTER_TOP = 1.0
BACK = 2.3  # the back wall's inside face
FLOOR = 0.03
KEEPER = round(COUNTER_FRONT - COUNTER_DEPTH - 0.45, 4)  # where the keeper stands behind the counter (y = -KEEPER)
SPACE_HEIGHT = 2.35
KEEPER_CLEAR = (0.5, 0.45)  # half-width and half-depth of the keeper's place that an interior leaves clear


def floor(width, material, root):
    box("stall.floor", (0, (BACK - COUNTER_FRONT) / 2, FLOOR / 2), (width, BACK + COUNTER_FRONT, FLOOR), material, root, bevel=0)


def counter(x0, x1, root, front_material="wood", top_material="painted-timber"):
    """The counter: upright boards to the street, a top the keeper serves across, a shelf under it on their side."""
    width = x1 - x0
    boards = max(2, round(width / 0.24))
    for i in range(boards):
        x = x0 + (i + 0.5) * width / boards
        box("counter.board", (x, -COUNTER_FRONT + 0.03, (COUNTER_TOP - 0.06) / 2 + FLOOR), (width / boards - 0.012, 0.05, COUNTER_TOP - 0.06), front_material, root)
    box("counter.top", ((x0 + x1) / 2, -COUNTER_FRONT + COUNTER_DEPTH / 2 - 0.03, COUNTER_TOP), (width + 0.1, COUNTER_DEPTH + 0.06, 0.08), top_material, root)
    box("counter.under.shelf", ((x0 + x1) / 2, -COUNTER_FRONT + COUNTER_DEPTH / 2 + 0.03, 0.42), (width - 0.1, COUNTER_DEPTH - 0.1, 0.04), "wood", root)
    for x in (x0 + 0.05, x1 - 0.05):
        box("counter.end", (x, -COUNTER_FRONT + COUNTER_DEPTH / 2, COUNTER_TOP / 2), (0.08, COUNTER_DEPTH, COUNTER_TOP - 0.04), "wood", root)
    # A pair of scales on the counter, the shop's tool.
    scales = empty("counter.scales", ((x0 + x1) / 2 + width * 0.28, -COUNTER_FRONT + 0.3, COUNTER_TOP + 0.04), parent=root)
    box("scales.base", (0, 0, 0.02), (0.24, 0.16, 0.04), "wood", scales)
    beam("scales.post", (0, 0, 0.04), (0, 0, 0.36), 0.025, "iron", scales)
    beam("scales.arm", (-0.17, 0, 0.36), (0.17, 0, 0.36), 0.018, "iron", scales)
    for side in (-1, 1):
        box("scales.pan", (side * 0.17, 0, 0.2), (0.13, 0.13, 0.015), "iron", scales, bevel=0)


def plank_panel(name, x0, x1, y, z0, z1, root, material="wood"):
    """A wall of upright boards across x at one y, from z0 to z1 (z1 may be a function of x for a sloping top)."""
    width = x1 - x0
    boards = max(1, round(width / 0.22))
    top = z1 if callable(z1) else (lambda x: z1)
    for i in range(boards):
        a, b = x0 + i * width / boards, x0 + (i + 1) * width / boards
        x = (a + b) / 2
        box(name, (x, y, (z0 + top(x)) / 2), (b - a - 0.01, 0.05, top(x) - z0), material, root)


def side_planks(name, x, y0, y1, z0, top, root, material="wood"):
    """A side wall of upright boards along y at one x, its top following `top(y)`."""
    depth = y1 - y0
    boards = max(1, round(depth / 0.22))
    for i in range(boards):
        a, b = y0 + i * depth / boards, y0 + (i + 1) * depth / boards
        y = (a + b) / 2
        box(name, (x, y, (z0 + top(y)) / 2), (0.05, b - a - 0.01, top(y) - z0), material, root)


def pent_roof(x0, x1, y_front, z_front, y_back, z_back, root, material="roof", thickness=0.12):
    slab = mesh(
        "roof.pent",
        [(x0, y_front, z_front), (x1, y_front, z_front), (x1, y_back, z_back), (x0, y_back, z_back)],
        [(0, 3, 2, 1)],
        material,
        root,
    )
    solid = slab.modifiers.new("RoofThickness", "SOLIDIFY")
    solid.thickness = thickness
    for loop in slab.data.loops:
        v = slab.data.vertices[loop.vertex_index].co
        slab.data.uv_layers.active.data[loop.index].uv = (v.x / 3, v.y / 3)
    return slab


def sloped_wall(name, x, y0, y1, top, thickness, material, root):
    """A side wall along y at one x, from the floor up to `top(y)`, so it meets a sloping roof without a gap."""
    t, a, b = thickness / 2, top(y0), top(y1)
    vertices = [(x - t, y0, 0), (x + t, y0, 0), (x + t, y1, 0), (x - t, y1, 0), (x - t, y0, a), (x + t, y0, a), (x + t, y1, b), (x - t, y1, b)]
    faces = [(0, 3, 2, 1), (4, 5, 6, 7), (0, 1, 5, 4), (1, 2, 6, 5), (2, 3, 7, 6), (3, 0, 4, 7)]
    return mesh(name, vertices, faces, material, root)


def glazed_window(name, x, z, width, height, y, root, frame="painted-timber"):
    """A window the room shows through: a frame, thin glass and glazing bars, no backing."""
    module = empty(name, (x, y, z), parent=root)
    box("window.glass", (0, 0, height / 2), (width - 0.1, 0.012, height - 0.1), "glass", module, bevel=0)
    for side in (-1, 1):
        box("window.jamb", (side * width / 2, 0, height / 2), (0.09, 0.16, height + 0.12), frame, module)
    for level in (0, height):
        box("window.rail", (0, 0, level), (width + 0.12, 0.16, 0.09), frame, module)
    box("window.sill", (0, -0.12, -0.05), (width + 0.3, 0.3, 0.07), frame, module)
    box("window.bar", (0, -0.01, height / 2), (0.035, 0.04, height), "wood", module, bevel=0)
    box("window.bar", (0, -0.01, height / 2), (width, 0.04, 0.035), "wood", module, bevel=0)
    return module


def stall_timber(name="stall-timber"):
    """A timber booth: board walls, a slate pent roof falling to the back, a cloth valance over the open front."""
    root = empty(name)
    w = 5.0
    front_z, back_z = 3.0, 2.45
    roof_front, roof_back = -COUNTER_FRONT - 0.35, BACK + 0.3

    def roof_at(y):
        return front_z + (back_z - front_z) * (y - roof_front) / (roof_back - roof_front) - 0.06

    floor(w, "wood", root)
    plank_panel("back.board", -w / 2, w / 2, BACK + 0.03, FLOOR, roof_at(BACK + 0.03), root)
    for side in (-1, 1):
        side_planks("side.board", side * (w / 2 - 0.03), -COUNTER_FRONT, BACK + 0.05, FLOOR, roof_at, root)
        for y in (-COUNTER_FRONT, BACK + 0.03):
            beam("corner.post", (side * (w / 2 - 0.05), y, 0), (side * (w / 2 - 0.05), y, roof_at(y)), 0.16, "painted-timber", root)
    pent_roof(-w / 2 - 0.3, w / 2 + 0.3, roof_front, front_z, roof_back, back_z, root)
    beam("front.beam", (-w / 2, -COUNTER_FRONT, front_z - 0.32), (w / 2, -COUNTER_FRONT, front_z - 0.32), 0.18, "painted-timber", root)
    count = math.ceil(w / 0.32)
    for i in range(count):
        x = -w / 2 + (i + 0.5) * w / count
        box("valance", (x, -COUNTER_FRONT - 0.1, front_z - 0.52), (w / count - 0.015, 0.03, 0.26), "cloth" if i % 2 == 0 else "linen", root, bevel=0.02)
    counter(-w / 2 + 0.08, w / 2 - 0.08, root)
    lantern("lantern", (w / 2 - 0.55, -COUNTER_FRONT + 0.35, front_z - 0.75), root, lights=False)
    return root, w


def stall_stone(name="stall-stone"):
    """A stone booth under a gabled slate roof: a wide serving hatch whose shutter is propped out as a hood, and a front window."""
    root = empty(name)
    w, eaves, rise = 5.6, 2.75, 1.35
    wall_t = 0.3
    front_y = -COUNTER_FRONT + wall_t / 2
    floor(w, "stone", root)
    # Back and side walls.
    box("back.wall", (0, BACK + wall_t / 2, eaves / 2), (w, wall_t, eaves), "stone", root, bevel=0)
    for side in (-1, 1):
        box("side.wall", (side * (w / 2 - wall_t / 2), (BACK - COUNTER_FRONT) / 2 + wall_t / 4, eaves / 2), (wall_t, BACK + COUNTER_FRONT + wall_t / 2, eaves), "stone", root, bevel=0)
        # The gable over each side wall.
        y0, y1 = -COUNTER_FRONT, BACK + wall_t
        mesh(
            "gable.stone",
            [(side * (w / 2 - wall_t / 2), y0, eaves), (side * (w / 2 - wall_t / 2), y1, eaves), (side * (w / 2 - wall_t / 2), (y0 + y1) / 2, eaves + rise)],
            [(0, 1, 2)] if side > 0 else [(2, 1, 0)],
            "stone",
            root,
        )
    # The front wall round its hatch (x -2.0 .. 0.8, from the counter to 2.15 m) and its window (x 1.25 .. 2.2).
    hatch = (-2.0, 0.8, COUNTER_TOP, 2.15)
    pane = (1.25, 2.2, 0.95, 2.0)
    inner = w / 2 - wall_t
    for x0, x1, z0, z1 in [
        (-inner, inner, 2.15, eaves),
        (-inner, hatch[0], 0, 2.15),
        (hatch[1], pane[0], 0, 2.15),
        (pane[1], inner, 0, 2.15),
        (pane[0], pane[1], 0, pane[2]),
        (pane[0], pane[1], pane[3], 2.15),
    ]:
        box("front.wall", ((x0 + x1) / 2, front_y, (z0 + z1) / 2), (x1 - x0, wall_t, z1 - z0), "stone", root, bevel=0)
    box("hatch.lintel", ((hatch[0] + hatch[1]) / 2, front_y - 0.05, 2.2), (hatch[1] - hatch[0] + 0.3, wall_t + 0.1, 0.16), "wood", root)
    glazed_window("front.window", (pane[0] + pane[1]) / 2, pane[2], pane[1] - pane[0], pane[3] - pane[2], front_y, root)
    # The counter is the hatch's sill: stone below, a board to serve across.
    box("hatch.sill.stone", ((hatch[0] + hatch[1]) / 2, front_y, hatch[2] / 2), (hatch[1] - hatch[0], wall_t, hatch[2] - 0.06), "stone", root, bevel=0)
    box("counter.top", ((hatch[0] + hatch[1]) / 2, -COUNTER_FRONT + COUNTER_DEPTH / 2 - 0.03, COUNTER_TOP), (hatch[1] - hatch[0] + 0.12, COUNTER_DEPTH + 0.06, 0.08), "wood", root)
    scales = empty("counter.scales", (hatch[1] - 0.5, -COUNTER_FRONT + 0.3, COUNTER_TOP + 0.04), parent=root)
    box("scales.base", (0, 0, 0.02), (0.24, 0.16, 0.04), "wood", scales)
    beam("scales.post", (0, 0, 0.04), (0, 0, 0.36), 0.025, "iron", scales)
    beam("scales.arm", (-0.17, 0, 0.36), (0.17, 0, 0.36), 0.018, "iron", scales)
    # The hatch's shutter, hinged at its top and propped out over the street as a hood.
    hinge = empty("hatch.hinge", ((hatch[0] + hatch[1]) / 2, -COUNTER_FRONT - 0.02, 2.3), parent=root)
    hinge.rotation_euler.x = math.radians(-55)
    span, drop = hatch[1] - hatch[0] + 0.2, 0.62
    boards = round(span / 0.22)
    for i in range(boards):
        box("shutter.board", (-span / 2 + (i + 0.5) * span / boards, 0, -drop / 2), (span / boards - 0.01, 0.05, drop), "painted-timber", hinge)
    reach, low = drop * math.sin(math.radians(55)), 2.3 - drop * math.cos(math.radians(55))
    for x in (hatch[0] + 0.1, hatch[1] - 0.1):
        beam("shutter.prop", (x, -COUNTER_FRONT - 0.02, 1.35), (x, -COUNTER_FRONT - 0.02 - reach + 0.05, low + 0.02), 0.05, "wood", root)
    # The roof, ridge across the front.
    reach_x, reach_y = w / 2 + 0.35, (BACK + COUNTER_FRONT) / 2 + wall_t / 2 + 0.1
    middle = (BACK + wall_t - COUNTER_FRONT) / 2
    for sign in (-1, 1):
        pent_roof(-reach_x, reach_x, middle + sign * reach_y, eaves - 0.25, middle, eaves + rise, root)
    beam("roof.ridge", (-reach_x - 0.05, middle, eaves + rise + 0.06), (reach_x + 0.05, middle, eaves + rise + 0.06), 0.18, "roof-edge", root)
    lantern("lantern", (-1.6, -COUNTER_FRONT + 0.6, 2.2), root, lights=False)
    return root, w


def stall_lean(name="stall-lean"):
    """A plastered lean-to: a slate roof falling to the street, a striped awning out on two poles, a window beside the counter."""
    root = empty(name)
    w = 6.0
    back_z, front_z = 3.25, 2.65
    roof_front, roof_back = -COUNTER_FRONT - 0.15, BACK + 0.25

    def roof_at(y):
        return front_z + (back_z - front_z) * (y - roof_front) / (roof_back - roof_front) - 0.06

    floor(w, "wood", root)
    box("back.wall", (0, BACK + 0.11, back_z / 2), (w, 0.22, back_z), "plaster", root, bevel=0)
    for side in (-1, 1):
        x = side * (w / 2 - 0.11)
        # Painted framing with plaster panels between.
        for y in (-COUNTER_FRONT + 0.08, 0.05, BACK + 0.1):
            beam("side.post", (x, y, 0), (x, y, roof_at(y)), 0.17, "painted-timber", root)
        for a, b in ((-COUNTER_FRONT + 0.16, -0.03), (0.13, BACK + 0.02)):
            sloped_wall("side.plaster", x, a, b, lambda y: roof_at(y) - 0.02, 0.14, "plaster", root)
        beam("side.rail", (x, -COUNTER_FRONT, 1.15), (x, BACK, 1.15), 0.1, "painted-timber", root)
    pent_roof(-w / 2 - 0.2, w / 2 + 0.2, roof_front, front_z, roof_back, back_z, root)
    beam("front.beam", (-w / 2, -COUNTER_FRONT + 0.08, front_z - 0.25), (w / 2, -COUNTER_FRONT + 0.08, front_z - 0.25), 0.18, "painted-timber", root)
    # A front wall to the right of the counter with a window in it (x 1.1 .. 2.89).
    x0, x1 = 1.1, w / 2 - 0.11
    pane = (1.45, 2.55, 0.95, 2.0)
    front_y = -COUNTER_FRONT + 0.08
    for a, b, z0, z1 in [(x0, x1, 0, pane[2]), (x0, x1, pane[3], front_z - 0.34), (x0, pane[0], pane[2], pane[3]), (pane[1], x1, pane[2], pane[3])]:
        box("front.plaster", ((a + b) / 2, front_y, (z0 + z1) / 2), (b - a, 0.14, z1 - z0), "plaster", root, bevel=0)
    beam("front.post", (x0, front_y, 0), (x0, front_y, front_z - 0.3), 0.17, "painted-timber", root)
    glazed_window("front.window", (pane[0] + pane[1]) / 2, pane[2], pane[1] - pane[0], pane[3] - pane[2], front_y - 0.02, root)
    counter(-w / 2 + 0.2, x0 - 0.1, root)
    # The awning: canvas in stripes from under the front beam out to a rail on two poles.
    out_y, out_z, in_z = -COUNTER_FRONT - 0.42, 2.25, front_z - 0.2
    stripes = 14
    for i in range(stripes):
        a, b = -w / 2 + i * w / stripes, -w / 2 + (i + 1) * w / stripes
        cloth = mesh(
            "awning.stripe",
            [(a, -COUNTER_FRONT + 0.05, in_z), (b, -COUNTER_FRONT + 0.05, in_z), (b, out_y, out_z), (a, out_y, out_z)],
            [(0, 3, 2, 1)],
            "cloth" if i % 2 == 0 else "linen",
            root,
        )
        cloth.modifiers.new("ClothThickness", "SOLIDIFY").thickness = 0.02
        box("awning.flap", ((a + b) / 2, out_y, out_z - 0.11), (b - a - 0.01, 0.02, 0.2), "cloth" if i % 2 == 0 else "linen", root, bevel=0)
    beam("awning.rail", (-w / 2 - 0.05, out_y, out_z - 0.02), (w / 2 + 0.05, out_y, out_z - 0.02), 0.08, "wood", root)
    for x in (-w / 2 + 0.05, w / 2 - 0.05):
        beam("awning.pole", (x, out_y, 0), (x, out_y, out_z), 0.09, "wood", root)
    lantern("lantern", (-0.4, -COUNTER_FRONT + 0.4, front_z - 0.6), root, lights=False)
    return root, w


STALLS = {"stall-timber": stall_timber, "stall-stone": stall_stone, "stall-lean": stall_lean}

# The stone booth's walls stand 0.3 m thick; the others' 0.05 to 0.2.
WALL_INSET = {"stall-timber": 0.1, "stall-stone": 0.32, "stall-lean": 0.2}
