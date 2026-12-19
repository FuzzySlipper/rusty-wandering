#!/usr/bin/env python3
"""Build Wandering Years' Batch 13 19th-Century Fieldcraft, Camp & Traveller Utilities
using sand3d 1.7.0 in the canonical held frame:
  origin = palm grip center (0, 0, 0)
  Blender +Z -> glTF +Y = top / spout / crown
  Blender -Y -> glTF +Z = front / open dial / buckle face (faces camera in left hand!)
  Blender +X -> glTF +X = right

Batch 13 Lineup (5 static off-hand fieldcraft & traveller GLBs):
  1. tin_canteen.glb   - 1840s Wool-Covered Tin Drum Canteen (~0.19 m)
                         (flattened circular pewter-tin drum with coarse stitched wool cover, rolled
                          soldered tin edge rim, vertical spout neck + cork stopper + brass tether chain,
                          and twin riveted iron shoulder-sling loops)
  2. tinderbox.glb     - 1830s Brass & Iron Pocket Tinderbox (~0.12 m oval, open lid facing -Y)
                         (compact hammered tarnished-brass oval box with hinged lid propped open ~68 deg,
                          charred linen tinder bed, forged-iron scrolled C-shaped firesteel striker & flint)
  3. pocket_watch.glb  - 1840s Open-Lid Brass Hunter Pocket Watch (~0.11 m, dial facing -Y)
                         (antique tarnished-brass case, hinged hunter cover flipped open to the left,
                          aged cream porcelain dial with sculpted blued-steel spade hands, fluted crown & bow)
  4. map_case.glb      - 1840s Leather Surveyor's Map & Dispatch Case (~0.25 m tube)
                         (cylindrical waxed chestnut saddle-leather dispatch tube with stitched end caps,
                          central belt cinch strap & tarnished-brass roller buckle, and twin side brass D-rings)
  5. fishing_creel.glb - 1840s Woven Willow Wicker Fishing Creel (~0.21 m wide)
                         (curved D-shaped hand-woven willow wicker angler's basket with horizontal weave ribs,
                          dark leather rim binding, hinged lid with recessed rectangular fish-slot opening,
                          and front leather tongue-and-brass-buckle clasp)
"""

from __future__ import annotations

import math
import sys
from pathlib import Path
from typing import List, Tuple

import bpy
import sand3d as s3d

THIS_DIR = Path(__file__).resolve().parent
if str(THIS_DIR) not in sys.path:
    sys.path.insert(0, str(THIS_DIR))

from build_fieldcraft_batch6 import _ring_torus  # noqa: E402
from build_firearms_batch8 import _box_part  # noqa: E402


REPO_ROOT = THIS_DIR.parents[2]
OUT_DIR = REPO_ROOT / "authoring" / "assets" / "held" / "batch13-fieldcraft-utilities"
TEX_DIR = OUT_DIR / "textures"
PROOF_DIR = OUT_DIR / "proofs"


# ---------------------------------------------------------------------------
# 1. 1840s Wool-Covered Tin Drum Canteen (~0.195 m tall, palm grip at 0,0,0)
#    Reference: 16_fieldcraft_camp_travel.jpg top-left
#      - Circular flattened pewter-tin drum lying in X-Z plane (diameter 0.148 m, depth 0.056 m)
#      - Exposed soldered pewter-tin circular rim band + twin front/back domed wool cloth covers
#      - Vertical pewter-tin pouring spout neck (+Z) + tapered cork stopper + draped brass tether chain
#      - Twin riveted iron sling brackets & circular sling loops on upper-left & upper-right shoulders
# ---------------------------------------------------------------------------
def make_tin_canteen() -> Tuple[List[Tuple[bpy.types.Object, str]], float]:
    s3d.empty_scene()
    s3d.units("m")
    s3d.facets(24)

    # 1. Exposed soldered pewter-tin outer circular drum rim band (extruded along Y from -0.025 to +0.025)
    rim_band = s3d.loft(
        "canteen_tin_rim",
        s3d.at(s3d.circle(0.142), on=s3d.Frame((0.0, -0.026, 0.0), normal=(0, 1, 0), up=(0, 0, 1))),
        s3d.at(s3d.circle(0.150), on=s3d.Frame((0.0, -0.021, 0.0), normal=(0, 1, 0), up=(0, 0, 1))),
        s3d.at(s3d.circle(0.152), on=s3d.Frame((0.0,  0.000, 0.0), normal=(0, 1, 0), up=(0, 0, 1))),
        s3d.at(s3d.circle(0.150), on=s3d.Frame((0.0, +0.021, 0.0), normal=(0, 1, 0), up=(0, 0, 1))),
        s3d.at(s3d.circle(0.142), on=s3d.Frame((0.0, +0.026, 0.0), normal=(0, 1, 0), up=(0, 0, 1))),
    )
    # Central soldered pewter seam bead encircling the canteen perimeter
    rim_seam = _ring_torus("canteen_tin_seam", radius=0.076, wire_d=0.0055, center=(0.0, 0.0, 0.0), axis="y")

    # 2. Coarse stitched olive-drab wool cloth faces domed cleanly over front (-Y) and back (+Y)
    wool_cover = s3d.loft(
        "canteen_wool_cover",
        s3d.at(s3d.circle(0.068), on=s3d.Frame((0.0, -0.032, 0.0), normal=(0, 1, 0), up=(0, 0, 1))),
        s3d.at(s3d.circle(0.124), on=s3d.Frame((0.0, -0.028, 0.0), normal=(0, 1, 0), up=(0, 0, 1))),
        s3d.at(s3d.circle(0.140), on=s3d.Frame((0.0, -0.022, 0.0), normal=(0, 1, 0), up=(0, 0, 1))),
        s3d.at(s3d.circle(0.140), on=s3d.Frame((0.0, +0.022, 0.0), normal=(0, 1, 0), up=(0, 0, 1))),
        s3d.at(s3d.circle(0.124), on=s3d.Frame((0.0, +0.028, 0.0), normal=(0, 1, 0), up=(0, 0, 1))),
        s3d.at(s3d.circle(0.068), on=s3d.Frame((0.0, +0.032, 0.0), normal=(0, 1, 0), up=(0, 0, 1))),
    )

    # 3. Vertical soldered pewter-tin pouring spout neck (+0.070 -> +0.100) & tapered cork stopper (+0.096 -> +0.117)
    spout_neck = s3d.loft(
        "canteen_tin_spout",
        s3d.at(s3d.circle(0.032), on=s3d.Frame((0.0, 0.0, +0.070))),
        s3d.at(s3d.circle(0.026), on=s3d.Frame((0.0, 0.0, +0.080))),
        s3d.at(s3d.circle(0.025), on=s3d.Frame((0.0, 0.0, +0.095))),
        s3d.at(s3d.circle(0.030), on=s3d.Frame((0.0, 0.0, +0.099))),  # rolled spout lip!
        s3d.at(s3d.circle(0.025), on=s3d.Frame((0.0, 0.0, +0.102))),
    )
    cork = s3d.loft(
        "canteen_cork_stopper",
        s3d.at(s3d.circle(0.019), on=s3d.Frame((0.0, 0.0, +0.096))),
        s3d.at(s3d.circle(0.023), on=s3d.Frame((0.0, 0.0, +0.114))),
        s3d.at(s3d.circle(0.018), on=s3d.Frame((0.0, 0.0, +0.118))),
    )
    cork_pin = _ring_torus("canteen_cork_eye", radius=0.006, wire_d=0.0030, center=(+0.008, 0.0, +0.118), axis="y")

    # 4. Twin riveted iron sling brackets & circular strap loops at ±52 deg from top (+Z)
    sling_parts: List[Tuple[bpy.types.Object, str]] = []
    for side_tag, sgn in (("l", -1.0), ("r", +1.0)):
        ang = math.radians(52.0)
        sx = sgn * 0.076 * math.sin(ang)
        sz = 0.076 * math.cos(ang)
        nx = sgn * math.sin(ang)
        nz = math.cos(ang)
        bracket = s3d.extrude(
            f"canteen_bracket_{side_tag}",
            s3d.rect(0.016, 0.022, r=0.003),
            h=0.010,
            on=s3d.Frame((sx - nx * 0.003, 0.0, sz - nz * 0.003), normal=(nx, 0.0, nz), up=(0.0, 1.0, 0.0)),
        )
        loop = _ring_torus(
            f"canteen_sling_loop_{side_tag}",
            radius=0.013,
            wire_d=0.0046,
            center=(sx + nx * 0.012, 0.0, sz + nz * 0.012),
            axis="y",
        )
        sling_parts.extend([(bracket, "forged_iron"), (loop, "forged_iron")])

    # 5. Draped brass tether chain swooping smoothly from cork top eye (+0.010, +0.117) down to right sling loop (+0.068, +0.056)
    chain_pts = [
        (+0.010, -0.008, +0.116, +0.62, -0.78),
        (+0.024, -0.014, +0.095, +0.58, -0.81),
        (+0.040, -0.016, +0.074, +0.74, -0.67),
        (+0.056, -0.012, +0.062, +0.94, -0.34),
        (+0.068, -0.003, +0.058, +0.98, +0.18),
    ]
    chain = s3d.loft(
        "canteen_tether_chain",
        *[
            s3d.at(s3d.circle(0.0056), on=s3d.Frame((x, y, z), normal=(tx, 0.0, tz), up=(0.0, 1.0, 0.0)))
            for x, y, z, tx, tz in chain_pts
        ],
    )

    parts = [
        (rim_band, "honed_steel"),
        (rim_seam, "honed_steel"),
        (wool_cover, "ribbed_leather"),
        (spout_neck, "honed_steel"),
        (cork, "oiled_hickory"),
        (cork_pin, "aged_brass"),
        *sling_parts,
        (chain, "aged_brass"),
    ]
    return parts, 0.007


# ---------------------------------------------------------------------------
# 2. 1830s Hammered Brass Pocket Tinderbox with Firesteel & Flint (~0.12 m oval)
#    Reference: 16_fieldcraft_camp_travel.jpg top-center
#      - Oval hammered tarnished-brass pocket box lying in X-Z plane so its open interior
#        faces straight toward -Y (glTF +Z, directly toward the viewer in left hand!)
#      - Hinged oval brass lid propped open ~66 deg upward around the top (+Z) hinge
#      - Charred dark linen tinder bed inside + forged-iron scrolled C-shaped firesteel
#        striker & chipped pale grey gunflint nestled cleanly inside the open box!
# ---------------------------------------------------------------------------
def make_tinderbox() -> Tuple[List[Tuple[bpy.types.Object, str]], float]:
    s3d.empty_scene()
    s3d.units("m")
    s3d.facets(20)

    # 1. Oval tarnished-brass lower box shell (X=0.114 wide, Z=0.074 tall, Y=+0.020 back -> -0.016 open rim!)
    #    Built as solid back floor + hollow perimeter wall so the interior is genuinely recessed!
    box_back = s3d.loft(
        "tinder_brass_back",
        s3d.at(s3d.superellipse(0.106, 0.068, n=2.3), on=s3d.Frame((0.0, +0.020, 0.0), normal=(0, 1, 0), up=(0, 0, 1))),
        s3d.at(s3d.superellipse(0.114, 0.074, n=2.4), on=s3d.Frame((0.0, +0.014, 0.0), normal=(0, 1, 0), up=(0, 0, 1))),
        s3d.at(s3d.superellipse(0.114, 0.074, n=2.4), on=s3d.Frame((0.0, +0.006, 0.0), normal=(0, 1, 0), up=(0, 0, 1))),
    )
    # Perimeter brass wall built as a closed oval loop swept from y=+0.006 to y=-0.016!
    wall_rings = []
    n_seg = 24
    rx_o, rz_o = 0.057, 0.037
    rx_i, rz_i = 0.051, 0.031
    bm_wall = bpy.data.meshes.new("tinder_brass_wall")
    import bmesh
    bm = bmesh.new()
    v_bo, v_fo, v_fi, v_bi = [], [], [], []
    for i in range(n_seg):
        a = (i / n_seg) * 2.0 * math.pi
        ca, sa = math.cos(a), math.sin(a)
        # Superellipse-ish oval (power 0.85 gives authentic squarish-oval pocket tinderbox!)
        sx = math.copysign(abs(ca) ** 0.86, ca)
        sz = math.copysign(abs(sa) ** 0.86, sa)
        v_bo.append(bm.verts.new((rx_o * sx, +0.012, rz_o * sz)))
        v_fo.append(bm.verts.new((rx_o * sx, -0.016, rz_o * sz)))
        v_fi.append(bm.verts.new((rx_i * sx, -0.016, rz_i * sz)))
        v_bi.append(bm.verts.new((rx_i * sx, +0.008, rz_i * sz)))
    for i in range(n_seg):
        j = (i + 1) % n_seg
        bm.faces.new((v_bo[i], v_bo[j], v_fo[j], v_fo[i]))  # outer brass side wall
        bm.faces.new((v_fo[i], v_fo[j], v_fi[j], v_fi[i]))  # crisp brass rim lip
        bm.faces.new((v_fi[i], v_fi[j], v_bi[j], v_bi[i]))  # inner brass cavity wall
    bmesh.ops.recalc_face_normals(bm, faces=bm.faces[:])
    bm.to_mesh(bm_wall)
    bm.free()
    box_wall = bpy.data.objects.new("tinder_brass_wall", bm_wall)
    bpy.context.collection.objects.link(box_wall)

    # Dark charred-linen tinder bed floor inside the recessed brass cavity
    tinder_bed = s3d.extrude(
        "tinder_char_bed",
        s3d.superellipse(0.098, 0.058, n=2.3),
        h=0.008,
        on=s3d.Frame((0.0, +0.008, 0.0), normal=(0, -1, 0), up=(0, 0, 1)),
    )

    # 2. Classic Forged-Iron C-Shaped Firesteel Striker with Scrolled Finials nestled inside!
    striker_pts = [
        # (x, z, tx, tz, w, th)
        (-0.014, -0.004, -0.82, -0.57, 0.0055, 0.0085),  # left curled scroll tip
        (-0.032, -0.011, -0.96, +0.28, 0.0065, 0.0095),
        (-0.041, +0.002, +0.18, +0.98, 0.0075, 0.0105),  # left bend
        (-0.026, +0.016, +0.96, +0.28, 0.0085, 0.0115),
        ( 0.000, +0.019, +1.00,  0.00, 0.0095, 0.0120),  # thick flat striking spine!
        (+0.026, +0.016, +0.96, -0.28, 0.0085, 0.0115),
        (+0.041, +0.002, -0.18, -0.98, 0.0075, 0.0105),  # right bend
        (+0.032, -0.011, -0.96, -0.28, 0.0065, 0.0095),
        (+0.014, -0.004, -0.82, +0.57, 0.0055, 0.0085),  # right curled scroll tip
    ]
    firesteel = s3d.loft(
        "tinder_iron_firesteel",
        *[
            s3d.at(s3d.rect(w, th, r=0.0012), on=s3d.Frame((x, -0.006, z), normal=(tx, 0.0, tz), up=(0.0, 1.0, 0.0)))
            for x, z, tx, tz, w, th in striker_pts
        ],
    )

    # Chipped pale-grey faceted gunflint nestled cleanly inside the C-striker mouth!
    flint = s3d.loft(
        "tinder_grey_flint",
        s3d.at(s3d.superellipse(0.036, 0.017, n=1.6), on=s3d.Frame((0.0, -0.001, -0.012), normal=(0, -1, 0), up=(0, 0, 1))),
        s3d.at(s3d.superellipse(0.032, 0.015, n=1.4), on=s3d.Frame((+0.002, -0.007, -0.012), normal=(0, -1, 0), up=(0, 0, 1))),
        s3d.at(s3d.superellipse(0.018, 0.009, n=1.2), on=s3d.Frame((-0.002, -0.012, -0.011), normal=(0, -1, 0), up=(0, 0, 1))),
    )

    # 3. Top Brass Hinge Barrel (+Z = +0.038), Front Latch Stud (-Z = -0.038), & Hinged Oval Lid Propped Open ~68 deg!
    hinge = s3d.extrude("tinder_brass_hinge", s3d.circle(0.0075), h=0.038, on=s3d.Frame((-0.019, -0.015, +0.038), normal=(1, 0, 0), up=(0, 0, 1)))
    catch_nib = _box_part("tinder_catch_nib", center=(0.0, -0.004, -0.040), size=(0.012, 0.008, 0.005))

    # Open lid hinges EXACTLY on (0, -0.015, +0.038) and swings open 115 deg forward (-Y) and up (+Z)!
    # Direction from hinge to far rim: u = (0, -sin(ang), -cos(ang)); outward lid normal: n = (0, -cos(ang), +sin(ang))
    lid_ang = math.radians(118.0)
    uy, uz = -math.sin(lid_ang), -math.cos(lid_ang)
    ny, nz = -math.cos(lid_ang), +math.sin(lid_ang)
    hy, hz = -0.015, +0.038
    lid_cy, lid_cz = hy + 0.037 * uy, hz + 0.037 * uz
    open_lid = s3d.loft(
        "tinder_brass_lid",
        s3d.at(s3d.superellipse(0.116, 0.076, n=2.4), on=s3d.Frame((0.0, lid_cy - ny * 0.002, lid_cz - nz * 0.002), normal=(0, ny, nz), up=(0, uy, uz))),
        s3d.at(s3d.superellipse(0.118, 0.078, n=2.4), on=s3d.Frame((0.0, lid_cy + ny * 0.006, lid_cz + nz * 0.006), normal=(0, ny, nz), up=(0, uy, uz))),
        s3d.at(s3d.superellipse(0.104, 0.066, n=2.3), on=s3d.Frame((0.0, lid_cy + ny * 0.012, lid_cz + nz * 0.012), normal=(0, ny, nz), up=(0, uy, uz))),
    )
    # Lid front latch lip seated snugly onto the far leading edge of the open lid!
    edge_y, edge_z = hy + 0.074 * uy, hz + 0.074 * uz
    lid_tab = _box_part("tinder_lid_tab", center=(0.0, edge_y - ny * 0.003, edge_z - nz * 0.005), size=(0.014, 0.007, 0.008))

    parts = [
        (box_back, "aged_brass"),
        (box_wall, "aged_brass"),
        (tinder_bed, "blackened_tin"),
        (firesteel, "forged_iron"),
        (flint, "ivory_dial"),
        (hinge, "aged_brass"),
        (catch_nib, "aged_brass"),
        (open_lid, "aged_brass"),
        (lid_tab, "aged_brass"),
    ]
    return parts, 0.007


# ---------------------------------------------------------------------------
# 3. 1840s Open-Lid Brass Hunter Pocket Watch (~0.11 m, dial facing -Y)
#    Reference: 16_fieldcraft_camp_travel.jpg top-right
#      - Round antique tarnished-brass pocket watch lying in X-Z plane (diameter 0.088 m)
#      - Crisp recessed cream porcelain dial facing -Y (glTF +Z, straight at viewer in left hand!)
#      - Sculpted 3D blued-steel spade hour & minute hands + central brass boss pin
#      - Fluted top winding stem, knurled crown & circular brass bow ring (+Z)
#      - Hinged domed engraved hunter cover flipped cleanly open ~105 deg to the upper-left (-X)!
# ---------------------------------------------------------------------------
def make_pocket_watch() -> Tuple[List[Tuple[bpy.types.Object, str]], float]:
    s3d.empty_scene()
    s3d.units("m")
    s3d.facets(24)

    # 1. Round stepped antique tarnished-brass watch case body (diameter 0.088 m, thickness 0.022 m)
    case_body = s3d.loft(
        "watch_brass_case",
        s3d.at(s3d.circle(0.068), on=s3d.Frame((0.0, +0.013, 0.0), normal=(0, 1, 0), up=(0, 0, 1))),
        s3d.at(s3d.circle(0.084), on=s3d.Frame((0.0, +0.009, 0.0), normal=(0, 1, 0), up=(0, 0, 1))),
        s3d.at(s3d.circle(0.090), on=s3d.Frame((0.0,  0.000, 0.0), normal=(0, 1, 0), up=(0, 0, 1))),
        s3d.at(s3d.circle(0.086), on=s3d.Frame((0.0, -0.009, 0.0), normal=(0, 1, 0), up=(0, 0, 1))),
    )
    # Raised outer brass crystal bezel rim encircling the porcelain dial (-Y)
    bezel = _ring_torus("watch_brass_bezel", radius=0.040, wire_d=0.0075, center=(0.0, -0.010, 0.0), axis="y")

    # 2. Recessed aged-cream porcelain watch dial (-Y face!) + sculpted 3D blued-steel spade hands!
    dial = s3d.extrude(
        "watch_porcelain_dial",
        s3d.circle(0.075),
        h=0.005,
        on=s3d.Frame((0.0, -0.007, 0.0), normal=(0, -1, 0), up=(0, 0, 1)),
    )
    center_pin = s3d.extrude("watch_center_pin", s3d.circle(0.0068), h=0.005, on=s3d.Frame((0.0, -0.010, 0.0), normal=(0, -1, 0), up=(0, 0, 1)))
    # Hour hand pointing toward ~10:15 (up-left) and minute hand pointing toward ~2:30 (right-up) — crisp sculptural relief!
    hand_hour = s3d.loft(
        "watch_hand_hour",
        s3d.at(s3d.rect(0.0040, 0.0022, r=0.0005), on=s3d.Frame((0.0, -0.013, 0.0), normal=(-0.50, 0.0, +0.866), up=(0, 1, 0))),
        s3d.at(s3d.rect(0.0058, 0.0022, r=0.0006), on=s3d.Frame((-0.008, -0.013, +0.014), normal=(-0.50, 0.0, +0.866), up=(0, 1, 0))),
        s3d.at(s3d.rect(0.0018, 0.0018, r=0.0004), on=s3d.Frame((-0.012, -0.013, +0.021), normal=(-0.50, 0.0, +0.866), up=(0, 1, 0))),
    )
    hand_min = s3d.loft(
        "watch_hand_minute",
        s3d.at(s3d.rect(0.0034, 0.0022, r=0.0005), on=s3d.Frame((0.0, -0.014, 0.0), normal=(+0.96, 0.0, +0.28), up=(0, 1, 0))),
        s3d.at(s3d.rect(0.0044, 0.0022, r=0.0005), on=s3d.Frame((+0.018, -0.014, +0.005), normal=(+0.96, 0.0, +0.28), up=(0, 1, 0))),
        s3d.at(s3d.rect(0.0014, 0.0018, r=0.0004), on=s3d.Frame((+0.030, -0.014, +0.009), normal=(+0.96, 0.0, +0.28), up=(0, 1, 0))),
    )

    # 3. Top Pendant Stem, Fluted Winding Crown & Circular Brass Bow Ring (+Z = +0.044 -> +0.076)
    stem = s3d.loft(
        "watch_pendant_stem",
        s3d.at(s3d.circle(0.014), on=s3d.Frame((0.0, 0.0, +0.042))),
        s3d.at(s3d.circle(0.011), on=s3d.Frame((0.0, 0.0, +0.052))),
        s3d.at(s3d.circle(0.018), on=s3d.Frame((0.0, 0.0, +0.056))),  # fluted onion crown!
        s3d.at(s3d.circle(0.018), on=s3d.Frame((0.0, 0.0, +0.062))),
        s3d.at(s3d.circle(0.010), on=s3d.Frame((0.0, 0.0, +0.065))),
    )
    bow_ring = _ring_torus("watch_bow_ring", radius=0.016, wire_d=0.0044, center=(0.0, 0.0, +0.064), axis="y")

    # 4. Left-Side Brass Hinge (-X) & Open Hinged Domed Hunter Cover Flipped Back ~110 deg to the Upper-Left!
    hinge_x, hinge_y, hinge_z = -0.043, -0.008, +0.012
    hinge_pin = s3d.extrude("watch_lid_hinge", s3d.circle(0.0068), h=0.016, on=s3d.Frame((hinge_x, hinge_y, hinge_z - 0.008)))
    # Open hunter lid swings out to -X and slightly forward (-Y) at 62 deg from dial plane (classic museum study angle!)
    ang = math.radians(52.0)
    lid_cx = hinge_x - 0.042 * math.cos(ang)
    lid_cy = hinge_y - 0.042 * math.sin(ang)
    lid_cz = hinge_z + 0.010
    # Lid face normal points toward (+sin, -cos) so inner engraved dish faces cleanly toward the dial/viewer!
    ln_x, ln_y = -math.sin(ang), +math.cos(ang)
    hunter_lid = s3d.loft(
        "watch_hunter_lid",
        s3d.at(s3d.circle(0.084), on=s3d.Frame((lid_cx, lid_cy, lid_cz), normal=(ln_x, ln_y, 0.0), up=(0.0, 0.0, 1.0))),
        s3d.at(s3d.circle(0.086), on=s3d.Frame((lid_cx + ln_x * 0.004, lid_cy + ln_y * 0.004, lid_cz), normal=(ln_x, ln_y, 0.0), up=(0.0, 0.0, 1.0))),
        s3d.at(s3d.circle(0.068), on=s3d.Frame((lid_cx + ln_x * 0.010, lid_cy + ln_y * 0.010, lid_cz), normal=(ln_x, ln_y, 0.0), up=(0.0, 0.0, 1.0))),
    )
    lid_lip = _ring_torus("watch_lid_lip", radius=0.040, wire_d=0.0048, center=(0.0, 0.0, 0.0), axis="y")
    # Position lid_lip cleanly onto the inner rim of hunter_lid
    lid_lip.location = (lid_cx - ln_x * 0.002, lid_cy - ln_y * 0.002, lid_cz)
    lid_lip.rotation_euler = (math.pi * 0.5, 0.0, math.atan2(-ln_x, ln_y))

    parts = [
        (case_body, "aged_brass"),
        (bezel, "aged_brass"),
        (dial, "ivory_dial"),
        (center_pin, "aged_brass"),
        (hand_hour, "forged_iron"),
        (hand_min, "forged_iron"),
        (stem, "aged_brass"),
        (bow_ring, "aged_brass"),
        (hinge_pin, "aged_brass"),
        (hunter_lid, "aged_brass"),
        (lid_lip, "aged_brass"),
    ]
    return parts, 0.006


# ---------------------------------------------------------------------------
# 4. 1840s Leather Surveyor's Map & Dispatch Case (~0.255 m cylindrical tube)
#    Reference: 16_fieldcraft_camp_travel.jpg bottom-left
#      - Cylindrical waxed chestnut saddle-leather dispatch tube (diameter 0.068 m, length 0.255 m)
#      - Snug stitched slip-over leather end caps at top (+Z) and bottom (-Z)
#      - Central wraparound leather cinch strap with tarnished-brass roller buckle & tongue (-Y front)
#      - Twin stitched side leather lug tabs holding tarnished-brass shoulder-sling D-rings (+X side!)
# ---------------------------------------------------------------------------
def make_map_case() -> Tuple[List[Tuple[bpy.types.Object, str]], float]:
    s3d.empty_scene()
    s3d.units("m")
    s3d.facets(20)

    # 1. Main cylindrical waxed chestnut saddle-leather body tube (z = -0.118 -> +0.118)
    tube = s3d.loft(
        "mapcase_leather_tube",
        s3d.at(s3d.circle(0.066), on=s3d.Frame((0.0, 0.0, -0.116))),
        s3d.at(s3d.circle(0.068), on=s3d.Frame((0.0, 0.0, -0.075))),
        s3d.at(s3d.circle(0.068), on=s3d.Frame((0.0, 0.0, +0.075))),
        s3d.at(s3d.circle(0.066), on=s3d.Frame((0.0, 0.0, +0.116))),
    )

    # 2. Snug stitched slip-over leather end-caps at top (+Z) and bottom (-Z)
    cap_top = s3d.loft(
        "mapcase_cap_top",
        s3d.at(s3d.circle(0.073), on=s3d.Frame((0.0, 0.0, +0.084))),
        s3d.at(s3d.circle(0.074), on=s3d.Frame((0.0, 0.0, +0.118))),
        s3d.at(s3d.circle(0.068), on=s3d.Frame((0.0, 0.0, +0.126))),
        s3d.at(s3d.circle(0.056), on=s3d.Frame((0.0, 0.0, +0.128))),
    )
    cap_bot = s3d.loft(
        "mapcase_cap_bot",
        s3d.at(s3d.circle(0.056), on=s3d.Frame((0.0, 0.0, -0.128))),
        s3d.at(s3d.circle(0.068), on=s3d.Frame((0.0, 0.0, -0.126))),
        s3d.at(s3d.circle(0.074), on=s3d.Frame((0.0, 0.0, -0.118))),
        s3d.at(s3d.circle(0.073), on=s3d.Frame((0.0, 0.0, -0.084))),
    )

    # 3. Central wraparound leather cinch belt strap + tarnished-brass roller buckle & tongue (-Y front!)
    cinch_band = s3d.loft(
        "mapcase_cinch_band",
        s3d.at(s3d.circle(0.073), on=s3d.Frame((0.0, 0.0, -0.015))),
        s3d.at(s3d.circle(0.074), on=s3d.Frame((0.0, 0.0,  0.000))),
        s3d.at(s3d.circle(0.073), on=s3d.Frame((0.0, 0.0, +0.015))),
    )
    # Brass roller buckle frame seated cleanly on front (-Y = -0.039)
    buckle_t = _box_part("mapcase_buckle_t", center=(0.0, -0.039, +0.009), size=(0.022, 0.007, 0.0045))
    buckle_b = _box_part("mapcase_buckle_b", center=(0.0, -0.039, -0.013), size=(0.022, 0.007, 0.0045))
    buckle_l = _box_part("mapcase_buckle_l", center=(-0.010, -0.039, -0.013), size=(0.0045, 0.007, 0.026))
    buckle_r = _box_part("mapcase_buckle_r", center=(+0.010, -0.039, -0.013), size=(0.0045, 0.007, 0.026))
    buckle_pin = _box_part("mapcase_buckle_pin", center=(0.0, -0.041, -0.012), size=(0.003, 0.003, 0.022))
    # Tapered leather cinch strap tongue & keeper below buckle
    strap_tongue = s3d.loft(
        "mapcase_strap_tongue",
        s3d.at(s3d.rect(0.015, 0.006, r=0.0015), on=s3d.Frame((0.0, -0.038, +0.004))),
        s3d.at(s3d.rect(0.015, 0.006, r=0.0015), on=s3d.Frame((0.0, -0.038, -0.034))),
        s3d.at(s3d.rect(0.009, 0.005, r=0.0015), on=s3d.Frame((0.0, -0.036, -0.048))),
    )
    strap_keeper = _box_part("mapcase_strap_keeper", center=(0.0, -0.038, -0.025), size=(0.022, 0.009, 0.008))

    # 4. Twin stitched side leather sling tabs & tarnished-brass D-rings along +X flank!
    sling_parts: List[Tuple[bpy.types.Object, str]] = []
    for tag, sz in (("top", +0.056), ("bot", -0.056)):
        tab = _box_part(f"mapcase_sling_tab_{tag}", center=(+0.036, 0.0, sz - 0.014), size=(0.010, 0.018, 0.028))
        ring = _ring_torus(f"mapcase_dring_{tag}", radius=0.012, wire_d=0.0046, center=(+0.046, 0.0, sz), axis="y")
        sling_parts.extend([(tab, "oiled_hickory"), (ring, "aged_brass")])

    parts = [
        (tube, "oiled_hickory"),
        (cap_top, "oiled_hickory"),
        (cap_bot, "oiled_hickory"),
        (cinch_band, "oiled_hickory"),
        (buckle_t, "aged_brass"),
        (buckle_b, "aged_brass"),
        (buckle_l, "aged_brass"),
        (buckle_r, "aged_brass"),
        (buckle_pin, "aged_brass"),
        (strap_tongue, "oiled_hickory"),
        (strap_keeper, "oiled_hickory"),
        *sling_parts,
    ]
    return parts, 0.007


# ---------------------------------------------------------------------------
# 5. 1840s Woven Willow Wicker Fishing Creel Basket (~0.21 m wide, curved front -Y)
#    Reference: 16_fieldcraft_camp_travel.jpg bottom-right
#      - Curved D-shaped hand-woven golden-brown willow wicker angler's basket (flat back +Y,
#        bulging woven belly -Y, subtle horizontal wicker weave ribs!)
#      - Hinged woven wicker top lid with genuine dark recessed rectangular fish-slot opening
#      - Dark stitched saddle-leather rim binding collar & rear leather hinge straps
#      - Prominent front dark-leather tongue closure strap & tarnished-brass roller buckle (-Y)
# ---------------------------------------------------------------------------
def _d_profile(wx: float, dy_front: float, dy_back: float, n: int = 24) -> list:
    """Returns a closed 2D D-shaped polygon (flat back at +Y, curved belly at -Y) for classic fishing creels."""
    pts = []
    half_x = wx * 0.5
    # Back flat edge (+Y) with gently rounded corners, plus deep curved front belly (-Y)
    for i in range(n):
        a = (i / n) * 2.0 * math.pi
        ca, sa = math.cos(a), math.sin(a)
        x = half_x * math.copysign(abs(ca) ** 0.78, ca)
        if sa >= 0.0:
            # Flat/slightly curved back against angler's hip (+Y)
            y = dy_back * (sa ** 0.55)
        else:
            # Deep curved woven front belly (-Y)
            y = -dy_front * (abs(sa) ** 0.80)
        pts.append((x, y))
    return pts


def _loft_d_profile(name: str, stations: list) -> bpy.types.Object:
    """Lofts a closed capped solid through a sequence of (z, wx, dy_front, dy_back) D-shaped creel stations."""
    import bmesh
    n = 24
    mesh = bpy.data.meshes.new(name)
    bm = bmesh.new()
    rings = []
    for z, wx, df, db in stations:
        pts = _d_profile(wx, df, db, n=n)
        rings.append([bm.verts.new((px, py, z)) for px, py in pts])
    for r0, r1 in zip(rings, rings[1:]):
        for i in range(n):
            j = (i + 1) % n
            bm.faces.new((r0[i], r0[j], r1[j], r1[i]))
    bm.faces.new(list(reversed(rings[0])))
    bm.faces.new(rings[-1])
    bmesh.ops.recalc_face_normals(bm, faces=bm.faces[:])
    bm.to_mesh(mesh)
    bm.free()
    obj = bpy.data.objects.new(name, mesh)
    bpy.context.collection.objects.link(obj)
    return obj


def make_fishing_creel() -> Tuple[List[Tuple[bpy.types.Object, str]], float]:
    s3d.empty_scene()
    s3d.units("m")
    s3d.facets(16)

    # 1. Curved D-shaped woven willow wicker creel body (z = -0.070 -> +0.052)
    body_stations = [
        # (z, wx, dy_front, dy_back)
        (-0.070, 0.192, 0.056, 0.040),  # wide woven basket floor
        (-0.058, 0.208, 0.064, 0.044),  # full rounded lower belly
        (-0.024, 0.204, 0.062, 0.044),
        (+0.016, 0.194, 0.056, 0.042),  # gentle inward taper toward lid rim
        (+0.050, 0.184, 0.050, 0.040),  # lid seat rim!
    ]
    creel_body = _loft_d_profile("creel_wicker_body", body_stations)

    # Subtle sculpted horizontal willow-weave bands around the basket exterior for rich tactile silhouette
    weave_ribs: List[Tuple[bpy.types.Object, str]] = []
    for idx, (rz, wx, df, db) in enumerate([
        (-0.044, 0.210, 0.065, 0.045),
        (-0.016, 0.205, 0.063, 0.045),
        (+0.012, 0.198, 0.058, 0.043),
        (+0.036, 0.190, 0.053, 0.041),
    ]):
        rib = _loft_d_profile(
            f"creel_weave_rib_{idx}",
            [
                (rz - 0.004, wx - 0.002, df - 0.001, db - 0.001),
                (rz,         wx + 0.004, df + 0.0025, db + 0.002),
                (rz + 0.004, wx - 0.002, df - 0.001, db - 0.001),
            ],
        )
        weave_ribs.append((rib, "oiled_hickory"))

    # 2. Dark leather perimeter rim binding collar + woven wicker top lid + recessed dark rectangular fish-slot!
    leather_rim = _loft_d_profile(
        "creel_leather_rim",
        [
            (+0.046, 0.190, 0.054, 0.043),
            (+0.054, 0.194, 0.056, 0.045),
            (+0.062, 0.186, 0.052, 0.042),
        ],
    )
    wicker_lid = _loft_d_profile(
        "creel_wicker_lid",
        [
            (+0.056, 0.180, 0.048, 0.039),
            (+0.066, 0.174, 0.045, 0.037),
        ],
    )
    # Iconic dark recessed rectangular angler's fish-drop slot flush in the center of the wicker lid (+Z)
    fish_slot = _box_part("creel_fish_slot", center=(0.0, -0.004, +0.060), size=(0.066, 0.026, 0.0068))

    # 3. Dark Leather Rear Hinge Straps (+Y) & Front Leather Tongue-and-Brass-Buckle Clasp (-Y)!
    hinge_l = _box_part("creel_hinge_l", center=(-0.046, +0.042, +0.032), size=(0.018, 0.010, 0.034))
    hinge_r = _box_part("creel_hinge_r", center=(+0.046, +0.042, +0.032), size=(0.018, 0.010, 0.034))

    clasp_tab = s3d.loft(
        "creel_front_strap",
        s3d.at(s3d.rect(0.022, 0.008, r=0.002), on=s3d.Frame((0.0, -0.046, +0.064))),
        s3d.at(s3d.rect(0.024, 0.008, r=0.002), on=s3d.Frame((0.0, -0.058, +0.048))),
        s3d.at(s3d.rect(0.022, 0.008, r=0.002), on=s3d.Frame((0.0, -0.064, +0.004))),
        s3d.at(s3d.rect(0.016, 0.007, r=0.002), on=s3d.Frame((0.0, -0.065, -0.036))),
    )
    buckle_t = _box_part("creel_buckle_t", center=(0.0, -0.065, +0.018), size=(0.026, 0.008, 0.005))
    buckle_b = _box_part("creel_buckle_b", center=(0.0, -0.065, -0.006), size=(0.026, 0.008, 0.005))
    buckle_l = _box_part("creel_buckle_l", center=(-0.012, -0.065, -0.006), size=(0.005, 0.008, 0.029))
    buckle_r = _box_part("creel_buckle_r", center=(+0.012, -0.065, -0.006), size=(0.005, 0.008, 0.029))
    buckle_keeper = _box_part("creel_strap_keeper", center=(0.0, -0.065, -0.020), size=(0.026, 0.010, 0.009))

    parts = [
        (creel_body, "oiled_hickory"),
        *weave_ribs,
        (leather_rim, "ribbed_leather"),
        (wicker_lid, "oiled_hickory"),
        (fish_slot, "blackened_tin"),
        (hinge_l, "ribbed_leather"),
        (hinge_r, "ribbed_leather"),
        (clasp_tab, "ribbed_leather"),
        (buckle_t, "aged_brass"),
        (buckle_b, "aged_brass"),
        (buckle_l, "aged_brass"),
        (buckle_r, "aged_brass"),
        (buckle_keeper, "ribbed_leather"),
    ]
    return parts, 0.007


BUILDERS = {
    "tin_canteen": make_tin_canteen,
    "tinderbox": make_tinderbox,
    "pocket_watch": make_pocket_watch,
    "map_case": make_map_case,
    "fishing_creel": make_fishing_creel,
}
