#!/usr/bin/env python3
"""Build Wandering Years' Batch 8 rigged 19th-century firearms (flintlocks & percussion caplocks/revolvers, NO matchlocks)
using sand3d 1.7.0 in the canonical held frame:
  origin = right hand palm grip on pistol grip / rifle wrist (0, 0, 0)
  Blender +Z -> glTF +Y = barrel / muzzle forward (maps to FPS -Z downrange!)
  Blender -Y -> glTF +Z = top of barrel / sights / hammer spur (maps to FPS +Y up!)
  Blender +X -> glTF +X = right side of gun (lockplate, cock/hammer, frizzen, pan/nipple)

Batch 8 Lineup (4 mechanically distinct 19th-century firearms):
  1. percussion_pistol.glb    - 1840s Percussion Belt Pistol
                                (checkered dark walnut half-stock, heavy octagonal hollow-bore barrel,
                                 animated dolphin hammer + bolster + nipple + copper cap + trigger + sliding ramrod)
  2. flintlock_musket.glb     - 1815s Frontier / Trade Flintlock Musket
                                (full walnut stock with 3 brass barrel bands & sling swivel, long tapered round
                                 hollow-bore barrel, full flintlock: gooseneck cock + gunflint + snapping frizzen +
                                 brass pan + V-spring + animated trigger + full-length trumpet-head ramrod)
  3. double_barrel_fowler.glb - 1845s Side-by-Side Double-Barrel Percussion Fowler / Coach Gun
                                (twin side-by-side hollow-bore round barrels + center rib & brass bead,
                                 twin independent right & left dolphin hammers & copper caps, twin curved triggers,
                                 under-rib sliding ramrod that tamps both right & left hollow bores in `reload_ram`)
  4. percussion_revolver.glb  - 1851 Navy-Style Cap-and-Ball Percussion Revolver
                                (walnut grip with brass backstrap & trigger guard, open-top steel frame,
                                 heavy octagonal hollow-bore barrel, true rotating 6-chamber steel cylinder with
                                 recessed chambers & 6 rear nipples/copper caps rotating 60 deg on `cock`,
                                 hinged under-barrel loading lever swinging downward cleanly in `reload_ram`,
                                 central spur hammer & trigger)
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


REPO_ROOT = THIS_DIR.parents[2]
OUT_DIR = REPO_ROOT / "authoring" / "assets" / "held" / "batch8-firearms"
TEX_DIR = OUT_DIR / "textures"
PROOF_DIR = OUT_DIR / "proofs"


def _hollow_barrel(
    name: str,
    stations: List[Tuple[float, float, int, int]],
    y_center: float,
    bore_radius: float,
    bore_depth: float,
    x_center: float = 0.0,
) -> Tuple[bpy.types.Object, bpy.types.Object]:
    """Builds a real thick-walled barrel with a genuine recessed hollow muzzle bore (optional x_center for twin barrels)."""
    n_seg = 16
    bm = bmesh.new()
    rings: List[List[bmesh.types.BMVert]] = []

    def make_ring_pts(z: float, rad: float, octagonal: bool) -> List[Vector]:
        pts = []
        for i in range(n_seg):
            a = 2.0 * math.pi * i / n_seg + (math.pi / 8.0)
            if octagonal:
                sector = (a % (math.pi / 4.0)) - (math.pi / 8.0)
                r = rad * math.cos(math.pi / 8.0) / max(0.5, math.cos(sector))
            else:
                r = rad
            pts.append(Vector((x_center + r * math.cos(a), y_center + r * math.sin(a), z)))
        return pts

    for z, rad, is_oct, _ in stations:
        rings.append([bm.verts.new(p) for p in make_ring_pts(z, rad, bool(is_oct))])

    z_muzzle = stations[-1][0]
    inner_lip = [bm.verts.new(p) for p in make_ring_pts(z_muzzle - 0.0015, bore_radius, False)]
    inner_deep = [bm.verts.new(p) for p in make_ring_pts(z_muzzle - bore_depth, bore_radius * 0.96, False)]
    rings.append(inner_lip)
    rings.append(inner_deep)

    for r_idx in range(len(rings) - 1):
        r0 = rings[r_idx]
        r1 = rings[r_idx + 1]
        for i in range(n_seg):
            j = (i + 1) % n_seg
            bm.faces.new((r0[i], r0[j], r1[j], r1[i]))

    bm.faces.new(list(reversed(rings[0])))
    bm.faces.new(rings[-1])
    bmesh.ops.recalc_face_normals(bm, faces=bm.faces[:])

    mesh = bpy.data.meshes.new(name)
    bm.to_mesh(mesh)
    bm.free()
    outer_obj = bpy.data.objects.new(name, mesh)
    bpy.context.collection.objects.link(outer_obj)

    bore_liner = s3d.loft(
        f"{name}_bore_liner",
        s3d.at(s3d.circle(bore_radius * 1.94), on=s3d.Frame((x_center, y_center, z_muzzle - bore_depth))),
        s3d.at(s3d.circle(bore_radius * 1.94), on=s3d.Frame((x_center, y_center, z_muzzle - 0.0025))),
    )
    return outer_obj, bore_liner


def _box_part(
    name: str,
    center: Tuple[float, float, float],
    size: Tuple[float, float, float],
    rot_euler: Tuple[float, float, float] = (0.0, 0.0, 0.0),
) -> bpy.types.Object:
    sx, sy, sz = size
    obj = s3d.extrude(name, s3d.rect(sx, sy, r=min(sx, sy) * 0.14), h=sz, on=s3d.Frame((0.0, 0.0, -sz * 0.5)))
    obj.rotation_euler = rot_euler
    obj.location = center
    return obj


# ---------------------------------------------------------------------------
# 1. 1840s Percussion Belt Pistol (0.37 m overall, grip at 0,0,0)
#    Reference: 10_firearms_19c.jpg top-right
#      - Curved checkered dark-walnut half-stock (rounded wood pommel, brass nosecap)
#      - Heavy octagonal blued-iron hollow-bore barrel + iron under-rib & ramrod pipe
#      - Right-side caplock plate, snail bolster, brass nipple & copper cap
#      - Animated dolphin percussion hammer (`bone_hammer`), trigger (`bone_trigger`),
#        and steel-tipped under-barrel sliding ramrod (`bone_ramrod`)
# ---------------------------------------------------------------------------
def make_percussion_pistol() -> Tuple[List[Tuple[bpy.types.Object, str]], float, frig.FirearmRigSpec]:
    s3d.empty_scene()
    s3d.units("m")
    s3d.facets(14)

    part_bones: Dict[str, str] = {}
    bore_y = -0.044
    ramrod_y = -0.017
    muzzle_z = +0.278

    # 1. Steeply curved dark-walnut half-stock with plump rounded walnut pommel end (consistent up=(1,0,0) -> zero twist!)
    #    With up=(1,0,0): first dim = vertical/fore-aft depth, second dim = left-to-right width!
    stock_stations = [
        s3d.at(s3d.ellipse(0.028, 0.024), on=s3d.Frame((0.0, +0.088, -0.062), normal=(0.0, 0.80, -0.60), up=(1, 0, 0))),
        s3d.at(s3d.ellipse(0.044, 0.036), on=s3d.Frame((0.0, +0.076, -0.054), normal=(0.0, 0.78, -0.62), up=(1, 0, 0))),
        s3d.at(s3d.superellipse(0.042, 0.035, n=2.2), on=s3d.Frame((0.0, +0.048, -0.036), normal=(0.0, 0.72, -0.69), up=(1, 0, 0))),
        s3d.at(s3d.superellipse(0.038, 0.033, n=2.3), on=s3d.Frame((0.0, +0.020, -0.017), normal=(0.0, 0.60, -0.80), up=(1, 0, 0))),
        s3d.at(s3d.superellipse(0.036, 0.031, n=2.3), on=s3d.Frame((0.0,  0.000,  0.000), normal=(0.0, 0.45, -0.89), up=(1, 0, 0))),
        s3d.at(s3d.superellipse(0.040, 0.034, n=2.6), on=s3d.Frame((0.0, -0.017, +0.032), normal=(0.0, 0.20, -0.98), up=(1, 0, 0))),
        s3d.at(s3d.superellipse(0.043, 0.038, n=2.8), on=s3d.Frame((0.0, -0.024, +0.075), normal=(0.0, 0.00, -1.00), up=(1, 0, 0))),
        s3d.at(s3d.superellipse(0.038, 0.036, n=2.8), on=s3d.Frame((0.0, -0.024, +0.125), normal=(0.0, 0.00, -1.00), up=(1, 0, 0))),
        s3d.at(s3d.superellipse(0.030, 0.031, n=2.6), on=s3d.Frame((0.0, -0.025, +0.172), normal=(0.0, 0.00, -1.00), up=(1, 0, 0))),
    ]
    stock = s3d.loft("ppistol_walnut_stock", *stock_stations)

    # Brass forend nosecap & oval wedge-key escutcheon
    nosecap = s3d.loft(
        "ppistol_brass_nosecap",
        s3d.at(s3d.superellipse(0.033, 0.031, n=2.5), on=s3d.Frame((0.0, -0.025, +0.168))),
        s3d.at(s3d.superellipse(0.031, 0.029, n=2.5), on=s3d.Frame((0.0, -0.025, +0.190))),
    )
    wedge_key = _box_part("ppistol_wedge_key", center=(0.0, -0.026, +0.152), size=(0.039, 0.008, 0.016))

    # 2. Heavy full-octagonal hollow-bore iron barrel (+0.056 -> +0.278) + iron under-rib & ramrod pipe
    barrel_stations = [
        (+0.056, 0.0174, 1, 16),
        (+0.155, 0.0165, 1, 16),
        (muzzle_z, 0.0158, 1, 16),
    ]
    barrel, bore_liner = _hollow_barrel("ppistol_barrel", barrel_stations, y_center=bore_y, bore_radius=0.0082, bore_depth=0.140)
    under_rib = s3d.extrude("ppistol_under_rib", s3d.rect(0.012, 0.011, r=0.002), h=0.082, on=s3d.Frame((0.0, bore_y + 0.017, +0.188)))
    pipe_front = s3d.extrude("ppistol_pipe_front", s3d.circle(0.0145), h=0.020, on=s3d.Frame((0.0, ramrod_y, +0.232)))
    breech_tang = s3d.loft(
        "ppistol_breech_tang",
        s3d.at(s3d.rect(0.015, 0.006, r=0.001), on=s3d.Frame((0.0, -0.046, +0.060))),
        s3d.at(s3d.rect(0.013, 0.005, r=0.001), on=s3d.Frame((0.0, -0.034, +0.034))),
        s3d.at(s3d.rect(0.009, 0.004, r=0.001), on=s3d.Frame((0.0, -0.018, +0.010))),
    )
    front_sight = s3d.loft(
        "ppistol_front_sight",
        s3d.at(s3d.rect(0.0036, 0.007, r=0.0005), on=s3d.Frame((0.0, bore_y - 0.014, +0.262))),
        s3d.at(s3d.rect(0.0024, 0.005, r=0.0004), on=s3d.Frame((0.0, bore_y - 0.022, +0.265))),
    )

    # 3. Oval brass trigger guard snugly seated into the stock belly
    guard_frames = [
        (+0.008, +0.009, +0.90, -0.44, 0.013, 0.0048),
        (+0.042, -0.003, +0.92, +0.39, 0.013, 0.0048),
        (+0.056, +0.020, +0.76, +0.65, 0.014, 0.0048),
        (+0.088, +0.029, +1.00,  0.00, 0.014, 0.0048),
        (+0.118, +0.018, +0.76, -0.65, 0.014, 0.0048),
        (+0.132, -0.005, +0.86, -0.51, 0.013, 0.0048),
        (+0.158, -0.008, +1.00,  0.00, 0.012, 0.0048),
    ]
    trigger_guard = s3d.loft(
        "ppistol_trigger_guard",
        *[
            s3d.at(s3d.rect(wx, th, r=0.0012), on=s3d.Frame((0.0, y, z), normal=(0.0, ty, tz), up=(1.0, 0.0, 0.0)))
            for z, y, tz, ty, wx, th in guard_frames
        ],
    )

    # 4. Right-side (+X) caplock plate, snail bolster, brass nipple & copper cap + left escutcheon
    lock_x = +0.0195
    lockplate = s3d.loft(
        "ppistol_lockplate",
        s3d.at(s3d.rect(0.0060, 0.014, r=0.002), on=s3d.Frame((lock_x, -0.024, +0.042))),
        s3d.at(s3d.rect(0.0065, 0.029, r=0.003), on=s3d.Frame((lock_x, -0.024, +0.078))),
        s3d.at(s3d.rect(0.0065, 0.026, r=0.003), on=s3d.Frame((lock_x, -0.025, +0.122))),
        s3d.at(s3d.rect(0.0055, 0.016, r=0.002), on=s3d.Frame((lock_x, -0.026, +0.148))),
    )
    bolster = s3d.extrude(
        "ppistol_bolster",
        s3d.circle(0.020),
        h=0.018,
        on=s3d.Frame((+0.012, bore_y - 0.001, +0.112), normal=(1, 0, 0), up=(0, 0, 1)),
    )
    nipple = s3d.loft(
        "ppistol_nipple",
        s3d.at(s3d.circle(0.0092), on=s3d.Frame((lock_x + 0.0065, bore_y - 0.009, +0.112), normal=(0, -0.96, -0.28), up=(1, 0, 0))),
        s3d.at(s3d.circle(0.0068), on=s3d.Frame((lock_x + 0.0065, bore_y - 0.020, +0.109), normal=(0, -0.96, -0.28), up=(1, 0, 0))),
    )
    copper_cap = s3d.loft(
        "ppistol_copper_cap",
        s3d.at(s3d.circle(0.0084), on=s3d.Frame((lock_x + 0.0065, bore_y - 0.019, +0.109), normal=(0, -0.96, -0.28), up=(1, 0, 0))),
        s3d.at(s3d.circle(0.0078), on=s3d.Frame((lock_x + 0.0065, bore_y - 0.026, +0.107), normal=(0, -0.96, -0.28), up=(1, 0, 0))),
    )
    side_escutcheon = _box_part("ppistol_side_escutcheon", center=(-0.0195, -0.024, +0.095), size=(0.0045, 0.014, 0.048))

    # 5. ANIMATED `bone_hammer`: Dolphin-spur percussion hammer striking onto the copper cap
    hammer_pivot = (lock_x + 0.006, -0.025, +0.084)
    hx = lock_x + 0.0085
    hammer_boss = s3d.extrude(
        "ppistol_hammer_boss",
        s3d.circle(0.0185),
        h=0.009,
        on=s3d.Frame((lock_x + 0.002, hammer_pivot[1], hammer_pivot[2]), normal=(1, 0, 0), up=(0, 0, 1)),
    )
    hammer_arm = s3d.loft(
        "ppistol_hammer_arm",
        s3d.at(s3d.rect(0.0078, 0.014, r=0.002), on=s3d.Frame((hx, -0.027, +0.084))),
        s3d.at(s3d.rect(0.0078, 0.013, r=0.002), on=s3d.Frame((hx, -0.048, +0.074))),
        s3d.at(s3d.rect(0.0082, 0.013, r=0.002), on=s3d.Frame((hx, -0.070, +0.080))),
        s3d.at(s3d.rect(0.0098, 0.014, r=0.002), on=s3d.Frame((hx, -0.081, +0.098))),
        s3d.at(s3d.rect(0.0120, 0.014, r=0.002), on=s3d.Frame((hx, -0.076, +0.111))),
    )
    hammer_spur = s3d.loft(
        "ppistol_hammer_spur",
        s3d.at(s3d.rect(0.0082, 0.010, r=0.0015), on=s3d.Frame((hx, -0.072, +0.078))),
        s3d.at(s3d.rect(0.0092, 0.008, r=0.0015), on=s3d.Frame((hx, -0.087, +0.059))),
        s3d.at(s3d.rect(0.0100, 0.006, r=0.0010), on=s3d.Frame((hx, -0.092, +0.048))),
    )
    for hname in ("ppistol_hammer_boss", "ppistol_hammer_arm", "ppistol_hammer_spur"):
        part_bones[hname] = "bone_hammer"

    # 6. ANIMATED `bone_trigger`: curved iron trigger inside stock belly
    trigger_pivot = (0.0, -0.008, +0.088)
    trigger_blade = s3d.loft(
        "ppistol_trigger",
        s3d.at(s3d.rect(0.0050, 0.008, r=0.001), on=s3d.Frame((0.0, -0.009, +0.088))),
        s3d.at(s3d.rect(0.0050, 0.007, r=0.001), on=s3d.Frame((0.0, +0.009, +0.086))),
        s3d.at(s3d.rect(0.0045, 0.005, r=0.001), on=s3d.Frame((0.0, +0.020, +0.079))),
    )
    part_bones["ppistol_trigger"] = "bone_trigger"

    # 7. ANIMATED `bone_ramrod`: sliding steel/hickory ramrod tucked cleanly under the octagonal barrel
    ramrod_pivot = (0.0, ramrod_y, +0.185)
    ramrod_shaft = s3d.loft(
        "ppistol_ramrod_shaft",
        s3d.at(s3d.circle(0.0074), on=s3d.Frame((0.0, ramrod_y, +0.105))),
        s3d.at(s3d.circle(0.0082), on=s3d.Frame((0.0, ramrod_y, +0.264))),
    )
    ramrod_tip = s3d.loft(
        "ppistol_ramrod_tip",
        s3d.at(s3d.circle(0.0090), on=s3d.Frame((0.0, ramrod_y, +0.262))),
        s3d.at(s3d.circle(0.0124), on=s3d.Frame((0.0, ramrod_y, +0.273))),
        s3d.at(s3d.circle(0.0112), on=s3d.Frame((0.0, ramrod_y, +0.278))),
    )
    part_bones["ppistol_ramrod_shaft"] = "bone_ramrod"
    part_bones["ppistol_ramrod_tip"] = "bone_ramrod"

    parts = [
        (stock, "oiled_hickory"),
        (nosecap, "aged_brass"),
        (wedge_key, "aged_brass"),
        (barrel, "forged_iron"),
        (bore_liner, "blackened_tin"),
        (under_rib, "forged_iron"),
        (pipe_front, "forged_iron"),
        (breech_tang, "forged_iron"),
        (front_sight, "honed_steel"),
        (trigger_guard, "aged_brass"),
        (lockplate, "forged_iron"),
        (bolster, "forged_iron"),
        (nipple, "aged_brass"),
        (copper_cap, "aged_copper"),
        (side_escutcheon, "aged_brass"),
        (hammer_boss, "forged_iron"),
        (hammer_arm, "forged_iron"),
        (hammer_spur, "forged_iron"),
        (trigger_blade, "forged_iron"),
        (ramrod_shaft, "honed_steel"),
        (ramrod_tip, "honed_steel"),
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
        ramrod_draw_dz=0.195,
        ramrod_ram_depth=0.125,
        hammer_half_cock_deg=-22.0,
        hammer_full_cock_deg=-52.0,
        hammer_strike_deg=+10.0,
        part_bones=part_bones,
    )
    return parts, 0.008, rig_spec


# ---------------------------------------------------------------------------
# 2. 1815s Frontier / Trade Flintlock Musket (1.16 m overall, wrist grip at 0,0,0)
#    Reference: 10_firearms_19c.jpg bottom-left
#      - Full-length dark walnut stock with flat brass military buttplate
#      - Three brass barrel bands (rear band, mid band + brass sling swivel, double-strap nose band)
#      - Long tapered round hollow-bore iron barrel + brass blade front sight
#      - Full right flintlock: lockplate, brass flash pan, V-spring, animated gooseneck cock +
#        clamped gunflint (`bone_hammer`), snapping L-shaped steel frizzen (`bone_frizzen`),
#        animated trigger (`bone_trigger`), and full-length trumpet-head ramrod (`bone_ramrod`)
# ---------------------------------------------------------------------------
def make_flintlock_musket() -> Tuple[List[Tuple[bpy.types.Object, str]], float, frig.FirearmRigSpec]:
    s3d.empty_scene()
    s3d.units("m")
    s3d.facets(14)

    part_bones: Dict[str, str] = {}
    bore_y = -0.044
    ramrod_y = -0.015
    muzzle_z = +0.865

    # 1. Full-length dark walnut military/trade musket stock (-0.295 -> +0.768)
    stock_stations = [
        (-0.295, +0.052, 0.041, 0.114, 2.4),  # straight military buttstock
        (-0.220, +0.040, 0.041, 0.094, 2.4),
        (-0.140, +0.026, 0.039, 0.070, 2.4),
        (-0.070, +0.012, 0.034, 0.046, 2.3),
        ( 0.000,  0.000, 0.031, 0.037, 2.3),  # right-hand wrist grip (origin!)
        (+0.048, -0.015, 0.035, 0.042, 2.6),  # receiver rear
        (+0.115, -0.023, 0.039, 0.046, 2.8),  # flintlock mortise
        (+0.180, -0.025, 0.036, 0.038, 2.6),  # forend entry
        (+0.380, -0.026, 0.033, 0.034, 2.5),  # rear band region
        (+0.575, -0.027, 0.031, 0.031, 2.5),  # mid band region
        (+0.768, -0.028, 0.029, 0.028, 2.4),  # double-strap nose band seat
    ]
    stock = s3d.loft(
        "musket_walnut_stock",
        *[s3d.at(s3d.superellipse(wx, hy, n=sn), on=s3d.Frame((0.0, y, z))) for z, y, wx, hy, sn in stock_stations],
    )

    # Flat military brass buttplate with top tang strap
    buttplate = s3d.loft(
        "musket_brass_buttplate",
        s3d.at(s3d.superellipse(0.043, 0.116, n=2.5), on=s3d.Frame((0.0, +0.052, -0.291))),
        s3d.at(s3d.superellipse(0.044, 0.118, n=2.5), on=s3d.Frame((0.0, +0.052, -0.302))),
        s3d.at(s3d.superellipse(0.038, 0.112, n=2.4), on=s3d.Frame((0.0, +0.052, -0.307))),
    )
    butt_tang = _box_part("musket_butt_tang", center=(0.0, -0.002, -0.272), size=(0.018, 0.006, 0.052), rot_euler=(math.radians(-10), 0, 0))

    # 2. Long tapered round hollow-bore iron musket barrel (+0.072 -> +0.865)
    barrel_stations = [
        (+0.072, 0.0172, 1, 16),  # brief octagonal breech flat
        (+0.160, 0.0162, 0, 16),  # smooth tapered round
        (+0.460, 0.0148, 0, 16),
        (+0.780, 0.0138, 0, 16),
        (muzzle_z, 0.0140, 0, 16),  # crowned musket muzzle!
    ]
    barrel, bore_liner = _hollow_barrel("musket_barrel", barrel_stations, y_center=bore_y, bore_radius=0.0092, bore_depth=0.310)
    breech_tang = s3d.loft(
        "musket_breech_tang",
        s3d.at(s3d.rect(0.015, 0.005, r=0.001), on=s3d.Frame((0.0, -0.048, +0.075))),
        s3d.at(s3d.rect(0.013, 0.004, r=0.001), on=s3d.Frame((0.0, -0.035, +0.044))),
        s3d.at(s3d.rect(0.009, 0.003, r=0.001), on=s3d.Frame((0.0, -0.020, +0.016))),
    )
    front_sight = s3d.loft(
        "musket_front_sight",
        s3d.at(s3d.rect(0.0040, 0.007, r=0.0005), on=s3d.Frame((0.0, bore_y - 0.013, +0.838))),
        s3d.at(s3d.rect(0.0026, 0.005, r=0.0004), on=s3d.Frame((0.0, bore_y - 0.021, +0.842))),
    )
    # Military socket-bayonet stud brazed beneath the round muzzle (locks the slotted socket ring!)
    bayonet_lug = _box_part("musket_bayonet_lug", center=(0.0, bore_y + 0.0145, +0.836), size=(0.006, 0.006, 0.012))

    # 3. Three iconic military brass barrel bands wrapping both stock & barrel (+ sling swivel on mid band!)
    band_rear = s3d.extrude("musket_band_rear", s3d.superellipse(0.037, 0.056, n=2.4), h=0.024, on=s3d.Frame((0.0, -0.034, +0.368)))
    band_mid = s3d.extrude("musket_band_mid", s3d.superellipse(0.035, 0.053, n=2.4), h=0.022, on=s3d.Frame((0.0, -0.034, +0.564)))
    # Lower sling swivel loop hanging under the middle barrel band
    sling_lug = _box_part("musket_sling_lug", center=(0.0, -0.003, +0.575), size=(0.008, 0.016, 0.012))
    sling_ring = s3d.loft(
        "musket_sling_ring",
        s3d.at(s3d.rect(0.006, 0.005, r=0.001), on=s3d.Frame((0.0, +0.004, +0.568))),
        s3d.at(s3d.rect(0.006, 0.005, r=0.001), on=s3d.Frame((0.0, +0.018, +0.571))),
        s3d.at(s3d.rect(0.006, 0.005, r=0.001), on=s3d.Frame((0.0, +0.018, +0.581))),
        s3d.at(s3d.rect(0.006, 0.005, r=0.001), on=s3d.Frame((0.0, +0.004, +0.582))),
    )
    # Double-strapped brass nosecap band (classic Charleville / 1816 musket profile!)
    band_nose_rear = s3d.extrude("musket_band_nose_r", s3d.superellipse(0.034, 0.051, n=2.4), h=0.020, on=s3d.Frame((0.0, -0.034, +0.720)))
    band_nose_bridge = s3d.extrude("musket_band_nose_b", s3d.superellipse(0.032, 0.031, n=2.4), h=0.054, on=s3d.Frame((0.0, -0.026, +0.728)))
    band_nose_front = s3d.extrude("musket_band_nose_f", s3d.superellipse(0.033, 0.050, n=2.4), h=0.020, on=s3d.Frame((0.0, -0.034, +0.768)))

    # 4. Military brass trigger guard bow seated snugly into stock belly
    guard_frames = [
        (-0.016, +0.013, +0.92, -0.39, 0.013, 0.0050),
        (+0.032, -0.002, +0.92, +0.39, 0.013, 0.0050),
        (+0.050, +0.021, +0.78, +0.62, 0.014, 0.0050),
        (+0.090, +0.030, +1.00,  0.00, 0.014, 0.0050),
        (+0.122, +0.018, +0.76, -0.65, 0.014, 0.0050),
        (+0.138, -0.005, +0.88, -0.47, 0.013, 0.0050),
        (+0.174, -0.007, +1.00,  0.00, 0.012, 0.0050),
    ]
    trigger_guard = s3d.loft(
        "musket_trigger_guard",
        *[
            s3d.at(s3d.rect(wx, th, r=0.0012), on=s3d.Frame((0.0, y, z), normal=(0.0, ty, tz), up=(1.0, 0.0, 0.0)))
            for z, y, tz, ty, wx, th in guard_frames
        ],
    )

    # 5. Full Right-Side (+X) Flintlock Plate, Brass Flash Pan, V-Spring & Left Brass Sideplate
    lock_x = +0.020
    lockplate = s3d.loft(
        "musket_lockplate",
        s3d.at(s3d.rect(0.0062, 0.014, r=0.002), on=s3d.Frame((lock_x, -0.024, +0.052))),
        s3d.at(s3d.rect(0.0068, 0.030, r=0.003), on=s3d.Frame((lock_x, -0.024, +0.084))),
        s3d.at(s3d.rect(0.0068, 0.030, r=0.003), on=s3d.Frame((lock_x, -0.025, +0.136))),
        s3d.at(s3d.rect(0.0058, 0.018, r=0.002), on=s3d.Frame((lock_x, -0.026, +0.168))),
    )
    flash_pan = _box_part("musket_flash_pan", center=(lock_x + 0.0085, -0.043, +0.130), size=(0.018, 0.011, 0.022))
    frizzen_spring = s3d.loft(
        "musket_frizzen_spring",
        s3d.at(s3d.rect(0.0058, 0.0046, r=0.001), on=s3d.Frame((lock_x + 0.0048, -0.032, +0.144))),
        s3d.at(s3d.rect(0.0058, 0.0046, r=0.001), on=s3d.Frame((lock_x + 0.0048, -0.023, +0.166))),
        s3d.at(s3d.rect(0.0058, 0.0046, r=0.001), on=s3d.Frame((lock_x + 0.0048, -0.018, +0.146))),
    )
    sideplate = s3d.loft(
        "musket_brass_sideplate",
        s3d.at(s3d.rect(0.0048, 0.014, r=0.002), on=s3d.Frame((-0.020, -0.024, +0.074))),
        s3d.at(s3d.rect(0.0048, 0.018, r=0.002), on=s3d.Frame((-0.020, -0.024, +0.110))),
        s3d.at(s3d.rect(0.0048, 0.015, r=0.002), on=s3d.Frame((-0.020, -0.025, +0.148))),
    )

    # 6. ANIMATED `bone_hammer`: Bold Military Gooseneck Flintlock Cock + Jaws + Jaw Screw + Gunflint
    cock_pivot = (lock_x + 0.006, -0.025, +0.098)
    cock_x = lock_x + 0.0088
    cock_boss = s3d.extrude(
        "musket_cock_boss",
        s3d.circle(0.019),
        h=0.009,
        on=s3d.Frame((lock_x + 0.002, cock_pivot[1], cock_pivot[2]), normal=(1, 0, 0), up=(0, 0, 1)),
    )
    cock_neck = s3d.loft(
        "musket_cock_neck",
        s3d.at(s3d.rect(0.0078, 0.014, r=0.002), on=s3d.Frame((cock_x, -0.027, +0.098))),
        s3d.at(s3d.rect(0.0078, 0.013, r=0.002), on=s3d.Frame((cock_x, -0.050, +0.088))),
        s3d.at(s3d.rect(0.0078, 0.012, r=0.002), on=s3d.Frame((cock_x, -0.067, +0.097))),
        s3d.at(s3d.rect(0.0088, 0.014, r=0.002), on=s3d.Frame((cock_x, -0.082, +0.107))),
    )
    cock_jaw_lower = _box_part("musket_cock_jaw_l", center=(cock_x + 0.001, -0.071, +0.113), size=(0.014, 0.006, 0.024), rot_euler=(math.radians(16), 0, 0))
    cock_jaw_upper = _box_part("musket_cock_jaw_u", center=(cock_x + 0.001, -0.084, +0.110), size=(0.014, 0.006, 0.020), rot_euler=(math.radians(16), 0, 0))
    cock_jaw_screw = s3d.loft(
        "musket_cock_screw",
        s3d.at(s3d.circle(0.0070), on=s3d.Frame((cock_x + 0.001, -0.086, +0.106), normal=(0, -1, 0), up=(1, 0, 0))),
        s3d.at(s3d.circle(0.0135), on=s3d.Frame((cock_x + 0.001, -0.096, +0.103), normal=(0, -1, 0), up=(1, 0, 0))),
        s3d.at(s3d.circle(0.0090), on=s3d.Frame((cock_x + 0.001, -0.102, +0.102), normal=(0, -1, 0), up=(1, 0, 0))),
    )
    gunflint = s3d.loft(
        "musket_gunflint",
        s3d.at(s3d.rect(0.014, 0.0080, r=0.001), on=s3d.Frame((cock_x + 0.001, -0.077, +0.109))),
        s3d.at(s3d.rect(0.014, 0.0058, r=0.0008), on=s3d.Frame((cock_x + 0.001, -0.074, +0.126))),
        s3d.at(s3d.rect(0.013, 0.0024, r=0.0004), on=s3d.Frame((cock_x + 0.001, -0.071, +0.136))),
    )
    for cname in ("musket_cock_boss", "musket_cock_neck", "musket_cock_jaw_l", "musket_cock_jaw_u", "musket_cock_screw", "musket_gunflint"):
        part_bones[cname] = "bone_hammer"

    # 7. ANIMATED `bone_frizzen`: Bold L-shaped hardened steel frizzen
    frizzen_pivot = (lock_x + 0.0075, -0.036, +0.145)
    frizzen_pan_cover = _box_part("musket_frizzen_cover", center=(lock_x + 0.0095, -0.049, +0.132), size=(0.017, 0.0058, 0.025))
    frizzen_steel = s3d.loft(
        "musket_frizzen_steel",
        s3d.at(s3d.rect(0.016, 0.0058, r=0.001), on=s3d.Frame((lock_x + 0.0095, -0.049, +0.143))),
        s3d.at(s3d.rect(0.016, 0.0058, r=0.001), on=s3d.Frame((lock_x + 0.0095, -0.071, +0.147))),
        s3d.at(s3d.rect(0.015, 0.0048, r=0.001), on=s3d.Frame((lock_x + 0.0095, -0.092, +0.154))),
    )
    part_bones["musket_frizzen_cover"] = "bone_frizzen"
    part_bones["musket_frizzen_steel"] = "bone_frizzen"

    # 8. ANIMATED `bone_trigger`: curved iron military trigger
    trigger_pivot = (0.0, -0.008, +0.094)
    trigger_blade = s3d.loft(
        "musket_trigger",
        s3d.at(s3d.rect(0.0052, 0.008, r=0.001), on=s3d.Frame((0.0, -0.009, +0.094))),
        s3d.at(s3d.rect(0.0052, 0.007, r=0.001), on=s3d.Frame((0.0, +0.009, +0.092))),
        s3d.at(s3d.rect(0.0046, 0.005, r=0.001), on=s3d.Frame((0.0, +0.021, +0.084))),
    )
    part_bones["musket_trigger"] = "bone_trigger"

    # 9. ANIMATED `bone_ramrod`: Full-length iron military trumpet-head ramrod seated in stock channel!
    ramrod_pivot = (0.0, ramrod_y, +0.580)
    ramrod_shaft = s3d.loft(
        "musket_ramrod_shaft",
        s3d.at(s3d.circle(0.0076), on=s3d.Frame((0.0, ramrod_y, +0.290))),
        s3d.at(s3d.circle(0.0088), on=s3d.Frame((0.0, ramrod_y, +0.828))),
    )
    ramrod_tip = s3d.loft(
        "musket_ramrod_tip",
        s3d.at(s3d.circle(0.0096), on=s3d.Frame((0.0, ramrod_y, +0.826))),
        s3d.at(s3d.circle(0.0155), on=s3d.Frame((0.0, ramrod_y, +0.854))),
        s3d.at(s3d.circle(0.0145), on=s3d.Frame((0.0, ramrod_y, +0.861))),
    )
    part_bones["musket_ramrod_shaft"] = "bone_ramrod"
    part_bones["musket_ramrod_tip"] = "bone_ramrod"

    parts = [
        (stock, "oiled_hickory"),
        (buttplate, "aged_brass"),
        (butt_tang, "aged_brass"),
        (barrel, "forged_iron"),
        (bore_liner, "blackened_tin"),
        (breech_tang, "forged_iron"),
        (front_sight, "aged_brass"),
        (bayonet_lug, "forged_iron"),
        (band_rear, "aged_brass"),
        (band_mid, "aged_brass"),
        (sling_lug, "aged_brass"),
        (sling_ring, "forged_iron"),
        (band_nose_rear, "aged_brass"),
        (band_nose_bridge, "aged_brass"),
        (band_nose_front, "aged_brass"),
        (trigger_guard, "aged_brass"),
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
        (ramrod_shaft, "honed_steel"),
        (ramrod_tip, "honed_steel"),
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
        ramrod_draw_dz=0.600,
        ramrod_ram_depth=0.295,
        hammer_half_cock_deg=-24.0,
        hammer_full_cock_deg=-54.0,
        hammer_strike_deg=+14.0,
        frizzen_open_deg=+72.0,
        bayonet_mount_pivot=(0.0, bore_y, +0.832),
        part_bones=part_bones,
    )
    return parts, 0.008, rig_spec


# ---------------------------------------------------------------------------
# 3. 1845s Side-by-Side Double-Barrel Percussion Fowler / Coach Gun (0.98 m overall)
#    Reference: 11_firearms_fowler_revolver.jpg top
#      - Rich walnut half-stock with brass buttplate, scrolled brass trigger guard, brass nosecap
#      - TWIN side-by-side tapered round hollow-bore barrels at x = +/-0.0135 with steel center rib
#        & brass bead sight + under-rib & twin brass ramrod pipes
#      - TWIN independent right (+X) and left (-X) percussion back-action locks, snail bolsters,
#        brass nipples, copper caps, and ANIMATED twin dolphin hammers (`bone_hammer` & `bone_hammer_l`)
#      - TWIN ANIMATED curved triggers (`bone_trigger` right/front & `bone_trigger_l` left/rear)
#      - ANIMATED hickory & brass ramrod (`bone_ramrod`) that tamps BOTH right & left hollow bores!
# ---------------------------------------------------------------------------
def make_double_barrel_fowler() -> Tuple[List[Tuple[bpy.types.Object, str]], float, frig.FirearmRigSpec]:
    s3d.empty_scene()
    s3d.units("m")
    s3d.facets(14)

    part_bones: Dict[str, str] = {}
    bore_y = -0.044
    ramrod_y = -0.014
    muzzle_z = +0.695
    half_x = 0.0135  # exact twin bore center offset (+X right barrel, -X left barrel)

    # 1. Walnut half-stock wider across the breech/forend to cradle the side-by-side twin barrels cleanly!
    stock_stations = [
        (-0.282, +0.054, 0.042, 0.114, 2.4),  # buttstock heel-to-toe
        (-0.212, +0.042, 0.042, 0.094, 2.4),
        (-0.138, +0.028, 0.040, 0.070, 2.4),
        (-0.070, +0.013, 0.036, 0.046, 2.3),
        ( 0.000,  0.000, 0.034, 0.037, 2.3),  # right-hand wrist grip (origin!)
        (+0.046, -0.014, 0.042, 0.042, 2.6),  # wide double-lock breech transition
        (+0.112, -0.022, 0.052, 0.044, 2.8),  # twin lock mortise
        (+0.180, -0.024, 0.049, 0.036, 2.7),  # wide half-stock forend
        (+0.280, -0.024, 0.046, 0.031, 2.6),  # mid forend (escutcheon region)
        (+0.372, -0.025, 0.042, 0.028, 2.5),  # brass nosecap seat
    ]
    stock = s3d.loft(
        "fowler_walnut_stock",
        *[s3d.at(s3d.superellipse(wx, hy, n=sn), on=s3d.Frame((0.0, y, z))) for z, y, wx, hy, sn in stock_stations],
    )

    buttplate = s3d.loft(
        "fowler_brass_buttplate",
        s3d.at(s3d.superellipse(0.044, 0.116, n=2.5), on=s3d.Frame((0.0, +0.054, -0.278))),
        s3d.at(s3d.superellipse(0.045, 0.118, n=2.5), on=s3d.Frame((0.0, +0.054, -0.289))),
        s3d.at(s3d.superellipse(0.038, 0.110, n=2.4), on=s3d.Frame((0.0, +0.054, -0.294))),
    )
    butt_tang = _box_part("fowler_butt_tang", center=(0.0, -0.002, -0.262), size=(0.018, 0.006, 0.048), rot_euler=(math.radians(-10), 0, 0))
    nosecap = s3d.loft(
        "fowler_brass_nosecap",
        s3d.at(s3d.superellipse(0.044, 0.030, n=2.5), on=s3d.Frame((0.0, -0.025, +0.366))),
        s3d.at(s3d.superellipse(0.041, 0.028, n=2.5), on=s3d.Frame((0.0, -0.025, +0.394))),
    )
    wedge_key = _box_part("fowler_wedge_key", center=(0.0, -0.027, +0.285), size=(0.050, 0.008, 0.018))

    # 2. TWIN Side-by-Side Round Hollow-Bore Barrels (+0.095 -> +0.695) + Center Sighting Rib & Under-Rib!
    barrel_stations = [
        (+0.095, 0.0144, 0, 16),  # twin breech swells touching cleanly at center
        (+0.260, 0.0135, 0, 16),
        (+0.490, 0.0128, 0, 16),
        (muzzle_z, 0.0126, 0, 16),  # twin crowned hollow shotgun muzzles!
    ]
    barrel_r, bore_liner_r = _hollow_barrel("fowler_barrel_r", barrel_stations, y_center=bore_y, bore_radius=0.0086, bore_depth=0.250, x_center=+half_x)
    barrel_l, bore_liner_l = _hollow_barrel("fowler_barrel_l", barrel_stations, y_center=bore_y, bore_radius=0.0086, bore_depth=0.250, x_center=-half_x)

    # Top center sighting rib bridging the two barrels + lower under-rib carrying the brass ramrod pipes
    top_rib = s3d.extrude("fowler_top_rib", s3d.rect(0.011, 0.008, r=0.0015), h=0.598, on=s3d.Frame((0.0, bore_y - 0.010, +0.096)))
    under_rib = s3d.extrude("fowler_under_rib", s3d.rect(0.012, 0.012, r=0.002), h=0.295, on=s3d.Frame((0.0, bore_y + 0.015, +0.392)))
    breech_tang = s3d.loft(
        "fowler_breech_tang",
        s3d.at(s3d.rect(0.018, 0.006, r=0.001), on=s3d.Frame((0.0, -0.048, +0.098))),
        s3d.at(s3d.rect(0.014, 0.005, r=0.001), on=s3d.Frame((0.0, -0.036, +0.056))),
        s3d.at(s3d.rect(0.010, 0.003, r=0.001), on=s3d.Frame((0.0, -0.020, +0.018))),
    )
    front_bead = s3d.loft(
        "fowler_front_bead",
        s3d.at(s3d.circle(0.0046), on=s3d.Frame((0.0, bore_y - 0.013, +0.678), normal=(0, -1, 0), up=(1, 0, 0))),
        s3d.at(s3d.circle(0.0034), on=s3d.Frame((0.0, bore_y - 0.019, +0.678), normal=(0, -1, 0), up=(1, 0, 0))),
    )

    # 3. Brass under-rib ramrod pipes
    pipe_entry = s3d.extrude("fowler_pipe_entry", s3d.circle(0.0148), h=0.026, on=s3d.Frame((0.0, ramrod_y, +0.384)))
    pipe_mid = s3d.extrude("fowler_pipe_mid", s3d.circle(0.0140), h=0.024, on=s3d.Frame((0.0, ramrod_y, +0.515)))
    pipe_front = s3d.extrude("fowler_pipe_front", s3d.circle(0.0138), h=0.024, on=s3d.Frame((0.0, ramrod_y, +0.635)))

    # 4. Scrolled brass coach-gun trigger guard bow (elongated to frame BOTH curved triggers!)
    guard_frames = [
        (-0.028, +0.016, +0.92, -0.38, 0.014, 0.0050),
        (+0.022, -0.002, +0.92, +0.39, 0.014, 0.0050),
        (+0.042, +0.022, +0.82, +0.57, 0.015, 0.0050),
        (+0.092, +0.030, +1.00,  0.00, 0.015, 0.0050),
        (+0.132, +0.018, +0.74, -0.67, 0.015, 0.0050),
        (+0.148, -0.005, +0.88, -0.47, 0.014, 0.0050),
        (+0.180, -0.007, +1.00,  0.00, 0.013, 0.0050),
    ]
    trigger_guard = s3d.loft(
        "fowler_trigger_guard",
        *[
            s3d.at(s3d.rect(wx, th, r=0.0012), on=s3d.Frame((0.0, y, z), normal=(0.0, ty, tz), up=(1.0, 0.0, 0.0)))
            for z, y, tz, ty, wx, th in guard_frames
        ],
    )

    # 5. TWIN Symmetrical Percussion Locks (Right +X & Left -X): lockplates, bolsters, nipples, copper caps, & animated hammers!
    twin_parts: List[Tuple[bpy.types.Object, str]] = []
    lock_x_abs = 0.0260
    hammer_r_pivot = (+lock_x_abs + 0.0055, -0.024, +0.096)
    hammer_l_pivot = (-lock_x_abs - 0.0055, -0.024, +0.096)

    for side_tag, sgn, bname in (("r", +1.0, "bone_hammer"), ("l", -1.0, "bone_hammer_l")):
        lx = sgn * lock_x_abs
        hx = sgn * (lock_x_abs + 0.0078)
        lp = s3d.loft(
            f"fowler_lockplate_{side_tag}",
            s3d.at(s3d.rect(0.0055, 0.013, r=0.002), on=s3d.Frame((lx, -0.023, +0.048))),
            s3d.at(s3d.rect(0.0060, 0.028, r=0.003), on=s3d.Frame((lx, -0.023, +0.084))),
            s3d.at(s3d.rect(0.0060, 0.025, r=0.003), on=s3d.Frame((lx, -0.024, +0.132))),
            s3d.at(s3d.rect(0.0050, 0.015, r=0.002), on=s3d.Frame((lx, -0.025, +0.162))),
        )
        bol = s3d.extrude(
            f"fowler_bolster_{side_tag}",
            s3d.circle(0.0185),
            h=0.017,
            on=s3d.Frame((sgn * 0.017, bore_y - 0.001, +0.120), normal=(sgn, 0, 0), up=(0, 0, 1)),
        )
        nip_x = sgn * (lock_x_abs + 0.005)
        nip = s3d.loft(
            f"fowler_nipple_{side_tag}",
            s3d.at(s3d.circle(0.0086), on=s3d.Frame((nip_x, bore_y - 0.009, +0.120), normal=(0, -0.96, -0.28), up=(1, 0, 0))),
            s3d.at(s3d.circle(0.0064), on=s3d.Frame((nip_x, bore_y - 0.019, +0.117), normal=(0, -0.96, -0.28), up=(1, 0, 0))),
        )
        cap = s3d.loft(
            f"fowler_cap_{side_tag}",
            s3d.at(s3d.circle(0.0078), on=s3d.Frame((nip_x, bore_y - 0.018, +0.117), normal=(0, -0.96, -0.28), up=(1, 0, 0))),
            s3d.at(s3d.circle(0.0072), on=s3d.Frame((nip_x, bore_y - 0.025, +0.115), normal=(0, -0.96, -0.28), up=(1, 0, 0))),
        )
        hboss = s3d.extrude(
            f"fowler_hammer_boss_{side_tag}",
            s3d.circle(0.018),
            h=0.0085,
            on=s3d.Frame((sgn * (lock_x_abs + 0.002), -0.024, +0.096), normal=(sgn, 0, 0), up=(0, 0, 1)),
        )
        harm = s3d.loft(
            f"fowler_hammer_arm_{side_tag}",
            s3d.at(s3d.rect(0.0075, 0.013, r=0.002), on=s3d.Frame((hx, -0.026, +0.096))),
            s3d.at(s3d.rect(0.0075, 0.012, r=0.002), on=s3d.Frame((hx, -0.047, +0.086))),
            s3d.at(s3d.rect(0.0080, 0.012, r=0.002), on=s3d.Frame((hx, -0.070, +0.090))),
            s3d.at(s3d.rect(0.0095, 0.013, r=0.002), on=s3d.Frame((hx, -0.081, +0.107))),
            s3d.at(s3d.rect(0.0115, 0.013, r=0.002), on=s3d.Frame((hx, -0.076, +0.120))),
        )
        hspur = s3d.loft(
            f"fowler_hammer_spur_{side_tag}",
            s3d.at(s3d.rect(0.0080, 0.0095, r=0.0015), on=s3d.Frame((hx, -0.072, +0.088))),
            s3d.at(s3d.rect(0.0090, 0.0075, r=0.0015), on=s3d.Frame((hx, -0.087, +0.070))),
            s3d.at(s3d.rect(0.0098, 0.0058, r=0.0010), on=s3d.Frame((hx, -0.093, +0.058))),
        )
        for hn in (hboss.name, harm.name, hspur.name):
            part_bones[hn] = bname
        twin_parts.extend([
            (lp, "forged_iron"),
            (bol, "forged_iron"),
            (nip, "aged_brass"),
            (cap, "aged_copper"),
            (hboss, "forged_iron"),
            (harm, "forged_iron"),
            (hspur, "forged_iron"),
        ])

    # 6. TWIN ANIMATED TRIGGERS (`bone_trigger` front/right + `bone_trigger_l` rear/left)
    trigger_r_pivot = (0.0, -0.008, +0.102)
    trigger_r = s3d.loft(
        "fowler_trigger_r",
        s3d.at(s3d.rect(0.0050, 0.008, r=0.001), on=s3d.Frame((+0.001, -0.009, +0.102))),
        s3d.at(s3d.rect(0.0050, 0.007, r=0.001), on=s3d.Frame((+0.001, +0.009, +0.100))),
        s3d.at(s3d.rect(0.0045, 0.005, r=0.001), on=s3d.Frame((+0.001, +0.021, +0.092))),
    )
    trigger_l_pivot = (0.0, -0.008, +0.078)
    trigger_l = s3d.loft(
        "fowler_trigger_l",
        s3d.at(s3d.rect(0.0050, 0.008, r=0.001), on=s3d.Frame((-0.001, -0.009, +0.078))),
        s3d.at(s3d.rect(0.0050, 0.007, r=0.001), on=s3d.Frame((-0.001, +0.009, +0.076))),
        s3d.at(s3d.rect(0.0045, 0.005, r=0.001), on=s3d.Frame((-0.001, +0.021, +0.068))),
    )
    part_bones["fowler_trigger_r"] = "bone_trigger"
    part_bones["fowler_trigger_l"] = "bone_trigger_l"

    # 7. ANIMATED `bone_ramrod`: hickory & brass under-rib ramrod that tamps BOTH right & left hollow bores!
    ramrod_pivot = (0.0, ramrod_y, +0.470)
    ramrod_shaft = s3d.loft(
        "fowler_ramrod_shaft",
        s3d.at(s3d.circle(0.0080), on=s3d.Frame((0.0, ramrod_y, +0.230))),
        s3d.at(s3d.circle(0.0090), on=s3d.Frame((0.0, ramrod_y, +0.672))),
    )
    ramrod_tip = s3d.loft(
        "fowler_ramrod_tip",
        s3d.at(s3d.circle(0.0096), on=s3d.Frame((0.0, ramrod_y, +0.668))),
        s3d.at(s3d.circle(0.0132), on=s3d.Frame((0.0, ramrod_y, +0.688))),
        s3d.at(s3d.circle(0.0124), on=s3d.Frame((0.0, ramrod_y, +0.694))),
    )
    part_bones["fowler_ramrod_shaft"] = "bone_ramrod"
    part_bones["fowler_ramrod_tip"] = "bone_ramrod"

    parts = [
        (stock, "oiled_hickory"),
        (buttplate, "aged_brass"),
        (butt_tang, "aged_brass"),
        (nosecap, "aged_brass"),
        (wedge_key, "aged_brass"),
        (barrel_r, "forged_iron"),
        (bore_liner_r, "blackened_tin"),
        (barrel_l, "forged_iron"),
        (bore_liner_l, "blackened_tin"),
        (top_rib, "forged_iron"),
        (under_rib, "forged_iron"),
        (breech_tang, "forged_iron"),
        (front_bead, "aged_brass"),
        (pipe_entry, "aged_brass"),
        (pipe_mid, "aged_brass"),
        (pipe_front, "aged_brass"),
        (trigger_guard, "aged_brass"),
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
        frizzen_pivot=None,
        trigger_pivot=trigger_r_pivot,
        trigger_l_pivot=trigger_l_pivot,
        ramrod_pivot=ramrod_pivot,
        bore_y=bore_y,
        muzzle_z=muzzle_z,
        ramrod_y=ramrod_y,
        twin_bore_half_x=half_x,
        ramrod_draw_dz=0.475,
        ramrod_ram_depth=0.235,
        hammer_half_cock_deg=-22.0,
        hammer_full_cock_deg=-52.0,
        hammer_strike_deg=+10.0,
        part_bones=part_bones,
    )
    return parts, 0.008, rig_spec


# ---------------------------------------------------------------------------
# 4. 1851 Navy-Style Cap-and-Ball Percussion Revolver (0.35 m overall, grip at 0,0,0)
#    Reference: 11_firearms_fowler_revolver.jpg bottom
#      - Curved dark walnut grip framed by tarnished brass backstrap & brass trigger guard
#      - Open-top case-hardened steel frame + rounded recoil shield
#      - Heavy octagonal hollow-bore barrel with rectangular under-lug, wedge key & brass bead sight
#      - ANIMATED 6-chamber steel cylinder (`bone_cylinder`) with 6 recessed chamber mouths &
#        6 rear brass percussion nipples + copper caps rotating cleanly 60 deg on `cock`!
#      - ANIMATED hinged under-barrel loading lever (`bone_loading_lever`) swinging downward
#        to ram lead balls into the bottom cylinder chamber in `reload_ram`!
#      - ANIMATED central spur hammer (`bone_hammer`) & curved trigger (`bone_trigger`)!
# ---------------------------------------------------------------------------
def make_percussion_revolver() -> Tuple[List[Tuple[bpy.types.Object, str]], float, frig.FirearmRigSpec]:
    s3d.empty_scene()
    s3d.units("m")
    s3d.facets(16)

    part_bones: Dict[str, str] = {}
    bore_y = -0.056          # barrel centerline (top cylinder chamber aligns dead-center here!)
    cyl_radius = 0.0225      # 45mm authentic Navy/Dragoon cylinder diameter
    chamber_orbit = 0.0125   # chamber ring radius around arbor pin
    cyl_y = bore_y + chamber_orbit  # -0.0435: top chamber at bore_y, bottom chamber at -0.031!
    cyl_z0 = +0.044          # cylinder rear face
    cyl_z1 = +0.098          # cylinder front face (54 mm long)
    muzzle_z = +0.278

    # 1. Curved dark-walnut 1851 Navy grip panels framed flush between brass backstrap & brass frontstrap!
    #    Every cross-section is oriented perpendicular to the grip centerline (normal along +Y/-Z grip axis, up=+X),
    #    so in local frame: width_1 (X_local) = depth front-to-back, width_2 (Y_local) = grip thickness left-to-right!
    #    Wait: with Frame(pos, normal=(0, ny, nz), up=(1, 0, 0)), local Y_axis = up = +X_world, local X_axis = Y x Z = (+X) x (0, ny, nz) = (0, -nz, ny)!
    #    Let's use up=(1,0,0): then s3d.superellipse(depth_fb, width_lr) -> first arg along (0, -nz, ny) [front-to-back], second arg along +X [left-to-right]!
    grip_curve = [
        # (y, z, ny, nz, depth_fb, width_lr) from flared flat Navy butt -> palm -> curved tang seated inside steel frame!
        (+0.088, -0.034, +0.96, -0.28, 0.046, 0.031),  # flared Navy butt base
        (+0.064, -0.026, +0.92, -0.39, 0.041, 0.030),  # lower grip
        (+0.034, -0.012, +0.86, -0.51, 0.036, 0.029),  # mid lower grip
        (+0.006, +0.002, +0.76, -0.65, 0.033, 0.028),  # palm grip center
        (-0.016, +0.016, +0.52, -0.85, 0.034, 0.028),  # upper grip curve meeting rear of frame
        (-0.030, +0.030, +0.18, -0.98, 0.032, 0.027),  # seated cleanly inside steel recoil shield & frame housing!
    ]
    grip_wood = s3d.loft(
        "rev_walnut_grip",
        *[
            s3d.at(
                s3d.superellipse(dfb, wlr, n=2.4),
                on=s3d.Frame((0.0, y, z), normal=(0.0, ny, nz), up=(1.0, 0.0, 0.0)),
            )
            for y, z, ny, nz, dfb, wlr in grip_curve
        ],
    )
    # Tarnished brass backstrap hugging the rear (-Z / -Y) spine of the walnut grip seamlessly into the frame tang!
    backstrap = s3d.loft(
        "rev_brass_backstrap",
        *[
            s3d.at(
                s3d.rect(0.009, 0.020, r=0.002),
                on=s3d.Frame(
                    (0.0, y - (-nz) * (dfb * 0.46), z - ny * (dfb * 0.46)),
                    normal=(0.0, ny, nz),
                    up=(1.0, 0.0, 0.0),
                ),
            )
            for y, z, ny, nz, dfb, _wlr in grip_curve
        ],
    )
    # Flat tarnished brass Navy buttplate capping the bottom of the walnut grip & tying backstrap to frontstrap!
    butt_cap = s3d.extrude(
        "rev_brass_butt",
        s3d.superellipse(0.050, 0.033, n=2.4),
        h=0.007,
        on=s3d.Frame((0.0, +0.086, -0.033), normal=(0.0, +0.96, -0.28), up=(1.0, 0.0, 0.0)),
    )

    # 2. Brass frontstrap + oval trigger guard sweeping seamlessly from buttplate up the grip front & around trigger!
    guard_frames = [
        # (z, y, tz, ty, wx, th)
        (-0.014, +0.084, +0.34, -0.94, 0.017, 0.0070),  # meets brass buttplate front edge
        (-0.002, +0.054, +0.44, -0.90, 0.016, 0.0065),  # lower frontstrap hugging walnut
        (+0.012, +0.022, +0.58, -0.81, 0.016, 0.0060),  # mid frontstrap hugging walnut
        (+0.026, -0.004, +0.88, +0.47, 0.015, 0.0055),  # trigger bow rear root under frame
        (+0.042, +0.018, +0.76, +0.65, 0.015, 0.0050),  # rear bow drop
        (+0.066, +0.024, +1.00,  0.00, 0.015, 0.0050),  # bottom of oval brass bow
        (+0.088, +0.014, +0.74, -0.67, 0.015, 0.0050),  # front bow rise
        (+0.095, -0.009, +0.52, -0.85, 0.016, 0.0055),  # front root into brass frame plate
        (+0.098, -0.016, +1.00,  0.00, 0.018, 0.0060),
    ]
    trigger_guard = s3d.loft(
        "rev_trigger_guard",
        *[
            s3d.at(s3d.rect(wx, th, r=0.0012), on=s3d.Frame((0.0, y, z), normal=(0.0, ty, tz), up=(1.0, 0.0, 0.0)))
            for z, y, tz, ty, wx, th in guard_frames
        ],
    )
    # Brass grip frame base bar under the steel receiver
    brass_frame_plate = _box_part("rev_brass_frame_plate", center=(0.0, -0.014, +0.056), size=(0.029, 0.011, 0.084))

    # 3. Open-top steel frame (lower receiver bar under cylinder + rear rounded recoil shield + arbor pin!)
    lower_frame = _box_part("rev_lower_frame", center=(0.0, -0.022, +0.068), size=(0.030, 0.016, 0.096))
    # Rear rounded recoil shield behind the cylinder (+0.024 -> +0.043)
    recoil_shield = s3d.extrude(
        "rev_recoil_shield",
        s3d.circle(cyl_radius * 2.04),
        h=0.019,
        on=s3d.Frame((0.0, cyl_y, +0.024)),
    )
    # Rear frame housing between recoil shield and backstrap (houses hammer pivot & sear, overlaps grip top!)
    frame_housing = _box_part("rev_frame_housing", center=(0.0, -0.029, +0.025), size=(0.030, 0.040, 0.030))
    # Central steel arbor pin running through the cylinder into the barrel lug
    arbor_pin = s3d.extrude("rev_arbor_pin", s3d.circle(0.011), h=0.092, on=s3d.Frame((0.0, cyl_y, +0.032)))

    # 4. Heavy octagonal hollow-bore barrel (+0.102 -> +0.278) + rectangular Colt barrel lug & wedge key!
    barrel_stations = [
        (+0.102, 0.0136, 1, 16),  # octagonal barrel breech just ahead of cylinder gap!
        (+0.195, 0.0130, 1, 16),
        (muzzle_z, 0.0126, 1, 16),  # crowned octagonal hollow muzzle!
    ]
    barrel, bore_liner = _hollow_barrel("rev_barrel", barrel_stations, y_center=bore_y, bore_radius=0.0064, bore_depth=0.145)
    # Iconic 1851 Navy barrel lug joining barrel + arbor + loading-lever hinge!
    barrel_lug = s3d.loft(
        "rev_barrel_lug",
        s3d.at(s3d.rect(0.027, 0.036, r=0.003), on=s3d.Frame((0.0, -0.038, +0.101))),
        s3d.at(s3d.rect(0.026, 0.036, r=0.003), on=s3d.Frame((0.0, -0.038, +0.140))),
        s3d.at(s3d.rect(0.021, 0.024, r=0.002), on=s3d.Frame((0.0, -0.043, +0.156))),
    )
    barrel_wedge = _box_part("rev_barrel_wedge", center=(0.0, -0.042, +0.122), size=(0.034, 0.009, 0.014))
    # Under-barrel loading lever catch stud near muzzle
    lever_catch = _box_part("rev_lever_catch", center=(0.0, -0.041, +0.264), size=(0.010, 0.011, 0.012))
    front_bead = s3d.loft(
        "rev_front_bead",
        s3d.at(s3d.circle(0.0042), on=s3d.Frame((0.0, bore_y - 0.012, +0.266), normal=(0, -1, 0), up=(1, 0, 0))),
        s3d.at(s3d.circle(0.0028), on=s3d.Frame((0.0, bore_y - 0.019, +0.266), normal=(0, -1, 0), up=(1, 0, 0))),
    )

    # 5. ANIMATED `bone_cylinder`: True 6-Chamber Steel Cylinder with 6 Recessed Front Chambers + 6 Rear Brass Nipples & Copper Caps!
    cyl_pivot = (0.0, cyl_y, (cyl_z0 + cyl_z1) * 0.5)
    cyl_body = s3d.loft(
        "rev_cylinder_body",
        s3d.at(s3d.circle(cyl_radius * 1.92), on=s3d.Frame((0.0, cyl_y, cyl_z0))),
        s3d.at(s3d.circle(cyl_radius * 2.00), on=s3d.Frame((0.0, cyl_y, cyl_z0 + 0.006))),
        s3d.at(s3d.circle(cyl_radius * 2.00), on=s3d.Frame((0.0, cyl_y, cyl_z1 - 0.004))),
        s3d.at(s3d.circle(cyl_radius * 1.88), on=s3d.Frame((0.0, cyl_y, cyl_z1))),
    )
    part_bones["rev_cylinder_body"] = "bone_cylinder"
    cyl_parts: List[Tuple[bpy.types.Object, str]] = [(cyl_body, "forged_iron")]

    # Add 6 chamber mouths (front face) + 6 recessed rear brass percussion nipples & copper caps + 6 bolt-stop notches!
    for idx in range(6):
        ang = -math.pi * 0.5 + idx * (math.pi / 3.0)  # idx=0 at -90 deg = TOP (aligned with bore_y!), idx=3 at +90 deg = BOTTOM (rammer!)
        cx = chamber_orbit * math.cos(ang)
        cy = cyl_y + chamber_orbit * math.sin(ang)

        # Dark recessed front chamber mouth ring
        ch_mouth = s3d.extrude(
            f"rev_chamber_mouth_{idx}",
            s3d.circle(0.0095),
            h=0.004,
            on=s3d.Frame((cx, cy, cyl_z1 - 0.0025)),
        )
        # Rear brass percussion nipple protruding toward the hammer & recoil shield
        nip = s3d.loft(
            f"rev_cyl_nipple_{idx}",
            s3d.at(s3d.circle(0.0072), on=s3d.Frame((cx, cy, cyl_z0 + 0.001))),
            s3d.at(s3d.circle(0.0056), on=s3d.Frame((cx, cy, cyl_z0 - 0.006))),
        )
        # Bright copper percussion cap seated on each of the 6 nipples!
        cap = s3d.loft(
            f"rev_cyl_cap_{idx}",
            s3d.at(s3d.circle(0.0068), on=s3d.Frame((cx, cy, cyl_z0 - 0.004))),
            s3d.at(s3d.circle(0.0064), on=s3d.Frame((cx, cy, cyl_z0 - 0.010))),
        )
        # Raised flute/indexing rib along exterior cylinder wall so 60-deg rotation is super unmistakable!
        rib_r = cyl_radius * 0.99
        rx = rib_r * math.cos(ang + math.pi / 6.0)
        ry = cyl_y + rib_r * math.sin(ang + math.pi / 6.0)
        rib = s3d.extrude(
            f"rev_cyl_rib_{idx}",
            s3d.circle(0.0036),
            h=0.036,
            on=s3d.Frame((rx, ry, cyl_z0 + 0.010)),
        )
        for cname in (ch_mouth.name, nip.name, cap.name, rib.name):
            part_bones[cname] = "bone_cylinder"
        cyl_parts.extend([
            (ch_mouth, "blackened_tin"),
            (nip, "aged_brass"),
            (cap, "aged_copper"),
            (rib, "honed_steel"),
        ])

    # 6. ANIMATED `bone_loading_lever`: Hinged Under-Barrel Loading Lever + Linked Rammer Plunger!
    #    Pivot sits cleanly in the lower barrel lug at (0.0, -0.025, +0.136); swings DOWNWARD (+rx) in `reload_ram`!
    lever_pivot = (0.0, -0.025, +0.136)
    lever_hinge = s3d.extrude(
        "rev_lever_hinge",
        s3d.circle(0.016),
        h=0.017,
        on=s3d.Frame((-0.0085, lever_pivot[1], lever_pivot[2]), normal=(1, 0, 0), up=(0, 0, 1)),
    )
    lever_arm = s3d.loft(
        "rev_lever_arm",
        s3d.at(s3d.rect(0.011, 0.011, r=0.002), on=s3d.Frame((0.0, -0.025, +0.136))),
        s3d.at(s3d.rect(0.009, 0.009, r=0.002), on=s3d.Frame((0.0, -0.033, +0.168))),
        s3d.at(s3d.rect(0.009, 0.009, r=0.002), on=s3d.Frame((0.0, -0.035, +0.258))),
        s3d.at(s3d.rect(0.010, 0.012, r=0.002), on=s3d.Frame((0.0, -0.036, +0.268))),  # latched nose tip!
    )
    # Rammer plunger arm extending back from the hinge toward the bottom cylinder chamber
    rammer_plunger = s3d.extrude(
        "rev_rammer_plunger",
        s3d.circle(0.0095),
        h=0.036,
        on=s3d.Frame((0.0, cyl_y + chamber_orbit, +0.100)),
    )
    for lname in ("rev_lever_hinge", "rev_lever_arm", "rev_rammer_plunger"):
        part_bones[lname] = "bone_loading_lever"

    # 7. ANIMATED `bone_hammer`: Iconic Colt Single-Action Central Spur Hammer (top of frame, strikes top copper cap!)
    hammer_pivot = (0.0, -0.028, +0.026)
    hammer_body = s3d.loft(
        "rev_hammer_body",
        s3d.at(s3d.rect(0.0095, 0.015, r=0.002), on=s3d.Frame((0.0, -0.030, +0.026))),
        s3d.at(s3d.rect(0.0095, 0.015, r=0.002), on=s3d.Frame((0.0, -0.052, +0.020))),
        s3d.at(s3d.rect(0.0100, 0.014, r=0.002), on=s3d.Frame((0.0, -0.068, +0.027))),
        s3d.at(s3d.rect(0.0095, 0.011, r=0.002), on=s3d.Frame((0.0, -0.064, +0.038))),  # flat striking nose over top cap!
    )
    hammer_spur = s3d.loft(
        "rev_hammer_spur",
        s3d.at(s3d.rect(0.0095, 0.010, r=0.0015), on=s3d.Frame((0.0, -0.064, +0.020))),
        s3d.at(s3d.rect(0.0105, 0.008, r=0.0015), on=s3d.Frame((0.0, -0.074, +0.002))),
        s3d.at(s3d.rect(0.0110, 0.006, r=0.0010), on=s3d.Frame((0.0, -0.080, -0.010))),  # flared thumb spur!
    )
    part_bones["rev_hammer_body"] = "bone_hammer"
    part_bones["rev_hammer_spur"] = "bone_hammer"

    # 8. ANIMATED `bone_trigger`: slim curved Colt single-action trigger inside brass guard
    trigger_pivot = (0.0, -0.012, +0.058)
    trigger_blade = s3d.loft(
        "rev_trigger",
        s3d.at(s3d.rect(0.0050, 0.008, r=0.001), on=s3d.Frame((0.0, -0.012, +0.058))),
        s3d.at(s3d.rect(0.0050, 0.007, r=0.001), on=s3d.Frame((0.0, +0.005, +0.056))),
        s3d.at(s3d.rect(0.0045, 0.005, r=0.001), on=s3d.Frame((0.0, +0.016, +0.049))),
    )
    part_bones["rev_trigger"] = "bone_trigger"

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
        (front_bead, "aged_brass"),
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
        part_bones=part_bones,
    )
    return parts, 0.008, rig_spec


def _wrap_static(fn):
    def _inner():
        parts, cr, _spec = fn()
        return parts, cr
    return _inner


RIG_BUILDERS = {
    "percussion_pistol": make_percussion_pistol,
    "flintlock_musket": make_flintlock_musket,
    "double_barrel_fowler": make_double_barrel_fowler,
    "percussion_revolver": make_percussion_revolver,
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
