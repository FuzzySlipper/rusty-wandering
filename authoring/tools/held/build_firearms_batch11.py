#!/usr/bin/env python3
"""Build Wandering Years' Batch 11 Specialty & Transitional 19th-Century Firearms
using sand3d 1.7.0 in the canonical held frame:
  origin = right hand palm grip on pistol grip / rifle wrist (0, 0, 0)
  Blender +Z -> glTF +Y = barrel / muzzle forward (maps to FPS -Z downrange!)
  Blender -Y -> glTF +Z = top of barrel / sights / hammer spur (maps to FPS +Y up!)
  Blender +X -> glTF +X = right side of gun (lockplate, hammer, frizzen, patchbox)

Batch 11 Lineup (4 rigged specialty & transitional 19th-century firearms):
  1. coach_gun.glb       - 1850s Side-by-Side Percussion Coach Gun (~0.82 m)
                           (short stubby twin 12-gauge browned hollow-bore barrels, broad center rib &
                            brass bead, checkered pistol-grip walnut stock & compact splinter forend,
                            twin back-action percussion locks + animated twin dolphin hammers + twin
                            triggers, and short wooden ramrod that tamps both hollow bores!)
  2. breech_carbine.glb  - 1850s Falling-Block Breech-Loading Percussion Carbine (~0.96 m, Sharps-style)
                           (chunky slab-sided case-hardened steel receiver with real open breech mortise,
                            ANIMATED looped under-lever trigger guard (`bone_breech_lever`) + vertical
                            sliding steel breech block (`bone_breech_block`) dropping open in `reload_ram`
                            to expose the dark rear chamber, side percussion hammer + tape-primer boss,
                            left brass saddle ring & bar, folding ladder rear sight, single-band short
                            walnut forend, and walnut stock with scalloped brass patchbox — NO ramrod!)
  3. dueling_pistol.glb  - 1820s Gentleman's Saw-Handle Flintlock Dueling Pistol (~0.41 m, Manton-style)
                           (long slender full-octagonal browned hollow-bore barrel, hooked saw-handle
                            checkered English walnut grip with flared silver pommel cap, spurred hair-
                            trigger guard, engraved flintlock + animated gooseneck cock & flint + steel
                            frizzen, silver nosecap & escutcheon, and horn/brass-tipped ebony ramrod!)
  4. revolving_rifle.glb - 1855s Sidehammer Revolving Percussion Rifle (~1.08 m, Colt Root-style)
                           (tarnished-brass solid-frame receiver with top strap, protective side flash
                            shield & scrolled forward finger-spur brass trigger guard, ANIMATED 5-chamber
                            fluted steel revolving cylinder rotating 72 deg on `cock`, external right
                            sidehammer, hinged creeping under-barrel loading lever beneath short walnut
                            forend, octagonal-to-round blued barrel, and walnut stock with crescent brass butt!)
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

import firearm_rig as frig  # noqa: E402
from build_firearms_batch8 import _box_part, _hollow_barrel  # noqa: E402


REPO_ROOT = THIS_DIR.parents[2]
OUT_DIR = REPO_ROOT / "authoring" / "assets" / "held" / "batch11-firearms"
TEX_DIR = OUT_DIR / "textures"
PROOF_DIR = OUT_DIR / "proofs"


# ---------------------------------------------------------------------------
# 1. 1850s Side-by-Side Percussion Coach Gun (~0.82 m overall, wrist grip at 0,0,0)
#    Reference: 14_firearms_specialty_transitional.jpg top-left
#      - Stubby, punchy twin 12-gauge hollow-bore browned barrels (+0.092 -> +0.545)
#      - Checkered pistol-grip dark walnut stock with slight downward grip swell & steel buttplate
#      - Compact splinter forend (+0.165 -> +0.340) + twin back-action locks & twin dolphin hammers
#      - Twin triggers in an oval engraved steel trigger guard
#      - Short brass-tipped wooden ramrod tucked under the barrels (`bone_ramrod`)
# ---------------------------------------------------------------------------
def make_coach_gun() -> Tuple[List[Tuple[bpy.types.Object, str]], float, frig.FirearmRigSpec]:
    s3d.empty_scene()
    s3d.units("m")
    s3d.facets(14)

    part_bones: Dict[str, str] = {}
    bore_y = -0.044
    ramrod_y = -0.013
    muzzle_z = +0.545
    half_x = 0.0145  # bold side-by-side 12-gauge twin bores!

    # 1. Walnut shotgun buttstock with subtle pistol-grip curve + compact splinter forend
    stock_stations = [
        (-0.272, +0.056, 0.043, 0.118, 2.4),  # full shotgun heel-to-toe buttstock
        (-0.200, +0.043, 0.043, 0.096, 2.4),
        (-0.128, +0.029, 0.041, 0.072, 2.4),
        (-0.062, +0.015, 0.037, 0.048, 2.3),
        (-0.018, +0.008, 0.036, 0.042, 2.3),  # pistol-grip wrist swell
        (+0.006,  0.000, 0.035, 0.038, 2.3),  # palm grip (origin!)
        (+0.050, -0.014, 0.044, 0.043, 2.6),  # wide double-lock breech transition
        (+0.112, -0.022, 0.054, 0.045, 2.8),  # wide twin lock mortise
        (+0.178, -0.023, 0.050, 0.036, 2.7),  # splinter forend root
        (+0.265, -0.023, 0.045, 0.029, 2.6),  # tapered splinter forend
        (+0.342, -0.025, 0.036, 0.021, 2.4),  # classic rounded splinter tip
    ]
    stock = s3d.loft(
        "coach_walnut_stock",
        *[s3d.at(s3d.superellipse(wx, hy, n=sn), on=s3d.Frame((0.0, y, z))) for z, y, wx, hy, sn in stock_stations],
    )
    # Subtle curved pistol-grip swell under the wrist (matching top-left concept silhouette)
    grip_knob = s3d.loft(
        "coach_grip_knob",
        s3d.at(s3d.superellipse(0.035, 0.032, n=2.2), on=s3d.Frame((0.0, +0.010, -0.012))),
        s3d.at(s3d.superellipse(0.033, 0.030, n=2.2), on=s3d.Frame((0.0, +0.024, -0.030))),
        s3d.at(s3d.superellipse(0.025, 0.022, n=2.1), on=s3d.Frame((0.0, +0.032, -0.044))),
    )
    buttplate = s3d.loft(
        "coach_steel_buttplate",
        s3d.at(s3d.superellipse(0.044, 0.120, n=2.5), on=s3d.Frame((0.0, +0.056, -0.268))),
        s3d.at(s3d.superellipse(0.045, 0.122, n=2.5), on=s3d.Frame((0.0, +0.056, -0.279))),
        s3d.at(s3d.superellipse(0.038, 0.114, n=2.4), on=s3d.Frame((0.0, +0.056, -0.285))),
    )
    butt_swivel_stud = _box_part("coach_butt_stud", center=(0.0, +0.076, -0.175), size=(0.009, 0.016, 0.014))
    forend_tip_cap = s3d.loft(
        "coach_forend_tip",
        s3d.at(s3d.superellipse(0.037, 0.022, n=2.4), on=s3d.Frame((0.0, -0.025, +0.336))),
        s3d.at(s3d.superellipse(0.026, 0.016, n=2.2), on=s3d.Frame((0.0, -0.026, +0.354))),
    )
    wedge_esc = _box_part("coach_wedge_escutcheon", center=(0.0, -0.025, +0.258), size=(0.049, 0.008, 0.018))

    # 2. Stubby Heavy Twin 12-Gauge Side-by-Side Hollow-Bore Barrels (+0.092 -> +0.545)
    barrel_stations = [
        (+0.092, 0.0156, 0, 16),  # chunky 12-gauge twin breeches
        (+0.230, 0.0148, 0, 16),
        (+0.390, 0.0144, 0, 16),
        (muzzle_z, 0.0142, 0, 16),  # gaping twin coach-gun muzzles!
    ]
    barrel_r, bore_liner_r = _hollow_barrel("coach_barrel_r", barrel_stations, y_center=bore_y, bore_radius=0.0102, bore_depth=0.220, x_center=+half_x)
    barrel_l, bore_liner_l = _hollow_barrel("coach_barrel_l", barrel_stations, y_center=bore_y, bore_radius=0.0102, bore_depth=0.220, x_center=-half_x)

    top_rib = s3d.extrude("coach_top_rib", s3d.rect(0.013, 0.0085, r=0.0015), h=0.452, on=s3d.Frame((0.0, bore_y - 0.011, +0.093)))
    under_rib = s3d.extrude("coach_under_rib", s3d.rect(0.014, 0.013, r=0.002), h=0.198, on=s3d.Frame((0.0, bore_y + 0.016, +0.344)))
    breech_tang = s3d.loft(
        "coach_breech_tang",
        s3d.at(s3d.rect(0.020, 0.006, r=0.001), on=s3d.Frame((0.0, -0.048, +0.095))),
        s3d.at(s3d.rect(0.015, 0.005, r=0.001), on=s3d.Frame((0.0, -0.036, +0.056))),
        s3d.at(s3d.rect(0.011, 0.004, r=0.001), on=s3d.Frame((0.0, -0.020, +0.018))),
    )
    front_bead = s3d.loft(
        "coach_front_bead",
        s3d.at(s3d.circle(0.0050), on=s3d.Frame((0.0, bore_y - 0.014, +0.528), normal=(0, -1, 0), up=(1, 0, 0))),
        s3d.at(s3d.circle(0.0038), on=s3d.Frame((0.0, bore_y - 0.020, +0.528), normal=(0, -1, 0), up=(1, 0, 0))),
    )

    # 3. Under-rib Ramrod Pipes
    pipe_rear = s3d.extrude("coach_pipe_rear", s3d.circle(0.0150), h=0.026, on=s3d.Frame((0.0, ramrod_y, +0.356)))
    pipe_front = s3d.extrude("coach_pipe_front", s3d.circle(0.0145), h=0.024, on=s3d.Frame((0.0, ramrod_y, +0.478)))

    # 4. Oval Engraved Steel Trigger Guard Bow framing twin triggers
    guard_frames = [
        (-0.012, +0.010, +0.92, -0.39, 0.014, 0.0050),
        (+0.024, -0.002, +0.92, +0.39, 0.014, 0.0050),
        (+0.044, +0.022, +0.82, +0.57, 0.015, 0.0050),
        (+0.092, +0.031, +1.00,  0.00, 0.015, 0.0050),
        (+0.132, +0.018, +0.74, -0.67, 0.015, 0.0050),
        (+0.148, -0.005, +0.88, -0.47, 0.014, 0.0050),
        (+0.178, -0.007, +1.00,  0.00, 0.013, 0.0050),
    ]
    trigger_guard = s3d.loft(
        "coach_trigger_guard",
        *[
            s3d.at(s3d.rect(wx, th, r=0.0012), on=s3d.Frame((0.0, y, z), normal=(0.0, ty, tz), up=(1.0, 0.0, 0.0)))
            for z, y, tz, ty, wx, th in guard_frames
        ],
    )

    # 5. TWIN Back-Action Percussion Locks (+X right, -X left) + Animated Twin Dolphin Hammers!
    twin_parts: List[Tuple[bpy.types.Object, str]] = []
    lock_x_abs = 0.0272
    hammer_r_pivot = (+lock_x_abs + 0.0055, -0.024, +0.096)
    hammer_l_pivot = (-lock_x_abs - 0.0055, -0.024, +0.096)

    for side_tag, sgn, bname in (("r", +1.0, "bone_hammer"), ("l", -1.0, "bone_hammer_l")):
        lx = sgn * lock_x_abs
        hx = sgn * (lock_x_abs + 0.0080)
        lp = s3d.loft(
            f"coach_lockplate_{side_tag}",
            s3d.at(s3d.rect(0.0056, 0.014, r=0.002), on=s3d.Frame((lx, -0.022, +0.044))),
            s3d.at(s3d.rect(0.0062, 0.029, r=0.003), on=s3d.Frame((lx, -0.023, +0.084))),
            s3d.at(s3d.rect(0.0062, 0.025, r=0.003), on=s3d.Frame((lx, -0.024, +0.130))),
            s3d.at(s3d.rect(0.0052, 0.016, r=0.002), on=s3d.Frame((lx, -0.025, +0.158))),
        )
        bol = s3d.extrude(
            f"coach_bolster_{side_tag}",
            s3d.circle(0.0195),
            h=0.018,
            on=s3d.Frame((sgn * 0.018, bore_y - 0.001, +0.118), normal=(sgn, 0, 0), up=(0, 0, 1)),
        )
        nip_x = sgn * (lock_x_abs + 0.0055)
        nip = s3d.loft(
            f"coach_nipple_{side_tag}",
            s3d.at(s3d.circle(0.0088), on=s3d.Frame((nip_x, bore_y - 0.010, +0.118), normal=(0, -0.96, -0.28), up=(1, 0, 0))),
            s3d.at(s3d.circle(0.0066), on=s3d.Frame((nip_x, bore_y - 0.020, +0.115), normal=(0, -0.96, -0.28), up=(1, 0, 0))),
        )
        cap = s3d.loft(
            f"coach_cap_{side_tag}",
            s3d.at(s3d.circle(0.0080), on=s3d.Frame((nip_x, bore_y - 0.019, +0.115), normal=(0, -0.96, -0.28), up=(1, 0, 0))),
            s3d.at(s3d.circle(0.0074), on=s3d.Frame((nip_x, bore_y - 0.026, +0.113), normal=(0, -0.96, -0.28), up=(1, 0, 0))),
        )
        hboss = s3d.extrude(
            f"coach_hammer_boss_{side_tag}",
            s3d.circle(0.019),
            h=0.0088,
            on=s3d.Frame((sgn * (lock_x_abs + 0.002), -0.024, +0.096), normal=(sgn, 0, 0), up=(0, 0, 1)),
        )
        harm = s3d.loft(
            f"coach_hammer_arm_{side_tag}",
            s3d.at(s3d.rect(0.0078, 0.014, r=0.002), on=s3d.Frame((hx, -0.026, +0.096))),
            s3d.at(s3d.rect(0.0078, 0.013, r=0.002), on=s3d.Frame((hx, -0.049, +0.085))),
            s3d.at(s3d.rect(0.0084, 0.013, r=0.002), on=s3d.Frame((hx, -0.072, +0.090))),
            s3d.at(s3d.rect(0.0098, 0.014, r=0.002), on=s3d.Frame((hx, -0.083, +0.107))),
            s3d.at(s3d.rect(0.0118, 0.014, r=0.002), on=s3d.Frame((hx, -0.077, +0.120))),
        )
        hspur = s3d.loft(
            f"coach_hammer_spur_{side_tag}",
            s3d.at(s3d.rect(0.0084, 0.010, r=0.0015), on=s3d.Frame((hx, -0.074, +0.088))),
            s3d.at(s3d.rect(0.0094, 0.008, r=0.0015), on=s3d.Frame((hx, -0.090, +0.070))),
            s3d.at(s3d.rect(0.0102, 0.006, r=0.0010), on=s3d.Frame((hx, -0.097, +0.058))),
        )
        for hn in (hboss.name, harm.name, hspur.name):
            part_bones[hn] = bname
        twin_parts.extend([
            (lp, "honed_steel"),
            (bol, "forged_iron"),
            (nip, "aged_brass"),
            (cap, "aged_copper"),
            (hboss, "honed_steel"),
            (harm, "honed_steel"),
            (hspur, "honed_steel"),
        ])

    # 6. TWIN ANIMATED TRIGGERS (`bone_trigger` right/front + `bone_trigger_l` left/rear)
    trigger_r_pivot = (0.0, -0.008, +0.102)
    trigger_r = s3d.loft(
        "coach_trigger_r",
        s3d.at(s3d.rect(0.0052, 0.008, r=0.001), on=s3d.Frame((+0.0015, -0.009, +0.102))),
        s3d.at(s3d.rect(0.0052, 0.007, r=0.001), on=s3d.Frame((+0.0015, +0.009, +0.100))),
        s3d.at(s3d.rect(0.0046, 0.005, r=0.001), on=s3d.Frame((+0.0015, +0.022, +0.092))),
    )
    trigger_l_pivot = (0.0, -0.008, +0.078)
    trigger_l = s3d.loft(
        "coach_trigger_l",
        s3d.at(s3d.rect(0.0052, 0.008, r=0.001), on=s3d.Frame((-0.0015, -0.009, +0.078))),
        s3d.at(s3d.rect(0.0052, 0.007, r=0.001), on=s3d.Frame((-0.0015, +0.009, +0.076))),
        s3d.at(s3d.rect(0.0046, 0.005, r=0.001), on=s3d.Frame((-0.0015, +0.022, +0.068))),
    )
    part_bones["coach_trigger_r"] = "bone_trigger"
    part_bones["coach_trigger_l"] = "bone_trigger_l"

    # 7. ANIMATED `bone_ramrod`: Short brass-tipped wooden shotgun ramrod (+0.178 -> +0.542)
    ramrod_pivot = (0.0, ramrod_y, +0.360)
    ramrod_shaft = s3d.extrude("coach_ramrod_shaft", s3d.circle(0.0102), h=0.340, on=s3d.Frame((0.0, ramrod_y, +0.178)))
    ramrod_tip = s3d.loft(
        "coach_ramrod_tip",
        s3d.at(s3d.circle(0.0106), on=s3d.Frame((0.0, ramrod_y, +0.515))),
        s3d.at(s3d.circle(0.0138), on=s3d.Frame((0.0, ramrod_y, +0.542))),
    )
    part_bones["coach_ramrod_shaft"] = "bone_ramrod"
    part_bones["coach_ramrod_tip"] = "bone_ramrod"

    parts = [
        (stock, "oiled_hickory"),
        (grip_knob, "oiled_hickory"),
        (buttplate, "forged_iron"),
        (butt_swivel_stud, "forged_iron"),
        (forend_tip_cap, "forged_iron"),
        (wedge_esc, "honed_steel"),
        (barrel_r, "forged_iron"),
        (bore_liner_r, "blackened_tin"),
        (barrel_l, "forged_iron"),
        (bore_liner_l, "blackened_tin"),
        (top_rib, "forged_iron"),
        (under_rib, "forged_iron"),
        (breech_tang, "forged_iron"),
        (front_bead, "aged_brass"),
        (pipe_rear, "forged_iron"),
        (pipe_front, "forged_iron"),
        (trigger_guard, "honed_steel"),
        *twin_parts,
        (trigger_r, "forged_iron"),
        (trigger_l, "forged_iron"),
        (ramrod_shaft, "end_grain_wood"),
        (ramrod_tip, "aged_brass"),
    ]

    rig_spec = frig.FirearmRigSpec(
        lock_kind="double_percussion",
        hammer_pivot=hammer_r_pivot,
        hammer_l_pivot=hammer_l_pivot,
        trigger_pivot=trigger_r_pivot,
        trigger_l_pivot=trigger_l_pivot,
        ramrod_pivot=ramrod_pivot,
        bore_y=bore_y,
        muzzle_z=muzzle_z,
        ramrod_y=ramrod_y,
        twin_bore_half_x=half_x,
        ramrod_draw_dz=0.390,
        ramrod_ram_depth=0.205,
        hammer_half_cock_deg=-24.0,
        hammer_full_cock_deg=-56.0,
        hammer_strike_deg=+15.0,
        part_bones=part_bones,
    )
    return parts, 0.008, rig_spec


# ---------------------------------------------------------------------------
# 2. 1850s Falling-Block Breech-Loading Percussion Carbine (Sharps-style, ~0.96 m)
#    Reference: 14_firearms_specialty_transitional.jpg top-right
#      - Walnut carbine stock (-0.280 -> +0.055) with brass crescent buttplate & scalloped brass patchbox
#      - Slab-sided case-hardened steel receiver (+0.050 -> +0.172) with GENUINE OPEN VERTICAL MORTISE
#      - ANIMATED vertical sliding steel breech block (`bone_breech_block`) dropping open in `reload_ram`
#      - ANIMATED looped under-lever trigger guard (`bone_breech_lever`) swinging down in `reload_ram`
#      - Heavy blued round barrel (+0.168 -> +0.680) + tall flip-up ladder rear sight + front blade
#      - Short single-band walnut forend (+0.170 -> +0.415) with forged-iron barrel band
#      - Side percussion lockplate, angled nipple + copper cap, animated sidehammer (`bone_hammer`),
#        and left-side iron saddle bar with gleaming tarnished-brass cavalry saddle ring!
# ---------------------------------------------------------------------------
def make_breech_carbine() -> Tuple[List[Tuple[bpy.types.Object, str]], float, frig.FirearmRigSpec]:
    s3d.empty_scene()
    s3d.units("m")
    s3d.facets(14)

    part_bones: Dict[str, str] = {}
    bore_y = -0.044
    muzzle_z = +0.680

    # 1. Walnut cavalry carbine buttstock (-0.280 -> +0.055) with brass buttplate & scalloped brass patchbox
    butt_stations = [
        (-0.280, +0.058, 0.041, 0.116, 2.4),  # buttstock heel-to-toe
        (-0.205, +0.045, 0.041, 0.096, 2.4),
        (-0.130, +0.030, 0.039, 0.072, 2.4),
        (-0.062, +0.014, 0.035, 0.046, 2.3),
        ( 0.000,  0.000, 0.032, 0.036, 2.3),  # right-hand wrist grip (origin!)
        (+0.056, -0.018, 0.036, 0.042, 2.7),  # meets rear of steel Sharps receiver cleanly!
    ]
    buttstock = s3d.loft(
        "breech_walnut_buttstock",
        *[s3d.at(s3d.superellipse(wx, hy, n=sn), on=s3d.Frame((0.0, y, z))) for z, y, wx, hy, sn in butt_stations],
    )
    buttplate = s3d.loft(
        "breech_brass_buttplate",
        s3d.at(s3d.superellipse(0.043, 0.118, n=2.5), on=s3d.Frame((0.0, +0.058, -0.276))),
        s3d.at(s3d.superellipse(0.044, 0.120, n=2.5), on=s3d.Frame((0.0, +0.058, -0.287))),
        s3d.at(s3d.superellipse(0.037, 0.112, n=2.4), on=s3d.Frame((0.0, +0.058, -0.293))),
    )
    butt_tang = _box_part("breech_butt_tang", center=(0.0, +0.002, -0.262), size=(0.017, 0.006, 0.050), rot_euler=(math.radians(-11), 0, 0))
    butt_stud = _box_part("breech_butt_stud", center=(0.0, +0.080, -0.185), size=(0.009, 0.016, 0.014))

    # Scalloped brass Sharps patchbox on right (+X) cheek of buttstock (matching concept top-right!)
    patchbox = s3d.loft(
        "breech_brass_patchbox",
        s3d.at(s3d.rect(0.0044, 0.022, r=0.0018), on=s3d.Frame((+0.0215, +0.056, -0.242))),
        s3d.at(s3d.rect(0.0044, 0.036, r=0.0020), on=s3d.Frame((+0.0215, +0.051, -0.212))),
        s3d.at(s3d.rect(0.0044, 0.038, r=0.0020), on=s3d.Frame((+0.0215, +0.044, -0.175))),
        s3d.at(s3d.rect(0.0044, 0.024, r=0.0018), on=s3d.Frame((+0.0210, +0.038, -0.145))),
        s3d.at(s3d.rect(0.0040, 0.014, r=0.0015), on=s3d.Frame((+0.0205, +0.035, -0.132))),
    )

    # Short single-band walnut cavalry forend (+0.168 -> +0.415)
    forend_stations = [
        (+0.168, -0.023, 0.037, 0.034, 2.7),  # meets front of steel receiver
        (+0.260, -0.024, 0.035, 0.032, 2.6),
        (+0.350, -0.025, 0.033, 0.030, 2.5),  # iron barrel band region
        (+0.402, -0.026, 0.029, 0.025, 2.4),
        (+0.422, -0.028, 0.020, 0.017, 2.2),  # rounded forend tip!
    ]
    forend = s3d.loft(
        "breech_walnut_forend",
        *[s3d.at(s3d.superellipse(wx, hy, n=sn), on=s3d.Frame((0.0, y, z))) for z, y, wx, hy, sn in forend_stations],
    )
    barrel_band = s3d.extrude("breech_barrel_band", s3d.superellipse(0.037, 0.056, n=2.4), h=0.024, on=s3d.Frame((0.0, -0.035, +0.340)))

    # 2. Chunky Slab-Sided Case-Hardened Steel Falling-Block Receiver (+0.048 -> +0.174)
    #    Built with separate left/right side walls so the central vertical breech mortise (+0.088..+0.134) is TRULY OPEN!
    rec_wall_r = _box_part("breech_rec_wall_r", center=(+0.0155, -0.032, +0.112), size=(0.0085, 0.050, 0.116))
    rec_wall_l = _box_part("breech_rec_wall_l", center=(-0.0155, -0.032, +0.112), size=(0.0085, 0.050, 0.116))
    rec_rear_bridge = _box_part("breech_rec_rear", center=(0.0, -0.028, +0.070), size=(0.036, 0.046, 0.038))
    rec_front_ring = s3d.extrude("breech_rec_front", s3d.superellipse(0.039, 0.052, n=2.8), h=0.042, on=s3d.Frame((0.0, -0.034, +0.134)))
    # Top & bottom receiver tangs clamping the walnut wrist
    upper_tang = s3d.loft(
        "breech_upper_tang",
        s3d.at(s3d.rect(0.018, 0.006, r=0.001), on=s3d.Frame((0.0, -0.045, +0.068))),
        s3d.at(s3d.rect(0.015, 0.005, r=0.001), on=s3d.Frame((0.0, -0.032, +0.036))),
        s3d.at(s3d.rect(0.011, 0.004, r=0.001), on=s3d.Frame((0.0, -0.018, +0.004))),
    )
    lower_tang = s3d.loft(
        "breech_lower_tang",
        s3d.at(s3d.rect(0.017, 0.006, r=0.001), on=s3d.Frame((0.0, -0.003, +0.070))),
        s3d.at(s3d.rect(0.014, 0.005, r=0.001), on=s3d.Frame((0.0, +0.006, +0.032))),
        s3d.at(s3d.rect(0.011, 0.004, r=0.001), on=s3d.Frame((0.0, +0.016, -0.010))),
    )
    # Dark rear breech chamber mouth inside front receiver ring (visible when breech block drops open!)
    rear_chamber = s3d.extrude("breech_rear_chamber", s3d.circle(0.0155), h=0.014, on=s3d.Frame((0.0, bore_y, +0.128)))
    # Right-side Sharps lockplate with Maynard tape-primer door & angled percussion cone/cap
    lock_x = +0.0205
    lockplate = s3d.loft(
        "breech_lockplate",
        s3d.at(s3d.rect(0.0065, 0.022, r=0.002), on=s3d.Frame((lock_x, -0.025, +0.044))),
        s3d.at(s3d.rect(0.0072, 0.038, r=0.003), on=s3d.Frame((lock_x, -0.029, +0.095))),
        s3d.at(s3d.rect(0.0068, 0.044, r=0.003), on=s3d.Frame((lock_x, -0.032, +0.148))),
    )
    primer_boss = s3d.extrude("breech_primer_boss", s3d.circle(0.016), h=0.006, on=s3d.Frame((lock_x + 0.002, -0.032, +0.132), normal=(1, 0, 0), up=(0, 0, 1)))
    nipple_bolster = _box_part("breech_nipple_bolster", center=(+0.016, -0.056, +0.126), size=(0.014, 0.013, 0.018))
    nipple = s3d.loft(
        "breech_nipple",
        s3d.at(s3d.circle(0.0086), on=s3d.Frame((+0.017, -0.060, +0.126), normal=(0, -0.94, -0.34), up=(1, 0, 0))),
        s3d.at(s3d.circle(0.0064), on=s3d.Frame((+0.017, -0.070, +0.122), normal=(0, -0.94, -0.34), up=(1, 0, 0))),
    )
    cap = s3d.loft(
        "breech_cap",
        s3d.at(s3d.circle(0.0078), on=s3d.Frame((+0.017, -0.068, +0.123), normal=(0, -0.94, -0.34), up=(1, 0, 0))),
        s3d.at(s3d.circle(0.0072), on=s3d.Frame((+0.017, -0.075, +0.120), normal=(0, -0.94, -0.34), up=(1, 0, 0))),
    )

    # Left-side (-X) Iron Cavalry Saddle-Ring Bar + Tarnished-Brass Saddle Ring!
    sbar_x = -0.023
    saddle_bar = s3d.extrude("breech_saddle_bar", s3d.circle(0.0062), h=0.118, on=s3d.Frame((sbar_x - 0.004, -0.020, +0.020)))
    saddle_post_r = s3d.extrude("breech_saddle_post_r", s3d.circle(0.0085), h=0.012, on=s3d.Frame((-0.029, -0.020, +0.024), normal=(1, 0, 0), up=(0, 0, 1)))
    saddle_post_f = s3d.extrude("breech_saddle_post_f", s3d.circle(0.0085), h=0.012, on=s3d.Frame((-0.029, -0.020, +0.132), normal=(1, 0, 0), up=(0, 0, 1)))
    ring_pts = []
    ring_cz, ring_cy, ring_r = +0.064, -0.002, 0.020
    for i in range(13):
        a = (i / 12.0) * 2.0 * math.pi
        ry = ring_cy + ring_r * math.cos(a)
        rz = ring_cz + ring_r * math.sin(a)
        ty = -math.sin(a)
        tz = math.cos(a)
        ring_pts.append(s3d.at(s3d.circle(0.0056), on=s3d.Frame((sbar_x - 0.006, ry, rz), normal=(0.0, ty, tz), up=(1.0, 0.0, 0.0))))
    saddle_ring = s3d.loft("breech_saddle_ring", *ring_pts)

    # 3. Heavy Blued Round Hollow-Bore Carbine Barrel (+0.168 -> +0.680) + Tall Folding Ladder Rear Sight
    barrel_stations = [
        (+0.168, 0.0176, 1, 16),  # brief heavy octagonal breech shoulder
        (+0.220, 0.0168, 0, 16),  # heavy blued round carbine barrel
        (+0.460, 0.0156, 0, 16),
        (muzzle_z, 0.0152, 0, 16),  # crowned large-caliber .52 muzzle!
    ]
    barrel, bore_liner = _hollow_barrel("breech_barrel", barrel_stations, y_center=bore_y, bore_radius=0.0088, bore_depth=0.260)

    # Iconic Sharps flip-up ladder rear sight (+0.255) & blade front sight (+0.658)
    sight_base = _box_part("breech_rear_sight_base", center=(0.0, bore_y - 0.017, +0.255), size=(0.014, 0.007, 0.036))
    sight_ladder_l = _box_part("breech_sight_ladder_l", center=(-0.0055, bore_y - 0.033, +0.250), size=(0.0032, 0.034, 0.0045))
    sight_ladder_r = _box_part("breech_sight_ladder_r", center=(+0.0055, bore_y - 0.033, +0.250), size=(0.0032, 0.034, 0.0045))
    sight_ladder_top = _box_part("breech_sight_ladder_top", center=(0.0, bore_y - 0.049, +0.250), size=(0.014, 0.0045, 0.0045))
    sight_slider = _box_part("breech_sight_slider", center=(0.0, bore_y - 0.034, +0.250), size=(0.016, 0.0065, 0.0060))
    front_sight = s3d.loft(
        "breech_front_sight",
        s3d.at(s3d.rect(0.0050, 0.008, r=0.0005), on=s3d.Frame((0.0, bore_y - 0.014, +0.656))),
        s3d.at(s3d.rect(0.0034, 0.006, r=0.0004), on=s3d.Frame((0.0, bore_y - 0.025, +0.660))),
    )

    # 4. ANIMATED `bone_breech_block`: Vertical Sliding Steel Falling Breech Block!
    #    Rides snugly between rec_wall_l & rec_wall_r (+0.090 -> +0.130) and drops +0.028m down in `reload_ram`!
    breech_block_pivot = (0.0, -0.032, +0.110)
    breech_block = _box_part("breech_falling_block", center=(0.0, -0.034, +0.110), size=(0.023, 0.046, 0.038))
    breech_top_lip = _box_part("breech_block_lip", center=(0.0, -0.058, +0.110), size=(0.025, 0.006, 0.034))
    part_bones["breech_falling_block"] = "bone_breech_block"
    part_bones["breech_block_lip"] = "bone_breech_block"

    # 5. ANIMATED `bone_breech_lever`: Looped Sharps Under-Lever Trigger Guard!
    #    Hinged at front receiver pivot (0.0, -0.004, +0.146); swings -64 deg downward in `reload_ram`!
    breech_lever_pivot = (0.0, -0.004, +0.146)
    lever_hinge_pin = s3d.extrude(
        "breech_lever_hinge",
        s3d.circle(0.014),
        h=0.028,
        on=s3d.Frame((-0.014, breech_lever_pivot[1], breech_lever_pivot[2]), normal=(1, 0, 0), up=(0, 0, 1)),
    )
    lever_frames = [
        (+0.146, -0.004, -0.60, +0.80, 0.016, 0.0070),  # front receiver hinge root
        (+0.128, +0.020, -0.78, +0.62, 0.015, 0.0065),  # front descending leg of under-lever
        (+0.092, +0.036, -1.00,  0.00, 0.015, 0.0065),  # broad lower finger loop
        (+0.048, +0.032, -0.88, -0.47, 0.015, 0.0065),  # rear curve of trigger-guard lever
        (+0.022, +0.012, -0.65, -0.76, 0.014, 0.0060),  # latches snugly up against lower tang!
        (+0.004, +0.008, -1.00,  0.00, 0.013, 0.0055),  # rear thumb-latch tail
    ]
    breech_lever = s3d.loft(
        "breech_under_lever",
        *[
            s3d.at(s3d.rect(wx, th, r=0.0014), on=s3d.Frame((0.0, y, z), normal=(0.0, ty, tz), up=(1.0, 0.0, 0.0)))
            for z, y, tz, ty, wx, th in lever_frames
        ],
    )
    part_bones["breech_lever_hinge"] = "bone_breech_lever"
    part_bones["breech_under_lever"] = "bone_breech_lever"

    # 6. ANIMATED `bone_hammer` (Bold Sharps Sidehammer) & `bone_trigger`
    hammer_pivot = (lock_x + 0.006, -0.028, +0.094)
    hx = lock_x + 0.0092
    hammer_boss = s3d.extrude("breech_hammer_boss", s3d.circle(0.020), h=0.009, on=s3d.Frame((lock_x + 0.002, hammer_pivot[1], hammer_pivot[2]), normal=(1, 0, 0), up=(0, 0, 1)))
    hammer_arm = s3d.loft(
        "breech_hammer_arm",
        s3d.at(s3d.rect(0.0082, 0.015, r=0.002), on=s3d.Frame((hx, -0.030, +0.094))),
        s3d.at(s3d.rect(0.0082, 0.014, r=0.002), on=s3d.Frame((hx, -0.054, +0.088))),
        s3d.at(s3d.rect(0.0092, 0.014, r=0.002), on=s3d.Frame((hx, -0.076, +0.102))),
        s3d.at(s3d.rect(0.0115, 0.014, r=0.002), on=s3d.Frame((hx, -0.079, +0.122))),
    )
    hammer_spur = s3d.loft(
        "breech_hammer_spur",
        s3d.at(s3d.rect(0.0085, 0.010, r=0.0015), on=s3d.Frame((hx, -0.074, +0.096))),
        s3d.at(s3d.rect(0.0096, 0.008, r=0.0015), on=s3d.Frame((hx, -0.092, +0.080))),
        s3d.at(s3d.rect(0.0105, 0.006, r=0.0010), on=s3d.Frame((hx, -0.102, +0.072))),
    )
    part_bones["breech_hammer_boss"] = "bone_hammer"
    part_bones["breech_hammer_arm"] = "bone_hammer"
    part_bones["breech_hammer_spur"] = "bone_hammer"

    trigger_pivot = (0.0, -0.008, +0.088)
    trigger_blade = s3d.loft(
        "breech_trigger",
        s3d.at(s3d.rect(0.0055, 0.009, r=0.001), on=s3d.Frame((0.0, -0.008, +0.088))),
        s3d.at(s3d.rect(0.0055, 0.008, r=0.001), on=s3d.Frame((0.0, +0.011, +0.086))),
        s3d.at(s3d.rect(0.0048, 0.006, r=0.001), on=s3d.Frame((0.0, +0.025, +0.078))),
    )
    part_bones["breech_trigger"] = "bone_trigger"

    parts = [
        (buttstock, "oiled_hickory"),
        (buttplate, "aged_brass"),
        (butt_tang, "aged_brass"),
        (butt_stud, "forged_iron"),
        (patchbox, "aged_brass"),
        (forend, "oiled_hickory"),
        (barrel_band, "forged_iron"),
        (rec_wall_r, "honed_steel"),
        (rec_wall_l, "honed_steel"),
        (rec_rear_bridge, "honed_steel"),
        (rec_front_ring, "honed_steel"),
        (upper_tang, "honed_steel"),
        (lower_tang, "honed_steel"),
        (rear_chamber, "blackened_tin"),
        (lockplate, "honed_steel"),
        (primer_boss, "forged_iron"),
        (nipple_bolster, "forged_iron"),
        (nipple, "aged_brass"),
        (cap, "aged_copper"),
        (saddle_bar, "forged_iron"),
        (saddle_post_r, "forged_iron"),
        (saddle_post_f, "forged_iron"),
        (saddle_ring, "aged_brass"),
        (barrel, "forged_iron"),
        (bore_liner, "blackened_tin"),
        (sight_base, "forged_iron"),
        (sight_ladder_l, "forged_iron"),
        (sight_ladder_r, "forged_iron"),
        (sight_ladder_top, "forged_iron"),
        (sight_slider, "honed_steel"),
        (front_sight, "honed_steel"),
        (breech_block, "forged_iron"),
        (breech_top_lip, "honed_steel"),
        (lever_hinge_pin, "forged_iron"),
        (breech_lever, "forged_iron"),
        (hammer_boss, "honed_steel"),
        (hammer_arm, "honed_steel"),
        (hammer_spur, "honed_steel"),
        (trigger_blade, "forged_iron"),
    ]

    rig_spec = frig.FirearmRigSpec(
        lock_kind="breech_percussion",
        hammer_pivot=hammer_pivot,
        trigger_pivot=trigger_pivot,
        breech_lever_pivot=breech_lever_pivot,
        breech_lever_open_deg=-64.0,
        breech_block_pivot=breech_block_pivot,
        breech_block_drop_dy=+0.028,
        bore_y=bore_y,
        muzzle_z=muzzle_z,
        hammer_half_cock_deg=-24.0,
        hammer_full_cock_deg=-54.0,
        hammer_strike_deg=+15.0,
        part_bones=part_bones,
    )
    return parts, 0.008, rig_spec


# ---------------------------------------------------------------------------
# 3. 1820s Gentleman's Saw-Handle Flintlock Dueling Pistol (~0.41 m, Manton-style)
#    Reference: 14_firearms_specialty_transitional.jpg bottom-left
#      - Refined saw-handle checkered English walnut grip with backward upper spur & flared silver pommel cap
#      - Slender half-stock forend (+0.055 -> +0.215) capped with tarnished-silver nosecap & oval escutcheon
#      - Long graceful full-octagonal browned hollow-bore barrel (+0.052 -> +0.342) with crisp target sights
#      - Spurred steel trigger guard + fine hair trigger (`bone_trigger`)
#      - Crisp right-side flintlock plate, flash pan, V-spring, animated gooseneck cock + flint (`bone_hammer`),
#        and animated snapping steel frizzen (`bone_frizzen`)
#      - Slender dark ebony ramrod with flared brass tip (`bone_ramrod`)
# ---------------------------------------------------------------------------
def make_dueling_pistol() -> Tuple[List[Tuple[bpy.types.Object, str]], float, frig.FirearmRigSpec]:
    s3d.empty_scene()
    s3d.units("m")
    s3d.facets(14)

    part_bones: Dict[str, str] = {}
    bore_y = -0.044
    ramrod_y = -0.017
    muzzle_z = +0.342

    # 1. Iconic Curved Saw-Handle English Walnut Grip & Half-Stock Forend
    #    Use tilted normals along the steep saw-handle grip so cross-sections stay sturdy and palm-filling!
    grip_frames = [
        # (z, y, nz, ny, wx, hy, n)
        (-0.074, +0.090, +0.58, -0.81, 0.032, 0.044, 2.2),  # flared checkered pommel heel
        (-0.052, +0.058, +0.62, -0.78, 0.031, 0.038, 2.2),  # lower checkered saw-handle grip
        (-0.026, +0.025, +0.68, -0.73, 0.030, 0.034, 2.3),  # mid grip swell
        ( 0.000,  0.000, +0.78, -0.62, 0.030, 0.034, 2.3),  # right-hand palm grip (origin!)
        (+0.026, -0.020, +0.94, -0.34, 0.032, 0.036, 2.5),  # crisp wrist curve up into lock
        (+0.072, -0.026, +1.00,  0.00, 0.035, 0.038, 2.8),  # flintlock mortise
        (+0.135, -0.027, +1.00,  0.00, 0.031, 0.030, 2.6),  # slender forend
        (+0.208, -0.028, +1.00,  0.00, 0.027, 0.024, 2.4),  # tarnished-silver nosecap seat!
    ]
    stock = s3d.loft(
        "dueling_walnut_stock",
        *[
            s3d.at(s3d.superellipse(wx, hy, n=sn), on=s3d.Frame((0.0, y, z), normal=(0.0, ny, nz), up=(1.0, 0.0, 0.0)))
            for z, y, nz, ny, wx, hy, sn in grip_frames
        ],
    )
    # Iconic saw-handle backward thumb-rest spur curving cleanly off the upper grip arch!
    saw_spur = s3d.loft(
        "dueling_saw_spur",
        s3d.at(s3d.superellipse(0.028, 0.024, n=2.2), on=s3d.Frame((0.0, -0.012, +0.004))),
        s3d.at(s3d.superellipse(0.024, 0.018, n=2.2), on=s3d.Frame((0.0, -0.015, -0.018))),
        s3d.at(s3d.superellipse(0.016, 0.011, n=2.0), on=s3d.Frame((0.0, -0.012, -0.034))),
    )
    # Flared tarnished-silver pommel cap at grip base (matching bottom-left concept!)
    pommel_cap = s3d.loft(
        "dueling_silver_pommel",
        s3d.at(s3d.superellipse(0.035, 0.046, n=2.2), on=s3d.Frame((0.0, +0.088, -0.072), normal=(0, 0.81, -0.58), up=(1, 0, 0))),
        s3d.at(s3d.superellipse(0.039, 0.050, n=2.2), on=s3d.Frame((0.0, +0.098, -0.079), normal=(0, 0.81, -0.58), up=(1, 0, 0))),
        s3d.at(s3d.superellipse(0.026, 0.032, n=2.1), on=s3d.Frame((0.0, +0.107, -0.085), normal=(0, 0.81, -0.58), up=(1, 0, 0))),
    )
    # Tarnished-silver forend nosecap & oval barrel-key escutcheons
    nosecap = s3d.loft(
        "dueling_silver_nosecap",
        s3d.at(s3d.superellipse(0.028, 0.025, n=2.4), on=s3d.Frame((0.0, -0.028, +0.204))),
        s3d.at(s3d.superellipse(0.025, 0.022, n=2.4), on=s3d.Frame((0.0, -0.028, +0.228))),
    )
    wedge_esc = _box_part("dueling_silver_escutcheon", center=(0.0, -0.028, +0.172), size=(0.032, 0.008, 0.018))

    # 2. Long Graceful Full-Octagonal Browned Hollow-Bore Target Barrel (+0.052 -> +0.342)
    barrel_stations = [
        (+0.052, 0.0156, 1, 8),  # crisp octagonal breech flats
        (+0.185, 0.0146, 1, 8),
        (muzzle_z, 0.0138, 1, 8),  # crisp crowned octagonal target muzzle!
    ]
    barrel, bore_liner = _hollow_barrel("dueling_oct_barrel", barrel_stations, y_center=bore_y, bore_radius=0.0076, bore_depth=0.220)
    under_rib = s3d.extrude("dueling_under_rib", s3d.rect(0.009, 0.011, r=0.0015), h=0.112, on=s3d.Frame((0.0, bore_y + 0.014, +0.226)))
    breech_tang = s3d.loft(
        "dueling_breech_tang",
        s3d.at(s3d.rect(0.014, 0.005, r=0.001), on=s3d.Frame((0.0, -0.048, +0.056))),
        s3d.at(s3d.rect(0.011, 0.004, r=0.001), on=s3d.Frame((0.0, -0.036, +0.028))),
        s3d.at(s3d.rect(0.008, 0.003, r=0.001), on=s3d.Frame((0.0, -0.022, +0.004))),
    )
    rear_sight = _box_part("dueling_rear_sight", center=(0.0, bore_y - 0.016, +0.064), size=(0.011, 0.006, 0.008))
    front_sight = s3d.loft(
        "dueling_front_sight",
        s3d.at(s3d.rect(0.0042, 0.007, r=0.0005), on=s3d.Frame((0.0, bore_y - 0.013, +0.324))),
        s3d.at(s3d.rect(0.0024, 0.005, r=0.0004), on=s3d.Frame((0.0, bore_y - 0.022, +0.328))),
    )

    # 3. Delicate Silver Ramrod Pipes
    pipe_entry = s3d.extrude("dueling_pipe_entry", s3d.circle(0.0124), h=0.022, on=s3d.Frame((0.0, ramrod_y, +0.224)))
    pipe_front = s3d.extrude("dueling_pipe_front", s3d.circle(0.0118), h=0.020, on=s3d.Frame((0.0, ramrod_y, +0.292)))

    # 4. Iconic Spurred Dueling-Pistol Trigger Guard Bow (with curved rear finger-spur!)
    guard_frames = [
        (-0.002, +0.014, +0.86, -0.51, 0.011, 0.0044),  # rear wrist tang
        (+0.026, -0.002, +0.90, +0.44, 0.011, 0.0044),  # enters guard bow
        (+0.044, +0.022, +0.76, +0.65, 0.012, 0.0044),  # rear bow
        (+0.072, +0.028, +1.00,  0.00, 0.012, 0.0044),  # bottom of guard oval
        (+0.098, +0.016, +0.72, -0.69, 0.012, 0.0044),  # front bow
        (+0.112, -0.006, +0.88, -0.47, 0.011, 0.0044),  # front tang into forend
        (+0.140, -0.009, +1.00,  0.00, 0.010, 0.0040),
    ]
    trigger_guard = s3d.loft(
        "dueling_trigger_guard",
        *[
            s3d.at(s3d.rect(wx, th, r=0.0010), on=s3d.Frame((0.0, y, z), normal=(0.0, ty, tz), up=(1.0, 0.0, 0.0)))
            for z, y, tz, ty, wx, th in guard_frames
        ],
    )
    # Classic Manton finger-spur hook dropping seamlessly from the rear of the trigger guard bow!
    guard_spur = s3d.loft(
        "dueling_guard_spur",
        s3d.at(s3d.rect(0.010, 0.0056, r=0.0010), on=s3d.Frame((0.0, +0.019, +0.044), normal=(0, 0.92, -0.39), up=(1, 0, 0))),
        s3d.at(s3d.rect(0.009, 0.0052, r=0.0010), on=s3d.Frame((0.0, +0.033, +0.038), normal=(0, 0.96, -0.28), up=(1, 0, 0))),
        s3d.at(s3d.rect(0.007, 0.0044, r=0.0010), on=s3d.Frame((0.0, +0.044, +0.043), normal=(0, 0.65, +0.76), up=(1, 0, 0))),
    )

    # 5. Engraved Right-Side (+X) Manton Flintlock Plate, Gold-Lined Pan, V-Spring & Left Silver Sideplate
    lock_x = +0.0178
    lockplate = s3d.loft(
        "dueling_lockplate",
        s3d.at(s3d.rect(0.0052, 0.013, r=0.0020), on=s3d.Frame((lock_x, -0.025, +0.034))),
        s3d.at(s3d.rect(0.0058, 0.026, r=0.0025), on=s3d.Frame((lock_x, -0.026, +0.068))),
        s3d.at(s3d.rect(0.0058, 0.024, r=0.0025), on=s3d.Frame((lock_x, -0.027, +0.114))),
        s3d.at(s3d.rect(0.0048, 0.014, r=0.0020), on=s3d.Frame((lock_x, -0.028, +0.142))),
    )
    flash_pan = _box_part("dueling_flash_pan", center=(lock_x + 0.0075, -0.043, +0.106), size=(0.015, 0.010, 0.019))
    frizzen_spring = s3d.loft(
        "dueling_frizzen_spring",
        s3d.at(s3d.rect(0.0050, 0.0042, r=0.001), on=s3d.Frame((lock_x + 0.0042, -0.033, +0.120))),
        s3d.at(s3d.rect(0.0050, 0.0042, r=0.001), on=s3d.Frame((lock_x + 0.0042, -0.024, +0.140))),
        s3d.at(s3d.rect(0.0050, 0.0042, r=0.001), on=s3d.Frame((lock_x + 0.0042, -0.019, +0.122))),
    )
    sideplate = s3d.loft(
        "dueling_silver_sideplate",
        s3d.at(s3d.rect(0.0044, 0.012, r=0.002), on=s3d.Frame((-0.0178, -0.025, +0.056))),
        s3d.at(s3d.rect(0.0044, 0.016, r=0.002), on=s3d.Frame((-0.0178, -0.026, +0.090))),
        s3d.at(s3d.rect(0.0044, 0.013, r=0.002), on=s3d.Frame((-0.0178, -0.027, +0.124))),
    )

    # 6. ANIMATED `bone_hammer`: Crisp Manton Gooseneck Flintlock Cock + Jaws + Jaw Screw + Gunflint
    cock_pivot = (lock_x + 0.0055, -0.026, +0.076)
    cx = lock_x + 0.0080
    cock_boss = s3d.extrude("dueling_cock_boss", s3d.circle(0.017), h=0.008, on=s3d.Frame((lock_x + 0.002, cock_pivot[1], cock_pivot[2]), normal=(1, 0, 0), up=(0, 0, 1)))
    cock_neck = s3d.loft(
        "dueling_cock_neck",
        s3d.at(s3d.rect(0.0070, 0.013, r=0.002), on=s3d.Frame((cx, -0.028, +0.076))),
        s3d.at(s3d.rect(0.0070, 0.011, r=0.002), on=s3d.Frame((cx, -0.049, +0.068))),
        s3d.at(s3d.rect(0.0074, 0.011, r=0.002), on=s3d.Frame((cx, -0.069, +0.077))),
        s3d.at(s3d.rect(0.0088, 0.012, r=0.002), on=s3d.Frame((cx, -0.080, +0.089))),
    )
    cock_jaws = _box_part("dueling_cock_jaws", center=(cx, -0.081, +0.094), size=(0.012, 0.014, 0.019))
    jaw_screw = s3d.extrude("dueling_jaw_screw", s3d.circle(0.0064), h=0.015, on=s3d.Frame((cx, -0.084, +0.092), normal=(0, -1, 0), up=(1, 0, 0)))
    gunflint = _box_part("dueling_gunflint", center=(cx, -0.079, +0.106), size=(0.010, 0.007, 0.014), rot_euler=(math.radians(16), 0, 0))
    for cname in ("dueling_cock_boss", "dueling_cock_neck", "dueling_cock_jaws", "dueling_jaw_screw", "dueling_gunflint"):
        part_bones[cname] = "bone_hammer"

    # 7. ANIMATED `bone_frizzen`: Tall Snapping Steel Frizzen + Pan Cover
    frizzen_pivot = (lock_x + 0.0070, -0.043, +0.122)
    frizzen_cover = _box_part("dueling_frizzen_cover", center=(lock_x + 0.0078, -0.048, +0.111), size=(0.014, 0.006, 0.022))
    frizzen_steel = s3d.loft(
        "dueling_frizzen_steel",
        s3d.at(s3d.rect(0.011, 0.006, r=0.001), on=s3d.Frame((lock_x + 0.0078, -0.048, +0.119))),
        s3d.at(s3d.rect(0.011, 0.006, r=0.001), on=s3d.Frame((lock_x + 0.0078, -0.066, +0.123))),
        s3d.at(s3d.rect(0.010, 0.005, r=0.001), on=s3d.Frame((lock_x + 0.0078, -0.084, +0.130))),
    )
    part_bones["dueling_frizzen_cover"] = "bone_frizzen"
    part_bones["dueling_frizzen_steel"] = "bone_frizzen"

    # 8. ANIMATED `bone_trigger` (Fine Curved Hair Trigger)
    trigger_pivot = (0.0, -0.008, +0.075)
    trigger_blade = s3d.loft(
        "dueling_trigger",
        s3d.at(s3d.rect(0.0046, 0.007, r=0.001), on=s3d.Frame((0.0, -0.008, +0.075))),
        s3d.at(s3d.rect(0.0046, 0.006, r=0.001), on=s3d.Frame((0.0, +0.009, +0.073))),
        s3d.at(s3d.rect(0.0042, 0.005, r=0.001), on=s3d.Frame((0.0, +0.020, +0.066))),
    )
    part_bones["dueling_trigger"] = "bone_trigger"

    # 9. ANIMATED `bone_ramrod`: Slender Ebony Ramrod with Flared Brass/Horn Tip (+0.115 -> +0.340)
    ramrod_pivot = (0.0, ramrod_y, +0.228)
    ramrod_shaft = s3d.extrude("dueling_ramrod_shaft", s3d.circle(0.0082), h=0.205, on=s3d.Frame((0.0, ramrod_y, +0.115)))
    ramrod_tip = s3d.loft(
        "dueling_ramrod_tip",
        s3d.at(s3d.circle(0.0086), on=s3d.Frame((0.0, ramrod_y, +0.318))),
        s3d.at(s3d.circle(0.0124), on=s3d.Frame((0.0, ramrod_y, +0.342))),
    )
    part_bones["dueling_ramrod_shaft"] = "bone_ramrod"
    part_bones["dueling_ramrod_tip"] = "bone_ramrod"

    parts = [
        (stock, "oiled_hickory"),
        (saw_spur, "oiled_hickory"),
        (pommel_cap, "honed_steel"),
        (nosecap, "honed_steel"),
        (wedge_esc, "honed_steel"),
        (barrel, "forged_iron"),
        (bore_liner, "blackened_tin"),
        (under_rib, "forged_iron"),
        (breech_tang, "forged_iron"),
        (rear_sight, "forged_iron"),
        (front_sight, "honed_steel"),
        (pipe_entry, "honed_steel"),
        (pipe_front, "honed_steel"),
        (trigger_guard, "honed_steel"),
        (guard_spur, "honed_steel"),
        (lockplate, "honed_steel"),
        (flash_pan, "aged_brass"),
        (frizzen_spring, "honed_steel"),
        (sideplate, "honed_steel"),
        (cock_boss, "honed_steel"),
        (cock_neck, "honed_steel"),
        (cock_jaws, "honed_steel"),
        (jaw_screw, "forged_iron"),
        (gunflint, "ivory_dial"),
        (frizzen_cover, "honed_steel"),
        (frizzen_steel, "honed_steel"),
        (trigger_blade, "forged_iron"),
        (ramrod_shaft, "ribbed_leather"),
        (ramrod_tip, "aged_brass"),
    ]

    rig_spec = frig.FirearmRigSpec(
        lock_kind="flintlock",
        hammer_pivot=cock_pivot,
        frizzen_pivot=frizzen_pivot,
        trigger_pivot=trigger_pivot,
        ramrod_pivot=ramrod_pivot,
        bore_y=bore_y,
        muzzle_z=muzzle_z,
        ramrod_y=ramrod_y,
        ramrod_draw_dz=0.255,
        ramrod_ram_depth=0.190,
        hammer_half_cock_deg=-24.0,
        hammer_full_cock_deg=-56.0,
        hammer_strike_deg=+15.0,
        frizzen_open_deg=+72.0,
        part_bones=part_bones,
    )
    return parts, 0.007, rig_spec


# ---------------------------------------------------------------------------
# 4. 1855s Sidehammer Revolving Percussion Rifle (~1.08 m, Colt Root-style)
#    Reference: 14_firearms_specialty_transitional.jpg bottom-right
#      - Curved walnut rifle buttstock (-0.295 -> +0.050) with deep crescent brass buttplate
#      - Tarnished-brass solid-frame receiver (+0.045 -> +0.196) with top strap over cylinder,
#        recoil shield, side flash-shield lip, and scrolled forward finger-spur brass trigger guard!
#      - ANIMATED 5-chamber fluted steel revolving cylinder (`bone_cylinder`, 72 deg index on `cock`!)
#        with 5 external flutes, 5 chamber mouths, and 5 rear brass nipples + copper caps
#      - ANIMATED external right sidehammer (`bone_hammer`) + curved trigger (`bone_trigger`)
#      - Dark blued steel front frame lug (+0.188 -> +0.285), short walnut forend (+0.260 -> +0.470),
#        heavy octagonal-to-round blued hollow-bore barrel (+0.192 -> +0.785) with folding rear sight
#      - ANIMATED hinged creeping under-barrel loading lever (`bone_loading_lever`, swings down in `reload_ram`)
# ---------------------------------------------------------------------------
def make_revolving_rifle() -> Tuple[List[Tuple[bpy.types.Object, str]], float, frig.FirearmRigSpec]:
    s3d.empty_scene()
    s3d.units("m")
    s3d.facets(14)

    part_bones: Dict[str, str] = {}
    bore_y = -0.056
    cyl_y = -0.036
    cyl_z0 = +0.102
    cyl_z1 = +0.180
    cyl_radius = 0.0255
    chamber_orbit = 0.0160
    muzzle_z = +0.785

    # 1. Walnut Rifle Buttstock (-0.295 -> +0.052) with Deep Crescent Brass Buttplate
    butt_stations = [
        (-0.295, +0.064, 0.040, 0.122, 2.4),  # deep crescent rifle butt
        (-0.218, +0.050, 0.040, 0.100, 2.4),
        (-0.140, +0.034, 0.038, 0.074, 2.4),
        (-0.068, +0.015, 0.034, 0.046, 2.3),
        ( 0.000,  0.000, 0.032, 0.036, 2.3),  # right-hand wrist grip (origin!)
        (+0.052, -0.016, 0.036, 0.044, 2.7),  # meets solid brass receiver cleanly!
    ]
    buttstock = s3d.loft(
        "revrifle_walnut_buttstock",
        *[s3d.at(s3d.superellipse(wx, hy, n=sn), on=s3d.Frame((0.0, y, z))) for z, y, wx, hy, sn in butt_stations],
    )
    buttplate = s3d.loft(
        "revrifle_brass_buttplate",
        s3d.at(s3d.superellipse(0.042, 0.124, n=2.5), on=s3d.Frame((0.0, +0.064, -0.291))),
        s3d.at(s3d.superellipse(0.043, 0.126, n=2.5), on=s3d.Frame((0.0, +0.064, -0.303))),
        s3d.at(s3d.superellipse(0.036, 0.118, n=2.4), on=s3d.Frame((0.0, +0.064, -0.310))),
    )
    butt_tang = _box_part("revrifle_butt_tang", center=(0.0, +0.004, -0.274), size=(0.017, 0.006, 0.054), rot_euler=(math.radians(-12), 0, 0))

    # 2. Iconic Tarnished-Brass Solid-Frame Receiver (+0.046 -> +0.198) with Top Strap & Recoil Shield!
    #    Open cylinder window between z=+0.094 and z=+0.184 so the 5-shot fluted steel cylinder shines clearly!
    brass_rear_body = _box_part("revrifle_brass_rear", center=(0.0, -0.026, +0.072), size=(0.038, 0.056, 0.052))
    brass_recoil_shield = s3d.extrude("revrifle_recoil_shield", s3d.circle(0.053), h=0.016, on=s3d.Frame((0.0, cyl_y, +0.080)))
    brass_top_strap = _box_part("revrifle_top_strap", center=(0.0, -0.068, +0.140), size=(0.022, 0.011, 0.112))
    brass_lower_bridge = _box_part("revrifle_lower_bridge", center=(0.0, -0.004, +0.140), size=(0.032, 0.016, 0.114))
    # Protective brass flash-shield wings along lower flanks of cylinder window
    flash_shield_r = _box_part("revrifle_flash_shield_r", center=(+0.021, -0.015, +0.140), size=(0.005, 0.018, 0.088))
    flash_shield_l = _box_part("revrifle_flash_shield_l", center=(-0.021, -0.015, +0.140), size=(0.005, 0.018, 0.088))
    # Brass upper & lower wrist tangs
    brass_upper_tang = s3d.loft(
        "revrifle_upper_tang",
        s3d.at(s3d.rect(0.018, 0.006, r=0.001), on=s3d.Frame((0.0, -0.046, +0.058))),
        s3d.at(s3d.rect(0.014, 0.005, r=0.001), on=s3d.Frame((0.0, -0.030, +0.026))),
        s3d.at(s3d.rect(0.010, 0.004, r=0.001), on=s3d.Frame((0.0, -0.018, -0.002))),
    )
    # Scrolled brass trigger guard with iconic Colt 1855 forward & rear finger-rest scrolls!
    guard_frames = [
        (-0.048, +0.038, +0.86, +0.51, 0.012, 0.0050),  # rear finger-scroll curl
        (-0.022, +0.028, +0.86, -0.51, 0.013, 0.0050),
        (+0.018, +0.006, +0.92, +0.39, 0.014, 0.0052),
        (+0.042, +0.028, +0.80, +0.60, 0.014, 0.0052),  # rear bow
        (+0.078, +0.036, +1.00,  0.00, 0.014, 0.0052),  # main trigger bow
        (+0.106, +0.024, +0.74, -0.67, 0.014, 0.0052),  # front bow
        (+0.118, +0.003, +0.88, -0.47, 0.013, 0.0050),  # meets lower bridge
        (+0.146, +0.002, +1.00,  0.00, 0.012, 0.0048),
    ]
    trigger_guard = s3d.loft(
        "revrifle_brass_guard",
        *[
            s3d.at(s3d.rect(wx, th, r=0.0012), on=s3d.Frame((0.0, y, z), normal=(0.0, ty, tz), up=(1.0, 0.0, 0.0)))
            for z, y, tz, ty, wx, th in guard_frames
        ],
    )
    # Forward finger-spur scroll curving seamlessly from the rear of the trigger bow (matching concept bottom-right!)
    guard_spur = s3d.loft(
        "revrifle_guard_spur",
        s3d.at(s3d.rect(0.011, 0.0058, r=0.0012), on=s3d.Frame((0.0, +0.026, +0.044), normal=(0, 0.94, -0.34), up=(1, 0, 0))),
        s3d.at(s3d.rect(0.010, 0.0054, r=0.0012), on=s3d.Frame((0.0, +0.043, +0.041), normal=(0, 0.95, +0.30), up=(1, 0, 0))),
        s3d.at(s3d.rect(0.008, 0.0046, r=0.0010), on=s3d.Frame((0.0, +0.053, +0.049), normal=(0, 0.55, +0.83), up=(1, 0, 0))),
    )

    # 3. Dark Steel Front Frame Housing (+0.182 -> +0.285), Short Walnut Forend (+0.265 -> +0.468) & Barrel
    front_frame = s3d.loft(
        "revrifle_front_frame",
        s3d.at(s3d.superellipse(0.038, 0.068, n=2.8), on=s3d.Frame((0.0, -0.038, +0.184))),
        s3d.at(s3d.superellipse(0.036, 0.062, n=2.7), on=s3d.Frame((0.0, -0.038, +0.242))),
        s3d.at(s3d.superellipse(0.031, 0.048, n=2.6), on=s3d.Frame((0.0, -0.042, +0.280))),
    )
    arbor_pin = s3d.extrude("revrifle_arbor_pin", s3d.circle(0.011), h=0.115, on=s3d.Frame((0.0, cyl_y, +0.082)))

    forend_stations = [
        (+0.265, -0.037, 0.032, 0.024, 2.5),
        (+0.365, -0.037, 0.030, 0.022, 2.4),
        (+0.455, -0.038, 0.027, 0.020, 2.4),
    ]
    forend = s3d.loft(
        "revrifle_walnut_forend",
        *[s3d.at(s3d.superellipse(wx, hy, n=sn), on=s3d.Frame((0.0, y, z))) for z, y, wx, hy, sn in forend_stations],
    )
    forend_nosecap = s3d.loft(
        "revrifle_forend_nosecap",
        s3d.at(s3d.superellipse(0.028, 0.021, n=2.4), on=s3d.Frame((0.0, -0.038, +0.450))),
        s3d.at(s3d.superellipse(0.024, 0.018, n=2.4), on=s3d.Frame((0.0, -0.039, +0.474))),
    )

    # Heavy Octagonal-to-Round Blued Hollow-Bore Rifle Barrel (+0.192 -> +0.785)
    barrel_stations = [
        (+0.192, 0.0156, 1, 8),   # heavy octagonal breech
        (+0.390, 0.0148, 1, 8),   # octagonal mid-barrel
        (+0.500, 0.0142, 0, 16),  # smooth round forward half
        (muzzle_z, 0.0138, 0, 16),
    ]
    barrel, bore_liner = _hollow_barrel("revrifle_barrel", barrel_stations, y_center=bore_y, bore_radius=0.0080, bore_depth=0.260)
    rear_sight = _box_part("revrifle_rear_sight", center=(0.0, bore_y - 0.017, +0.290), size=(0.013, 0.008, 0.024))
    front_sight = s3d.loft(
        "revrifle_front_sight",
        s3d.at(s3d.rect(0.0044, 0.008, r=0.0005), on=s3d.Frame((0.0, bore_y - 0.013, +0.762))),
        s3d.at(s3d.rect(0.0028, 0.006, r=0.0004), on=s3d.Frame((0.0, bore_y - 0.023, +0.766))),
    )
    lever_catch = _box_part("revrifle_lever_catch", center=(0.0, bore_y + 0.019, +0.728), size=(0.011, 0.013, 0.016))

    # 4. ANIMATED `bone_cylinder`: 5-Chamber Fluted Steel Revolving Cylinder (72 deg step!)
    cylinder_pivot = (0.0, cyl_y, (cyl_z0 + cyl_z1) * 0.5)
    cyl_body = s3d.loft(
        "revrifle_cyl_body",
        s3d.at(s3d.circle(cyl_radius * 1.88), on=s3d.Frame((0.0, cyl_y, cyl_z0))),
        s3d.at(s3d.circle(cyl_radius * 2.00), on=s3d.Frame((0.0, cyl_y, cyl_z0 + 0.008))),
        s3d.at(s3d.circle(cyl_radius * 2.00), on=s3d.Frame((0.0, cyl_y, cyl_z1 - 0.006))),
        s3d.at(s3d.circle(cyl_radius * 1.90), on=s3d.Frame((0.0, cyl_y, cyl_z1))),
    )
    part_bones["revrifle_cyl_body"] = "bone_cylinder"
    cyl_parts: List[Tuple[bpy.types.Object, str]] = [(cyl_body, "forged_iron")]

    for idx in range(5):
        ang = -math.pi * 0.5 + idx * (2.0 * math.pi / 5.0)
        cx = chamber_orbit * math.cos(ang)
        cy = cyl_y + chamber_orbit * math.sin(ang)
        ch_mouth = s3d.extrude(f"revrifle_ch_mouth_{idx}", s3d.circle(0.0108), h=0.004, on=s3d.Frame((cx, cy, cyl_z1 - 0.0025)))
        nip = s3d.loft(
            f"revrifle_nipple_{idx}",
            s3d.at(s3d.circle(0.0080), on=s3d.Frame((cx, cy, cyl_z0 + 0.001))),
            s3d.at(s3d.circle(0.0062), on=s3d.Frame((cx, cy, cyl_z0 - 0.008))),
        )
        cap = s3d.loft(
            f"revrifle_cap_{idx}",
            s3d.at(s3d.circle(0.0076), on=s3d.Frame((cx, cy, cyl_z0 - 0.006))),
            s3d.at(s3d.circle(0.0070), on=s3d.Frame((cx, cy, cyl_z0 - 0.013))),
        )
        rib_r = cyl_radius * 0.99
        rx = rib_r * math.cos(ang + math.pi / 5.0)
        ry = cyl_y + rib_r * math.sin(ang + math.pi / 5.0)
        rib = s3d.extrude(f"revrifle_cyl_rib_{idx}", s3d.circle(0.0048), h=0.056, on=s3d.Frame((rx, ry, cyl_z0 + 0.011)))
        for cname in (ch_mouth.name, nip.name, cap.name, rib.name):
            part_bones[cname] = "bone_cylinder"
        cyl_parts.extend([
            (ch_mouth, "blackened_tin"),
            (nip, "aged_brass"),
            (cap, "aged_copper"),
            (rib, "honed_steel"),
        ])

    # 5. ANIMATED `bone_loading_lever`: Hinged Creeping Under-Barrel Loading Lever (+0.235 -> +0.728)
    lever_pivot = (0.0, -0.022, +0.236)
    lever_hinge = s3d.extrude("revrifle_lever_hinge", s3d.circle(0.020), h=0.020, on=s3d.Frame((-0.010, lever_pivot[1], lever_pivot[2]), normal=(1, 0, 0), up=(0, 0, 1)))
    lever_arm = s3d.loft(
        "revrifle_lever_arm",
        s3d.at(s3d.rect(0.013, 0.014, r=0.002), on=s3d.Frame((0.0, -0.022, +0.236))),
        s3d.at(s3d.rect(0.012, 0.012, r=0.002), on=s3d.Frame((0.0, -0.022, +0.455))),
        s3d.at(s3d.rect(0.010, 0.011, r=0.002), on=s3d.Frame((0.0, -0.037, +0.495))),
        s3d.at(s3d.rect(0.010, 0.010, r=0.002), on=s3d.Frame((0.0, -0.039, +0.715))),
        s3d.at(s3d.rect(0.012, 0.014, r=0.002), on=s3d.Frame((0.0, -0.040, +0.730))),
    )
    rammer_plunger = s3d.extrude("revrifle_rammer_plunger", s3d.circle(0.010), h=0.056, on=s3d.Frame((0.0, cyl_y + chamber_orbit, +0.184)))
    for lname in ("revrifle_lever_hinge", "revrifle_lever_arm", "revrifle_rammer_plunger"):
        part_bones[lname] = "bone_loading_lever"

    # 6. ANIMATED `bone_hammer`: Iconic Colt 1855 Root External Right Sidehammer!
    hammer_pivot = (+0.021, -0.034, +0.068)
    hx = +0.0235
    hammer_boss = s3d.extrude("revrifle_hammer_boss", s3d.circle(0.018), h=0.0085, on=s3d.Frame((+0.017, hammer_pivot[1], hammer_pivot[2]), normal=(1, 0, 0), up=(0, 0, 1)))
    hammer_arm = s3d.loft(
        "revrifle_hammer_arm",
        s3d.at(s3d.rect(0.0080, 0.014, r=0.002), on=s3d.Frame((hx, -0.036, +0.068))),
        s3d.at(s3d.rect(0.0080, 0.013, r=0.002), on=s3d.Frame((hx, -0.058, +0.062))),
        s3d.at(s3d.rect(0.0095, 0.013, r=0.002), on=s3d.Frame((hx - 0.006, -0.072, +0.074))),
        s3d.at(s3d.rect(0.0110, 0.012, r=0.002), on=s3d.Frame((+0.008, -0.064, +0.090))),
    )
    hammer_spur = s3d.loft(
        "revrifle_hammer_spur",
        s3d.at(s3d.rect(0.0085, 0.010, r=0.0015), on=s3d.Frame((hx - 0.002, -0.068, +0.064))),
        s3d.at(s3d.rect(0.0095, 0.008, r=0.0015), on=s3d.Frame((hx - 0.001, -0.084, +0.044))),
        s3d.at(s3d.rect(0.0102, 0.006, r=0.0010), on=s3d.Frame((hx, -0.092, +0.030))),
    )
    for hname in ("revrifle_hammer_boss", "revrifle_hammer_arm", "revrifle_hammer_spur"):
        part_bones[hname] = "bone_hammer"

    # 7. ANIMATED `bone_trigger`
    trigger_pivot = (0.0, -0.006, +0.080)
    trigger_blade = s3d.loft(
        "revrifle_trigger",
        s3d.at(s3d.rect(0.0055, 0.009, r=0.001), on=s3d.Frame((0.0, -0.006, +0.080))),
        s3d.at(s3d.rect(0.0055, 0.008, r=0.001), on=s3d.Frame((0.0, +0.012, +0.078))),
        s3d.at(s3d.rect(0.0048, 0.006, r=0.001), on=s3d.Frame((0.0, +0.025, +0.070))),
    )
    part_bones["revrifle_trigger"] = "bone_trigger"

    parts = [
        (buttstock, "oiled_hickory"),
        (buttplate, "aged_brass"),
        (butt_tang, "aged_brass"),
        (brass_rear_body, "aged_brass"),
        (brass_recoil_shield, "aged_brass"),
        (brass_top_strap, "aged_brass"),
        (brass_lower_bridge, "aged_brass"),
        (flash_shield_r, "aged_brass"),
        (flash_shield_l, "aged_brass"),
        (brass_upper_tang, "aged_brass"),
        (trigger_guard, "aged_brass"),
        (guard_spur, "aged_brass"),
        (front_frame, "forged_iron"),
        (arbor_pin, "honed_steel"),
        (forend, "oiled_hickory"),
        (forend_nosecap, "aged_brass"),
        (barrel, "forged_iron"),
        (bore_liner, "blackened_tin"),
        (rear_sight, "forged_iron"),
        (front_sight, "honed_steel"),
        (lever_catch, "forged_iron"),
        *cyl_parts,
        (lever_hinge, "forged_iron"),
        (lever_arm, "forged_iron"),
        (rammer_plunger, "honed_steel"),
        (hammer_boss, "honed_steel"),
        (hammer_arm, "honed_steel"),
        (hammer_spur, "honed_steel"),
        (trigger_blade, "forged_iron"),
    ]

    rig_spec = frig.FirearmRigSpec(
        lock_kind="revolver",
        hammer_pivot=hammer_pivot,
        trigger_pivot=trigger_pivot,
        cylinder_pivot=cylinder_pivot,
        cylinder_step_deg=72.0,  # 5-chamber fluted revolving rifle!
        loading_lever_pivot=lever_pivot,
        loading_lever_open_deg=+44.0,
        bore_y=bore_y,
        muzzle_z=muzzle_z,
        hammer_half_cock_deg=-22.0,
        hammer_full_cock_deg=-52.0,
        hammer_strike_deg=+14.0,
        part_bones=part_bones,
    )
    return parts, 0.008, rig_spec


def _static_wrap(fn):
    def _inner():
        parts, scale, _spec = fn()
        return parts, scale
    return _inner


BUILDERS = {
    "coach_gun": _static_wrap(make_coach_gun),
    "breech_carbine": _static_wrap(make_breech_carbine),
    "dueling_pistol": _static_wrap(make_dueling_pistol),
    "revolving_rifle": _static_wrap(make_revolving_rifle),
}

RIG_BUILDERS = {
    "coach_gun": make_coach_gun,
    "breech_carbine": make_breech_carbine,
    "dueling_pistol": make_dueling_pistol,
    "revolving_rifle": make_revolving_rifle,
}
