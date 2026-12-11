"""The walked farmland's kit pieces (#11483): a dry-stone wall run, a field gate, a hayrick and a scarecrow; and a trading post's
palisade (#11453).

Each is built at its own origin in Blender's frame (Z up, the game's +Z toward Blender -Y), like the rest of the kit, and
export_kit.py exports it as a dressing piece. The farmland draws them as vegetation copies, so each is also turned into a prop
mesh by authoring/tools/generators/kit-to-prop-mesh.py (`--roles`, one role per material). The barn is a generated building
(designs.json), so it comes in the palette sets with every other building.
"""

from __future__ import annotations

import math
import random

from mathutils import Euler

from geometry import beam, box, empty, mesh, rock


def dry_stone_wall(position=(0, 0, 0), length=2.4, height=1.05, seed=21):
    """A run of dry-stone field wall along local X: courses of rough stones laid without mortar, battered from 0.7 m at its
    foot to 0.45 m at its top, and a row of coping stones set on edge along it. Two stone colours, so the stones read apart.

    Runs laid end to end every `length` metres make a field's wall; a stone never reaches past the run's ends.
    """
    root = empty("drystone.wall", position)
    draw = random.Random(seed)
    base, top, coping = 0.7, 0.45, 0.24
    body = height - coping
    courses = 5
    course = body / courses
    for c in range(courses):
        middle = (c + 0.5) * course
        width = base + (top - base) * (middle / body)
        x = -length / 2 + (0 if c % 2 == 0 else -draw.uniform(0.12, 0.24))
        while x < length / 2 - 0.08:
            start = max(x, -length / 2)
            end = min(x + draw.uniform(0.34, 0.62), length / 2)
            tall = course * draw.uniform(0.62, 1.08)
            stone = box("drystone.stone", ((start + end) / 2, draw.uniform(-0.03, 0.03), middle + draw.uniform(-0.04, 0.03)),
                        (end - start - 0.035, width * draw.uniform(0.9, 1.05), tall),
                        "drystone" if draw.random() < 0.55 else "drystone-dark", root, bevel=0.045)
            stone.rotation_euler = (math.radians(draw.uniform(-4, 4)), math.radians(draw.uniform(-7, 7)), math.radians(draw.uniform(-4, 4)))
            x = end
    x = -length / 2 + 0.07
    while x < length / 2 - 0.06:
        thick = draw.uniform(0.09, 0.15)
        tall = draw.uniform(0.2, 0.28)
        stone = box("drystone.coping", (x + thick / 2, 0, body + tall / 2 - 0.02), (thick, top * draw.uniform(0.95, 1.1), tall),
                    "drystone-dark" if draw.random() < 0.5 else "drystone", root, bevel=0.025)
        stone.rotation_euler.y = math.radians(draw.uniform(-9, 9))
        x += thick + draw.uniform(0.0, 0.03)
    return root


def field_gate(position=(0, 0, 0), width=2.9, opened=78):
    """A five-bar timber field gate standing open (#11483): its hanging post at the origin, the gate hung on it to span local +X
    when shut, swung `opened` degrees in toward local +Z in the game's frame (Blender -Y), into the field a lane runs into.
    """
    root = empty("field.gate", position)
    box("gate.post", (0, 0, 0.72), (0.2, 0.2, 1.5), "wood", root, bevel=0.02)
    box("gate.post.cap", (0, 0, 1.49), (0.24, 0.24, 0.06), "wood", root, bevel=0.015)
    leaf = empty("gate.leaf", (0.12, 0, 0), -opened, root)
    rails = (0.28, 0.5, 0.72, 0.94, 1.16)
    for z in rails:
        box("gate.rail", (width / 2, 0, z), (width - 0.04, 0.05, 0.09), "wood", leaf, bevel=0.01)
    box("gate.stile.hanging", (0.06, 0, 0.72), (0.11, 0.09, 1.04), "wood", leaf, bevel=0.01)
    box("gate.stile.latch", (width - 0.05, 0, 0.72), (0.09, 0.08, 1.04), "wood", leaf, bevel=0.01)
    beam("gate.brace", (0.12, 0.045, rails[0]), (width * 0.62, 0.045, rails[-1]), 0.06, "wood", leaf)
    return root


def hayrick(position=(0, 0, 0), seed=31):
    """A round hayrick (#11483): hay stacked about 3.4 m high on a 2.7 m round, bellied and drawn in to a peak, ragged where
    the hay lies loose, a stake standing out of its top. It stands in a hay meadow once the hay is cut.
    """
    root = empty("hayrick", position)
    draw = random.Random(seed)
    sides = 14
    profile = [(1.3, 0.0), (1.5, 0.35), (1.6, 0.95), (1.55, 1.55), (1.32, 2.1), (0.98, 2.55), (0.55, 2.95), (0.2, 3.25)]
    vertices = []
    for ring, (radius, z) in enumerate(profile):
        for k in range(sides):
            angle = (k + (0.5 if ring % 2 else 0)) * math.tau / sides
            r = radius * draw.uniform(0.94, 1.05)
            vertices.append((math.cos(angle) * r, math.sin(angle) * r, z + draw.uniform(-0.04, 0.04)))
    apex = len(vertices)
    vertices.append((draw.uniform(-0.03, 0.03), draw.uniform(-0.03, 0.03), 3.42))
    faces = []
    for ring in range(len(profile) - 1):
        for k in range(sides):
            a, b = ring * sides + k, ring * sides + (k + 1) % sides
            faces.append((a, b, b + sides, a + sides))
    last = (len(profile) - 1) * sides
    faces += [(last + k, last + (k + 1) % sides, apex) for k in range(sides)]
    faces.append(tuple(range(sides - 1, -1, -1)))
    stack = mesh("hayrick.hay", vertices, faces, "hay", root)
    for poly in stack.data.polygons:
        poly.use_smooth = True
    # Loose hay about its foot.
    for k in range(9):
        angle = k * math.tau / 9 + draw.uniform(-0.2, 0.2)
        r = draw.uniform(1.45, 1.75)
        skirt = rock("hayrick.loose", (math.cos(angle) * r, math.sin(angle) * r, 0.05), (draw.uniform(0.35, 0.5), draw.uniform(0.3, 0.42), 0.14), "hay")
        skirt.parent = root
    beam("hayrick.stake", (0.02, 0, 2.6), (0.05, 0.02, 3.95), 0.07, "wood", root)
    return root


def scarecrow(position=(0, 0, 0), seed=41):
    """A scarecrow (#11483): a post and a crossbar, a sacking coat over them with straw at its cuffs and hem, a linen sack
    for a head and a straw hat, about 2.1 m high, facing local +Z in the game's frame.
    """
    root = empty("scarecrow", position)
    draw = random.Random(seed)
    beam("scarecrow.post", (0, 0, 0), (0, 0, 1.95), 0.08, "wood", root)
    beam("scarecrow.arms", (-0.78, 0, 1.52), (0.78, 0, 1.52), 0.06, "wood", root)
    box("scarecrow.coat", (0, 0, 1.25), (0.46, 0.24, 0.66), "sacking", root, bevel=0.04)
    for side in (-1, 1):
        sleeve = box("scarecrow.sleeve", (side * 0.46, 0, 1.5), (0.52, 0.17, 0.17), "sacking", root, bevel=0.03)
        sleeve.rotation_euler.y = math.radians(side * draw.uniform(4, 9))
        box("scarecrow.cuff.straw", (side * 0.76, 0, 1.46), (0.09, 0.12, 0.16), "hay", root, bevel=0.02)
    for k in range(4):
        box("scarecrow.hem.straw", (-0.16 + k * 0.11, draw.uniform(-0.04, 0.04), 0.88), (0.07, 0.1, 0.14), "hay", root, bevel=0.02)
    box("scarecrow.belt", (0, 0, 1.12), (0.48, 0.26, 0.05), "rope", root, bevel=0.01)
    rock("scarecrow.head", (0, 0, 1.78), (0.15, 0.14, 0.17), "linen").parent = root
    brim = octagon("scarecrow.hat.brim", (0, 0, 1.92), 0.3, 0.03, "hay", root)
    brim.rotation_euler.x = math.radians(draw.uniform(4, 8))
    octagon("scarecrow.hat.crown", (0, 0, 2.0), 0.15, 0.15, "hay", root)
    return root


def palisade(position=(0, 0, 0), length=3.0, height=2.5, seed=51):
    """A run of a trading post's palisade along local X (#11453): split logs set upright side by side, each sharpened to a point,
    their heights and leans a little uneven, held by two rails on the inside (the game's -Z, Blender +Y), so its outer face is the
    logs alone. Runs laid end to end every `length` metres make the post's stockade; a log never reaches past the run's ends.
    """
    root = empty("palisade", position)
    draw = random.Random(seed)
    x = -length / 2
    while x < length / 2 - 0.1:
        radius = draw.uniform(0.1, 0.13)
        middle = min(x + radius, length / 2 - radius)
        tall = height + draw.uniform(-0.18, 0.12)
        stake("palisade.log", (middle, draw.uniform(-0.02, 0.02), -0.3), radius, tall + 0.3, root,
              lean=(draw.uniform(-2.5, 2.5), draw.uniform(-1.5, 1.5)), turn=draw.uniform(0, 360))
        x += 2 * radius + draw.uniform(0.0, 0.025)
    for level in (0.55, height - 0.65):
        beam("palisade.rail", (-length / 2 + 0.05, 0.17, level), (length / 2 - 0.05, 0.17, level), 0.12, "wood", root)
    return root


def building_lot(position=(0, 0, 0), width=8.4, depth=8.0, seed=61):
    """A building lot (#11407): a plot staked out and railed off where a building is still to be raised, its front (the game's +Z,
    Blender -Y) left open onto the street. Squared timbers lie stacked on bearers at the back, fieldstones for the footing are
    heaped beside them, and a sawhorse stands in the middle. It fills a building slot in a block that swaps with the block whose
    building stands there, so a town grows by a lot becoming a house or a barn. Its rails and timbers lie square to its frame, so
    the kit's bounds (each object's box) stay its own.
    """
    root = empty("building.lot", position)
    draw = random.Random(seed)
    half_x, half_y = width / 2, depth / 2
    post = 0.08
    # Corner and side posts, each stake's lean laid in its own vertices; the front pair stand either side of the open front.
    posts = [(-half_x + post, -half_y + post), (half_x - post, -half_y + post), (-half_x + post, half_y - post), (half_x - post, half_y - post),
             (-half_x + post, 0), (half_x - post, 0), (0, half_y - post)]
    for x, y in posts:
        stake("lot.post", (x, y, -0.25), post, 1.35, root, lean=(draw.uniform(-2, 2), draw.uniform(-2, 2)), turn=draw.uniform(0, 360), point=0.12)
    # Two rails along the back and each side, at knee and hip height; none across the front.
    for level in (0.45, 0.9):
        box("lot.rail.back", (0, half_y - post, level), (width - 0.2, 0.07, 0.08), "wood", root, bevel=0.01)
        for side in (-1, 1):
            box("lot.rail.side", (side * (half_x - post), 0, level), (0.07, depth - 0.2, 0.08), "wood", root, bevel=0.01)
    # The timber stack on two bearers, behind the middle.
    stack_y = half_y - 1.6
    for x in (-1.4, 1.4):
        box("lot.bearer", (x, stack_y, 0.08), (0.18, 1.5, 0.16), "wood", root, bevel=0.015)
    for layer in range(3):
        count = 5 - layer
        for k in range(count):
            y = stack_y + (k - (count - 1) / 2) * 0.27
            length = 4.6 - layer * 0.35 + draw.uniform(-0.2, 0.2)
            box("lot.timber", (draw.uniform(-0.08, 0.08), y, 0.27 + layer * 0.22), (length, 0.24, 0.22), "wood", root, bevel=0.015)
    # A heap of footing stones beside it.
    heap_x, heap_y = -half_x + 1.5, stack_y - 1.7
    for k in range(16):
        r = draw.uniform(0, 0.9)
        angle = draw.uniform(0, math.tau)
        rock("lot.stone", (heap_x + math.cos(angle) * r, heap_y + math.sin(angle) * r, 0.14 + (0.9 - r) * 0.42),
             (draw.uniform(0.26, 0.38), draw.uniform(0.2, 0.3), draw.uniform(0.15, 0.22)), "drystone" if k % 3 else "drystone-dark").parent = root
    # A sawhorse in the middle of the lot.
    horse_y = -0.6
    box("lot.sawhorse.bar", (0.6, horse_y, 0.72), (1.3, 0.12, 0.1), "wood", root, bevel=0.01)
    for x in (0.05, 1.15):
        for dy in (-0.22, 0.22):
            box("lot.sawhorse.leg", (x, horse_y + dy, 0.34), (0.07, 0.07, 0.68), "wood", root, bevel=0.01)
    box("lot.sawhorse.log", (0.6, horse_y, 0.85), (2.1, 0.2, 0.16), "wood", root, bevel=0.015)
    return root


def stake(name, location, radius, height, parent, lean=(0, 0), turn=0, sides=7, point=0.32):
    """A round log standing on its foot at `location`, sharpened to a point over its top `point` metres."""
    shaft = height - point
    vertices = [(math.cos(k * math.tau / sides) * radius, math.sin(k * math.tau / sides) * radius, level)
                for level in (0, shaft) for k in range(sides)] + [(0, 0, height)]
    tip = 2 * sides
    faces = [tuple(range(sides - 1, -1, -1))]
    faces += [(k, (k + 1) % sides, (k + 1) % sides + sides, k + sides) for k in range(sides)]
    faces += [(k + sides, (k + 1) % sides + sides, tip) for k in range(sides)]
    obj = mesh(name, vertices, faces, "wood", parent)
    # The lean is laid into the log's own vertices, not its object's turn, so the kit's bounds (each object's box) stay its own.
    obj.data.transform(Euler((math.radians(lean[0]), math.radians(lean[1]), math.radians(turn))).to_matrix().to_4x4())
    obj.data.update()
    obj.location = location
    return obj


def octagon(name, location, radius, height, material, parent):
    """An eight-sided slab standing on its base at `location`."""
    sides = 8
    vertices = [(math.cos(k * math.tau / sides) * radius, math.sin(k * math.tau / sides) * radius, level)
                for level in (0, height) for k in range(sides)]
    faces = [tuple(range(sides - 1, -1, -1)), tuple(range(sides, 2 * sides))]
    faces += [(k, (k + 1) % sides, (k + 1) % sides + sides, k + sides) for k in range(sides)]
    obj = mesh(name, vertices, faces, material, parent)
    obj.location = location
    return obj
