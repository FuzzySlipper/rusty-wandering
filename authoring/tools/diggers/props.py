"""The diggers' props (#11397) as authored geometry: the hydraulic miners' works in ornate cast bronze over carved hardwood
and oiled leather (wiki: Wandering Years, The diggers; the round-three works sheet,
authoring/assets/creatures/digger/concept/round3/works.png). Blender, headless. Y-up GLBs in metres.

Each piece stands in its own frame: the origin at the middle of its foot, y up, its front (the side a player meets
first) towards -z. Its faces carry the materials paint.py paints: bronze, wood, leather, stone, shard (the pale Ancient
ceramic a torch burns) and glow (a flame: its own piece, drawn emissive in game).

  digger-portal        the dress over an excavation's portal (ExcavationBoxes: an opening 7 m wide and 6 m clear under a
                       log lintel, in a frame of cut stone 2 m thick): bronze-clad hardwood posts either side of the
                       opening, a massive stepped lintel over it, a torch bracket on each post and the sluice gate raised in
                       its guides over the doorway. The origin is the threshold's middle on the frame's outer face; the posts
                       run 3 m below it, to the ground before the portal.
  digger-portal-glow   the two bracket torches' flames, in the portal's frame
  digger-sluice-gate   a section of a dry dam of big dressed stone blocks (5 m along x, 2 m through, 3.5 m high) with a bronze
                       sluice gate in a carved timber frame, lifted by a lever beam and chain; its downstream face is -z
  digger-flume         a section of carved hardwood trough 6 m long (along x) on two braced trestles, its floor 3 m up,
                       bound in bronze at each trestle; sections join end to end
  digger-monitor       the diggers' fixed water monitor: a squat stone base fed by a pipe from behind, a bronze goose-neck
                       rising from it to a ball knuckle, and a long tapering barrel to a slender nozzle aimed -z, steered by a
                       tiller with a weight box. A hydraulic monitor's goose-neck, never a cannon's carriage or trunnions
  digger-valve-stand   a waist-high bronze post with a valve ring on top, a pipe through its foot along x half sunk in the floor
  digger-torch-standard  a tall bronze stand with an open ribbed cup, a pale shard in it
  digger-torch-glow    the standard's flame, in its frame
  digger-barricade     the diggers' last stand (#11399): a rough wall of stacked fieldstones under two timber beams, built
                       across an uncovered building's doorway onto the hall and broken open from inside, its middle gone
                       and its stones and a snapped timber fallen outward. The origin is the doorway's middle on the
                       building's outer face, the hall to -z; the gap is the doorway's slot (2 m wide, 3 m clear), so the
                       way through stays as walkable as the doorway's voxels

Ornament: straight running-water grooves (raised parallel strips) and plain bands where the paint lays its scale relief.
Never curling crests (they read as seigaiha), never a lantern.

usage: blender -b --factory-startup --python-exit-code 1 --python authoring/tools/diggers/props.py -- OUT_DIR [PIECE ...]
"""
import math
import random
import sys
from pathlib import Path

import bmesh
import bpy

ARGS = sys.argv[sys.argv.index("--") + 1:]
OUT = Path(ARGS[0])
ONLY = set(ARGS[1:])

COLOURS = {"bronze": (0.1, 0.12, 0.07, 1), "wood": (0.2, 0.15, 0.1, 1), "leather": (0.07, 0.04, 0.02, 1),
           "stone": (0.35, 0.31, 0.25, 1), "shard": (0.75, 0.73, 0.66, 1), "glow": (0.8, 0.9, 1.0, 1)}

# The portal's opening (ExcavationBoxes: PortalWidth, PortalHeight, FrameThickness) in its frame: half its width, the log
# lintel's underside and top, and the frame's outer half width and top.
OPENING_HALF, LINTEL_UNDER, LINTEL_TOP, FRAME_HALF, FRAME_TOP = 3.5, 6.0, 7.0, 5.5, 9.0
# The posts: across from the opening's edge, deep (standing proud of the frame's face), tall.
POST_FROM, POST_TO, POST_DEPTH, POST_TOP = 3.5, 4.45, 0.7, 7.3
# The posts run on below the threshold to here, so they reach the canyon's floor (or the spoil banked against the wall)
# wherever it lies under the threshold; the ground buries what is not seen.
POST_FOOT = -3.0
# The raised gate: its foot over the doorway (clear over any body), its top under the lintel, how far before the frame.
GATE_FOOT, GATE_TOP, GATE_Z = 4.9, 7.0, -0.35
# The bracket torches: out from the posts, their cups' height and how far before the frame.
BRACKET_OUT, BRACKET_Y, BRACKET_Z = 0.7, 3.3, -0.35
# The bracket torches' cups are this much larger than a standard's, to read at the portal's scale.
BRACKET_CUP = 1.6
# A torch's cup: its bowl's radius, its rim's radius and height over the bowl, its ribs, and the flame over it.
CUP_BOWL, CUP_RIM, CUP_HEIGHT, CUP_RIBS = 0.12, 0.19, 0.22, 6
FLAME_HEIGHT, FLAME_RADIUS = 0.5, 0.11


def reset():
    bpy.ops.wm.read_factory_settings(use_empty=True)


def material(name):
    m = bpy.data.materials.get(name)
    if m is None:
        m = bpy.data.materials.new(name)
        m.diffuse_color = COLOURS[name]
        m.use_nodes = True
        m.node_tree.nodes["Principled BSDF"].inputs["Base Color"].default_value = COLOURS[name]
    return m


class Piece:
    """One piece's faces, built in the glTF frame (x, y up, z) and written to Blender's z-up frame on export."""

    def __init__(self, name):
        self.name = name
        self.bm = bmesh.new()
        self.materials = []

    def slot(self, mat):
        if mat not in self.materials:
            self.materials.append(mat)
        return self.materials.index(mat)

    def faces(self, verts, faces, mat):
        index = self.slot(mat)
        vs = [self.bm.verts.new((x, -z, y)) for (x, y, z) in verts]
        for f in faces:
            face = self.bm.faces.new([vs[i] for i in f])
            face.material_index = index

    def box(self, x0, x1, y0, y1, z0, z1, mat):
        v = [(x0, y0, z0), (x1, y0, z0), (x1, y1, z0), (x0, y1, z0), (x0, y0, z1), (x1, y0, z1), (x1, y1, z1), (x0, y1, z1)]
        self.faces(v, [(0, 3, 2, 1), (4, 5, 6, 7), (0, 1, 5, 4), (1, 2, 6, 5), (2, 3, 7, 6), (3, 0, 4, 7)], mat)

    def frustum(self, x, z, y0, y1, half0, half1, mat, depth0=None, depth1=None):
        """A square (or oblong) frustum standing on (x, z) from y0 to y1, half widths half0 at its foot and half1 at its top."""
        d0, d1 = depth0 or half0, depth1 or half1
        v = [(x - half0, y0, z - d0), (x + half0, y0, z - d0), (x + half1, y1, z - d1), (x - half1, y1, z - d1),
             (x - half0, y0, z + d0), (x + half0, y0, z + d0), (x + half1, y1, z + d1), (x - half1, y1, z + d1)]
        self.faces(v, [(0, 3, 2, 1), (4, 5, 6, 7), (0, 1, 5, 4), (1, 2, 6, 5), (2, 3, 7, 6), (3, 0, 4, 7)], mat)

    def lathe(self, profile, mat, centre=(0.0, 0.0, 0.0), sides=16, axis=None, caps=True):
        """A surface of revolution: profile is [(radius, height)] from foot to top, about the y axis through centre, or
        about an axis given as (origin, unit direction, unit side) - heights along the direction."""
        if axis is None:
            origin, up, side = centre, (0.0, 1.0, 0.0), (1.0, 0.0, 0.0)
        else:
            origin, up, side = axis
        other = cross(up, side)
        rings = []
        for (r, h) in profile:
            ring = []
            for s in range(sides):
                a = 2 * math.pi * s / sides
                c, sn = math.cos(a) * r, math.sin(a) * r
                ring.append(tuple(origin[k] + up[k] * h + side[k] * c + other[k] * sn for k in range(3)))
            rings.append(ring)
        verts = [p for ring in rings for p in ring]
        faces = []
        for i in range(len(rings) - 1):
            for s in range(sides):
                a, b = i * sides + s, i * sides + (s + 1) % sides
                faces.append((a, b, b + sides, a + sides))
        if caps:
            if profile[0][0] > 1e-4:
                faces.append(tuple(reversed(range(sides))))
            if profile[-1][0] > 1e-4:
                last = (len(rings) - 1) * sides
                faces.append(tuple(range(last, last + sides)))
        self.faces(verts, faces, mat)

    def cylinder(self, a, b, r0, r1, mat, sides=16):
        """A closed tube from point a to point b, radius r0 at a and r1 at b."""
        d = sub(b, a)
        length = norm(d)
        up = scale(d, 1 / length)
        side = perpendicular(up)
        self.lathe([(r0, 0.0), (r1, length)], mat, axis=(a, up, side), sides=sides)

    def torus(self, centre, up, major, minor, mat, sides=20, around=8, arc=2 * math.pi, start=0.0):
        """A ring about up through centre (or an arc of one: arc radians from start, round its side)."""
        side = perpendicular(up)
        other = cross(up, side)
        closed = arc >= 2 * math.pi - 1e-6
        steps = sides if closed else sides + 1
        rings = []
        for s in range(steps):
            a = start + arc * s / sides
            radial = add(scale(side, math.cos(a)), scale(other, math.sin(a)))
            ring_centre = add(centre, scale(radial, major))
            ring = []
            for t in range(around):
                b = 2 * math.pi * t / around
                ring.append(add(ring_centre, add(scale(radial, minor * math.cos(b)), scale(up, minor * math.sin(b)))))
            rings.append(ring)
        verts = [p for ring in rings for p in ring]
        faces = []
        for s in range(sides if closed else sides):
            n = (s + 1) % steps
            for t in range(around):
                u = (t + 1) % around
                faces.append((s * around + t, n * around + t, n * around + u, s * around + u))
        if not closed:
            faces.append(tuple(reversed(range(around))))
            faces.append(tuple(range((steps - 1) * around, steps * around)))
        self.faces(verts, faces, mat)

    def export(self):
        me = bpy.data.meshes.new(self.name)
        bmesh.ops.remove_doubles(self.bm, verts=self.bm.verts, dist=1e-5)
        bmesh.ops.recalc_face_normals(self.bm, faces=self.bm.faces)
        self.bm.to_mesh(me)
        self.bm.free()
        o = bpy.data.objects.new(self.name, me)
        bpy.context.collection.objects.link(o)
        for m in self.materials:
            me.materials.append(material(m))
        bpy.context.view_layer.objects.active = o
        bpy.ops.object.select_all(action="DESELECT")
        o.select_set(True)
        for p in me.polygons:
            p.use_smooth = True
        bpy.ops.object.shade_smooth_by_angle(angle=math.radians(40))
        path = OUT / f"{self.name}.glb"
        bpy.ops.export_scene.gltf(filepath=str(path), export_format="GLB", use_selection=True, export_yup=True)
        me.calc_loop_triangles()
        print("AUTHORED", self.name, len(me.loop_triangles), "triangles")
        bpy.data.objects.remove(o)


def add(a, b):
    return tuple(a[k] + b[k] for k in range(3))


def sub(a, b):
    return tuple(a[k] - b[k] for k in range(3))


def scale(a, s):
    return tuple(c * s for c in a)


def norm(a):
    return math.sqrt(sum(c * c for c in a))


def unit(a):
    return scale(a, 1 / norm(a))


def cross(a, b):
    return (a[1] * b[2] - a[2] * b[1], a[2] * b[0] - a[0] * b[2], a[0] * b[1] - a[1] * b[0])


def perpendicular(up):
    """A unit vector square to up."""
    helper = (0.0, 0.0, 1.0) if abs(up[2]) < 0.9 else (1.0, 0.0, 0.0)
    return unit(cross(helper, up))


def grooves(p, x0, x1, y0, y1, z, count, mat="bronze", along="y", proud=0.03, width=0.04):
    """Straight running-water grooves on a face at depth z (facing -z): count raised strips along y (or x) between them."""
    for i in range(count):
        t = (i + 1) / (count + 1)
        if along == "y":
            x = x0 + (x1 - x0) * t
            p.box(x - width / 2, x + width / 2, y0, y1, z - proud, z, mat)
        else:
            y = y0 + (y1 - y0) * t
            p.box(x0, x1, y - width / 2, y + width / 2, z - proud, z, mat)


def cup(p, c, k=1.0):
    """An open ribbed bronze cup with its pale shard, its bowl's foot at c, k times the standard's size."""
    x, y, z = c
    bowl, rim, height = CUP_BOWL * k, CUP_RIM * k, CUP_HEIGHT * k
    p.lathe([(0.04 * k, 0.0), (bowl, 0.05 * k), (bowl * 1.05, 0.09 * k), (0.0, 0.09 * k)], "bronze", centre=c, sides=12)
    for i in range(CUP_RIBS):
        a = 2 * math.pi * i / CUP_RIBS
        foot = (x + math.cos(a) * bowl * 0.9, y + 0.07 * k, z + math.sin(a) * bowl * 0.9)
        mid = (x + math.cos(a) * rim * 0.95, y + height * 0.55, z + math.sin(a) * rim * 0.95)
        top = (x + math.cos(a) * rim, y + height, z + math.sin(a) * rim)
        p.cylinder(foot, mid, 0.018 * k, 0.018 * k, "bronze", sides=6)
        p.cylinder(mid, top, 0.018 * k, 0.016 * k, "bronze", sides=6)
    p.torus((x, y + height, z), (0.0, 1.0, 0.0), rim, 0.022 * k, "bronze", sides=16, around=6)
    # The shard: a pale broken wedge set upright in the pitch.
    shard = [(-0.06, 0.08, -0.03), (0.05, 0.08, -0.04), (0.07, 0.08, 0.04), (-0.04, 0.08, 0.05), (-0.03, 0.2, -0.01), (0.04, 0.23, -0.02), (0.03, 0.18, 0.03)]
    p.faces([(x + dx * k, y + dy * k, z + dz * k) for (dx, dy, dz) in shard],
            [(0, 3, 2, 1), (0, 1, 5, 4), (1, 2, 6, 5), (2, 3, 6), (3, 0, 4, 6), (4, 5, 6)], "shard")
    p.lathe([(bowl * 0.95, 0.07 * k), (bowl * 0.7, 0.1 * k), (0.0, 0.1 * k)], "leather", centre=c, sides=12, caps=False)


def flame(p, c, k=1.0):
    """A cold flame standing over a cup's shard: a tapering teardrop from c, k times the standard's size."""
    profile = [(FLAME_RADIUS * k * 0.45, 0.0)]
    for i in range(1, 9):
        t = i / 8
        r = FLAME_RADIUS * k * math.sin(math.pi * 0.5 * min(1.0, t / 0.3)) * (1 - t) ** 0.7
        profile.append((r if i < 8 else 0.0, FLAME_HEIGHT * k * t))
    p.lathe(profile, "glow", centre=c, sides=10)


def portal():
    p = Piece("digger-portal")
    for side in (-1, 1):
        x0, x1 = sorted((side * POST_FROM, side * POST_TO))
        # The hardwood post, its bronze shoe and capital, the bronze cladding plate on its face with its grooves and a band.
        p.box(x0, x1, POST_FOOT, POST_TOP, -POST_DEPTH, 0.0, "wood")
        p.box(x0 - 0.06, x1 + 0.06, 0.0, 0.55, -POST_DEPTH - 0.06, 0.0, "bronze")
        p.box(x0 - 0.06, x1 + 0.06, POST_FOOT, -1.0, -POST_DEPTH - 0.06, 0.0, "bronze")
        p.box(x0 - 0.06, x1 + 0.06, POST_TOP - 0.45, POST_TOP, -POST_DEPTH - 0.06, 0.0, "bronze")
        p.box(x0 + 0.1, x1 - 0.1, 0.7, POST_TOP - 0.6, -POST_DEPTH - 0.04, -POST_DEPTH + 0.01, "bronze")
        grooves(p, x0 + 0.1, x1 - 0.1, 2.6, POST_TOP - 0.7, -POST_DEPTH - 0.04, 3)
        p.box(x0 + 0.06, x1 - 0.06, 1.9, 2.45, -POST_DEPTH - 0.09, -POST_DEPTH - 0.03, "bronze")
        # The gate's guide: a bronze channel up the post's inner face.
        gx = side * (POST_FROM - 0.12)
        p.box(min(gx, side * POST_FROM), max(gx, side * POST_FROM), 0.55, LINTEL_TOP, GATE_Z - 0.16, GATE_Z + 0.16, "bronze")
        # The torch bracket: an arm out from the post's outer face and the cup on it.
        ox = side * (POST_TO + BRACKET_OUT)
        p.cylinder((side * POST_TO, BRACKET_Y - 0.35, BRACKET_Z), (ox, BRACKET_Y - 0.02, BRACKET_Z), 0.04, 0.035, "bronze", sides=8)
        p.box(min(side * POST_TO, side * (POST_TO + 0.08)), max(side * POST_TO, side * (POST_TO + 0.08)), BRACKET_Y - 0.6, BRACKET_Y + 0.1,
              BRACKET_Z - 0.12, BRACKET_Z + 0.12, "bronze")
        cup(p, (ox, BRACKET_Y - 0.08, BRACKET_Z), BRACKET_CUP)
    # The lintel: a hardwood beam clad in bronze, stepped up in three cast tiers, each faced with straight grooves.
    p.box(-FRAME_HALF - 0.1, FRAME_HALF + 0.1, LINTEL_TOP, LINTEL_TOP + 1.0, -0.9, 0.0, "wood")
    p.box(-FRAME_HALF, FRAME_HALF, LINTEL_TOP + 0.1, LINTEL_TOP + 0.9, -0.96, -0.88, "bronze")
    grooves(p, -FRAME_HALF + 0.2, FRAME_HALF - 0.2, LINTEL_TOP + 0.1, LINTEL_TOP + 0.9, -0.96, 3, along="x")
    for (half, y0, y1, depth) in ((4.6, 8.0, 8.6, 0.82), (3.4, 8.6, 9.15, 0.74), (2.1, 9.15, 9.6, 0.66)):
        p.box(-half, half, y0, y1, -depth, 0.0, "bronze")
        grooves(p, -half + 0.15, half - 0.15, y0, y1, -depth, 1, along="x", width=0.06)
    # The raised sluice gate in its guides: hardwood planks behind a bronze face, banded top and foot.
    gx = POST_FROM - 0.12
    p.box(-gx, gx, GATE_FOOT, GATE_TOP, GATE_Z - 0.1, GATE_Z + 0.1, "wood")
    p.box(-gx + 0.05, gx - 0.05, GATE_FOOT + 0.05, GATE_TOP - 0.05, GATE_Z - 0.14, GATE_Z - 0.1, "bronze")
    for y in (GATE_FOOT, GATE_TOP - 0.3):
        p.box(-gx, gx, y, y + 0.3, GATE_Z - 0.18, GATE_Z - 0.12, "bronze")
    grooves(p, -gx + 0.3, gx - 0.3, GATE_FOOT + 0.4, GATE_TOP - 0.4, GATE_Z - 0.14, 3, along="x")
    p.export()

    glow = Piece("digger-portal-glow")
    for side in (-1, 1):
        flame(glow, (side * (POST_TO + BRACKET_OUT), BRACKET_Y - 0.08 + 0.13 * BRACKET_CUP, BRACKET_Z), BRACKET_CUP)
    glow.export()


def dressed_blocks(p, x0, x1, y0, y1, z0, z1, course, seed, gap=0.04):
    """A wall of dressed stone blocks over a box: courses of the given height, blocks of staggered lengths, a joint's gap
    between them on the faces."""
    rows = max(1, round((y1 - y0) / course))
    h = (y1 - y0) / rows
    for r in range(rows):
        ya, yb = y0 + r * h, y0 + (r + 1) * h
        x = x0
        k = 0
        while x < x1 - 1e-6:
            length = 1.1 + 0.45 * math.sin(seed * 3.1 + r * 2.3 + k * 1.7) + (0.45 if (r + k) % 2 else 0.0)
            if r % 2 and k == 0:
                length *= 0.55
            xb = min(x1, x + length)
            if x1 - xb < 0.4:
                xb = x1
            p.box(x + gap / 2, xb - gap / 2, ya + gap / 2, yb - gap / 2, z0, z1, "stone")
            x = xb
            k += 1


# The barricade (#11399): the doorway slot's half width and the clear height left under its lower beam (the doorway's
# voxels: 2 m wide, 3 m clear), how far the stacks reach either side, its depth before the building's face, the beams'
# height and depth, and where its fallen stones lie before it.
SLOT_HALF, SLOT_CLEAR, STACK_TO, BARRICADE_DEPTH = 1.0, 3.05, 2.15, 0.8
BEAM_LOW, BEAM_HIGH, BEAM_THICK, BEAM_HALF = 3.05, 3.68, 0.34, 2.3
# What may lie in the way through: a stone on the threshold no higher than this, so a body steps over it.
THRESHOLD_STONE = 0.3


def rough_stone(p, cx, y0, cz, sx, sy, sz, seed, mat="stone", tilt=0.0):
    """A rough fieldstone: a block standing on y0 with its corners pulled in by different amounts, turned tilt radians
    about the vertical."""
    def j(k):
        return 0.5 + 0.5 * math.sin(seed * 12.9898 + k * 78.233)
    c, s_ = math.cos(tilt), math.sin(tilt)
    v = []
    for k, (ix, iy, iz) in enumerate([(-1, 0, -1), (1, 0, -1), (1, 1, -1), (-1, 1, -1), (-1, 0, 1), (1, 0, 1), (1, 1, 1), (-1, 1, 1)]):
        pull = 0.82 + 0.18 * j(k) if iy else 0.92 + 0.08 * j(k)
        x, z = ix * sx / 2 * pull, iz * sz / 2 * (0.85 + 0.15 * j(k + 9))
        y = y0 + iy * sy * (0.85 + 0.15 * j(k + 17))
        v.append((cx + x * c - z * s_, y, cz + x * s_ + z * c))
    p.faces(v, [(0, 3, 2, 1), (4, 5, 6, 7), (0, 1, 5, 4), (1, 2, 6, 5), (2, 3, 7, 6), (3, 0, 4, 7)], mat)


def timber(p, a, b, half, seed):
    """An adzed timber from a to b (on the floor or across), square in section, its ends a little ragged."""
    p.cylinder(a, b, half * (1.0 + 0.08 * math.sin(seed)), half, "wood", sides=4)


def barricade():
    p = Piece("digger-barricade")
    z0, z1 = -BARRICADE_DEPTH, 0.0
    # The two stacks either side of the slot, course on course against the building's face, their inner ends ragged
    # where the middle was torn out (never into the slot under the beams).
    rng = random.Random(11399)
    for side in (-1, 1):
        y, row = 0.0, 0
        while y < BEAM_LOW - 0.25:
            h = min(rng.uniform(0.34, 0.66), BEAM_LOW - y)
            x = SLOT_HALF + 0.02 + rng.uniform(0.0, 0.16)
            # The stack's outer end is ragged too, and the courses narrow a little as they rise.
            end = STACK_TO - rng.uniform(0.0, 0.3) - 0.1 * y / BEAM_LOW
            k = 0
            while x < end - 0.15:
                length = min(rng.uniform(0.42, 0.95), end - x)
                depth = BARRICADE_DEPTH - rng.uniform(0.0, 0.14)
                rough_stone(p, side * (x + length / 2), y, z1 - depth / 2 - rng.uniform(0.0, 0.06), length - 0.03, h - 0.02, depth,
                            seed=row * 7 + k * 3 + side * 31, tilt=rng.uniform(-0.1, 0.1))
                x += length
                k += 1
            y += h - 0.02
            row += 1
    # The beams across the slot, the lower one over the way through, wedged with small stones and stones over them.
    for (y, seed) in ((BEAM_LOW, 1.0), (BEAM_HIGH, 2.0)):
        timber(p, (-BEAM_HALF, y + BEAM_THICK / 2, -0.4), (BEAM_HALF, y + BEAM_THICK / 2 + 0.04 * seed, -0.4), BEAM_THICK / 2, seed)
    x = -BEAM_HALF + 0.15
    while x < BEAM_HALF - 0.4:
        length = rng.uniform(0.4, 0.75)
        rough_stone(p, x + length / 2, BEAM_LOW + BEAM_THICK, -0.4 + rng.uniform(-0.05, 0.05), length - 0.03, BEAM_HIGH - BEAM_LOW - BEAM_THICK,
                    0.7, seed=50 + x, tilt=rng.uniform(-0.12, 0.12))
        x += length
    # Over the upper beam the stones stand ragged, a few gone.
    x = -BEAM_HALF + 0.3
    while x < BEAM_HALF - 0.5:
        length = rng.uniform(0.45, 0.8)
        if rng.random() > 0.25:
            rough_stone(p, x + length / 2, BEAM_HIGH + BEAM_THICK, -0.4 + rng.uniform(-0.06, 0.06), length - 0.04, rng.uniform(0.25, 0.5),
                        0.66, seed=70 + x, tilt=rng.uniform(-0.15, 0.15))
        x += length
    # The torn-out middle: its stones thrown out over the hall's floor in a fan, the biggest to the sides, only flat ones
    # in the way through; and the middle beam snapped, a half lying out on the floor.
    fallen = [(-1.55, -1.3, 0.62, 0.5, 0.6, 0.5), (1.6, -1.1, 0.58, 0.46, 0.55, 1.2), (-1.85, -2.4, 0.5, 0.36, 0.45, 2.0),
              (1.25, -2.6, 0.48, 0.34, 0.5, 0.3), (2.0, -1.9, 0.44, 0.3, 0.4, 0.9), (-1.2, -0.95, 0.5, 0.42, 0.5, 2.6),
              (1.3, -0.9, 0.45, 0.4, 0.5, 1.7)]
    flat = [(-0.45, -1.4, 0.46, 0.2, 0.42, 0.6), (0.35, -2.1, 0.5, 0.22, 0.38, 1.4), (0.6, -1.0, 0.36, 0.18, 0.34, 0.2),
            (-0.2, -2.9, 0.4, 0.2, 0.36, 2.2), (-0.8, -3.3, 0.34, 0.16, 0.3, 1.0), (0.85, -3.4, 0.3, 0.15, 0.28, 0.5),
            (0.1, -0.55, 0.32, 0.16, 0.3, 1.9)]
    for k, (x, z, sx, sy, sz, tilt) in enumerate(fallen):
        rough_stone(p, x, 0.0, z, sx, sy, sz, seed=90 + k, tilt=tilt)
    for k, (x, z, sx, sy, sz, tilt) in enumerate(flat):
        assert sy <= THRESHOLD_STONE
        rough_stone(p, x, 0.0, z, sx, sy, sz, seed=110 + k, tilt=tilt)
    timber(p, (-1.25, 0.12, -0.75), (-0.15, 0.13, -2.35), 0.12, 3.0)
    timber(p, (1.95, 0.12, -0.6), (1.45, 0.42, -1.25), 0.12, 4.0)
    p.export()


def sluice_gate():
    p = Piece("digger-sluice-gate")
    half, height, thick, opening = 2.5, 3.5, 1.0, 0.8
    # The dam's two flanks of dressed blocks, battered: the lower course juts out on the downstream face.
    for (x0, x1) in ((-half, -opening - 0.35), (opening + 0.35, half)):
        dressed_blocks(p, x0, x1, 0.0, height, -thick, thick, 0.875, x0)
        dressed_blocks(p, x0, x1, 0.0, 0.875, -thick - 0.35, -thick, 0.875, x0 + 7)
    # The sill under the gate and the coping across the opening's head.
    p.box(-opening - 0.35, opening + 0.35, 0.0, 0.3, -thick - 0.35, thick, "stone")
    # The carved timber frame: two posts either side of the opening, a crossbeam over them.
    for side in (-1, 1):
        x0, x1 = sorted((side * opening, side * (opening + 0.35)))
        p.box(x0, x1, 0.0, 5.2, -thick - 0.3, -thick + 0.25, "wood")
        p.box(x0 - 0.04, x1 + 0.04, 4.9, 5.35, -thick - 0.34, -thick + 0.29, "bronze")
        p.box(x0 - 0.04, x1 + 0.04, 0.3, 0.75, -thick - 0.34, -thick + 0.29, "bronze")
        grooves(p, x0 + 0.05, x1 - 0.05, 1.0, 4.7, -thick - 0.3, 2, width=0.03)
        # The wall behind the post fills to the opening's edge.
        p.box(x0, x1, 0.3, height, -thick + 0.25, thick, "stone")
    p.box(-opening - 0.45, opening + 0.45, 5.2, 5.6, -thick - 0.32, -thick + 0.27, "wood")
    # The bronze gate, lifted part way in its frame: a dark slot under it shows the dry way through.
    p.box(-opening + 0.02, opening - 0.02, 0.9, 3.4, -thick - 0.15, -thick + 0.05, "bronze")
    for y in (0.9, 2.05, 3.1):
        p.box(-opening + 0.02, opening - 0.02, y, y + 0.3, -thick - 0.2, -thick - 0.15, "bronze")
    grooves(p, -opening + 0.1, opening - 0.1, 1.2, 2.0, -thick - 0.2, 2, width=0.03)
    # The lever beam: pivoted on a post on the crest beside the frame, its short end over the gate, a chain down to it.
    pivot = (1.6, 5.8, 0.0)
    p.box(1.45, 1.75, height, 5.7, -0.15, 0.15, "wood")
    p.cylinder((1.6, 5.75, -0.2), (1.6, 5.75, 0.2), 0.09, 0.09, "bronze", sides=10)
    near, far = (-0.1, 6.15, 0.0), (4.2, 5.0, 0.0)
    p.cylinder(near, far, 0.13, 0.11, "wood", sides=8)
    p.cylinder(sub(pivot, (0.25, -0.05, 0.0)), add(pivot, (0.25, -0.1, 0.0)), 0.16, 0.16, "bronze", sides=8)
    p.cylinder((3.4, 5.2, 0.0), (4.15, 5.0, 0.0), 0.135, 0.125, "leather", sides=8)
    hook = (0.0, 6.0, 0.0)
    links = 9
    for k in range(links):
        t = (k + 0.5) / links
        y = hook[1] - t * (hook[1] - 3.45)
        up = (1.0, 0.0, 0.0) if k % 2 else (0.0, 0.0, 1.0)
        p.torus((0.0, y, -thick + 0.0 * t), up, 0.08, 0.018, "bronze", sides=8, around=5)
    p.export()


def flume():
    p = Piece("digger-flume")
    half, floor, width, wall, depth = 3.0, 3.0, 0.5, 0.12, 0.7
    # The trough: a floor and two carved sides, grooves running along them.
    p.box(-half, half, floor, floor + wall, -width, width, "wood")
    for side in (-1, 1):
        z0, z1 = sorted((side * (width - wall), side * width))
        p.box(-half, half, floor + wall, floor + depth, z0, z1, "wood")
        face = side * width
        for i in range(2):
            y = floor + 0.25 + i * 0.25
            zz0, zz1 = sorted((face, face + side * 0.03))
            p.box(-half + 0.1, half - 0.1, y - 0.02, y + 0.02, zz0, zz1, "wood")
    # The bronze straps: under the floor and up the sides' outer faces, flush with their inner faces, so the channel runs clear.
    for x in (-2.4, 0.0, 2.4):
        p.box(x - 0.12, x + 0.12, floor - 0.04, floor + wall, -width - 0.04, width + 0.04, "bronze")
        for side in (-1, 1):
            z0, z1 = sorted((side * (width - wall), side * (width + 0.04)))
            p.box(x - 0.12, x + 0.12, floor + wall, floor + depth + 0.04, z0, z1, "bronze")
    # The trestles: splayed legs, a cap under the trough, a sill, an X brace between the legs and a brace along.
    for x in (-2.4, 2.4):
        p.box(x - 0.18, x + 0.18, floor - 0.25, floor, -0.85, 0.85, "wood")
        p.box(x - 0.2, x + 0.2, 0.0, 0.2, -1.2, 1.2, "wood")
        for side in (-1, 1):
            p.cylinder((x, 0.15, side * 1.05), (x, floor - 0.2, side * 0.6), 0.11, 0.09, "wood", sides=6)
            p.cylinder((x, 0.6, side * 0.95), (x, floor - 0.6, -side * 0.65), 0.06, 0.06, "wood", sides=6)
        p.box(x - 0.2, x + 0.2, floor - 0.2, floor - 0.05, -0.9, 0.9, "bronze")
    p.cylinder((-2.4, 1.2, 0.0), (2.4, 1.2, 0.0), 0.07, 0.07, "wood", sides=6)
    p.export()


def monitor():
    p = Piece("digger-monitor")
    # The squat stone base: an octagon, a chamfered cap and a bronze top plate, banded.
    p.lathe([(0.95, 0.0), (0.95, 0.45), (0.8, 0.62)], "stone", sides=8)
    p.lathe([(0.78, 0.62), (0.78, 0.72), (0.6, 0.78)], "bronze", sides=8)
    p.lathe([(0.97, 0.12), (0.97, 0.24)], "bronze", sides=8, caps=False)
    # The feed pipe in from behind (+z), flanged, into the base.
    p.cylinder((0.0, 0.32, 2.4), (0.0, 0.32, 0.7), 0.2, 0.2, "bronze", sides=12)
    for z in (0.95, 1.8):
        p.cylinder((0.0, 0.32, z - 0.06), (0.0, 0.32, z + 0.06), 0.27, 0.27, "bronze", sides=12)
    # The leather hose that fed it, coupled to the pipe's end, slumped to the floor and off to one side, cut short where
    # it was torn away: so the piece reads as water gear, not a gun.
    p.cylinder((0.0, 0.32, 2.4), (0.0, 0.32, 2.6), 0.25, 0.25, "bronze", sides=12)
    hose = [(0.0, 0.32, 2.6), (0.0, 0.26, 2.95), (-0.2, 0.17, 3.35), (-0.65, 0.15, 3.7), (-1.15, 0.15, 3.85),
            (-1.45, 0.14, 3.8)]
    for a, b in zip(hose, hose[1:]):
        p.cylinder(a, b, 0.17, 0.17, "leather", sides=10)
    for j in hose[1:-1]:
        p.lathe([(0.0, -0.17), (0.12, -0.12), (0.17, 0.0), (0.12, 0.12), (0.0, 0.17)], "leather", sides=10,
                axis=(j, (0.0, 1.0, 0.0), (1.0, 0.0, 0.0)))
    # The goose-neck: a riser from the plate through the swivel collar, bending over in a quarter turn to the knuckle.
    p.cylinder((0.0, 0.7, 0.0), (0.0, 1.15, 0.0), 0.22, 0.22, "bronze", sides=14)
    p.lathe([(0.34, 0.78), (0.34, 1.02)], "bronze", sides=14)
    bend, bend_r = (0.0, 1.15, -0.45), 0.45
    p.torus(bend, (1.0, 0.0, 0.0), bend_r, 0.21, "bronze", sides=8, around=12, arc=math.pi / 2, start=0.0)
    knuckle = (0.0, 1.6, -0.45)
    p.lathe([(0.0, -0.27), (0.2, -0.2), (0.27, 0.0), (0.2, 0.2), (0.0, 0.27)], "bronze", sides=12,
            axis=(knuckle, (0.0, 0.0, -1.0), (1.0, 0.0, 0.0)))
    # The barrel: a long taper from the knuckle, aimed out (-z) and a little up, ringed, to a slender fluted nozzle.
    aim = unit((0.0, 0.2, -1.0))
    base = add(knuckle, scale(aim, 0.18))
    length = 2.6
    tip = add(base, scale(aim, length))
    p.cylinder(base, tip, 0.2, 0.09, "bronze", sides=14)
    for t, r in ((0.08, 0.235), (0.45, 0.17), (0.82, 0.12)):
        c = add(base, scale(aim, length * t))
        p.cylinder(add(c, scale(aim, -0.06)), add(c, scale(aim, 0.06)), r, r, "bronze", sides=14)
    p.cylinder(tip, add(tip, scale(aim, 0.4)), 0.075, 0.055, "bronze", sides=10)
    # The tiller behind the knuckle, its grip bound in leather, the weight box on its end.
    back = add(knuckle, (0.0, 0.25, 1.4))
    p.cylinder(add(knuckle, (0.0, 0.1, 0.2)), back, 0.05, 0.045, "bronze", sides=8)
    p.cylinder(add(knuckle, (0.0, 0.17, 0.75)), add(knuckle, (0.0, 0.23, 1.25)), 0.065, 0.065, "leather", sides=8)
    p.box(back[0] - 0.18, back[0] + 0.18, back[1] - 0.32, back[1] + 0.05, back[2] - 0.05, back[2] + 0.3, "bronze")
    p.export()


def valve_stand():
    p = Piece("digger-valve-stand")
    # The pipe through its foot, half sunk in the floor, flanged either side of the post.
    p.cylinder((-1.0, 0.08, 0.0), (1.0, 0.08, 0.0), 0.14, 0.14, "bronze", sides=12)
    for x in (-0.82, -0.38, 0.38, 0.82):
        p.cylinder((x - 0.05, 0.08, 0.0), (x + 0.05, 0.08, 0.0), 0.19, 0.19, "bronze", sides=12)
    # The post: a cast plinth, a tapering square shaft grooved on each face, a band, and the stem up to the ring.
    p.frustum(0.0, 0.0, 0.0, 0.3, 0.32, 0.28, "bronze")
    p.frustum(0.0, 0.0, 0.3, 0.88, 0.2, 0.13, "bronze")
    for (dx, dz) in ((0, -1), (0, 1), (-1, 0), (1, 0)):
        for k in (-1, 1):
            off = k * 0.06
            a = (dx * 0.2 + (off if dz else 0), 0.35, dz * 0.2 + (off if dx else 0))
            b = (dx * 0.135 + (off * 0.65 if dz else 0), 0.82, dz * 0.135 + (off * 0.65 if dx else 0))
            p.cylinder(a, b, 0.015, 0.012, "bronze", sides=5)
    p.frustum(0.0, 0.0, 0.62, 0.72, 0.19, 0.19, "bronze")
    p.cylinder((0.0, 0.86, 0.0), (0.0, 1.0, 0.0), 0.05, 0.045, "bronze", sides=10)
    # The valve ring: a horizontal wheel with four spokes and a hub, its rim bound in leather in one place.
    p.lathe([(0.07, 0.96), (0.07, 1.04)], "bronze", sides=10)
    p.torus((0.0, 1.0, 0.0), (0.0, 1.0, 0.0), 0.32, 0.03, "bronze", sides=20, around=6)
    for k in range(4):
        a = math.pi / 4 + k * math.pi / 2
        p.cylinder((0.06 * math.cos(a), 1.0, 0.06 * math.sin(a)), (0.31 * math.cos(a), 1.0, 0.31 * math.sin(a)), 0.02, 0.02, "bronze", sides=6)
    p.torus((0.0, 1.0, 0.0), (0.0, 1.0, 0.0), 0.32, 0.038, "leather", sides=4, around=6, arc=math.pi / 3, start=-math.pi / 2)
    p.export()


def torch_standard():
    p = Piece("digger-torch-standard")
    top = 1.95
    p.frustum(0.0, 0.0, 0.0, 0.12, 0.3, 0.28, "bronze")
    p.frustum(0.0, 0.0, 0.12, 0.3, 0.22, 0.17, "bronze")
    p.frustum(0.0, 0.0, 0.3, top - 0.05, 0.075, 0.05, "bronze")
    for (dx, dz) in ((0, -1), (0, 1), (-1, 0), (1, 0)):
        a = (dx * 0.077, 0.45, dz * 0.077)
        b = (dx * 0.053, top - 0.25, dz * 0.053)
        p.cylinder(a, b, 0.012, 0.01, "bronze", sides=5)
    for y in (0.36, 1.1, top - 0.15):
        p.frustum(0.0, 0.0, y, y + 0.08, 0.095, 0.095, "bronze")
    p.frustum(0.0, 0.0, 0.72, 0.9, 0.085, 0.085, "bronze")
    p.cylinder((0.0, top - 0.07, 0.0), (0.0, top + 0.01, 0.0), 0.05, 0.07, "bronze", sides=10)
    cup(p, (0.0, top, 0.0))
    p.export()

    glow = Piece("digger-torch-glow")
    flame(glow, (0.0, top + 0.13, 0.0))
    glow.export()


PIECES = {"digger-portal": portal, "digger-sluice-gate": sluice_gate, "digger-flume": flume, "digger-monitor": monitor,
          "digger-valve-stand": valve_stand, "digger-torch-standard": torch_standard, "digger-barricade": barricade}

OUT.mkdir(parents=True, exist_ok=True)
for name, make in PIECES.items():
    if ONLY and name not in ONLY:
        continue
    reset()
    make()
