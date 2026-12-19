#!/usr/bin/env python3
"""Build Wandering Years' Batch 9 Bayonets & Military/Maritime 19th-Century Firearms
using sand3d 1.7.0 in the canonical held frame:
  origin = right hand palm grip on pistol grip / rifle wrist (0, 0, 0) [or socket lug center on socket_bayonet]
  Blender +Z -> glTF +Y = barrel / blade forward (maps to FPS -Z downrange!)
  Blender -Y -> glTF +Z = top of barrel / sights / hammer spur (maps to FPS +Y up!)
  Blender +X -> glTF +X = right side of gun (lockplate, bayonet lug bar, socket offset elbow)

Batch 9 Lineup (2 standalone bayonets + 4 period-distinct rigged firearms):
  1. socket_bayonet.glb    - 1815s-1850s Fluted Triangular Socket Bayonet
                             (hollow slotted tubular socket + locking ring + offset cranked elbow clearing
                              the hollow muzzle bore for ramrod reloading + 43cm fluted three-sided spike!)
  2. sword_bayonet.glb     - 1850s Brass-Hilted Yataghan Sword Bayonet
                             (ribbed antique brass handle with mortise catch, steel S-guard with round hollow
                              muzzle ring aligned to `military_rifle`'s right-side lug bar, 51cm double-curved
                              fullered yataghan blade — usable BOTH fixed on `bone_bayonet` AND standalone in hand!)
  3. rifled_musket.glb     - 1853 Pattern Percussion Rifled Musket
                             (bright Armory-steel round hollow-bore barrel, full dark walnut stock, 3 blackened
                              iron barrel bands + sling swivels, folding multi-leaf ladder rear sight, dolphin
                              percussion hammer + copper cap, iron ramrod, muzzle lug + `bone_bayonet` socket mount!)
  4. military_rifle.glb    - 1841/1855 Military Rifleman's Percussion Rifle
                             (shorter heavy browned round hollow-bore barrel, full walnut stock, 2 wide brass
                              barrel bands, brass patchbox, sling swivels, right-side steel sword-bayonet bar
                              + `bone_bayonet` sword mount, dolphin hammer + copper cap, brass-tipped iron ramrod!)
  5. brass_blunderbuss.glb - 1820s Naval / Coach Brass-Barrelled Flintlock Blunderbuss
                             (flared bell-mouthed hollow cast-brass barrel, full walnut stock, full flintlock
                              gooseneck cock + gunflint + snapping steel frizzen + brass flash pan, under-barrel
                              ramrod, AND animated folding under-barrel spring bayonet with `bayonet_deploy` clip!)
  6. cavalry_carbine.glb   - 1840s Percussion Cavalry Carbine
                             (compact dark walnut half-stock, single wide brass barrel band, left-side forged
                              steel saddle ring & bar, short heavy round hollow-bore barrel, percussion caplock,
                              AND captive hinged under-barrel swivel ramrod swinging out on its muzzle stirrup!)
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
OUT_DIR = REPO_ROOT / "authoring" / "assets" / "held" / "batch9-firearms"
TEX_DIR = OUT_DIR / "textures"
PROOF_DIR = OUT_DIR / "proofs"


def _hollow_tube(
    name: str,
    z0: float,
    z1: float,
    inner_r: float,
    outer_r: float,
    center_xy: Tuple[float, float] = (0.0, 0.0),
    n_seg: int = 16,
) -> bpy.types.Object:
    """Builds a genuine open-ended hollow cylindrical collar/ring (socket bayonet sleeve or sword-bayonet muzzle ring!)."""
    cx, cy = center_xy
    bm = bmesh.new()
    rings: List[List[bmesh.types.BMVert]] = []
    # Outer rear -> outer front -> inner front -> inner rear (closed loop around tube cross-section!)
    spec = [(z0, outer_r), (z1, outer_r), (z1, inner_r), (z0, inner_r)]
    for z, rad in spec:
        ring = []
        for i in range(n_seg):
            a = 2.0 * math.pi * i / n_seg
            ring.append(bm.verts.new(Vector((cx + rad * math.cos(a), cy + rad * math.sin(a), z))))
        rings.append(ring)
    for r_idx in range(4):
        r0 = rings[r_idx]
        r1 = rings[(r_idx + 1) % 4]
        for i in range(n_seg):
            j = (i + 1) % n_seg
            bm.faces.new((r0[i], r0[j], r1[j], r1[i]))
    bmesh.ops.recalc_face_normals(bm, faces=bm.faces[:])
    mesh = bpy.data.meshes.new(name)
    bm.to_mesh(mesh)
    bm.free()
    obj = bpy.data.objects.new(name, mesh)
    bpy.context.collection.objects.link(obj)
    return obj


# ---------------------------------------------------------------------------
# 1. 1815s-1850s Triangular Socket Bayonet (static GLB, attaches to `bone_bayonet` with Identity!)
#    Origin (0, 0, 0) = center of tubular steel socket right at the musket lug lock position.
#    Cranked offset elbow carries the fluted 3-sided steel spike cleanly to (+0.028, +0.012)
#    so the musket's hollow bore (0, 0) stays 100% clear for ramrod reloading!
# ---------------------------------------------------------------------------
def make_socket_bayonet() -> Tuple[List[Tuple[bpy.types.Object, str]], float]:
    s3d.empty_scene()
    s3d.units("m")
    s3d.facets(16)

    # 1. Hollow tubular steel socket sleeve slipping cleanly over r=0.014 round musket barrels
    socket_sleeve = _hollow_tube("sbay_socket_sleeve", z0=-0.044, z1=+0.032, inner_r=0.0145, outer_r=0.0188, n_seg=16)
    # Raised slotted iron locking clasp ring + side clamping stud around socket rear
    lock_ring = _hollow_tube("sbay_lock_ring", z0=-0.032, z1=-0.014, inner_r=0.0178, outer_r=0.0218, n_seg=16)
    lock_bridge = _box_part("sbay_lock_bridge", center=(+0.020, +0.008, -0.023), size=(0.011, 0.014, 0.016))
    rear_collar = _hollow_tube("sbay_rear_collar", z0=-0.046, z1=-0.038, inner_r=0.0145, outer_r=0.0208, n_seg=16)

    # 2. Cranked S-curved forged steel elbow neck offsetting the spike cleanly clear of the bore & ramrod!
    elbow_stations = [
        # (x, y, z, rx, ry)
        (+0.014, +0.006, +0.024, 0.011, 0.012),
        (+0.022, +0.010, +0.040, 0.011, 0.012),
        (+0.028, +0.013, +0.062, 0.012, 0.013),
        (+0.028, +0.013, +0.082, 0.016, 0.016),  # flared blade shoulder!
    ]
    elbow = s3d.loft(
        "sbay_elbow",
        *[s3d.at(s3d.ellipse(rx, ry), on=s3d.Frame((x, y, z))) for x, y, z, rx, ry in elbow_stations],
    )

    # 3. 43cm fluted triangular-section steel spike blade (bold 3-ribbed cross-section!)
    bx, by = +0.028, +0.013
    bm = bmesh.new()
    spike_stations = [
        (+0.078, 0.0145),
        (+0.130, 0.0128),
        (+0.250, 0.0102),
        (+0.380, 0.0072),
        (+0.475, 0.0036),
        (+0.510, 0.0006),
    ]
    rings: List[List[bmesh.types.BMVert]] = []
    # 6-vertex fluted triangle (3 sharp outer ridges alternating with 3 recessed fuller valleys!)
    for z, rad in spike_stations:
        ring = []
        for k in range(6):
            ang = math.radians(k * 60.0 - 90.0)
            r = rad if (k % 2 == 0) else rad * 0.44
            ring.append(bm.verts.new(Vector((bx + r * math.cos(ang), by + r * math.sin(ang), z))))
        rings.append(ring)
    for r_idx in range(len(rings) - 1):
        r0, r1 = rings[r_idx], rings[r_idx + 1]
        for i in range(6):
            j = (i + 1) % 6
            bm.faces.new((r0[i], r0[j], r1[j], r1[i]))
    bm.faces.new(list(reversed(rings[0])))
    bm.faces.new(rings[-1])
    bmesh.ops.recalc_face_normals(bm, faces=bm.faces[:])
    spike_mesh = bpy.data.meshes.new("sbay_triangular_spike")
    bm.to_mesh(spike_mesh)
    bm.free()
    spike_obj = bpy.data.objects.new("sbay_triangular_spike", spike_mesh)
    bpy.context.collection.objects.link(spike_obj)

    parts = [
        (socket_sleeve, "forged_iron"),
        (lock_ring, "forged_iron"),
        (lock_bridge, "honed_steel"),
        (rear_collar, "forged_iron"),
        (elbow, "forged_iron"),
        (spike_obj, "honed_steel"),
    ]
    return parts, 0.008


# ---------------------------------------------------------------------------
# 2. 1850s Brass-Hilted Yataghan Sword Bayonet (static GLB: usable BOTH standalone in hand
#    AND mounted onto `military_rifle`'s right-side `bone_bayonet` bar with Identity!)
#    Origin (0, 0, 0) = ribbed brass grip palm center.
#    Muzzle ring sits at (-0.018, -0.024, +0.066) so attaching origin to `military_rifle`'s
#    right-side lug bar (+0.018, bore_y + 0.024, muzzle_z - 0.092) centers the steel muzzle ring
#    DEAD-CENTER around the round barrel (0, bore_y, muzzle_z - 0.026)!
# ---------------------------------------------------------------------------
def make_sword_bayonet() -> Tuple[List[Tuple[bpy.types.Object, str]], float]:
    s3d.empty_scene()
    s3d.units("m")
    s3d.facets(16)

    # 1. Ribbed cast antique brass grip with bird's-head pommel & recessed press-stud lock catch
    grip_stations = [
        (-0.072, +0.006, 0.023, 0.036, 2.3),  # flared hooked bird's-head pommel
        (-0.056, +0.002, 0.023, 0.030, 2.4),  # pommel neck (press-stud region)
        (-0.028,  0.000, 0.022, 0.028, 2.5),  # mid ribbed grip
        ( 0.000,  0.000, 0.022, 0.028, 2.5),  # palm grip center (origin!)
        (+0.032,  0.000, 0.022, 0.029, 2.5),  # forward grip
        (+0.058,  0.000, 0.024, 0.031, 2.6),  # bolster meeting steel crossguard
    ]
    grip = s3d.loft(
        "ybay_brass_grip",
        *[s3d.at(s3d.superellipse(wx, hy, n=sn), on=s3d.Frame((0.0, y, z))) for z, y, wx, hy, sn in grip_stations],
    )
    # 7 crisp raised brass grip ridges + left-side steel mortise lock bar & press-stud button
    ribs: List[Tuple[bpy.types.Object, str]] = []
    for idx in range(7):
        rz = -0.044 + idx * 0.0145
        rib = s3d.extrude(f"ybay_grip_rib_{idx}", s3d.superellipse(0.0245, 0.0305, n=2.5), h=0.0055, on=s3d.Frame((0.0, 0.0, rz)))
        ribs.append((rib, "aged_brass"))
    lock_stud = s3d.extrude("ybay_lock_stud", s3d.circle(0.0095), h=0.006, on=s3d.Frame((+0.011, -0.004, -0.052), normal=(1, 0, 0), up=(0, 0, 1)))
    mortise_rail = _box_part("ybay_mortise_rail", center=(-0.012, -0.004, -0.008), size=(0.005, 0.011, 0.098))

    # 2. Forged steel crossguard with lower hooked quillon (+Y) and hollow round muzzle ring at (-0.018, -0.024, +0.066)!
    guard_bar = s3d.loft(
        "ybay_guard_bar",
        s3d.at(s3d.rect(0.016, 0.011, r=0.002), on=s3d.Frame((-0.012, -0.016, +0.064))),
        s3d.at(s3d.rect(0.019, 0.011, r=0.002), on=s3d.Frame(( 0.000,  0.000, +0.064))),
        s3d.at(s3d.rect(0.016, 0.010, r=0.002), on=s3d.Frame(( 0.000, +0.026, +0.064))),
        s3d.at(s3d.rect(0.012, 0.009, r=0.002), on=s3d.Frame(( 0.000, +0.046, +0.056))),  # swept quillon hook!
        s3d.at(s3d.circle(0.011),               on=s3d.Frame(( 0.000, +0.050, +0.050))),  # ball finial
    )
    muzzle_ring = _hollow_tube("ybay_muzzle_ring", z0=+0.057, z1=+0.075, inner_r=0.0156, outer_r=0.0212, center_xy=(-0.018, -0.024), n_seg=16)

    # 3. 51cm double-curved Yataghan fullered steel blade (graceful recurve sweeping forward then upswept clip point!)
    #    Cutting edge toward +Y (belly down when fixed under/beside barrel), thick T-spine toward -Y!
    blade_stations = [
        # (z, y_center, half_height, thickness)
        (+0.070,  0.000, 0.0160, 0.0075),  # ricasso
        (+0.155, +0.003, 0.0155, 0.0070),  # initial subtle curve
        (+0.265, +0.012, 0.0162, 0.0066),  # graceful yataghan belly sweep!
        (+0.385, +0.016, 0.0172, 0.0062),  # wide chopping swell near sweet spot
        (+0.485, +0.009, 0.0142, 0.0052),  # sweeping back up into clip point
        (+0.555, -0.001, 0.0075, 0.0036),  # sharp spear-clip taper
        (+0.588, -0.006, 0.0012, 0.0012),  # needle point!
    ]
    bm = bmesh.new()
    b_rings: List[List[bmesh.types.BMVert]] = []
    for z, yc, hh, th in blade_stations:
        # 6-point sword cross-section: flat T-back spine (-Y), fullered flats, razor edge (+Y)
        pts = [
            Vector(( 0.0,      yc - hh,        z)),  # spine center
            Vector((+th * 0.5, yc - hh * 0.80, z)),  # spine shoulder R
            Vector((+th * 0.36, yc + hh * 0.15, z)), # fuller bevel R
            Vector(( 0.0,      yc + hh,        z)),  # sharp cutting edge!
            Vector((-th * 0.36, yc + hh * 0.15, z)), # fuller bevel L
            Vector((-th * 0.5, yc - hh * 0.80, z)),  # spine shoulder L
        ]
        b_rings.append([bm.verts.new(p) for p in pts])
    for r_idx in range(len(b_rings) - 1):
        r0, r1 = b_rings[r_idx], b_rings[r_idx + 1]
        for i in range(6):
            j = (i + 1) % 6
            bm.faces.new((r0[i], r0[j], r1[j], r1[i]))
    bm.faces.new(list(reversed(b_rings[0])))
    bm.faces.new(b_rings[-1])
    bmesh.ops.recalc_face_normals(bm, faces=bm.faces[:])
    bmesh_data = bpy.data.meshes.new("ybay_yataghan_blade")
    bm.to_mesh(bmesh_data)
    bm.free()
    blade_obj = bpy.data.objects.new("ybay_yataghan_blade", bmesh_data)
    bpy.context.collection.objects.link(blade_obj)

    parts = [
        (grip, "aged_brass"),
        *ribs,
        (lock_stud, "honed_steel"),
        (mortise_rail, "forged_iron"),
        (guard_bar, "honed_steel"),
        (muzzle_ring, "honed_steel"),
        (blade_obj, "honed_steel"),
    ]
    return parts, 0.008


# ---------------------------------------------------------------------------
# 3. 1853 Pattern Percussion Rifled Musket (1.20 m overall, wrist grip at 0,0,0)
#    Reference: 12_firearms_military_bayonets.jpg top-left
#      - Full dark walnut military stock with flat brass buttplate & brass nosecap
#      - Bright Armory-steel tapered round hollow-bore barrel + folding multi-leaf ladder rear sight
#      - 3 blackened iron military barrel bands + front & rear sling swivels
#      - Percussion caplock + dolphin hammer + copper cap + trigger + full-length iron ramrod
#      - Muzzle bayonet lug + standardized `bone_bayonet` (`socket`) mount!
# ---------------------------------------------------------------------------
def make_rifled_musket() -> Tuple[List[Tuple[bpy.types.Object, str]], float, frig.FirearmRigSpec]:
    s3d.empty_scene()
    s3d.units("m")
    s3d.facets(14)

    part_bones: Dict[str, str] = {}
    bore_y = -0.044
    ramrod_y = -0.015
    muzzle_z = +0.892

    # 1. Full dark walnut 1853 Enfield-style military stock (-0.298 -> +0.785)
    stock_stations = [
        (-0.298, +0.052, 0.041, 0.114, 2.4),
        (-0.222, +0.040, 0.041, 0.094, 2.4),
        (-0.142, +0.026, 0.039, 0.070, 2.4),
        (-0.070, +0.012, 0.034, 0.046, 2.3),
        ( 0.000,  0.000, 0.031, 0.037, 2.3),  # wrist grip (origin!)
        (+0.048, -0.015, 0.035, 0.042, 2.6),
        (+0.115, -0.023, 0.039, 0.046, 2.8),  # caplock mortise
        (+0.185, -0.025, 0.036, 0.038, 2.6),
        (+0.365, -0.026, 0.033, 0.034, 2.5),  # rear band
        (+0.565, -0.027, 0.031, 0.031, 2.5),  # mid band
        (+0.768, -0.028, 0.029, 0.027, 2.4),  # front band / nosecap seat
    ]
    stock = s3d.loft(
        "rmusket_walnut_stock",
        *[s3d.at(s3d.superellipse(wx, hy, n=sn), on=s3d.Frame((0.0, y, z))) for z, y, wx, hy, sn in stock_stations],
    )
    buttplate = s3d.loft(
        "rmusket_brass_buttplate",
        s3d.at(s3d.superellipse(0.043, 0.116, n=2.5), on=s3d.Frame((0.0, +0.052, -0.294))),
        s3d.at(s3d.superellipse(0.044, 0.118, n=2.5), on=s3d.Frame((0.0, +0.052, -0.305))),
        s3d.at(s3d.superellipse(0.038, 0.112, n=2.4), on=s3d.Frame((0.0, +0.052, -0.310))),
    )
    butt_tang = _box_part("rmusket_butt_tang", center=(0.0, -0.002, -0.274), size=(0.018, 0.006, 0.052), rot_euler=(math.radians(-10), 0, 0))
    nosecap = s3d.loft(
        "rmusket_brass_nosecap",
        s3d.at(s3d.superellipse(0.031, 0.029, n=2.4), on=s3d.Frame((0.0, -0.028, +0.764))),
        s3d.at(s3d.superellipse(0.029, 0.027, n=2.4), on=s3d.Frame((0.0, -0.028, +0.790))),
    )

    # 2. Bright Armory-steel tapered round hollow-bore barrel (+0.076 -> +0.892) — 10.2 cm exposed for socket bayonet!
    barrel_stations = [
        (+0.076, 0.0168, 0, 16),
        (+0.220, 0.0156, 0, 16),
        (+0.540, 0.0144, 0, 16),
        (+0.800, 0.0138, 0, 16),
        (muzzle_z, 0.0138, 0, 16),
    ]
    barrel, bore_liner = _hollow_barrel("rmusket_barrel", barrel_stations, y_center=bore_y, bore_radius=0.0085, bore_depth=0.310)
    breech_tang = s3d.loft(
        "rmusket_breech_tang",
        s3d.at(s3d.rect(0.015, 0.005, r=0.001), on=s3d.Frame((0.0, -0.048, +0.078))),
        s3d.at(s3d.rect(0.013, 0.004, r=0.001), on=s3d.Frame((0.0, -0.035, +0.046))),
        s3d.at(s3d.rect(0.009, 0.003, r=0.001), on=s3d.Frame((0.0, -0.020, +0.017))),
    )
    # Iconic 1853 folding multi-leaf ladder rear sight (+0.235..+0.280)
    ladder_base = _box_part("rmusket_ladder_base", center=(0.0, bore_y - 0.017, +0.256), size=(0.014, 0.007, 0.044))
    ladder_leaf = _box_part("rmusket_ladder_leaf", center=(0.0, bore_y - 0.024, +0.268), size=(0.012, 0.013, 0.007))
    # Front sight block doubling as top socket-bayonet stud (+0.864)
    front_sight = s3d.loft(
        "rmusket_front_sight",
        s3d.at(s3d.rect(0.0075, 0.009, r=0.0008), on=s3d.Frame((0.0, bore_y - 0.014, +0.862))),
        s3d.at(s3d.rect(0.0035, 0.006, r=0.0005), on=s3d.Frame((0.0, bore_y - 0.023, +0.865))),
    )
    bayonet_lug = _box_part("rmusket_bayonet_lug", center=(0.0, bore_y + 0.0145, +0.860), size=(0.006, 0.006, 0.012))

    # 3. Three blackened iron clamping barrel bands + upper sling swivel on front band!
    band_rear = s3d.extrude("rmusket_band_rear", s3d.superellipse(0.036, 0.055, n=2.4), h=0.018, on=s3d.Frame((0.0, -0.034, +0.356)))
    band_mid = s3d.extrude("rmusket_band_mid", s3d.superellipse(0.034, 0.052, n=2.4), h=0.018, on=s3d.Frame((0.0, -0.034, +0.556)))
    band_front = s3d.extrude("rmusket_band_front", s3d.superellipse(0.032, 0.050, n=2.4), h=0.018, on=s3d.Frame((0.0, -0.034, +0.728)))
    sling_lug = _box_part("rmusket_sling_lug", center=(0.0, -0.004, +0.737), size=(0.008, 0.014, 0.011))
    sling_ring = s3d.loft(
        "rmusket_sling_ring",
        s3d.at(s3d.rect(0.006, 0.005, r=0.001), on=s3d.Frame((0.0, +0.003, +0.731))),
        s3d.at(s3d.rect(0.006, 0.005, r=0.001), on=s3d.Frame((0.0, +0.018, +0.733))),
        s3d.at(s3d.rect(0.006, 0.005, r=0.001), on=s3d.Frame((0.0, +0.018, +0.743))),
        s3d.at(s3d.rect(0.006, 0.005, r=0.001), on=s3d.Frame((0.0, +0.003, +0.744))),
    )

    # 4. Brass military trigger guard + rear sling swivel
    guard_frames = [
        (-0.018, +0.013, +0.92, -0.39, 0.013, 0.0050),
        (+0.032, -0.002, +0.92, +0.39, 0.013, 0.0050),
        (+0.050, +0.021, +0.78, +0.62, 0.014, 0.0050),
        (+0.090, +0.030, +1.00,  0.00, 0.014, 0.0050),
        (+0.122, +0.018, +0.76, -0.65, 0.014, 0.0050),
        (+0.138, -0.005, +0.88, -0.47, 0.013, 0.0050),
        (+0.174, -0.007, +1.00,  0.00, 0.012, 0.0050),
    ]
    trigger_guard = s3d.loft(
        "rmusket_trigger_guard",
        *[
            s3d.at(s3d.rect(wx, th, r=0.0012), on=s3d.Frame((0.0, y, z), normal=(0.0, ty, tz), up=(1.0, 0.0, 0.0)))
            for z, y, tz, ty, wx, th in guard_frames
        ],
    )

    # 5. Right-side (+X) Military Percussion Caplock Plate, Snail Bolster, Brass Nipple & Copper Cap
    lock_x = +0.020
    lockplate = s3d.loft(
        "rmusket_lockplate",
        s3d.at(s3d.rect(0.0060, 0.014, r=0.002), on=s3d.Frame((lock_x, -0.024, +0.052))),
        s3d.at(s3d.rect(0.0066, 0.029, r=0.003), on=s3d.Frame((lock_x, -0.024, +0.088))),
        s3d.at(s3d.rect(0.0066, 0.026, r=0.003), on=s3d.Frame((lock_x, -0.025, +0.135))),
        s3d.at(s3d.rect(0.0056, 0.016, r=0.002), on=s3d.Frame((lock_x, -0.026, +0.168))),
    )
    bolster = s3d.extrude("rmusket_bolster", s3d.circle(0.021), h=0.019, on=s3d.Frame((+0.012, bore_y - 0.002, +0.124), normal=(1, 0, 0), up=(0, 0, 1)))
    nipple = s3d.loft(
        "rmusket_nipple",
        s3d.at(s3d.circle(0.0095), on=s3d.Frame((lock_x + 0.007, bore_y - 0.010, +0.124), normal=(0, -0.96, -0.28), up=(1, 0, 0))),
        s3d.at(s3d.circle(0.0070), on=s3d.Frame((lock_x + 0.007, bore_y - 0.021, +0.121), normal=(0, -0.96, -0.28), up=(1, 0, 0))),
    )
    copper_cap = s3d.loft(
        "rmusket_copper_cap",
        s3d.at(s3d.circle(0.0086), on=s3d.Frame((lock_x + 0.007, bore_y - 0.020, +0.121), normal=(0, -0.96, -0.28), up=(1, 0, 0))),
        s3d.at(s3d.circle(0.0080), on=s3d.Frame((lock_x + 0.007, bore_y - 0.027, +0.119), normal=(0, -0.96, -0.28), up=(1, 0, 0))),
    )
    side_washer_1 = s3d.extrude("rmusket_side_washer_1", s3d.circle(0.012), h=0.004, on=s3d.Frame((-0.021, -0.024, +0.088), normal=(1, 0, 0), up=(0, 0, 1)))
    side_washer_2 = s3d.extrude("rmusket_side_washer_2", s3d.circle(0.012), h=0.004, on=s3d.Frame((-0.021, -0.025, +0.145), normal=(1, 0, 0), up=(0, 0, 1)))

    # 6. ANIMATED `bone_hammer`: Heavy Military Dolphin Percussion Hammer
    hammer_pivot = (lock_x + 0.006, -0.025, +0.096)
    hx = lock_x + 0.0085
    hammer_boss = s3d.extrude("rmusket_hammer_boss", s3d.circle(0.019), h=0.009, on=s3d.Frame((lock_x + 0.002, hammer_pivot[1], hammer_pivot[2]), normal=(1, 0, 0), up=(0, 0, 1)))
    hammer_arm = s3d.loft(
        "rmusket_hammer_arm",
        s3d.at(s3d.rect(0.0080, 0.014, r=0.002), on=s3d.Frame((hx, -0.027, +0.096))),
        s3d.at(s3d.rect(0.0080, 0.013, r=0.002), on=s3d.Frame((hx, -0.049, +0.086))),
        s3d.at(s3d.rect(0.0085, 0.013, r=0.002), on=s3d.Frame((hx, -0.072, +0.091))),
        s3d.at(s3d.rect(0.0100, 0.014, r=0.002), on=s3d.Frame((hx, -0.083, +0.109))),
        s3d.at(s3d.rect(0.0125, 0.015, r=0.002), on=s3d.Frame((hx, -0.078, +0.123))),
    )
    hammer_spur = s3d.loft(
        "rmusket_hammer_spur",
        s3d.at(s3d.rect(0.0085, 0.010, r=0.0015), on=s3d.Frame((hx, -0.074, +0.089))),
        s3d.at(s3d.rect(0.0095, 0.008, r=0.0015), on=s3d.Frame((hx, -0.089, +0.070))),
        s3d.at(s3d.rect(0.0105, 0.006, r=0.0010), on=s3d.Frame((hx, -0.094, +0.058))),
    )
    for hn in ("rmusket_hammer_boss", "rmusket_hammer_arm", "rmusket_hammer_spur"):
        part_bones[hn] = "bone_hammer"

    # 7. ANIMATED `bone_trigger` & `bone_ramrod` (slotted-head steel military ramrod!)
    trigger_pivot = (0.0, -0.008, +0.094)
    trigger_blade = s3d.loft(
        "rmusket_trigger",
        s3d.at(s3d.rect(0.0052, 0.008, r=0.001), on=s3d.Frame((0.0, -0.009, +0.094))),
        s3d.at(s3d.rect(0.0052, 0.007, r=0.001), on=s3d.Frame((0.0, +0.009, +0.092))),
        s3d.at(s3d.rect(0.0046, 0.005, r=0.001), on=s3d.Frame((0.0, +0.021, +0.084))),
    )
    part_bones["rmusket_trigger"] = "bone_trigger"

    ramrod_pivot = (0.0, ramrod_y, +0.590)
    ramrod_shaft = s3d.loft(
        "rmusket_ramrod_shaft",
        s3d.at(s3d.circle(0.0074), on=s3d.Frame((0.0, ramrod_y, +0.300))),
        s3d.at(s3d.circle(0.0086), on=s3d.Frame((0.0, ramrod_y, +0.858))),
    )
    ramrod_tip = s3d.loft(
        "rmusket_ramrod_tip",
        s3d.at(s3d.circle(0.0094), on=s3d.Frame((0.0, ramrod_y, +0.856))),
        s3d.at(s3d.circle(0.0138), on=s3d.Frame((0.0, ramrod_y, +0.882))),
        s3d.at(s3d.circle(0.0128), on=s3d.Frame((0.0, ramrod_y, +0.888))),
    )
    part_bones["rmusket_ramrod_shaft"] = "bone_ramrod"
    part_bones["rmusket_ramrod_tip"] = "bone_ramrod"

    parts = [
        (stock, "oiled_hickory"),
        (buttplate, "aged_brass"),
        (butt_tang, "aged_brass"),
        (nosecap, "aged_brass"),
        (barrel, "honed_steel"),
        (bore_liner, "blackened_tin"),
        (breech_tang, "honed_steel"),
        (ladder_base, "forged_iron"),
        (ladder_leaf, "forged_iron"),
        (front_sight, "forged_iron"),
        (bayonet_lug, "forged_iron"),
        (band_rear, "forged_iron"),
        (band_mid, "forged_iron"),
        (band_front, "forged_iron"),
        (sling_lug, "forged_iron"),
        (sling_ring, "forged_iron"),
        (trigger_guard, "aged_brass"),
        (lockplate, "forged_iron"),
        (bolster, "forged_iron"),
        (nipple, "aged_brass"),
        (copper_cap, "aged_copper"),
        (side_washer_1, "aged_brass"),
        (side_washer_2, "aged_brass"),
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
        ramrod_draw_dz=0.615,
        ramrod_ram_depth=0.295,
        hammer_half_cock_deg=-22.0,
        hammer_full_cock_deg=-52.0,
        hammer_strike_deg=+10.0,
        bayonet_mount_pivot=(0.0, bore_y, +0.858),
        part_bones=part_bones,
    )
    return parts, 0.008, rig_spec


# ---------------------------------------------------------------------------
# 4. 1841/1855 Military Rifleman's Percussion Rifle (1.06 m overall, wrist grip at 0,0,0)
#    Reference: 12_firearms_military_bayonets.jpg top-center
#      - Full dark walnut stock with 2 wide brass barrel bands, large brass patchbox & brass buttplate
#      - Shorter heavy browned round hollow-bore barrel with RIGHT-SIDE STEEL SWORD-BAYONET BAR!
#      - `bone_bayonet` positioned at (+0.018, bore_y + 0.024, muzzle_z - 0.092) so `sword_bayonet.glb`
#        snaps onto the side bar AND seats its steel muzzle ring dead-center over the round barrel!
# ---------------------------------------------------------------------------
def make_military_rifle() -> Tuple[List[Tuple[bpy.types.Object, str]], float, frig.FirearmRigSpec]:
    s3d.empty_scene()
    s3d.units("m")
    s3d.facets(14)

    part_bones: Dict[str, str] = {}
    bore_y = -0.044
    ramrod_y = -0.015
    muzzle_z = +0.768

    # 1. Full dark walnut Mississippi/Jaeger military rifle stock (-0.288 -> +0.662)
    stock_stations = [
        (-0.288, +0.052, 0.041, 0.114, 2.4),
        (-0.215, +0.040, 0.041, 0.094, 2.4),
        (-0.138, +0.026, 0.039, 0.070, 2.4),
        (-0.070, +0.012, 0.034, 0.046, 2.3),
        ( 0.000,  0.000, 0.031, 0.037, 2.3),  # wrist grip (origin!)
        (+0.046, -0.015, 0.035, 0.042, 2.6),
        (+0.112, -0.023, 0.039, 0.046, 2.8),
        (+0.180, -0.025, 0.036, 0.038, 2.6),
        (+0.390, -0.026, 0.033, 0.033, 2.5),  # rear brass band
        (+0.652, -0.027, 0.031, 0.029, 2.4),  # wide double-strap brass front band
    ]
    stock = s3d.loft(
        "mrifle_walnut_stock",
        *[s3d.at(s3d.superellipse(wx, hy, n=sn), on=s3d.Frame((0.0, y, z))) for z, y, wx, hy, sn in stock_stations],
    )
    buttplate = s3d.loft(
        "mrifle_brass_buttplate",
        s3d.at(s3d.superellipse(0.043, 0.116, n=2.5), on=s3d.Frame((0.0, +0.052, -0.284))),
        s3d.at(s3d.superellipse(0.044, 0.118, n=2.5), on=s3d.Frame((0.0, +0.052, -0.295))),
        s3d.at(s3d.superellipse(0.038, 0.112, n=2.4), on=s3d.Frame((0.0, +0.052, -0.300))),
    )
    # Iconic large brass Model 1841 Mississippi Rifle patchbox on right buttstock cheek!
    patchbox = s3d.loft(
        "mrifle_brass_patchbox",
        s3d.at(s3d.rect(0.0045, 0.038, r=0.004), on=s3d.Frame((+0.0215, +0.045, -0.258))),
        s3d.at(s3d.rect(0.0045, 0.042, r=0.004), on=s3d.Frame((+0.0215, +0.040, -0.206))),
        s3d.at(s3d.rect(0.0045, 0.024, r=0.003), on=s3d.Frame((+0.0205, +0.034, -0.158))),
    )

    # 2. Shorter heavy browned round hollow-bore barrel (+0.076 -> +0.768) + RIGHT-SIDE SWORD BAYONET BAR!
    barrel_stations = [
        (+0.076, 0.0172, 0, 16),
        (+0.360, 0.0156, 0, 16),
        (+0.660, 0.0148, 0, 16),
        (muzzle_z, 0.0148, 0, 16),
    ]
    barrel, bore_liner = _hollow_barrel("mrifle_barrel", barrel_stations, y_center=bore_y, bore_radius=0.0080, bore_depth=0.275)
    breech_tang = s3d.loft(
        "mrifle_breech_tang",
        s3d.at(s3d.rect(0.015, 0.005, r=0.001), on=s3d.Frame((0.0, -0.048, +0.078))),
        s3d.at(s3d.rect(0.013, 0.004, r=0.001), on=s3d.Frame((0.0, -0.035, +0.046))),
        s3d.at(s3d.rect(0.009, 0.003, r=0.001), on=s3d.Frame((0.0, -0.020, +0.017))),
    )
    rear_sight = _box_part("mrifle_rear_sight", center=(0.0, bore_y - 0.018, +0.238), size=(0.012, 0.008, 0.020))
    front_sight = s3d.loft(
        "mrifle_front_sight",
        s3d.at(s3d.rect(0.0038, 0.007, r=0.0005), on=s3d.Frame((0.0, bore_y - 0.014, +0.746))),
        s3d.at(s3d.rect(0.0024, 0.005, r=0.0004), on=s3d.Frame((0.0, bore_y - 0.022, +0.750))),
    )
    # Iconic brazed RIGHT-SIDE (+X) steel sword-bayonet lug bar & T-guide rail!
    sword_lug_bar = _box_part("mrifle_sword_lug_bar", center=(+0.017, bore_y + 0.012, +0.688), size=(0.009, 0.011, 0.078))
    sword_lug_key = _box_part("mrifle_sword_lug_key", center=(+0.021, bore_y + 0.014, +0.674), size=(0.006, 0.007, 0.028))

    # 3. Two wide antique brass military rifle barrel bands (rear band + double-strap front band + sling swivel!)
    band_rear = s3d.extrude("mrifle_band_rear", s3d.superellipse(0.037, 0.056, n=2.4), h=0.026, on=s3d.Frame((0.0, -0.034, +0.380)))
    band_front_r = s3d.extrude("mrifle_band_front_r", s3d.superellipse(0.035, 0.053, n=2.4), h=0.022, on=s3d.Frame((0.0, -0.034, +0.598)))
    band_front_b = s3d.extrude("mrifle_band_front_b", s3d.superellipse(0.033, 0.032, n=2.4), h=0.048, on=s3d.Frame((0.0, -0.026, +0.608)))
    band_front_f = s3d.extrude("mrifle_band_front_f", s3d.superellipse(0.034, 0.052, n=2.4), h=0.020, on=s3d.Frame((0.0, -0.034, +0.644)))
    sling_lug = _box_part("mrifle_sling_lug", center=(0.0, -0.003, +0.610), size=(0.008, 0.015, 0.012))
    sling_ring = s3d.loft(
        "mrifle_sling_ring",
        s3d.at(s3d.rect(0.006, 0.005, r=0.001), on=s3d.Frame((0.0, +0.004, +0.604))),
        s3d.at(s3d.rect(0.006, 0.005, r=0.001), on=s3d.Frame((0.0, +0.018, +0.606))),
        s3d.at(s3d.rect(0.006, 0.005, r=0.001), on=s3d.Frame((0.0, +0.018, +0.616))),
        s3d.at(s3d.rect(0.006, 0.005, r=0.001), on=s3d.Frame((0.0, +0.004, +0.617))),
    )

    # 4. Brass trigger guard & percussion caplock
    guard_frames = [
        (-0.018, +0.013, +0.92, -0.39, 0.013, 0.0050),
        (+0.032, -0.002, +0.92, +0.39, 0.013, 0.0050),
        (+0.050, +0.021, +0.78, +0.62, 0.014, 0.0050),
        (+0.090, +0.030, +1.00,  0.00, 0.014, 0.0050),
        (+0.122, +0.018, +0.76, -0.65, 0.014, 0.0050),
        (+0.138, -0.005, +0.88, -0.47, 0.013, 0.0050),
        (+0.174, -0.007, +1.00,  0.00, 0.012, 0.0050),
    ]
    trigger_guard = s3d.loft(
        "mrifle_trigger_guard",
        *[
            s3d.at(s3d.rect(wx, th, r=0.0012), on=s3d.Frame((0.0, y, z), normal=(0.0, ty, tz), up=(1.0, 0.0, 0.0)))
            for z, y, tz, ty, wx, th in guard_frames
        ],
    )

    lock_x = +0.020
    lockplate = s3d.loft(
        "mrifle_lockplate",
        s3d.at(s3d.rect(0.0060, 0.014, r=0.002), on=s3d.Frame((lock_x, -0.024, +0.052))),
        s3d.at(s3d.rect(0.0066, 0.029, r=0.003), on=s3d.Frame((lock_x, -0.024, +0.088))),
        s3d.at(s3d.rect(0.0066, 0.026, r=0.003), on=s3d.Frame((lock_x, -0.025, +0.135))),
        s3d.at(s3d.rect(0.0056, 0.016, r=0.002), on=s3d.Frame((lock_x, -0.026, +0.168))),
    )
    bolster = s3d.extrude("mrifle_bolster", s3d.circle(0.021), h=0.019, on=s3d.Frame((+0.012, bore_y - 0.002, +0.124), normal=(1, 0, 0), up=(0, 0, 1)))
    nipple = s3d.loft(
        "mrifle_nipple",
        s3d.at(s3d.circle(0.0095), on=s3d.Frame((lock_x + 0.007, bore_y - 0.010, +0.124), normal=(0, -0.96, -0.28), up=(1, 0, 0))),
        s3d.at(s3d.circle(0.0070), on=s3d.Frame((lock_x + 0.007, bore_y - 0.021, +0.121), normal=(0, -0.96, -0.28), up=(1, 0, 0))),
    )
    copper_cap = s3d.loft(
        "mrifle_copper_cap",
        s3d.at(s3d.circle(0.0086), on=s3d.Frame((lock_x + 0.007, bore_y - 0.020, +0.121), normal=(0, -0.96, -0.28), up=(1, 0, 0))),
        s3d.at(s3d.circle(0.0080), on=s3d.Frame((lock_x + 0.007, bore_y - 0.027, +0.119), normal=(0, -0.96, -0.28), up=(1, 0, 0))),
    )
    sideplate = _box_part("mrifle_sideplate", center=(-0.020, -0.024, +0.112), size=(0.0045, 0.016, 0.072))

    # 5. ANIMATED `bone_hammer`, `bone_trigger`, `bone_ramrod` (brass-tipped iron rod!)
    hammer_pivot = (lock_x + 0.006, -0.025, +0.096)
    hx = lock_x + 0.0085
    hammer_boss = s3d.extrude("mrifle_hammer_boss", s3d.circle(0.019), h=0.009, on=s3d.Frame((lock_x + 0.002, hammer_pivot[1], hammer_pivot[2]), normal=(1, 0, 0), up=(0, 0, 1)))
    hammer_arm = s3d.loft(
        "mrifle_hammer_arm",
        s3d.at(s3d.rect(0.0080, 0.014, r=0.002), on=s3d.Frame((hx, -0.027, +0.096))),
        s3d.at(s3d.rect(0.0080, 0.013, r=0.002), on=s3d.Frame((hx, -0.049, +0.086))),
        s3d.at(s3d.rect(0.0085, 0.013, r=0.002), on=s3d.Frame((hx, -0.072, +0.091))),
        s3d.at(s3d.rect(0.0100, 0.014, r=0.002), on=s3d.Frame((hx, -0.083, +0.109))),
        s3d.at(s3d.rect(0.0125, 0.015, r=0.002), on=s3d.Frame((hx, -0.078, +0.123))),
    )
    hammer_spur = s3d.loft(
        "mrifle_hammer_spur",
        s3d.at(s3d.rect(0.0085, 0.010, r=0.0015), on=s3d.Frame((hx, -0.074, +0.089))),
        s3d.at(s3d.rect(0.0095, 0.008, r=0.0015), on=s3d.Frame((hx, -0.089, +0.070))),
        s3d.at(s3d.rect(0.0105, 0.006, r=0.0010), on=s3d.Frame((hx, -0.094, +0.058))),
    )
    for hn in ("mrifle_hammer_boss", "mrifle_hammer_arm", "mrifle_hammer_spur"):
        part_bones[hn] = "bone_hammer"

    trigger_pivot = (0.0, -0.008, +0.094)
    trigger_blade = s3d.loft(
        "mrifle_trigger",
        s3d.at(s3d.rect(0.0052, 0.008, r=0.001), on=s3d.Frame((0.0, -0.009, +0.094))),
        s3d.at(s3d.rect(0.0052, 0.007, r=0.001), on=s3d.Frame((0.0, +0.009, +0.092))),
        s3d.at(s3d.rect(0.0046, 0.005, r=0.001), on=s3d.Frame((0.0, +0.021, +0.084))),
    )
    part_bones["mrifle_trigger"] = "bone_trigger"

    ramrod_pivot = (0.0, ramrod_y, +0.520)
    ramrod_shaft = s3d.loft(
        "mrifle_ramrod_shaft",
        s3d.at(s3d.circle(0.0074), on=s3d.Frame((0.0, ramrod_y, +0.265))),
        s3d.at(s3d.circle(0.0086), on=s3d.Frame((0.0, ramrod_y, +0.736))),
    )
    ramrod_tip = s3d.loft(
        "mrifle_ramrod_tip",
        s3d.at(s3d.circle(0.0095), on=s3d.Frame((0.0, ramrod_y, +0.734))),
        s3d.at(s3d.circle(0.0135), on=s3d.Frame((0.0, ramrod_y, +0.758))),
        s3d.at(s3d.circle(0.0124), on=s3d.Frame((0.0, ramrod_y, +0.764))),
    )
    part_bones["mrifle_ramrod_shaft"] = "bone_ramrod"
    part_bones["mrifle_ramrod_tip"] = "bone_ramrod"

    parts = [
        (stock, "oiled_hickory"),
        (buttplate, "aged_brass"),
        (patchbox, "aged_brass"),
        (barrel, "forged_iron"),
        (bore_liner, "blackened_tin"),
        (breech_tang, "forged_iron"),
        (rear_sight, "forged_iron"),
        (front_sight, "aged_brass"),
        (sword_lug_bar, "forged_iron"),
        (sword_lug_key, "honed_steel"),
        (band_rear, "aged_brass"),
        (band_front_r, "aged_brass"),
        (band_front_b, "aged_brass"),
        (band_front_f, "aged_brass"),
        (sling_lug, "aged_brass"),
        (sling_ring, "forged_iron"),
        (trigger_guard, "aged_brass"),
        (lockplate, "forged_iron"),
        (bolster, "forged_iron"),
        (nipple, "aged_brass"),
        (copper_cap, "aged_copper"),
        (sideplate, "aged_brass"),
        (hammer_boss, "forged_iron"),
        (hammer_arm, "forged_iron"),
        (hammer_spur, "forged_iron"),
        (trigger_blade, "forged_iron"),
        (ramrod_shaft, "honed_steel"),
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
        ramrod_draw_dz=0.525,
        ramrod_ram_depth=0.260,
        hammer_half_cock_deg=-22.0,
        hammer_full_cock_deg=-52.0,
        hammer_strike_deg=+10.0,
        # Exact right-side sword bayonet lug mount: puts sword_bayonet muzzle ring dead-center over barrel!
        bayonet_mount_pivot=(+0.018, bore_y + 0.024, muzzle_z - 0.092),
        part_bones=part_bones,
    )
    return parts, 0.008, rig_spec


# ---------------------------------------------------------------------------
# 5. 1820s Naval / Coach Brass-Barrelled Flintlock Blunderbuss (0.74 m overall)
#    Reference: 12_firearms_military_bayonets.jpg bottom-left
#      - Iconic FLARED BELL-MOUTHED HOLLOW CAST-BRASS BARREL (thick molded trumpet lip + wide dark hollow bore!)
#      - Full dark walnut stock, brass buttplate & trigger guard, full right flintlock (gooseneck cock + flint + frizzen + pan)
#      - Under-barrel wooden ramrod (`bone_ramrod`)
#      - ANIMATED under-barrel folding steel SPRING BAYONET (`bone_spring_bayonet`, snaps forward in `bayonet_deploy`!)
# ---------------------------------------------------------------------------
def make_brass_blunderbuss() -> Tuple[List[Tuple[bpy.types.Object, str]], float, frig.FirearmRigSpec]:
    s3d.empty_scene()
    s3d.units("m")
    s3d.facets(16)

    part_bones: Dict[str, str] = {}
    bore_y = -0.044
    ramrod_y = -0.012
    muzzle_z = +0.468

    # 1. Compact sturdy walnut naval/coach blunderbuss stock (-0.265 -> +0.398)
    stock_stations = [
        (-0.265, +0.056, 0.044, 0.116, 2.4),
        (-0.195, +0.044, 0.043, 0.094, 2.4),
        (-0.125, +0.028, 0.040, 0.068, 2.4),
        (-0.064, +0.013, 0.035, 0.046, 2.3),
        ( 0.000,  0.000, 0.032, 0.038, 2.3),  # wrist grip (origin!)
        (+0.045, -0.015, 0.036, 0.044, 2.6),
        (+0.112, -0.023, 0.042, 0.048, 2.8),  # chunky blunderbuss lock mortise
        (+0.185, -0.024, 0.040, 0.040, 2.6),
        (+0.305, -0.024, 0.038, 0.034, 2.5),
        (+0.395, -0.024, 0.036, 0.030, 2.4),  # forend tip before flared bell mouth
    ]
    stock = s3d.loft(
        "blund_walnut_stock",
        *[s3d.at(s3d.superellipse(wx, hy, n=sn), on=s3d.Frame((0.0, y, z))) for z, y, wx, hy, sn in stock_stations],
    )
    buttplate = s3d.loft(
        "blund_brass_buttplate",
        s3d.at(s3d.superellipse(0.046, 0.118, n=2.5), on=s3d.Frame((0.0, +0.056, -0.261))),
        s3d.at(s3d.superellipse(0.047, 0.120, n=2.5), on=s3d.Frame((0.0, +0.056, -0.272))),
        s3d.at(s3d.superellipse(0.040, 0.112, n=2.4), on=s3d.Frame((0.0, +0.056, -0.277))),
    )
    butt_tang = _box_part("blund_butt_tang", center=(0.0, +0.002, -0.244), size=(0.018, 0.006, 0.046), rot_euler=(math.radians(-10), 0, 0))

    # 2. Iconic FLARED BELL-MOUTHED HOLLOW CAST-BRASS BARREL (+0.068 -> +0.468)!
    #    Octagonal breech -> raised wedding rings -> waist -> dramatic trumpet bell flare with huge dark hollow mouth!
    barrel_stations = [
        (+0.068, 0.0210, 1, 16),  # stout octagonal brass breech
        (+0.165, 0.0195, 1, 16),  # octagonal section end
        (+0.172, 0.0205, 0, 16),  # turned wedding ring
        (+0.180, 0.0176, 0, 16),  # round waist
        (+0.290, 0.0172, 0, 16),  # mid barrel
        (+0.375, 0.0205, 0, 16),  # flare begins
        (+0.432, 0.0285, 0, 16),  # dramatic bell curve
        (+0.458, 0.0355, 0, 16),  # molded brass trumpet lip
        (muzzle_z, 0.0365, 0, 16),  # huge 73mm bell mouth!
    ]
    # Bell-mouthed hollow bore: inner bore sits cleanly inside the flared trumpet mouth so zero liner pokes through the brass waist!
    barrel, bore_liner = _hollow_barrel("blund_brass_barrel", barrel_stations, y_center=bore_y, bore_radius=0.0210, bore_depth=0.050)
    waist_bore = s3d.loft(
        "blund_waist_bore",
        s3d.at(s3d.circle(0.020), on=s3d.Frame((0.0, bore_y, +0.295))),
        s3d.at(s3d.circle(0.036), on=s3d.Frame((0.0, bore_y, +0.422))),
    )
    breech_tang = s3d.loft(
        "blund_breech_tang",
        s3d.at(s3d.rect(0.016, 0.006, r=0.001), on=s3d.Frame((0.0, -0.050, +0.072))),
        s3d.at(s3d.rect(0.014, 0.005, r=0.001), on=s3d.Frame((0.0, -0.036, +0.042))),
        s3d.at(s3d.rect(0.010, 0.003, r=0.001), on=s3d.Frame((0.0, -0.020, +0.014))),
    )
    pipe_entry = s3d.extrude("blund_pipe_entry", s3d.circle(0.015), h=0.024, on=s3d.Frame((0.0, ramrod_y, +0.195)))
    pipe_front = s3d.extrude("blund_pipe_front", s3d.circle(0.014), h=0.022, on=s3d.Frame((0.0, ramrod_y, +0.345)))

    # 3. Brass trigger guard + full right flintlock (gooseneck cock + gunflint + snapping steel frizzen + brass pan + V-spring)
    guard_frames = [
        (-0.018, +0.014, +0.92, -0.39, 0.014, 0.0052),
        (+0.032, -0.002, +0.92, +0.39, 0.014, 0.0052),
        (+0.050, +0.022, +0.78, +0.62, 0.015, 0.0052),
        (+0.090, +0.031, +1.00,  0.00, 0.015, 0.0052),
        (+0.122, +0.019, +0.76, -0.65, 0.015, 0.0052),
        (+0.138, -0.005, +0.88, -0.47, 0.014, 0.0052),
        (+0.172, -0.007, +1.00,  0.00, 0.013, 0.0052),
    ]
    trigger_guard = s3d.loft(
        "blund_trigger_guard",
        *[
            s3d.at(s3d.rect(wx, th, r=0.0012), on=s3d.Frame((0.0, y, z), normal=(0.0, ty, tz), up=(1.0, 0.0, 0.0)))
            for z, y, tz, ty, wx, th in guard_frames
        ],
    )

    lock_x = +0.0215
    lockplate = s3d.loft(
        "blund_lockplate",
        s3d.at(s3d.rect(0.0062, 0.014, r=0.002), on=s3d.Frame((lock_x, -0.024, +0.050))),
        s3d.at(s3d.rect(0.0068, 0.030, r=0.003), on=s3d.Frame((lock_x, -0.024, +0.084))),
        s3d.at(s3d.rect(0.0068, 0.030, r=0.003), on=s3d.Frame((lock_x, -0.025, +0.136))),
        s3d.at(s3d.rect(0.0058, 0.018, r=0.002), on=s3d.Frame((lock_x, -0.026, +0.166))),
    )
    flash_pan = _box_part("blund_flash_pan", center=(lock_x + 0.0085, -0.043, +0.130), size=(0.018, 0.011, 0.022))
    frizzen_spring = s3d.loft(
        "blund_frizzen_spring",
        s3d.at(s3d.rect(0.0058, 0.0046, r=0.001), on=s3d.Frame((lock_x + 0.0048, -0.032, +0.144))),
        s3d.at(s3d.rect(0.0058, 0.0046, r=0.001), on=s3d.Frame((lock_x + 0.0048, -0.023, +0.165))),
        s3d.at(s3d.rect(0.0058, 0.0046, r=0.001), on=s3d.Frame((lock_x + 0.0048, -0.018, +0.146))),
    )
    sideplate = s3d.loft(
        "blund_brass_sideplate",
        s3d.at(s3d.rect(0.0048, 0.014, r=0.002), on=s3d.Frame((-0.0215, -0.024, +0.072))),
        s3d.at(s3d.rect(0.0048, 0.018, r=0.002), on=s3d.Frame((-0.0215, -0.024, +0.110))),
        s3d.at(s3d.rect(0.0048, 0.015, r=0.002), on=s3d.Frame((-0.0215, -0.025, +0.146))),
    )

    cock_pivot = (lock_x + 0.006, -0.025, +0.098)
    cock_x = lock_x + 0.0088
    cock_boss = s3d.extrude("blund_cock_boss", s3d.circle(0.019), h=0.009, on=s3d.Frame((lock_x + 0.002, cock_pivot[1], cock_pivot[2]), normal=(1, 0, 0), up=(0, 0, 1)))
    cock_neck = s3d.loft(
        "blund_cock_neck",
        s3d.at(s3d.rect(0.0078, 0.014, r=0.002), on=s3d.Frame((cock_x, -0.027, +0.098))),
        s3d.at(s3d.rect(0.0078, 0.013, r=0.002), on=s3d.Frame((cock_x, -0.050, +0.088))),
        s3d.at(s3d.rect(0.0078, 0.012, r=0.002), on=s3d.Frame((cock_x, -0.067, +0.097))),
        s3d.at(s3d.rect(0.0088, 0.014, r=0.002), on=s3d.Frame((cock_x, -0.082, +0.107))),
    )
    cock_jaw_lower = _box_part("blund_cock_jaw_l", center=(cock_x + 0.001, -0.071, +0.113), size=(0.014, 0.006, 0.024), rot_euler=(math.radians(16), 0, 0))
    cock_jaw_upper = _box_part("blund_cock_jaw_u", center=(cock_x + 0.001, -0.084, +0.110), size=(0.014, 0.006, 0.020), rot_euler=(math.radians(16), 0, 0))
    cock_jaw_screw = s3d.loft(
        "blund_cock_screw",
        s3d.at(s3d.circle(0.0070), on=s3d.Frame((cock_x + 0.001, -0.086, +0.106), normal=(0, -1, 0), up=(1, 0, 0))),
        s3d.at(s3d.circle(0.0135), on=s3d.Frame((cock_x + 0.001, -0.096, +0.103), normal=(0, -1, 0), up=(1, 0, 0))),
        s3d.at(s3d.circle(0.0090), on=s3d.Frame((cock_x + 0.001, -0.102, +0.102), normal=(0, -1, 0), up=(1, 0, 0))),
    )
    gunflint = s3d.loft(
        "blund_gunflint",
        s3d.at(s3d.rect(0.014, 0.0080, r=0.001), on=s3d.Frame((cock_x + 0.001, -0.077, +0.109))),
        s3d.at(s3d.rect(0.014, 0.0058, r=0.0008), on=s3d.Frame((cock_x + 0.001, -0.074, +0.126))),
        s3d.at(s3d.rect(0.013, 0.0024, r=0.0004), on=s3d.Frame((cock_x + 0.001, -0.071, +0.136))),
    )
    for cname in ("blund_cock_boss", "blund_cock_neck", "blund_cock_jaw_l", "blund_cock_jaw_u", "blund_cock_screw", "blund_gunflint"):
        part_bones[cname] = "bone_hammer"

    frizzen_pivot = (lock_x + 0.0075, -0.036, +0.145)
    frizzen_pan_cover = _box_part("blund_frizzen_cover", center=(lock_x + 0.0095, -0.049, +0.132), size=(0.017, 0.0058, 0.025))
    frizzen_steel = s3d.loft(
        "blund_frizzen_steel",
        s3d.at(s3d.rect(0.016, 0.0058, r=0.001), on=s3d.Frame((lock_x + 0.0095, -0.049, +0.143))),
        s3d.at(s3d.rect(0.016, 0.0058, r=0.001), on=s3d.Frame((lock_x + 0.0095, -0.071, +0.147))),
        s3d.at(s3d.rect(0.015, 0.0048, r=0.001), on=s3d.Frame((lock_x + 0.0095, -0.092, +0.154))),
    )
    part_bones["blund_frizzen_cover"] = "bone_frizzen"
    part_bones["blund_frizzen_steel"] = "bone_frizzen"

    trigger_pivot = (0.0, -0.008, +0.094)
    trigger_blade = s3d.loft(
        "blund_trigger",
        s3d.at(s3d.rect(0.0052, 0.008, r=0.001), on=s3d.Frame((0.0, -0.009, +0.094))),
        s3d.at(s3d.rect(0.0052, 0.007, r=0.001), on=s3d.Frame((0.0, +0.009, +0.092))),
        s3d.at(s3d.rect(0.0046, 0.005, r=0.001), on=s3d.Frame((0.0, +0.021, +0.084))),
    )
    part_bones["blund_trigger"] = "bone_trigger"

    # 4. ANIMATED `bone_ramrod`: stout hickory blunderbuss ramrod + brass tip
    ramrod_pivot = (0.0, ramrod_y, +0.295)
    ramrod_shaft = s3d.loft(
        "blund_ramrod_shaft",
        s3d.at(s3d.circle(0.0082), on=s3d.Frame((0.0, ramrod_y, +0.155))),
        s3d.at(s3d.circle(0.0095), on=s3d.Frame((0.0, ramrod_y, +0.388))),
    )
    ramrod_tip = s3d.loft(
        "blund_ramrod_tip",
        s3d.at(s3d.circle(0.0102), on=s3d.Frame((0.0, ramrod_y, +0.385))),
        s3d.at(s3d.circle(0.0142), on=s3d.Frame((0.0, ramrod_y, +0.405))),
    )
    part_bones["blund_ramrod_shaft"] = "bone_ramrod"
    part_bones["blund_ramrod_tip"] = "bone_ramrod"

    # 5. ANIMATED `bone_spring_bayonet`: Folded under-barrel Naval Spring Bayonet (snaps forward -176 deg in `bayonet_deploy`!)
    #    Hinge yoke sits under the brass barrel belly just behind the bell flare (+0.415, y = +0.006); folded blade tucks neatly
    #    backward under the forend (+0.415 -> +0.195), and snaps forward to +0.640 when deployed!
    sb_pivot = (0.0, +0.008, +0.415)
    sb_hinge_bracket = _box_part("blund_sb_bracket", center=(0.0, -0.006, +0.415), size=(0.016, 0.028, 0.022))
    sb_hinge_pin = s3d.extrude("blund_sb_hinge", s3d.circle(0.016), h=0.018, on=s3d.Frame((-0.009, sb_pivot[1], sb_pivot[2]), normal=(1, 0, 0), up=(0, 0, 1)))
    sb_blade = s3d.loft(
        "blund_sb_blade",
        s3d.at(s3d.rect(0.011, 0.012, r=0.002), on=s3d.Frame((0.0, +0.008, +0.415))),
        s3d.at(s3d.rect(0.009, 0.015, r=0.001), on=s3d.Frame((0.0, +0.014, +0.378))),
        s3d.at(s3d.rect(0.006, 0.016, r=0.001), on=s3d.Frame((0.0, +0.014, +0.295))),
        s3d.at(s3d.rect(0.004, 0.010, r=0.0006), on=s3d.Frame((0.0, +0.012, +0.228))),
        s3d.at(s3d.rect(0.0015, 0.0025, r=0.0003), on=s3d.Frame((0.0, +0.010, +0.188))),  # sharp dagger tip!
    )
    part_bones["blund_sb_hinge"] = "bone_spring_bayonet"
    part_bones["blund_sb_blade"] = "bone_spring_bayonet"

    parts = [
        (stock, "oiled_hickory"),
        (buttplate, "aged_brass"),
        (butt_tang, "aged_brass"),
        (barrel, "aged_brass"),
        (bore_liner, "blackened_tin"),
        (waist_bore, "blackened_tin"),
        (breech_tang, "aged_brass"),
        (pipe_entry, "aged_brass"),
        (pipe_front, "aged_brass"),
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
        (ramrod_shaft, "end_grain_wood"),
        (ramrod_tip, "aged_brass"),
        (sb_hinge_bracket, "forged_iron"),
        (sb_hinge_pin, "honed_steel"),
        (sb_blade, "honed_steel"),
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
        ramrod_draw_dz=0.310,
        ramrod_ram_depth=0.175,
        hammer_half_cock_deg=-24.0,
        hammer_full_cock_deg=-54.0,
        hammer_strike_deg=+14.0,
        frizzen_open_deg=+72.0,
        spring_bayonet_pivot=sb_pivot,
        spring_bayonet_deploy_deg=-176.0,
        part_bones=part_bones,
    )
    return parts, 0.008, rig_spec


# ---------------------------------------------------------------------------
# 6. 1840s Percussion Cavalry Carbine (0.86 m overall, wrist grip at 0,0,0)
#    Reference: 12_firearms_military_bayonets.jpg top-right
#      - Compact sturdy dark walnut half-stock with brass buttplate & single wide brass barrel band
#      - Signature LEFT-SIDE (-X) forged-steel SADDLE RING BAR & hanging SADDLE RING!
#      - Short heavy round hollow-bore iron barrel + flip carbine rear sight + brass front sight
#      - Percussion caplock + dolphin hammer + copper cap + trigger
#      - Iconic CAPTIVE HINGED SWIVEL RAMROD (`captive_swivel_ramrod=True`): hinged on a forged steel
#        stirrup link right under the muzzle so cavalrymen never drop it from horseback!
# ---------------------------------------------------------------------------
def make_cavalry_carbine() -> Tuple[List[Tuple[bpy.types.Object, str]], float, frig.FirearmRigSpec]:
    s3d.empty_scene()
    s3d.units("m")
    s3d.facets(14)

    part_bones: Dict[str, str] = {}
    bore_y = -0.044
    ramrod_y = -0.015
    muzzle_z = +0.585

    # 1. Compact sturdy dark-walnut cavalry carbine half-stock (-0.272 -> +0.398)
    stock_stations = [
        (-0.272, +0.052, 0.041, 0.112, 2.4),
        (-0.205, +0.040, 0.041, 0.092, 2.4),
        (-0.132, +0.026, 0.039, 0.068, 2.4),
        (-0.068, +0.012, 0.034, 0.045, 2.3),
        ( 0.000,  0.000, 0.031, 0.037, 2.3),  # wrist grip (origin!)
        (+0.045, -0.015, 0.035, 0.042, 2.6),
        (+0.112, -0.023, 0.039, 0.046, 2.8),
        (+0.185, -0.025, 0.036, 0.038, 2.6),
        (+0.310, -0.026, 0.033, 0.032, 2.5),
        (+0.396, -0.026, 0.031, 0.028, 2.4),  # half-stock forend tip
    ]
    stock = s3d.loft(
        "carb_walnut_stock",
        *[s3d.at(s3d.superellipse(wx, hy, n=sn), on=s3d.Frame((0.0, y, z))) for z, y, wx, hy, sn in stock_stations],
    )
    buttplate = s3d.loft(
        "carb_brass_buttplate",
        s3d.at(s3d.superellipse(0.043, 0.114, n=2.5), on=s3d.Frame((0.0, +0.052, -0.268))),
        s3d.at(s3d.superellipse(0.044, 0.116, n=2.5), on=s3d.Frame((0.0, +0.052, -0.279))),
        s3d.at(s3d.superellipse(0.038, 0.108, n=2.4), on=s3d.Frame((0.0, +0.052, -0.284))),
    )
    butt_tang = _box_part("carb_butt_tang", center=(0.0, -0.001, -0.252), size=(0.018, 0.006, 0.046), rot_euler=(math.radians(-10), 0, 0))
    # Single wide antique brass carbine barrel band securing the half-stock!
    band_main = s3d.extrude("carb_band_main", s3d.superellipse(0.037, 0.056, n=2.4), h=0.028, on=s3d.Frame((0.0, -0.034, +0.342)))

    # 2. Short heavy round hollow-bore cavalry carbine barrel (+0.072 -> +0.585) + flip carbine sight
    barrel_stations = [
        (+0.072, 0.0176, 0, 16),
        (+0.280, 0.0160, 0, 16),
        (+0.480, 0.0150, 0, 16),
        (muzzle_z, 0.0152, 0, 16),  # chunky heavy cavalry muzzle!
    ]
    barrel, bore_liner = _hollow_barrel("carb_barrel", barrel_stations, y_center=bore_y, bore_radius=0.0086, bore_depth=0.250)
    breech_tang = s3d.loft(
        "carb_breech_tang",
        s3d.at(s3d.rect(0.015, 0.005, r=0.001), on=s3d.Frame((0.0, -0.048, +0.075))),
        s3d.at(s3d.rect(0.013, 0.004, r=0.001), on=s3d.Frame((0.0, -0.035, +0.044))),
        s3d.at(s3d.rect(0.009, 0.003, r=0.001), on=s3d.Frame((0.0, -0.020, +0.016))),
    )
    rear_sight = _box_part("carb_rear_sight", center=(0.0, bore_y - 0.019, +0.232), size=(0.012, 0.011, 0.022))
    front_sight = s3d.loft(
        "carb_front_sight",
        s3d.at(s3d.rect(0.0040, 0.007, r=0.0005), on=s3d.Frame((0.0, bore_y - 0.014, +0.562))),
        s3d.at(s3d.rect(0.0026, 0.005, r=0.0004), on=s3d.Frame((0.0, bore_y - 0.022, +0.566))),
    )
    # Fixed under-barrel swivel stud block near muzzle (+0.558) anchoring the captive ramrod stirrup!
    swivel_stud = _box_part("carb_swivel_stud", center=(0.0, bore_y + 0.020, +0.558), size=(0.012, 0.018, 0.018))

    # 3. Signature LEFT-SIDE (-X) Forged-Steel SADDLE RING & BAR (iconic cavalry carbine detail!)
    saddle_bar_post_r = _box_part("carb_saddle_post_r", center=(-0.023, +0.008, -0.042), size=(0.016, 0.009, 0.012))
    saddle_bar_post_f = _box_part("carb_saddle_post_f", center=(-0.024, -0.024, +0.128), size=(0.016, 0.009, 0.012))
    saddle_bar_rail = s3d.loft(
        "carb_saddle_rail",
        s3d.at(s3d.circle(0.0072), on=s3d.Frame((-0.030, +0.008, -0.042))),
        s3d.at(s3d.circle(0.0072), on=s3d.Frame((-0.031, -0.024, +0.128))),
    )
    # Hanging circular forged steel saddle ring dangling freely from the rear half of the bar!
    ring_segs = 14
    ring_R = 0.022
    ring_r = 0.0042
    ring_cx, ring_cy, ring_cz = -0.032, +0.024, -0.014
    bm_ring = bmesh.new()
    torus_rings: List[List[bmesh.types.BMVert]] = []
    for i in range(ring_segs):
        th = 2.0 * math.pi * i / ring_segs
        # Ring lies in YZ plane (slightly angled outward -X) hanging beneath saddle bar!
        cy_i = ring_cy + ring_R * math.sin(th)
        cz_i = ring_cz + ring_R * math.cos(th)
        ny_i, nz_i = math.sin(th), math.cos(th)
        loop = []
        for j in range(8):
            ph = 2.0 * math.pi * j / 8
            px = ring_cx + ring_r * math.cos(ph)
            py = cy_i + ring_r * math.sin(ph) * ny_i
            pz = cz_i + ring_r * math.sin(ph) * nz_i
            loop.append(bm_ring.verts.new(Vector((px, py, pz))))
        torus_rings.append(loop)
    for i in range(ring_segs):
        r0 = torus_rings[i]
        r1 = torus_rings[(i + 1) % ring_segs]
        for j in range(8):
            k = (j + 1) % 8
            bm_ring.faces.new((r0[j], r0[k], r1[k], r1[j]))
    bmesh.ops.recalc_face_normals(bm_ring, faces=bm_ring.faces[:])
    ring_mesh = bpy.data.meshes.new("carb_saddle_ring")
    bm_ring.to_mesh(ring_mesh)
    bm_ring.free()
    saddle_ring = bpy.data.objects.new("carb_saddle_ring", ring_mesh)
    bpy.context.collection.objects.link(saddle_ring)

    # 4. Brass trigger guard & right-side percussion caplock
    guard_frames = [
        (-0.018, +0.013, +0.92, -0.39, 0.013, 0.0050),
        (+0.032, -0.002, +0.92, +0.39, 0.013, 0.0050),
        (+0.050, +0.021, +0.78, +0.62, 0.014, 0.0050),
        (+0.090, +0.030, +1.00,  0.00, 0.014, 0.0050),
        (+0.122, +0.018, +0.76, -0.65, 0.014, 0.0050),
        (+0.138, -0.005, +0.88, -0.47, 0.013, 0.0050),
        (+0.174, -0.007, +1.00,  0.00, 0.012, 0.0050),
    ]
    trigger_guard = s3d.loft(
        "carb_trigger_guard",
        *[
            s3d.at(s3d.rect(wx, th, r=0.0012), on=s3d.Frame((0.0, y, z), normal=(0.0, ty, tz), up=(1.0, 0.0, 0.0)))
            for z, y, tz, ty, wx, th in guard_frames
        ],
    )

    lock_x = +0.020
    lockplate = s3d.loft(
        "carb_lockplate",
        s3d.at(s3d.rect(0.0060, 0.014, r=0.002), on=s3d.Frame((lock_x, -0.024, +0.052))),
        s3d.at(s3d.rect(0.0066, 0.029, r=0.003), on=s3d.Frame((lock_x, -0.024, +0.088))),
        s3d.at(s3d.rect(0.0066, 0.026, r=0.003), on=s3d.Frame((lock_x, -0.025, +0.135))),
        s3d.at(s3d.rect(0.0056, 0.016, r=0.002), on=s3d.Frame((lock_x, -0.026, +0.166))),
    )
    bolster = s3d.extrude("carb_bolster", s3d.circle(0.021), h=0.019, on=s3d.Frame((+0.012, bore_y - 0.002, +0.122), normal=(1, 0, 0), up=(0, 0, 1)))
    nipple = s3d.loft(
        "carb_nipple",
        s3d.at(s3d.circle(0.0095), on=s3d.Frame((lock_x + 0.007, bore_y - 0.010, +0.122), normal=(0, -0.96, -0.28), up=(1, 0, 0))),
        s3d.at(s3d.circle(0.0070), on=s3d.Frame((lock_x + 0.007, bore_y - 0.021, +0.119), normal=(0, -0.96, -0.28), up=(1, 0, 0))),
    )
    copper_cap = s3d.loft(
        "carb_copper_cap",
        s3d.at(s3d.circle(0.0086), on=s3d.Frame((lock_x + 0.007, bore_y - 0.020, +0.119), normal=(0, -0.96, -0.28), up=(1, 0, 0))),
        s3d.at(s3d.circle(0.0080), on=s3d.Frame((lock_x + 0.007, bore_y - 0.027, +0.117), normal=(0, -0.96, -0.28), up=(1, 0, 0))),
    )

    # 5. ANIMATED `bone_hammer` & `bone_trigger`
    hammer_pivot = (lock_x + 0.006, -0.025, +0.094)
    hx = lock_x + 0.0085
    hammer_boss = s3d.extrude("carb_hammer_boss", s3d.circle(0.019), h=0.009, on=s3d.Frame((lock_x + 0.002, hammer_pivot[1], hammer_pivot[2]), normal=(1, 0, 0), up=(0, 0, 1)))
    hammer_arm = s3d.loft(
        "carb_hammer_arm",
        s3d.at(s3d.rect(0.0080, 0.014, r=0.002), on=s3d.Frame((hx, -0.027, +0.094))),
        s3d.at(s3d.rect(0.0080, 0.013, r=0.002), on=s3d.Frame((hx, -0.049, +0.084))),
        s3d.at(s3d.rect(0.0085, 0.013, r=0.002), on=s3d.Frame((hx, -0.072, +0.089))),
        s3d.at(s3d.rect(0.0100, 0.014, r=0.002), on=s3d.Frame((hx, -0.083, +0.107))),
        s3d.at(s3d.rect(0.0125, 0.015, r=0.002), on=s3d.Frame((hx, -0.078, +0.121))),
    )
    hammer_spur = s3d.loft(
        "carb_hammer_spur",
        s3d.at(s3d.rect(0.0085, 0.010, r=0.0015), on=s3d.Frame((hx, -0.074, +0.087))),
        s3d.at(s3d.rect(0.0095, 0.008, r=0.0015), on=s3d.Frame((hx, -0.089, +0.068))),
        s3d.at(s3d.rect(0.0105, 0.006, r=0.0010), on=s3d.Frame((hx, -0.094, +0.056))),
    )
    for hn in ("carb_hammer_boss", "carb_hammer_arm", "carb_hammer_spur"):
        part_bones[hn] = "bone_hammer"

    trigger_pivot = (0.0, -0.008, +0.094)
    trigger_blade = s3d.loft(
        "carb_trigger",
        s3d.at(s3d.rect(0.0052, 0.008, r=0.001), on=s3d.Frame((0.0, -0.009, +0.094))),
        s3d.at(s3d.rect(0.0052, 0.007, r=0.001), on=s3d.Frame((0.0, +0.009, +0.092))),
        s3d.at(s3d.rect(0.0046, 0.005, r=0.001), on=s3d.Frame((0.0, +0.021, +0.084))),
    )
    part_bones["carb_trigger"] = "bone_trigger"

    # 6. ANIMATED `bone_ramrod`: CAPTIVE HINGED SWIVEL RAMROD + MUZZLE STIRRUP LINK!
    #    Pivot sits right at the muzzle swivel yoke `(0.0, ramrod_y, +0.558)` so in `reload_ram` the rod
    #    swings downward/forward 180 deg around its captive stirrup and plunges straight into the hollow bore!
    ramrod_pivot = (0.0, ramrod_y, +0.558)
    swivel_yoke = s3d.loft(
        "carb_swivel_yoke",
        s3d.at(s3d.rect(0.015, 0.010, r=0.002), on=s3d.Frame((0.0, ramrod_y - 0.006, +0.558))),
        s3d.at(s3d.rect(0.016, 0.012, r=0.002), on=s3d.Frame((0.0, ramrod_y + 0.002, +0.576))),
    )
    ramrod_shaft = s3d.loft(
        "carb_ramrod_shaft",
        s3d.at(s3d.circle(0.0080), on=s3d.Frame((0.0, ramrod_y, +0.275))),
        s3d.at(s3d.circle(0.0086), on=s3d.Frame((0.0, ramrod_y, +0.562))),
    )
    ramrod_head = s3d.loft(
        "carb_ramrod_head",
        s3d.at(s3d.circle(0.0100), on=s3d.Frame((0.0, ramrod_y, +0.556))),
        s3d.at(s3d.circle(0.0138), on=s3d.Frame((0.0, ramrod_y, +0.578))),
        s3d.at(s3d.circle(0.0124), on=s3d.Frame((0.0, ramrod_y, +0.584))),
    )
    for rname in ("carb_swivel_yoke", "carb_ramrod_shaft", "carb_ramrod_head"):
        part_bones[rname] = "bone_ramrod"

    parts = [
        (stock, "oiled_hickory"),
        (buttplate, "aged_brass"),
        (butt_tang, "aged_brass"),
        (band_main, "aged_brass"),
        (barrel, "forged_iron"),
        (bore_liner, "blackened_tin"),
        (breech_tang, "forged_iron"),
        (rear_sight, "forged_iron"),
        (front_sight, "aged_brass"),
        (swivel_stud, "forged_iron"),
        (saddle_bar_post_r, "forged_iron"),
        (saddle_bar_post_f, "forged_iron"),
        (saddle_bar_rail, "honed_steel"),
        (saddle_ring, "honed_steel"),
        (trigger_guard, "aged_brass"),
        (lockplate, "forged_iron"),
        (bolster, "forged_iron"),
        (nipple, "aged_brass"),
        (copper_cap, "aged_copper"),
        (hammer_boss, "forged_iron"),
        (hammer_arm, "forged_iron"),
        (hammer_spur, "forged_iron"),
        (trigger_blade, "forged_iron"),
        (swivel_yoke, "honed_steel"),
        (ramrod_shaft, "honed_steel"),
        (ramrod_head, "honed_steel"),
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
        ramrod_draw_dz=0.0,
        ramrod_ram_depth=0.220,
        hammer_half_cock_deg=-22.0,
        hammer_full_cock_deg=-52.0,
        hammer_strike_deg=+10.0,
        captive_swivel_ramrod=True,
        part_bones=part_bones,
    )
    return parts, 0.008, rig_spec


def _wrap_static(fn):
    def _inner():
        parts, cr, _spec = fn()
        return parts, cr
    return _inner


RIG_BUILDERS = {
    "rifled_musket": make_rifled_musket,
    "military_rifle": make_military_rifle,
    "brass_blunderbuss": make_brass_blunderbuss,
    "cavalry_carbine": make_cavalry_carbine,
}

STATIC_BUILDERS = {
    "socket_bayonet": make_socket_bayonet,
    "sword_bayonet": make_sword_bayonet,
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
