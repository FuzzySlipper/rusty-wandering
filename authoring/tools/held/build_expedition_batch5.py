#!/usr/bin/env python3
"""Build Wandering Years' Batch 5 held expedition & navigation gear (1820–1865)
using sand3d 1.7.0 in the canonical held frame:
  origin = palm grip center (0, 0, 0)
  Blender +Z -> glTF +Y = business end / top
  Blender -Y -> glTF +Z = working edge / dial / lens forward
  Blender +X -> glTF +X = right

Produces 4 glTF 2.0 GLBs:
  1. brass_spyglass.glb - Off-hand 1840s collapsible 3-draw brass & leather marine/surveyor spyglass
  2. pocket_compass.glb - Off-hand 1840s open-lid hinged brass surveyor's pocket compass (front-facing dial)
  3. iron_crowbar.glb   - Hand-forged octagonal wrought-iron wrecking/pry crowbar with split gooseneck claw
  4. trench_mattock.glb - Frontier grubbing mattock / pick-adze (broad horizontal adze + vertical axe cutter)

Run via:
  PYTHONPATH=/home/agent/.local/lib/sand3d-py313 \\
    blender --background --python-use-system-env --python authoring/tools/held/build_expedition_batch5.py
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

import weapon_materials as wm  # noqa: E402


REPO_ROOT = THIS_DIR.parents[2]
OUT_DIR = REPO_ROOT / "authoring" / "assets" / "held" / "batch5-expedition"
TEX_DIR = OUT_DIR / "textures"
PROOF_DIR = OUT_DIR / "proofs"


# ---------------------------------------------------------------------------
# 1. 1840s 3-Draw Brass & Leather Spyglass (0.39 m extended, palm grip at z = 0)
#    Main stitched-leather primary barrel centered at z = 0 (-0.065 -> +0.095),
#    heavy flanged brass collars, sliding objective sun-hood & recessed blue glass
#    lens at +Z (+0.205), two stepped brass draw tubes & flared eyepiece at -Z (-0.185).
# ---------------------------------------------------------------------------
def make_brass_spyglass() -> Tuple[List[Tuple[bpy.types.Object, str]], float]:
    s3d.empty_scene()
    s3d.units("m")
    s3d.facets(18)

    # 1. Main leather-wrapped primary barrel (palm grip region z = -0.058 -> +0.098)
    leather_barrel = s3d.loft(
        "spyglass_leather_barrel",
        s3d.at(s3d.circle(0.044), on=s3d.Frame((0.0, 0.0, -0.058))),
        s3d.at(s3d.circle(0.046), on=s3d.Frame((0.0, 0.0, +0.018))),
        s3d.at(s3d.circle(0.048), on=s3d.Frame((0.0, 0.0, +0.098))),
    )
    # Raised stitched seam ridge running down the back (+Y) of the leather wrap
    seam_ridge = s3d.extrude(
        "spyglass_leather_seam",
        s3d.rect(0.006, 0.005, r=0.0015),
        h=0.148,
        on=s3d.Frame((0.0, +0.023, -0.054)),
    )

    # 2. Front brass collar, sliding sun-shade hood, objective bezel & recessed optical lens (+Z)
    front_collar = s3d.loft(
        "spyglass_front_collar",
        s3d.at(s3d.circle(0.049), on=s3d.Frame((0.0, 0.0, +0.094))),
        s3d.at(s3d.circle(0.054), on=s3d.Frame((0.0, 0.0, +0.102))),
        s3d.at(s3d.circle(0.054), on=s3d.Frame((0.0, 0.0, +0.118))),
        s3d.at(s3d.circle(0.050), on=s3d.Frame((0.0, 0.0, +0.124))),
    )
    sun_hood = s3d.loft(
        "spyglass_sun_hood",
        s3d.at(s3d.circle(0.051), on=s3d.Frame((0.0, 0.0, +0.120))),
        s3d.at(s3d.circle(0.054), on=s3d.Frame((0.0, 0.0, +0.186))),
        s3d.at(s3d.circle(0.058), on=s3d.Frame((0.0, 0.0, +0.194))),
        s3d.at(s3d.circle(0.058), on=s3d.Frame((0.0, 0.0, +0.206))),
        s3d.at(s3d.circle(0.046), on=s3d.Frame((0.0, 0.0, +0.207))),
    )
    # Recessed dark-blue optical objective glass dome at front
    obj_lens = s3d.loft(
        "spyglass_objective_lens",
        s3d.at(s3d.circle(0.045), on=s3d.Frame((0.0, 0.0, +0.196))),
        s3d.at(s3d.circle(0.036), on=s3d.Frame((0.0, 0.0, +0.205))),
        s3d.at(s3d.circle(0.016), on=s3d.Frame((0.0, 0.0, +0.210))),
    )

    # 3. Rear brass ferrule + two stepped telescoping draw tubes + flared ocular eyepiece (-Z)
    rear_collar = s3d.loft(
        "spyglass_rear_collar",
        s3d.at(s3d.circle(0.046), on=s3d.Frame((0.0, 0.0, -0.054))),
        s3d.at(s3d.circle(0.050), on=s3d.Frame((0.0, 0.0, -0.062))),
        s3d.at(s3d.circle(0.050), on=s3d.Frame((0.0, 0.0, -0.076))),
        s3d.at(s3d.circle(0.042), on=s3d.Frame((0.0, 0.0, -0.080))),
    )
    draw_tube_1 = s3d.loft(
        "spyglass_draw_1",
        s3d.at(s3d.circle(0.038), on=s3d.Frame((0.0, 0.0, -0.076))),
        s3d.at(s3d.circle(0.037), on=s3d.Frame((0.0, 0.0, -0.128))),
    )
    draw_ring_1 = s3d.loft(
        "spyglass_draw_ring_1",
        s3d.at(s3d.circle(0.041), on=s3d.Frame((0.0, 0.0, -0.124))),
        s3d.at(s3d.circle(0.042), on=s3d.Frame((0.0, 0.0, -0.132))),
        s3d.at(s3d.circle(0.035), on=s3d.Frame((0.0, 0.0, -0.136))),
    )
    draw_tube_2 = s3d.loft(
        "spyglass_draw_2",
        s3d.at(s3d.circle(0.031), on=s3d.Frame((0.0, 0.0, -0.132))),
        s3d.at(s3d.circle(0.030), on=s3d.Frame((0.0, 0.0, -0.172))),
    )
    eyepiece = s3d.loft(
        "spyglass_eyepiece",
        s3d.at(s3d.circle(0.034), on=s3d.Frame((0.0, 0.0, -0.168))),
        s3d.at(s3d.circle(0.042), on=s3d.Frame((0.0, 0.0, -0.178))),
        s3d.at(s3d.circle(0.042), on=s3d.Frame((0.0, 0.0, -0.186))),
        s3d.at(s3d.circle(0.022), on=s3d.Frame((0.0, 0.0, -0.187))),
    )
    ocular_lens = s3d.extrude(
        "spyglass_ocular_lens",
        s3d.circle(0.020),
        h=0.005,
        on=s3d.Frame((0.0, 0.0, -0.189)),
    )

    parts = [
        (leather_barrel, "ribbed_leather"),
        (seam_ridge, "ribbed_leather"),
        (front_collar, "aged_brass"),
        (sun_hood, "aged_brass"),
        (obj_lens, "glass_lens"),
        (rear_collar, "aged_brass"),
        (draw_tube_1, "aged_brass"),
        (draw_ring_1, "aged_brass"),
        (draw_tube_2, "aged_brass"),
        (eyepiece, "aged_brass"),
        (ocular_lens, "glass_lens"),
    ]
    return parts, 0.010


def _ring_pipe(name: str, radius: float, wire_d: float, center: Tuple[float, float, float], axis: str = "z", tilt_rad: float = 0.0, n: int = 20) -> bpy.types.Object:
    """Build a crisp closed torus ring centered at `center`."""
    obj = s3d.torus(name, d=radius * 2.0, d_wire=wire_d)
    cx, cy, cz = center
    if axis == "y":
        # torus lies in XY plane (normal +Z, centered at z = wire_d/2); rotate +90deg around X so normal faces -Y, plus optional backward tilt!
        obj.rotation_euler = (math.pi * 0.5 + tilt_rad, 0.0, 0.0)
        obj.location = (cx, cy + (wire_d * 0.5) * math.cos(tilt_rad), cz + (wire_d * 0.5) * math.sin(tilt_rad))
    else:
        obj.location = (cx, cy, cz - wire_d * 0.5)
    return obj


# ---------------------------------------------------------------------------
# 2. 1840s Open-Lid Brass Surveyor's Pocket Compass (0.22 m open height, grip at z = 0)
#    Built upright so the circular ivory compass rose dial faces -Y (front ortho view!)
#    for razor-sharp NB3 painting & back-projection:
#    - Knurled brass pocket case at z = +0.028 (diameter 0.115 m, thickness 0.030 m)
#    - Aged-ivory dial face at y = -0.013 with recessed brass bezel & raised 3D needle
#    - Heavy hinged brass lid flipped open upward (+Z, z = +0.088 -> +0.192) with sight line
#    - Bottom brass crown stem & circular lanyard/thumb ring gripping at z = -0.055..0
# ---------------------------------------------------------------------------
def make_pocket_compass() -> Tuple[List[Tuple[bpy.types.Object, str]], float]:
    s3d.empty_scene()
    s3d.units("m")
    s3d.facets(20)

    cx, cy, cz = 0.0, 0.0, 0.034
    r_case = 0.058

    # 1. Circular machined brass compass body (axis along -Y forward so dial faces -Y!)
    case_body = s3d.loft(
        "compass_case_body",
        s3d.at(s3d.circle(r_case * 1.90), on=s3d.Frame((cx, +0.016, cz), normal=(0, -1, 0), up=(0, 0, 1))),
        s3d.at(s3d.circle(r_case * 2.02), on=s3d.Frame((cx, +0.011, cz), normal=(0, -1, 0), up=(0, 0, 1))),
        s3d.at(s3d.circle(r_case * 2.04), on=s3d.Frame((cx,  0.000, cz), normal=(0, -1, 0), up=(0, 0, 1))),
        s3d.at(s3d.circle(r_case * 2.02), on=s3d.Frame((cx, -0.011, cz), normal=(0, -1, 0), up=(0, 0, 1))),
        s3d.at(s3d.circle(r_case * 1.88), on=s3d.Frame((cx, -0.016, cz), normal=(0, -1, 0), up=(0, 0, 1))),
    )

    # Raised stepped front brass bezel ring framing the ivory dial
    front_bezel = _ring_pipe("compass_front_bezel", radius=r_case * 0.90, wire_d=0.012, center=(cx, -0.015, cz), axis="y")

    # Aged-ivory / parchment compass rose face recessed slightly inside bezel (faces -Y cleanly!)
    dial_face = s3d.extrude(
        "compass_dial_face",
        s3d.circle(r_case * 1.72),
        h=0.004,
        on=s3d.Frame((cx, -0.013, cz), normal=(0, -1, 0), up=(0, 0, 1)),
    )

    # Raised 3D blued-steel compass needle (diamond lozenge pointing slightly NNE for lively read)
    needle_angle = math.radians(24.0)
    ca, sa = math.cos(needle_angle), math.sin(needle_angle)
    needle = s3d.loft(
        "compass_needle",
        s3d.at(s3d.rect(0.0025, 0.0025), on=s3d.Frame((cx - 0.040 * sa, -0.019, cz - 0.040 * ca), normal=(sa, 0, ca), up=(0, -1, 0))),
        s3d.at(s3d.rect(0.011, 0.0045),  on=s3d.Frame((cx,              -0.019, cz             ), normal=(sa, 0, ca), up=(0, -1, 0))),
        s3d.at(s3d.rect(0.0020, 0.0025), on=s3d.Frame((cx + 0.042 * sa, -0.019, cz + 0.042 * ca), normal=(sa, 0, ca), up=(0, -1, 0))),
    )
    # Center brass pivot cap pin
    pivot_cap = s3d.extrude(
        "compass_pivot_cap",
        s3d.circle(0.011),
        h=0.006,
        on=s3d.Frame((cx, -0.017, cz), normal=(0, -1, 0), up=(0, 0, 1)),
    )

    # 2. Top hinge barrel + open domed brass lid welded solidly to hinge, tilted ~16° backward (+Y) above case (+Z)
    hinge_y = -0.004
    hinge_z = cz + r_case - 0.001
    hinge_knuckle = s3d.extrude(
        "compass_hinge_barrel",
        s3d.circle(0.016),
        h=0.036,
        on=s3d.Frame((-0.018, hinge_y, hinge_z), normal=(1, 0, 0), up=(0, 0, 1)),
    )
    # Open circular brass lid tilted gently backward (+Y as z increases):
    # Tangent along lid radius from hinge = (0, +sin(tilt), +cos(tilt)), so inward front face normal = (0, -cos(tilt), +sin(tilt))!
    lid_tilt = math.radians(16.0)
    lid_ny = -math.cos(lid_tilt)
    lid_nz = +math.sin(lid_tilt)
    lid_cy = hinge_y + (r_case * 0.94) * math.sin(lid_tilt)
    lid_cz = hinge_z + (r_case * 0.94) * math.cos(lid_tilt)
    lid_frame = s3d.Frame((cx, lid_cy, lid_cz), normal=(0, lid_ny, lid_nz), up=(1, 0, 0))
    open_lid = s3d.loft(
        "compass_open_lid",
        s3d.at(s3d.circle(r_case * 1.92), on=s3d.Frame((cx, lid_cy - lid_ny * 0.006, lid_cz - lid_nz * 0.006), normal=(0, lid_ny, lid_nz), up=(1, 0, 0))),
        s3d.at(s3d.circle(r_case * 1.98), on=lid_frame),
        s3d.at(s3d.circle(r_case * 1.82), on=s3d.Frame((cx, lid_cy + lid_ny * 0.006, lid_cz + lid_nz * 0.006), normal=(0, lid_ny, lid_nz), up=(1, 0, 0))),
    )
    lid_rim = _ring_pipe(
        "compass_lid_rim",
        radius=r_case * 0.91,
        wire_d=0.010,
        center=(cx, lid_cy + lid_ny * 0.005, lid_cz + lid_nz * 0.005),
        axis="y",
        tilt_rad=-lid_tilt,
    )
    # Interior sight-mirror / engraved hairline disc inside the open lid
    lid_inset = s3d.extrude(
        "compass_lid_inset",
        s3d.circle(r_case * 1.62),
        h=0.003,
        on=s3d.Frame((cx, lid_cy + lid_ny * 0.004, lid_cz + lid_nz * 0.004), normal=(0, lid_ny, lid_nz), up=(1, 0, 0)),
    )

    # 3. Bottom brass winding crown stem & chunky lanyard/thumb ring around palm grip (z = -0.068 -> -0.024)
    crown_stem = s3d.loft(
        "compass_crown_stem",
        s3d.at(s3d.circle(0.017), on=s3d.Frame((cx, 0.0, cz - r_case + 0.002))),
        s3d.at(s3d.circle(0.014), on=s3d.Frame((cx, 0.0, cz - r_case - 0.012))),
        s3d.at(s3d.circle(0.022), on=s3d.Frame((cx, 0.0, cz - r_case - 0.018))),
        s3d.at(s3d.circle(0.018), on=s3d.Frame((cx, 0.0, cz - r_case - 0.024))),
    )
    thumb_ring = _ring_pipe(
        "compass_thumb_ring",
        radius=0.024,
        wire_d=0.009,
        center=(cx, 0.0, cz - r_case - 0.036),
        axis="y",
        n=16,
    )
    # Small side needle-lock brass latch button on +X flank
    lock_latch = s3d.extrude(
        "compass_lock_latch",
        s3d.circle(0.011),
        h=0.014,
        on=s3d.Frame((r_case - 0.002, 0.0, cz), normal=(1, 0, 0), up=(0, 0, 1)),
    )

    parts = [
        (case_body, "aged_brass"),
        (front_bezel, "aged_brass"),
        (dial_face, "ivory_dial"),
        (needle, "forged_iron"),
        (pivot_cap, "aged_brass"),
        (hinge_knuckle, "aged_brass"),
        (open_lid, "aged_brass"),
        (lid_rim, "aged_brass"),
        (lid_inset, "glass_lens"),
        (crown_stem, "aged_brass"),
        (thumb_ring, "aged_brass"),
        (lock_latch, "aged_brass"),
    ]
    return parts, 0.008


# ---------------------------------------------------------------------------
# 3. Hand-Forged Octagonal Iron Crowbar / Wrecking Bar (0.72 m overall, palm grip at z = 0)
#    Heavy octagonal wrought-iron bar with stitched leather mid-grip wrap,
#    sweeping curved gooseneck claw (-Y) with twin split nail-puller prongs (+Z),
#    and tapered forged chisel pry-tip at the butt (-Z).
# ---------------------------------------------------------------------------
def make_iron_crowbar() -> Tuple[List[Tuple[bpy.types.Object, str]], float]:
    s3d.empty_scene()
    s3d.units("m")
    s3d.facets(8)  # authentic octagonal forged bar stock!

    # 1. Straight octagonal wrought-iron main shaft (z = -0.15 -> +0.44)
    shaft_stations = [
        (-0.145, 0.024, 0.024),
        ( 0.000, 0.025, 0.025),
        (+0.220, 0.026, 0.026),
        (+0.415, 0.027, 0.027),
    ]
    shaft = s3d.loft(
        "crowbar_shaft",
        *[s3d.at(s3d.circle(wx), on=s3d.Frame((0.0, 0.0, z))) for z, wx, _ in shaft_stations],
    )
    s3d.displace(shaft, amount=0.0006, size=0.022, noise="perlin", octaves=2, seed=131)

    # 2. Stitched dark-leather grip wrap around palm region (z = -0.068 -> +0.088)
    s3d.facets(12)
    grip_wrap = s3d.loft(
        "crowbar_leather_grip",
        s3d.at(s3d.circle(0.029), on=s3d.Frame((0.0, 0.0, -0.068))),
        s3d.at(s3d.circle(0.032), on=s3d.Frame((0.0, 0.0, -0.056))),
        s3d.at(s3d.circle(0.031), on=s3d.Frame((0.0, 0.0,  0.000))),
        s3d.at(s3d.circle(0.032), on=s3d.Frame((0.0, 0.0, +0.076))),
        s3d.at(s3d.circle(0.029), on=s3d.Frame((0.0, 0.0, +0.088))),
    )
    grip_ring_bot = s3d.extrude("crowbar_grip_ring_bot", s3d.circle(0.034), h=0.007, on=s3d.Frame((0.0, 0.0, -0.070)))
    grip_ring_top = s3d.extrude("crowbar_grip_ring_top", s3d.circle(0.034), h=0.007, on=s3d.Frame((0.0, 0.0, +0.084)))

    # 3. Sweeping gooseneck hook bend curving forward (-Y) and back down (+Z = +0.41 -> +0.54 -> +0.43)
    s3d.facets(8)
    # Build smooth gooseneck arch from (0, 0, +0.41) curving over (0, -0.065, +0.525) down to (0, -0.125, +0.455)
    hook_frames = [
        # (y, z, tangent_y, tangent_z, width_x, thick)
        ( 0.000, +0.410,  0.00,  1.00, 0.027, 0.027),
        (-0.006, +0.455, -0.28,  0.96, 0.028, 0.026),
        (-0.024, +0.498, -0.68,  0.73, 0.030, 0.024),
        (-0.056, +0.524, -0.96,  0.28, 0.033, 0.022),
        (-0.092, +0.518, -0.92, -0.39, 0.036, 0.019),
        (-0.118, +0.490, -0.65, -0.76, 0.039, 0.016),
    ]
    gooseneck = s3d.loft(
        "crowbar_gooseneck",
        *[
            s3d.at(
                s3d.rect(wx, th, r=0.004),
                on=s3d.Frame((0.0, y, z), normal=(0.0, ty, tz), up=(1.0, 0.0, 0.0)),
            )
            for y, z, ty, tz, wx, th in hook_frames
        ],
    )
    # Split twin claw prongs with crisp central V-notch nail-puller!
    prongs = []
    for side, sx in (("left", -1.0), ("right", +1.0)):
        prong = s3d.loft(
            f"crowbar_claw_{side}",
            s3d.at(s3d.rect(0.016, 0.015, r=0.002), on=s3d.Frame((sx * 0.011, -0.114, +0.494), normal=(0.0, -0.62, -0.78), up=(1.0, 0.0, 0.0))),
            s3d.at(s3d.rect(0.015, 0.010, r=0.0015), on=s3d.Frame((sx * 0.0125, -0.130, +0.472), normal=(0.0, -0.52, -0.85), up=(1.0, 0.0, 0.0))),
            s3d.at(s3d.rect(0.011, 0.004, r=0.0008), on=s3d.Frame((sx * 0.0135, -0.141, +0.452), normal=(0.0, -0.42, -0.91), up=(1.0, 0.0, 0.0))),
        )
        prongs.append((prong, "honed_steel"))

    # 4. Flared forged chisel pry-tip at butt end (z = -0.140 -> -0.210, canted slightly forward -Y)
    chisel_tip = s3d.loft(
        "crowbar_chisel_tip",
        s3d.at(s3d.rect(0.024, 0.024, r=0.004), on=s3d.Frame((0.0,  0.000, -0.140))),
        s3d.at(s3d.rect(0.032, 0.014, r=0.003), on=s3d.Frame((0.0, -0.005, -0.175))),
        s3d.at(s3d.rect(0.037, 0.005, r=0.001), on=s3d.Frame((0.0, -0.013, -0.208))),
    )

    parts = [
        (shaft, "forged_iron"),
        (grip_wrap, "ribbed_leather"),
        (grip_ring_bot, "forged_iron"),
        (grip_ring_top, "forged_iron"),
        (gooseneck, "forged_iron"),
        *prongs,
        (chisel_tip, "honed_steel"),
    ]
    return parts, 0.010


# ---------------------------------------------------------------------------
# 4. Frontier Grubbing Mattock / Pick-Adze (0.86 m overall, palm grip at z = 0)
#    Stout straight oval oiled-ash haft (z = -0.18 -> +0.66), heavy forged-iron
#    central eye block, broad curved horizontal grubbing adze blade sweeping
#    forward-down (-Y), and flared vertical cutter/axe blade rearward (+Y).
# ---------------------------------------------------------------------------
def make_trench_mattock() -> Tuple[List[Tuple[bpy.types.Object, str]], float]:
    s3d.empty_scene()
    s3d.units("m")
    s3d.facets(14)

    # 1. Stout straight oval ash mattock haft (z = -0.18 -> +0.66, flared top eye seat)
    haft_stations = [
        (-0.180, 0.031, 0.044),
        (-0.080, 0.030, 0.042),
        ( 0.000, 0.030, 0.042),  # primary grip center
        (+0.220, 0.031, 0.044),
        (+0.460, 0.034, 0.049),
        (+0.585, 0.039, 0.056),  # flared mattock eye swell
        (+0.658, 0.041, 0.060),  # flush top of eye
    ]
    haft = s3d.loft(
        "mattock_haft",
        *[s3d.at(s3d.ellipse(wx, dy), on=s3d.Frame((0.0, 0.0, z))) for z, wx, dy in haft_stations],
    )
    eye_top = s3d.extrude(
        "mattock_eye_endgrain",
        s3d.ellipse(0.038, 0.057),
        h=0.010,
        taper=0.04,
        on=s3d.Frame((0.0, 0.0, 0.656)),
    )

    # 2. Heavy forged central eye socket collar (z = +0.588 -> +0.658)
    eye_block = s3d.loft(
        "mattock_eye_block",
        s3d.at(s3d.superellipse(0.056, 0.078, n=2.8), on=s3d.Frame((0.0, 0.0, 0.588))),
        s3d.at(s3d.superellipse(0.060, 0.084, n=2.8), on=s3d.Frame((0.0, 0.0, 0.624))),
        s3d.at(s3d.superellipse(0.058, 0.080, n=2.8), on=s3d.Frame((0.0, 0.0, 0.658))),
    )
    s3d.displace(eye_block, amount=0.0010, size=0.020, noise="perlin", octaves=2, seed=141)

    # 3. Broad curved horizontal grubbing adze blade sweeping forward & down (-Y: y = -0.032 -> -0.235)
    #    Wide along X (0.046 -> 0.098 m), thin along Z, curving downward like a real digging hoe/adze!
    adze_frames = [
        # (y, z, pitch_down_deg, width_x, thick_z)
        (-0.032, 0.625,  6.0, 0.048, 0.036),
        (-0.078, 0.618, 12.0, 0.056, 0.026),
        (-0.132, 0.602, 20.0, 0.074, 0.018),
        (-0.188, 0.578, 28.0, 0.090, 0.013),
        (-0.214, 0.563, 32.0, 0.095, 0.010),
    ]
    adze_body = s3d.loft(
        "mattock_adze_body",
        *[
            s3d.at(
                s3d.superellipse(wx, tz, n=2.8),
                on=s3d.Frame(
                    (0.0, y, z),
                    normal=(0.0, -math.cos(math.radians(pd)), -math.sin(math.radians(pd))),
                    up=(0.0, -math.sin(math.radians(pd)), math.cos(math.radians(pd))),
                ),
            )
            for y, z, pd, wx, tz in adze_frames
        ],
    )
    s3d.displace(adze_body, amount=0.0008, size=0.022, noise="perlin", octaves=2, seed=143)

    # Honed steel cutting bevel along the wide horizontal adze lip
    adze_bevel = s3d.loft(
        "mattock_adze_bevel",
        s3d.at(
            s3d.superellipse(0.095, 0.0105, n=2.6),
            on=s3d.Frame((0.0, -0.211, 0.565), normal=(0.0, -math.cos(math.radians(32)), -math.sin(math.radians(32))), up=(0.0, -math.sin(math.radians(32)), math.cos(math.radians(32)))),
        ),
        s3d.at(
            s3d.superellipse(0.098, 0.0032, n=2.4),
            on=s3d.Frame((0.0, -0.236, 0.549), normal=(0.0, -math.cos(math.radians(35)), -math.sin(math.radians(35))), up=(0.0, -math.sin(math.radians(35)), math.cos(math.radians(35)))),
        ),
    )

    # 4. Rear vertical cutter / root-axe blade (+Y: y = +0.032 -> +0.205)
    #    Tall along Z (0.044 -> 0.088 m), narrow along X (0.036 -> 0.003 m) — classic perpendicular mattock cutter!
    cutter_frames = [
        # (y, z, width_x, height_z)
        (+0.032, 0.625, 0.038, 0.048),
        (+0.078, 0.621, 0.026, 0.056),
        (+0.132, 0.612, 0.017, 0.072),
        (+0.178, 0.602, 0.011, 0.084),
    ]
    cutter_body = s3d.loft(
        "mattock_cutter_body",
        *[
            s3d.at(
                s3d.superellipse(wx, hz, n=2.6),
                on=s3d.Frame((0.0, y, z), normal=(0.0, 1.0, 0.0), up=(0.0, 0.0, 1.0)),
            )
            for y, z, wx, hz in cutter_frames
        ],
    )
    s3d.displace(cutter_body, amount=0.0008, size=0.022, noise="perlin", octaves=2, seed=145)

    cutter_bevel = s3d.loft(
        "mattock_cutter_bevel",
        s3d.at(s3d.superellipse(0.0115, 0.084, n=2.6), on=s3d.Frame((0.0, +0.175, 0.602), normal=(0.0, 1.0, 0.0), up=(0.0, 0.0, 1.0))),
        s3d.at(s3d.superellipse(0.0030, 0.090, n=2.4), on=s3d.Frame((0.0, +0.206, 0.596), normal=(0.0, 1.0, 0.0), up=(0.0, 0.0, 1.0))),
    )

    parts = [
        (haft, "oiled_hickory"),
        (eye_top, "end_grain_wood"),
        (eye_block, "forged_iron"),
        (adze_body, "forged_iron"),
        (adze_bevel, "honed_steel"),
        (cutter_body, "forged_iron"),
        (cutter_bevel, "honed_steel"),
    ]
    return parts, 0.012


BUILDERS = {
    "brass_spyglass": make_brass_spyglass,
    "pocket_compass": make_pocket_compass,
    "iron_crowbar": make_iron_crowbar,
    "trench_mattock": make_trench_mattock,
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
