"""The robbed roundel wall (#11399): the ruin kit's wall-roundel with its Ancient inserts pried out by the diggers.

Reads content/game/models/dungeon-kit/wall-roundel.prop-mesh.json and writes wall-roundel-robbed.prop-mesh.json beside
it, drawn with the same texture and emission map:
- the great ceramic disc, its brass ring and the recess's floor go, and a socket is cut deeper into the wall in their
  place: its rim left ragged by the setting broken round it (chipped edges), its sides and back shadowed;
- the small ceramic roundels on the pilasters' strips go too, leaving their brass cups empty.
The socket's faces take their paint from the panel's own plain stone beside the recess, so the piece needs no paint of
its own. Run from the repository root: python3 -I authoring/tools/diggers/robbed_socket.py
"""
import json
import math
import random
import sys
from pathlib import Path

ROOT = Path(__file__).resolve().parents[3]
KIT = ROOT / "content/game/models/dungeon-kit"
SOURCE, TARGET = KIT / "wall-roundel.prop-mesh.json", KIT / "wall-roundel-robbed.prop-mesh.json"

# The kit's frame (asset-pipeline legacy/experiments/dungeon-kit/kit_authored.py): the panel's back at z = -3.5 behind
# the roundel, the roundel's centre 3 m up (2 m over the floor's top) and its recess 1.2 m across and 5 cm deep.
INNER, PILASTER, PANEL_BACK = 3.0, 0.6, 0.5
CENTRE_Y, RADIUS, RECESS_Z = 3.0, 1.2, -3.55
# The small roundels on the pilasters' strips: their radius, their centres' x, heights and depth.
SMALL, SMALL_X, SMALL_YS, SMALL_Z = 0.11, INNER - PILASTER / 2, (1.7, 2.9, 4.1), -2.83
# The socket: its back's depth, how far in its ragged rim reaches from the recess's edge (least, and the most its wander
# adds), how much its sides narrow to its back, how many points round it and how many deep bites it has.
SOCKET_BACK, RIM_IN, RIM_JAG, TAPER, POINTS, BITES = -3.82, 0.05, 0.16, 0.86, 48, 4
# Shadow (vertex colour) on the rim's ledge, at the socket's mouth and at its back.
LEDGE_SHADE, MOUTH_SHADE, BACK_SHADE = 0.8, 0.62, 0.42
# The plain stone the socket's paint is taken from: the panel's band between the recess and the pilaster, at the
# point's own height (its x squeezed into the band).
BAND_FROM, BAND_SQUEEZE = RADIUS + 0.08, 0.85
SEED = 11399
WELD = 1e-4


def load():
    mesh = json.loads(SOURCE.read_text())
    part = mesh["parts"][0]
    n = len(part["positions"]) // 3
    verts = [tuple(part["positions"][3 * i:3 * i + 3]) for i in range(n)]
    uvs = [tuple(part["uvs"][2 * i:2 * i + 2]) for i in range(n)]
    colours = [tuple(part["colors"][4 * i:4 * i + 4]) for i in range(n)]
    normals = [tuple(part["normals"][3 * i:3 * i + 3]) for i in range(n)]
    tris = [tuple(part["indices"][t:t + 3]) for t in range(0, len(part["indices"]), 3)]
    return mesh, verts, uvs, colours, normals, tris


def components(verts, tris):
    """Each triangle's connected piece, joining vertices at one position (a glTF mesh splits them at seams)."""
    key = {}
    weld = [key.setdefault(tuple(round(c / WELD) for c in v), len(key)) for v in verts]
    parent = list(range(len(key)))

    def find(a):
        while parent[a] != a:
            parent[a] = parent[parent[a]]
            a = parent[a]
        return a

    for t in tris:
        a = find(weld[t[0]])
        for v in t[1:]:
            b = find(weld[v])
            if a != b:
                parent[b] = a
    return [find(weld[t[0]]) for t in tris]


def doomed(verts, tris):
    """The triangles of the inserts and their setting: the disc, its ring, the recess's floor and the small roundels."""
    piece = components(verts, tris)
    spans = {}
    for t, c in zip(tris, piece):
        for v in t:
            lo, hi = spans.setdefault(c, ([math.inf] * 3, [-math.inf] * 3))
            for k in range(3):
                lo[k], hi[k] = min(lo[k], verts[v][k]), max(hi[k], verts[v][k])

    def insert(c):
        lo, hi = spans[c]
        mid = [(lo[k] + hi[k]) / 2 for k in range(3)]
        size = [hi[k] - lo[k] for k in range(3)]
        # The disc and the ring: whole pieces round the roundel's centre, no wider than the ring.
        if abs(mid[0]) < 0.05 and abs(mid[1] - CENTRE_Y) < 0.05 and max(size[0], size[1]) < 2 * (RADIUS + 0.1):
            return True
        # A small roundel: a sphere of its radius on a strip.
        return (abs(abs(mid[0]) - SMALL_X) < 0.03 and any(abs(mid[1] - y) < 0.03 for y in SMALL_YS)
                and abs(mid[2] - SMALL_Z) < 0.03 and max(size) < 2 * SMALL + 0.02)

    gone = set()
    for i, (t, c) in enumerate(zip(tris, piece)):
        floor = all(abs(verts[v][2] - RECESS_Z) < 0.004 and math.hypot(verts[v][0], verts[v][1] - CENTRE_Y) < RADIUS + 0.01 for v in t)
        if floor or insert(c):
            gone.add(i)
    return gone


def panel_faces(verts, uvs, tris, normals):
    """The panel's face triangles in plan (x, y) with their uvs, for painting the socket from the stone beside it."""
    faces = []
    panel_half = INNER - PILASTER
    for t in tris:
        p = [verts[v] for v in t]
        if not all(abs(q[0]) < panel_half and 1.3 < q[1] < 4.7 for q in p):
            continue
        if not all(abs(q[2] - (-INNER - PANEL_BACK * math.cos(0.5 * math.pi * q[0] / panel_half))) < 0.02 for q in p):
            continue
        if sum(normals[v][2] for v in t) / 3 < 0.7:
            continue
        faces.append(([(q[0], q[1]) for q in p], [uvs[v] for v in t]))
    return faces


def paint_at(faces, x, y):
    """The panel's uv at a point of its face (the nearest face's, by barycentric weights)."""
    best, best_d = None, math.inf
    for (a, b, c), (ua, ub, uc) in faces:
        det = (b[1] - c[1]) * (a[0] - c[0]) + (c[0] - b[0]) * (a[1] - c[1])
        if abs(det) < 1e-12:
            continue
        w1 = ((b[1] - c[1]) * (x - c[0]) + (c[0] - b[0]) * (y - c[1])) / det
        w2 = ((c[1] - a[1]) * (x - c[0]) + (a[0] - c[0]) * (y - c[1])) / det
        w3 = 1 - w1 - w2
        outside = -min(w1, w2, w3, 0)
        if outside < best_d:
            best_d = outside
            w = [max(w1, 0), max(w2, 0), max(w3, 0)]
            s = sum(w)
            best = tuple((w[0] * ua[k] + w[1] * ub[k] + w[2] * uc[k]) / s for k in range(2))
            if outside == 0:
                break
    return best


def band(x, y):
    """Where a socket point takes its paint: the plain stone of the panel's band beside the recess (the right-hand one, whose
    paint is calm), its distance across folded into the band, at its own height."""
    return BAND_FROM + abs(x) * BAND_SQUEEZE * (INNER - PILASTER - BAND_FROM) / RADIUS, y


def socket():
    """The socket's triangles as (positions, shade) per corner: the ragged ledge, the sides and the back."""
    rng = random.Random(SEED)
    # The rim: how far in from the recess's edge the broken setting reaches at each point round it, a slow wander of a
    # few waves with a few deep bites where chunks of the setting came away with the insert.
    phases = [rng.uniform(0, 2 * math.pi) for _ in range(3)]
    bites = [(rng.uniform(0, 2 * math.pi), rng.uniform(0.25, 0.5), rng.uniform(0.1, 0.22)) for _ in range(BITES)]
    rim = []
    for k in range(POINTS):
        a = 2 * math.pi * k / POINTS
        r = RIM_IN + RIM_JAG * (0.5 + 0.25 * math.sin(2 * a + phases[0]) + 0.15 * math.sin(5 * a + phases[1]) + 0.1 * math.sin(9 * a + phases[2]))
        for (at, width, depth) in bites:
            gap = abs((a - at + math.pi) % (2 * math.pi) - math.pi)
            if gap < width:
                r += depth * (1 - gap / width)
        rim.append(r + rng.uniform(-0.015, 0.015))
    angle = [2 * math.pi * k / POINTS for k in range(POINTS)]
    at = lambda a, r, z: (math.cos(a) * r, CENTRE_Y + math.sin(a) * r, z)
    out = []
    for k in range(POINTS):
        a0, a1 = angle[k], angle[(k + 1) % POINTS]
        r0, r1 = RADIUS - rim[k], RADIUS - rim[(k + 1) % POINTS]
        # The ledge at the old recess's depth, from the recess's edge in to the ragged rim.
        e0, e1 = at(a0, RADIUS + 0.005, RECESS_Z), at(a1, RADIUS + 0.005, RECESS_Z)
        i0, i1 = at(a0, r0, RECESS_Z), at(a1, r1, RECESS_Z)
        out += [((e0, LEDGE_SHADE), (i0, LEDGE_SHADE), (e1, LEDGE_SHADE)), ((e1, LEDGE_SHADE), (i0, LEDGE_SHADE), (i1, LEDGE_SHADE))]
        # The sides, narrowing to the back.
        b0, b1 = at(a0, r0 * TAPER, SOCKET_BACK), at(a1, r1 * TAPER, SOCKET_BACK)
        out += [((i0, MOUTH_SHADE), (b0, BACK_SHADE), (i1, MOUTH_SHADE)), ((i1, MOUTH_SHADE), (b0, BACK_SHADE), (b1, BACK_SHADE))]
        # The back, a fan round its centre.
        out.append(((b0, BACK_SHADE), (at(0, 0, SOCKET_BACK + 0.02), BACK_SHADE), (b1, BACK_SHADE)))
    return out


def normal(a, b, c):
    u = [b[k] - a[k] for k in range(3)]
    v = [c[k] - a[k] for k in range(3)]
    n = (u[1] * v[2] - u[2] * v[1], u[2] * v[0] - u[0] * v[2], u[0] * v[1] - u[1] * v[0])
    length = math.sqrt(sum(q * q for q in n)) or 1
    return tuple(q / length for q in n)


def main():
    mesh, verts, uvs, colours, normals, tris = load()
    gone = doomed(verts, tris)
    faces = panel_faces(verts, uvs, tris, normals)
    if not faces:
        sys.exit("no panel faces found to paint the socket from")
    kept = [t for i, t in enumerate(tris) if i not in gone]
    positions, out_uvs, out_colours, out_normals, indices = [], [], [], [], []
    used = {}
    for t in kept:
        for v in t:
            if v not in used:
                used[v] = len(used)
                positions += verts[v]
                out_uvs += uvs[v]
                out_colours += colours[v]
                out_normals += normals[v]
            indices.append(used[v])
    added = socket()
    for tri in added:
        corners = [p for p, _ in tri]
        n = normal(*corners)
        # Face the room (+z), whichever way a triangle was wound.
        if n[2] < 0 and abs(n[2]) > 0.2 or (abs(n[2]) <= 0.2 and (n[0] * corners[0][0] + n[1] * (corners[0][1] - CENTRE_Y)) > 0):
            tri = (tri[0], tri[2], tri[1])
            corners = [p for p, _ in tri]
            n = normal(*corners)
        for p, shade in tri:
            x, y = band(p[0], p[1])
            uv = paint_at(faces, x, y)
            indices.append(len(positions) // 3)
            positions += [round(c, 4) for c in p]
            out_uvs += [round(c, 5) for c in uv]
            out_colours += [shade, shade, shade, 1.0]
            out_normals += [round(c, 4) for c in n]
    part = mesh["parts"][0]
    part.update(positions=positions, uvs=out_uvs, colors=out_colours, normals=out_normals, indices=indices)
    mesh["name"] = "wall-roundel-robbed"
    TARGET.write_text(json.dumps(mesh, separators=(",", ":")))
    print(f"ROBBED {TARGET.name}: {len(gone)} insert triangles out, {len(added)} socket triangles in, {len(indices) // 3} triangles")


if __name__ == "__main__":
    main()
