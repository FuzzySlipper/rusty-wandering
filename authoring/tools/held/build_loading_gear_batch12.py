#!/usr/bin/env python3
"""Build Wandering Years' Batch 12 19th-Century Firearm Loading & Field Accessories
using sand3d 1.7.0 in the canonical held frame:
  origin = palm grip center (0, 0, 0)
  Blender +Z -> glTF +Y = top / spout / jaw forward-up
  Blender -Y -> glTF +Z = front / medallion / embossed face
  Blender +X -> glTF +X = right

Batch 12 Lineup (5 static off-hand & fieldcraft GLBs):
  1. powder_horn.glb    - Carved Frontier Cow-Horn Powder Horn (~0.25 m sweeping crescent)
                          (ivory-to-ebony curved cow horn, turned walnut base plug studded with brass dome
                           tacks, iron lanyard staple ring, carved banded horn spout neck & wooden stopper)
  2. powder_flask.glb   - 1840s Embossed Copper Percussion Powder Flask (~0.19 m teardrop)
                          (symmetrical hammered copper body with sculpted fluted scallop-shell relief on
                           both faces, brass collar, spring-lever brass measuring charger spout, shoulder rings)
  3. cap_pouch.glb      - 1850s Stitched Leather Percussion Cap Pouch (~0.135 m shield pouch)
                          (waxed chestnut bridle-leather shield body, sheepskin fleece throat lip, overlapping
                           scalloped flap with brass finial closure stud, rear belt loops & side brass D-rings)
  4. bullet_mold.glb    - 1840s Forged-Iron Scissor Bullet Mold (~0.21 m)
                          (twin turned oiled walnut handles with brass ferrules, forged-iron scissor arms &
                           brass hinge pivot, heavy rectangular iron casting jaw blocks, pivoted sprue cutter)
  5. cartridge_box.glb  - 1850s Leather Paper-Cartridge Box (~0.185 m wide military/field ammo box)
                          (structured blackened bridle-leather box with overhanging scalloped front flap,
                           plain domed oval tarnished-brass medallion plate, lower strap keeper & brass D-rings)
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
OUT_DIR = REPO_ROOT / "authoring" / "assets" / "held" / "batch12-loading-gear"
TEX_DIR = OUT_DIR / "textures"
PROOF_DIR = OUT_DIR / "proofs"


# ---------------------------------------------------------------------------
# 1. Carved Frontier Cow-Horn Powder Horn (~0.25 m sweeping arc, palm grip at 0,0,0)
#    Reference: 15_firearm_loading_accessories.jpg top-left
#      - Organic sweeping cow horn curving cleanly in the X-Z plane so its full crescent
#        reads dramatically from front (-Y), back (+Y), AND in the player's left hand!
#      - Wide turned walnut base plug studded with brass dome tacks + forged-iron staple loop
#      - Carved stepped charcoal-horn spout collar with raised rings + turned walnut stopper
# ---------------------------------------------------------------------------
def make_powder_horn() -> Tuple[List[Tuple[bpy.types.Object, str]], float]:
    s3d.empty_scene()
    s3d.units("m")
    s3d.facets(18)

    # Horn centerline sweeps smoothly in X-Z plane from wide base (-X, -Z) through palm grip (0,0,0) to spout (+X, +Z)
    # Parameterize a graceful J/crescent arc with 11 stations: (x, z, tx, tz, rad_x_inplane, rad_y_depth)
    horn_curve = [
        (-0.095, -0.068, +0.92, -0.38, 0.036, 0.032),  # wide base meeting walnut plug
        (-0.068, -0.072, +0.98, -0.18, 0.034, 0.030),
        (-0.036, -0.068, +0.98, +0.18, 0.031, 0.028),
        (-0.004, -0.052, +0.86, +0.50, 0.028, 0.025),
        (+0.024, -0.026, +0.72, +0.70, 0.024, 0.022),  # mid-horn palm grip waist
        (+0.048, +0.006, +0.58, +0.81, 0.020, 0.019),
        (+0.068, +0.042, +0.48, +0.88, 0.016, 0.015),  # meets carved banded throat
    ]
    # Shift so palm grip sits right around (0, 0, 0)
    ox, oz = +0.010, -0.016

    horn_body = s3d.loft(
        "horn_ivory_body",
        *[
            s3d.at(
                s3d.ellipse(rx * 2.0, ry * 2.0),
                on=s3d.Frame((x - ox, 0.0, z - oz), normal=(tx, 0.0, tz), up=(0.0, 1.0, 0.0)),
            )
            for x, z, tx, tz, rx, ry in horn_curve
        ],
    )

    # Carved dark charcoal-horn spout neck with two crisp turned collar beads!
    spout_curve = [
        (+0.066, +0.038, +0.49, +0.87, 0.0170, 0.0160),  # rear carved band ring
        (+0.072, +0.049, +0.46, +0.89, 0.0195, 0.0185),  # raised carved bead 1
        (+0.077, +0.059, +0.44, +0.90, 0.0148, 0.0142),  # recessed flute
        (+0.083, +0.072, +0.42, +0.91, 0.0165, 0.0160),  # raised carved bead 2
        (+0.092, +0.092, +0.38, +0.92, 0.0124, 0.0120),  # tapered spout neck
        (+0.098, +0.106, +0.36, +0.93, 0.0138, 0.0134),  # flared spout lip
    ]
    horn_spout = s3d.loft(
        "horn_dark_spout",
        *[
            s3d.at(
                s3d.ellipse(rx * 2.0, ry * 2.0),
                on=s3d.Frame((x - ox, 0.0, z - oz), normal=(tx, 0.0, tz), up=(0.0, 1.0, 0.0)),
            )
            for x, z, tx, tz, rx, ry in spout_curve
        ],
    )

    # Turned walnut spout stopper plug & rounded finial knob!
    stopper_curve = [
        (+0.096, +0.102, +0.36, +0.93, 0.0085),
        (+0.103, +0.118, +0.36, +0.93, 0.0095),
        (+0.108, +0.128, +0.36, +0.93, 0.0145),  # turned wooden stopper knob!
        (+0.113, +0.139, +0.36, +0.93, 0.0115),
        (+0.116, +0.145, +0.36, +0.93, 0.0045),
    ]
    stopper = s3d.loft(
        "horn_wood_stopper",
        *[
            s3d.at(
                s3d.circle(r * 2.0),
                on=s3d.Frame((x - ox, 0.0, z - oz), normal=(tx, 0.0, tz), up=(0.0, 1.0, 0.0)),
            )
            for x, z, tx, tz, r in stopper_curve
        ],
    )

    # Turned dark walnut domed base plug seated cleanly into the wide horn mouth (-0.095, -0.068)
    bx, bz = -0.095 - ox, -0.068 - oz
    bnx, bnz = -0.92, +0.38  # outward base normal
    base_plug = s3d.loft(
        "horn_walnut_base",
        s3d.at(s3d.ellipse(0.072, 0.064), on=s3d.Frame((bx - bnx * 0.004, 0.0, bz - bnz * 0.004), normal=(bnx, 0.0, bnz), up=(0.0, 1.0, 0.0))),
        s3d.at(s3d.ellipse(0.075, 0.067), on=s3d.Frame((bx + bnx * 0.006, 0.0, bz + bnz * 0.006), normal=(bnx, 0.0, bnz), up=(0.0, 1.0, 0.0))),
        s3d.at(s3d.ellipse(0.066, 0.059), on=s3d.Frame((bx + bnx * 0.016, 0.0, bz + bnz * 0.016), normal=(bnx, 0.0, bnz), up=(0.0, 1.0, 0.0))),
        s3d.at(s3d.ellipse(0.036, 0.032), on=s3d.Frame((bx + bnx * 0.023, 0.0, bz + bnz * 0.023), normal=(bnx, 0.0, bnz), up=(0.0, 1.0, 0.0))),
    )

    # Ring of 10 tiny brass dome tacks pinning the horn rim to the walnut base plug!
    tacks: List[Tuple[bpy.types.Object, str]] = []
    # Base tangent perpendicular to (bnx, 0, bnz) in XZ plane is (-bnz, 0, bnx)
    utx, utz = -bnz, bnx
    for idx in range(10):
        ang = idx * (2.0 * math.pi / 10.0)
        ca, sa = math.cos(ang), math.sin(ang)
        tx_p = bx - bnx * 0.005 + utx * (0.0355 * ca)
        ty_p = 0.0315 * sa
        tz_p = bz - bnz * 0.005 + utz * (0.0355 * ca)
        nx_p, ny_p, nz_p = utx * ca, sa, utz * ca
        tk = s3d.extrude(
            f"horn_brass_tack_{idx}",
            s3d.circle(0.0060),
            h=0.0045,
            on=s3d.Frame((tx_p, ty_p, tz_p), normal=(nx_p, ny_p, nz_p), up=(bnx, 0.0, bnz)),
        )
        tacks.append((tk, "aged_brass"))

    # Forged-iron lanyard staple post & ring centered in the walnut base plug!
    staple_post = s3d.extrude(
        "horn_iron_staple",
        s3d.circle(0.0085),
        h=0.016,
        on=s3d.Frame((bx + bnx * 0.016, 0.0, bz + bnz * 0.016), normal=(bnx, 0.0, bnz), up=(0.0, 1.0, 0.0)),
    )
    lanyard_ring = _ring_torus(
        "horn_lanyard_ring",
        radius=0.015,
        wire_d=0.0056,
        center=(bx + bnx * 0.036, 0.0, bz + bnz * 0.036),
        axis="y",
    )

    parts = [
        (horn_body, "ivory_dial"),
        (horn_spout, "forged_iron"),
        (stopper, "oiled_hickory"),
        (base_plug, "oiled_hickory"),
        *tacks,
        (staple_post, "forged_iron"),
        (lanyard_ring, "forged_iron"),
    ]
    return parts, 0.007


# ---------------------------------------------------------------------------
# 2. 1840s Embossed Copper Percussion Powder Flask (~0.195 m tall, grip at 0,0,0)
#    Reference: 15_firearm_loading_accessories.jpg top-center
#      - Symmetrical flattened pear/teardrop hammered-copper body (wide in X, flat in Y)
#      - Sculpted raised embossed fluted scallop-shell ribs on front (-Y) and back (+Y)
#      - Stepped tarnished-brass top collar, vertical cylindrical measuring charger spout,
#        and iconic spring-lever thumb-actuated brass cutoff lever!
#      - Twin small brass shoulder suspension rings at (-X, +X)
# ---------------------------------------------------------------------------
def make_powder_flask() -> Tuple[List[Tuple[bpy.types.Object, str]], float]:
    s3d.empty_scene()
    s3d.units("m")
    s3d.facets(20)

    # 1. Teardrop hammered copper flask body (z = -0.072 -> +0.062)
    body_stations = [
        (-0.072, 0.034, 0.020),  # rounded teardrop base
        (-0.064, 0.066, 0.034),
        (-0.044, 0.088, 0.044),  # full lower belly
        (-0.018, 0.090, 0.045),  # widest pear swell
        (+0.008, 0.078, 0.041),  # palm grip waist
        (+0.034, 0.058, 0.034),  # tapered copper neck
        (+0.056, 0.046, 0.030),  # brass collar seat
    ]
    flask_body = s3d.loft(
        "pflask_copper_body",
        *[s3d.at(s3d.ellipse(wx, dy), on=s3d.Frame((0.0, 0.0, z))) for z, wx, dy in body_stations],
    )
    # Raised copper perimeter edge seam welt running cleanly around the flask rim
    seam_rim = s3d.loft(
        "pflask_seam_rim",
        *[s3d.at(s3d.ellipse(wx + 0.004, 0.007), on=s3d.Frame((0.0, 0.0, z))) for z, wx, _dy in body_stations],
    )

    # Sculpted embossed scallop-shell flutes radiating upward on BOTH front (-Y) and back (+Y) faces!
    flute_parts: List[Tuple[bpy.types.Object, str]] = []
    for side_tag, sgn in (("f", -1.0), ("b", +1.0)):
        # Small scallop base hub at bottom center
        hub = s3d.extrude(
            f"pflask_shell_hub_{side_tag}",
            s3d.ellipse(0.024, 0.014),
            h=0.005,
            on=s3d.Frame((0.0, sgn * 0.020, -0.056), normal=(0, sgn, 0), up=(0, 0, 1)),
        )
        flute_parts.append((hub, "aged_copper"))
        # 5 fanning raised scallop ribs radiating from (-0.056) up to (-0.004)
        for idx, ang_deg in enumerate((-38.0, -19.0, 0.0, +19.0, +38.0)):
            ang = math.radians(ang_deg)
            length = 0.050 - abs(ang_deg) * 0.00028
            x0, z0 = 0.005 * math.sin(ang), -0.054
            x1, z1 = x0 + length * math.sin(ang), z0 + length * math.cos(ang)
            ym = sgn * (0.0225 - abs(ang_deg) * 0.00009)
            tx, tz = math.sin(ang), math.cos(ang)
            rib = s3d.loft(
                f"pflask_rib_{side_tag}_{idx}",
                s3d.at(s3d.ellipse(0.0075, 0.0065), on=s3d.Frame((x0, sgn * 0.0195, z0), normal=(tx, 0.0, tz), up=(0, 1, 0))),
                s3d.at(s3d.ellipse(0.0115, 0.0075), on=s3d.Frame(((x0 + x1) * 0.5, ym, (z0 + z1) * 0.5), normal=(tx, 0.0, tz), up=(0, 1, 0))),
                s3d.at(s3d.ellipse(0.0130, 0.0060), on=s3d.Frame((x1, sgn * 0.0210, z1), normal=(tx, 0.0, tz), up=(0, 1, 0))),
                s3d.at(s3d.ellipse(0.0060, 0.0035), on=s3d.Frame((x1 + tx * 0.005, sgn * 0.0190, z1 + tz * 0.005), normal=(tx, 0.0, tz), up=(0, 1, 0))),
            )
            flute_parts.append((rib, "aged_copper"))

    # 2. Stepped Tarnished-Brass Top Collar, Charger Spout & Thumb Spring-Lever! (z = +0.054 -> +0.122)
    top_collar = s3d.loft(
        "pflask_brass_collar",
        s3d.at(s3d.ellipse(0.049, 0.034), on=s3d.Frame((0.0, 0.0, +0.052))),
        s3d.at(s3d.ellipse(0.050, 0.035), on=s3d.Frame((0.0, 0.0, +0.068))),
        s3d.at(s3d.ellipse(0.054, 0.038), on=s3d.Frame((0.0, 0.0, +0.072))),
        s3d.at(s3d.ellipse(0.048, 0.034), on=s3d.Frame((0.0, 0.0, +0.077))),
    )
    spout_base = s3d.extrude("pflask_spout_base", s3d.circle(0.022), h=0.012, on=s3d.Frame((-0.004, 0.0, +0.074)))
    charger_spout = s3d.loft(
        "pflask_charger_spout",
        s3d.at(s3d.circle(0.0165), on=s3d.Frame((-0.004, 0.0, +0.082))),
        s3d.at(s3d.circle(0.0145), on=s3d.Frame((-0.004, 0.0, +0.112))),
        s3d.at(s3d.circle(0.0170), on=s3d.Frame((-0.004, 0.0, +0.116))),  # raised nozzle lip
        s3d.at(s3d.circle(0.0140), on=s3d.Frame((-0.004, 0.0, +0.123))),
    )
    spout_bore = s3d.extrude("pflask_spout_bore", s3d.circle(0.0085), h=0.004, on=s3d.Frame((-0.004, 0.0, +0.120)))
    # Iconic side brass cutoff spring-lever (+X side of top deck!)
    lever_post = s3d.extrude("pflask_lever_post", s3d.circle(0.0095), h=0.016, on=s3d.Frame((+0.012, 0.0, +0.073)))
    lever_bar = _box_part("pflask_lever_bar", center=(+0.014, 0.0, +0.083), size=(0.036, 0.0065, 0.0055))
    lever_thumb = s3d.loft(
        "pflask_lever_thumb",
        s3d.at(s3d.rect(0.008, 0.006, r=0.0015), on=s3d.Frame((+0.028, 0.0, +0.083))),
        s3d.at(s3d.rect(0.013, 0.009, r=0.0025), on=s3d.Frame((+0.034, 0.0, +0.090))),
    )

    # 3. Twin Shoulder Brass Lanyard Rings (-X & +X)
    ring_l = _ring_torus("pflask_ring_l", radius=0.011, wire_d=0.0044, center=(-0.035, 0.0, +0.026), axis="y")
    ring_r = _ring_torus("pflask_ring_r", radius=0.011, wire_d=0.0044, center=(+0.035, 0.0, +0.026), axis="y")
    lug_l = _box_part("pflask_lug_l", center=(-0.027, 0.0, +0.032), size=(0.010, 0.009, 0.010))
    lug_r = _box_part("pflask_lug_r", center=(+0.027, 0.0, +0.032), size=(0.010, 0.009, 0.010))

    parts = [
        (flask_body, "aged_copper"),
        (seam_rim, "aged_copper"),
        *flute_parts,
        (top_collar, "aged_brass"),
        (spout_base, "aged_brass"),
        (charger_spout, "aged_brass"),
        (spout_bore, "blackened_tin"),
        (lever_post, "aged_brass"),
        (lever_bar, "aged_brass"),
        (lever_thumb, "aged_brass"),
        (ring_l, "aged_brass"),
        (ring_r, "aged_brass"),
        (lug_l, "aged_brass"),
        (lug_r, "aged_brass"),
    ]
    return parts, 0.007


# ---------------------------------------------------------------------------
# 3. 1850s Stitched Leather Percussion Cap Pouch (~0.135 m tall, grip at 0,0,0)
#    Reference: 15_firearm_loading_accessories.jpg top-right
#      - Shield-shaped waxed chestnut bridle-leather belt pouch (pointed bottom peak)
#      - Cream sheepskin fleece lining peeking neatly beneath the front flap lip!
#      - Overlapping scalloped front flap curving over the top (+Z) with central button tab
#      - Tarnished-brass closure finial stud + rear belt loops + twin side brass D-rings
# ---------------------------------------------------------------------------
def make_cap_pouch() -> Tuple[List[Tuple[bpy.types.Object, str]], float]:
    s3d.empty_scene()
    s3d.units("m")
    s3d.facets(16)

    # 1. Shield-shaped waxed chestnut leather body (z = -0.068 -> +0.062)
    body_stations = [
        (-0.068, 0.026, 0.026, 2.0),  # shield bottom peak!
        (-0.056, 0.072, 0.042, 2.4),
        (-0.032, 0.106, 0.050, 2.8),
        ( 0.000, 0.114, 0.052, 3.0),  # broad central body
        (+0.038, 0.114, 0.050, 3.0),
        (+0.060, 0.108, 0.044, 2.8),  # rounded top shoulder
    ]
    pouch_body = s3d.loft(
        "cappouch_leather_body",
        *[s3d.at(s3d.superellipse(wx, dy, n=sn), on=s3d.Frame((0.0, 0.0, z))) for z, wx, dy, sn in body_stations],
    )

    # Fluffy cream sheepskin fleece lining peeking cleanly right underneath the flap mouth (-Y)!
    fleece_lip = s3d.loft(
        "cappouch_fleece_lip",
        s3d.at(s3d.superellipse(0.112, 0.022, n=2.4), on=s3d.Frame((0.0, -0.021, +0.004))),
        s3d.at(s3d.superellipse(0.118, 0.024, n=2.4), on=s3d.Frame((0.0, -0.023, +0.016))),
        s3d.at(s3d.superellipse(0.114, 0.020, n=2.4), on=s3d.Frame((0.0, -0.020, +0.028))),
    )

    # Overlapping scalloped front leather flap wrapping over the top (+Z) and hanging over front (-Y)
    flap_frames = [
        # (y, z, ny, nz, wx, th)
        (+0.018, +0.056, -0.60, +0.80, 0.112, 0.008),  # back hinge root
        ( 0.000, +0.066, -0.96, +0.28, 0.116, 0.008),  # curved top crown
        (-0.025, +0.058, -0.68, -0.73, 0.118, 0.008),  # wraps smoothly over front top corner
        (-0.032, +0.032,  0.00, -1.00, 0.120, 0.008),  # front flap face
        (-0.032, +0.006,  0.00, -1.00, 0.116, 0.008),  # scalloped lower lip
        (-0.030, -0.010, +0.20, -0.98, 0.062, 0.007),  # tapered lower scallop point
    ]
    flap = s3d.loft(
        "cappouch_leather_flap",
        *[
            # With up=(1,0,0), rect's 1st dim (th) lies along normal x up (thickness), 2nd dim (wx) lies along +X (width)!
            s3d.at(s3d.rect(th, wx, r=0.0025), on=s3d.Frame((0.0, y, z), normal=(0.0, ny, nz), up=(1.0, 0.0, 0.0)))
            for y, z, ny, nz, wx, th in flap_frames
        ],
    )

    # Central stitched vertical closure tab tongue & gleaming tarnished-brass finial button stud!
    closure_tab = s3d.loft(
        "cappouch_closure_tab",
        s3d.at(s3d.rect(0.026, 0.007, r=0.002), on=s3d.Frame((0.0, -0.035, +0.022))),
        s3d.at(s3d.rect(0.032, 0.007, r=0.002), on=s3d.Frame((0.0, -0.035, -0.004))),
        s3d.at(s3d.rect(0.028, 0.007, r=0.002), on=s3d.Frame((0.0, -0.031, -0.034))),
        s3d.at(s3d.rect(0.018, 0.006, r=0.002), on=s3d.Frame((0.0, -0.028, -0.044))),
    )
    brass_stud = s3d.loft(
        "cappouch_brass_stud",
        s3d.at(s3d.circle(0.0085), on=s3d.Frame((0.0, -0.031, -0.028), normal=(0, -1, 0), up=(0, 0, 1))),
        s3d.at(s3d.circle(0.0145), on=s3d.Frame((0.0, -0.037, -0.028), normal=(0, -1, 0), up=(0, 0, 1))),
        s3d.at(s3d.circle(0.0120), on=s3d.Frame((0.0, -0.042, -0.028), normal=(0, -1, 0), up=(0, 0, 1))),
    )

    # Twin stitched rear belt loops (+Y) & twin side brass D-rings (±X)
    belt_loop_l = _box_part("cappouch_belt_loop_l", center=(-0.030, +0.028, +0.002), size=(0.018, 0.010, 0.058))
    belt_loop_r = _box_part("cappouch_belt_loop_r", center=(+0.030, +0.028, +0.002), size=(0.018, 0.010, 0.058))
    side_tab_l = _box_part("cappouch_side_tab_l", center=(-0.059, 0.0, +0.028), size=(0.009, 0.016, 0.022))
    side_tab_r = _box_part("cappouch_side_tab_r", center=(+0.059, 0.0, +0.028), size=(0.009, 0.016, 0.022))
    d_ring_l = _ring_torus("cappouch_dring_l", radius=0.011, wire_d=0.0044, center=(-0.067, 0.0, +0.020), axis="x")
    d_ring_r = _ring_torus("cappouch_dring_r", radius=0.011, wire_d=0.0044, center=(+0.067, 0.0, +0.020), axis="x")

    parts = [
        (pouch_body, "oiled_hickory"),
        (fleece_lip, "ivory_dial"),
        (flap, "oiled_hickory"),
        (closure_tab, "oiled_hickory"),
        (brass_stud, "aged_brass"),
        (belt_loop_l, "oiled_hickory"),
        (belt_loop_r, "oiled_hickory"),
        (side_tab_l, "oiled_hickory"),
        (side_tab_r, "oiled_hickory"),
        (d_ring_l, "aged_brass"),
        (d_ring_r, "aged_brass"),
    ]
    return parts, 0.007


# ---------------------------------------------------------------------------
# 4. 1840s Forged-Iron Scissor Bullet Mold (~0.21 m long, handles at -Z, jaws at +Z)
#    Reference: 15_firearm_loading_accessories.jpg bottom-left
#      - Classic scissor-tong bullet mold lying in the X-Z plane so its unmistakable V-arms,
#        brass ferrules, walnut handles, brass hinge pivot, heavy rectangular iron casting jaw
#        blocks, hemispherical round-ball cavity, and top blued-steel sprue-cutter plate shine!
# ---------------------------------------------------------------------------
def make_bullet_mold() -> Tuple[List[Tuple[bpy.types.Object, str]], float]:
    s3d.empty_scene()
    s3d.units("m")
    s3d.facets(14)

    arm_parts: List[Tuple[bpy.types.Object, str]] = []
    # Build symmetrical Left (-X) and Right (+X) walnut handles, brass ferrules, forged-iron scissor arms & jaw blocks!
    # Slight 8 deg ajar gap at the jaw blocks shows off the crisp hemispherical round-ball casting cavity!
    for side_tag, sgn in (("l", -1.0), ("r", +1.0)):
        # 1. Turned oiled walnut handle (-0.112 -> -0.024, fanned outward in X)
        hx0, hz0 = sgn * 0.056, -0.108
        hx1, hz1 = sgn * 0.024, -0.022
        dx, dz = hx1 - hx0, hz1 - hz0
        L = math.hypot(dx, dz)
        tx, tz = dx / L, dz / L
        handle = s3d.loft(
            f"mold_handle_{side_tag}",
            s3d.at(s3d.circle(0.010), on=s3d.Frame((hx0 - tx * 0.004, 0.0, hz0 - tz * 0.004), normal=(tx, 0, tz), up=(0, 1, 0))),
            s3d.at(s3d.circle(0.022), on=s3d.Frame((hx0 + tx * 0.010, 0.0, hz0 + tz * 0.010), normal=(tx, 0, tz), up=(0, 1, 0))),
            s3d.at(s3d.circle(0.023), on=s3d.Frame((hx0 + tx * 0.032, 0.0, hz0 + tz * 0.032), normal=(tx, 0, tz), up=(0, 1, 0))),
            s3d.at(s3d.circle(0.017), on=s3d.Frame((hx0 + tx * 0.068, 0.0, hz0 + tz * 0.068), normal=(tx, 0, tz), up=(0, 1, 0))),
            s3d.at(s3d.circle(0.015), on=s3d.Frame((hx1, 0.0, hz1), normal=(tx, 0, tz), up=(0, 1, 0))),
        )
        # 2. Brass ferrule collar gripping front of walnut handle
        ferrule = s3d.loft(
            f"mold_ferrule_{side_tag}",
            s3d.at(s3d.circle(0.0165), on=s3d.Frame((hx1 - tx * 0.014, 0.0, hz1 - tz * 0.014), normal=(tx, 0, tz), up=(0, 1, 0))),
            s3d.at(s3d.circle(0.0155), on=s3d.Frame((hx1 + tx * 0.003, 0.0, hz1 + tz * 0.003), normal=(tx, 0, tz), up=(0, 1, 0))),
        )
        # 3. Forged-iron scissor shank sweeping from ferrule cleanly through central hinge (0,0,+0.030) solidly INTO jaw block!
        arm_y = sgn * 0.0030  # subtle half-lap offset at the hinge pivot like real forged scissor tongs!
        shank = s3d.loft(
            f"mold_shank_{side_tag}",
            s3d.at(s3d.rect(0.0095, 0.0085, r=0.0015), on=s3d.Frame((hx1, arm_y, hz1), normal=(tx, 0, tz), up=(0, 1, 0))),
            s3d.at(s3d.rect(0.0110, 0.0085, r=0.0015), on=s3d.Frame((sgn * 0.014, arm_y, +0.006), normal=(-sgn * 0.38, 0, 0.92), up=(0, 1, 0))),
            s3d.at(s3d.rect(0.0160, 0.0090, r=0.0020), on=s3d.Frame((0.0, arm_y, +0.030), normal=(sgn * 0.30, 0, 0.95), up=(0, 1, 0))),
            s3d.at(s3d.rect(0.0150, 0.0140, r=0.0020), on=s3d.Frame((sgn * 0.012, arm_y * 0.5, +0.048), normal=(sgn * 0.25, 0, 0.97), up=(0, 1, 0))),
            s3d.at(s3d.rect(0.0170, 0.0180, r=0.0020), on=s3d.Frame((sgn * 0.017, 0.0, +0.068), normal=(sgn * 0.14, 0, 0.99), up=(0, 1, 0))),
        )
        # 4. Heavy rectangular machined iron casting jaw block (+0.054 -> +0.098; _box_part extrudes upward from center.z!)
        jaw_x = sgn * 0.0155
        jaw_block = _box_part(
            f"mold_jaw_block_{side_tag}",
            center=(jaw_x, 0.0, +0.054),
            size=(0.022, 0.026, 0.044),
            rot_euler=(0.0, sgn * math.radians(-6.0), 0.0),
        )
        # Recessed dark casting cavity dimple on inner jaw face
        cavity = s3d.extrude(
            f"mold_cavity_{side_tag}",
            s3d.circle(0.013),
            h=0.004,
            on=s3d.Frame((sgn * 0.0085, 0.0, +0.076), normal=(-sgn, 0, 0), up=(0, 1, 0)),
        )
        arm_parts.extend([
            (handle, "oiled_hickory"),
            (ferrule, "aged_brass"),
            (shank, "forged_iron"),
            (jaw_block, "forged_iron"),
            (cavity, "blackened_tin"),
        ])

    # Central circular hinge boss & gleaming brass hinge screw (0, 0, +0.030)
    hinge_boss = s3d.extrude("mold_hinge_boss", s3d.circle(0.022), h=0.016, on=s3d.Frame((0.0, -0.008, +0.030), normal=(0, 1, 0), up=(0, 0, 1)))
    hinge_screw = s3d.extrude("mold_hinge_screw", s3d.circle(0.011), h=0.019, on=s3d.Frame((0.0, -0.0095, +0.030), normal=(0, 1, 0), up=(0, 0, 1)))

    # Iconic pivoted blued-steel sprue-cutter plate & brass pivot screw riding on top (-Y face) of the right jaw block!
    sprue_screw = s3d.extrude("mold_sprue_screw", s3d.circle(0.0095), h=0.012, on=s3d.Frame((+0.021, -0.010, +0.088), normal=(0, -1, 0), up=(0, 0, 1)))
    sprue_cutter = s3d.loft(
        "mold_sprue_cutter",
        s3d.at(s3d.rect(0.011, 0.0045, r=0.0012), on=s3d.Frame((+0.021, -0.016, +0.088), normal=(-0.72, 0.0, -0.69), up=(0, 1, 0))),
        s3d.at(s3d.rect(0.010, 0.0045, r=0.0012), on=s3d.Frame((+0.008, -0.016, +0.076), normal=(-0.72, 0.0, -0.69), up=(0, 1, 0))),
        s3d.at(s3d.rect(0.015, 0.0045, r=0.0015), on=s3d.Frame((-0.014, -0.016, +0.056), normal=(-0.72, 0.0, -0.69), up=(0, 1, 0))),
        s3d.at(s3d.rect(0.013, 0.0040, r=0.0015), on=s3d.Frame((-0.022, -0.016, +0.048), normal=(-0.72, 0.0, -0.69), up=(0, 1, 0))),
    )

    parts = [
        *arm_parts,
        (hinge_boss, "forged_iron"),
        (hinge_screw, "aged_brass"),
        (sprue_screw, "aged_brass"),
        (sprue_cutter, "honed_steel"),
    ]
    return parts, 0.007


# ---------------------------------------------------------------------------
# 5. 1850s Leather Paper-Cartridge Box (~0.185 m wide military/field ammo box)
#    Reference: 15_firearm_loading_accessories.jpg bottom-right
#      - Structured rectangular blackened bridle-leather shoulder pouch (wide in X = 0.174 m)
#      - Heavy overhanging curved front flap wrapping smoothly over the top (+Z) with scalloped bottom lip
#      - Plain domed oval tarnished-brass medallion plate centered on the front flap (ZERO text!)
#      - Bottom leather closure strap & brass keeper, rear sling loops, and twin side brass D-rings
# ---------------------------------------------------------------------------
def make_cartridge_box() -> Tuple[List[Tuple[bpy.types.Object, str]], float]:
    s3d.empty_scene()
    s3d.units("m")
    s3d.facets(16)

    # 1. Structured rectangular blackened bridle-leather cartridge box body (z = -0.068 -> +0.068)
    box_stations = [
        (-0.068, 0.164, 0.058, 3.4),  # crisp leather base
        (-0.054, 0.172, 0.064, 3.8),
        ( 0.000, 0.174, 0.065, 4.0),  # structured boxy body
        (+0.054, 0.172, 0.064, 3.8),
        (+0.068, 0.164, 0.056, 3.2),  # rounded top lid edge
    ]
    box_body = s3d.loft(
        "cbox_leather_body",
        *[s3d.at(s3d.superellipse(wx, dy, n=sn), on=s3d.Frame((0.0, 0.0, z))) for z, wx, dy, sn in box_stations],
    )

    # Heavy overhanging curved front flap wrapping over top (+Z) and dipping across front (-Y)
    flap_frames = [
        (+0.024, +0.064, -0.58, +0.81, 0.172, 0.009),  # back hinge seam
        ( 0.000, +0.075, -0.96, +0.28, 0.176, 0.009),  # rounded top crown
        (-0.032, +0.066, -0.68, -0.73, 0.178, 0.009),  # curves smoothly down front edge
        (-0.039, +0.030,  0.00, -1.00, 0.180, 0.009),  # broad front flap panel
        (-0.039, -0.012,  0.00, -1.00, 0.178, 0.009),  # lower front edge
        (-0.037, -0.028, +0.18, -0.98, 0.140, 0.008),  # subtle central ogee dip
    ]
    flap = s3d.loft(
        "cbox_leather_flap",
        *[
            # With up=(1,0,0), rect's 1st dim (th) lies along normal x up (thickness), 2nd dim (wx) lies along +X (width)!
            s3d.at(s3d.rect(th, wx, r=0.003), on=s3d.Frame((0.0, y, z), normal=(0.0, ny, nz), up=(1.0, 0.0, 0.0)))
            for y, z, ny, nz, wx, th in flap_frames
        ],
    )

    # Prominent plain domed oval tarnished-brass medallion plate centered on the front flap (-Y)!
    brass_plate = s3d.loft(
        "cbox_brass_oval_plate",
        s3d.at(s3d.ellipse(0.068, 0.044), on=s3d.Frame((0.0, -0.042, +0.014), normal=(0, -1, 0), up=(0, 0, 1))),
        s3d.at(s3d.ellipse(0.064, 0.041), on=s3d.Frame((0.0, -0.047, +0.014), normal=(0, -1, 0), up=(0, 0, 1))),
        s3d.at(s3d.ellipse(0.048, 0.030), on=s3d.Frame((0.0, -0.052, +0.014), normal=(0, -1, 0), up=(0, 0, 1))),
        s3d.at(s3d.ellipse(0.024, 0.015), on=s3d.Frame((0.0, -0.054, +0.014), normal=(0, -1, 0), up=(0, 0, 1))),
    )
    rivet_l = s3d.extrude("cbox_plate_rivet_l", s3d.circle(0.0055), h=0.005, on=s3d.Frame((-0.029, -0.044, +0.014), normal=(0, -1, 0), up=(0, 0, 1)))
    rivet_r = s3d.extrude("cbox_plate_rivet_r", s3d.circle(0.0055), h=0.005, on=s3d.Frame((+0.029, -0.044, +0.014), normal=(0, -1, 0), up=(0, 0, 1)))

    # Lower leather closure strap tab + tarnished-brass strap keeper loop!
    closure_tab = s3d.loft(
        "cbox_closure_tab",
        s3d.at(s3d.rect(0.022, 0.007, r=0.002), on=s3d.Frame((0.0, -0.039, -0.024))),
        s3d.at(s3d.rect(0.022, 0.007, r=0.002), on=s3d.Frame((0.0, -0.036, -0.056))),
        s3d.at(s3d.rect(0.015, 0.006, r=0.002), on=s3d.Frame((0.0, -0.034, -0.072))),
    )
    brass_keeper = _box_part("cbox_brass_keeper", center=(0.0, -0.037, -0.046), size=(0.030, 0.012, 0.011))

    # Twin rear belt loops (+Y) & twin side leather tabs + tarnished-brass shoulder-sling D-rings (±X)
    belt_loop_l = _box_part("cbox_belt_loop_l", center=(-0.046, +0.035, 0.0), size=(0.020, 0.011, 0.068))
    belt_loop_r = _box_part("cbox_belt_loop_r", center=(+0.046, +0.035, 0.0), size=(0.020, 0.011, 0.068))
    side_tab_l = _box_part("cbox_side_tab_l", center=(-0.089, 0.0, +0.024), size=(0.010, 0.020, 0.026))
    side_tab_r = _box_part("cbox_side_tab_r", center=(+0.089, 0.0, +0.024), size=(0.010, 0.020, 0.026))
    d_ring_l = _ring_torus("cbox_dring_l", radius=0.013, wire_d=0.0048, center=(-0.098, 0.0, +0.014), axis="x")
    d_ring_r = _ring_torus("cbox_dring_r", radius=0.013, wire_d=0.0048, center=(+0.098, 0.0, +0.014), axis="x")

    parts = [
        (box_body, "ribbed_leather"),
        (flap, "ribbed_leather"),
        (brass_plate, "aged_brass"),
        (rivet_l, "aged_brass"),
        (rivet_r, "aged_brass"),
        (closure_tab, "ribbed_leather"),
        (brass_keeper, "aged_brass"),
        (belt_loop_l, "ribbed_leather"),
        (belt_loop_r, "ribbed_leather"),
        (side_tab_l, "ribbed_leather"),
        (side_tab_r, "ribbed_leather"),
        (d_ring_l, "aged_brass"),
        (d_ring_r, "aged_brass"),
    ]
    return parts, 0.007


BUILDERS = {
    "powder_horn": make_powder_horn,
    "powder_flask": make_powder_flask,
    "cap_pouch": make_cap_pouch,
    "bullet_mold": make_bullet_mold,
    "cartridge_box": make_cartridge_box,
}
