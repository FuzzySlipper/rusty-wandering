#!/usr/bin/env python3
"""Build Wandering Years' Batch 6 held fieldcraft, camp & harbour tools (1820–1865)
using sand3d 1.7.0 in the canonical held frame:
  origin = palm grip center (0, 0, 0)
  Blender +Z -> glTF +Y = business end / top
  Blender -Y -> glTF +Z = working edge / front forward
  Blender +X -> glTF +X = right

Produces 4 glTF 2.0 GLBs:
  1. trench_spade.glb    - Strapped frontier digging spade (dished iron blade, foot treads, riveted straps, D-grip)
  2. wood_maul.glb       - Iron-banded hardwood splitting maul / beetle mallet (turned burl head, twin shrink-fit bands)
  3. harbour_gaff.glb    - Wrought-iron maritime boat-hook / harbour gaff (socketed spear-spike + curved ball-tip hook)
  4. brass_oil_flask.glb - Off-hand hammered copper & brass expedition oil flask (leather belly band, spout cap, ring)

Run via:
  PYTHONPATH=/home/agent/.local/lib/sand3d-py313 \\
    blender --background --python-use-system-env --python authoring/tools/held/build_fieldcraft_batch6.py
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
OUT_DIR = REPO_ROOT / "authoring" / "assets" / "held" / "batch6-fieldcraft"
TEX_DIR = OUT_DIR / "textures"
PROOF_DIR = OUT_DIR / "proofs"


def _ring_torus(name: str, radius: float, wire_d: float, center: Tuple[float, float, float], axis: str = "z") -> bpy.types.Object:
    """Build a crisp closed torus ring centered at `center`."""
    obj = s3d.torus(name, d=radius * 2.0, d_wire=wire_d)
    cx, cy, cz = center
    if axis == "y":
        obj.rotation_euler = (math.pi * 0.5, 0.0, 0.0)
        obj.location = (cx, cy + wire_d * 0.5, cz)
    elif axis == "x":
        obj.rotation_euler = (0.0, math.pi * 0.5, 0.0)
        obj.location = (cx - wire_d * 0.5, cy, cz)
    else:
        obj.location = (cx, cy, cz - wire_d * 0.5)
    return obj


# ---------------------------------------------------------------------------
# 1. 1840s Strapped Frontier Trench Spade (0.88 m overall, palm grip at z = 0)
#    Carved ash D-handle at butt (z = -0.24..-0.12), stout straight ash shaft
#    (z = -0.14..+0.44), riveted twin forged-iron Langet straps clamping the shaft,
#    broad subtly dished iron spade blade (+0.42..+0.65) with turned foot treads
#    and bright honed digging toe edge at +Z!
# ---------------------------------------------------------------------------
def make_trench_spade() -> Tuple[List[Tuple[bpy.types.Object, str]], float]:
    s3d.empty_scene()
    s3d.units("m")
    s3d.facets(14)

    # 1. Straight ash shaft centered around palm grip (z = -0.135 -> +0.435)
    shaft = s3d.loft(
        "spade_shaft",
        s3d.at(s3d.circle(0.036), on=s3d.Frame((0.0, 0.0, -0.135))),
        s3d.at(s3d.circle(0.034), on=s3d.Frame((0.0, 0.0,  0.000))),
        s3d.at(s3d.circle(0.034), on=s3d.Frame((0.0, 0.0, +0.260))),
        s3d.at(s3d.circle(0.036), on=s3d.Frame((0.0, 0.0, +0.435))),
    )

    # 2. Classic carved wooden D-grip handle at butt (z = -0.245 -> -0.125)
    d_collar = s3d.extrude("spade_d_collar", s3d.circle(0.041), h=0.018, on=s3d.Frame((0.0, 0.0, -0.144)))
    d_left = s3d.loft(
        "spade_d_arm_l",
        s3d.at(s3d.ellipse(0.018, 0.022), on=s3d.Frame((-0.014, 0.0, -0.138))),
        s3d.at(s3d.ellipse(0.016, 0.021), on=s3d.Frame((-0.044, 0.0, -0.172))),
        s3d.at(s3d.ellipse(0.016, 0.021), on=s3d.Frame((-0.052, 0.0, -0.232))),
    )
    d_right = s3d.loft(
        "spade_d_arm_r",
        s3d.at(s3d.ellipse(0.018, 0.022), on=s3d.Frame((+0.014, 0.0, -0.138))),
        s3d.at(s3d.ellipse(0.016, 0.021), on=s3d.Frame((+0.044, 0.0, -0.172))),
        s3d.at(s3d.ellipse(0.016, 0.021), on=s3d.Frame((+0.052, 0.0, -0.232))),
    )
    d_crossbar = s3d.extrude(
        "spade_d_crossbar",
        s3d.circle(0.024),
        h=0.114,
        on=s3d.Frame((-0.057, 0.0, -0.228), normal=(1, 0, 0), up=(0, 0, 1)),
    )

    # 3. Forged iron socket ferrule + twin riveted front/back langet straps (z = +0.28 -> +0.445)
    socket_collar = s3d.loft(
        "spade_socket",
        s3d.at(s3d.circle(0.039), on=s3d.Frame((0.0, 0.0, +0.365))),
        s3d.at(s3d.circle(0.042), on=s3d.Frame((0.0, 0.0, +0.415))),
        s3d.at(s3d.ellipse(0.046, 0.032), on=s3d.Frame((0.0, 0.0, +0.445))),
    )
    strap_front = s3d.extrude("spade_strap_f", s3d.rect(0.022, 0.005, r=0.0015), h=0.118, on=s3d.Frame((0.0, -0.019, +0.282)))
    strap_back = s3d.extrude("spade_strap_b", s3d.rect(0.022, 0.005, r=0.0015), h=0.118, on=s3d.Frame((0.0, +0.019, +0.282)))
    rivets = []
    for rz in (+0.302, +0.342, +0.382):
        rv = s3d.extrude(
            f"spade_rivet_{int(rz*1000)}",
            s3d.circle(0.009),
            h=0.046,
            on=s3d.Frame((0.0, -0.023, rz), normal=(0, 1, 0), up=(0, 0, 1)),
        )
        rivets.append((rv, "honed_steel"))

    # 4. Broad forged-iron slightly dished spade blade (z = +0.425 -> +0.625) + rolled top foot-tread lip
    #    Blade lies wide in X (0.176 m wide!), slight dish curving forward (-Y) along sides, slight forward scoop!
    blade_secs = []
    blade_stations = [
        # (z, half_w, y_center, dish_y, thick_y)
        (+0.425, 0.088, +0.002, 0.006, 0.0085),
        (+0.475, 0.086, +0.004, 0.008, 0.0075),
        (+0.545, 0.082, +0.003, 0.007, 0.0068),
        (+0.602, 0.072, -0.003, 0.005, 0.0058),
    ]
    for z, hw, yc, dy, th in blade_stations:
        # 5-point dished cross-section profile in XY plane (front -Y face concave slightly, back +Y convex)
        pts = [
            (-hw, yc - dy - th * 0.45),
            (-hw * 0.48, yc - dy * 0.25 - th * 0.5),
            (0.0, yc - th * 0.55),
            (+hw * 0.48, yc - dy * 0.25 - th * 0.5),
            (+hw, yc - dy - th * 0.45),
            (+hw, yc - dy + th * 0.45),
            (+hw * 0.48, yc - dy * 0.25 + th * 0.5),
            (0.0, yc + th * 0.55),
            (-hw * 0.48, yc - dy * 0.25 + th * 0.5),
            (-hw, yc - dy + th * 0.45),
        ]
        blade_secs.append(s3d.at(s3d.poly(pts), on=s3d.Frame((0.0, 0.0, z))))
    blade_body = s3d.loft("spade_blade_body", *blade_secs)
    s3d.displace(blade_body, amount=0.0007, size=0.025, noise="perlin", octaves=2, seed=161)

    # Honed steel curved digging toe bevel (z = +0.598 -> +0.646)
    bevel_secs = []
    for z, hw, yc, dy, th in [
        (+0.598, 0.073, -0.0025, 0.005, 0.0060),
        (+0.626, 0.056, -0.0070, 0.0035, 0.0035),
        (+0.646, 0.028, -0.0110, 0.0015, 0.0018),
    ]:
        pts = [
            (-hw, yc - dy - th * 0.45),
            (0.0, yc - th * 0.55),
            (+hw, yc - dy - th * 0.45),
            (+hw, yc - dy + th * 0.45),
            (0.0, yc + th * 0.55),
            (-hw, yc - dy + th * 0.45),
        ]
        bevel_secs.append(s3d.at(s3d.poly(pts), on=s3d.Frame((0.0, 0.0, z))))
    blade_bevel = s3d.loft("spade_blade_bevel", *bevel_secs)

    # Turned top foot-tread shoulders on left and right of socket (z = +0.422)
    tread_l = s3d.extrude("spade_tread_l", s3d.rect(0.068, 0.018, r=0.004), h=0.011, on=s3d.Frame((-0.056, -0.004, +0.420)))
    tread_r = s3d.extrude("spade_tread_r", s3d.rect(0.068, 0.018, r=0.004), h=0.011, on=s3d.Frame((+0.056, -0.004, +0.420)))
    # Central reinforcing rib ridge running from socket partway down blade
    center_rib = s3d.loft(
        "spade_center_rib",
        s3d.at(s3d.ellipse(0.030, 0.022), on=s3d.Frame((0.0, +0.003, +0.422))),
        s3d.at(s3d.ellipse(0.022, 0.016), on=s3d.Frame((0.0, +0.004, +0.485))),
        s3d.at(s3d.ellipse(0.010, 0.008), on=s3d.Frame((0.0, +0.003, +0.540))),
    )

    parts = [
        (shaft, "oiled_hickory"),
        (d_collar, "forged_iron"),
        (d_left, "oiled_hickory"),
        (d_right, "oiled_hickory"),
        (d_crossbar, "oiled_hickory"),
        (socket_collar, "forged_iron"),
        (strap_front, "forged_iron"),
        (strap_back, "forged_iron"),
        *rivets,
        (blade_body, "forged_iron"),
        (blade_bevel, "honed_steel"),
        (tread_l, "forged_iron"),
        (tread_r, "forged_iron"),
        (center_rib, "forged_iron"),
    ]
    return parts, 0.012


# ---------------------------------------------------------------------------
# 2. 1840s Iron-Banded Hardwood Splitting Maul / Beetle Mallet (0.82 m overall)
#    Stout oval ash haft (z = -0.17 -> +0.635), chunky turned hardwood burl
#    barrel head (axis along Y, diameter 0.126 m, length 0.22 m) bound by twin
#    heavy forged-iron shrink-fit iron bands near each striking face!
# ---------------------------------------------------------------------------
def make_wood_maul() -> Tuple[List[Tuple[bpy.types.Object, str]], float]:
    s3d.empty_scene()
    s3d.units("m")
    s3d.facets(16)

    # 1. Stout oval ash haft (z = -0.175 -> +0.642)
    haft_stations = [
        (-0.175, 0.032, 0.044),  # flared palm-stop swell
        (-0.115, 0.029, 0.040),
        ( 0.000, 0.029, 0.040),  # grip center
        (+0.220, 0.030, 0.042),
        (+0.450, 0.033, 0.047),
        (+0.530, 0.036, 0.052),  # eye seat swell
        (+0.638, 0.038, 0.054),  # top protruding tenon
    ]
    haft = s3d.loft(
        "maul_haft",
        *[s3d.at(s3d.ellipse(wx, dy), on=s3d.Frame((0.0, 0.0, z))) for z, wx, dy in haft_stations],
    )
    eye_wedge_wood = s3d.extrude("maul_eye_endgrain", s3d.ellipse(0.036, 0.052), h=0.012, taper=0.06, on=s3d.Frame((0.0, 0.0, +0.634)))
    iron_wedge = s3d.extrude("maul_eye_wedge", s3d.rect(0.006, 0.034, r=0.001), h=0.015, on=s3d.Frame((0.0, 0.0, +0.633)))

    # 2. Heavy turned hardwood barrel head centered at z = +0.576, axis along Y (-0.114 -> +0.114)
    hz = 0.576
    head_stations = [
        (-0.116, 0.104),  # slightly chamfered front face
        (-0.106, 0.116),
        (-0.062, 0.128),  # barrel belly swell
        ( 0.000, 0.132),  # stout center waist
        (+0.062, 0.128),
        (+0.106, 0.116),
        (+0.116, 0.104),  # slightly chamfered rear face
    ]
    barrel_head = s3d.loft(
        "maul_barrel_head",
        *[s3d.at(s3d.circle(d), on=s3d.Frame((0.0, y, hz), normal=(0, 1, 0), up=(0, 0, 1))) for y, d in head_stations],
    )
    s3d.displace(barrel_head, amount=0.0012, size=0.025, noise="perlin", octaves=2, seed=171)

    # Distinct battered end-grain striking face caps on front (-Y) and back (+Y)
    face_f = s3d.extrude("maul_face_front", s3d.circle(0.100), h=0.006, on=s3d.Frame((0.0, -0.118, hz), normal=(0, 1, 0), up=(0, 0, 1)))
    face_b = s3d.extrude("maul_face_back", s3d.circle(0.100), h=0.006, on=s3d.Frame((0.0, +0.112, hz), normal=(0, 1, 0), up=(0, 0, 1)))

    # 3. Four heavy shrink-fit forged-iron retaining bands (inner & outer pair on each end!) + bottom collar
    bands = []
    for idx, (y0, y1, d0, d1) in enumerate([
        (-0.105, -0.081, 0.124, 0.131),
        (-0.070, -0.050, 0.133, 0.136),
        (+0.050, +0.070, 0.136, 0.133),
        (+0.081, +0.105, 0.131, 0.124),
    ]):
        band = s3d.loft(
            f"maul_iron_band_{idx}",
            s3d.at(s3d.circle(d0), on=s3d.Frame((0.0, y0, hz), normal=(0, 1, 0), up=(0, 0, 1))),
            s3d.at(s3d.circle(d1), on=s3d.Frame((0.0, y1, hz), normal=(0, 1, 0), up=(0, 0, 1))),
        )
        s3d.displace(band, amount=0.0007, size=0.018, noise="perlin", octaves=2, seed=173 + idx)
        bands.append((band, "forged_iron"))

    neck_collar = s3d.extrude("maul_neck_collar", s3d.ellipse(0.044, 0.058), h=0.016, on=s3d.Frame((0.0, 0.0, +0.502)))

    parts = [
        (haft, "oiled_hickory"),
        (eye_wedge_wood, "end_grain_wood"),
        (iron_wedge, "forged_iron"),
        (barrel_head, "oiled_hickory"),
        (face_f, "end_grain_wood"),
        (face_b, "end_grain_wood"),
        *bands,
        (neck_collar, "forged_iron"),
    ]
    return parts, 0.012


# ---------------------------------------------------------------------------
# 3. 1840s Maritime Harbour Boat-Hook / Gaff (1.08 m overall, palm grip at z = 0)
#    Stout oiled-ash pole (z = -0.32 -> +0.58) with stitched leather grip wrap,
#    iron butt ferrule, riveted conical wrought-iron socket head splitting into
#    a tapered forward thrust-spike (+Z up to +0.76) AND a sweeping curved side
#    boat-hook (-Y) tipped with a forged protective ball knob!
# ---------------------------------------------------------------------------
def make_harbour_gaff() -> Tuple[List[Tuple[bpy.types.Object, str]], float]:
    s3d.empty_scene()
    s3d.units("m")
    s3d.facets(14)

    # 1. Straight round ash boat-hook pole (z = -0.32 -> +0.56)
    pole = s3d.loft(
        "gaff_pole",
        s3d.at(s3d.circle(0.032), on=s3d.Frame((0.0, 0.0, -0.320))),
        s3d.at(s3d.circle(0.033), on=s3d.Frame((0.0, 0.0,  0.000))),
        s3d.at(s3d.circle(0.034), on=s3d.Frame((0.0, 0.0, +0.340))),
        s3d.at(s3d.circle(0.033), on=s3d.Frame((0.0, 0.0, +0.560))),
    )
    # Stitched leather grip sleeve around palm origin (z = -0.085 -> +0.095)
    grip_wrap = s3d.loft(
        "gaff_leather_grip",
        s3d.at(s3d.circle(0.036), on=s3d.Frame((0.0, 0.0, -0.085))),
        s3d.at(s3d.circle(0.039), on=s3d.Frame((0.0, 0.0, -0.072))),
        s3d.at(s3d.circle(0.038), on=s3d.Frame((0.0, 0.0,  0.000))),
        s3d.at(s3d.circle(0.039), on=s3d.Frame((0.0, 0.0, +0.082))),
        s3d.at(s3d.circle(0.036), on=s3d.Frame((0.0, 0.0, +0.095))),
    )
    butt_cap = s3d.loft(
        "gaff_butt_ferrule",
        s3d.at(s3d.circle(0.035), on=s3d.Frame((0.0, 0.0, -0.295))),
        s3d.at(s3d.circle(0.036), on=s3d.Frame((0.0, 0.0, -0.322))),
        s3d.at(s3d.circle(0.022), on=s3d.Frame((0.0, 0.0, -0.336))),
    )

    # 2. Riveted forged-iron conical socket head (z = +0.485 -> +0.620)
    socket = s3d.loft(
        "gaff_iron_socket",
        s3d.at(s3d.circle(0.037), on=s3d.Frame((0.0, 0.0, +0.485))),
        s3d.at(s3d.circle(0.041), on=s3d.Frame((0.0, 0.0, +0.502))),
        s3d.at(s3d.circle(0.038), on=s3d.Frame((0.0, 0.0, +0.568))),
        s3d.at(s3d.circle(0.031), on=s3d.Frame((0.0, 0.0, +0.618))),
    )
    socket_rivet = s3d.extrude(
        "gaff_socket_rivet",
        s3d.circle(0.009),
        h=0.046,
        on=s3d.Frame((-0.023, 0.0, +0.525), normal=(1, 0, 0), up=(0, 0, 1)),
    )

    # 3. Forward forged thrusting pike-spike (+Z = +0.610 -> +0.765) with blunt ball-tip or spear point
    pike_spike = s3d.loft(
        "gaff_pike_spike",
        s3d.at(s3d.circle(0.029), on=s3d.Frame((0.0, 0.0, +0.610))),
        s3d.at(s3d.circle(0.022), on=s3d.Frame((0.0, 0.0, +0.675))),
        s3d.at(s3d.circle(0.015), on=s3d.Frame((0.0, 0.0, +0.735))),
        s3d.at(s3d.circle(0.007), on=s3d.Frame((0.0, 0.0, +0.762))),
    )
    # Traditional blunt forged maritime pushing knob near tip (keeps the silhouette unmistakably boat-hook, not spear!)
    pike_knob = s3d.loft(
        "gaff_pike_knob",
        s3d.at(s3d.circle(0.014), on=s3d.Frame((0.0, 0.0, +0.742))),
        s3d.at(s3d.circle(0.023), on=s3d.Frame((0.0, 0.0, +0.754))),
        s3d.at(s3d.circle(0.020), on=s3d.Frame((0.0, 0.0, +0.765))),
        s3d.at(s3d.circle(0.009), on=s3d.Frame((0.0, 0.0, +0.771))),
    )

    # 4. Sweeping forged side boat-hook arcing out toward -Y and curling cleanly back down toward -Z!
    hook_frames = [
        # (y, z, ty, tz, diam)
        (-0.006, +0.598, -0.78, +0.62, 0.025),
        (-0.044, +0.624, -0.98, +0.20, 0.022),
        (-0.086, +0.622, -0.92, -0.38, 0.020),
        (-0.116, +0.594, -0.45, -0.89, 0.018),
        (-0.118, +0.556, +0.28, -0.96, 0.016),
        (-0.098, +0.530, +0.78, -0.62, 0.015),
    ]
    boat_hook = s3d.loft(
        "gaff_side_hook",
        *[
            s3d.at(
                s3d.circle(d),
                on=s3d.Frame((0.0, y, z), normal=(0.0, ty, tz), up=(1.0, 0.0, 0.0)),
            )
            for y, z, ty, tz, d in hook_frames
        ],
    )
    hook_tip_ball = s3d.loft(
        "gaff_hook_ball",
        s3d.at(s3d.circle(0.014), on=s3d.Frame((0.0, -0.100, +0.532), normal=(0.0, 0.78, -0.62), up=(1.0, 0.0, 0.0))),
        s3d.at(s3d.circle(0.023), on=s3d.Frame((0.0, -0.091, +0.525), normal=(0.0, 0.78, -0.62), up=(1.0, 0.0, 0.0))),
        s3d.at(s3d.circle(0.018), on=s3d.Frame((0.0, -0.084, +0.520), normal=(0.0, 0.78, -0.62), up=(1.0, 0.0, 0.0))),
        s3d.at(s3d.circle(0.008), on=s3d.Frame((0.0, -0.080, +0.517), normal=(0.0, 0.78, -0.62), up=(1.0, 0.0, 0.0))),
    )
    # Small opposite-side iron mooring eye loop (+Y) for balanced harbor-tool silhouette
    rear_eye = _ring_torus("gaff_rear_eye", radius=0.016, wire_d=0.007, center=(0.0, +0.025, +0.585), axis="x")

    parts = [
        (pole, "oiled_hickory"),
        (grip_wrap, "ribbed_leather"),
        (butt_cap, "forged_iron"),
        (socket, "forged_iron"),
        (socket_rivet, "honed_steel"),
        (pike_spike, "honed_steel"),
        (pike_knob, "forged_iron"),
        (boat_hook, "forged_iron"),
        (hook_tip_ball, "honed_steel"),
        (rear_eye, "forged_iron"),
    ]
    return parts, 0.012


# ---------------------------------------------------------------------------
# 4. 1840s Hammered Copper & Brass Expedition Oil Flask (0.21 m tall, grip at z = 0)
#    Off-hand camp/lantern-refill vessel:
#    - Flattened pear/teardrop hammered-copper body (wide in X = 0.118m, flat in Y = 0.056m)
#      so front (-Y) and back (+Y) orthographic views paint rich hammered embossing cleanly!
#    - Stitched dark-leather belly wrap band with brass buckle studs
#    - Stepped aged-brass shoulder collar, tapered pouring spout, hinged flip-cap
#    - Side brass finger-ring handle at (+X) + palm grip centered cleanly around lower body/neck
# ---------------------------------------------------------------------------
def make_brass_oil_flask() -> Tuple[List[Tuple[bpy.types.Object, str]], float]:
    s3d.empty_scene()
    s3d.units("m")
    s3d.facets(20)

    # 1. Hammered copper flattened pear-shaped flask body (z = -0.072 -> +0.068)
    body_stations = [
        # (z, width_x, depth_y)
        (-0.074, 0.066, 0.036),  # flat brass-rimmed base
        (-0.062, 0.096, 0.048),
        (-0.032, 0.116, 0.056),  # wide lower belly
        ( 0.000, 0.114, 0.055),  # palm grip center
        (+0.030, 0.098, 0.049),
        (+0.054, 0.068, 0.039),
        (+0.068, 0.044, 0.032),  # shoulder tapering into brass neck
    ]
    flask_body = s3d.loft(
        "flask_copper_body",
        *[s3d.at(s3d.ellipse(wx, dy), on=s3d.Frame((0.0, 0.0, z))) for z, wx, dy in body_stations],
    )
    s3d.displace(flask_body, amount=0.0008, size=0.018, noise="perlin", octaves=2, seed=181)

    # Raised brass bottom foot rim & embossed center medallion boss on front (-Y) and back (+Y)
    base_rim = s3d.loft(
        "flask_base_rim",
        s3d.at(s3d.ellipse(0.072, 0.040), on=s3d.Frame((0.0, 0.0, -0.078))),
        s3d.at(s3d.ellipse(0.076, 0.042), on=s3d.Frame((0.0, 0.0, -0.072))),
        s3d.at(s3d.ellipse(0.070, 0.039), on=s3d.Frame((0.0, 0.0, -0.066))),
    )
    # Stitched dark-leather waist wrap around belly (z = -0.026 -> +0.022)
    leather_band = s3d.loft(
        "flask_leather_band",
        s3d.at(s3d.ellipse(0.119, 0.059), on=s3d.Frame((0.0, 0.0, -0.026))),
        s3d.at(s3d.ellipse(0.121, 0.060), on=s3d.Frame((0.0, 0.0, -0.002))),
        s3d.at(s3d.ellipse(0.113, 0.056), on=s3d.Frame((0.0, 0.0, +0.022))),
    )
    # Front embossed brass medallion badge centered above leather band
    medallion_f = s3d.extrude(
        "flask_medallion_f",
        s3d.circle(0.032),
        h=0.005,
        on=s3d.Frame((0.0, -0.029, -0.002), normal=(0, -1, 0), up=(0, 0, 1)),
    )
    medallion_b = s3d.extrude(
        "flask_medallion_b",
        s3d.circle(0.032),
        h=0.005,
        on=s3d.Frame((0.0, +0.029, -0.002), normal=(0, 1, 0), up=(0, 0, 1)),
    )

    # 2. Stepped brass shoulder collar, slender curved pouring nozzle & stopper cap (z = +0.064 -> +0.140)
    neck_collar = s3d.loft(
        "flask_neck_collar",
        s3d.at(s3d.ellipse(0.049, 0.036), on=s3d.Frame((0.0, 0.0, +0.062))),
        s3d.at(s3d.circle(0.036), on=s3d.Frame((0.0, 0.0, +0.076))),
        s3d.at(s3d.circle(0.040), on=s3d.Frame((0.0, 0.0, +0.084))),
        s3d.at(s3d.circle(0.032), on=s3d.Frame((0.0, 0.0, +0.092))),
    )
    spout = s3d.loft(
        "flask_brass_spout",
        s3d.at(s3d.circle(0.028), on=s3d.Frame((0.0, 0.0, +0.088))),
        s3d.at(s3d.circle(0.023), on=s3d.Frame((0.0, 0.0, +0.114))),
        s3d.at(s3d.circle(0.026), on=s3d.Frame((0.0, 0.0, +0.120))),
        s3d.at(s3d.circle(0.020), on=s3d.Frame((0.0, 0.0, +0.128))),
    )
    stopper_cap = s3d.loft(
        "flask_stopper_cap",
        s3d.at(s3d.circle(0.024), on=s3d.Frame((0.0, 0.0, +0.124))),
        s3d.at(s3d.circle(0.026), on=s3d.Frame((0.0, 0.0, +0.134))),
        s3d.at(s3d.circle(0.014), on=s3d.Frame((0.0, 0.0, +0.142))),
    )

    # 3. Pair of classic side lanyard suspension rings at shoulders (-X and +X) + thumb-lever lug
    ring_l = _ring_torus("flask_ring_l", radius=0.015, wire_d=0.006, center=(-0.052, 0.0, +0.056), axis="y")
    ring_r = _ring_torus("flask_ring_r", radius=0.015, wire_d=0.006, center=(+0.052, 0.0, +0.056), axis="y")
    lug_l = s3d.extrude("flask_lug_l", s3d.circle(0.013), h=0.016, on=s3d.Frame((-0.044, 0.0, +0.056), normal=(1, 0, 0), up=(0, 0, 1)))
    lug_r = s3d.extrude("flask_lug_r", s3d.circle(0.013), h=0.016, on=s3d.Frame((+0.028, 0.0, +0.056), normal=(1, 0, 0), up=(0, 0, 1)))
    # Small hinged brass thumb-lever bar next to spout for authentic 1840s flask silhouette!
    thumb_lever = s3d.loft(
        "flask_thumb_lever",
        s3d.at(s3d.rect(0.008, 0.006, r=0.0015), on=s3d.Frame((+0.014, 0.0, +0.118))),
        s3d.at(s3d.rect(0.010, 0.007, r=0.0015), on=s3d.Frame((+0.032, 0.0, +0.106))),
        s3d.at(s3d.rect(0.012, 0.008, r=0.002),  on=s3d.Frame((+0.034, 0.0, +0.090))),
    )

    parts = [
        (flask_body, "aged_copper"),
        (base_rim, "aged_brass"),
        (leather_band, "ribbed_leather"),
        (medallion_f, "aged_brass"),
        (medallion_b, "aged_brass"),
        (neck_collar, "aged_brass"),
        (spout, "aged_brass"),
        (stopper_cap, "aged_brass"),
        (ring_l, "aged_brass"),
        (ring_r, "aged_brass"),
        (lug_l, "aged_brass"),
        (lug_r, "aged_brass"),
        (thumb_lever, "aged_brass"),
    ]
    return parts, 0.008


BUILDERS = {
    "trench_spade": make_trench_spade,
    "wood_maul": make_wood_maul,
    "harbour_gaff": make_harbour_gaff,
    "brass_oil_flask": make_brass_oil_flask,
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
