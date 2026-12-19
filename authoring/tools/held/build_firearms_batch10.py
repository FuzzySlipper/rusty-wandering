#!/usr/bin/env python3
"""Build Wandering Years' Batch 10 Civilian Frontier & Sidearm Classics
using sand3d 1.7.0 in the canonical held frame:
  origin = right hand palm grip on pistol grip / rifle wrist (0, 0, 0) [or yoke clamp center on dragoon_shoulder_stock]
  Blender +Z -> glTF +Y = barrel / muzzle forward (maps to FPS -Z downrange!)
  Blender -Y -> glTF +Z = top of barrel / sights / hammer spur (maps to FPS +Y up!)
  Blender +X -> glTF +X = right side of gun (lockplate, patchbox, hammer, frizzen)

Batch 10 Lineup (4 rigged firearms + 1 detachable Dragoon shoulder stock):
  1. kentucky_rifle.glb         - 1815s Pennsylvania / Kentucky Long Flintlock Rifle (~1.36 m)
                                  (ultra-slender tiger-maple/walnut full stock running all the way to the
                                   brass nosecap, deeply curved crescent brass buttplate, ornate elongated
                                   brass patchbox, scrolled brass guard + double set triggers, slender full-length
                                   octagonal browned hollow-bore barrel, 3 brass thimbles, full flintlock cock +
                                   gunflint + frizzen + flash pan, and slender striped hickory ramrod!)
  2. dragoon_revolver.glb       - 1848 Heavy Dragoon Horse-Pistol Cap-and-Ball Revolver (~0.40 m)
                                  (chunky walnut grip with heavy brass backstrap & square-back brass trigger
                                   guard, heavy open-top case-hardened frame, massive engraved 6-chamber cylinder
                                   with 6 recessed chamber mouths & 6 rear copper caps, heavy octagonal-to-round
                                   hollow-bore barrel, hinged under-barrel loading lever, AND `bone_stock` mount!)
  3. dragoon_shoulder_stock.glb - Detachable Walnut & Brass Cavalry Shoulder Stock for `dragoon_revolver`
                                  (attaches cleanly to `bone_stock` via MeshJointAttachment with Identity!)
  4. pepperbox_revolver.glb     - 1845s 6-Barrel Rotating Percussion Pepperbox Revolver (~0.22 m)
                                  (curved walnut bag-grip, engraved rounded steel boxlock frame & nipple shield,
                                   animated flat top bar-hammer, curved trigger, AND genuine rotating 6-barrel
                                   fluted hollow-bore steel cluster with 6 rear nipples & copper caps!)
  5. pocket_derringer.glb       - 1850s Philadelphia Percussion Pocket Derringer (~0.17 m)
                                  (palm-sized checkered walnut bird's-head grip, short stubby big-bore hollow
                                   octagonal-to-round barrel with inlaid silver breech bands, compact back-action
                                   percussion lock, animated dolphin hammer + copper cap, tiny oval trigger guard!)
"""

from __future__ import annotations

import math
import sys
from pathlib import Path
from typing import Dict, List, Tuple

import bmesh
import bpy
from mathutils import Vector
import sand3d as s3d

THIS_DIR = Path(__file__).resolve().parent
if str(THIS_DIR) not in sys.path:
    sys.path.insert(0, str(THIS_DIR))

import firearm_rig as frig  # noqa: E402
import weapon_materials as wm  # noqa: E402
from build_firearms_batch8 import _box_part, _hollow_barrel  # noqa: E402


REPO_ROOT = THIS_DIR.parents[2]
OUT_DIR = REPO_ROOT / "authoring" / "assets" / "held" / "batch10-firearms"
TEX_DIR = OUT_DIR / "textures"
PROOF_DIR = OUT_DIR / "proofs"


# ---------------------------------------------------------------------------
# 1. 1815s Pennsylvania / Kentucky Long Flintlock Rifle (1.36 m overall, wrist grip at 0,0,0)
#    Reference: 13_firearms_civilian_sidearms.jpg top row
#      - Ultra-long slender full-length tiger-maple/walnut stock (-0.310 -> +0.995)
#      - Deep crescent curved brass buttplate & ornate elongated brass patchbox on right cheek
#      - Scrolled brass trigger guard + double set triggers
#      - Long slender octagonal browned-iron hollow-bore barrel (+0.072 -> +1.045)
#      - Three delicate brass ramrod thimbles (pinned full-stock — NO military barrel bands!)
#      - Full right flintlock (gooseneck cock + gunflint + snapping steel frizzen + brass flash pan)
#      - Full-length slender striped hickory ramrod (`bone_ramrod`)
# ---------------------------------------------------------------------------
def make_kentucky_rifle() -> Tuple[List[Tuple[bpy.types.Object, str]], float, frig.FirearmRigSpec]:
    s3d.empty_scene()
    s3d.units("m")
    s3d.facets(14)

    part_bones: Dict[str, str] = {}
    bore_y = -0.043
    ramrod_y = -0.016
    muzzle_z = +1.045

    # 1. Iconic ultra-slender dropped-comb Kentucky full-length stock (-0.310 -> +0.995)
    stock_stations = [
        (-0.310, +0.068, 0.036, 0.120, 2.3),  # deep dropped-comb heel-to-toe buttstock
        (-0.235, +0.054, 0.037, 0.098, 2.3),  # ornate patchbox region
        (-0.155, +0.036, 0.036, 0.072, 2.3),  # graceful Roman-nose comb drop
        (-0.075, +0.016, 0.031, 0.044, 2.3),  # slender wrist taper
        ( 0.000,  0.000, 0.029, 0.034, 2.3),  # slender wrist palm grip (origin!)
        (+0.048, -0.015, 0.033, 0.039, 2.6),  # receiver rear
        (+0.115, -0.023, 0.036, 0.043, 2.8),  # flintlock mortise
        (+0.185, -0.025, 0.032, 0.035, 2.6),  # entry thimble shoulder
        (+0.420, -0.026, 0.028, 0.029, 2.5),  # slender pinned forend
        (+0.720, -0.027, 0.026, 0.026, 2.5),
        (+0.985, -0.028, 0.025, 0.024, 2.4),  # slender brass nosecap seat near muzzle!
    ]
    stock = s3d.loft(
        "kentucky_maple_stock",
        *[s3d.at(s3d.superellipse(wx, hy, n=sn), on=s3d.Frame((0.0, y, z))) for z, y, wx, hy, sn in stock_stations],
    )

    # Deep curved crescent brass buttplate + top heel return tang
    buttplate = s3d.loft(
        "kentucky_brass_buttplate",
        s3d.at(s3d.superellipse(0.038, 0.122, n=2.4), on=s3d.Frame((0.0, +0.068, -0.305))),
        s3d.at(s3d.superellipse(0.039, 0.124, n=2.4), on=s3d.Frame((0.0, +0.068, -0.316))),
        s3d.at(s3d.superellipse(0.033, 0.116, n=2.3), on=s3d.Frame((0.0, +0.068, -0.322))),
    )
    butt_tang = _box_part("kentucky_butt_tang", center=(0.0, +0.010, -0.282), size=(0.016, 0.006, 0.064), rot_euler=(math.radians(-12), 0, 0))

    # Iconic ornate elongated Pennsylvania brass patchbox on the right (+X) cheek of the buttstock!
    patchbox = s3d.loft(
        "kentucky_brass_patchbox",
        s3d.at(s3d.rect(0.0040, 0.036, r=0.0018), on=s3d.Frame((+0.0195, +0.062, -0.292))),
        s3d.at(s3d.rect(0.0040, 0.044, r=0.0018), on=s3d.Frame((+0.0195, +0.056, -0.252))),
        s3d.at(s3d.rect(0.0040, 0.038, r=0.0018), on=s3d.Frame((+0.0195, +0.048, -0.205))),
        s3d.at(s3d.rect(0.0040, 0.028, r=0.0018), on=s3d.Frame((+0.0190, +0.041, -0.172))),
        s3d.at(s3d.rect(0.0036, 0.014, r=0.0014), on=s3d.Frame((+0.0185, +0.036, -0.152))),  # pointed finial!
    )
    # Slender brass muzzle nosecap + brass barrel pin escutcheon
    nosecap = s3d.loft(
        "kentucky_brass_nosecap",
        s3d.at(s3d.superellipse(0.027, 0.026, n=2.4), on=s3d.Frame((0.0, -0.028, +0.978))),
        s3d.at(s3d.superellipse(0.026, 0.025, n=2.4), on=s3d.Frame((0.0, -0.028, +1.022))),
    )
    forend_inlay = _box_part("kentucky_forend_inlay", center=(0.0, -0.026, +0.395), size=(0.032, 0.007, 0.022))

    # 2. Long slender full-octagonal browned-iron hollow-bore rifle barrel (+0.072 -> +1.045)
    barrel_stations = [
        (+0.072, 0.0148, 1, 16),
        (+0.360, 0.0138, 1, 16),
        (+0.720, 0.0132, 1, 16),
        (muzzle_z, 0.0128, 1, 16),  # graceful slender octagonal hollow muzzle!
    ]
    barrel, bore_liner = _hollow_barrel("kentucky_barrel", barrel_stations, y_center=bore_y, bore_radius=0.0070, bore_depth=0.320)
    breech_tang = s3d.loft(
        "kentucky_breech_tang",
        s3d.at(s3d.rect(0.014, 0.005, r=0.001), on=s3d.Frame((0.0, -0.047, +0.075))),
        s3d.at(s3d.rect(0.012, 0.004, r=0.001), on=s3d.Frame((0.0, -0.035, +0.044))),
        s3d.at(s3d.rect(0.008, 0.003, r=0.001), on=s3d.Frame((0.0, -0.019, +0.015))),
    )
    rear_sight = _box_part("kentucky_rear_sight", center=(0.0, bore_y - 0.016, +0.345), size=(0.010, 0.007, 0.026))
    front_sight = s3d.loft(
        "kentucky_front_sight",
        s3d.at(s3d.rect(0.0032, 0.006, r=0.0004), on=s3d.Frame((0.0, bore_y - 0.012, +1.018))),
        s3d.at(s3d.rect(0.0020, 0.004, r=0.0003), on=s3d.Frame((0.0, bore_y - 0.019, +1.022))),
    )

    # 3. Three delicate brass under-stock ramrod thimbles (entry, mid, front — NO barrel bands!)
    pipe_entry = s3d.extrude("kentucky_pipe_entry", s3d.circle(0.0138), h=0.034, on=s3d.Frame((0.0, ramrod_y, +0.435)))
    pipe_mid = s3d.extrude("kentucky_pipe_mid", s3d.circle(0.0130), h=0.028, on=s3d.Frame((0.0, ramrod_y, +0.715)))
    pipe_front = s3d.extrude("kentucky_pipe_front", s3d.circle(0.0128), h=0.028, on=s3d.Frame((0.0, ramrod_y, +0.925)))

    # 4. Graceful scrolled brass Kentucky trigger guard + double set triggers
    guard_frames = [
        (-0.030, +0.018, +0.92, -0.39, 0.012, 0.0048),
        (+0.026, -0.002, +0.92, +0.39, 0.012, 0.0048),
        (+0.044, +0.020, +0.80, +0.60, 0.013, 0.0048),
        (+0.088, +0.028, +1.00,  0.00, 0.013, 0.0048),
        (+0.122, +0.017, +0.76, -0.65, 0.013, 0.0048),
        (+0.138, -0.005, +0.88, -0.47, 0.012, 0.0048),
        (+0.175, -0.007, +1.00,  0.00, 0.011, 0.0048),
    ]
    trigger_guard = s3d.loft(
        "kentucky_trigger_guard",
        *[
            s3d.at(s3d.rect(wx, th, r=0.0012), on=s3d.Frame((0.0, y, z), normal=(0.0, ty, tz), up=(1.0, 0.0, 0.0)))
            for z, y, tz, ty, wx, th in guard_frames
        ],
    )
    set_trigger = _box_part("kentucky_set_trigger", center=(0.0, +0.005, +0.072), size=(0.0042, 0.020, 0.0050), rot_euler=(math.radians(-10), 0, 0))

    # 5. Full Right-Side (+X) Flintlock: lockplate, brass flash pan, V-spring, left brass sideplate, gooseneck cock & frizzen
    lock_x = +0.0185
    lockplate = s3d.loft(
        "kentucky_lockplate",
        s3d.at(s3d.rect(0.0058, 0.013, r=0.002), on=s3d.Frame((lock_x, -0.024, +0.052))),
        s3d.at(s3d.rect(0.0064, 0.028, r=0.003), on=s3d.Frame((lock_x, -0.024, +0.084))),
        s3d.at(s3d.rect(0.0064, 0.028, r=0.003), on=s3d.Frame((lock_x, -0.025, +0.134))),
        s3d.at(s3d.rect(0.0054, 0.017, r=0.002), on=s3d.Frame((lock_x, -0.026, +0.166))),
    )
    flash_pan = _box_part("kentucky_flash_pan", center=(lock_x + 0.0082, -0.042, +0.128), size=(0.017, 0.010, 0.021))
    frizzen_spring = s3d.loft(
        "kentucky_frizzen_spring",
        s3d.at(s3d.rect(0.0055, 0.0044, r=0.001), on=s3d.Frame((lock_x + 0.0045, -0.031, +0.142))),
        s3d.at(s3d.rect(0.0055, 0.0044, r=0.001), on=s3d.Frame((lock_x + 0.0045, -0.023, +0.163))),
        s3d.at(s3d.rect(0.0055, 0.0044, r=0.001), on=s3d.Frame((lock_x + 0.0045, -0.018, +0.144))),
    )
    sideplate = s3d.loft(
        "kentucky_brass_sideplate",
        s3d.at(s3d.rect(0.0044, 0.013, r=0.002), on=s3d.Frame((-0.0185, -0.024, +0.072))),
        s3d.at(s3d.rect(0.0044, 0.017, r=0.002), on=s3d.Frame((-0.0185, -0.024, +0.108))),
        s3d.at(s3d.rect(0.0044, 0.014, r=0.002), on=s3d.Frame((-0.0185, -0.025, +0.146))),
    )

    cock_pivot = (lock_x + 0.0058, -0.025, +0.096)
    cock_x = lock_x + 0.0084
    cock_boss = s3d.extrude("kentucky_cock_boss", s3d.circle(0.0185), h=0.0085, on=s3d.Frame((lock_x + 0.002, cock_pivot[1], cock_pivot[2]), normal=(1, 0, 0), up=(0, 0, 1)))
    cock_neck = s3d.loft(
        "kentucky_cock_neck",
        s3d.at(s3d.rect(0.0075, 0.013, r=0.002), on=s3d.Frame((cock_x, -0.027, +0.096))),
        s3d.at(s3d.rect(0.0075, 0.012, r=0.002), on=s3d.Frame((cock_x, -0.049, +0.086))),
        s3d.at(s3d.rect(0.0075, 0.011, r=0.002), on=s3d.Frame((cock_x, -0.066, +0.095))),
        s3d.at(s3d.rect(0.0085, 0.013, r=0.002), on=s3d.Frame((cock_x, -0.080, +0.105))),
    )
    cock_jaw_lower = _box_part("kentucky_cock_jaw_l", center=(cock_x + 0.001, -0.070, +0.111), size=(0.013, 0.006, 0.023), rot_euler=(math.radians(16), 0, 0))
    cock_jaw_upper = _box_part("kentucky_cock_jaw_u", center=(cock_x + 0.001, -0.082, +0.108), size=(0.013, 0.006, 0.019), rot_euler=(math.radians(16), 0, 0))
    cock_jaw_screw = s3d.loft(
        "kentucky_cock_screw",
        s3d.at(s3d.circle(0.0068), on=s3d.Frame((cock_x + 0.001, -0.084, +0.104), normal=(0, -1, 0), up=(1, 0, 0))),
        s3d.at(s3d.circle(0.0130), on=s3d.Frame((cock_x + 0.001, -0.094, +0.101), normal=(0, -1, 0), up=(1, 0, 0))),
        s3d.at(s3d.circle(0.0086), on=s3d.Frame((cock_x + 0.001, -0.100, +0.100), normal=(0, -1, 0), up=(1, 0, 0))),
    )
    gunflint = s3d.loft(
        "kentucky_gunflint",
        s3d.at(s3d.rect(0.013, 0.0076, r=0.001), on=s3d.Frame((cock_x + 0.001, -0.076, +0.107))),
        s3d.at(s3d.rect(0.013, 0.0055, r=0.0008), on=s3d.Frame((cock_x + 0.001, -0.073, +0.124))),
        s3d.at(s3d.rect(0.012, 0.0022, r=0.0004), on=s3d.Frame((cock_x + 0.001, -0.070, +0.134))),
    )
    for cname in ("kentucky_cock_boss", "kentucky_cock_neck", "kentucky_cock_jaw_l", "kentucky_cock_jaw_u", "kentucky_cock_screw", "kentucky_gunflint"):
        part_bones[cname] = "bone_hammer"

    frizzen_pivot = (lock_x + 0.0072, -0.036, +0.143)
    frizzen_pan_cover = _box_part("kentucky_frizzen_cover", center=(lock_x + 0.0092, -0.048, +0.130), size=(0.016, 0.0055, 0.024))
    frizzen_steel = s3d.loft(
        "kentucky_frizzen_steel",
        s3d.at(s3d.rect(0.015, 0.0055, r=0.001), on=s3d.Frame((lock_x + 0.0092, -0.048, +0.141))),
        s3d.at(s3d.rect(0.015, 0.0055, r=0.001), on=s3d.Frame((lock_x + 0.0092, -0.070, +0.145))),
        s3d.at(s3d.rect(0.014, 0.0046, r=0.001), on=s3d.Frame((lock_x + 0.0092, -0.090, +0.152))),
    )
    part_bones["kentucky_frizzen_cover"] = "bone_frizzen"
    part_bones["kentucky_frizzen_steel"] = "bone_frizzen"

    trigger_pivot = (0.0, -0.008, +0.094)
    trigger_blade = s3d.loft(
        "kentucky_trigger",
        s3d.at(s3d.rect(0.0048, 0.008, r=0.001), on=s3d.Frame((0.0, -0.009, +0.094))),
        s3d.at(s3d.rect(0.0048, 0.007, r=0.001), on=s3d.Frame((0.0, +0.009, +0.092))),
        s3d.at(s3d.rect(0.0044, 0.005, r=0.001), on=s3d.Frame((0.0, +0.020, +0.084))),
    )
    part_bones["kentucky_trigger"] = "bone_trigger"

    # 6. Full-length slender striped hickory ramrod (`bone_ramrod`)
    ramrod_pivot = (0.0, ramrod_y, +0.720)
    ramrod_shaft = s3d.loft(
        "kentucky_ramrod_shaft",
        s3d.at(s3d.circle(0.0068), on=s3d.Frame((0.0, ramrod_y, +0.360))),
        s3d.at(s3d.circle(0.0078), on=s3d.Frame((0.0, ramrod_y, +1.015))),
    )
    ramrod_tip = s3d.loft(
        "kentucky_ramrod_tip",
        s3d.at(s3d.circle(0.0086), on=s3d.Frame((0.0, ramrod_y, +1.012))),
        s3d.at(s3d.circle(0.0112), on=s3d.Frame((0.0, ramrod_y, +1.036))),
        s3d.at(s3d.circle(0.0106), on=s3d.Frame((0.0, ramrod_y, +1.042))),
    )
    part_bones["kentucky_ramrod_shaft"] = "bone_ramrod"
    part_bones["kentucky_ramrod_tip"] = "bone_ramrod"

    parts = [
        (stock, "oiled_hickory"),
        (buttplate, "aged_brass"),
        (butt_tang, "aged_brass"),
        (patchbox, "aged_brass"),
        (nosecap, "aged_brass"),
        (forend_inlay, "aged_brass"),
        (barrel, "forged_iron"),
        (bore_liner, "blackened_tin"),
        (breech_tang, "forged_iron"),
        (rear_sight, "forged_iron"),
        (front_sight, "aged_brass"),
        (pipe_entry, "aged_brass"),
        (pipe_mid, "aged_brass"),
        (pipe_front, "aged_brass"),
        (trigger_guard, "aged_brass"),
        (set_trigger, "forged_iron"),
        (lockplate, "forged_iron"),
        (flash_pan, "aged_brass"),
        (frizzen_spring, "honed_steel"),
        (sideplate, "aged_brass"),
        (cock_boss, "forged_iron"),
        (cock_neck, "forged_iron"),
        (cock_jaw_lower, "forged_iron"),
        (cock_jaw_upper, "forged_iron"),
        (cock_jaw_screw, "honed_steel"),
        (gunflint, "honed_steel"),
        (frizzen_pan_cover, "honed_steel"),
        (frizzen_steel, "honed_steel"),
        (trigger_blade, "forged_iron"),
        (ramrod_shaft, "end_grain_wood"),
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
        ramrod_draw_dz=0.710,
        ramrod_ram_depth=0.310,
        hammer_half_cock_deg=-24.0,
        hammer_full_cock_deg=-54.0,
        hammer_strike_deg=+14.0,
        frizzen_open_deg=+72.0,
        part_bones=part_bones,
    )
    return parts, 0.008, rig_spec


# ---------------------------------------------------------------------------
# 2. 1848 Heavy Dragoon Horse-Pistol Cap-and-Ball Revolver (~0.40 m overall)
#    Reference: 13_firearms_civilian_sidearms.jpg bottom-left
#      - Beefier horse-pistol scale than our 1851 Navy: massive 53mm cylinder, heavy octagonal-to-round
#        hollow barrel with beefy Dragoon lug, iconic SQUARE-BACK antique brass trigger guard, brass backstrap
#        with shoulder-stock notch, hinged under-barrel loading lever, central spur hammer, AND `bone_stock`!
# ---------------------------------------------------------------------------
def make_dragoon_revolver() -> Tuple[List[Tuple[bpy.types.Object, str]], float, frig.FirearmRigSpec]:
    s3d.empty_scene()
    s3d.units("m")
    s3d.facets(16)

    part_bones: Dict[str, str] = {}
    bore_y = -0.060
    cyl_radius = 0.0265      # beefy 53mm .44-cal Heavy Dragoon cylinder!
    chamber_orbit = 0.0148
    cyl_y = bore_y + chamber_orbit  # -0.0452: top chamber dead-center on bore_y!
    cyl_z0 = +0.046
    cyl_z1 = +0.110          # long 64mm heavy Dragoon cylinder!
    muzzle_z = +0.324

    # 1. Heavy flared dark-walnut Dragoon grip + brass backstrap + flat brass buttplate
    grip_curve = [
        (+0.096, -0.038, +0.96, -0.28, 0.052, 0.035),  # beefy flared Dragoon butt
        (+0.068, -0.028, +0.92, -0.39, 0.046, 0.034),
        (+0.036, -0.013, +0.86, -0.51, 0.040, 0.033),
        (+0.006, +0.002, +0.76, -0.65, 0.037, 0.032),
        (-0.018, +0.018, +0.52, -0.85, 0.038, 0.032),
        (-0.034, +0.033, +0.18, -0.98, 0.036, 0.031),  # seated cleanly inside steel recoil shield!
    ]
    grip_wood = s3d.loft(
        "drag_walnut_grip",
        *[
            s3d.at(s3d.superellipse(dfb, wlr, n=2.4), on=s3d.Frame((0.0, y, z), normal=(0.0, ny, nz), up=(1.0, 0.0, 0.0)))
            for y, z, ny, nz, dfb, wlr in grip_curve
        ],
    )
    backstrap = s3d.loft(
        "drag_brass_backstrap",
        *[
            s3d.at(
                s3d.rect(0.010, 0.022, r=0.002),
                on=s3d.Frame((0.0, y - (-nz) * (dfb * 0.46), z - ny * (dfb * 0.46)), normal=(0.0, ny, nz), up=(1.0, 0.0, 0.0)),
            )
            for y, z, ny, nz, dfb, _wlr in grip_curve
        ],
    )
    butt_cap = s3d.extrude(
        "drag_brass_butt",
        s3d.superellipse(0.056, 0.037, n=2.4),
        h=0.008,
        on=s3d.Frame((0.0, +0.094, -0.037), normal=(0.0, +0.96, -0.28), up=(1.0, 0.0, 0.0)),
    )

    # 2. Iconic 1st/2nd Model Dragoon SQUARE-BACK antique brass trigger guard & frontstrap!
    guard_frames = [
        (-0.015, +0.092, +0.34, -0.94, 0.019, 0.0075),
        (-0.002, +0.058, +0.44, -0.90, 0.018, 0.0070),
        (+0.014, +0.024, +0.58, -0.81, 0.018, 0.0065),
        (+0.028, -0.004, +0.35, +0.94, 0.017, 0.0060),  # crisp square-back corner drop!
        (+0.034, +0.028, +0.86, +0.51, 0.017, 0.0055),  # square rear lower corner
        (+0.072, +0.028, +1.00,  0.00, 0.017, 0.0055),  # flat bottom bar
        (+0.098, +0.016, +0.72, -0.69, 0.017, 0.0055),
        (+0.106, -0.008, +0.52, -0.85, 0.018, 0.0060),
        (+0.110, -0.016, +1.00,  0.00, 0.020, 0.0065),
    ]
    trigger_guard = s3d.loft(
        "drag_trigger_guard",
        *[
            s3d.at(s3d.rect(wx, th, r=0.0012), on=s3d.Frame((0.0, y, z), normal=(0.0, ty, tz), up=(1.0, 0.0, 0.0)))
            for z, y, tz, ty, wx, th in guard_frames
        ],
    )
    brass_frame_plate = _box_part("drag_brass_frame_plate", center=(0.0, -0.014, +0.064), size=(0.034, 0.012, 0.096))

    # 3. Heavy Open-Top Steel Frame + Massive Recoil Shield + Arbor Pin
    lower_frame = _box_part("drag_lower_frame", center=(0.0, -0.022, +0.078), size=(0.035, 0.018, 0.112))
    recoil_shield = s3d.extrude("drag_recoil_shield", s3d.circle(cyl_radius * 2.04), h=0.021, on=s3d.Frame((0.0, cyl_y, +0.025)))
    frame_housing = _box_part("drag_frame_housing", center=(0.0, -0.032, +0.027), size=(0.035, 0.044, 0.032))
    arbor_pin = s3d.extrude("drag_arbor_pin", s3d.circle(0.013), h=0.108, on=s3d.Frame((0.0, cyl_y, +0.032)))

    # 4. Iconic Heavy Dragoon PART-OCTAGONAL-TO-ROUND Hollow-Bore Barrel (+0.114 -> +0.324) + Beefy Lug & Wedge!
    barrel_stations = [
        (+0.114, 0.0162, 1, 16),  # massive octagonal breech section
        (+0.174, 0.0156, 1, 16),  # octagonal-to-round transition!
        (+0.184, 0.0146, 0, 16),  # heavy round front barrel!
        (+0.260, 0.0142, 0, 16),
        (muzzle_z, 0.0138, 0, 16),
    ]
    barrel, bore_liner = _hollow_barrel("drag_barrel", barrel_stations, y_center=bore_y, bore_radius=0.0074, bore_depth=0.175)
    barrel_lug = s3d.loft(
        "drag_barrel_lug",
        s3d.at(s3d.rect(0.032, 0.044, r=0.003), on=s3d.Frame((0.0, -0.040, +0.113))),
        s3d.at(s3d.rect(0.031, 0.044, r=0.003), on=s3d.Frame((0.0, -0.040, +0.162))),
        s3d.at(s3d.rect(0.025, 0.028, r=0.002), on=s3d.Frame((0.0, -0.045, +0.180))),
    )
    barrel_wedge = _box_part("drag_barrel_wedge", center=(0.0, -0.044, +0.138), size=(0.040, 0.010, 0.016))
    lever_catch = _box_part("drag_lever_catch", center=(0.0, -0.044, +0.306), size=(0.012, 0.013, 0.014))
    front_sight = s3d.loft(
        "drag_front_sight",
        s3d.at(s3d.rect(0.0038, 0.007, r=0.0005), on=s3d.Frame((0.0, bore_y - 0.013, +0.308))),
        s3d.at(s3d.rect(0.0024, 0.005, r=0.0004), on=s3d.Frame((0.0, bore_y - 0.021, +0.312))),
    )

    # 5. ANIMATED `bone_cylinder`: Massive 6-Chamber Engraved Dragoon Cylinder + 6 Chamber Mouths + 6 Copper Caps
    cyl_pivot = (0.0, cyl_y, (cyl_z0 + cyl_z1) * 0.5)
    cyl_body = s3d.loft(
        "drag_cylinder_body",
        s3d.at(s3d.circle(cyl_radius * 1.92), on=s3d.Frame((0.0, cyl_y, cyl_z0))),
        s3d.at(s3d.circle(cyl_radius * 2.00), on=s3d.Frame((0.0, cyl_y, cyl_z0 + 0.007))),
        s3d.at(s3d.circle(cyl_radius * 2.00), on=s3d.Frame((0.0, cyl_y, cyl_z1 - 0.005))),
        s3d.at(s3d.circle(cyl_radius * 1.88), on=s3d.Frame((0.0, cyl_y, cyl_z1))),
    )
    part_bones["drag_cylinder_body"] = "bone_cylinder"
    cyl_parts: List[Tuple[bpy.types.Object, str]] = [(cyl_body, "forged_iron")]

    for idx in range(6):
        ang = -math.pi * 0.5 + idx * (math.pi / 3.0)
        cx = chamber_orbit * math.cos(ang)
        cy = cyl_y + chamber_orbit * math.sin(ang)
        ch_mouth = s3d.extrude(f"drag_chamber_mouth_{idx}", s3d.circle(0.0110), h=0.004, on=s3d.Frame((cx, cy, cyl_z1 - 0.0025)))
        nip = s3d.loft(
            f"drag_cyl_nipple_{idx}",
            s3d.at(s3d.circle(0.0080), on=s3d.Frame((cx, cy, cyl_z0 + 0.001))),
            s3d.at(s3d.circle(0.0062), on=s3d.Frame((cx, cy, cyl_z0 - 0.007))),
        )
        cap = s3d.loft(
            f"drag_cyl_cap_{idx}",
            s3d.at(s3d.circle(0.0076), on=s3d.Frame((cx, cy, cyl_z0 - 0.005))),
            s3d.at(s3d.circle(0.0070), on=s3d.Frame((cx, cy, cyl_z0 - 0.012))),
        )
        rib_r = cyl_radius * 0.99
        rx = rib_r * math.cos(ang + math.pi / 6.0)
        ry = cyl_y + rib_r * math.sin(ang + math.pi / 6.0)
        rib = s3d.extrude(f"drag_cyl_rib_{idx}", s3d.circle(0.0042), h=0.044, on=s3d.Frame((rx, ry, cyl_z0 + 0.011)))
        for cname in (ch_mouth.name, nip.name, cap.name, rib.name):
            part_bones[cname] = "bone_cylinder"
        cyl_parts.extend([
            (ch_mouth, "blackened_tin"),
            (nip, "aged_brass"),
            (cap, "aged_copper"),
            (rib, "honed_steel"),
        ])

    # 6. ANIMATED `bone_loading_lever`: Heavy Dragoon Hinged Loading Lever + Rammer Plunger
    lever_pivot = (0.0, -0.025, +0.158)
    lever_hinge = s3d.extrude("drag_lever_hinge", s3d.circle(0.019), h=0.020, on=s3d.Frame((-0.010, lever_pivot[1], lever_pivot[2]), normal=(1, 0, 0), up=(0, 0, 1)))
    lever_arm = s3d.loft(
        "drag_lever_arm",
        s3d.at(s3d.rect(0.013, 0.013, r=0.002), on=s3d.Frame((0.0, -0.025, +0.158))),
        s3d.at(s3d.rect(0.011, 0.011, r=0.002), on=s3d.Frame((0.0, -0.036, +0.196))),
        s3d.at(s3d.rect(0.010, 0.010, r=0.002), on=s3d.Frame((0.0, -0.038, +0.298))),
        s3d.at(s3d.rect(0.012, 0.014, r=0.002), on=s3d.Frame((0.0, -0.039, +0.310))),
    )
    rammer_plunger = s3d.extrude("drag_rammer_plunger", s3d.circle(0.011), h=0.046, on=s3d.Frame((0.0, cyl_y + chamber_orbit, +0.112)))
    for lname in ("drag_lever_hinge", "drag_lever_arm", "drag_rammer_plunger"):
        part_bones[lname] = "bone_loading_lever"

    # 7. ANIMATED `bone_hammer` & `bone_trigger`
    hammer_pivot = (0.0, -0.031, +0.027)
    hammer_body = s3d.loft(
        "drag_hammer_body",
        s3d.at(s3d.rect(0.011, 0.017, r=0.002), on=s3d.Frame((0.0, -0.033, +0.027))),
        s3d.at(s3d.rect(0.011, 0.017, r=0.002), on=s3d.Frame((0.0, -0.056, +0.021))),
        s3d.at(s3d.rect(0.011, 0.015, r=0.002), on=s3d.Frame((0.0, -0.074, +0.028))),
        s3d.at(s3d.rect(0.011, 0.012, r=0.002), on=s3d.Frame((0.0, -0.069, +0.041))),
    )
    hammer_spur = s3d.loft(
        "drag_hammer_spur",
        s3d.at(s3d.rect(0.011, 0.011, r=0.0015), on=s3d.Frame((0.0, -0.070, +0.021))),
        s3d.at(s3d.rect(0.012, 0.009, r=0.0015), on=s3d.Frame((0.0, -0.082, +0.001))),
        s3d.at(s3d.rect(0.013, 0.007, r=0.0010), on=s3d.Frame((0.0, -0.088, -0.012))),
    )
    part_bones["drag_hammer_body"] = "bone_hammer"
    part_bones["drag_hammer_spur"] = "bone_hammer"

    trigger_pivot = (0.0, -0.012, +0.064)
    trigger_blade = s3d.loft(
        "drag_trigger",
        s3d.at(s3d.rect(0.0055, 0.009, r=0.001), on=s3d.Frame((0.0, -0.012, +0.064))),
        s3d.at(s3d.rect(0.0055, 0.008, r=0.001), on=s3d.Frame((0.0, +0.006, +0.062))),
        s3d.at(s3d.rect(0.0050, 0.006, r=0.001), on=s3d.Frame((0.0, +0.019, +0.054))),
    )
    part_bones["drag_trigger"] = "bone_trigger"

    parts = [
        (grip_wood, "oiled_hickory"),
        (backstrap, "aged_brass"),
        (butt_cap, "aged_brass"),
        (trigger_guard, "aged_brass"),
        (brass_frame_plate, "aged_brass"),
        (lower_frame, "forged_iron"),
        (recoil_shield, "forged_iron"),
        (frame_housing, "forged_iron"),
        (arbor_pin, "honed_steel"),
        (barrel, "forged_iron"),
        (bore_liner, "blackened_tin"),
        (barrel_lug, "forged_iron"),
        (barrel_wedge, "honed_steel"),
        (lever_catch, "forged_iron"),
        (front_sight, "aged_brass"),
        *cyl_parts,
        (lever_hinge, "forged_iron"),
        (lever_arm, "forged_iron"),
        (rammer_plunger, "honed_steel"),
        (hammer_body, "honed_steel"),
        (hammer_spur, "honed_steel"),
        (trigger_blade, "forged_iron"),
    ]

    rig_spec = frig.FirearmRigSpec(
        lock_kind="revolver",
        hammer_pivot=hammer_pivot,
        frizzen_pivot=None,
        trigger_pivot=trigger_pivot,
        ramrod_pivot=None,
        bore_y=bore_y,
        muzzle_z=muzzle_z,
        cylinder_pivot=cyl_pivot,
        loading_lever_pivot=lever_pivot,
        loading_lever_open_deg=+54.0,
        hammer_half_cock_deg=-20.0,
        hammer_full_cock_deg=-52.0,
        hammer_strike_deg=+8.0,
        stock_mount_pivot=(0.0, +0.015, -0.014),
        part_bones=part_bones,
    )
    return parts, 0.008, rig_spec


# ---------------------------------------------------------------------------
# 3. Detachable Dragoon Walnut & Brass Shoulder Stock (static GLB -> attaches to `bone_stock` with Identity!)
#    Reference: 13_firearms_civilian_sidearms.jpg bottom-second
#    Origin (0, 0, 0) matches `dragoon_revolver`'s `bone_stock` at (0.0, +0.015, -0.014) so the
#    upper antique brass yoke hugs the Dragoon's frame tang and the lower brass clasp & thumbscrew
#    lock squarely onto the Dragoon's brass butt base!
# ---------------------------------------------------------------------------
def make_dragoon_shoulder_stock() -> Tuple[List[Tuple[bpy.types.Object, str]], float]:
    s3d.empty_scene()
    s3d.units("m")
    s3d.facets(14)

    # 1. Walnut cavalry carbine shoulder stock sweeping cleanly backward from brass yoke (-0.025 -> -0.305)
    stock_stations = [
        (-0.305, +0.044, 0.042, 0.118, 2.4),  # full shoulder buttstock
        (-0.225, +0.032, 0.041, 0.096, 2.4),
        (-0.145, +0.020, 0.038, 0.072, 2.4),
        (-0.075, +0.010, 0.036, 0.052, 2.5),
        (-0.022, +0.004, 0.036, 0.044, 2.6),  # seated cleanly inside front brass yoke collar!
    ]
    stock = s3d.loft(
        "dstock_walnut_body",
        *[s3d.at(s3d.superellipse(wx, hy, n=sn), on=s3d.Frame((0.0, y, z))) for z, y, wx, hy, sn in stock_stations],
    )
    buttplate = s3d.loft(
        "dstock_brass_buttplate",
        s3d.at(s3d.superellipse(0.044, 0.120, n=2.5), on=s3d.Frame((0.0, +0.044, -0.300))),
        s3d.at(s3d.superellipse(0.045, 0.122, n=2.5), on=s3d.Frame((0.0, +0.044, -0.312))),
        s3d.at(s3d.superellipse(0.038, 0.114, n=2.4), on=s3d.Frame((0.0, +0.044, -0.318))),
    )
    butt_tang = _box_part("dstock_butt_tang", center=(0.0, -0.014, -0.282), size=(0.018, 0.006, 0.050), rot_euler=(math.radians(-10), 0, 0))

    # 2. Tarnished antique brass front yoke collar + twin upper/lower clamping jaws + thumb-screw!
    yoke_collar = s3d.loft(
        "dstock_yoke_collar",
        s3d.at(s3d.superellipse(0.039, 0.048, n=2.5), on=s3d.Frame((0.0, +0.004, -0.032))),
        s3d.at(s3d.superellipse(0.038, 0.052, n=2.5), on=s3d.Frame((0.0, +0.002, -0.004))),
    )
    # Upper brass yoke forks sweeping forward-up to clasp Dragoon's frame tang & recoil shield!
    upper_arm_r = s3d.loft(
        "dstock_upper_arm_r",
        s3d.at(s3d.rect(0.009, 0.016, r=0.002), on=s3d.Frame((+0.015, -0.014, -0.006))),
        s3d.at(s3d.rect(0.008, 0.014, r=0.002), on=s3d.Frame((+0.017, -0.032, +0.016))),
        s3d.at(s3d.rect(0.008, 0.014, r=0.002), on=s3d.Frame((+0.018, -0.046, +0.038))),
    )
    upper_arm_l = s3d.loft(
        "dstock_upper_arm_l",
        s3d.at(s3d.rect(0.009, 0.016, r=0.002), on=s3d.Frame((-0.015, -0.014, -0.006))),
        s3d.at(s3d.rect(0.008, 0.014, r=0.002), on=s3d.Frame((-0.017, -0.032, +0.016))),
        s3d.at(s3d.rect(0.008, 0.014, r=0.002), on=s3d.Frame((-0.018, -0.046, +0.038))),
    )
    # Lower brass clasp shoe & locking thumbscrew gripping Dragoon's brass butt base (solid strap oriented along +Y!)
    lower_clasp = s3d.loft(
        "dstock_lower_clasp",
        s3d.at(s3d.rect(0.016, 0.036, r=0.002), on=s3d.Frame((0.0, +0.018, -0.016), normal=(0, 1, 0), up=(1, 0, 0))),
        s3d.at(s3d.rect(0.015, 0.036, r=0.002), on=s3d.Frame((0.0, +0.052, -0.022), normal=(0, 1, 0), up=(1, 0, 0))),
        s3d.at(s3d.rect(0.016, 0.038, r=0.002), on=s3d.Frame((0.0, +0.084, -0.022), normal=(0, 1, 0), up=(1, 0, 0))),
    )
    clamp_screw = s3d.loft(
        "dstock_clamp_screw",
        s3d.at(s3d.circle(0.007), on=s3d.Frame((0.0, +0.086, -0.022), normal=(0, 1, 0), up=(1, 0, 0))),
        s3d.at(s3d.circle(0.016), on=s3d.Frame((0.0, +0.098, -0.022), normal=(0, 1, 0), up=(1, 0, 0))),
    )
    # Scrolled brass underside sling loop on stock wrist
    sling_loop = s3d.loft(
        "dstock_sling_loop",
        s3d.at(s3d.rect(0.010, 0.005, r=0.001), on=s3d.Frame((0.0, +0.032, -0.056))),
        s3d.at(s3d.rect(0.010, 0.005, r=0.001), on=s3d.Frame((0.0, +0.052, -0.086))),
        s3d.at(s3d.rect(0.010, 0.005, r=0.001), on=s3d.Frame((0.0, +0.044, -0.118))),
    )

    parts = [
        (stock, "oiled_hickory"),
        (buttplate, "aged_brass"),
        (butt_tang, "aged_brass"),
        (yoke_collar, "aged_brass"),
        (upper_arm_r, "aged_brass"),
        (upper_arm_l, "aged_brass"),
        (lower_clasp, "aged_brass"),
        (clamp_screw, "honed_steel"),
        (sling_loop, "aged_brass"),
    ]
    return parts, 0.008


# ---------------------------------------------------------------------------
# 4. 1845s 6-Barrel Rotating Percussion Pepperbox Revolver (~0.22 m overall)
#    Reference: 13_firearms_civilian_sidearms.jpg bottom-third
#      - Curved dark walnut bag-grip + engraved rounded steel boxlock frame & nipple shield
#      - ANIMATED `bone_cylinder`: TRUE 6-BARREL FLUTED ROTATING STEEL CLUSTER (6 genuine hollow-bore
#        barrels bundled around central spindle + 6 rear brass nipples & copper caps rotating 60 deg!)
#      - ANIMATED `bone_hammer`: classic Allen & Thurber flat top bar-hammer hinging across the shield!
#      - ANIMATED `bone_trigger`: slim curved double-action trigger inside rounded iron guard!
# ---------------------------------------------------------------------------
def make_pepperbox_revolver() -> Tuple[List[Tuple[bpy.types.Object, str]], float, frig.FirearmRigSpec]:
    s3d.empty_scene()
    s3d.units("m")
    s3d.facets(14)

    part_bones: Dict[str, str] = {}
    cyl_y = -0.038
    cluster_orbit = 0.0138   # 6 barrels arranged at r=13.8mm around central spindle!
    bore_y = cyl_y - cluster_orbit  # top barrel at y = -0.0518
    cyl_z0 = +0.052
    muzzle_z = +0.168        # 116mm rotating 6-barrel cluster!

    # 1. Plump curved dark-walnut 1840s bag-grip (consistent up=(1,0,0) -> zero twist!)
    grip_stations = [
        s3d.at(s3d.ellipse(0.024, 0.022), on=s3d.Frame((0.0, +0.072, -0.044), normal=(0.0, 0.84, -0.54), up=(1, 0, 0))),
        s3d.at(s3d.ellipse(0.038, 0.030), on=s3d.Frame((0.0, +0.056, -0.036), normal=(0.0, 0.80, -0.60), up=(1, 0, 0))),
        s3d.at(s3d.superellipse(0.035, 0.029, n=2.3), on=s3d.Frame((0.0, +0.026, -0.018), normal=(0.0, 0.68, -0.73), up=(1, 0, 0))),
        s3d.at(s3d.superellipse(0.032, 0.028, n=2.4), on=s3d.Frame((0.0,  0.000,  0.000), normal=(0.0, 0.50, -0.86), up=(1, 0, 0))),
        s3d.at(s3d.superellipse(0.033, 0.029, n=2.5), on=s3d.Frame((0.0, -0.022, +0.022), normal=(0.0, 0.22, -0.98), up=(1, 0, 0))),
    ]
    grip = s3d.loft("pbox_walnut_grip", *grip_stations)

    # 2. Engraved rounded steel boxlock frame + curved nipple shield collar + oval iron trigger guard!
    frame_body = s3d.loft(
        "pbox_boxlock_frame",
        s3d.at(s3d.superellipse(0.030, 0.044, n=2.5), on=s3d.Frame((0.0, -0.026, +0.016))),
        s3d.at(s3d.superellipse(0.033, 0.050, n=2.5), on=s3d.Frame((0.0, -0.034, +0.042))),
        s3d.at(s3d.superellipse(0.032, 0.048, n=2.5), on=s3d.Frame((0.0, -0.034, +0.056))),
    )
    # Protective curved iron nipple shield collar wrapping the rear of the 6-barrel cluster!
    nipple_shield = s3d.extrude("pbox_nipple_shield", s3d.circle(0.051), h=0.022, on=s3d.Frame((0.0, cyl_y, +0.038)))
    spindle = s3d.extrude("pbox_spindle", s3d.circle(0.012), h=0.125, on=s3d.Frame((0.0, cyl_y, +0.042)))

    guard_frames = [
        (+0.004, +0.006, +0.90, -0.44, 0.012, 0.0045),
        (+0.020, -0.004, +0.90, +0.44, 0.012, 0.0045),
        (+0.028, +0.018, +0.76, +0.65, 0.013, 0.0045),
        (+0.044, +0.025, +1.00,  0.00, 0.013, 0.0045),
        (+0.056, +0.014, +0.64, -0.77, 0.013, 0.0045),
        (+0.054, -0.014, +0.30, -0.95, 0.012, 0.0045),
    ]
    trigger_guard = s3d.loft(
        "pbox_trigger_guard",
        *[
            s3d.at(s3d.rect(wx, th, r=0.0012), on=s3d.Frame((0.0, y, z), normal=(0.0, ty, tz), up=(1.0, 0.0, 0.0)))
            for z, y, tz, ty, wx, th in guard_frames
        ],
    )

    # 3. ANIMATED `bone_cylinder`: TRUE 6-BARREL FLUTED ROTATING STEEL CLUSTER (6 hollow barrels + 6 copper caps!)
    cyl_pivot = (0.0, cyl_y, (cyl_z0 + muzzle_z) * 0.5)
    core_hub = s3d.extrude("pbox_cluster_core", s3d.circle(0.029), h=(muzzle_z - cyl_z0 - 0.002), on=s3d.Frame((0.0, cyl_y, cyl_z0)))
    part_bones["pbox_cluster_core"] = "bone_cylinder"
    cluster_parts: List[Tuple[bpy.types.Object, str]] = [(core_hub, "forged_iron")]

    for idx in range(6):
        ang = -math.pi * 0.5 + idx * (math.pi / 3.0)
        bx = cluster_orbit * math.cos(ang)
        by = cyl_y + cluster_orbit * math.sin(ang)
        b_stations = [
            (cyl_z0, 0.0086, 0, 12),
            (muzzle_z, 0.0082, 0, 12),
        ]
        b_outer, b_liner = _hollow_barrel(f"pbox_barrel_{idx}", b_stations, y_center=by, bore_radius=0.0048, bore_depth=0.055, x_center=bx)
        nip = s3d.loft(
            f"pbox_nipple_{idx}",
            s3d.at(s3d.circle(0.0068), on=s3d.Frame((bx, by, cyl_z0 + 0.002))),
            s3d.at(s3d.circle(0.0052), on=s3d.Frame((bx, by, cyl_z0 - 0.006))),
        )
        cap = s3d.loft(
            f"pbox_cap_{idx}",
            s3d.at(s3d.circle(0.0064), on=s3d.Frame((bx, by, cyl_z0 - 0.004))),
            s3d.at(s3d.circle(0.0060), on=s3d.Frame((bx, by, cyl_z0 - 0.010))),
        )
        for nm in (b_outer.name, b_liner.name, nip.name, cap.name):
            part_bones[nm] = "bone_cylinder"
        cluster_parts.extend([
            (b_outer, "forged_iron"),
            (b_liner, "blackened_tin"),
            (nip, "aged_brass"),
            (cap, "aged_copper"),
        ])

    # 4. ANIMATED `bone_hammer`: Iconic Allen & Thurber Flat Top Bar-Hammer arcing over the nipple shield!
    hammer_pivot = (0.0, -0.044, +0.022)
    bar_hammer = s3d.loft(
        "pbox_bar_hammer",
        s3d.at(s3d.rect(0.011, 0.012, r=0.002), on=s3d.Frame((0.0, -0.048, +0.018))),
        s3d.at(s3d.rect(0.011, 0.011, r=0.002), on=s3d.Frame((0.0, -0.068, +0.028))),
        s3d.at(s3d.rect(0.012, 0.009, r=0.002), on=s3d.Frame((0.0, -0.072, +0.048))),
        s3d.at(s3d.rect(0.011, 0.012, r=0.002), on=s3d.Frame((0.0, -0.062, +0.056))),  # downward striking nose!
    )
    part_bones["pbox_bar_hammer"] = "bone_hammer"

    # 5. ANIMATED `bone_trigger`: slim curved double-action trigger
    trigger_pivot = (0.0, -0.008, +0.044)
    trigger_blade = s3d.loft(
        "pbox_trigger",
        s3d.at(s3d.rect(0.0048, 0.008, r=0.001), on=s3d.Frame((0.0, -0.009, +0.044))),
        s3d.at(s3d.rect(0.0048, 0.007, r=0.001), on=s3d.Frame((0.0, +0.007, +0.042))),
        s3d.at(s3d.rect(0.0044, 0.005, r=0.001), on=s3d.Frame((0.0, +0.017, +0.035))),
    )
    part_bones["pbox_trigger"] = "bone_trigger"

    parts = [
        (grip, "oiled_hickory"),
        (frame_body, "honed_steel"),
        (nipple_shield, "honed_steel"),
        (spindle, "honed_steel"),
        (trigger_guard, "forged_iron"),
        *cluster_parts,
        (bar_hammer, "honed_steel"),
        (trigger_blade, "forged_iron"),
    ]

    rig_spec = frig.FirearmRigSpec(
        lock_kind="revolver",
        hammer_pivot=hammer_pivot,
        frizzen_pivot=None,
        trigger_pivot=trigger_pivot,
        ramrod_pivot=None,
        bore_y=bore_y,
        muzzle_z=muzzle_z,
        cylinder_pivot=cyl_pivot,
        loading_lever_pivot=None,
        hammer_half_cock_deg=-16.0,
        hammer_full_cock_deg=-42.0,
        hammer_strike_deg=+8.0,
        part_bones=part_bones,
    )
    return parts, 0.007, rig_spec


# ---------------------------------------------------------------------------
# 5. 1850s Philadelphia Percussion Pocket Derringer (~0.17 m overall, palm grip at 0,0,0)
#    Reference: 13_firearms_civilian_sidearms.jpg bottom-right
#      - Tiny curved checkered dark-walnut bird's-head pocket stock with silver nosecap & escutcheon
#      - Short stubby BIG-BORE (.41 cal) octagonal-to-round hollow barrel with German-silver breech bands!
#      - Compact back-action percussion lock + animated dolphin hammer + brass nipple + copper cap
#      - Tiny enclosed oval trigger guard & animated trigger (no under-barrel ramrod!)
# ---------------------------------------------------------------------------
def make_pocket_derringer() -> Tuple[List[Tuple[bpy.types.Object, str]], float, frig.FirearmRigSpec]:
    s3d.empty_scene()
    s3d.units("m")
    s3d.facets(14)

    part_bones: Dict[str, str] = {}
    bore_y = -0.036
    muzzle_z = +0.132

    # 1. Tiny curved bird's-head checkered walnut stock (consistent up=(1,0,0) -> zero twist!)
    stock_stations = [
        s3d.at(s3d.ellipse(0.022, 0.020), on=s3d.Frame((0.0, +0.054, -0.044), normal=(0.0, 0.84, -0.54), up=(1, 0, 0))),
        s3d.at(s3d.ellipse(0.036, 0.028), on=s3d.Frame((0.0, +0.044, -0.036), normal=(0.0, 0.78, -0.62), up=(1, 0, 0))),
        s3d.at(s3d.superellipse(0.033, 0.027, n=2.3), on=s3d.Frame((0.0, +0.018, -0.016), normal=(0.0, 0.62, -0.78), up=(1, 0, 0))),
        s3d.at(s3d.superellipse(0.031, 0.027, n=2.4), on=s3d.Frame((0.0,  0.000,  0.000), normal=(0.0, 0.44, -0.90), up=(1, 0, 0))),
        s3d.at(s3d.superellipse(0.034, 0.030, n=2.6), on=s3d.Frame((0.0, -0.016, +0.030), normal=(0.0, 0.16, -0.99), up=(1, 0, 0))),
        s3d.at(s3d.superellipse(0.035, 0.032, n=2.7), on=s3d.Frame((0.0, -0.020, +0.068), normal=(0.0, 0.00, -1.00), up=(1, 0, 0))),
        s3d.at(s3d.superellipse(0.028, 0.028, n=2.6), on=s3d.Frame((0.0, -0.022, +0.104), normal=(0.0, 0.00, -1.00), up=(1, 0, 0))),
    ]
    stock = s3d.loft("derr_walnut_stock", *stock_stations)
    nosecap = s3d.loft(
        "derr_silver_nosecap",
        s3d.at(s3d.superellipse(0.029, 0.029, n=2.5), on=s3d.Frame((0.0, -0.022, +0.100))),
        s3d.at(s3d.superellipse(0.027, 0.027, n=2.5), on=s3d.Frame((0.0, -0.022, +0.114))),
    )
    wedge_plate = _box_part("derr_wedge_plate", center=(0.0, -0.023, +0.088), size=(0.035, 0.007, 0.014))

    # 2. Short stubby BIG-BORE (.41 cal) octagonal-to-round hollow barrel (+0.042 -> +0.132) + inlaid silver bands!
    barrel_stations = [
        (+0.042, 0.0154, 1, 16),  # chunky big-bore octagonal breech
        (+0.082, 0.0150, 1, 16),
        (+0.088, 0.0146, 0, 16),  # short stubby round muzzle
        (muzzle_z, 0.0144, 0, 16),
    ]
    barrel, bore_liner = _hollow_barrel("derr_barrel", barrel_stations, y_center=bore_y, bore_radius=0.0086, bore_depth=0.072)
    breech_band_1 = s3d.extrude("derr_silver_band_1", s3d.circle(0.0315), h=0.004, on=s3d.Frame((0.0, bore_y, +0.050)))
    breech_band_2 = s3d.extrude("derr_silver_band_2", s3d.circle(0.0312), h=0.004, on=s3d.Frame((0.0, bore_y, +0.058)))
    front_sight = s3d.loft(
        "derr_front_sight",
        s3d.at(s3d.rect(0.0032, 0.005, r=0.0004), on=s3d.Frame((0.0, bore_y - 0.014, +0.120))),
        s3d.at(s3d.rect(0.0022, 0.004, r=0.0003), on=s3d.Frame((0.0, bore_y - 0.020, +0.123))),
    )

    # 3. Tiny enclosed oval steel trigger guard + back-action caplock + snail bolster + copper cap
    guard_frames = [
        (+0.004, +0.004, +0.90, -0.44, 0.011, 0.0040),
        (+0.026, -0.005, +0.92, +0.39, 0.011, 0.0040),
        (+0.038, +0.015, +0.76, +0.65, 0.012, 0.0040),
        (+0.062, +0.021, +1.00,  0.00, 0.012, 0.0040),
        (+0.084, +0.013, +0.76, -0.65, 0.012, 0.0040),
        (+0.094, -0.006, +0.86, -0.51, 0.011, 0.0040),
        (+0.110, -0.008, +1.00,  0.00, 0.010, 0.0040),
    ]
    trigger_guard = s3d.loft(
        "derr_trigger_guard",
        *[
            s3d.at(s3d.rect(wx, th, r=0.0010), on=s3d.Frame((0.0, y, z), normal=(0.0, ty, tz), up=(1.0, 0.0, 0.0)))
            for z, y, tz, ty, wx, th in guard_frames
        ],
    )

    lock_x = +0.0165
    lockplate = s3d.loft(
        "derr_lockplate",
        s3d.at(s3d.rect(0.0052, 0.012, r=0.002), on=s3d.Frame((lock_x, -0.016, +0.010))),
        s3d.at(s3d.rect(0.0058, 0.024, r=0.0025), on=s3d.Frame((lock_x, -0.020, +0.044))),
        s3d.at(s3d.rect(0.0056, 0.022, r=0.0025), on=s3d.Frame((lock_x, -0.021, +0.072))),
        s3d.at(s3d.rect(0.0048, 0.014, r=0.002), on=s3d.Frame((lock_x, -0.022, +0.090))),
    )
    bolster = s3d.extrude("derr_bolster", s3d.circle(0.017), h=0.015, on=s3d.Frame((+0.010, bore_y - 0.001, +0.068), normal=(1, 0, 0), up=(0, 0, 1)))
    nipple = s3d.loft(
        "derr_nipple",
        s3d.at(s3d.circle(0.0080), on=s3d.Frame((lock_x + 0.0055, bore_y - 0.008, +0.068), normal=(0, -0.96, -0.28), up=(1, 0, 0))),
        s3d.at(s3d.circle(0.0060), on=s3d.Frame((lock_x + 0.0055, bore_y - 0.017, +0.065), normal=(0, -0.96, -0.28), up=(1, 0, 0))),
    )
    copper_cap = s3d.loft(
        "derr_copper_cap",
        s3d.at(s3d.circle(0.0074), on=s3d.Frame((lock_x + 0.0055, bore_y - 0.016, +0.065), normal=(0, -0.96, -0.28), up=(1, 0, 0))),
        s3d.at(s3d.circle(0.0068), on=s3d.Frame((lock_x + 0.0055, bore_y - 0.022, +0.063), normal=(0, -0.96, -0.28), up=(1, 0, 0))),
    )

    # 4. ANIMATED `bone_hammer` & `bone_trigger`
    hammer_pivot = (lock_x + 0.005, -0.021, +0.044)
    hx = lock_x + 0.0075
    hammer_boss = s3d.extrude("derr_hammer_boss", s3d.circle(0.0155), h=0.008, on=s3d.Frame((lock_x + 0.0015, hammer_pivot[1], hammer_pivot[2]), normal=(1, 0, 0), up=(0, 0, 1)))
    hammer_arm = s3d.loft(
        "derr_hammer_arm",
        s3d.at(s3d.rect(0.0068, 0.012, r=0.002), on=s3d.Frame((hx, -0.023, +0.044))),
        s3d.at(s3d.rect(0.0068, 0.011, r=0.002), on=s3d.Frame((hx, -0.042, +0.036))),
        s3d.at(s3d.rect(0.0072, 0.011, r=0.002), on=s3d.Frame((hx, -0.060, +0.042))),
        s3d.at(s3d.rect(0.0085, 0.012, r=0.002), on=s3d.Frame((hx, -0.069, +0.056))),
        s3d.at(s3d.rect(0.0102, 0.012, r=0.002), on=s3d.Frame((hx, -0.064, +0.067))),
    )
    hammer_spur = s3d.loft(
        "derr_hammer_spur",
        s3d.at(s3d.rect(0.0072, 0.0085, r=0.0012), on=s3d.Frame((hx, -0.062, +0.040))),
        s3d.at(s3d.rect(0.0080, 0.0070, r=0.0012), on=s3d.Frame((hx, -0.074, +0.024))),
        s3d.at(s3d.rect(0.0086, 0.0052, r=0.0008), on=s3d.Frame((hx, -0.079, +0.014))),
    )
    for hn in ("derr_hammer_boss", "derr_hammer_arm", "derr_hammer_spur"):
        part_bones[hn] = "bone_hammer"

    trigger_pivot = (0.0, -0.008, +0.060)
    trigger_blade = s3d.loft(
        "derr_trigger",
        s3d.at(s3d.rect(0.0044, 0.007, r=0.001), on=s3d.Frame((0.0, -0.008, +0.060))),
        s3d.at(s3d.rect(0.0044, 0.006, r=0.001), on=s3d.Frame((0.0, +0.006, +0.058))),
        s3d.at(s3d.rect(0.0040, 0.0045, r=0.001), on=s3d.Frame((0.0, +0.015, +0.052))),
    )
    part_bones["derr_trigger"] = "bone_trigger"

    parts = [
        (stock, "oiled_hickory"),
        (nosecap, "honed_steel"),
        (wedge_plate, "honed_steel"),
        (barrel, "forged_iron"),
        (bore_liner, "blackened_tin"),
        (breech_band_1, "honed_steel"),
        (breech_band_2, "honed_steel"),
        (front_sight, "honed_steel"),
        (trigger_guard, "honed_steel"),
        (lockplate, "forged_iron"),
        (bolster, "forged_iron"),
        (nipple, "aged_brass"),
        (copper_cap, "aged_copper"),
        (hammer_boss, "forged_iron"),
        (hammer_arm, "forged_iron"),
        (hammer_spur, "forged_iron"),
        (trigger_blade, "forged_iron"),
    ]

    rig_spec = frig.FirearmRigSpec(
        lock_kind="percussion",
        hammer_pivot=hammer_pivot,
        frizzen_pivot=None,
        trigger_pivot=trigger_pivot,
        ramrod_pivot=None,
        bore_y=bore_y,
        muzzle_z=muzzle_z,
        hammer_half_cock_deg=-22.0,
        hammer_full_cock_deg=-52.0,
        hammer_strike_deg=+10.0,
        part_bones=part_bones,
    )
    return parts, 0.006, rig_spec


def _wrap_static(fn):
    def _inner():
        parts, cr, _spec = fn()
        return parts, cr
    return _inner


RIG_BUILDERS = {
    "kentucky_rifle": make_kentucky_rifle,
    "dragoon_revolver": make_dragoon_revolver,
    "pepperbox_revolver": make_pepperbox_revolver,
    "pocket_derringer": make_pocket_derringer,
}

STATIC_BUILDERS = {
    "dragoon_shoulder_stock": make_dragoon_shoulder_stock,
}

BUILDERS = {
    **STATIC_BUILDERS,
    **{k: _wrap_static(v) for k, v in RIG_BUILDERS.items()},
}


def main() -> int:
    OUT_DIR.mkdir(parents=True, exist_ok=True)
    TEX_DIR.mkdir(parents=True, exist_ok=True)
    PROOF_DIR.mkdir(parents=True, exist_ok=True)

    argv = sys.argv[sys.argv.index("--") + 1 :] if "--" in sys.argv else []
    selected = argv if argv else list(BUILDERS.keys())
    for name in selected:
        if name in RIG_BUILDERS:
            parts, contact_r, rig_spec = RIG_BUILDERS[name]()
            mats = wm.ensure_material_library(TEX_DIR)
            bpy.context.view_layer.update()
            for obj, mat_name in parts:
                wm.apply_box_uvs_and_material(obj, mat_name, mats)
                wm.set_flat_or_auto_shading(obj, angle_deg=38.0)
            wm.bake_contact_ao_vertex_colors(parts, contact_radius=contact_r, min_shade=0.48)
            out_glb = OUT_DIR / f"{name}.glb"
            verts, tris, clips = frig.export_rigged_firearm_glb(name, parts, rig_spec, out_glb)
            print(f"[RIGGED] {name}.glb -> {verts} verts, {tris} tris, clips={clips}, {out_glb.stat().st_size / 1024.0:.1f} KB")
        else:
            parts, contact_r = STATIC_BUILDERS[name]()
            mats = wm.ensure_material_library(TEX_DIR)
            bpy.context.view_layer.update()
            for obj, mat_name in parts:
                wm.apply_box_uvs_and_material(obj, mat_name, mats)
                wm.set_flat_or_auto_shading(obj, angle_deg=38.0)
            wm.bake_contact_ao_vertex_colors(parts, contact_radius=contact_r, min_shade=0.48)
            out_glb = OUT_DIR / f"{name}.glb"
            verts, tris = wm.export_assembled_glb(name, parts, out_glb)
            print(f"[STATIC] {name}.glb -> {verts} verts, {tris} tris, {out_glb.stat().st_size / 1024.0:.1f} KB")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
