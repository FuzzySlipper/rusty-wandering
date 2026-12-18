#!/usr/bin/env python3
"""Build Wandering Years' Batch 2 held weapons (1820–1865 blades & sidearms)
using sand3d 1.7.0 in the canonical held frame:
  origin = palm grip center (0, 0, 0)
  Blender +Z -> glTF +Y = business end
  Blender -Y -> glTF +Z = cutting edge forward
  Blender +X -> glTF +X = right

Produces 4 glTF 2.0 GLBs:
  1. naval_cutlass_1841.glb - Pattern 1841 boarding cutlass (blackened iron guard, broad curved blade)
  2. officer_spadroon.glb   - 1830s-1840s officer's straight spadroon (gilt brass stirrup hilt)
  3. bowie_knife.glb        - 1840s frontier clip-point Bowie knife (brass S-guard, riveted wood grip)
  4. sailors_dirk.glb       - Early 19th-century maritime dirk (diamond blade, brass guard, cuffed leather grip)

Run via:
  PYTHONPATH=/home/agent/.local/lib/sand3d-py313 \\
    blender --background --python-use-system-env --python authoring/tools/held/build_blades_batch2.py
"""

from __future__ import annotations

import math
import sys
from pathlib import Path
from typing import Dict, List, Tuple

import bpy
import sand3d as s3d

THIS_DIR = Path(__file__).resolve().parent
if str(THIS_DIR) not in sys.path:
    sys.path.insert(0, str(THIS_DIR))

import weapon_materials as wm  # noqa: E402


REPO_ROOT = THIS_DIR.parents[2]
OUT_DIR = REPO_ROOT / "authoring" / "assets" / "held" / "batch2-blades"
TEX_DIR = OUT_DIR / "textures"
PROOF_DIR = OUT_DIR / "proofs"


# ---------------------------------------------------------------------------
# 1. Pattern 1841 Naval Boarding Cutlass (0.76 m overall, palm grip at z = 0)
#    Modeled from 01_swords_19c-s101.png (#2): heavy blackened-iron D-guard
#    with upper quillon ring, ribbed black leather grip, broad curved blade
#    with deep fuller and flared chopping belly near the tip.
# ---------------------------------------------------------------------------
def make_naval_cutlass_1841() -> Tuple[List[Tuple[bpy.types.Object, str]], float]:
    s3d.empty_scene()
    s3d.units("m")
    s3d.facets(14)

    # 1. Ribbed charcoal-leather grip (palm center at z = 0, compact maritime wrap)
    grip_stations = [
        (-0.062, 0.023, 0.030, +0.004),
        (-0.038, 0.024, 0.032, +0.001),
        ( 0.000, 0.025, 0.033,  0.000),
        (+0.036, 0.024, 0.031, +0.001),
        (+0.056, 0.023, 0.029, +0.002),
    ]
    grip = s3d.loft(
        "cutlass_grip",
        *[s3d.at(s3d.ellipse(wx, dy), on=s3d.Frame((0.0, yc, z))) for z, wx, dy, yc in grip_stations],
    )
    grip_ribs: List[Tuple[bpy.types.Object, str]] = []
    for i, rz in enumerate([-0.046, -0.031, -0.016, 0.000, +0.016, +0.031, +0.045]):
        rib = s3d.extrude(
            f"cutlass_grip_rib_{i}",
            s3d.ellipse(0.0265, 0.0345),
            h=0.0042,
            on=s3d.Frame((0.0, 0.001, rz - 0.0021)),
        )
        grip_ribs.append((rib, "ribbed_leather"))

    # 2. Blackened forged-iron naval guard: stout cross-plate + figure-8 half-basket + upper quillon loop + pommel
    ferrule = s3d.extrude(
        "cutlass_ferrule",
        s3d.ellipse(0.027, 0.035),
        h=0.013,
        on=s3d.Frame((0.0, 0.001, 0.054)),
    )
    pommel_cap = s3d.loft(
        "cutlass_pommel",
        s3d.at(s3d.ellipse(0.026, 0.034), on=s3d.Frame((0.0, 0.005, -0.058))),
        s3d.at(s3d.ellipse(0.030, 0.041), on=s3d.Frame((0.0, 0.008, -0.072))),
        s3d.at(s3d.ellipse(0.022, 0.030), on=s3d.Frame((0.0, 0.009, -0.086))),
    )
    backstrap = s3d.loft(
        "cutlass_backstrap",
        s3d.at(s3d.rect(0.016, 0.009, r=0.002), on=s3d.Frame((0.0, +0.018, -0.064))),
        s3d.at(s3d.rect(0.015, 0.008, r=0.002), on=s3d.Frame((0.0, +0.017,  0.000))),
        s3d.at(s3d.rect(0.016, 0.009, r=0.002), on=s3d.Frame((0.0, +0.016, +0.060))),
    )
    # Thick blackened-iron crossguard plate with flared knuckle shield
    guard_plate = s3d.extrude(
        "cutlass_guard_plate",
        s3d.ellipse(0.064, 0.128),
        h=0.008,
        on=s3d.Frame((0.0, -0.012, 0.066)),
    )
    # Iconic upper rolled quillon ring (+Y side, straight off concept plate #2!)
    quillon_stem = s3d.extrude(
        "cutlass_quillon_stem",
        s3d.rect(0.010, 0.024, r=0.003),
        h=0.009,
        on=s3d.Frame((0.0, +0.054, 0.066)),
    )
    ring_pts = [
        (0.0, +0.068 + 0.011 * math.cos(a), 0.071 + 0.011 * math.sin(a))
        for a in [i * (2.0 * math.pi / 12.0) for i in range(12)]
    ]
    quillon_ring = s3d.wire("cutlass_quillon_ring", ring_pts, d=0.0055, closed=True)

    # Broad curved blackened-iron knuckle-guard band (wide forged strip instead of thin wire!)
    bow_pts = [
        (0.0, -0.064, +0.069),
        (0.0, -0.078, +0.036),
        (0.0, -0.078, -0.016),
        (0.0, -0.056, -0.060),
        (0.0, -0.012, -0.076),
    ]
    bow_secs = []
    for i, (bx, by, bz) in enumerate(bow_pts):
        if i == 0:
            nxt = bow_pts[1]
            tvec = (nxt[0] - bx, nxt[1] - by, nxt[2] - bz)
        elif i == len(bow_pts) - 1:
            prv = bow_pts[-2]
            tvec = (bx - prv[0], by - prv[1], bz - prv[2])
        else:
            prv, nxt = bow_pts[i - 1], bow_pts[i + 1]
            tvec = (nxt[0] - prv[0], nxt[1] - prv[1], nxt[2] - prv[2])
        w_strip = 0.038 if i in (1, 2) else 0.024
        bow_secs.append(
            s3d.at(s3d.rect(w_strip, 0.007, r=0.0025), on=s3d.Frame((bx, by, bz), normal=tvec, up=(1, 0, 0)))
        )
    knuckle_shield = s3d.loft("cutlass_knuckle_shield", *bow_secs)

    # Secondary half-basket side guard curving around outer (+X) hand
    side_guard = s3d.wire(
        "cutlass_side_guard",
        [
            (+0.028, -0.044, +0.069),
            (+0.048, -0.052, +0.024),
            (+0.046, -0.048, -0.022),
            (+0.020, -0.042, -0.056),
            ( 0.000, -0.028, -0.072),
        ],
        d=0.010,
        fillet=0.014,
    )

    # 3. Broad curved naval cutlass blade (shorter & meatier than cavalry sabre, flared belly near tip!)
    def cutlass_y_spine(z: float) -> float:
        t = max(0.0, (z - 0.074) / (0.680 - 0.074))
        return +0.016 + 0.050 * (t ** 2.05)

    def cutlass_width(z: float) -> float:
        t = max(0.0, (z - 0.074) / (0.680 - 0.074))
        if t < 0.72:
            # Slight swell toward chopping belly (classic naval boarding cutlass silhouette!)
            return 0.041 + 0.007 * math.sin(math.pi * (t / 0.72))
        u = (t - 0.72) / 0.28
        return 0.0425 * max(0.05, 1.0 - (u ** 1.40))

    def cutlass_thick(z: float) -> float:
        t = max(0.0, (z - 0.074) / (0.680 - 0.074))
        return 0.0084 * (1.0 - 0.62 * t)

    ricasso = s3d.loft(
        "cutlass_ricasso",
        s3d.at(s3d.rect(0.0090, 0.040, chamfer=0.0014), on=s3d.Frame((0.0, -0.003, 0.074))),
        s3d.at(s3d.rect(0.0084, 0.039, chamfer=0.0014), on=s3d.Frame((0.0, -0.002, 0.114))),
    )

    spine_zs = [0.110, 0.20, 0.30, 0.42, 0.52, 0.60, 0.655]
    spine_secs = []
    for z in spine_zs:
        ys = cutlass_y_spine(z)
        w = cutlass_width(z)
        th = cutlass_thick(z)
        sw = max(0.0035, w * 0.34)
        spine_secs.append(
            s3d.at(s3d.rect(th, sw, chamfer=min(th, sw) * 0.22), on=s3d.Frame((0.0, ys - sw * 0.44, z)))
        )
    blade_spine = s3d.loft("cutlass_blade_spine", *spine_secs)

    edge_zs = [0.110, 0.20, 0.30, 0.42, 0.52, 0.59, 0.640, 0.680]
    edge_secs = []
    for z in edge_zs:
        ys = cutlass_y_spine(z)
        w = cutlass_width(z)
        th = cutlass_thick(z)
        y_back = ys - w * 0.24
        y_mid = ys - w * 0.56
        y_edge = ys - w
        hx_back = max(0.0006, th * 0.44)
        hx_fuller = max(0.0004, th * 0.25)  # deeper fuller groove
        pts = [
            ( 0.0,       y_edge - y_mid),
            (+hx_back,   0.0),
            (+hx_fuller, (y_back + y_mid) * 0.5 - y_mid),
            (+hx_back,   y_back - y_mid),
            (-hx_back,   y_back - y_mid),
            (-hx_fuller, (y_back + y_mid) * 0.5 - y_mid),
            (-hx_back,   0.0),
        ]
        edge_secs.append(s3d.at(s3d.poly(pts), on=s3d.Frame((0.0, y_mid, z))))
    blade_edge = s3d.loft("cutlass_blade_honed", *edge_secs)

    parts = [
        (grip, "ribbed_leather"),
        *grip_ribs,
        (ferrule, "blackened_tin"),
        (pommel_cap, "blackened_tin"),
        (backstrap, "blackened_tin"),
        (guard_plate, "blackened_tin"),
        (quillon_stem, "blackened_tin"),
        (quillon_ring, "blackened_tin"),
        (knuckle_shield, "blackened_tin"),
        (side_guard, "blackened_tin"),
        (ricasso, "forged_iron"),
        (blade_spine, "forged_iron"),
        (blade_edge, "honed_steel"),
    ]
    return parts, 0.011


# ---------------------------------------------------------------------------
# 2. 1830s-1840s Officer's Straight Spadroon (0.90 m overall, palm at z = 0)
#    Modeled from 01_swords_19c-s101.png (#3): slender straight single-edge
#    fullered blade, gilt brass stirrup guard + straight cross-quillons,
#    fluted brass urn pommel, ribbed ebony/leather grip.
# ---------------------------------------------------------------------------
def make_officer_spadroon() -> Tuple[List[Tuple[bpy.types.Object, str]], float]:
    s3d.empty_scene()
    s3d.units("m")
    s3d.facets(14)

    # 1. Slim ribbed dark leather / wire-bound grip
    grip_stations = [
        (-0.060, 0.020, 0.024, 0.0),
        (-0.032, 0.022, 0.027, 0.0),
        ( 0.000, 0.023, 0.028, 0.0),
        (+0.032, 0.022, 0.026, 0.0),
        (+0.056, 0.019, 0.023, 0.0),
    ]
    grip = s3d.loft(
        "spadroon_grip",
        *[s3d.at(s3d.ellipse(wx, dy), on=s3d.Frame((0.0, yc, z))) for z, wx, dy, yc in grip_stations],
    )
    grip_ribs: List[Tuple[bpy.types.Object, str]] = []
    for i, rz in enumerate([-0.044, -0.030, -0.015, 0.000, +0.015, +0.030, +0.044]):
        rib = s3d.extrude(
            f"spadroon_grip_rib_{i}",
            s3d.ellipse(0.0242, 0.0292),
            h=0.0036,
            on=s3d.Frame((0.0, 0.0, rz - 0.0018)),
        )
        grip_ribs.append((rib, "ribbed_leather"))

    # 2. Gilt brass urn/acorn pommel, ferrule, straight crossguard & 5-ball stirrup bow
    ferrule = s3d.extrude(
        "spadroon_ferrule",
        s3d.ellipse(0.024, 0.029),
        h=0.012,
        on=s3d.Frame((0.0, 0.0, 0.054)),
    )
    pommel_urn = s3d.loft(
        "spadroon_pommel_urn",
        s3d.at(s3d.circle(0.023), on=s3d.Frame((0.0, 0.0, -0.056))),
        s3d.at(s3d.circle(0.019), on=s3d.Frame((0.0, 0.0, -0.064))),
        s3d.at(s3d.circle(0.030), on=s3d.Frame((0.0, 0.0, -0.076))),
        s3d.at(s3d.circle(0.026), on=s3d.Frame((0.0, 0.0, -0.088))),
        s3d.at(s3d.circle(0.011), on=s3d.Frame((0.0, 0.0, -0.098))),
    )
    pommel_finial = s3d.at(s3d.sphere("spadroon_pommel_finial", 0.013), on=s3d.Frame((0.0, 0.0, -0.102)))

    # Crisp brass crossguard langets + straight cross-bar extending ±Y with acorn tips
    crossbar = s3d.loft(
        "spadroon_crossbar",
        s3d.at(s3d.ellipse(0.007, 0.009), on=s3d.Frame((0.0, +0.078, 0.068), normal=(0, 1, 0), up=(0, 0, 1))),
        s3d.at(s3d.ellipse(0.011, 0.011), on=s3d.Frame((0.0, +0.032, 0.068), normal=(0, 1, 0), up=(0, 0, 1))),
        s3d.at(s3d.ellipse(0.026, 0.014), on=s3d.Frame((0.0,  0.000, 0.068), normal=(0, 1, 0), up=(0, 0, 1))),
        s3d.at(s3d.ellipse(0.011, 0.011), on=s3d.Frame((0.0, -0.048, 0.068), normal=(0, 1, 0), up=(0, 0, 1))),
        s3d.at(s3d.ellipse(0.008, 0.009), on=s3d.Frame((0.0, -0.066, 0.068), normal=(0, 1, 0), up=(0, 0, 1))),
    )
    quillon_tip_back = s3d.at(s3d.sphere("spadroon_quillon_tip", 0.011), on=s3d.Frame((0.0, +0.080, 0.068)))
    # Oval side-guard ring on outer (+X) face (classic 1830s spadroon side-ring)
    sring_pts = [
        (+0.024 + 0.022 * math.cos(a), -0.002 + 0.032 * math.sin(a), 0.069)
        for a in [i * (2.0 * math.pi / 16.0) for i in range(16)]
    ]
    side_ring = s3d.wire("spadroon_side_ring", sring_pts, d=0.0046, closed=True)

    # Slender gilt stirrup knuckle-bow with decorative five-ball beads
    stirrup_bow = s3d.wire(
        "spadroon_stirrup_bow",
        [
            (0.0, -0.064, +0.068),
            (0.0, -0.068, +0.036),
            (0.0, -0.066, -0.020),
            (0.0, -0.048, -0.066),
            (0.0, -0.014, -0.082),
        ],
        d=0.0072,
        fillet=0.016,
    )
    bow_beads: List[Tuple[bpy.types.Object, str]] = []
    for i, (by, bz) in enumerate([(-0.068, 0.028), (-0.067, 0.006), (-0.066, -0.016), (-0.056, -0.046)]):
        bead = s3d.at(s3d.sphere(f"spadroon_bead_{i}", 0.0115), on=s3d.Frame((0.0, by, bz)))
        bow_beads.append((bead, "aged_brass"))

    # 3. Slender straight fullered spadroon blade (z = +0.072 -> +0.815, crisp taper to thrusting tip)
    def spad_width(z: float) -> float:
        t = max(0.0, (z - 0.072) / (0.815 - 0.072))
        if t < 0.80:
            return 0.026 * (1.0 - 0.34 * t)
        u = (t - 0.80) / 0.20
        return 0.0172 * max(0.05, 1.0 - (u ** 1.25))

    def spad_thick(z: float) -> float:
        t = max(0.0, (z - 0.072) / (0.815 - 0.072))
        return 0.0066 * (1.0 - 0.68 * t)

    ricasso = s3d.loft(
        "spadroon_ricasso",
        s3d.at(s3d.rect(0.0072, 0.025, chamfer=0.0012), on=s3d.Frame((0.0, 0.0, 0.072))),
        s3d.at(s3d.rect(0.0068, 0.024, chamfer=0.0012), on=s3d.Frame((0.0, 0.0, 0.118))),
    )

    spine_zs = [0.114, 0.24, 0.38, 0.52, 0.66, 0.76, 0.802]
    spine_secs = []
    for z in spine_zs:
        w = spad_width(z)
        th = spad_thick(z)
        sw = max(0.0025, w * 0.34)
        spine_secs.append(
            s3d.at(s3d.rect(th, sw, chamfer=min(th, sw) * 0.22), on=s3d.Frame((0.0, +w * 0.32, z)))
        )
    blade_spine = s3d.loft("spadroon_blade_spine", *spine_secs)

    edge_zs = [0.114, 0.24, 0.38, 0.52, 0.66, 0.74, 0.785, 0.815]
    edge_secs = []
    for z in edge_zs:
        w = spad_width(z)
        th = spad_thick(z)
        y_back = +w * 0.22
        y_mid = -w * 0.08
        y_edge = -w * 0.54
        hx_back = max(0.0005, th * 0.42)
        hx_fuller = max(0.00035, th * 0.26)
        pts = [
            ( 0.0,       y_edge - y_mid),
            (+hx_back,   0.0),
            (+hx_fuller, (y_back + y_mid) * 0.5 - y_mid),
            (+hx_back,   y_back - y_mid),
            (-hx_back,   y_back - y_mid),
            (-hx_fuller, (y_back + y_mid) * 0.5 - y_mid),
            (-hx_back,   0.0),
        ]
        edge_secs.append(s3d.at(s3d.poly(pts), on=s3d.Frame((0.0, y_mid, z))))
    blade_edge = s3d.loft("spadroon_blade_honed", *edge_secs)

    parts = [
        (grip, "ribbed_leather"),
        *grip_ribs,
        (ferrule, "aged_brass"),
        (pommel_urn, "aged_brass"),
        (pommel_finial, "aged_brass"),
        (crossbar, "aged_brass"),
        (quillon_tip_back, "aged_brass"),
        (side_ring, "aged_brass"),
        (stirrup_bow, "aged_brass"),
        *bow_beads,
        (ricasso, "forged_iron"),
        (blade_spine, "forged_iron"),
        (blade_edge, "honed_steel"),
    ]
    return parts, 0.010


# ---------------------------------------------------------------------------
# 3. 1840s Frontier Clip-Point Bowie Knife (0.38 m overall, palm at z = 0)
#    Modeled from 02_knives_dirks-s102.png (#1): curved dark hardwood grip
#    with 3 brass rivets & angled brass butt cap, chunky riveted brass bolster
#    and S-guard, broad forged clip-point blade with bright honed belly.
# ---------------------------------------------------------------------------
def make_bowie_knife() -> Tuple[List[Tuple[bpy.types.Object, str]], float]:
    s3d.empty_scene()
    s3d.units("m")
    s3d.facets(14)

    # 1. Ergonomic curved dark walnut/hickory Bowie grip (curves slightly back toward +Y at butt!)
    grip_stations = [
        (-0.068, 0.022, 0.036, +0.011),  # flared curved butt
        (-0.044, 0.023, 0.034, +0.005),
        ( 0.000, 0.024, 0.033,  0.000),  # palm grip center
        (+0.036, 0.022, 0.032, -0.001),
        (+0.052, 0.021, 0.031,  0.000),
    ]
    grip = s3d.loft(
        "bowie_grip_wood",
        *[s3d.at(s3d.superellipse(wx, dy, n=2.4), on=s3d.Frame((0.0, yc, z))) for z, wx, dy, yc in grip_stations],
    )

    # 3 proud brass grip pins passing through ±X of the wood scales
    pins: List[Tuple[bpy.types.Object, str]] = []
    for i, (pz, py) in enumerate([(-0.036, +0.004), (-0.008, +0.001), (+0.020, 0.000)]):
        pin = s3d.extrude(
            f"bowie_pin_{i}",
            s3d.circle(0.0045),
            h=0.026,
            on=s3d.Frame((-0.013, py, pz), normal=(1, 0, 0), up=(0, 0, 1)),
        )
        pins.append((pin, "aged_brass"))

    # Angled brass pommel butt cap
    pommel_cap = s3d.loft(
        "bowie_pommel_cap",
        s3d.at(s3d.superellipse(0.023, 0.037, n=2.4), on=s3d.Frame((0.0, +0.011, -0.066))),
        s3d.at(s3d.superellipse(0.024, 0.039, n=2.4), on=s3d.Frame((0.0, +0.013, -0.075))),
        s3d.at(s3d.superellipse(0.018, 0.030, n=2.4), on=s3d.Frame((0.0, +0.014, -0.082))),
    )

    # Chunky brass bolster collar + S-curved crossguard (straight off concept plate #1!)
    bolster = s3d.extrude(
        "bowie_bolster",
        s3d.superellipse(0.023, 0.033, n=2.4),
        h=0.019,
        on=s3d.Frame((0.0, 0.0, 0.049)),
    )
    guard_bar = s3d.loft(
        "bowie_guard",
        s3d.at(s3d.rect(0.013, 0.008, r=0.002), on=s3d.Frame((0.0, +0.034, 0.068), normal=(0, 1, 0), up=(0, 0, 1))),
        s3d.at(s3d.rect(0.022, 0.012, r=0.003), on=s3d.Frame((0.0, +0.016, 0.068), normal=(0, 1, 0), up=(0, 0, 1))),
        s3d.at(s3d.rect(0.024, 0.014, r=0.003), on=s3d.Frame((0.0,  0.000, 0.068), normal=(0, 1, 0), up=(0, 0, 1))),
        s3d.at(s3d.rect(0.020, 0.011, r=0.003), on=s3d.Frame((0.0, -0.024, 0.068), normal=(0, 1, 0), up=(0, 0, 1))),
        s3d.at(s3d.rect(0.011, 0.007, r=0.002), on=s3d.Frame((0.0, -0.044, 0.068), normal=(0, 1, 0), up=(0, 0, 1))),
    )
    # Classic little upturned brass finial at spine side (+Y)
    guard_curl = s3d.wire(
        "bowie_guard_curl",
        [(0.0, +0.032, 0.068), (0.0, +0.042, 0.068), (0.0, +0.044, 0.077)],
        d=0.0075,
        fillet=0.004,
    )

    # 2. Unmistakable broad forged clip-point Bowie blade (z = +0.072 -> +0.305)
    #    - Spine (+Y): straight from z = 0.072 to 0.210, then concave clip-point drop to tip at y = -0.006!
    #    - Edge (-Y): choil notch -> straight broad belly -> sweeping curve up to clip tip!
    def bowie_y_spine(z: float) -> float:
        if z <= 0.212:
            return +0.018
        u = (z - 0.212) / (0.305 - 0.212)
        # Concave clip-point curve sweeping forward toward -Y
        return +0.018 - 0.026 * (u ** 0.78)

    def bowie_y_edge(z: float) -> float:
        if z < 0.092:
            return -0.018  # ricasso step
        if z <= 0.220:
            t = (z - 0.092) / (0.220 - 0.092)
            return -0.027 - 0.003 * math.sin(math.pi * t)  # broad chopping belly
        u = (z - 0.220) / (0.305 - 0.220)
        return -0.027 + 0.019 * (u ** 1.65)

    def bowie_thick(z: float) -> float:
        t = max(0.0, (z - 0.072) / (0.305 - 0.072))
        return 0.0072 * (1.0 - 0.65 * t)

    # Forged upper blade flats + thick spine (+Y half)
    flat_zs = [0.072, 0.090, 0.094, 0.140, 0.185, 0.212, 0.245, 0.278, 0.305]
    blade_secs = []
    for z in flat_zs:
        ys = bowie_y_spine(z)
        ye = bowie_y_edge(z)
        th = bowie_thick(z)
        y_mid = (ys + ye) * 0.5
        # Sabre-ground Bowie cross-section: flat thick spine -> beveled shoulder -> razor edge!
        y_sh = ys - (ys - ye) * 0.44
        hx = max(0.0005, th * 0.5)
        hx_spine = max(0.0003, hx * (0.30 if z > 0.218 else 0.92))  # false edge sharpens on clip!
        pts = [
            ( 0.0,       ye - y_mid),
            (+hx,        y_sh - y_mid),
            (+hx_spine,  ys - y_mid),
            (-hx_spine,  ys - y_mid),
            (-hx,        y_sh - y_mid),
        ]
        blade_secs.append(s3d.at(s3d.poly(pts), on=s3d.Frame((0.0, y_mid, z))))
    blade = s3d.loft("bowie_blade", *blade_secs)

    parts = [
        (grip, "oiled_hickory"),
        *pins,
        (pommel_cap, "aged_brass"),
        (bolster, "aged_brass"),
        (guard_bar, "aged_brass"),
        (guard_curl, "aged_brass"),
        (blade, "forged_iron"),
    ]
    return parts, 0.009


# ---------------------------------------------------------------------------
# 4. Early 19th-Century Maritime Sailor's Dirk (0.36 m overall, palm at z = 0)
#    Modeled from 02_knives_dirks-s102.png (#2): sleek symmetrical diamond-section
#    double-edged dagger blade, ornate aged-brass guard + collar, dark stitched
#    leather grip with strap band and flared leather butt cuff.
# ---------------------------------------------------------------------------
def make_sailors_dirk() -> Tuple[List[Tuple[bpy.types.Object, str]], float]:
    s3d.empty_scene()
    s3d.units("m")
    s3d.facets(14)

    # 1. Dark leather-wrapped cylindrical dirk grip + raised strap band + flared butt cuff
    grip_stations = [
        (-0.072, 0.028, 0.032),  # flared leather butt cuff
        (-0.052, 0.027, 0.031),
        (-0.048, 0.023, 0.026),  # cuff step
        ( 0.000, 0.023, 0.026),  # palm grip center
        (+0.046, 0.021, 0.024),
    ]
    grip = s3d.loft(
        "dirk_grip_leather",
        *[s3d.at(s3d.ellipse(wx, dy), on=s3d.Frame((0.0, 0.0, z))) for z, wx, dy in grip_stations],
    )
    # Raised stitched leather strap ring mid-upper grip
    strap_band = s3d.extrude(
        "dirk_strap_band",
        s3d.ellipse(0.0255, 0.0285),
        h=0.0075,
        on=s3d.Frame((0.0, 0.0, +0.012)),
    )
    cuff_rim = s3d.extrude(
        "dirk_cuff_rim",
        s3d.ellipse(0.0295, 0.0335),
        h=0.008,
        on=s3d.Frame((0.0, 0.0, -0.056)),
    )

    # 2. Ornate aged-brass collar ferrule + double-quillon maritime crossguard
    collar = s3d.loft(
        "dirk_brass_collar",
        s3d.at(s3d.ellipse(0.022, 0.025), on=s3d.Frame((0.0, 0.0, 0.044))),
        s3d.at(s3d.ellipse(0.025, 0.029), on=s3d.Frame((0.0, 0.0, 0.052))),
        s3d.at(s3d.ellipse(0.023, 0.027), on=s3d.Frame((0.0, 0.0, 0.060))),
    )
    guard = s3d.loft(
        "dirk_brass_guard",
        s3d.at(s3d.ellipse(0.008, 0.009), on=s3d.Frame((0.0, +0.042, 0.064), normal=(0, 1, 0), up=(0, 0, 1))),
        s3d.at(s3d.ellipse(0.016, 0.012), on=s3d.Frame((0.0, +0.018, 0.064), normal=(0, 1, 0), up=(0, 0, 1))),
        s3d.at(s3d.ellipse(0.024, 0.014), on=s3d.Frame((0.0,  0.000, 0.064), normal=(0, 1, 0), up=(0, 0, 1))),
        s3d.at(s3d.ellipse(0.016, 0.012), on=s3d.Frame((0.0, -0.018, 0.064), normal=(0, 1, 0), up=(0, 0, 1))),
        s3d.at(s3d.ellipse(0.008, 0.009), on=s3d.Frame((0.0, -0.042, 0.064), normal=(0, 1, 0), up=(0, 0, 1))),
    )
    quillon_a = s3d.at(s3d.sphere("dirk_quillon_a", 0.010), on=s3d.Frame((0.0, +0.044, 0.064)))
    quillon_b = s3d.at(s3d.sphere("dirk_quillon_b", 0.010), on=s3d.Frame((0.0, -0.044, 0.064)))

    # 3. Symmetrical diamond-section double-edged dirk blade (z = +0.068 -> +0.295)
    #    Sharp central ridge along X, crisp straight taper to needle point!
    blade_zs = [0.068, 0.095, 0.145, 0.200, 0.245, 0.275, 0.295]
    blade_secs = []
    for z in blade_zs:
        t = (z - 0.068) / (0.295 - 0.068)
        half_w = 0.0135 * max(0.04, 1.0 - (t ** 1.15))
        half_th = 0.0046 * max(0.06, 1.0 - (t ** 1.10))
        pts = [
            ( 0.0,      -half_w),
            (+half_th,   0.0),
            ( 0.0,      +half_w),
            (-half_th,   0.0),
        ]
        blade_secs.append(s3d.at(s3d.poly(pts), on=s3d.Frame((0.0, 0.0, z))))
    blade = s3d.loft("dirk_blade", *blade_secs)

    parts = [
        (grip, "ribbed_leather"),
        (strap_band, "ribbed_leather"),
        (cuff_rim, "ribbed_leather"),
        (collar, "aged_brass"),
        (guard, "aged_brass"),
        (quillon_a, "aged_brass"),
        (quillon_b, "aged_brass"),
        (blade, "honed_steel"),
    ]
    return parts, 0.008


BUILDERS = {
    "naval_cutlass_1841": make_naval_cutlass_1841,
    "officer_spadroon": make_officer_spadroon,
    "bowie_knife": make_bowie_knife,
    "sailors_dirk": make_sailors_dirk,
}


def main() -> int:
    OUT_DIR.mkdir(parents=True, exist_ok=True)
    TEX_DIR.mkdir(parents=True, exist_ok=True)
    PROOF_DIR.mkdir(parents=True, exist_ok=True)

    argv = sys.argv[sys.argv.index("--") + 1 :] if "--" in sys.argv else []
    selected = argv if argv else list(BUILDERS.keys())

    for name in selected:
        if name not in BUILDERS:
            print(f"Unknown prop: {name} (choices: {list(BUILDERS.keys())})", file=sys.stderr)
            return 2
        parts, contact_r = BUILDERS[name]()
        mats = wm.ensure_material_library(TEX_DIR)
        bpy.context.view_layer.update()
        for obj, mat_name in parts:
            wm.apply_box_uvs_and_material(obj, mat_name, mats)
            wm.set_flat_or_auto_shading(obj, angle_deg=38.0)
        wm.bake_contact_ao_vertex_colors(parts, contact_radius=contact_r, min_shade=0.45)

        out_glb = OUT_DIR / f"{name}.glb"
        verts, tris = wm.export_assembled_glb(name, parts, out_glb)
        print(f"[BUILT] {name}.glb -> {verts} verts, {tris} tris, {out_glb.stat().st_size / 1024.0:.1f} KB")
        proof_png = PROOF_DIR / f"{name}_proof.png"
        wm.render_turntable_proof(parts, proof_png, title=name)
        print(f"[PROOF] {proof_png}")

    return 0


if __name__ == "__main__":
    raise SystemExit(main())
