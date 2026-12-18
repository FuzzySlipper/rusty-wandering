#!/usr/bin/env python3
"""Build Wandering Years' 4-piece starter held weapon & expedition tool vertical slice
using sand3d 1.7.0 + Vagrant-256 painterly-pixel materials & contact-AO seam shading.

Produces 4 glTF 2.0 GLBs (canonical held frame: origin = palm grip center,
+Y = business end, +Z = cutting edge / lens forward, +X = right):
  1. cavalry_sabre_1840.glb  - Pattern 1840 curved light cavalry sabre
  2. camp_hatchet.glb        - Hudson Bay frontier camp hatchet
  3. miners_pickaxe.glb      - Prospector's double-ended miner's pickaxe
  4. bullseye_lantern.glb    - 1840s brass & blackened-tin bullseye expedition lantern

Run via:
  PYTHONPATH=/home/agent/.local/lib/sand3d-py313 \\
    blender --background --python-use-system-env --python authoring/tools/held/build_starter_held.py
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

import weapon_materials as wm  # noqa: E402


REPO_ROOT = THIS_DIR.parents[2]
OUT_DIR = REPO_ROOT / "authoring" / "assets" / "held" / "starter-slice"
TEX_DIR = OUT_DIR / "textures"
PROOF_DIR = OUT_DIR / "proofs"


def _reset_scene() -> Dict[str, bpy.types.Material]:
    s3d.empty_scene()
    s3d.units("m")
    s3d.facets(12)
    return wm.ensure_material_library(TEX_DIR)


def _finalize_and_export(
    name: str,
    parts: List[Tuple[bpy.types.Object, str]],
    mats: Dict[str, bpy.types.Material],
    contact_radius: float = 0.014,
) -> None:
    # Ensure world matrices are fresh after sand3d operations
    bpy.context.view_layer.update()
    for obj, mat_name in parts:
        wm.apply_box_uvs_and_material(obj, mat_name, mats)
        wm.set_flat_or_auto_shading(obj, angle_deg=38.0)

    wm.bake_contact_ao_vertex_colors(parts, contact_radius=contact_radius, min_shade=0.45)

    out_glb = OUT_DIR / f"{name}.glb"
    verts, tris = wm.export_assembled_glb(name, parts, out_glb)
    size_kb = out_glb.stat().st_size / 1024.0
    print(f"[BUILT] {name}.glb -> {verts} verts, {tris} tris, {size_kb:.1f} KB")

    proof_png = PROOF_DIR / f"{name}_proof.png"
    wm.render_turntable_proof(parts, proof_png, title=name)
    print(f"[PROOF] {proof_png}")


# ---------------------------------------------------------------------------
# 1. Hudson Bay Frontier Camp Hatchet (0.42 m overall, palm grip at z = 0)
# ---------------------------------------------------------------------------
def build_camp_hatchet() -> None:
    mats = _reset_scene()
    s3d.facets(14)

    # S-curved oiled hickory haft (z = -0.105 fawn's-foot pommel -> z = +0.295 eye top)
    # In Blender Z-up: -Y is cutting edge forward, +Y is poll back.
    haft_stations = [
        # (z, width_x, depth_y, y_center)
        (-0.105, 0.025, 0.042, +0.016),  # flared fawn's-foot pommel toe
        (-0.080, 0.023, 0.036, +0.010),  # pommel throat
        (-0.035, 0.022, 0.031, +0.002),  # lower palm
        ( 0.000, 0.023, 0.032,  0.000),  # palm grip center (ergonomic 23x32 mm oval)
        (+0.065, 0.021, 0.030, -0.006),  # gentle forward belly curve
        (+0.145, 0.019, 0.029, -0.009),  # slim neck
        (+0.215, 0.021, 0.033, -0.004),  # swell below head shoulder
        (+0.250, 0.023, 0.039,  0.000),  # eye seat
        (+0.296, 0.022, 0.041,  0.000),  # top of iron eye
    ]
    haft_secs = [
        s3d.at(s3d.ellipse(wx, dy), on=s3d.Frame((0.0, yc, z)))
        for z, wx, dy, yc in haft_stations
    ]
    haft = s3d.loft("hatchet_haft", *haft_secs)

    # Proud wooden eye tongue protruding out the top of the forged iron eye + driven iron wedge!
    eye_tongue = s3d.extrude(
        "hatchet_eye_tongue",
        s3d.ellipse(0.021, 0.040),
        h=0.014,
        taper=0.04,
        on=s3d.Frame((0.0, 0.0, 0.295)),
    )
    iron_wedge = s3d.extrude(
        "hatchet_iron_wedge",
        s3d.rect(0.0045, 0.030, r=0.001),
        h=0.017,
        on=s3d.Frame((0.0, 0.0, 0.294)),
    )

    # Bearded forged-iron head body (distinct eye wrap, chunky rear poll, tapering forward cheeks)
    # Lofted along -Y (poll at y = +0.038 -> eye y = 0 -> thin cheek shoulder at y = -0.092)
    # Cross-section lies in X-Z plane (normal=(0, -1, 0), up=(0, 0, 1))
    head_stations = [
        # (y_pos, thickness_x, height_z, z_center)
        (+0.038, 0.029, 0.048, 0.273),  # flat forged hammer poll face
        (+0.026, 0.032, 0.052, 0.273),  # poll cheek shoulder
        ( 0.000, 0.034, 0.055, 0.272),  # eye wrap (thickest around haft!)
        (-0.026, 0.028, 0.058, 0.268),  # eye front pinch + slight Hudson Bay beard drop
        (-0.056, 0.017, 0.072, 0.258),  # flared bearded cheek
        (-0.088, 0.009, 0.088, 0.252),  # transition line into honed bevel
    ]
    head_secs = [
        s3d.at(s3d.superellipse(tx, hz, n=3.2), on=s3d.Frame((0.0, yp, zc), normal=(0, -1, 0), up=(0, 0, 1)))
        for yp, tx, hz, zc in head_stations
    ]
    head_body = s3d.loft("hatchet_head_forged", *head_secs)
    # Subtle hammered-iron organic irregularity on forged cheeks
    s3d.displace(head_body, amount=0.0012, size=0.018, noise="perlin", octaves=2, seed=41)

    # Distinct forged-iron eye lugs (bottom beard ears hugging the wood shoulder — classic Hudson Bay look!)
    eye_collar = s3d.extrude(
        "hatchet_eye_collar",
        s3d.ellipse(0.032, 0.048),
        h=0.018,
        on=s3d.Frame((0.0, 0.0, 0.238)),
    )

    # Distinct ground/honed steel cutting bevel strip (flush transition out of forged cheeks -> crisp curved bit!)
    bevel_stations = [
        (-0.085, 0.0086, 0.086, 0.252),
        (-0.102, 0.0046, 0.092, 0.250),
        (-0.115, 0.0010, 0.094, 0.250),  # crisp honed edge
    ]
    bevel_secs = [
        s3d.at(s3d.ellipse(tx, hz), on=s3d.Frame((0.0, yp, zc), normal=(0, -1, 0), up=(0, 0, 1)))
        for yp, tx, hz, zc in bevel_stations
    ]
    cutting_bevel = s3d.loft("hatchet_honed_edge", *bevel_secs)

    parts = [
        (haft, "oiled_hickory"),
        (eye_tongue, "end_grain_wood"),
        (iron_wedge, "forged_iron"),
        (head_body, "forged_iron"),
        (eye_collar, "forged_iron"),
        (cutting_bevel, "honed_steel"),
    ]
    _finalize_and_export("camp_hatchet", parts, mats, contact_radius=0.014)


# ---------------------------------------------------------------------------
# 2. Prospector's Miner's Pickaxe (0.74 m haft, 0.46 m forged head span)
# ---------------------------------------------------------------------------
def build_miners_pickaxe() -> None:
    mats = _reset_scene()
    s3d.facets(12)

    # Stout oiled ash haft (palm grip at z = 0, heavy flared head eye at z = +0.52)
    haft_stations = [
        (-0.160, 0.028, 0.038, +0.006),  # rear grip butt swell
        (-0.125, 0.025, 0.034, +0.003),
        ( 0.000, 0.026, 0.035,  0.000),  # palm grip center (26x35 mm)
        (+0.180, 0.026, 0.036, -0.003),  # mid-shaft
        (+0.360, 0.028, 0.040, -0.002),  # upper shaft
        (+0.465, 0.032, 0.047,  0.000),  # tapered swell locking into pick eye
        (+0.558, 0.034, 0.052,  0.000),  # top of iron eye
    ]
    haft_secs = [
        s3d.at(s3d.ellipse(wx, dy), on=s3d.Frame((0.0, yc, z)))
        for z, wx, dy, yc in haft_stations
    ]
    haft = s3d.loft("pickaxe_haft", *haft_secs)

    # Proud cut ash wood top + iron head wedge
    eye_top = s3d.extrude(
        "pickaxe_eye_top",
        s3d.ellipse(0.032, 0.050),
        h=0.018,
        taper=0.05,
        on=s3d.Frame((0.0, 0.0, 0.556)),
    )
    wedge = s3d.extrude(
        "pickaxe_wedge",
        s3d.rect(0.006, 0.038, r=0.001),
        h=0.022,
        on=s3d.Frame((0.0, 0.0, 0.555)),
    )

    # Chunky forged-iron socket eye collar wrapping the haft (z = +0.470..+0.558)
    eye_stations = [
        (+0.468, 0.042, 0.062),
        (+0.482, 0.048, 0.072),
        (+0.520, 0.050, 0.076),
        (+0.556, 0.047, 0.070),
    ]
    eye_secs = [
        s3d.at(s3d.superellipse(wx, dy, n=2.8), on=s3d.Frame((0.0, 0.0, z)))
        for z, wx, dy in eye_stations
    ]
    eye_socket = s3d.loft("pickaxe_eye_socket", *eye_secs)
    s3d.displace(eye_socket, amount=0.0014, size=0.022, noise="perlin", octaves=2, seed=51)

    # Reinforcing lower iron collar ring / langet lip where wood enters iron
    eye_lip = s3d.extrude(
        "pickaxe_eye_lip",
        s3d.ellipse(0.044, 0.064),
        h=0.012,
        on=s3d.Frame((0.0, 0.0, 0.462)),
    )

    # Forward curved forged rock spike (-Y direction, arching gently down to z = +0.465)
    spike_stations = [
        # (y_pos, w_x, h_z, z_center)
        (-0.032, 0.034, 0.044, 0.518),
        (-0.085, 0.026, 0.034, 0.514),
        (-0.145, 0.020, 0.024, 0.502),
        (-0.205, 0.014, 0.016, 0.482),
    ]
    spike_secs = [
        s3d.at(s3d.rect(wx, hz, chamfer=wx * 0.22), on=s3d.Frame((0.0, yp, zc), normal=(0, -1, 0), up=(0, 0, 1)))
        for yp, wx, hz, zc in spike_stations
    ]
    spike_arm = s3d.loft("pickaxe_spike_forged", *spike_secs)
    s3d.displace(spike_arm, amount=0.0010, size=0.020, noise="perlin", octaves=2, seed=52)

    # Distinct honed steel ground spike point (-Y tip)
    spike_tip_secs = [
        s3d.at(s3d.rect(0.014, 0.016, chamfer=0.003), on=s3d.Frame((0.0, -0.200, 0.484), normal=(0, -1, 0), up=(0, 0, 1))),
        s3d.at(s3d.rect(0.008, 0.009, chamfer=0.002), on=s3d.Frame((0.0, -0.232, 0.470), normal=(0, -1, 0), up=(0, 0, 1))),
        s3d.at(s3d.rect(0.002, 0.0025), on=s3d.Frame((0.0, -0.258, 0.456), normal=(0, -1, 0), up=(0, 0, 1))),
    ]
    spike_tip = s3d.loft("pickaxe_spike_tip", *spike_tip_secs)

    # Rear forged flat chisel/mattock arm (+Y direction, widening horizontally in X while flattening in Z)
    chisel_stations = [
        (+0.032, 0.034, 0.044, 0.518),
        (+0.082, 0.032, 0.030, 0.514),
        (+0.138, 0.036, 0.019, 0.503),
        (+0.185, 0.040, 0.012, 0.488),
    ]
    chisel_secs = [
        s3d.at(s3d.rect(wx, hz, chamfer=min(wx, hz) * 0.2), on=s3d.Frame((0.0, yp, zc), normal=(0, 1, 0), up=(0, 0, 1)))
        for yp, wx, hz, zc in chisel_stations
    ]
    chisel_arm = s3d.loft("pickaxe_chisel_forged", *chisel_secs)
    s3d.displace(chisel_arm, amount=0.0010, size=0.020, noise="perlin", octaves=2, seed=53)

    # Distinct honed steel flat chisel edge (+Y tip, seated flush inside forged arm)
    chisel_tip_secs = [
        s3d.at(s3d.rect(0.039, 0.0115, chamfer=0.002), on=s3d.Frame((0.0, +0.180, 0.489), normal=(0, 1, 0), up=(0, 0, 1))),
        s3d.at(s3d.rect(0.042, 0.0060, chamfer=0.001), on=s3d.Frame((0.0, +0.204, 0.480), normal=(0, 1, 0), up=(0, 0, 1))),
        s3d.at(s3d.rect(0.043, 0.0015), on=s3d.Frame((0.0, +0.220, 0.472), normal=(0, 1, 0), up=(0, 0, 1))),
    ]
    chisel_tip = s3d.loft("pickaxe_chisel_edge", *chisel_tip_secs)

    parts = [
        (haft, "oiled_hickory"),
        (eye_top, "end_grain_wood"),
        (wedge, "forged_iron"),
        (eye_socket, "forged_iron"),
        (eye_lip, "forged_iron"),
        (spike_arm, "forged_iron"),
        (spike_tip, "honed_steel"),
        (chisel_arm, "forged_iron"),
        (chisel_tip, "honed_steel"),
    ]
    _finalize_and_export("miners_pickaxe", parts, mats, contact_radius=0.016)


# ---------------------------------------------------------------------------
# 3. 1840s Light Cavalry Sabre (0.93 m overall, 0.78 m curved blade)
# ---------------------------------------------------------------------------
def build_cavalry_sabre() -> None:
    mats = _reset_scene()
    s3d.facets(12)

    # 1. Cord-ribbed black leather grip (palm center at z = 0, slight forward ergonomics)
    grip_stations = [
        (-0.064, 0.022, 0.029, +0.004),
        (-0.040, 0.023, 0.031, +0.001),
        ( 0.000, 0.024, 0.032,  0.000),  # ergonomic palm center
        (+0.036, 0.023, 0.030, +0.001),
        (+0.058, 0.022, 0.028, +0.002),
    ]
    grip_secs = [
        s3d.at(s3d.ellipse(wx, dy), on=s3d.Frame((0.0, yc, z)))
        for z, wx, dy, yc in grip_stations
    ]
    grip = s3d.loft("sabre_grip_leather", *grip_secs)

    # Raised leather/wire grip ribs so the grip reads crisply in first-person close-up!
    grip_ribs: List[Tuple[bpy.types.Object, str]] = []
    for i, rz in enumerate([-0.048, -0.032, -0.016, 0.000, +0.016, +0.032, +0.046]):
        rib = s3d.extrude(
            f"sabre_grip_rib_{i}",
            s3d.ellipse(0.0255, 0.0335),
            h=0.0045,
            on=s3d.Frame((0.0, 0.001, rz - 0.0022)),
        )
        grip_ribs.append((rib, "ribbed_leather"))

    # 2. Brass ferrule collar + pommel cap + backstrap + peen button
    ferrule = s3d.extrude(
        "sabre_ferrule",
        s3d.ellipse(0.026, 0.034),
        h=0.014,
        on=s3d.Frame((0.0, 0.001, 0.055)),
    )
    pommel_cap = s3d.loft(
        "sabre_pommel_cap",
        s3d.at(s3d.ellipse(0.025, 0.033), on=s3d.Frame((0.0, 0.005, -0.060))),
        s3d.at(s3d.ellipse(0.028, 0.038), on=s3d.Frame((0.0, 0.008, -0.074))),
        s3d.at(s3d.ellipse(0.020, 0.026), on=s3d.Frame((0.0, 0.009, -0.088))),
    )
    pommel_peen = s3d.extrude(
        "sabre_tang_peen",
        s3d.circle(0.009),
        h=0.007,
        taper=0.25,
        on=s3d.Frame((0.0, 0.009, -0.092)),
    )
    backstrap = s3d.loft(
        "sabre_backstrap",
        s3d.at(s3d.rect(0.015, 0.008, r=0.002), on=s3d.Frame((0.0, +0.018, -0.066))),
        s3d.at(s3d.rect(0.014, 0.007, r=0.002), on=s3d.Frame((0.0, +0.017,  0.000))),
        s3d.at(s3d.rect(0.015, 0.008, r=0.002), on=s3d.Frame((0.0, +0.016, +0.062))),
    )

    # 3. Brass guard plate + curled rear quillon + sweeping 3-bar brass knuckle-bow!
    guard_plate = s3d.extrude(
        "sabre_guard_plate",
        s3d.ellipse(0.056, 0.118),
        h=0.007,
        on=s3d.Frame((0.0, -0.010, 0.067)),
    )
    # Curled rear quillon droplet (+Y)
    quillon = s3d.wire(
        "sabre_quillon",
        [(0.0, +0.044, 0.070), (0.0, +0.064, 0.068), (0.0, +0.070, 0.055), (0.0, +0.062, 0.048)],
        d=0.0085,
        fillet=0.006,
    )
    # Primary sweeping knuckle-bow protecting the fingers (-Y side, joining guard to pommel!)
    main_bow = s3d.wire(
        "sabre_knuckle_bow",
        [
            (0.0, -0.062,  0.070),
            (0.0, -0.074,  0.036),
            (0.0, -0.070, -0.018),
            (0.0, -0.048, -0.062),
            (0.0, -0.010, -0.076),
        ],
        d=0.0085,
        fillet=0.016,
    )
    # Two outer curved side-bars (+X side) for unmistakable 1840s 3-bar cavalry sabre silhouette!
    side_bar_1 = s3d.wire(
        "sabre_guard_bar_1",
        [
            (+0.022, -0.044,  0.070),
            (+0.040, -0.048,  0.025),
            (+0.036, -0.044, -0.024),
            (+0.012, -0.036, -0.058),
            ( 0.000, -0.024, -0.072),
        ],
        d=0.0062,
        fillet=0.014,
    )
    side_bar_2 = s3d.wire(
        "sabre_guard_bar_2",
        [
            (+0.026, -0.014,  0.070),
            (+0.044, -0.018,  0.026),
            (+0.038, -0.022, -0.022),
            (+0.016, -0.028, -0.056),
            ( 0.000, -0.024, -0.072),
        ],
        d=0.0058,
        fillet=0.014,
    )

    # Leather blade-seat washer sitting flush on the brass guard plate
    blade_washer = s3d.extrude(
        "sabre_blade_washer",
        s3d.ellipse(0.016, 0.040),
        h=0.004,
        on=s3d.Frame((0.0, -0.002, 0.074)),
    )

    # 4. Curved 1840s Sabre Blade split into distinct forged spine/ricasso vs bright honed edge!
    # Curvature bends gently back toward +Y as z rises from +0.076 to +0.855 (max curve ~5.5 cm)
    def sabre_y_spine(z: float) -> float:
        t = max(0.0, (z - 0.076) / (0.855 - 0.076))
        return +0.014 + 0.058 * (t ** 2.15)

    def sabre_width(z: float) -> float:
        t = max(0.0, (z - 0.076) / (0.855 - 0.076))
        if t < 0.78:
            return 0.037 * (1.0 - 0.22 * t)
        # Graceful spear/clip taper to point
        u = (t - 0.78) / 0.22
        return 0.0289 * max(0.05, 1.0 - (u ** 1.45))

    def sabre_thick(z: float) -> float:
        t = max(0.0, (z - 0.076) / (0.855 - 0.076))
        return 0.0072 * (1.0 - 0.68 * t)

    # Squared unsharpened forged ricasso right above the guard washer (z = +0.076..+0.122)
    ricasso = s3d.loft(
        "sabre_ricasso",
        s3d.at(s3d.rect(0.0076, 0.034, chamfer=0.0012), on=s3d.Frame((0.0, -0.002, 0.076))),
        s3d.at(s3d.rect(0.0072, 0.033, chamfer=0.0012), on=s3d.Frame((0.0, -0.001, 0.122))),
    )

    # Forged darker steel spine/backrib running along the +Y spine of the blade (distinct material contrast!)
    spine_zs = [0.118, 0.22, 0.34, 0.46, 0.58, 0.70, 0.78, 0.840]
    spine_secs = []
    for z in spine_zs:
        ys = sabre_y_spine(z)
        w = sabre_width(z)
        th = sabre_thick(z)
        sw = max(0.003, w * 0.36)
        spine_secs.append(
            s3d.at(
                s3d.rect(th, sw, chamfer=min(th, sw) * 0.22),
                on=s3d.Frame((0.0, ys - sw * 0.45, z)),
            )
        )
    blade_spine = s3d.loft("sabre_blade_spine", *spine_secs)

    # Honed bright carbon-steel primary bevel & curved cutting edge (-Y side, full curved taper to tip!)
    # Cross-section polygon in X-Y plane: thick shoulder at back (+Y), recessed fuller hint, razor edge at front (-Y)
    edge_zs = [0.118, 0.22, 0.34, 0.46, 0.58, 0.70, 0.78, 0.825, 0.855]
    edge_secs = []
    for z in edge_zs:
        ys = sabre_y_spine(z)
        w = sabre_width(z)
        th = sabre_thick(z)
        y_back = ys - w * 0.26
        y_mid = ys - w * 0.58
        y_edge = ys - w
        # Diamond/hollow-ground lenticular section (x, y relative to local Frame at (0, y_mid, z))
        hx_back = max(0.0005, th * 0.42)
        hx_fuller = max(0.0004, th * 0.28)  # subtle fuller pinch!
        hx_edge = 0.00035
        pts = [
            ( 0.0,       y_edge - y_mid),
            (+hx_back,   y_mid - y_mid),
            (+hx_fuller, (y_back + y_mid) * 0.5 - y_mid),
            (+hx_back,   y_back - y_mid),
            (-hx_back,   y_back - y_mid),
            (-hx_fuller, (y_back + y_mid) * 0.5 - y_mid),
            (-hx_back,   y_mid - y_mid),
        ]
        edge_secs.append(s3d.at(s3d.poly(pts), on=s3d.Frame((0.0, y_mid, z))))
    blade_edge = s3d.loft("sabre_blade_honed", *edge_secs)

    parts = [
        (grip, "ribbed_leather"),
        *grip_ribs,
        (ferrule, "aged_brass"),
        (pommel_cap, "aged_brass"),
        (pommel_peen, "aged_brass"),
        (backstrap, "aged_brass"),
        (guard_plate, "aged_brass"),
        (quillon, "aged_brass"),
        (main_bow, "aged_brass"),
        (side_bar_1, "aged_brass"),
        (side_bar_2, "aged_brass"),
        (blade_washer, "ribbed_leather"),
        (ricasso, "forged_iron"),
        (blade_spine, "forged_iron"),
        (blade_edge, "honed_steel"),
    ]
    _finalize_and_export("cavalry_sabre_1840", parts, mats, contact_radius=0.011)


# ---------------------------------------------------------------------------
# 4. 1840s Brass & Blackened-Tin Bullseye Expedition Lantern
#    Rear grip centered at (0, 0, 0), drum centered at y = -0.072,
#    convex glowing bullseye lens facing forward (-Y -> glTF +Z)!
# ---------------------------------------------------------------------------
def build_bullseye_lantern() -> None:
    mats = _reset_scene()
    s3d.facets(16)

    cy = -0.074  # lantern drum center ahead of the rear palm grip at (0, 0, 0)

    # 1. Turned stepped brass oil reservoir & base foot (z = -0.095..-0.052)
    base_profile = [
        (0.000, -0.095),
        (0.049, -0.095),
        (0.051, -0.088),
        (0.045, -0.084),
        (0.045, -0.060),
        (0.049, -0.056),
        (0.045, -0.052),
        (0.000, -0.052),
    ]
    base_fount = s3d.at(s3d.revolve("lantern_brass_base", base_profile), on=s3d.Frame((0.0, cy, 0.0)))

    # Small side brass oil-fill cap knob (+X side of fount)
    fill_cap = s3d.extrude(
        "lantern_fill_cap",
        s3d.circle(0.013),
        h=0.012,
        on=s3d.Frame((+0.044, cy, -0.070), normal=(1, 0, 0), up=(0, 0, 1)),
    )

    # 2. Blackened-tin cylindrical lantern drum (z = -0.052..+0.056)
    drum = s3d.extrude(
        "lantern_tin_drum",
        s3d.circle(0.088),
        h=0.108,
        on=s3d.Frame((0.0, cy, -0.052)),
    )
    s3d.displace(drum, amount=0.0006, size=0.020, noise="perlin", octaves=2, seed=61)

    # Rolled brass mid-band & upper shoulder collar (distinct sheet-metal construction seams!)
    mid_band = s3d.extrude(
        "lantern_brass_midband",
        s3d.circle(0.092),
        h=0.007,
        on=s3d.Frame((0.0, cy, +0.022)),
    )
    upper_collar = s3d.extrude(
        "lantern_brass_shoulder",
        s3d.circle(0.093),
        h=0.010,
        on=s3d.Frame((0.0, cy, +0.050)),
    )

    # 3. Protruding stepped brass bullseye lens bezel (-Y facing forward!) + glowing convex glass lens!
    bezel_outer = s3d.extrude(
        "lantern_lens_bezel_outer",
        s3d.circle(0.068),
        h=0.026,
        taper=0.06,
        on=s3d.Frame((0.0, cy - 0.036, -0.006), normal=(0, -1, 0), up=(0, 0, 1)),
    )
    bezel_ring = s3d.extrude(
        "lantern_lens_bezel_ring",
        s3d.circle(0.062),
        h=0.010,
        on=s3d.Frame((0.0, cy - 0.058, -0.006), normal=(0, -1, 0), up=(0, 0, 1)),
    )
    # Thick convex bullseye Fresnel glass dome protruding cleanly from the brass bezel
    glass_lens = s3d.at(
        s3d.dome("lantern_bullseye_lens", d=0.054, h=0.022),
        on=s3d.Frame((0.0, cy - 0.062, -0.006), normal=(0, -1, 0), up=(0, 0, 1)),
    )

    # 4. Stepped blackened-tin & brass vented chimney cap (z = +0.058..+0.126)
    chimney_neck = s3d.extrude(
        "lantern_chimney_neck",
        s3d.circle(0.062),
        h=0.038,
        taper=0.08,
        on=s3d.Frame((0.0, cy, +0.058)),
    )
    chimney_brim = s3d.at(
        s3d.revolve(
            "lantern_chimney_brim",
            [
                (0.000, +0.094),
                (0.052, +0.094),
                (0.050, +0.100),
                (0.028, +0.114),
                (0.014, +0.118),
                (0.000, +0.118),
            ],
        ),
        on=s3d.Frame((0.0, cy, 0.0)),
    )
    chimney_finial = s3d.extrude(
        "lantern_chimney_finial",
        s3d.circle(0.016),
        h=0.010,
        taper=0.2,
        on=s3d.Frame((0.0, cy, +0.117)),
    )

    # 5. Distinct brass ear lugs + arched overhead wire bail handle
    ear_l = s3d.extrude(
        "lantern_ear_left",
        s3d.rect(0.012, 0.016, r=0.003),
        h=0.010,
        on=s3d.Frame((-0.048, cy, +0.060)),
    )
    ear_r = s3d.extrude(
        "lantern_ear_right",
        s3d.rect(0.012, 0.016, r=0.003),
        h=0.010,
        on=s3d.Frame((+0.048, cy, +0.060)),
    )
    bail_pts = [
        (-0.049, cy, +0.065),
        (-0.056, cy, +0.098),
        (-0.048, cy, +0.132),
        (-0.028, cy, +0.156),
        ( 0.000, cy, +0.166),
        (+0.028, cy, +0.156),
        (+0.048, cy, +0.132),
        (+0.056, cy, +0.098),
        (+0.049, cy, +0.065),
    ]
    bail = s3d.wire("lantern_wire_bail", bail_pts, d=0.0046, fillet=0.012)

    # 6. Rear ergonomic hand-grip loop centered at (0, 0, 0) (palm center!) with top/bottom brackets
    grip_bracket_top = s3d.extrude(
        "lantern_grip_bracket_top",
        s3d.rect(0.018, 0.036, r=0.002),
        h=0.008,
        on=s3d.Frame((0.0, cy + 0.056, +0.042)),
    )
    grip_bracket_bot = s3d.extrude(
        "lantern_grip_bracket_bot",
        s3d.rect(0.018, 0.036, r=0.002),
        h=0.008,
        on=s3d.Frame((0.0, cy + 0.056, -0.048)),
    )
    rear_grip = s3d.wire(
        "lantern_rear_grip",
        [
            (0.0, cy + 0.042, +0.046),
            (0.0,  0.000,     +0.046),
            (0.0,  0.000,      0.000),  # palm grip center (0, 0, 0)!
            (0.0,  0.000,     -0.044),
            (0.0, cy + 0.042, -0.044),
        ],
        d=0.013,
        fillet=0.014,
    )
    # Leather-wrapped grip sleeve right around the vertical rear bar at (0, 0, 0)
    rear_grip_wrap = s3d.extrude(
        "lantern_rear_grip_wrap",
        s3d.ellipse(0.019, 0.022),
        h=0.068,
        on=s3d.Frame((0.0, 0.0, -0.034)),
    )

    parts = [
        (base_fount, "aged_brass"),
        (fill_cap, "aged_brass"),
        (drum, "blackened_tin"),
        (mid_band, "aged_brass"),
        (upper_collar, "aged_brass"),
        (bezel_outer, "aged_brass"),
        (bezel_ring, "aged_brass"),
        (glass_lens, "lantern_glass"),
        (chimney_neck, "blackened_tin"),
        (chimney_brim, "blackened_tin"),
        (chimney_finial, "aged_brass"),
        (ear_l, "aged_brass"),
        (ear_r, "aged_brass"),
        (bail, "aged_brass"),
        (grip_bracket_top, "aged_brass"),
        (grip_bracket_bot, "aged_brass"),
        (rear_grip, "aged_brass"),
        (rear_grip_wrap, "ribbed_leather"),
    ]
    _finalize_and_export("bullseye_lantern", parts, mats, contact_radius=0.010)


def main() -> int:
    OUT_DIR.mkdir(parents=True, exist_ok=True)
    PROOF_DIR.mkdir(parents=True, exist_ok=True)
    build_camp_hatchet()
    build_miners_pickaxe()
    build_cavalry_sabre()
    build_bullseye_lantern()
    print(f"Done! 4 starter held GLBs + turntable proofs written to {OUT_DIR}")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
