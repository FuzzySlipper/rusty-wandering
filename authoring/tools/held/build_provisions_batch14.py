#!/usr/bin/env python3
"""Build Wandering Years' Batch 14 19th-Century Apothecary, Medical & Camp Provisions
using sand3d 1.7.0 in the canonical held frame:
  origin = palm grip center (0, 0, 0)
  Blender +Z -> glTF +Y = top / cork / lid / blade tip
  Blender -Y -> glTF +Z = front / open medical pockets / twine knot / razor side (faces viewer in left hand!)
  Blender +X -> glTF +X = right

Batch 14 Lineup (5 static off-hand apothecary, medical & camp provision GLBs):
  1. apothecary_bottle.glb - 1840s Octagonal Amber-Glass Apothecary Tincture Bottle (~0.16 m)
                             (chunky 8-faceted blown amber glass bottle, blank weathered cream parchment
                              belly band, twine neck bow, lipped rim dipped in dripping crimson sealing wax,
                              and tapered porous cork stopper)
  2. medical_roll.glb      - 1840s Saddle-Leather Field Medical & Apothecary Roll (~0.165 m)
                             (strapped half-open dark leather surgeon's roll with upright flap, brass roller
                              buckle cinch strap, and inner stitched pockets holding folded linen bandage,
                              two corked glass vials, and a steel surgeon's lancet handle)
  3. tin_coffee_pot.glb    - 1840s Soot-Patinated Tin Camp Billy / Trail Coffee Pot (~0.185 m)
                             (tapered cylindrical soldered pewter-tin pot, graceful S-curved gooseneck spout,
                              hinged domed lid with turned brass finial knob, and riveted rear loop handle)
  4. ration_pack.glb       - 1840s Waxed-Canvas & Twine Trail Ration Parcel (~0.165 m)
                             (plump folded waxed-linen provisions bundle bound with crisscross hemp butcher's
                              twine, central bow knot, and turned dark hardwood carrying toggle)
  5. straight_razor.glb    - 1840s Sheffield Folding Straight Razor (~0.195 m, open ~135 deg)
                             (curved mottled amber-horn handle scales with brass pivot & heel rivets,
                              hollow-ground Sheffield steel blade with rounded spine & curved monkey-tail tang)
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
OUT_DIR = REPO_ROOT / "authoring" / "assets" / "held" / "batch14-provisions"
TEX_DIR = OUT_DIR / "textures"
PROOF_DIR = OUT_DIR / "proofs"


# ---------------------------------------------------------------------------
# 1. 1840s Octagonal Amber-Glass Apothecary Tincture Bottle (~0.165 m tall)
#    Reference: 17_apothecary_camp_provisions.jpg top-left
#      - Chunky 8-faceted blown amber glass bottle (`glass_lens` clay tint for crisp material split)
#      - Blank weathered cream parchment belly label band (`ivory_dial`, ZERO text!)
#      - Hemp twine neck wrap + side bow & tails (`oiled_hickory`)
#      - Dripping crimson sealing wax collar & sculpted wax drips (`aged_copper`)
#      - Tapered natural cork stopper (`oiled_hickory`)
# ---------------------------------------------------------------------------
def make_apothecary_bottle() -> Tuple[List[Tuple[bpy.types.Object, str]], float]:
    s3d.empty_scene()
    s3d.units("m")
    s3d.facets(16)

    # 1. Chunky octagonal blown amber glass bottle (-0.068 -> +0.076)
    bottle_body = s3d.loft(
        "apoth_glass_body",
        s3d.at(s3d.polygon(8, 0.066), on=s3d.Frame((0.0, 0.0, -0.068))),  # thick beveled base
        s3d.at(s3d.polygon(8, 0.074), on=s3d.Frame((0.0, 0.0, -0.060))),
        s3d.at(s3d.polygon(8, 0.074), on=s3d.Frame((0.0, 0.0, +0.022))),  # straight 8-faceted body
        s3d.at(s3d.polygon(8, 0.066), on=s3d.Frame((0.0, 0.0, +0.036))),  # faceted shoulder
        s3d.at(s3d.circle(0.036),     on=s3d.Frame((0.0, 0.0, +0.048))),  # tapered neck root
        s3d.at(s3d.circle(0.033),     on=s3d.Frame((0.0, 0.0, +0.070))),  # cylindrical neck
        s3d.at(s3d.circle(0.042),     on=s3d.Frame((0.0, 0.0, +0.075))),  # flared lipped pouring rim
        s3d.at(s3d.circle(0.036),     on=s3d.Frame((0.0, 0.0, +0.079))),
    )

    # 2. Blank weathered cream parchment apothecary belly band (-0.034 -> +0.010, slightly proud of the 8 facets)
    label_band = s3d.loft(
        "apoth_paper_label",
        s3d.at(s3d.polygon(8, 0.0765), on=s3d.Frame((0.0, 0.0, -0.034))),
        s3d.at(s3d.polygon(8, 0.0768), on=s3d.Frame((0.0, 0.0, -0.012))),
        s3d.at(s3d.polygon(8, 0.0765), on=s3d.Frame((0.0, 0.0, +0.010))),
    )

    # 3. Dripping crimson sealing wax collar & 3 sculpted wax drips down the glass neck!
    wax_collar = s3d.loft(
        "apoth_wax_collar",
        s3d.at(s3d.circle(0.036), on=s3d.Frame((0.0, 0.0, +0.068))),
        s3d.at(s3d.circle(0.045), on=s3d.Frame((0.0, 0.0, +0.075))),
        s3d.at(s3d.circle(0.043), on=s3d.Frame((0.0, 0.0, +0.081))),
        s3d.at(s3d.circle(0.034), on=s3d.Frame((0.0, 0.0, +0.083))),
    )
    drips: List[Tuple[bpy.types.Object, str]] = []
    for idx, (ang_deg, drop_len) in enumerate([(-25.0, 0.020), (+35.0, 0.016), (+160.0, 0.018)]):
        a = math.radians(ang_deg)
        dx, dy = math.sin(a) * 0.0175, -math.cos(a) * 0.0175
        dr = s3d.loft(
            f"apoth_wax_drip_{idx}",
            s3d.at(s3d.circle(0.0085), on=s3d.Frame((dx, dy, +0.074))),
            s3d.at(s3d.circle(0.0068), on=s3d.Frame((dx * 0.96, dy * 0.96, +0.074 - drop_len * 0.6))),
            s3d.at(s3d.circle(0.0080), on=s3d.Frame((dx * 0.96, dy * 0.96, +0.074 - drop_len))),
            s3d.at(s3d.circle(0.0035), on=s3d.Frame((dx * 0.96, dy * 0.96, +0.074 - drop_len - 0.003))),
        )
        drips.append((dr, "aged_copper"))

    # 4. Tapered natural cork stopper (+0.078 -> +0.097)
    cork = s3d.loft(
        "apoth_cork_stopper",
        s3d.at(s3d.circle(0.024), on=s3d.Frame((0.0, 0.0, +0.078))),
        s3d.at(s3d.circle(0.029), on=s3d.Frame((0.0, 0.0, +0.095))),
        s3d.at(s3d.circle(0.024), on=s3d.Frame((0.0, 0.0, +0.098))),
    )

    # 5. Hemp twine collar wrapped twice around the neck + front bow knot & tails!
    twine_1 = _ring_torus("apoth_twine_1", radius=0.0195, wire_d=0.0044, center=(0.0, 0.0, +0.052), axis="z")
    twine_2 = _ring_torus("apoth_twine_2", radius=0.0195, wire_d=0.0044, center=(0.0, 0.0, +0.056), axis="z")
    twine_knot = s3d.extrude("apoth_twine_knot", s3d.circle(0.0085), h=0.007, on=s3d.Frame((+0.006, -0.022, +0.054), normal=(0, 1, 0), up=(0, 0, 1)))
    twine_bow = _ring_torus("apoth_twine_bow", radius=0.011, wire_d=0.0038, center=(+0.018, -0.023, +0.056), axis="y")
    twine_tail = s3d.loft(
        "apoth_twine_tail",
        s3d.at(s3d.circle(0.0042), on=s3d.Frame((+0.006, -0.023, +0.052))),
        s3d.at(s3d.circle(0.0038), on=s3d.Frame((+0.014, -0.032, +0.038))),
        s3d.at(s3d.circle(0.0032), on=s3d.Frame((+0.012, -0.037, +0.022))),
    )

    parts = [
        (bottle_body, "glass_lens"),
        (label_band, "ivory_dial"),
        (wax_collar, "aged_copper"),
        *drips,
        (cork, "oiled_hickory"),
        (twine_1, "oiled_hickory"),
        (twine_2, "oiled_hickory"),
        (twine_knot, "oiled_hickory"),
        (twine_bow, "oiled_hickory"),
        (twine_tail, "oiled_hickory"),
    ]
    return parts, 0.007


# ---------------------------------------------------------------------------
# 2. 1840s Saddle-Leather Field Medical & Apothecary Roll (~0.165 m wide)
#    Reference: 17_apothecary_camp_provisions.jpg top-center
#      - Rolled saddle-leather field kit half-open facing -Y (glTF +Z, straight at viewer!)
#      - Upright stitched leather back flap + top closure strap tab (+Z)
#      - Front stitched pocket bank + central leather cinch belt & tarnished brass roller buckle
#      - Visible supplies tucked cleanly inside the stitched pockets:
#          * Folded cream linen bandage pad (left pocket)
#          * Two corked glass apothecary vials (center pockets)
#          * Gleaming steel surgeon's lancet/scalpel handle (right pocket)
# ---------------------------------------------------------------------------
def make_medical_roll() -> Tuple[List[Tuple[bpy.types.Object, str]], float]:
    s3d.empty_scene()
    s3d.units("m")
    s3d.facets(16)

    # 1. Rolled lower saddle-leather bolster body (wide in X = 0.156 m, z = -0.056 -> +0.008)
    roll_body = s3d.loft(
        "medroll_leather_body",
        s3d.at(s3d.superellipse(0.056, 0.062, n=2.4), on=s3d.Frame((-0.078, -0.004, -0.022), normal=(1, 0, 0), up=(0, 0, 1))),
        s3d.at(s3d.superellipse(0.060, 0.066, n=2.5), on=s3d.Frame((-0.066, -0.004, -0.022), normal=(1, 0, 0), up=(0, 0, 1))),
        s3d.at(s3d.superellipse(0.060, 0.066, n=2.5), on=s3d.Frame((+0.066, -0.004, -0.022), normal=(1, 0, 0), up=(0, 0, 1))),
        s3d.at(s3d.superellipse(0.056, 0.062, n=2.4), on=s3d.Frame((+0.078, -0.004, -0.022), normal=(1, 0, 0), up=(0, 0, 1))),
    )

    # Upright stitched leather back flap rising cleanly behind the open supply pockets (+Y = +0.024, z = -0.006 -> +0.068)
    back_flap = s3d.loft(
        "medroll_back_flap",
        s3d.at(s3d.rect(0.156, 0.009, r=0.003), on=s3d.Frame((0.0, +0.023, -0.006))),
        s3d.at(s3d.rect(0.158, 0.009, r=0.003), on=s3d.Frame((0.0, +0.025, +0.052))),
        s3d.at(s3d.rect(0.146, 0.008, r=0.003), on=s3d.Frame((0.0, +0.024, +0.066))),
    )
    # Top closure strap tongue extending off top center of open flap!
    top_tab = s3d.loft(
        "medroll_top_tab",
        s3d.at(s3d.rect(0.020, 0.007, r=0.002), on=s3d.Frame((0.0, +0.022, +0.058))),
        s3d.at(s3d.rect(0.018, 0.006, r=0.002), on=s3d.Frame((0.0, +0.018, +0.082))),
        s3d.at(s3d.rect(0.010, 0.005, r=0.002), on=s3d.Frame((0.0, +0.014, +0.092))),
    )

    # 2. Central wraparound leather cinch strap & tarnished-brass roller buckle on front (-Y)!
    cinch_strap = s3d.loft(
        "medroll_cinch_strap",
        s3d.at(s3d.superellipse(0.065, 0.071, n=2.5), on=s3d.Frame((-0.012, -0.004, -0.022), normal=(1, 0, 0), up=(0, 0, 1))),
        s3d.at(s3d.superellipse(0.065, 0.071, n=2.5), on=s3d.Frame((+0.012, -0.004, -0.022), normal=(1, 0, 0), up=(0, 0, 1))),
    )
    buckle_t = _box_part("medroll_buckle_t", center=(0.0, -0.036, -0.012), size=(0.024, 0.007, 0.0045))
    buckle_b = _box_part("medroll_buckle_b", center=(0.0, -0.036, -0.034), size=(0.024, 0.007, 0.0045))
    buckle_l = _box_part("medroll_buckle_l", center=(-0.011, -0.036, -0.034), size=(0.0045, 0.007, 0.026))
    buckle_r = _box_part("medroll_buckle_r", center=(+0.011, -0.036, -0.034), size=(0.0045, 0.007, 0.026))
    buckle_pin = _box_part("medroll_buckle_pin", center=(0.0, -0.038, -0.032), size=(0.003, 0.003, 0.022))

    # 3. Medical supplies peeking cleanly out of the open top of the roll (in front of back_flap!)
    #    (a) Plump folded cream linen bandage pad on left (-X = -0.044)
    bandage = s3d.loft(
        "medroll_linen_bandage",
        s3d.at(s3d.superellipse(0.044, 0.026, n=2.4), on=s3d.Frame((-0.044, +0.002, +0.000))),
        s3d.at(s3d.superellipse(0.046, 0.028, n=2.4), on=s3d.Frame((-0.044, +0.002, +0.024))),
        s3d.at(s3d.superellipse(0.042, 0.024, n=2.2), on=s3d.Frame((-0.044, +0.002, +0.042))),
        s3d.at(s3d.superellipse(0.030, 0.016, n=2.0), on=s3d.Frame((-0.044, +0.002, +0.048))),
    )
    #    (b) Two corked glass apothecary vials in center pockets (x = +0.002 and x = +0.030)
    vial_parts: List[Tuple[bpy.types.Object, str]] = []
    for idx, vx in enumerate((+0.002, +0.030)):
        v_glass = s3d.loft(
            f"medroll_vial_glass_{idx}",
            s3d.at(s3d.circle(0.019), on=s3d.Frame((vx, +0.004, +0.000))),
            s3d.at(s3d.circle(0.019), on=s3d.Frame((vx, +0.004, +0.026))),
            s3d.at(s3d.circle(0.012), on=s3d.Frame((vx, +0.004, +0.033))),
            s3d.at(s3d.circle(0.015), on=s3d.Frame((vx, +0.004, +0.040))),
        )
        v_cork = s3d.loft(
            f"medroll_vial_cork_{idx}",
            s3d.at(s3d.circle(0.010), on=s3d.Frame((vx, +0.004, +0.039))),
            s3d.at(s3d.circle(0.012), on=s3d.Frame((vx, +0.004, +0.049))),
        )
        vial_parts.extend([(v_glass, "glass_lens"), (v_cork, "oiled_hickory")])

    #    (c) Gleaming steel surgeon's lancet/spatula handle tucked in right pocket (x = +0.058)
    scalpel = s3d.loft(
        "medroll_steel_scalpel",
        s3d.at(s3d.rect(0.007, 0.004, r=0.001), on=s3d.Frame((+0.058, +0.006, +0.000))),
        s3d.at(s3d.rect(0.011, 0.004, r=0.0015), on=s3d.Frame((+0.058, +0.006, +0.034))),
        s3d.at(s3d.rect(0.013, 0.0035, r=0.0015), on=s3d.Frame((+0.058, +0.006, +0.046))),
        s3d.at(s3d.rect(0.008, 0.003, r=0.001), on=s3d.Frame((+0.058, +0.006, +0.054))),
    )

    parts = [
        (roll_body, "oiled_hickory"),
        (back_flap, "oiled_hickory"),
        (top_tab, "oiled_hickory"),
        (cinch_strap, "ribbed_leather"),
        (buckle_t, "aged_brass"),
        (buckle_b, "aged_brass"),
        (buckle_l, "aged_brass"),
        (buckle_r, "aged_brass"),
        (buckle_pin, "aged_brass"),
        (bandage, "ivory_dial"),
        *vial_parts,
        (scalpel, "honed_steel"),
    ]
    return parts, 0.007


# ---------------------------------------------------------------------------
# 3. 1840s Tin Camp Billy / Trail Coffee Pot (~0.185 m tall, spout -X, handle +X)
#    Reference: 17_apothecary_camp_provisions.jpg top-right
#      - Tapered cylindrical soldered pewter-tin pot body with rolled base & upper collar
#      - Graceful S-curved gooseneck pouring spout sweeping cleanly out to -X!
#      - Hinged domed tin lid crowned with turned tarnished-brass finial knob (+Z)
#      - Riveted sheet-tin D-loop handle sweeping cleanly out to +X!
# ---------------------------------------------------------------------------
def make_tin_coffee_pot() -> Tuple[List[Tuple[bpy.types.Object, str]], float]:
    s3d.empty_scene()
    s3d.units("m")
    s3d.facets(22)

    # 1. Tapered cylindrical soldered pewter-tin coffee pot body (z = -0.078 -> +0.056)
    pot_body = s3d.loft(
        "coffeepot_tin_body",
        s3d.at(s3d.circle(0.114), on=s3d.Frame((0.0, 0.0, -0.078))),  # wide stable campfire base
        s3d.at(s3d.circle(0.118), on=s3d.Frame((0.0, 0.0, -0.074))),  # rolled base seam rim!
        s3d.at(s3d.circle(0.112), on=s3d.Frame((0.0, 0.0, -0.068))),
        s3d.at(s3d.circle(0.098), on=s3d.Frame((0.0, 0.0,  0.000))),
        s3d.at(s3d.circle(0.084), on=s3d.Frame((0.0, 0.0, +0.050))),  # tapered upper neck
        s3d.at(s3d.circle(0.090), on=s3d.Frame((0.0, 0.0, +0.056))),  # rolled top rim lip!
        s3d.at(s3d.circle(0.082), on=s3d.Frame((0.0, 0.0, +0.060))),
    )

    # 2. Hinged domed pewter-tin lid (+0.056 -> +0.088) + turned tarnished-brass finial knob (+0.086 -> +0.104)!
    domed_lid = s3d.loft(
        "coffeepot_tin_lid",
        s3d.at(s3d.circle(0.088), on=s3d.Frame((0.0, 0.0, +0.058))),
        s3d.at(s3d.circle(0.076), on=s3d.Frame((0.0, 0.0, +0.070))),
        s3d.at(s3d.circle(0.052), on=s3d.Frame((0.0, 0.0, +0.081))),
        s3d.at(s3d.circle(0.022), on=s3d.Frame((0.0, 0.0, +0.088))),
    )
    lid_finial = s3d.loft(
        "coffeepot_brass_finial",
        s3d.at(s3d.circle(0.009), on=s3d.Frame((0.0, 0.0, +0.086))),
        s3d.at(s3d.circle(0.008), on=s3d.Frame((0.0, 0.0, +0.093))),
        s3d.at(s3d.circle(0.019), on=s3d.Frame((0.0, 0.0, +0.099))),  # domed brass lid knob!
        s3d.at(s3d.circle(0.012), on=s3d.Frame((0.0, 0.0, +0.104))),
    )
    lid_hinge = _box_part("coffeepot_lid_hinge", center=(+0.044, 0.0, +0.052), size=(0.012, 0.016, 0.012))

    # 3. Graceful S-curved gooseneck pouring spout sweeping cleanly out of lower-left flank (-X)!
    spout_pts = [
        # (x, z, tx, tz, diam)
        (-0.044, -0.032, -0.94, +0.34, 0.032),  # flared base soldered onto pot belly
        (-0.068, -0.022, -0.68, +0.73, 0.024),  # lower elbow bend
        (-0.080, +0.006, -0.24, +0.97, 0.019),  # rising slender gooseneck
        (-0.085, +0.042, -0.34, +0.94, 0.016),
        (-0.096, +0.066, -0.78, +0.62, 0.015),  # graceful forward pouring curl
        (-0.108, +0.072, -0.96, +0.28, 0.016),  # flared spout lip!
    ]
    spout = s3d.loft(
        "coffeepot_gooseneck_spout",
        *[
            s3d.at(s3d.circle(d), on=s3d.Frame((x, 0.0, z), normal=(tx, 0.0, tz), up=(0.0, 1.0, 0.0)))
            for x, z, tx, tz, d in spout_pts
        ],
    )

    # 4. Riveted curved sheet-tin D-loop handle sweeping cleanly off the right flank (+X)!
    #    With up=(0,1,0), rect's 1st dim (th) lies in X-Z thickness, 2nd dim (wy) lies along Y (handle ribbon width)!
    handle_pts = [
        (+0.040, +0.048, +0.96, +0.28, 0.007, 0.018),  # upper riveted mount
        (+0.068, +0.054, +0.84, -0.54, 0.007, 0.018),  # upper thumb arch
        (+0.088, +0.026, +0.22, -0.97, 0.007, 0.018),  # outer curve
        (+0.086, -0.014, -0.32, -0.95, 0.007, 0.017),  # lower sweep
        (+0.066, -0.046, -0.78, -0.62, 0.007, 0.016),
        (+0.048, -0.056, -0.96, -0.28, 0.007, 0.016),  # lower riveted mount into pot wall!
    ]
    handle = s3d.loft(
        "coffeepot_tin_handle",
        *[
            s3d.at(s3d.rect(th, wy, r=0.002), on=s3d.Frame((x, 0.0, z), normal=(tx, 0.0, tz), up=(0.0, 1.0, 0.0)))
            for x, z, tx, tz, th, wy in handle_pts
        ],
    )

    parts = [
        (pot_body, "honed_steel"),
        (domed_lid, "honed_steel"),
        (lid_finial, "aged_brass"),
        (lid_hinge, "forged_iron"),
        (spout, "honed_steel"),
        (handle, "honed_steel"),
    ]
    return parts, 0.007


# ---------------------------------------------------------------------------
# 4. 1840s Waxed-Canvas & Twine Trail Ration Parcel (~0.165 m wide)
#    Reference: 17_apothecary_camp_provisions.jpg bottom-left
#      - Plump softly-rounded folded waxed-linen / heavy canvas provisions bundle (in X-Z plane)
#      - Crisscross hemp butcher's twine cords tied cleanly around both X and Z axes
#      - Sculpted central hemp bow knot + turned dark hardwood carrying toggle on front (-Y)!
# ---------------------------------------------------------------------------
def make_ration_pack() -> Tuple[List[Tuple[bpy.types.Object, str]], float]:
    s3d.empty_scene()
    s3d.units("m")
    s3d.facets(18)

    # 1. Plump softly-rounded rectangular folded waxed-canvas parcel (X=0.160 wide, Z=0.114 tall, Y=0.056 thick)
    parcel = s3d.loft(
        "ration_canvas_bundle",
        s3d.at(s3d.superellipse(0.148, 0.044, n=3.2), on=s3d.Frame((0.0, 0.0, -0.058))),
        s3d.at(s3d.superellipse(0.160, 0.054, n=3.5), on=s3d.Frame((0.0, 0.0, -0.044))),
        s3d.at(s3d.superellipse(0.162, 0.057, n=3.6), on=s3d.Frame((0.0, 0.0,  0.000))),
        s3d.at(s3d.superellipse(0.160, 0.054, n=3.5), on=s3d.Frame((0.0, 0.0, +0.044))),
        s3d.at(s3d.superellipse(0.148, 0.044, n=3.2), on=s3d.Frame((0.0, 0.0, +0.058))),
    )
    # Subtle overlapping folded cloth envelope lip across the front face (-Y) for handmade parcel feel!
    fold_flap = s3d.loft(
        "ration_cloth_fold",
        s3d.at(s3d.rect(0.150, 0.006, r=0.002), on=s3d.Frame((0.0, -0.028, +0.004))),
        s3d.at(s3d.rect(0.154, 0.007, r=0.002), on=s3d.Frame((0.0, -0.029, +0.028))),
        s3d.at(s3d.rect(0.146, 0.006, r=0.002), on=s3d.Frame((0.0, -0.025, +0.048))),
    )

    # 2. Crisscrossing hemp butcher's twine wrapping tightly around both Z (vertical) and X (horizontal) loops!
    #    Vertical twine band wrapping in Y-Z plane (at x = ±0.004)
    twine_v_l = s3d.loft(
        "ration_twine_v_l",
        s3d.at(s3d.superellipse(0.063, 0.121, n=3.4), on=s3d.Frame((-0.007, 0.0, 0.0), normal=(1, 0, 0), up=(0, 0, 1))),
        s3d.at(s3d.superellipse(0.063, 0.121, n=3.4), on=s3d.Frame((-0.002, 0.0, 0.0), normal=(1, 0, 0), up=(0, 0, 1))),
    )
    twine_v_r = s3d.loft(
        "ration_twine_v_r",
        s3d.at(s3d.superellipse(0.063, 0.121, n=3.4), on=s3d.Frame((+0.002, 0.0, 0.0), normal=(1, 0, 0), up=(0, 0, 1))),
        s3d.at(s3d.superellipse(0.063, 0.121, n=3.4), on=s3d.Frame((+0.007, 0.0, 0.0), normal=(1, 0, 0), up=(0, 0, 1))),
    )
    #    Horizontal twine band wrapping in X-Y plane (at z = ±0.004)
    twine_h_t = s3d.loft(
        "ration_twine_h_t",
        s3d.at(s3d.superellipse(0.168, 0.063, n=3.5), on=s3d.Frame((0.0, 0.0, +0.002))),
        s3d.at(s3d.superellipse(0.168, 0.063, n=3.5), on=s3d.Frame((0.0, 0.0, +0.007))),
    )
    twine_h_b = s3d.loft(
        "ration_twine_h_b",
        s3d.at(s3d.superellipse(0.168, 0.063, n=3.5), on=s3d.Frame((0.0, 0.0, -0.007))),
        s3d.at(s3d.superellipse(0.168, 0.063, n=3.5), on=s3d.Frame((0.0, 0.0, -0.002))),
    )

    # 3. Central twine bow knot loops & turned dark hardwood carrying toggle tucked on front (-Y)!
    knot = s3d.extrude("ration_twine_knot", s3d.circle(0.015), h=0.010, on=s3d.Frame((0.0, -0.036, +0.002), normal=(0, 1, 0), up=(0, 0, 1)))
    bow_l = _ring_torus("ration_bow_l", radius=0.016, wire_d=0.0046, center=(-0.019, -0.033, +0.012), axis="y")
    bow_r = _ring_torus("ration_bow_r", radius=0.016, wire_d=0.0046, center=(+0.019, -0.033, +0.012), axis="y")
    toggle = s3d.loft(
        "ration_wood_toggle",
        s3d.at(s3d.circle(0.011), on=s3d.Frame((-0.022, -0.035, -0.012), normal=(0.94, 0.0, +0.34), up=(0, 1, 0))),
        s3d.at(s3d.circle(0.013), on=s3d.Frame((-0.014, -0.035, -0.009), normal=(0.94, 0.0, +0.34), up=(0, 1, 0))),
        s3d.at(s3d.circle(0.009), on=s3d.Frame(( 0.000, -0.035, -0.004), normal=(0.94, 0.0, +0.34), up=(0, 1, 0))),
        s3d.at(s3d.circle(0.013), on=s3d.Frame((+0.014, -0.035, +0.001), normal=(0.94, 0.0, +0.34), up=(0, 1, 0))),
        s3d.at(s3d.circle(0.011), on=s3d.Frame((+0.022, -0.035, +0.004), normal=(0.94, 0.0, +0.34), up=(0, 1, 0))),
    )

    parts = [
        (parcel, "ivory_dial"),
        (fold_flap, "ivory_dial"),
        (twine_v_l, "oiled_hickory"),
        (twine_v_r, "oiled_hickory"),
        (twine_h_t, "oiled_hickory"),
        (twine_h_b, "oiled_hickory"),
        (knot, "oiled_hickory"),
        (bow_l, "oiled_hickory"),
        (bow_r, "oiled_hickory"),
        (toggle, "ribbed_leather"),
    ]
    return parts, 0.007


# ---------------------------------------------------------------------------
# 5. 1840s Sheffield Folding Straight Razor (~0.195 m span, open ~135 deg)
#    Reference: 17_apothecary_camp_provisions.jpg bottom-right
#      - Curved twin mottled amber-horn handle scales (`oiled_hickory`) with brass heel wedge & pivot rivets
#      - Opened ~135 deg in the X-Z plane so its full razor silhouette faces -Y toward the viewer!
#      - Hollow-ground Sheffield polished steel blade (`honed_steel`) with thickened rounded spine,
#        square barber's toe tip, fine beveled cutting edge, and unmistakable curved monkey-tail tang!
# ---------------------------------------------------------------------------
def make_straight_razor() -> Tuple[List[Tuple[bpy.types.Object, str]], float]:
    s3d.empty_scene()
    s3d.units("m")
    s3d.facets(16)

    # 1. Twin curved mottled horn handle scales sweeping from heel (-0.044, -0.088) up to pivot (0.0, +0.004)
    scale_pts = [
        # (x, z, tx, tz, width_in_xz)
        (-0.044, -0.090, +0.40, +0.92, 0.015),  # rounded heel tip
        (-0.036, -0.070, +0.44, +0.90, 0.020),  # broad horn palm swell
        (-0.022, -0.040, +0.46, +0.89, 0.019),
        (-0.010, -0.016, +0.48, +0.88, 0.016),
        ( 0.000, +0.004, +0.44, +0.90, 0.013),  # tapered brass pivot nose!
    ]
    scale_parts: List[Tuple[bpy.types.Object, str]] = []
    for tag, sgn in (("f", -1.0), ("b", +1.0)):
        # With up=(0,1,0), rect's 1st dim (w_xz) lies perpendicular to tangent in X-Z, 2nd dim (th_y) lies along Y!
        sc = s3d.loft(
            f"razor_horn_scale_{tag}",
            *[
                s3d.at(s3d.rect(w_xz, 0.0042, r=0.0014), on=s3d.Frame((x, sgn * 0.0042, z), normal=(tx, 0.0, tz), up=(0.0, 1.0, 0.0)))
                for x, z, tx, tz, w_xz in scale_pts
            ],
        )
        scale_parts.append((sc, "oiled_hickory"))

    # Brass heel spacer wedge & twin brass pins (heel pin + main pivot rivet!)
    heel_wedge = s3d.extrude("razor_heel_wedge", s3d.circle(0.013), h=0.009, on=s3d.Frame((-0.041, -0.0045, -0.082), normal=(0, 1, 0), up=(0, 0, 1)))
    heel_pin = s3d.extrude("razor_heel_pin", s3d.circle(0.0052), h=0.014, on=s3d.Frame((-0.040, -0.007, -0.080), normal=(0, 1, 0), up=(0, 0, 1)))
    pivot_pin = s3d.extrude("razor_pivot_pin", s3d.circle(0.0062), h=0.015, on=s3d.Frame((0.0, -0.0075, +0.004), normal=(0, 1, 0), up=(0, 0, 1)))

    # 2. Gleaming Sheffield Steel Tang, Curved Monkey-Tail, & Hollow-Ground Straight Blade!
    #    Blade extends upward-right from pivot (0.0, +0.004) along angle ~40 deg from +Z: dir = (+0.64, 0, +0.77)
    bx_d, bz_d = +0.62, +0.785
    #    Perpendicular in X-Z (toward spine vs cutting edge): cutting edge toward (+bz_d, -bx_d) = (+0.785, -0.62) [right/down],
    #    thick rounded spine toward (-bz_d, +bx_d) = (-0.785, +0.62) [left/up]!
    sp_x, sp_z = -bz_d, +bx_d
    #    (a) Curved monkey-tail tang curling cleanly behind pivot (-X/+Z)!
    monkey_pts = [
        (+0.016, +0.024, -0.62, -0.78, 0.0085, 0.0042),  # shoulder root
        ( 0.000, +0.004, -0.66, -0.75, 0.0082, 0.0042),  # passes right through brass pivot!
        (-0.014, -0.006, -0.96, -0.28, 0.0068, 0.0038),
        (-0.028, -0.004, -0.82, +0.57, 0.0058, 0.0035),
        (-0.036, +0.008, -0.45, +0.89, 0.0048, 0.0032),  # graceful curled monkey-tail tip!
    ]
    tang = s3d.loft(
        "razor_steel_tang",
        *[
            s3d.at(s3d.rect(w_xz, th_y, r=0.0012), on=s3d.Frame((x, 0.0, z), normal=(tx, 0.0, tz), up=(0.0, 1.0, 0.0)))
            for x, z, tx, tz, w_xz, th_y in monkey_pts
        ],
    )

    #    (b) Wide hollow-ground Sheffield steel blade (+0.020 -> +0.092 along blade axis!)
    #        Cross-section is a sleek triangular/hollow wedge: thick spine on one edge (0.0052 m) tapering to razor edge (0.0008 m)!
    def _blade_section(width: float, spine_th: float) -> list:
        # Local 2D frame: u = along (normal x up) = (-bz_d, 0, +bx_d) [toward spine], v = along up = (0, 1, 0) [Y thickness]
        return [
            (+width * 0.50, -spine_th * 0.50),  # spine front
            (+width * 0.50, +spine_th * 0.50),  # spine back
            (-width * 0.05, +spine_th * 0.22),  # hollow-ground waist back
            (-width * 0.50, +0.0004),           # razor-sharp cutting edge back
            (-width * 0.50, -0.0004),           # razor-sharp cutting edge front
            (-width * 0.05, -spine_th * 0.22),  # hollow-ground waist front
        ]

    # Build hollow-ground blade cleanly via bmesh loft so the crisp square barber's toe & razor edge are 100% exact!
    import bmesh
    bm = bmesh.new()
    blade_stations = [
        (0.016, 0.011, 0.0048),  # heel notch transition from tang
        (0.024, 0.021, 0.0052),  # full blade heel
        (0.062, 0.022, 0.0052),  # mid blade
        (0.098, 0.022, 0.0050),  # square Sheffield toe tip!
    ]
    rings = []
    for dist, w, sth in blade_stations:
        # Center shifted slightly toward cutting edge so spine aligns smoothly with tang spine!
        cx = dist * bx_d - sp_x * (w * 0.30)
        cz = dist * bz_d - sp_z * (w * 0.30)
        ring = []
        for u, v in _blade_section(w, sth):
            px = cx + u * sp_x
            py = v
            pz = cz + u * sp_z
            ring.append(bm.verts.new((px, py, pz)))
        rings.append(ring)
    n_p = len(rings[0])
    for r0, r1 in zip(rings, rings[1:]):
        for i in range(n_p):
            j = (i + 1) % n_p
            bm.faces.new((r0[i], r0[j], r1[j], r1[i]))
    bm.faces.new(list(reversed(rings[0])))
    bm.faces.new(rings[-1])
    bmesh.ops.recalc_face_normals(bm, faces=bm.faces[:])
    mesh_blade = bpy.data.meshes.new("razor_steel_blade")
    bm.to_mesh(mesh_blade)
    bm.free()
    blade_obj = bpy.data.objects.new("razor_steel_blade", mesh_blade)
    bpy.context.collection.objects.link(blade_obj)

    parts = [
        *scale_parts,
        (heel_wedge, "aged_brass"),
        (heel_pin, "aged_brass"),
        (pivot_pin, "aged_brass"),
        (tang, "honed_steel"),
        (blade_obj, "honed_steel"),
    ]
    return parts, 0.006


BUILDERS = {
    "apothecary_bottle": make_apothecary_bottle,
    "medical_roll": make_medical_roll,
    "tin_coffee_pot": make_tin_coffee_pot,
    "ration_pack": make_ration_pack,
    "straight_razor": make_straight_razor,
}
