"""The buried ancient towers' cache (#11254): a provisional sealed Ancient container for the ground floor's vault.

An oval ceramic-shelled vessel stands on a low plinth in a cradle of four curved ribs; a seated insert on its front is the
seal, drawn as its own glowing piece (amber). Patch has not settled the look (the crew board's tower thread), so this is a
placeholder in the kit's frame and manner: a prop mesh in one cell's frame (origin at the cell's centre, the floor's top at
1 m), its front facing -z, textured from a small pixel atlas at the kit's scale.

Run from the repository root: python3 -I authoring/tools/generators/make-tower-cache.py
It writes content/game/models/dungeon-kit/tower-cache{,-seal}.prop-mesh.json, the cache's collider
(tower-cache.collider.json: an octagonal prism round the vessel) and content/game/textures/dungeon-kit/tower-cache{,-seal}.png.
"""
import json
import math
import random
import struct
import sys
import zlib
from pathlib import Path

ROOT = Path(__file__).resolve().parents[3]
MODELS = ROOT / "content/game/models/dungeon-kit"
TEXTURES = ROOT / "content/game/textures/dungeon-kit"

FLOOR = 1.0  # the floor's top in the cell's frame
PLINTH_RADIUS, PLINTH_HEIGHT = 0.72, 0.18
VESSEL_RADIUS, VESSEL_HALF_HEIGHT = 0.5, 0.72
RIB_OFFSET, RIB_WIDTH, RIB_DEPTH = 0.05, 0.09, 0.07
SEAL_RADIUS, SEAL_DEPTH = 0.2, 0.07
SEGMENTS, RINGS = 24, 14
ATLAS = 32
# Atlas rows (v from the top): ceramic, bronze, stone, each a band of texels; the seal's own small texture is amber.
BANDS = {"ceramic": (0, 12), "bronze": (12, 20), "stone": (20, 32)}
COLOURS = {"ceramic": (226, 214, 188), "bronze": (98, 78, 52), "stone": (156, 142, 120)}
SEAL = (232, 150, 52)


class Mesh:
    def __init__(self):
        self.positions, self.normals, self.uvs, self.indices = [], [], [], []

    def vertex(self, p, n, uv):
        self.positions += [round(c, 4) for c in p]
        length = math.sqrt(sum(c * c for c in n)) or 1.0
        self.normals += [round(c / length, 4) for c in n]
        self.uvs += [round(uv[0], 4), round(uv[1], 4)]
        return len(self.positions) // 3 - 1

    def quad(self, a, b, c, d):
        self.indices += [a, b, c, a, c, d]

    def band_uv(self, band, u, t):
        top, bottom = BANDS[band]
        return (0.05 + 0.9 * u, (top + 0.5 + t * (bottom - top - 1)) / ATLAS)

    def json(self, name, texture):
        xs, ys, zs = self.positions[0::3], self.positions[1::3], self.positions[2::3]
        return {
            "name": name,
            "height": round(max(ys) - min(ys), 3),
            "bounds": {"min": [min(xs), min(ys), min(zs)], "max": [max(xs), max(ys), max(zs)]},
            "parts": [{"role": "solid", "positions": self.positions, "normals": self.normals, "uvs": self.uvs,
                       "colors": [1.0] * (len(self.positions) // 3 * 4), "indices": self.indices}],
            "textures": {"solid": texture},
        }


def ellipsoid(mesh, centre, radii, band, theta=(0.0, math.pi), flip=False):
    """A surface of revolution about y: rings from theta[0] (top) to theta[1], each SEGMENTS around."""
    rows = []
    for r in range(RINGS + 1):
        t = theta[0] + (theta[1] - theta[0]) * r / RINGS
        row = []
        for s in range(SEGMENTS + 1):
            a = 2 * math.pi * s / SEGMENTS
            n = (math.sin(t) * math.cos(a), math.cos(t), math.sin(t) * math.sin(a))
            p = (centre[0] + radii[0] * n[0], centre[1] + radii[1] * n[1], centre[2] + radii[2] * n[2])
            normal = (n[0] / radii[0], n[1] / radii[1], n[2] / radii[2])
            row.append(mesh.vertex(p, normal, mesh.band_uv(band, s / SEGMENTS, r / RINGS)))
        rows.append(row)
    for r in range(RINGS):
        for s in range(SEGMENTS):
            a, b, c, d = rows[r][s], rows[r][s + 1], rows[r + 1][s + 1], rows[r + 1][s]
            mesh.quad(*(a, d, c, b) if not flip else (a, b, c, d))


def cylinder(mesh, centre, radius, height, band):
    """A closed upright cylinder from centre[1] up by height."""
    bottom, top = [], []
    for s in range(SEGMENTS + 1):
        a = 2 * math.pi * s / SEGMENTS
        x, z = math.cos(a), math.sin(a)
        bottom.append(mesh.vertex((centre[0] + radius * x, centre[1], centre[2] + radius * z), (x, 0, z), mesh.band_uv(band, s / SEGMENTS, 1)))
        top.append(mesh.vertex((centre[0] + radius * x, centre[1] + height, centre[2] + radius * z), (x, 0, z), mesh.band_uv(band, s / SEGMENTS, 0)))
    for s in range(SEGMENTS):
        mesh.quad(bottom[s], top[s], top[s + 1], bottom[s + 1])
    hub = mesh.vertex((centre[0], centre[1] + height, centre[2]), (0, 1, 0), mesh.band_uv(band, 0.5, 0.5))
    rim = [mesh.vertex((centre[0] + radius * math.cos(2 * math.pi * s / SEGMENTS), centre[1] + height,
                        centre[2] + radius * math.sin(2 * math.pi * s / SEGMENTS)), (0, 1, 0), mesh.band_uv(band, s / SEGMENTS, 0.2))
           for s in range(SEGMENTS + 1)]
    for s in range(SEGMENTS):
        mesh.indices += [hub, rim[s + 1], rim[s]]


def rib(mesh, centre, azimuth, band):
    """A curved rib clasping the vessel: a flat bar following its side from the plinth up to its shoulder."""
    steps = 16
    ax, az = math.cos(azimuth), math.sin(azimuth)
    tx, tz = -az, ax  # across the rib
    outer, inner = [], []
    for i in range(steps + 1):
        t = math.radians(150 - 110 * i / steps)  # from below the belly up to the shoulder
        rad = VESSEL_RADIUS * math.sin(t) + RIB_OFFSET
        y = centre[1] + VESSEL_HALF_HEIGHT * math.cos(t)
        n = (math.sin(t) * ax, math.cos(t) * VESSEL_RADIUS / VESSEL_HALF_HEIGHT, math.sin(t) * az)
        for side, store, depth in ((0, outer, RIB_DEPTH), (1, inner, 0.0)):
            r = rad + depth
            pair = []
            for w in (-RIB_WIDTH / 2, RIB_WIDTH / 2):
                p = (centre[0] + r * ax + w * tx, y, centre[2] + r * az + w * tz)
                pair.append(mesh.vertex(p, n if side == 0 else (-n[0], -n[1], -n[2]), mesh.band_uv(band, i / steps, 0.5 + w)))
            store.append(pair)
    for i in range(steps):
        mesh.quad(outer[i][0], outer[i + 1][0], outer[i + 1][1], outer[i][1])
        mesh.quad(inner[i][1], inner[i + 1][1], inner[i + 1][0], inner[i][0])
        mesh.quad(outer[i][1], outer[i + 1][1], inner[i + 1][1], inner[i][1])
        mesh.quad(inner[i][0], inner[i + 1][0], outer[i + 1][0], outer[i][0])


COLLIDER_SIDES = 8


def collider(top):
    """An upright octagonal prism round the vessel, from the floor to its top, closed at both ends."""
    positions, indices = [], []
    for y in (FLOOR, top):
        for k in range(COLLIDER_SIDES):
            a = 2 * math.pi * (k + 0.5) / COLLIDER_SIDES
            positions += [round(PLINTH_RADIUS * math.cos(a), 4), y, round(PLINTH_RADIUS * math.sin(a), 4)]
    n = COLLIDER_SIDES
    for k in range(n):
        a, b = k, (k + 1) % n
        indices += [a, n + a, n + b, a, n + b, b]
    for k in range(1, n - 1):
        indices += [0, k + 1, k, n, n + k, n + k + 1]
    return {"name": "tower-cache", "collider": True, "parts": [{"role": "solid", "positions": positions, "indices": indices}]}


def png(path, pixels, size):
    raw = b"".join(b"\x00" + bytes(c for px in pixels[y * size:(y + 1) * size] for c in px) for y in range(size))
    def chunk(kind, data):
        body = kind + data
        return struct.pack(">I", len(data)) + body + struct.pack(">I", zlib.crc32(body) & 0xFFFFFFFF)
    path.write_bytes(b"\x89PNG\r\n\x1a\n" + chunk(b"IHDR", struct.pack(">IIBBBBB", size, size, 8, 6, 0, 0, 0))
                     + chunk(b"IDAT", zlib.compress(raw, 9)) + chunk(b"IEND", b""))


def atlas():
    rng = random.Random(11254)
    pixels = []
    for y in range(ATLAS):
        band = next(name for name, (top, bottom) in BANDS.items() if top <= y < bottom)
        base = COLOURS[band]
        for x in range(ATLAS):
            shade = 1.0 + rng.uniform(-0.08, 0.08)
            if band == "ceramic" and (x + y) % 9 == 0:
                shade -= 0.12  # a faint glaze crackle
            pixels.append(tuple(max(0, min(255, int(c * shade))) for c in base) + (255,))
    return pixels


def main():
    MODELS.mkdir(parents=True, exist_ok=True)
    TEXTURES.mkdir(parents=True, exist_ok=True)
    centre = (0.0, FLOOR + PLINTH_HEIGHT + VESSEL_HALF_HEIGHT * 0.92, 0.0)

    cache = Mesh()
    cylinder(cache, (0.0, FLOOR, 0.0), PLINTH_RADIUS, PLINTH_HEIGHT, "stone")
    ellipsoid(cache, centre, (VESSEL_RADIUS, VESSEL_HALF_HEIGHT, VESSEL_RADIUS), "ceramic")
    for k in range(4):
        rib(cache, centre, math.pi / 4 + k * math.pi / 2, "bronze")
    # The seal's seat: a bronze ring standing proud of the shell on its front (-z).
    seat_y = centre[1] + 0.05
    ellipsoid(cache, (0.0, seat_y, -VESSEL_RADIUS + 0.02), (SEAL_RADIUS + 0.06, SEAL_RADIUS + 0.06, SEAL_DEPTH + 0.02), "bronze",
              theta=(0.0, math.pi))

    seal = Mesh()
    seal.band_uv = lambda band, u, t: (0.05 + 0.9 * u, 0.05 + 0.9 * t)
    ellipsoid(seal, (0.0, seat_y, -VESSEL_RADIUS - 0.03), (SEAL_RADIUS, SEAL_RADIUS, SEAL_DEPTH), "seal")

    (MODELS / "tower-cache.prop-mesh.json").write_text(json.dumps(cache.json("tower-cache", "textures/dungeon-kit/tower-cache.png"), separators=(",", ":")))
    top = max(cache.positions[1::3])
    (MODELS / "tower-cache.collider.json").write_text(json.dumps(collider(round(top, 3)), separators=(",", ":")))
    (MODELS / "tower-cache-seal.prop-mesh.json").write_text(json.dumps(seal.json("tower-cache-seal", "textures/dungeon-kit/tower-cache-seal.png"), separators=(",", ":")))
    png(TEXTURES / "tower-cache.png", atlas(), ATLAS)
    png(TEXTURES / "tower-cache-seal.png", [SEAL + (255,)] * (8 * 8), 8)
    print("wrote tower-cache and tower-cache-seal", file=sys.stderr)


if __name__ == "__main__":
    main()
