"""Town buildings from parameters (#11468): a design (designs.json) built in a palette set (palette.json).

A design gives a footprint, storeys, each storey's construction, a roof form and the ground storey's bays (windows, doors
and counter bays); a set gives each material slot one named finish from the central palette. `variants()` pairs every
design with every set whose settlement types it shares, in each of its variants (#11488), and `generate()` builds one in Blender's frame (Z up, front toward
-Y, origin at the middle of the footprint on the ground) and returns its root with the anchors the kit needs, all computed
from the same numbers that placed the geometry: the entrance, the keeper's spot, the room an interior block fills and what
it keeps clear, the chimney tops and the hanging sign. export_kit.py exports each variant as a kit piece.

Materials are named `<slot>.<finish>` (`wall.buff-dressed`, `roof.terracotta`), so every variant of one finish shares
one material and one texture; the finish's tint is baked into the kit as the material's colour factor.
"""

from __future__ import annotations

import json
import math
import random
from pathlib import Path
from typing import NamedTuple

from buildings import barrel, bench, lantern, planter
from geometry import ROOT, beam, box, empty, mesh
from mathutils import Vector

HERE = Path(__file__).resolve().parent
UNSIGNED = "unsigned"

# Openings, in metres above the floor.
WINDOW_SILL, WINDOW_HEIGHT = 0.85, 1.3
UPPER_SILL, UPPER_HEIGHT = 0.7, 1.15
DOOR_HEIGHT = 2.2
COUNTER_TOP, COUNTER_HEAD, COUNTER_DEPTH = 1.0, 2.25, 0.55
SHUTTER_SWING = 75  # degrees the counter shutter is swung up from hanging: its edge stays over a walker's head
KEEPER_BEHIND = 0.45  # the keeper stands this far behind the counter's inner edge
KEEPER_CLEAR = (0.5, 0.45)
DOOR_SWING = 78
DOOR_HINGE = 0.08  # a door's hinges stand this far inside the wall's outer face
CEILING = 0.16
JOIST = 0.16  # the ground storey's joists hang this far under its ceiling
ROOM_TOP = 2.6  # the room an interior fills stands this high above its floor, or up to the joists where they hang lower
PARTITION = 0.12
OVERHANG, GABLE_OVERHANG = 0.45, 0.35
THICKNESS = {"masonry": 0.42, "frame": 0.24, "planks": 0.12}
CORNER = 0.35  # the wall kept solid at each end of a front

# Upkeep (#11486): a kept building is the building as built; each later level is drawn as a wear overlay over it, the
# neglected one holding every mark the worn one does and more.
UPKEEP = ("kept", "worn", "neglected")
WEAR_LIFT = 0.012  # a wear mark stands this far proud of the face it marks
WEAR_CLEAR = 0.12  # and keeps this far from an opening's edge
WALL_PATCHES, WALL_TRIES = (1, 4), 24  # patches a wall face takes worn and neglected, and the places tried for them
MOSS_CLUMPS, MOSS_TUFTS = (2, 6), (3, 6)  # moss clumps a roof slope takes worn and neglected, and the tufts in a clump

# Mills (#11487): the wheel hangs beside the mill's back wall, which stands out over its water on a stone footing. The wheel
# turns about its axle and stands with its pit (the bearings, and a race mill's race wall, breast and sluice) at the water's
# height, which only the town knows: the kit builds them for water this far under the floor's ground, and export_kit cuts
# both out about the axle so the town can lift them to its own water.
WHEEL_WATER = 1.5  # the water under the ground the kit is built for (m)
WHEEL_DIP = 0.45  # how deep the wheel's lowest float stands in the water
WHEEL_GAP = 0.35  # between the back wall's face and the wheel's near rim
WHEEL_SPIN = {"undershot": -0.6, "breast": -0.5}  # radians a second about the axle: the bottom runs downstream (+x)
PIT_DEPTH = 3.0  # how far below the wheel's lowest float the pit's stonework reaches into the river bed
LOADING_DOOR = (1.2, 1.9)  # a hoist's loading door, width and height


def load():
    palette = json.loads((HERE / "palette.json").read_text())
    designs = json.loads((HERE / "designs.json").read_text())["designs"]
    return palette, designs


def definitions(palette):
    """Every named finish as a material definition for geometry.materials, named `<slot>.<finish>`."""
    result = {}
    for group, finishes in palette["finishes"].items():
        for name, finish in finishes.items():
            result[f"{group}.{name}"] = {
                "color": finish["tint"],
                "tint": finish["tint"],
                "roughness": finish["roughness"],
                "texture": palette["textures"][finish["texture"]],
                "tile_metres": finish.get("tile_metres", 2.0),
                "uv": "grain" if group in ("paint", "trim") else "world",
            }
    return result


def finishes_of(palette, set_name, index=1):
    """A set's slots as material names. Variant `index` wears its set's index-th alternates (a set's `alternates` list
    other finishes its slots may take, its own first), so variants of one design in one set differ in paint or planks."""
    chosen = palette["sets"][set_name]
    alternates = chosen.get("alternates", {})
    slots = {}
    for slot in ("lower", "upper", "paint", "roof", "planks", "trim"):
        options = [chosen[slot], *(option for option in alternates.get(slot, []) if option != chosen[slot])]
        slots[slot] = options[(index - 1) % len(options)].replace("/", ".")
    slots["dressing"] = "wall.buff-dressed"
    slots["chimney"] = "wall.bare-fieldstone"
    slots["thick-roof"] = palette["finishes"]["roof"][slots["roof"].split(".")[1]].get("thick", False)
    return slots


class Built(NamedTuple):
    """One kit building: its key, design and set names, the settlement types it suits, its variant number (1 is the design
    as written), the design it is built from and its finishes."""

    key: str
    design_name: str
    set_name: str
    suits: list
    index: int
    design: dict
    finishes: dict


def varied(design, index):
    """Variant `index` of a design (#11488). Variant 1 is the design as written. Each later one takes the next entry of
    every list in the design's `vary` (whose first entry is the design's own value): a front, upper window count, chimney,
    props or jetty; and steps its width, depth and roof rise through `vary`'s ranges. The front face stays where the
    design put it, so a deeper variant grows back from its street, and every anchor is computed from the result."""
    vary = design.get("vary")
    result = json.loads(json.dumps({k: v for k, v in design.items() if k != "vary"}))
    if index == 1 or not vary:
        return result
    count = vary["variants"]
    for field in ("front", "upper", "chimney", "props", "jetty"):
        if field in vary:
            options = vary[field]
            result[field] = json.loads(json.dumps(options[(index - 1) % len(options)]))
    # Ranges step evenly from their low end; a variant's own step is shuffled per field so width and depth don't rise together.
    for order, (field, path) in enumerate((("width", ("width",)), ("depth", ("depth",)), ("rise", ("roof", "rise")))):
        if field not in vary:
            continue
        low, high = vary[field]
        steps = [low + (high - low) * k / max(count - 2, 1) for k in range(count - 1)]
        step = steps[(index - 2 + order) % len(steps)]
        target = result
        for key in path[:-1]:
            target = target[key]
        target[path[-1]] = round(target[path[-1]] + step, 2)
    # Keep the front face where the design put it: a deeper body grows back.
    result["set_back"] = round(design.get("set_back", 0) + (result["depth"] - design["depth"]) / 2, 3)
    return result


def variants(palette, designs):
    """Every design in every set it shares a settlement type with, in each of its variants (`vary.variants`, 1 by default).
    Variant 1 keeps the key `<design>-<set>`; later ones add `-<n>`."""
    for design_name, design in designs.items():
        for set_name, chosen in palette["sets"].items():
            suits = [kind for kind in design["settlements"] if kind in chosen["settlements"]]
            if not suits:
                continue
            for index in range(1, design.get("vary", {}).get("variants", 1) + 1):
                key = f"{design_name}-{set_name}" + (f"-{index}" if index > 1 else "")
                yield Built(key, design_name, set_name, suits, index, varied(design, index), finishes_of(palette, set_name, index))


class Plan:
    """The numbers one design builds from, shared by the geometry and the anchors."""

    def __init__(self, design):
        self.d = design
        self.w, self.depth = design["width"], design["depth"]
        self.floor = design["plinth"]
        self.storeys = design["storeys"]
        self.jetty = design.get("jetty", 0) if self.storeys > 1 else 0
        self.walls = design["walls"]
        self.ground_top = self.floor + design["ground"]
        self.eaves = self.ground_top + (design.get("storey", 0) if self.storeys > 1 else 0)
        # A design may stand its body back from (or forward of) the middle of its slot: front and back in Blender y.
        self.front_y = -self.depth / 2 + design.get("set_back", 0)
        self.back_y = self.depth / 2 + design.get("set_back", 0)
        self.t0 = THICKNESS[self.walls[0]]
        self.bays = self.layout(design["front"])
        self.counter = next((bay for bay in self.bays if bay["kind"] == "counter"), None)
        self.door = next((bay for bay in self.bays if bay["kind"] == "door"), None)
        # A barn's doors stand taller than a house's (#11483).
        self.door_height = design.get("door_height", DOOR_HEIGHT)

    def layout(self, front):
        """Each bay's middle across the front: the wall left between them shared out evenly."""
        spare = self.w - 2 * CORNER - sum(bay["width"] for bay in front)
        if spare < 0:
            raise SystemExit(f"bays {front} do not fit a {self.w} m front")
        gap = spare / (len(front) + 1) if len(front) > 1 or front[0]["kind"] != "counter" else spare / 2
        x, bays = -self.w / 2 + CORNER + gap, []
        for bay in front:
            bays.append({**bay, "x": x + bay["width"] / 2})
            x += bay["width"] + gap
        return bays

    def hole(self, bay):
        x0, x1 = bay["x"] - bay["width"] / 2, bay["x"] + bay["width"] / 2
        if bay["kind"] == "window":
            return x0, x1, self.floor + WINDOW_SILL, self.floor + WINDOW_SILL + WINDOW_HEIGHT
        if bay["kind"] == "door":
            return x0, x1, self.floor - 0.02, self.floor + self.door_height
        return x0, x1, self.floor + COUNTER_TOP, self.floor + COUNTER_HEAD

    def room_walls(self):
        """The faces the ground floor's room ends at, Blender y: the front wall's inside, and at the back the partition's
        face where one stands in the house, else the back wall's inside."""
        front_in, back_in = self.front_y + self.t0, self.back_y - self.t0
        partition = front_in + self.d["room"]["depth"]
        return front_in, min(partition, back_in), partition < back_in - 0.1

    def room_top(self):
        """The room's ceiling: the underside of the joists, at most ROOM_TOP above the floor."""
        return min(self.floor + ROOM_TOP, self.ground_top - CEILING - JOIST)

    def door_reach(self):
        """How far inside the front's outer face an open door's leaves stand: hinge, swung leaf and its straps, Blender y."""
        leaves = 2 if self.door["width"] > 1.4 else 1
        return DOOR_HINGE + self.door["width"] / leaves * math.sin(math.radians(DOOR_SWING)) + 0.06

    def keeper_y(self):
        return self.front_y + self.t0 + COUNTER_DEPTH + KEEPER_BEHIND

    def anchors(self):
        """The kit's anchors in the game's frame (x, up, z toward the street)."""
        result = {}
        if self.counter:
            cx = self.counter["x"]
            result["counter"] = True
            result["entrance"] = [round(cx, 4), 1.3, round(-self.front_y + 0.35, 4)]
            result["keeper"] = [round(cx, 4), 0, round(-self.keeper_y(), 4)]
        else:
            result["entrance"] = [round(self.door["x"], 4), 1.3, round(-self.front_y + 0.2, 4)]
            # The keeper of a door is talked to outside it, beside the step.
            result["keeper"] = [round(self.door["x"] - 0.2, 4), 0, round(-self.front_y + 0.75, 4)]
        room = self.d.get("room")
        if room:
            front_in, back_in, _ = self.room_walls()
            inner = -front_in  # the front wall's inside face, game z
            middle = self.counter["x"] if self.counter else self.door["x"]
            half = min(middle + self.w / 2, self.w / 2 - middle) - self.t0 - 0.05
            back = -back_in  # an interior stands from here, so its back is against the wall or partition
            front = inner - (COUNTER_DEPTH + 0.05 if self.counter else 0.5)
            if not self.counter and self.d.get("door") == "open":
                front = min(front, -(self.front_y + self.door_reach()) - 0.02)  # in front of the open leaves
            top = self.room_top()
            result["space"] = {
                "min": [round(middle - half, 4), round(self.floor + 0.005, 4), round(back, 4)],
                "max": [round(middle + half, 4), round(top, 4), round(front, 4)],
            }
            if self.counter:
                ky = -self.keeper_y()
                result["clear"] = [{"min": [round(middle - KEEPER_CLEAR[0], 4), 0, round(ky - KEEPER_CLEAR[1], 4)],
                                    "max": [round(middle + KEEPER_CLEAR[0], 4), 2, round(ky + KEEPER_CLEAR[1], 4)]}]
            else:
                dw = self.door["width"]
                result["clear"] = [{"min": [round(self.door["x"] - dw / 2 - 0.45, 4), round(self.floor, 4), round(inner - 1.6, 4)],
                                    "max": [round(self.door["x"] + dw / 2 + 0.45, 4), round(top, 4), round(-self.front_y, 4)]}]
        return result


def panels(name, span, z0, z1, holes, material, thickness, parent, y=0):
    """A wall across x at one y, from z0 to z1, as panels round its openings."""
    xs = sorted({-span / 2, span / 2, *(v for hole in holes for v in hole[:2])})
    zs = sorted({z0, z1, *(v for hole in holes for v in hole[2:] if z0 < v < z1)})
    for xi, (left, right) in enumerate(zip(xs, xs[1:])):
        for zi, (bottom, top) in enumerate(zip(zs, zs[1:])):
            x, z = (left + right) / 2, (bottom + top) / 2
            if any(h[0] < x < h[1] and h[2] < z < h[3] for h in holes):
                continue
            box(f"{name}.{xi}.{zi}", (x, y, z), (right - left, thickness, top - bottom), material, parent, bevel=0)


def window(name, x, z, width, height, thickness, f, parent, room, masonry, shutters=True):
    """A window in a wall frame whose outer face is y = -thickness/2: frame and shutters in paint, a recess or the room."""
    module = empty(name, (x, -thickness / 2, z), parent=parent)
    box("window.glass", (0, thickness * 0.45, height / 2), (width - 0.1, 0.012, height - 0.1), "glass", module, bevel=0)
    if not room:
        box("window.back", (0, thickness + 0.25, height / 2), (width, 0.06, height), "interior", module)
        box("window.light", (0, thickness + 0.2, height * 0.5), (width * 0.85, 0.02, height * 0.8), "window", module, bevel=0)
    for side in (-1, 1):
        box("curtain", (side * width * 0.36, thickness * 0.6, height * 0.52), (width * 0.22, 0.04, height * 0.85), "curtain", module, bevel=0)
        box("window.jamb", (side * (width / 2 - 0.04), 0.05, height / 2), (0.08, 0.12, height), f["paint"], module, bevel=0)
        if shutters:
            leaf = empty("shutter.hinge", (side * (width / 2 + 0.02), -0.06, 0), parent=module)
            leaf.rotation_euler.z = math.radians(side * 12)
            for i in range(3):
                box("shutter.board", (side * (i + 0.5) * width / 6, 0, height / 2), (width / 6 - 0.012, 0.045, height - 0.04), f["paint"], leaf, bevel=0)
            for level in (height * 0.22, height * 0.78):
                box("shutter.ledge", (side * width / 4, -0.03, level), (width / 2 - 0.06, 0.03, 0.08), f["paint"], leaf, bevel=0)
    box("window.bar", (0, thickness * 0.4, height / 2), (0.04, 0.05, height), f["trim"], module, bevel=0)
    box("window.bar", (0, thickness * 0.4, height * 0.55), (width, 0.05, 0.04), f["trim"], module, bevel=0)
    if masonry:
        box("window.lintel", (0, 0, height + 0.12), (width + 0.4, 0.12, 0.24), f["dressing"], module)
        box("window.sill", (0, -0.06, -0.05), (width + 0.3, 0.24, 0.1), f["dressing"], module)
    else:
        box("window.head", (0, -0.02, height + 0.05), (width + 0.24, 0.1, 0.1), f["paint"], module)
        box("window.sill", (0, -0.08, -0.04), (width + 0.3, 0.2, 0.08), f["paint"], module)
    return module


def door(plan, bay, thickness, f, parent, masonry, open_):
    x, dw, floor = bay["x"], bay["width"], plan.floor
    leaves = 2 if dw > 1.4 else 1
    for side in (-1, 1):
        box("door.post", (x + side * (dw / 2 + 0.06), -thickness / 2 - 0.03, floor + plan.door_height / 2), (0.14, 0.16, plan.door_height), f["trim"], parent)
    lintel = f["dressing"] if masonry else f["trim"]
    box("door.lintel", (x, -thickness / 2 - 0.03, floor + plan.door_height + 0.12), (dw + 0.5, 0.18, 0.24), lintel, parent)
    span = dw / leaves
    for i in range(leaves):
        side = -1 if i == 0 else 1
        hinge_x = x + side * dw / 2
        leaf = empty("door.hinge", (hinge_x, -thickness / 2 + DOOR_HINGE, floor), parent=parent)
        if open_:
            leaf.rotation_euler.z = math.radians(-side * DOOR_SWING)
        boards = max(3, round(span / 0.2))
        for b in range(boards):
            box("door.plank", (-side * (b + 0.5) * span / boards, 0, plan.door_height / 2), (span / boards - 0.01, 0.07, plan.door_height - 0.04), f["paint"], leaf, bevel=0)
        for z in (0.35, plan.door_height - 0.35):
            box("door.strap", (-side * span * 0.45, -0.045, z), (span * 0.8, 0.02, 0.06), "iron", leaf, bevel=0)
    if floor > 0.1:
        for i in range(2):
            box("door.step", (x, -thickness / 2 - 0.3 - i * 0.3, floor * (1 - i * 0.5) / 2), (dw + 0.6 + i * 0.3, 0.6, floor * (1 - i * 0.5)), f["dressing"], parent)


def counter(plan, bay, thickness, f, parent):
    """A counter bay: a board to serve across, the shutter hinged at its top, swung up and propped on two poles."""
    x, width, floor = bay["x"], bay["width"], plan.floor
    outer = plan.front_y
    top = floor + COUNTER_TOP
    box("counter.top", (x, outer + (thickness + COUNTER_DEPTH) / 2 - 0.12, top), (width + 0.1, thickness + COUNTER_DEPTH + 0.24, 0.08), f["trim"], parent)
    box("counter.shelf", (x, outer + thickness + COUNTER_DEPTH / 2, floor + 0.45), (width - 0.1, COUNTER_DEPTH - 0.1, 0.04), f["trim"], parent, bevel=0)
    for side in (-1, 1):
        box("counter.end", (x + side * (width / 2 - 0.05), outer + thickness + COUNTER_DEPTH / 2, floor + COUNTER_TOP / 2), (0.08, COUNTER_DEPTH, COUNTER_TOP - 0.04), f["trim"], parent)
        box("counter.post", (x + side * (width / 2 + 0.06), outer - 0.03, floor + COUNTER_HEAD / 2), (0.14, 0.16, COUNTER_HEAD), f["trim"], parent)
    box("counter.head", (x, outer - 0.03, floor + COUNTER_HEAD + 0.08), (width + 0.4, 0.18, 0.18), f["trim"], parent)
    scales = empty("counter.scales", (x + width * 0.3, outer + 0.2, top + 0.04), parent=parent)
    box("scales.base", (0, 0, 0.02), (0.24, 0.16, 0.04), f["trim"], scales)
    beam("scales.post", (0, 0, 0.04), (0, 0, 0.36), 0.025, "iron", scales)
    beam("scales.arm", (-0.17, 0, 0.36), (0.17, 0, 0.36), 0.018, "iron", scales)
    for s in (-1, 1):
        box("scales.pan", (s * 0.17, 0, 0.2), (0.13, 0.13, 0.015), "iron", scales, bevel=0)
    hinge_z = floor + COUNTER_HEAD + 0.02
    drop = COUNTER_HEAD - COUNTER_TOP + 0.05
    hinge = empty("shutter.hinge", (x, outer - 0.1, hinge_z), parent=parent)
    hinge.rotation_euler.x = math.radians(-SHUTTER_SWING)
    span = width + 0.12
    boards = max(3, round(span / 0.24))
    for i in range(boards):
        box("shutter.board", (-span / 2 + (i + 0.5) * span / boards, 0, -drop / 2), (span / boards - 0.012, 0.05, drop), f["paint"], hinge, bevel=0)
    for z in (-0.18, -drop + 0.18):
        box("shutter.ledge", (0, 0.04, z), (span - 0.2, 0.04, 0.09), f["paint"], hinge, bevel=0)
    reach = drop * math.sin(math.radians(SHUTTER_SWING))
    low = hinge_z - drop * math.cos(math.radians(SHUTTER_SWING))
    for px in (x - width / 2 + 0.12, x + width / 2 - 0.12):
        beam("shutter.pole", (px, outer - 0.1 - reach - 0.25, 0), (px, outer - 0.1 - reach + 0.02, low + 0.02), 0.06, f["trim"], parent)
    return reach


def quoins(plan, f, parent, z0, z1, wall_front, wall_back):
    """Dressed corner stones up a masonry storey, long and short in turn."""
    course = 0.32
    for cx in (-plan.w / 2, plan.w / 2):
        for cy in (wall_front, wall_back):
            for i in range(int((z1 - z0) / course)):
                z = z0 + (i + 0.5) * course
                long_x = i % 2 == 0
                sx, sy = (0.55, 0.3) if long_x else (0.3, 0.55)
                box("quoin", (cx - math.copysign(sx / 2 - 0.02, cx), cy - math.copysign(sy / 2 - 0.02, cy), z),
                    (sx, sy, course - 0.03), f["dressing"], parent, bevel=0.02)


class Face(NamedTuple):
    """One wall of a storey as storey() builds it: its frame (a point and turn about Z in the building's frame, the wall
    running across the frame's x with its outer face toward the frame's -y), span, thickness, construction, finish and
    height, and its openings (x0, x1, z0, z1) with the windows set in them (x, sill, width, height)."""

    side: str
    span: float
    point: tuple
    angle: float
    t: float
    construction: str
    material: str
    z0: float
    z1: float
    holes: list
    windows: list

    def outer(self):
        """The frame's y of the face a passer-by sees: a frame wall's infill stands back between its posts."""
        return 0.08 - self.t / 2 if self.construction == "frame" else -self.t / 2


def wall_faces(plan, index, f):
    """A storey's four walls with their openings: what storey() builds and wear() marks."""
    construction = plan.walls[min(index, len(plan.walls) - 1)]
    t = THICKNESS[construction]
    material = {"masonry": f["lower"] if index == 0 else f["upper"], "frame": f["upper"], "planks": f["planks"]}[construction]
    z0 = 0 if index == 0 else plan.ground_top
    z1 = plan.ground_top if index == 0 else plan.eaves
    jetty = plan.jetty if index > 0 else 0
    front, back = plan.front_y - jetty, plan.back_y
    w = plan.w
    sides = [
        ("front", w, (0, front + t / 2, 0), 0),
        ("back", w, (0, back - t / 2, 0), 180),
        ("right", back - front - 2 * t, (w / 2 - t / 2, (front + back) / 2, 0), 90),
        ("left", back - front - 2 * t, (-w / 2 + t / 2, (front + back) / 2, 0), -90),
    ]
    faces = []
    for side, span, point, angle in sides:
        holes = []
        windows = []
        if side == "front" and index == 0:
            for bay in plan.bays:
                hole = plan.hole(bay)
                holes.append(hole)
                if bay["kind"] == "window":
                    windows.append((bay["x"], hole[2], bay["width"], hole[3] - hole[2]))
        elif side == "front":
            count = plan.d["upper"]
            xs = [-w / 2 + (i + 1) * w / (count + 1) for i in range(count)]
            if plan.d.get("hoist") and index == plan.storeys - 1:
                # A mill's hoist (#11487): the top storey's middle opening is the loading door its sacks come up through.
                xs = [x for x in xs if abs(x) > LOADING_DOOR[0]]
                holes.append((-LOADING_DOOR[0] / 2, LOADING_DOOR[0] / 2, z0 + 0.1, z0 + 0.1 + LOADING_DOOR[1]))
            for x in xs:
                holes.append((x - 0.5, x + 0.5, z0 + UPPER_SILL, z0 + UPPER_SILL + UPPER_HEIGHT))
                windows.append((x, z0 + UPPER_SILL, 1.0, UPPER_HEIGHT))
        elif side in ("right", "left") and span > 4:
            sill = z0 + (WINDOW_SILL + plan.floor if index == 0 else UPPER_SILL)
            holes.append((-0.45, 0.45, sill, sill + 1.1))
            windows.append((0, sill, 0.9, 1.1))
        elif side == "back" and index > 0:
            holes.append((-0.45, 0.45, z0 + UPPER_SILL, z0 + UPPER_SILL + 1.1))
            windows.append((0, z0 + UPPER_SILL, 0.9, 1.1))
        faces.append(Face(side, span, point, angle, t, construction, material, z0, z1, holes, windows))
    return faces


def storey(plan, index, f, root):
    """One storey's four walls with their openings and construction detail."""
    faces = wall_faces(plan, index, f)
    construction, t, material = faces[0].construction, faces[0].t, faces[0].material
    z0, z1 = faces[0].z0, faces[0].z1
    jetty = plan.jetty if index > 0 else 0
    front, back = plan.front_y - jetty, plan.back_y
    w = plan.w
    room = bool(plan.d.get("room")) and index == 0
    side_in_room = False
    masonry = construction == "masonry"
    if room:
        # A side window stands in the middle of its wall: one that opens on the room shows the room, not a backing board.
        room_front, room_back, _ = plan.room_walls()
        side_in_room = room_front < (front + back) / 2 < room_back
    for side, span, point, angle, *_, holes, windows in faces:
        frame = empty(f"storey{index}.{side}", point, angle, root)
        if construction == "frame":
            # Posts at the corners and between openings, rails at sill and head, the infill set back between them.
            panels(f"{side}.infill", span, z0, z1, holes, material, t - 0.08, frame, y=0.04)
            posts = sorted({-span / 2 + 0.1, span / 2 - 0.1, *(v + s * 0.08 for h in holes for v, s in ((h[0], -1), (h[1], 1)))})
            for x in posts:
                box("frame.post", (x, -0.02, (z0 + z1) / 2), (0.18, t, z1 - z0), f["trim"], frame)
            for z in (z0 + 0.09, z1 - 0.09):
                box("frame.rail", (0, -0.03, z), (span + 0.04, t + 0.02, 0.18), f["trim"], frame)
            for sign in (-1, 1):
                if not any(abs(sign * span / 2 - h[0]) < 1.3 or abs(sign * span / 2 - h[1]) < 1.3 for h in holes):
                    beam("frame.brace", (sign * (span / 2 - 0.15), -0.06, z0 + 0.2), (sign * (span / 2 - 1.1), -0.06, z1 - 0.2), 0.14, f["trim"], frame)
        else:
            panels(f"{side}.wall", span, z0, z1, holes, material, t, frame)
            if construction == "planks":
                for x in (-span / 2 + 0.06, span / 2 - 0.06):
                    box("corner.board", (x, -t / 2 - 0.02, (z0 + z1) / 2), (0.16, 0.05, z1 - z0), f["trim"], frame)
                if plan.floor > 0.1:
                    box("sill.stones", (0, 0, plan.floor / 2), (span + 0.1, t + 0.12, plan.floor), f["chimney"], frame)
        for i, (x, z, ww, wh) in enumerate(windows):
            window(f"{side}.window.{i}", x, z, ww, wh, t, f, frame, room and (side == "front" or side_in_room), masonry,
                   shutters=side == "front" or index > 0)
        if side == "front" and index == 0:
            for bay in plan.bays:
                if bay["kind"] == "door":
                    door(plan, {**bay}, t, f, frame, masonry, plan.d.get("door") == "open")
                elif bay["kind"] == "counter":
                    counter_in_frame(plan, bay, t, f, frame)
    if construction == "masonry":
        quoins(plan, f, root, z0, z1, front, back)
    if jetty:
        # The upper floor's joists run out over the street under the jetty.
        count = round(w / 0.55)
        for i in range(count + 1):
            x = -w / 2 + 0.1 + i * (w - 0.2) / count
            box("jetty.joist", (x, plan.front_y - jetty / 2 + 0.05, z0 - 0.08), (0.14, jetty + 0.3, 0.16), f["trim"], root, bevel=0)
    return t


def counter_in_frame(plan, bay, thickness, f, frame):
    """The counter bay is built in the building's frame; the front wall's frame sits at y = front + t/2."""
    holder = empty("counter.bay", (0, -(plan.front_y + thickness / 2), 0), parent=frame)
    counter(plan, bay, thickness, f, holder)


def gable(name, points, thickness, material, parent):
    """A triangular gable wall: three points in one vertical plane, pushed through by `thickness` along its normal."""
    a, b, c = (tuple(p) for p in points)
    normal_axis = 1 if abs(a[0] - b[0]) > 1e-6 else 0
    offset = [0, 0, 0]
    offset[normal_axis] = thickness
    back = [tuple(p[i] + offset[i] for i in range(3)) for p in (a, b, c)]
    faces = [(0, 1, 2), (5, 4, 3), (0, 3, 4, 1), (1, 4, 5, 2), (2, 5, 3, 0)]
    obj = mesh(name, [a, b, c, *back], faces, material, parent)
    outward(obj)
    return obj


def slab(name, corners, thickness, material, parent, along_axis):
    """A roof plane from four corners (eave left, eave right, top right, top left), thickened, courses along the eave."""
    obj = mesh(name, corners, [(0, 1, 2, 3)], material, parent)
    if obj.data.polygons[0].normal.z < 0:
        obj.data.flip_normals()
    tile = 2.4
    eave = corners[0]
    for loop in obj.data.loops:
        v = obj.data.vertices[loop.vertex_index].co
        up = math.dist((0, v.y if along_axis == 0 else v.x, v.z), (0, eave[1] if along_axis == 0 else eave[0], eave[2]))
        obj.data.uv_layers.active.data[loop.index].uv = (v[along_axis] / tile, up / tile)
    solid = obj.modifiers.new("RoofThickness", "SOLIDIFY")
    solid.thickness = thickness
    return obj


def outward(obj):
    """Winds a closed mesh's faces outward."""
    import bmesh

    work = bmesh.new()
    work.from_mesh(obj.data)
    bmesh.ops.recalc_face_normals(work, faces=work.faces)
    work.to_mesh(obj.data)
    work.free()


def roof_planes(plan, f):
    """Each roof slab as roof() lays it: its name, its corners (eave, eave, top, top, Blender frame; the eave first) and the
    axis its courses run along. The slab's thickness hangs below these corners, so they are its upper face."""
    form = plan.d["roof"]["form"]
    rise = plan.d["roof"]["rise"]
    h, w = plan.eaves, plan.w
    front, back = plan.front_y - plan.jetty, plan.back_y
    thatch = 0.15 if f["thick-roof"] else 0
    planes = []
    if form == "gable-along":
        ox, oy = GABLE_OVERHANG, OVERHANG + thatch
        ridge_y, ridge_z = (front + back) / 2, h + rise
        drop = rise * oy / ((back - front) / 2)
        for y_eave, label in ((front - oy, "front"), (back + oy, "back")):
            corners = [(-w / 2 - ox, y_eave, h - drop), (w / 2 + ox, y_eave, h - drop), (w / 2 + ox, ridge_y, ridge_z), (-w / 2 - ox, ridge_y, ridge_z)]
            if label == "back":
                corners = [corners[1], corners[0], corners[3], corners[2]]
            planes.append((f"roof.{label}", corners, 0))
    elif form == "gable-across":
        ox, oy = OVERHANG + thatch, GABLE_OVERHANG
        ridge_z = h + rise
        drop = rise * ox / (w / 2)
        for sign in (-1, 1):
            corners = [(sign * (w / 2 + ox), front - oy, h - drop), (sign * (w / 2 + ox), back + oy, h - drop), (0, back + oy, ridge_z), (0, front - oy, ridge_z)]
            if sign < 0:
                corners = [corners[1], corners[0], corners[3], corners[2]]
            planes.append((f"roof.side{sign}", corners, 1))
    else:
        ox, oy = 0.3, 0.35
        high, low = h + rise, h
        slope = rise / (back - front)
        corners = [(w / 2 + ox, back + oy, low - slope * oy), (-w / 2 - ox, back + oy, low - slope * oy), (-w / 2 - ox, front - oy, high + slope * oy), (w / 2 + ox, front - oy, high + slope * oy)]
        planes.append(("roof.pent", corners, 0))
    return planes


def roof(plan, f, root, wall_t):
    """The roof over the walls, and the gables it leaves; returns the chimney tops' game points as Blender points."""
    form = plan.d["roof"]["form"]
    rise = plan.d["roof"]["rise"]
    thick = 0.38 if f["thick-roof"] else 0.14
    h = plan.eaves
    w = plan.w
    front, back = plan.front_y - plan.jetty, plan.back_y
    gable_material = f["upper"] if plan.storeys > 1 or plan.walls[0] != "masonry" else f["lower"]
    if plan.walls[-1] == "planks":
        gable_material = f["planks"]
    tops = []
    for name, corners, axis in roof_planes(plan, f):
        slab(name, corners, thick, f["roof"], root, axis)
    if form == "gable-along":
        # The ridge runs along the front; eaves to street and back, gables at the sides.
        ox, oy = GABLE_OVERHANG, OVERHANG + (0.15 if f["thick-roof"] else 0)
        ridge_y, ridge_z = (front + back) / 2, h + rise
        drop = rise * oy / ((back - front) / 2)
        for y_eave in (front - oy, back + oy):
            if not f["thick-roof"]:
                beam("roof.fascia", (-w / 2 - ox, y_eave, h - drop - 0.06), (w / 2 + ox, y_eave, h - drop - 0.06), 0.14, f["trim"], root)
        for x in (-w / 2 + wall_t / 2, w / 2 - wall_t / 2):
            gable("gable", [(x, front + 0.01, h), (x, back - 0.01, h), (x, ridge_y, ridge_z - 0.05)], wall_t * (1 if x < 0 else -1), gable_material, root)
            if not f["thick-roof"]:
                for y0, z0 in ((front - oy, h - drop), (back + oy, h - drop)):
                    xb = x + math.copysign(wall_t / 2 + ox - 0.05, x)
                    beam("roof.barge", (xb, y0, z0 + 0.05), (xb, ridge_y, ridge_z + 0.05), 0.16, f["trim"], root)
        ridge(f, root, (-w / 2 - ox - 0.05, ridge_y), (w / 2 + ox + 0.05, ridge_y), ridge_z, thick)
        # A chimney at the right or left gable end, or through the ridge off the middle.
        at = {"gable": (w / 2 - 0.55, ridge_y + 0.3, 1.0), "gable-left": (-w / 2 + 0.55, ridge_y + 0.3, 1.0), "ridge": (w * 0.18, ridge_y, 0.9)}
        if plan.d.get("chimney") in at:
            x, y, above = at[plan.d["chimney"]]
            tops.append(chimney(f, root, (x, y), h - 1.0, ridge_z + above))
    elif form == "gable-across":
        # The ridge runs back from the street; the gable faces it.
        ox, oy = OVERHANG + (0.15 if f["thick-roof"] else 0), GABLE_OVERHANG
        ridge_z = h + rise
        drop = rise * ox / (w / 2)
        for sign in (-1, 1):
            if not f["thick-roof"]:
                beam("roof.fascia", (sign * (w / 2 + ox), front - oy, h - drop - 0.06), (sign * (w / 2 + ox), back + oy, h - drop - 0.06), 0.14, f["trim"], root)
        for y, inward in ((front + wall_t / 2, 1), (back - wall_t / 2, -1)):
            gable("gable", [(-w / 2 + 0.01, y, h), (w / 2 - 0.01, y, h), (0, y, ridge_z - 0.05)], wall_t * inward * -1, gable_material, root)
            if not f["thick-roof"]:
                yb = y - inward * (wall_t / 2 + oy - 0.05)
                for sign in (-1, 1):
                    beam("roof.barge", (sign * (w / 2 + ox), yb, h - drop + 0.05), (0, yb, ridge_z + 0.05), 0.16, f["trim"], root)
        if plan.d["storeys"] == 1 and plan.d.get("upper"):
            loft = empty("loft.front", (0, front + wall_t / 2, 0), 0, root)
            window("gable.window", 0, h + 0.15, 0.8, 0.95, wall_t, f, loft, False, False, shutters=True)
        ridge(f, root, (0, front - oy - 0.05), (0, back + oy + 0.05), ridge_z, thick)
        # A chimney through the ridge toward the back, or toward the street.
        at = {"ridge": back - 1.2, "ridge-front": front + 1.2}
        if plan.d.get("chimney") in at:
            tops.append(chimney(f, root, (0.0, at[plan.d["chimney"]]), h - 1.0, ridge_z + 0.9))
    else:
        # A pent roof: high over the street, falling to the back.
        ox, oy = 0.3, 0.35
        high = h + rise
        slope = rise / (back - front)
        for x in (-w / 2 + wall_t / 2, w / 2 - wall_t / 2):
            # The side walls rise to meet the slope.
            pts = [(x, front + 0.01, h), (x, back - 0.01, h), (x, front + 0.01, high - 0.02)]
            gable("side.top", pts, wall_t * (1 if x < 0 else -1), gable_material, root)
        panels("front.top", w, h, high, [], gable_material, wall_t, empty("front.top", (0, front + wall_t / 2, 0), 0, root))
        beam("roof.fascia", (-w / 2 - ox, front - oy, high + slope * oy - 0.06), (w / 2 + ox, front - oy, high + slope * oy - 0.06), 0.16, f["trim"], root)
    return tops


def ridge(f, root, start, end, ridge_z, thick):
    """The ridge: a capping beam, or over a thick thatch a heavy roll that also closes the slabs' ends below the apex."""
    width, z = (0.22, ridge_z + 0.04) if not f["thick-roof"] else (0.22 + thick * 1.2, ridge_z - thick * 0.35)
    beam("roof.ridge", (*start, z), (*end, z), width, f["roof"], root)


def chimney(f, root, at, bottom, top):
    x, y = at
    box("chimney.stack", (x, y, (bottom + top) / 2), (0.7, 0.75, top - bottom), f["chimney"], root, bevel=0.02)
    box("chimney.cap", (x, y, top + 0.06), (0.92, 0.96, 0.12), f["dressing"], root)
    box("chimney.opening", (x, y, top + 0.125), (0.42, 0.44, 0.02), "iron", root, bevel=0)
    return (x, y, top + 0.2)


def sign(kind, position, f, parent):
    """A hanging sign on an iron bracket: its board swings about the chains' top (export_kit cuts it out)."""
    root = empty("service.sign." + kind, position, parent=parent)
    beam("sign.bracket", (0, 0.7, 0.4), (0, -0.22, 0.4), 0.065, "iron", root)
    beam("sign.brace", (0, 0.7, 0.07), (0, -0.1, 0.4), 0.035, "iron", root)
    for x in (-0.22, 0.22):
        beam("sign.chain", (x, -0.19, 0.4), (x, -0.19, 0.18), 0.022, "iron", root)
    box("sign.board", (0, -0.18, -0.2), (0.72, 0.1, 0.8), f["planks"], root)
    for x in (-0.36, 0.36):
        box("sign.edge", (x, -0.23, -0.2), (0.045, 0.03, 0.83), f["paint"], root)
    if kind == "mug":
        box("mug.body", (-0.04, -0.247, -0.22), (0.27, 0.025, 0.34), "ceramic", root)
        for a, b in [((0.10, -0.25, -0.08), (0.25, -0.25, -0.08)), ((0.25, -0.25, -0.08), (0.25, -0.25, -0.30)), ((0.25, -0.25, -0.30), (0.10, -0.25, -0.30))]:
            beam("mug.handle", a, b, 0.04, "ceramic", root)
        beam("mug.foam", (-0.19, -0.25, -0.03), (0.1, -0.25, -0.03), 0.055, "ceramic", root)
    return root


def interior(plan, f, root):
    """The ground floor's room: its floor, ceiling joists and the partition it ends at; a closed building just a floor."""
    t = plan.t0
    inner_w = plan.w - 2 * t
    front_in, back_in = plan.front_y + t, plan.back_y - t
    box("room.floor", (0, (front_in + back_in) / 2, plan.floor - 0.04), (inner_w, back_in - front_in, 0.08), "wood", root, bevel=0)
    top = plan.ground_top
    box("room.ceiling", (0, (front_in + back_in) / 2, top - CEILING / 2), (inner_w, back_in - front_in, CEILING), "wood", root, bevel=0)
    room = plan.d.get("room")
    if not room:
        return
    for i in range(round(inner_w / 0.6)):
        x = -inner_w / 2 + (i + 0.5) * inner_w / round(inner_w / 0.6)
        box("room.joist", (x, (front_in + back_in) / 2, top - CEILING - JOIST / 2), (0.12, back_in - front_in, JOIST), f["trim"], root, bevel=0)
    _, room_back, partitioned = plan.room_walls()
    if partitioned:
        box("room.partition", (0, room_back + PARTITION / 2, (plan.floor + top) / 2), (inner_w, PARTITION, top - plan.floor), "interior", root, bevel=0)
    lantern("interior.lamp", ((plan.counter or plan.door)["x"], (front_in + room_back) / 2, top - 0.55), root, lights=False)


def props(plan, f, root):
    for name in plan.d.get("props", []):
        if name == "bench":
            x = plan.w / 2 - 1.0 if (plan.door or plan.counter)["x"] < plan.w / 2 - 2.2 else -plan.w / 2 + 1.0
            bench("bench", (x, plan.front_y - 0.55, 0.0), 1.3, root)
        elif name == "barrel":
            barrel("rain.barrel", (plan.w / 2 + 0.45, plan.front_y + 0.6, 0.02), root, scale=0.9)
        elif name == "planters" and plan.storeys > 1:
            count = plan.d["upper"]
            for i in range(count):
                x = -plan.w / 2 + (i + 1) * plan.w / (count + 1)
                planter(f"window.planter.{i}", (x, plan.front_y - plan.jetty - 0.3, plan.ground_top + UPPER_SILL - 0.2), 1.1, root)
        elif name == "woodpile":
            x0 = -plan.w / 2 - 0.05
            for row in range(4):
                for i in range(int((plan.depth - 1.6) / 0.21)):
                    y = plan.front_y + 0.8 + i * 0.21
                    beam("woodpile.log", (x0, y, 0.12 + row * 0.18), (x0 - 0.9, y, 0.12 + row * 0.18), 0.17, "wood", root)


def lamps(plan, root):
    bay = plan.counter or plan.door
    x = bay["x"] + bay["width"] / 2 + 0.4
    if x > plan.w / 2 - 0.2:
        x = bay["x"] - bay["width"] / 2 - 0.4
    lantern("entrance.lantern", (x, plan.front_y - 0.3, plan.floor + (COUNTER_HEAD if plan.counter else plan.door_height) + 0.1), root, lights=False)


def footing(plan, f, root):
    """A mill's stone footing (#11487): the body stands on it down into its water, hidden in the ground on the land side."""
    depth = plan.d.get("footing")
    if depth:
        box("footing", (0, (plan.front_y + plan.back_y) / 2, -depth / 2 + 0.01), (plan.w + 0.12, plan.depth + 0.12, depth), f["chimney"], root, bevel=0.03)


def hoist(plan, f, root):
    """A mill's hoist (#11487): a plank loading door in the top storey's front, a hood over it breaking the eave, and the hoist
    beam with its pulley and rope out over the street."""
    if not plan.d.get("hoist"):
        return
    z0 = plan.ground_top if plan.storeys > 1 else plan.floor
    front = plan.front_y - plan.jetty
    width, height = LOADING_DOOR
    t = THICKNESS[plan.walls[-1]]
    bottom, top = z0 + 0.1, z0 + 0.1 + height
    box("hoist.door", (0, front + t / 2, (bottom + top) / 2), (width - 0.04, 0.06, height - 0.04), f["planks"], root)
    for x in (-width / 2 - 0.06, width / 2 + 0.06):
        box("hoist.jamb", (x, front - 0.02, (bottom + top) / 2), (0.12, 0.1, height + 0.12), f["trim"], root)
    box("hoist.head", (0, front - 0.02, top + 0.06), (width + 0.24, 0.1, 0.12), f["trim"], root)
    # The hood: two little slopes over the door, out past the main roof's eave, ridged square to the wall.
    out, eave, apex, half = 1.35, top + 0.25, top + 1.05, width / 2 + 0.45
    for sign in (-1, 1):
        corners = [(sign * half, front - out, eave), (sign * half, front + 0.2, eave), (0, front + 0.2, apex), (0, front - out, apex)]
        if sign < 0:
            corners = [corners[1], corners[0], corners[3], corners[2]]
        slab(f"hoist.hood{sign}", corners, 0.12, f["roof"], root, 1)
    gable("hoist.gable", [(-half + 0.12, front - out + 0.1, eave), (half - 0.12, front - out + 0.1, eave), (0, front - out + 0.1, apex - 0.08)], 0.08, f["planks"], root)
    for sign in (-1, 1):
        beam("hoist.cheek", (sign * (half - 0.1), front, eave), (sign * (half - 0.1), front - out + 0.1, eave), 0.1, f["trim"], root)
    beam("hoist.beam", (0, front + 0.3, eave + 0.3), (0, front - out - 0.1, eave + 0.3), 0.2, "wood", root)
    box("hoist.pulley", (0, front - out + 0.15, eave + 0.05), (0.1, 0.32, 0.32), "iron", root, bevel=0)
    beam("hoist.rope", (0, front - out + 0.15, eave), (0, front - out + 0.15, plan.floor + 1.1), 0.035, "rope", root)
    box("hoist.hook", (0, front - out + 0.15, plan.floor + 1.02), (0.06, 0.06, 0.16), "iron", root, bevel=0)


def wheel(plan, f, root):
    """A mill's wheel and its pit (#11487), beside the back wall with the axle square to it, as two roots about the axle:
    `mill.wheel` turns, `mill.pit` stands still. An undershot wheel's floats dip into the stream and its outer bearing stands on a
    stone pier; a breast wheel turns in a race walled off the stream, under a sluice, against a curved breast."""
    spec = plan.d.get("wheel")
    if not spec:
        return None
    r, width, kind = spec["radius"], spec["width"], spec["kind"]
    count = spec.get("floats", 16)
    centre = (spec.get("at", 0.0), plan.back_y + WHEEL_GAP + width / 2, -WHEEL_WATER + r - WHEEL_DIP)
    turning = empty("mill.wheel", centre, 0, root)
    pit = empty("mill.pit", centre, 0, root)
    wall = -(width / 2 + WHEEL_GAP)  # the back wall's face, in the wheel's frame (y)
    water = -(r - WHEEL_DIP)
    bed = -r - PIT_DEPTH
    rim = r - 0.12
    # Two rims of straight felloes, spokes from the hub, floats (or a breast wheel's buckets) between the rims.
    for side in (-1, 1):
        y = side * (width / 2 - 0.07)
        for i in range(count):
            a0, a1 = 2 * math.pi * i / count, 2 * math.pi * (i + 1) / count
            beam("wheel.rim", (math.cos(a0) * rim, y, math.sin(a0) * rim), (math.cos(a1) * rim, y, math.sin(a1) * rim), 0.17, f["trim"], turning)
        for i in range(count // 2):
            a = 2 * math.pi * (i + 0.25) / (count // 2)
            beam("wheel.spoke", (0, y, 0), (math.cos(a) * (rim - 0.05), y, math.sin(a) * (rim - 0.05)), 0.13, f["trim"], turning)
    depth = 0.5 if kind == "undershot" else 0.34
    middle = (r + 0.08 - depth / 2) if kind == "undershot" else (r - depth / 2)
    for i in range(count):
        a = 2 * math.pi * (i + 0.5) / count
        board = box("wheel.float", (math.cos(a) * middle, 0, math.sin(a) * middle), (0.05, width - 0.04, depth), "wood", turning, bevel=0.01)
        board.rotation_euler.y = math.pi / 2 - a
        if kind == "breast":
            # A bucket's sole closes it toward the hub.
            a_mid = a + math.pi / count
            sole = box("wheel.sole", (math.cos(a_mid) * (r - depth), 0, math.sin(a_mid) * (r - depth)),
                       (2 * math.pi * (r - depth) / count + 0.02, width - 0.18, 0.04), "wood", turning, bevel=0)
            sole.rotation_euler.y = -(a_mid + math.pi / 2)
    box("wheel.hub", (0, 0, 0), (0.62, width * 0.55, 0.62), f["trim"], turning)
    for y in (-width * 0.28, width * 0.28):
        box("wheel.band", (0, y, 0), (0.68, 0.06, 0.68), "iron", turning, bevel=0)
    beam("wheel.axle", (0, wall - 0.25, 0), (0, width / 2 + 0.55, 0), 0.26, "wood", turning)

    # The pit: the axle's bearing on the wall, and the far bearing out in the stream.
    box("pit.bearing", (0, wall + 0.12, -0.24), (0.5, 0.24, 0.24), f["trim"], pit)
    far = width / 2 + 0.45
    if kind == "undershot":
        # A stone pier from the bed up to the far bearing.
        box("pit.pier", (0, far, (bed - 0.2) / 2), (0.95, 0.6, -bed - 0.2), f["chimney"], pit, bevel=0.03)
        box("pit.bearing", (0, far, -0.2), (0.55, 0.5, 0.2), f["trim"], pit)
    else:
        # The race: a stone wall along the stream, just over the water, a timber post carrying the far bearing on it, a curved
        # breast under the upstream side, and a sluice gate drawn up at the race's head.
        length = 2 * (r + 1.3)
        wall_top = water + 0.35
        box("pit.race", (0, far + 0.05, (bed + wall_top) / 2), (length, 0.55, wall_top - bed), f["chimney"], pit, bevel=0.03)
        box("pit.post", (0, far, (wall_top - 0.24) / 2), (0.3, 0.3, -wall_top - 0.24), f["trim"], pit)
        box("pit.bearing", (0, far, -0.2), (0.5, 0.45, 0.2), f["trim"], pit)
        steps = 8
        for i in range(steps):
            a0, a1 = math.pi * (1.0 + 0.45 * i / steps), math.pi * (1.0 + 0.45 * (i + 1) / steps)
            a = (a0 + a1) / 2
            board = box("pit.breast", (math.cos(a) * (r + 0.1), 0, math.sin(a) * (r + 0.1)),
                        (2 * math.sin((a1 - a0) / 2) * (r + 0.1) + 0.02, width + 0.12, 0.07), "wood", pit, bevel=0)
            board.rotation_euler.y = -(a + math.pi / 2)
        head = -(r + 1.05)
        for y in (wall + 0.15, far - 0.2):
            box("pit.sluice.post", (head, y, (bed + water + 1.0) / 2), (0.2, 0.2, water + 1.0 - bed), f["trim"], pit)
        box("pit.sluice.gate", (head, (wall + far) / 2, water + 0.45), (0.08, far - wall - 0.3, 0.7), f["planks"], pit)
        box("pit.sluice.head", (head, (wall + far) / 2, water + 1.05), (0.24, far - wall + 0.1, 0.18), f["trim"], pit)
    return turning, pit, spec


def ring(rng, centre, e1, e2, rx, ry, points=10):
    """An irregular patch about a centre, as a fan: its outline's radii jittered, wound so that e1 x e2 is its face."""
    outline = []
    for i in range(points):
        a = 2 * math.pi * i / points
        r = rng.uniform(0.62, 1.0)
        outline.append(tuple(centre[k] + (e1[k] * math.cos(a) * rx + e2[k] * math.sin(a) * ry) * r for k in range(3)))
    return [tuple(centre), *outline], [(0, 1 + i, 1 + (i + 1) % points) for i in range(points)]


class Marks:
    """The wear marks one building gathers at one upkeep level. Every mark is drawn from the building's own stream
    whatever the level, so the marks a level keeps are the same ones at every level that keeps them."""

    def __init__(self, key, level, root):
        self.rng = random.Random(f"wear/{key}")
        self.rank = UPKEEP.index(level)
        self.root = root
        self.count = 0

    def keep(self, rank):
        return rank <= self.rank

    def patch(self, rank, vertices, faces, material, parent):
        if self.keep(rank):
            self.count += 1
            mesh(f"wear.{self.count}", vertices, faces, material, parent)

    def box(self, rank, location, size, material, parent, turn=0.0):
        if self.keep(rank):
            self.count += 1
            holder = empty(f"wear.{self.count}", location, parent=parent)
            holder.rotation_euler.y = math.radians(turn)
            box(f"wear.{self.count}.box", (0, 0, 0), size, material, holder, bevel=0)


def clear_of(holes, x0, x1, z0, z1):
    return not any(x0 < h[1] + WEAR_CLEAR and h[0] - WEAR_CLEAR < x1 and z0 < h[3] + WEAR_CLEAR and h[2] - WEAR_CLEAR < z1 for h in holes)


def wall_marks(marks, face, frame, index):
    """A wall's marks by what it is built of: lime-wash fallen away in patches (the stone, or a frame's daub, under it),
    damp rising up a stone wall's foot, and on planks a mended board and boards gone grey."""
    rng = marks.rng
    y = face.outer() - WEAR_LIFT
    limewash = "limewash" in face.material
    planks = face.material.startswith("planks.")
    if limewash or planks:
        under = ("wear.daub" if face.construction == "frame" else "wear.bare-stone") if limewash else "wear.grey-plank"
        placed = 0
        for _ in range(WALL_TRIES):
            rx, ry = rng.uniform(0.2, 0.5), rng.uniform(0.16, 0.36)
            x, z = rng.uniform(-face.span / 2 + 0.3, face.span / 2 - 0.3), rng.uniform(face.z0 + 0.2, face.z1 - 0.2)
            vertices, faces = ring(rng, (x, y, z), (1, 0, 0), (0, 0, 1), rx, ry, points=14)
            fits = abs(x) + rx < face.span / 2 - 0.15 and face.z0 + 0.08 < z - ry and z + ry < face.z1 - 0.1
            if placed < WALL_PATCHES[-1] and fits and clear_of(face.holes, x - rx, x + rx, z - ry, z + ry):
                marks.patch(1 if placed < WALL_PATCHES[0] else 2, vertices, faces, under, frame)
                placed += 1
    if planks:
        # A mended board: one new plank, unweathered, up the wall between its openings.
        x = rng.uniform(-face.span / 2 + 0.4, face.span / 2 - 0.4)
        z0, z1 = face.z0 + 0.15, face.z1 - 0.15
        if clear_of(face.holes, x - 0.09, x + 0.09, z0, z1):
            marks.box(1, (x, y - 0.004, (z0 + z1) / 2), (0.17, 0.012, z1 - z0), "wear.fresh-plank", frame)
    elif not limewash and index == 0 and face.construction == "masonry":
        # Damp rising up a stone wall's foot: a band along it, its top ragged, broken where a door or counter comes down.
        damp = "wear.damp-masonry" if "dressed" in face.material else "wear.damp-fieldstone"
        steps = max(2, round(face.span / 0.35))
        xs = [-face.span / 2 + 0.05 + i * (face.span - 0.1) / steps for i in range(steps + 1)]
        tops = [rng.uniform(0.0, 1.0) for _ in xs]
        for rank, (low, high) in ((1, (0.18, 0.38)), (2, (0.35, 0.7))):
            if not marks.keep(rank) or marks.keep(rank + 1):
                continue  # each level draws its own band height from the same ragged line
            vertices, faces = [], []
            for i, x in enumerate(xs):
                vertices += [(x, y, 0.0), (x, y, low + (high - low) * tops[i])]
                if i and clear_of(face.holes, xs[i - 1], x, 0, high):
                    a = len(vertices) - 4
                    faces.append((a, a + 2, a + 3, a + 1))
            if faces:
                marks.patch(rank, vertices, faces, damp, frame)


def roof_marks(marks, plan, f, root):
    """A roof's marks: moss gathered low on every slope, and on a neglected roof a course slipped and the gap it left,
    or on thatch a hollow worn dark."""
    rng = marks.rng
    for _, corners, _ in roof_planes(plan, f):
        c0, c1, _, c3 = (Vector(c) for c in corners)
        along, up = c1 - c0, c3 - c0
        e1, e2 = along.normalized(), up.normalized()
        normal = e1.cross(e2)
        if normal.z < 0:
            e1, normal = -e1, -normal
        lift = normal * (WEAR_LIFT + 0.008)
        for n in range(MOSS_CLUMPS[-1]):
            # A clump of small tufts low on the slope, overlapping, the way moss spreads along the courses.
            a, b = rng.uniform(0.1, 0.9), rng.uniform(0.05, 0.45)
            count = rng.randint(*MOSS_TUFTS)
            for _ in range(count):
                da, db = rng.uniform(-0.5, 0.5), rng.uniform(-0.25, 0.25)
                rx, ry = rng.uniform(0.12, 0.32), rng.uniform(0.09, 0.2)
                at = a * along.length + da, b * up.length + db
                vertices, faces = ring(rng, c0 + e1 * at[0] + e2 * at[1] + lift, e1, e2, rx, ry, points=14)
                if rx < min(at[0], along.length - at[0]) - 0.05 and ry < at[1] - 0.02:
                    marks.patch(1 if n < MOSS_CLUMPS[0] else 2, vertices, faces, "wear.moss", root)
        a, b = rng.uniform(0.2, 0.8), rng.uniform(0.25, 0.7)
        if f["thick-roof"]:
            vertices, faces = ring(rng, c0 + along * a + up * b + lift, e1, e2, 0.8, 0.5)
            marks.patch(2, vertices, faces, "wear.worn-thatch", root)
            continue
        # A slipped course: a strip of the roof slid down the slope, the gap it left dark above it.
        width, course = rng.uniform(0.6, 1.1), 0.32
        centre = c0 + along * a + up * b
        gap = [centre + e1 * (sx * width / 2) + e2 * (sz * course / 2) + lift for sx, sz in ((-1, -1), (1, -1), (1, 1), (-1, 1))]
        marks.patch(2, gap, [(0, 1, 2, 3)], "wear.gap", root)
        slid = centre - e2 * (course * 0.7) + normal * 0.03
        turn = rng.uniform(-0.12, 0.12)
        side = e1 * math.cos(turn) + e2 * math.sin(turn)
        across = normal.cross(side)
        strip = [slid + side * (sx * width / 2) + across * (sz * course / 2) for sx, sz in ((-1, -1), (1, -1), (1, 1), (-1, 1))]
        marks.patch(2, strip, [(0, 1, 2, 3)], f["roof"], root)


def front_marks(marks, plan, f, face, frame):
    """The front's marks: a mended plank in a shut door, a window boarded over, and weeds along the wall's foot."""
    rng = marks.rng
    door_bay = plan.door
    if door_bay and plan.d.get("door") != "open":
        # One plank of a shut leaf replaced, new and unpainted.
        leaves = 2 if door_bay["width"] > 1.4 else 1
        span = door_bay["width"] / leaves
        boards = max(3, round(span / 0.2))
        side = -1 if rng.random() < 0.5 or leaves == 1 else 1
        b = rng.randrange(boards)
        x = door_bay["x"] + side * door_bay["width"] / 2 - side * (b + 0.5) * span / boards
        y = -face.t / 2 + DOOR_HINGE - 0.035 - 0.006
        marks.box(1, (x, y, plan.floor + plan.door_height / 2), (span / boards - 0.012, 0.01, plan.door_height - 0.06), "wear.fresh-plank", frame)
    if face.windows:
        x, z, width, height = face.windows[rng.randrange(len(face.windows))]
        for level in (0.22, 0.52, 0.8):
            marks.box(2, (x, -face.t / 2 - 0.035, z + height * level), (width, 0.03, 0.15), "wear.grey-plank", frame, turn=rng.uniform(-6, 6))
    low = [(h[0] - 0.5, h[1] + 0.5) for h in face.holes if h[2] < plan.floor + 0.5]
    for n in range(9):
        x = rng.uniform(-face.span / 2 + 0.15, face.span / 2 - 0.15)
        blades = [(rng.uniform(0, 2 * math.pi), rng.uniform(0.25, 0.6), rng.uniform(0.06, 0.2)) for _ in range(9)]
        if any(x0 < x < x1 for x0, x1 in low):
            continue
        rank = 1 if n < 2 else 2
        base = (x, -face.t / 2 - 0.1, 0.0)
        for turn, height, lean in blades:
            tip = (base[0] + math.cos(turn) * lean, base[1] - abs(math.sin(turn)) * lean, height)
            left = (base[0] - 0.035 * math.sin(turn), base[1] - 0.015, 0.0)
            right = (base[0] + 0.035 * math.sin(turn), base[1] + 0.015, 0.0)
            marks.patch(rank, [left, right, tip], [(0, 1, 2), (0, 2, 1)], "wear.weeds", frame)


def wear(key, design, f, level):
    """The wear overlay of one building at one upkeep level (#11486): marks laid over its faces from the same numbers that
    built them, in the building's frame, to stand with it. None at the kept level."""
    if level == "kept":
        return None
    plan = Plan(design)
    root = empty(f"{key}-{level}")
    marks = Marks(key, level, root)
    for index in range(plan.storeys):
        for face in wall_faces(plan, index, f):
            frame = empty(f"wear.storey{index}.{face.side}", face.point, face.angle, root)
            wall_marks(marks, face, frame, index)
            if face.side == "front" and index == 0:
                front_marks(marks, plan, f, face, frame)
    roof_marks(marks, plan, f, root)
    return root


def generate(key, design, f):
    """Builds one variant; returns its root, its anchors (game frame) and its chimney tops (Blender frame)."""
    plan = Plan(design)
    root = empty(key)
    root["design"] = json.dumps(design, sort_keys=True)
    wall_t = 0
    for index in range(plan.storeys):
        wall_t = storey(plan, index, f, root)
    interior(plan, f, root)
    tops = roof(plan, f, root, wall_t)
    footing(plan, f, root)
    hoist(plan, f, root)
    wheel(plan, f, root)
    lamps(plan, root)
    props(plan, f, root)
    anchors = plan.anchors()
    if design.get("sign") and plan.door:
        x = plan.door["x"] + plan.door["width"] / 2 + 0.75
        sign(design["sign"], (x, plan.front_y - 0.55, plan.floor + plan.door_height + 0.45), f, root)
    # A generous selection box over the whole body; the entrance stays its threshold.
    middle = -(plan.front_y + plan.back_y) / 2
    anchors["selection"] = {"centre": [0, round(plan.eaves / 2, 4), round(middle, 4)], "size": [plan.w, round(plan.eaves, 4), plan.depth]}
    return root, anchors, tops
