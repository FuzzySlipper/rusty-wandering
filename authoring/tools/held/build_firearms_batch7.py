#!/usr/bin/env python3
"""Build Wandering Years' Batch 7 rigged 19th-century firearms (flintlocks & percussion caplocks, NO matchlocks)
using sand3d 1.7.0 in the canonical held frame:
  origin = right hand palm grip on pistol grip / rifle wrist (0, 0, 0)
  Blender +Z -> glTF +Y = barrel / muzzle forward (maps to FPS -Z downrange!)
  Blender -Y -> glTF +Z = top of barrel / sights / hammer spur (maps to FPS +Y up!)
  Blender +X -> glTF +X = right side of gun (lockplate, cock/hammer, frizzen, pan/nipple, patchbox!)

Hero Prototype Pair (proving both flintlock & percussion rigged lock + hollow-bore ramrod pipelines):
  1. flintlock_pistol.glb - 1810s Sea-Service / Dragoon Flintlock Pistol
                            (brass buttcap, octagonal-to-round hollow-bore barrel, full flintlock:
                             animated gooseneck cock + clamped gunflint + snapping steel frizzen +
                             brass flash pan + animated trigger + sliding under-barrel ramrod!)
  2. percussion_rifle.glb - 1845s Plains / Hawken-Style Percussion Rifle
                            (walnut half-stock with brass patchbox & crescent buttplate, heavy
                             octagonal hollow-bore barrel with buckhorn & blade sights, under-rib &
                             brass pipes, animated dolphin percussion hammer + bolster nipple +
                             copper cap + animated trigger + sliding hickory/brass ramrod!)
"""

from __future__ import annotations

import math
import sys
from pathlib import Path
from typing import Dict, List, Tuple

import bmesh
import bpy
from mathutils import Matrix, Vector
import sand3d as s3d

THIS_DIR = Path(__file__).resolve().parent
if str(THIS_DIR) not in sys.path:
    sys.path.insert(0, str(THIS_DIR))

import firearm_rig as frig  # noqa: E402
import weapon_materials as wm  # noqa: E402


REPO_ROOT = THIS_DIR.parents[2]
OUT_DIR = REPO_ROOT / "authoring" / "assets" / "held" / "batch7-firearms"
TEX_DIR = OUT_DIR / "textures"
PROOF_DIR = OUT_DIR / "proofs"


def _hollow_barrel(
    name: str,
    stations: List[Tuple[float, float, float, int]],
    y_center: float,
    bore_radius: float,
    bore_depth: float,
) -> Tuple[bpy.types.Object, bpy.types.Object]:
    """Builds a real thick-walled barrel with a genuine recessed hollow muzzle bore!

    Returns (outer_barrel_obj, inner_bore_obj):
      - `outer_barrel_obj`: tapered outer barrel shell terminating cleanly in a solid chamfered muzzle face ring
        around the hollow bore opening (zero flat solid cap blocking the barrel mouth!).
      - `inner_bore_obj`: dark blackened-iron inner bore cylinder running `bore_depth` deep inside the muzzle
        so a ramrod physically slides inside the real hollow barrel!
    `stations`: list of (z, outer_radius, superellipse_n_or_0_for_oct, facets) from breech -> muzzle.
    """
    n_seg = 16  # cleanly represents both octagonal (stepped pairs) and smooth round barrels!
    bm = bmesh.new()
    rings: List[List[bmesh.types.BMVert]] = []

    def make_ring_pts(z: float, rad: float, octagonal: bool) -> List[Vector]:
        pts = []
        for i in range(n_seg):
            # Offset by pi/8 so octagonal flats sit squarely at top (-Y), bottom (+Y), left (-X), right (+X)!
            a = 2.0 * math.pi * i / n_seg + (math.pi / 8.0)
            if octagonal:
                # Project onto regular octagon circumscribing rad
                sector = (a % (math.pi / 4.0)) - (math.pi / 8.0)
                r = rad * math.cos(math.pi / 8.0) / max(0.5, math.cos(sector))
            else:
                r = rad
            pts.append(Vector((r * math.cos(a), y_center + r * math.sin(a), z)))
        return pts

    # 1. Breech plug cap ring + outer stations from breech -> muzzle
    for z, rad, is_oct, _ in stations:
        ring = [bm.verts.new(p) for p in make_ring_pts(z, rad, bool(is_oct))]
        rings.append(ring)

    # 2. Inner muzzle lip ring (chamfered muzzle crown) + deep inner bore floor ring!
    z_muzzle = stations[-1][0]
    inner_lip = [bm.verts.new(p) for p in make_ring_pts(z_muzzle - 0.0015, bore_radius, False)]
    inner_deep = [bm.verts.new(p) for p in make_ring_pts(z_muzzle - bore_depth, bore_radius * 0.96, False)]
    rings.append(inner_lip)
    rings.append(inner_deep)

    # Stitch consecutive rings into clean quads
    for r_idx in range(len(rings) - 1):
        r0 = rings[r_idx]
        r1 = rings[r_idx + 1]
        for i in range(n_seg):
            j = (i + 1) % n_seg
            bm.faces.new((r0[i], r0[j], r1[j], r1[i]))

    # Cap solid breech plug (-Z) and deep bore floor (far inside barrel, never blocking muzzle!)
    bm.faces.new(list(reversed(rings[0])))
    bm.faces.new(rings[-1])
    bmesh.ops.recalc_face_normals(bm, faces=bm.faces[:])

    mesh = bpy.data.meshes.new(name)
    bm.to_mesh(mesh)
    bm.free()
    outer_obj = bpy.data.objects.new(name, mesh)
    bpy.context.collection.objects.link(outer_obj)

    # Also create a dedicated blackened-soot inner bore liner sleeve slightly inset for deep dark muzzle contrast
    bore_liner = s3d.loft(
        f"{name}_bore_liner",
        s3d.at(s3d.circle(bore_radius * 1.94), on=s3d.Frame((0.0, y_center, z_muzzle - bore_depth))),
        s3d.at(s3d.circle(bore_radius * 1.94), on=s3d.Frame((0.0, y_center, z_muzzle - 0.0025))),
    )
    return outer_obj, bore_liner


def _box_part(name: str, center: Tuple[float, float, float], size: Tuple[float, float, float], rot_euler: Tuple[float, float, float] = (0.0, 0.0, 0.0)) -> bpy.types.Object:
    sx, sy, sz = size
    obj = s3d.extrude(name, s3d.rect(sx, sy, r=min(sx, sy) * 0.14), h=sz, on=s3d.Frame((0.0, 0.0, -sz * 0.5)))
    obj.rotation_euler = rot_euler
    obj.location = center
    return obj


# ---------------------------------------------------------------------------
# 1. 1810s Sea-Service / Dragoon Flintlock Pistol (0.39 m overall, grip at 0,0,0)
#    Full rigged flintlock:
#      - bone_root    : curved walnut pistol stock, brass dragoon buttcap, brass nosecap,
#                       hollow-bore octagonal-to-round iron barrel, lockplate, brass flash pan,
#                       frizzen spring, brass sideplate, ornate brass trigger guard, ramrod pipes
#      - bone_hammer  : S-curved gooseneck flintlock cock + jaws + jaw screw + clamped gray gunflint
#      - bone_frizzen : L-shaped steel frizzen & pan cover resting cleanly over the brass pan
#      - bone_trigger : curved iron firing trigger
#      - bone_ramrod  : hickory ramrod with flared brass tip seated in under-barrel pipes
# ---------------------------------------------------------------------------
def make_flintlock_pistol() -> Tuple[List[Tuple[bpy.types.Object, str]], float, frig.FirearmRigSpec]:
    s3d.empty_scene()
    s3d.units("m")
    s3d.facets(14)

    part_bones: Dict[str, str] = {}
    bore_y = -0.044      # barrel centerline above palm grip (up = -Y)
    ramrod_y = -0.014    # under-barrel ramrod channel
    muzzle_z = +0.295    # muzzle mouth at +Z

    # 1. Sculpted dark walnut Dragoon pistol stock:
    #    Sweeps from rounded brass buttcap (-Z = -0.088, +Y = +0.068) up through ergonomic curved grip (0,0,0)
    #    into lock mortise (+0.05..+0.13) and slender forend cradle beneath the barrel (+0.13..+0.278)!
    stock_stations = [
        # (z, y, width_x, height_y, super_n)
        (-0.095, +0.072, 0.044, 0.050, 2.2),  # seated deep inside buttcap (zero gap!)
        (-0.076, +0.056, 0.042, 0.047, 2.2),  # buttcap neck
        (-0.050, +0.036, 0.035, 0.041, 2.2),  # lower pistol grip swell
        (-0.022, +0.015, 0.032, 0.037, 2.2),  # mid palm grip
        ( 0.000,  0.000, 0.031, 0.036, 2.3),  # palm grip center (origin!)
        (+0.032, -0.016, 0.033, 0.038, 2.5),  # wrist curving into lock receiver
        (+0.068, -0.024, 0.037, 0.042, 2.8),  # lock mortise rear
        (+0.118, -0.025, 0.036, 0.040, 2.8),  # lock mortise front
        (+0.158, -0.024, 0.032, 0.032, 2.6),  # entry pipe shoulder
        (+0.220, -0.024, 0.029, 0.027, 2.5),  # mid forend
        (+0.274, -0.025, 0.027, 0.024, 2.4),  # forend nosecap seat
    ]
    stock = s3d.loft(
        "pistol_walnut_stock",
        *[s3d.at(s3d.superellipse(wx, hy, n=sn), on=s3d.Frame((0.0, y, z))) for z, y, wx, hy, sn in stock_stations],
    )

    # Heavy rounded brass Dragoon buttcap overlapping cleanly over the walnut butt end (zero gap!)
    buttcap = s3d.loft(
        "pistol_brass_buttcap",
        s3d.at(s3d.ellipse(0.046, 0.052), on=s3d.Frame((0.0, +0.058, -0.078), normal=(0.0, 0.56, -0.83), up=(1, 0, 0))),
        s3d.at(s3d.ellipse(0.049, 0.055), on=s3d.Frame((0.0, +0.072, -0.096), normal=(0.0, 0.56, -0.83), up=(1, 0, 0))),
        s3d.at(s3d.ellipse(0.038, 0.042), on=s3d.Frame((0.0, +0.082, -0.107), normal=(0.0, 0.56, -0.83), up=(1, 0, 0))),
        s3d.at(s3d.ellipse(0.017, 0.019), on=s3d.Frame((0.0, +0.087, -0.113), normal=(0.0, 0.56, -0.83), up=(1, 0, 0))),
    )
    # Brass forend nosecap + brass barrel-retaining pin collar
    nosecap = s3d.loft(
        "pistol_brass_nosecap",
        s3d.at(s3d.superellipse(0.029, 0.026, n=2.4), on=s3d.Frame((0.0, -0.025, +0.264))),
        s3d.at(s3d.superellipse(0.028, 0.025, n=2.4), on=s3d.Frame((0.0, -0.025, +0.284))),
    )

    # 2. Genuine hollow-bore tapered iron barrel (octagonal breech -> wedding ring -> tapered round -> hollow bore!)
    barrel_stations = [
        (+0.052, 0.0162, 1, 16),  # breech plug flat
        (+0.118, 0.0156, 1, 16),  # octagonal breech end
        (+0.123, 0.0164, 0, 16),  # raised wedding band ring
        (+0.129, 0.0148, 0, 16),  # round barrel start
        (+0.220, 0.0136, 0, 16),  # mid tapered round barrel
        (+0.286, 0.0132, 0, 16),  # slight muzzle flare
        (muzzle_z, 0.0140, 0, 16),  # crowned muzzle lip!
    ]
    barrel, bore_liner = _hollow_barrel("pistol_barrel", barrel_stations, y_center=bore_y, bore_radius=0.0086, bore_depth=0.145)
    # Breech tang strap hugging directly along the top contour of the walnut wrist!
    breech_tang = s3d.loft(
        "pistol_breech_tang",
        s3d.at(s3d.rect(0.014, 0.005, r=0.001), on=s3d.Frame((0.0, -0.048, +0.055))),
        s3d.at(s3d.rect(0.012, 0.004, r=0.001), on=s3d.Frame((0.0, -0.035, +0.032))),
        s3d.at(s3d.rect(0.008, 0.003, r=0.001), on=s3d.Frame((0.0, -0.022, +0.012))),
    )
    front_sight = s3d.loft(
        "pistol_front_sight",
        s3d.at(s3d.rect(0.0035, 0.006, r=0.0005), on=s3d.Frame((0.0, bore_y - 0.013, +0.278))),
        s3d.at(s3d.rect(0.0022, 0.004, r=0.0004), on=s3d.Frame((0.0, bore_y - 0.020, +0.282))),
    )

    # 3. Ornate brass trigger guard bow seated snugly into the stock belly (+Y)
    guard_frames = [
        # (z, y, tz, ty, wx, th)
        (+0.006, +0.010, +0.90, -0.44, 0.013, 0.0050),
        (+0.042, -0.003, +0.92, +0.39, 0.013, 0.0050),
        (+0.056, +0.020, +0.76, +0.65, 0.014, 0.0050),
        (+0.088, +0.029, +1.00,  0.00, 0.014, 0.0050),
        (+0.118, +0.018, +0.76, -0.65, 0.014, 0.0050),
        (+0.132, -0.005, +0.86, -0.51, 0.013, 0.0050),
        (+0.162, -0.008, +1.00,  0.00, 0.012, 0.0050),
    ]
    trigger_guard = s3d.loft(
        "pistol_trigger_guard",
        *[
            s3d.at(s3d.rect(wx, th, r=0.0012), on=s3d.Frame((0.0, y, z), normal=(0.0, ty, tz), up=(1.0, 0.0, 0.0)))
            for z, y, tz, ty, wx, th in guard_frames
        ],
    )

    # 4. Right-side (+X) Flintlock plate, brass flash pan, frizzen spring & left-side (-X) brass sideplate!
    lock_x = +0.019
    lockplate = s3d.loft(
        "pistol_lockplate",
        s3d.at(s3d.rect(0.0060, 0.012, r=0.002), on=s3d.Frame((lock_x, -0.025, +0.044))),
        s3d.at(s3d.rect(0.0065, 0.028, r=0.003), on=s3d.Frame((lock_x, -0.025, +0.072))),
        s3d.at(s3d.rect(0.0065, 0.028, r=0.003), on=s3d.Frame((lock_x, -0.026, +0.120))),
        s3d.at(s3d.rect(0.0055, 0.018, r=0.002), on=s3d.Frame((lock_x, -0.027, +0.150))),
    )
    # Bold brass flash pan + side splash fence sitting right beside the barrel touch-hole!
    flash_pan = _box_part("pistol_flash_pan", center=(lock_x + 0.008, -0.043, +0.116), size=(0.017, 0.011, 0.021))
    # V-shaped steel frizzen spring mounted forward on the lockplate beneath the frizzen toe
    frizzen_spring = s3d.loft(
        "pistol_frizzen_spring",
        s3d.at(s3d.rect(0.0055, 0.0045, r=0.001), on=s3d.Frame((lock_x + 0.0045, -0.032, +0.130))),
        s3d.at(s3d.rect(0.0055, 0.0045, r=0.001), on=s3d.Frame((lock_x + 0.0045, -0.024, +0.149))),
        s3d.at(s3d.rect(0.0055, 0.0045, r=0.001), on=s3d.Frame((lock_x + 0.0045, -0.019, +0.132))),
    )
    # Left-side brass sideplate
    sideplate = s3d.loft(
        "pistol_brass_sideplate",
        s3d.at(s3d.rect(0.0045, 0.013, r=0.002), on=s3d.Frame((-0.019, -0.025, +0.068))),
        s3d.at(s3d.rect(0.0045, 0.017, r=0.002), on=s3d.Frame((-0.019, -0.025, +0.098))),
        s3d.at(s3d.rect(0.0045, 0.014, r=0.002), on=s3d.Frame((-0.019, -0.026, +0.132))),
    )

    # 5. Twin brass under-barrel ramrod pipes/thimbles (entry pipe & forward pipe)
    pipe_rear = s3d.extrude("pistol_pipe_rear", s3d.circle(0.0145), h=0.024, on=s3d.Frame((0.0, ramrod_y, +0.156)))
    pipe_front = s3d.extrude("pistol_pipe_front", s3d.circle(0.0140), h=0.020, on=s3d.Frame((0.0, ramrod_y, +0.236)))

    # 6. ANIMATED `bone_hammer`: Bold S-curved Gooseneck Flintlock Cock + Jaws + Jaw Screw + Gunflint!
    cock_pivot = (lock_x + 0.006, -0.025, +0.086)
    cock_x = lock_x + 0.0085
    cock_boss = s3d.extrude(
        "pistol_cock_boss",
        s3d.circle(0.018),
        h=0.009,
        on=s3d.Frame((lock_x + 0.002, cock_pivot[1], cock_pivot[2]), normal=(1, 0, 0), up=(0, 0, 1)),
    )
    cock_neck = s3d.loft(
        "pistol_cock_neck",
        s3d.at(s3d.rect(0.0075, 0.013, r=0.002), on=s3d.Frame((cock_x, -0.027, +0.086))),
        s3d.at(s3d.rect(0.0075, 0.012, r=0.002), on=s3d.Frame((cock_x, -0.048, +0.077))),
        s3d.at(s3d.rect(0.0075, 0.011, r=0.002), on=s3d.Frame((cock_x, -0.064, +0.085))),
        s3d.at(s3d.rect(0.0085, 0.013, r=0.002), on=s3d.Frame((cock_x, -0.078, +0.094))),
    )
    cock_jaw_lower = _box_part("pistol_cock_jaw_l", center=(cock_x + 0.001, -0.068, +0.100), size=(0.013, 0.006, 0.022), rot_euler=(math.radians(16), 0, 0))
    cock_jaw_upper = _box_part("pistol_cock_jaw_u", center=(cock_x + 0.001, -0.080, +0.097), size=(0.013, 0.006, 0.019), rot_euler=(math.radians(16), 0, 0))
    cock_jaw_screw = s3d.loft(
        "pistol_cock_screw",
        s3d.at(s3d.circle(0.0065), on=s3d.Frame((cock_x + 0.001, -0.082, +0.094), normal=(0, -1, 0), up=(1, 0, 0))),
        s3d.at(s3d.circle(0.0125), on=s3d.Frame((cock_x + 0.001, -0.091, +0.091), normal=(0, -1, 0), up=(1, 0, 0))),
        s3d.at(s3d.circle(0.0085), on=s3d.Frame((cock_x + 0.001, -0.097, +0.090), normal=(0, -1, 0), up=(1, 0, 0))),
    )
    gunflint = s3d.loft(
        "pistol_gunflint",
        s3d.at(s3d.rect(0.013, 0.0075, r=0.001), on=s3d.Frame((cock_x + 0.001, -0.074, +0.096))),
        s3d.at(s3d.rect(0.013, 0.0055, r=0.0008), on=s3d.Frame((cock_x + 0.001, -0.071, +0.112))),
        s3d.at(s3d.rect(0.012, 0.0022, r=0.0004), on=s3d.Frame((cock_x + 0.001, -0.068, +0.122))),
    )
    for cname in ("pistol_cock_boss", "pistol_cock_neck", "pistol_cock_jaw_l", "pistol_cock_jaw_u", "pistol_cock_screw", "pistol_gunflint"):
        part_bones[cname] = "bone_hammer"

    # 7. ANIMATED `bone_frizzen`: Bold L-shaped hardened steel frizzen (pan cover + upright curved striking battery!)
    frizzen_pivot = (lock_x + 0.007, -0.036, +0.130)
    frizzen_pan_cover = _box_part("pistol_frizzen_cover", center=(lock_x + 0.009, -0.049, +0.118), size=(0.016, 0.0055, 0.023))
    frizzen_steel = s3d.loft(
        "pistol_frizzen_steel",
        s3d.at(s3d.rect(0.015, 0.0055, r=0.001), on=s3d.Frame((lock_x + 0.009, -0.049, +0.128))),
        s3d.at(s3d.rect(0.015, 0.0055, r=0.001), on=s3d.Frame((lock_x + 0.009, -0.069, +0.132))),
        s3d.at(s3d.rect(0.014, 0.0045, r=0.001), on=s3d.Frame((lock_x + 0.009, -0.088, +0.138))),
    )
    part_bones["pistol_frizzen_cover"] = "bone_frizzen"
    part_bones["pistol_frizzen_steel"] = "bone_frizzen"

    # 8. ANIMATED `bone_trigger`: curved iron trigger seated cleanly inside stock belly & trigger guard bow
    trigger_pivot = (0.0, -0.008, +0.088)
    trigger_blade = s3d.loft(
        "pistol_trigger",
        s3d.at(s3d.rect(0.0050, 0.008, r=0.001), on=s3d.Frame((0.0, -0.009, +0.088))),
        s3d.at(s3d.rect(0.0050, 0.007, r=0.001), on=s3d.Frame((0.0, +0.009, +0.086))),
        s3d.at(s3d.rect(0.0045, 0.005, r=0.001), on=s3d.Frame((0.0, +0.021, +0.079))),
    )
    part_bones["pistol_trigger"] = "bone_trigger"

    # 9. ANIMATED `bone_ramrod`: tapered hickory ramrod + flared brass tamping head seated in under-barrel pipes!
    ramrod_pivot = (0.0, ramrod_y, +0.195)
    ramrod_shaft = s3d.loft(
        "pistol_ramrod_shaft",
        s3d.at(s3d.circle(0.0075), on=s3d.Frame((0.0, ramrod_y, +0.096))),
        s3d.at(s3d.circle(0.0088), on=s3d.Frame((0.0, ramrod_y, +0.268))),
    )
    ramrod_tip = s3d.loft(
        "pistol_ramrod_tip",
        s3d.at(s3d.circle(0.0094), on=s3d.Frame((0.0, ramrod_y, +0.265))),
        s3d.at(s3d.circle(0.0132), on=s3d.Frame((0.0, ramrod_y, +0.287))),
        s3d.at(s3d.circle(0.0124), on=s3d.Frame((0.0, ramrod_y, +0.292))),
    )
    part_bones["pistol_ramrod_shaft"] = "bone_ramrod"
    part_bones["pistol_ramrod_tip"] = "bone_ramrod"

    parts = [
        (stock, "oiled_hickory"),
        (buttcap, "aged_brass"),
        (nosecap, "aged_brass"),
        (barrel, "forged_iron"),
        (bore_liner, "blackened_tin"),
        (breech_tang, "forged_iron"),
        (front_sight, "aged_brass"),
        (trigger_guard, "aged_brass"),
        (lockplate, "forged_iron"),
        (flash_pan, "aged_brass"),
        (frizzen_spring, "honed_steel"),
        (sideplate, "aged_brass"),
        (pipe_rear, "aged_brass"),
        (pipe_front, "aged_brass"),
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
        ramrod_draw_dz=0.225,
        ramrod_ram_depth=0.135,
        hammer_half_cock_deg=-24.0,
        hammer_full_cock_deg=-54.0,
        hammer_strike_deg=+14.0,
        frizzen_open_deg=+72.0,
        part_bones=part_bones,
    )
    return parts, 0.008, rig_spec


# ---------------------------------------------------------------------------
# 2. 1845s Plains / Hawken-Style Percussion Rifle (1.06 m overall, wrist grip at 0,0,0)
#    Full rigged percussion caplock:
#      - bone_root    : dark walnut half-stock with crescent brass buttplate & brass patchbox,
#                       heavy octagonal browned-iron hollow-bore barrel with buckhorn rear sight
#                       & brass blade front sight, iron under-rib, brass nosecap & ramrod pipes,
#                       scrolled brass Plains trigger guard, caplock plate, snail bolster,
#                       threaded brass nipple & copper percussion cap!
#      - bone_hammer  : C-curved dolphin-spur percussion hammer striking down onto the copper cap
#      - bone_trigger : curved front firing trigger
#      - bone_ramrod  : full-length hickory ramrod with flared brass tip (slides out & rams hollow bore!)
# ---------------------------------------------------------------------------
def make_percussion_rifle() -> Tuple[List[Tuple[bpy.types.Object, str]], float, frig.FirearmRigSpec]:
    s3d.empty_scene()
    s3d.units("m")
    s3d.facets(14)

    part_bones: Dict[str, str] = {}
    bore_y = -0.044
    ramrod_y = -0.015
    muzzle_z = +0.765

    # 1. Sculpted dark-walnut Hawken half-stock:
    #    Deep buttstock (-Z = -0.290 -> -0.04) -> slender grip wrist at (0, 0, 0) ->
    #    lock receiver (+0.04 -> +0.16) -> half-stock forend ending at brass nosecap (+0.405)!
    stock_stations = [
        # (z, y, width_x, height_y, super_n)
        (-0.285, +0.056, 0.040, 0.118, 2.4),  # deep buttstock heel-to-toe
        (-0.220, +0.044, 0.041, 0.098, 2.4),  # mid buttstock (patchbox region)
        (-0.145, +0.030, 0.039, 0.074, 2.4),  # comb drop
        (-0.075, +0.014, 0.034, 0.048, 2.3),  # transition into wrist
        ( 0.000,  0.000, 0.031, 0.037, 2.3),  # right-hand wrist grip (origin!)
        (+0.045, -0.014, 0.035, 0.042, 2.6),  # receiver rear
        (+0.115, -0.022, 0.038, 0.046, 2.9),  # lockplate mortise
        (+0.175, -0.024, 0.035, 0.038, 2.7),  # entry thimble shoulder
        (+0.285, -0.024, 0.032, 0.032, 2.6),  # mid half-stock forend
        (+0.395, -0.025, 0.030, 0.028, 2.5),  # forend pewter/brass nosecap seat
    ]
    stock = s3d.loft(
        "rifle_walnut_stock",
        *[s3d.at(s3d.superellipse(wx, hy, n=sn), on=s3d.Frame((0.0, y, z))) for z, y, wx, hy, sn in stock_stations],
    )

    # Crescent tarnished-brass buttplate wrapping the rear of the stock (-Z = -0.285)
    buttplate = s3d.loft(
        "rifle_brass_buttplate",
        s3d.at(s3d.superellipse(0.042, 0.120, n=2.5), on=s3d.Frame((0.0, +0.056, -0.281))),
        s3d.at(s3d.superellipse(0.043, 0.122, n=2.5), on=s3d.Frame((0.0, +0.057, -0.292))),
        s3d.at(s3d.superellipse(0.036, 0.114, n=2.4), on=s3d.Frame((0.0, +0.057, -0.298))),
    )
    # Iconic Hawken curved brass patchbox inset on the right (+X) cheek of the buttstock!
    patchbox = s3d.loft(
        "rifle_brass_patchbox",
        s3d.at(s3d.rect(0.004, 0.032, r=0.003), on=s3d.Frame((+0.021, +0.046, -0.254))),
        s3d.at(s3d.rect(0.004, 0.036, r=0.003), on=s3d.Frame((+0.021, +0.042, -0.205))),
        s3d.at(s3d.rect(0.004, 0.020, r=0.002), on=s3d.Frame((+0.020, +0.036, -0.165))),
    )
    # Brass forend nosecap + barrel wedge escutcheon plate
    nosecap = s3d.loft(
        "rifle_brass_nosecap",
        s3d.at(s3d.superellipse(0.032, 0.030, n=2.5), on=s3d.Frame((0.0, -0.025, +0.390))),
        s3d.at(s3d.superellipse(0.030, 0.028, n=2.5), on=s3d.Frame((0.0, -0.025, +0.418))),
    )
    wedge_key = _box_part("rifle_wedge_key", center=(0.0, -0.029, +0.295), size=(0.038, 0.008, 0.014))

    # 2. Heavy full-length octagonal browned-iron hollow-bore rifle barrel (+0.08 -> +0.765)!
    barrel_stations = [
        (+0.078, 0.0168, 1, 16),  # heavy octagonal breech
        (+0.260, 0.0156, 1, 16),  # mid-rear octagonal flat
        (+0.520, 0.0146, 1, 16),  # mid-front octagonal flat
        (muzzle_z, 0.0142, 1, 16),  # crowned octagonal hollow muzzle!
    ]
    barrel, bore_liner = _hollow_barrel("rifle_barrel", barrel_stations, y_center=bore_y, bore_radius=0.0076, bore_depth=0.28)
    # Under-barrel steel ramrod rib running forward of the half-stock (+0.415 -> +0.748)
    under_rib = s3d.extrude("rifle_under_rib", s3d.rect(0.011, 0.011, r=0.002), h=0.335, on=s3d.Frame((0.0, bore_y + 0.017, +0.415)))
    # Tang hugging directly along the top contour of the walnut wrist!
    breech_tang = s3d.loft(
        "rifle_breech_tang",
        s3d.at(s3d.rect(0.015, 0.005, r=0.001), on=s3d.Frame((0.0, -0.048, +0.082))),
        s3d.at(s3d.rect(0.013, 0.004, r=0.001), on=s3d.Frame((0.0, -0.036, +0.048))),
        s3d.at(s3d.rect(0.009, 0.003, r=0.001), on=s3d.Frame((0.0, -0.020, +0.018))),
    )
    rear_sight_l = _box_part("rifle_rear_sight_l", center=(-0.006, bore_y - 0.019, +0.255), size=(0.004, 0.009, 0.018))
    rear_sight_r = _box_part("rifle_rear_sight_r", center=(+0.006, bore_y - 0.019, +0.255), size=(0.004, 0.009, 0.018))
    front_sight = s3d.loft(
        "rifle_front_sight",
        s3d.at(s3d.rect(0.0035, 0.008, r=0.0005), on=s3d.Frame((0.0, bore_y - 0.013, +0.742))),
        s3d.at(s3d.rect(0.0022, 0.005, r=0.0004), on=s3d.Frame((0.0, bore_y - 0.022, +0.746))),
    )

    # 3. Three brass ramrod pipes (entry thimble + two under-rib thimbles)
    pipe_entry = s3d.extrude("rifle_pipe_entry", s3d.circle(0.0145), h=0.028, on=s3d.Frame((0.0, ramrod_y, +0.394)))
    pipe_mid = s3d.extrude("rifle_pipe_mid", s3d.circle(0.0138), h=0.024, on=s3d.Frame((0.0, ramrod_y, +0.545)))
    pipe_front = s3d.extrude("rifle_pipe_front", s3d.circle(0.0135), h=0.024, on=s3d.Frame((0.0, ramrod_y, +0.695)))

    # 4. Scrolled Hawken brass trigger guard seated snugly against stock belly + rear set-trigger spur
    guard_frames = [
        (-0.022, +0.016, +0.92, -0.38, 0.013, 0.0050),
        (+0.026, -0.002, +0.92, +0.39, 0.013, 0.0050),
        (+0.044, +0.020, +0.82, +0.57, 0.014, 0.0050),
        (+0.088, +0.028, +1.00,  0.00, 0.014, 0.0050),
        (+0.120, +0.016, +0.74, -0.67, 0.014, 0.0050),
        (+0.138, -0.005, +0.88, -0.47, 0.013, 0.0050),
        (+0.172, -0.007, +1.00,  0.00, 0.012, 0.0050),
    ]
    trigger_guard = s3d.loft(
        "rifle_trigger_guard",
        *[
            s3d.at(s3d.rect(wx, th, r=0.0012), on=s3d.Frame((0.0, y, z), normal=(0.0, ty, tz), up=(1.0, 0.0, 0.0)))
            for z, y, tz, ty, wx, th in guard_frames
        ],
    )
    set_trigger = _box_part("rifle_set_trigger", center=(0.0, +0.005, +0.072), size=(0.0045, 0.022, 0.0055), rot_euler=(math.radians(-10), 0, 0))

    # 5. Right-side (+X) Percussion Caplock Plate, Snail Bolster, Threaded Brass Nipple & Copper Cap!
    lock_x = +0.0195
    lockplate = s3d.loft(
        "rifle_lockplate",
        s3d.at(s3d.rect(0.0060, 0.014, r=0.002), on=s3d.Frame((lock_x, -0.024, +0.052))),
        s3d.at(s3d.rect(0.0065, 0.029, r=0.003), on=s3d.Frame((lock_x, -0.024, +0.088))),
        s3d.at(s3d.rect(0.0065, 0.026, r=0.003), on=s3d.Frame((lock_x, -0.025, +0.135))),
        s3d.at(s3d.rect(0.0055, 0.016, r=0.002), on=s3d.Frame((lock_x, -0.027, +0.168))),
    )
    # Bold forged snail bolster protruding from right breech flat into the lock cutout
    bolster = s3d.extrude(
        "rifle_bolster",
        s3d.circle(0.021),
        h=0.019,
        on=s3d.Frame((+0.012, bore_y - 0.002, +0.124), normal=(1, 0, 0), up=(0, 0, 1)),
    )
    nipple = s3d.loft(
        "rifle_percussion_nipple",
        s3d.at(s3d.circle(0.0095), on=s3d.Frame((lock_x + 0.007, bore_y - 0.010, +0.124), normal=(0, -0.96, -0.28), up=(1, 0, 0))),
        s3d.at(s3d.circle(0.0070), on=s3d.Frame((lock_x + 0.007, bore_y - 0.021, +0.121), normal=(0, -0.96, -0.28), up=(1, 0, 0))),
    )
    copper_cap = s3d.loft(
        "rifle_copper_cap",
        s3d.at(s3d.circle(0.0086), on=s3d.Frame((lock_x + 0.007, bore_y - 0.020, +0.121), normal=(0, -0.96, -0.28), up=(1, 0, 0))),
        s3d.at(s3d.circle(0.0080), on=s3d.Frame((lock_x + 0.007, bore_y - 0.027, +0.119), normal=(0, -0.96, -0.28), up=(1, 0, 0))),
    )
    side_escutcheon = _box_part("rifle_side_escutcheon", center=(-0.0195, -0.025, +0.112), size=(0.0045, 0.015, 0.058))

    # 6. ANIMATED `bone_hammer`: Bold 1840s C-curved Dolphin-Spur Percussion Hammer!
    hammer_pivot = (lock_x + 0.006, -0.025, +0.096)
    hx = lock_x + 0.0085
    hammer_boss = s3d.extrude(
        "rifle_hammer_boss",
        s3d.circle(0.019),
        h=0.009,
        on=s3d.Frame((lock_x + 0.002, hammer_pivot[1], hammer_pivot[2]), normal=(1, 0, 0), up=(0, 0, 1)),
    )
    hammer_arm = s3d.loft(
        "rifle_hammer_arm",
        s3d.at(s3d.rect(0.0080, 0.014, r=0.002), on=s3d.Frame((hx, -0.027, +0.096))),
        s3d.at(s3d.rect(0.0080, 0.013, r=0.002), on=s3d.Frame((hx, -0.049, +0.086))),
        s3d.at(s3d.rect(0.0085, 0.013, r=0.002), on=s3d.Frame((hx, -0.072, +0.091))),
        s3d.at(s3d.rect(0.0100, 0.014, r=0.002), on=s3d.Frame((hx, -0.083, +0.109))),
        s3d.at(s3d.rect(0.0125, 0.015, r=0.002), on=s3d.Frame((hx, -0.078, +0.123))),  # bold striking cup nose!
    )
    hammer_spur = s3d.loft(
        "rifle_hammer_spur",
        s3d.at(s3d.rect(0.0085, 0.010, r=0.0015), on=s3d.Frame((hx, -0.074, +0.089))),
        s3d.at(s3d.rect(0.0095, 0.008, r=0.0015), on=s3d.Frame((hx, -0.089, +0.070))),
        s3d.at(s3d.rect(0.0105, 0.006, r=0.0010), on=s3d.Frame((hx, -0.094, +0.058))),
    )
    for hname in ("rifle_hammer_boss", "rifle_hammer_arm", "rifle_hammer_spur"):
        part_bones[hname] = "bone_hammer"

    # 7. ANIMATED `bone_trigger`: curved front firing trigger seated cleanly inside stock belly
    trigger_pivot = (0.0, -0.008, +0.094)
    trigger_blade = s3d.loft(
        "rifle_trigger",
        s3d.at(s3d.rect(0.0050, 0.008, r=0.001), on=s3d.Frame((0.0, -0.009, +0.094))),
        s3d.at(s3d.rect(0.0050, 0.007, r=0.001), on=s3d.Frame((0.0, +0.009, +0.092))),
        s3d.at(s3d.rect(0.0045, 0.005, r=0.001), on=s3d.Frame((0.0, +0.020, +0.085))),
    )
    part_bones["rifle_trigger"] = "bone_trigger"

    # 8. ANIMATED `bone_ramrod`: full-length hickory ramrod + flared brass tamping tip in under-rib pipes!
    ramrod_pivot = (0.0, ramrod_y, +0.520)
    ramrod_shaft = s3d.loft(
        "rifle_ramrod_shaft",
        s3d.at(s3d.circle(0.0078), on=s3d.Frame((0.0, ramrod_y, +0.260))),
        s3d.at(s3d.circle(0.0088), on=s3d.Frame((0.0, ramrod_y, +0.740))),
    )
    ramrod_tip = s3d.loft(
        "rifle_ramrod_tip",
        s3d.at(s3d.circle(0.0095), on=s3d.Frame((0.0, ramrod_y, +0.736))),
        s3d.at(s3d.circle(0.0124), on=s3d.Frame((0.0, ramrod_y, +0.758))),
        s3d.at(s3d.circle(0.0118), on=s3d.Frame((0.0, ramrod_y, +0.764))),
    )
    part_bones["rifle_ramrod_shaft"] = "bone_ramrod"
    part_bones["rifle_ramrod_tip"] = "bone_ramrod"

    parts = [
        (stock, "oiled_hickory"),
        (buttplate, "aged_brass"),
        (patchbox, "aged_brass"),
        (nosecap, "aged_brass"),
        (wedge_key, "aged_brass"),
        (barrel, "forged_iron"),
        (bore_liner, "blackened_tin"),
        (under_rib, "forged_iron"),
        (breech_tang, "forged_iron"),
        (rear_sight_l, "forged_iron"),
        (rear_sight_r, "forged_iron"),
        (front_sight, "aged_brass"),
        (pipe_entry, "aged_brass"),
        (pipe_mid, "aged_brass"),
        (pipe_front, "aged_brass"),
        (trigger_guard, "aged_brass"),
        (set_trigger, "forged_iron"),
        (lockplate, "forged_iron"),
        (bolster, "forged_iron"),
        (nipple, "aged_brass"),
        (copper_cap, "aged_copper"),
        (side_escutcheon, "aged_brass"),
        (hammer_boss, "forged_iron"),
        (hammer_arm, "forged_iron"),
        (hammer_spur, "forged_iron"),
        (trigger_blade, "forged_iron"),
        (ramrod_shaft, "end_grain_wood"),
        (ramrod_tip, "aged_brass"),
    ]

    rig_spec = frig.FirearmRigSpec(
        lock_kind="percussion",
        hammer_pivot=hammer_pivot,
        frizzen_pivot=None,
        trigger_pivot=trigger_pivot,
        ramrod_pivot=ramrod_pivot,
        bore_y=bore_y,
        muzzle_z=muzzle_z,
        ramrod_y=ramrod_y,
        ramrod_draw_dz=0.520,
        ramrod_ram_depth=0.265,
        hammer_half_cock_deg=-22.0,
        hammer_full_cock_deg=-52.0,
        hammer_strike_deg=+10.0,
        part_bones=part_bones,
    )
    return parts, 0.008, rig_spec


# Wrap builders for nb3_bake_held.py compatibility (returns (parts, contact_r)) + expose RIG_BUILDERS for rigged bake!
def _wrap_static(fn):
    def _inner():
        parts, cr, _spec = fn()
        return parts, cr
    return _inner


RIG_BUILDERS = {
    "flintlock_pistol": make_flintlock_pistol,
    "percussion_rifle": make_percussion_rifle,
}

BUILDERS = {k: _wrap_static(v) for k, v in RIG_BUILDERS.items()}


def main() -> int:
    OUT_DIR.mkdir(parents=True, exist_ok=True)
    TEX_DIR.mkdir(parents=True, exist_ok=True)
    PROOF_DIR.mkdir(parents=True, exist_ok=True)

    argv = sys.argv[sys.argv.index("--") + 1 :] if "--" in sys.argv else []
    selected = argv if argv else list(RIG_BUILDERS.keys())
    for name in selected:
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
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
