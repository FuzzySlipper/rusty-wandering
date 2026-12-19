#!/usr/bin/env python3
"""Build Wandering Years' Batch 4 held trade tools & off-hand utility gear (1820–1865)
using sand3d 1.7.0 in the canonical held frame:
  origin = palm grip center (0, 0, 0)
  Blender +Z -> glTF +Y = business end
  Blender -Y -> glTF +Z = working edge / front forward
  Blender +X -> glTF +X = right

Produces 4 glTF 2.0 GLBs:
  1. blacksmith_hammer.glb  - 1840s cross-peen blacksmith's hammer (forged octagonal face & wedge peen)
  2. carpenters_handsaw.glb - 19th-century carpenter's crosscut handsaw (toothed steel blade, brass medallions)
  3. alpenstock.glb         - Iron-shod mountain expedition alpenstock (forged alpine spike & hook, leather grip)
  4. pitch_torch.glb        - Off-hand iron-caged pitch & oakum expedition torch (drip cup, 4-bar fire basket)

Run via:
  PYTHONPATH=/home/agent/.local/lib/sand3d-py313 \\
    blender --background --python-use-system-env --python authoring/tools/held/build_trade_batch4.py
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
OUT_DIR = REPO_ROOT / "authoring" / "assets" / "held" / "batch4-trade"
TEX_DIR = OUT_DIR / "textures"
PROOF_DIR = OUT_DIR / "proofs"


# ---------------------------------------------------------------------------
# 1. 1840s Cross-Peen Blacksmith's Hammer (0.39 m overall, palm grip at z = 0)
#    Heavy octagonal forged-iron face (-Y forward), tapered wedge cross-peen
#    (+Y rear), waisted center eye block, stout oiled ash haft with wood wedge.
# ---------------------------------------------------------------------------
def make_blacksmith_hammer() -> Tuple[List[Tuple[bpy.types.Object, str]], float]:
    s3d.empty_scene()
    s3d.units("m")
    s3d.facets(14)

    # 1. Stout oiled ash blacksmith handle (z = -0.105 -> +0.270)
    haft_stations = [
        (-0.105, 0.029, 0.038),  # flared palm-stop butt
        (-0.075, 0.026, 0.034),
        ( 0.000, 0.025, 0.033),  # ergonomic palm grip center
        (+0.095, 0.022, 0.029),  # slim shock-absorbing waist
        (+0.185, 0.024, 0.033),  # swell below eye
        (+0.264, 0.025, 0.036),  # top of iron eye
    ]
    haft = s3d.loft(
        "hammer_haft",
        *[s3d.at(s3d.ellipse(wx, dy), on=s3d.Frame((0.0, 0.0, z))) for z, wx, dy in haft_stations],
    )
    eye_tongue = s3d.extrude(
        "hammer_eye_tongue",
        s3d.ellipse(0.023, 0.034),
        h=0.011,
        taper=0.05,
        on=s3d.Frame((0.0, 0.0, 0.263)),
    )
    iron_wedge = s3d.extrude(
        "hammer_eye_wedge",
        s3d.rect(0.0045, 0.025, r=0.001),
        h=0.014,
        on=s3d.Frame((0.0, 0.0, 0.262)),
    )

    # 2. Forged cross-peen hammer head (z center = 0.244):
    #    -Y = broad chamfered octagonal striking face, 0 = stout eye boss, +Y = horizontal wedge cross-peen!
    head_stations = [
        # (y_pos, width_x, height_z, super_n)
        (-0.068, 0.034, 0.034, 2.2),  # chamfered striking face front
        (-0.060, 0.042, 0.042, 2.6),  # octagonal face bevel shoulder
        (-0.042, 0.037, 0.037, 2.6),  # waisted poll neck
        (-0.018, 0.041, 0.043, 3.0),  # eye front cheek
        ( 0.000, 0.043, 0.045, 3.0),  # central forged eye swell
        (+0.020, 0.040, 0.042, 3.0),  # eye rear cheek
        (+0.044, 0.038, 0.027, 2.8),  # cross-peen taper
        (+0.064, 0.038, 0.013, 2.5),  # horizontal wedge shoulder
        (+0.072, 0.037, 0.006, 2.2),  # rounded cross-peen ridge (wide along X, thin in Z!)
    ]
    head = s3d.loft(
        "hammer_head",
        *[
            s3d.at(s3d.superellipse(wx, hz, n=sn), on=s3d.Frame((0.0, yp, 0.244), normal=(0, -1, 0), up=(0, 0, 1)))
            for yp, wx, hz, sn in head_stations
        ],
    )
    s3d.displace(head, amount=0.0008, size=0.016, noise="perlin", octaves=2, seed=101)

    eye_collar = s3d.extrude(
        "hammer_eye_collar",
        s3d.ellipse(0.035, 0.046),
        h=0.012,
        on=s3d.Frame((0.0, 0.0, 0.214)),
    )

    parts = [
        (haft, "oiled_hickory"),
        (eye_tongue, "end_grain_wood"),
        (iron_wedge, "forged_iron"),
        (head, "forged_iron"),
        (eye_collar, "forged_iron"),
    ]
    return parts, 0.011


# ---------------------------------------------------------------------------
# 2. 1840s Carpenter's Crosscut Hand-Saw (0.56 m overall, palm grip at z = 0)
#    Tapered forged-steel toothed blade (real teeth along -Y cutting edge!),
#    carved oiled-walnut closed D-handle with 3 proud aged-brass split nuts.
# ---------------------------------------------------------------------------
def make_carpenters_handsaw() -> Tuple[List[Tuple[bpy.types.Object, str]], float]:
    s3d.empty_scene()
    s3d.units("m")
    s3d.facets(12)

    # 1. Carved walnut pistol-grip closed saw handle (centered at palm (0, 0, 0))
    #    Main palm grip bar sits at (0, 0, -0.055..+0.055); forward cheek mounts the saw blade at z = +0.05..+0.13!
    grip_bar = s3d.loft(
        "saw_grip_bar",
        s3d.at(s3d.ellipse(0.024, 0.030), on=s3d.Frame((0.0, +0.006, -0.058))),
        s3d.at(s3d.ellipse(0.025, 0.032), on=s3d.Frame((0.0,  0.000,  0.000))),
        s3d.at(s3d.ellipse(0.024, 0.030), on=s3d.Frame((0.0, +0.003, +0.056))),
    )
    # Upper & lower carved wooden horn arms connecting palm bar to forward blade-mounting cheek
    upper_arm = s3d.loft(
        "saw_handle_upper_arm",
        s3d.at(s3d.rect(0.022, 0.024, r=0.006), on=s3d.Frame((0.0, +0.004, +0.052))),
        s3d.at(s3d.rect(0.022, 0.032, r=0.006), on=s3d.Frame((0.0, -0.026, +0.072))),
        s3d.at(s3d.rect(0.022, 0.034, r=0.005), on=s3d.Frame((0.0, -0.030, +0.105))),
    )
    # Solid carved bottom bridge & front finger-guard bar closing the walnut D-handle cleanly
    bottom_bridge = s3d.extrude(
        "saw_handle_bottom_bridge",
        s3d.rect(0.022, 0.022, r=0.005),
        h=0.072,
        on=s3d.Frame((0.0, +0.014, -0.056), normal=(0, -1, 0), up=(0, 0, 1)),
    )
    front_guard = s3d.loft(
        "saw_handle_front_guard",
        s3d.at(s3d.rect(0.022, 0.022, r=0.005), on=s3d.Frame((0.0, -0.054, -0.058))),
        s3d.at(s3d.rect(0.022, 0.024, r=0.005), on=s3d.Frame((0.0, -0.058, -0.002))),
        s3d.at(s3d.rect(0.022, 0.028, r=0.005), on=s3d.Frame((0.0, -0.048, +0.054))),
    )
    # Broad flat mounting cheek slab clamping the heel of the steel blade (z = +0.040 -> +0.125)
    blade_cheek = s3d.loft(
        "saw_blade_cheek",
        s3d.at(s3d.rect(0.022, 0.118, r=0.005), on=s3d.Frame((0.0, -0.010, +0.048))),
        s3d.at(s3d.rect(0.021, 0.124, r=0.005), on=s3d.Frame((0.0, -0.012, +0.088))),
        s3d.at(s3d.rect(0.016, 0.108, r=0.004), on=s3d.Frame((0.0, -0.010, +0.126))),
    )

    # 3 proud aged-brass split-nut medallion bolts fastening the walnut cheek to the blade!
    medallions: List[Tuple[bpy.types.Object, str]] = []
    for i, (my, mz) in enumerate([(+0.026, 0.072), (-0.014, 0.098), (-0.046, 0.068)]):
        med = s3d.extrude(
            f"saw_brass_medallion_{i}",
            s3d.circle(0.013),
            h=0.026,
            on=s3d.Frame((-0.013, my, mz), normal=(1, 0, 0), up=(0, 0, 1)),
        )
        medallions.append((med, "aged_brass"))

    # 2. Tapered forged-steel saw blade (z = +0.075 -> +0.490) with real toothed cutting profile along -Y!
    #    Build clean 2D blade outline in Y-Z plane (extruded thin along X = 0.0038 m so teeth read crisply!)
    #    Back spine (+Y) tapers gently from +0.048 down to +0.018 at toe; cutting edge (-Y) stays straight along y = -0.068 -> -0.036!
    z0, z1 = 0.090, 0.490
    y_edge_0, y_edge_1 = -0.066, -0.036
    y_back_0, y_back_1 = +0.044, +0.010
    n_teeth = 22
    tooth_depth = 0.0085

    # Construct polygon in local (u=y, v=z) for Frame((0,0,0), normal=(1,0,0), up=(0,0,1)) ->
    # Wait: in Frame((x,0,0), normal=(1,0,0), up=(0,0,1)), local Y = world Z, local X = up x normal = (0,0,1) x (1,0,0) = (0,1,0) = world +Y!
    poly_pts: List[Tuple[float, float]] = [
        (y_back_0, z0),
        (y_back_1, z1),
        (y_edge_1, z1),
    ]
    # Sawtooth zig-zag returning from toe (z1) back to heel (z0) along the -Y edge!
    dz = (z1 - 0.115) / float(n_teeth)
    for i in range(n_teeth):
        zt_hi = z1 - i * dz
        zt_mid = zt_hi - dz * 0.45
        zt_lo = zt_hi - dz
        t_hi = (zt_hi - z0) / (z1 - z0)
        t_mid = (zt_mid - z0) / (z1 - z0)
        t_lo = (zt_lo - z0) / (z1 - z0)
        ye_mid = y_edge_0 + (y_edge_1 - y_edge_0) * t_mid + tooth_depth  # gullet notch inward
        ye_lo = y_edge_0 + (y_edge_1 - y_edge_0) * t_lo                 # sharp tooth tip outward
        poly_pts.append((ye_mid, zt_mid))
        poly_pts.append((ye_lo, zt_lo))
    poly_pts.append((y_edge_0 + 0.010, z0))

    blade = s3d.extrude(
        "saw_steel_blade",
        s3d.poly(poly_pts),
        h=0.0040,
        on=s3d.Frame((-0.0020, 0.0, 0.0), normal=(1, 0, 0), up=(0, 0, 1)),
    )

    parts = [
        (grip_bar, "oiled_hickory"),
        (upper_arm, "oiled_hickory"),
        (bottom_bridge, "oiled_hickory"),
        (front_guard, "oiled_hickory"),
        (blade_cheek, "oiled_hickory"),
        *medallions,
        (blade, "honed_steel"),
    ]
    return parts, 0.010


# ---------------------------------------------------------------------------
# 3. 1840s Iron-Shod Mountain Alpenstock / Expedition Staff (1.32 m overall)
#    Stout oiled mountain ash pole with leather palm grip & brass bands,
#    forged-iron alpine socket with curved chamois/trail hook + ice spike tip!
# ---------------------------------------------------------------------------
def make_alpenstock() -> Tuple[List[Tuple[bpy.types.Object, str]], float]:
    s3d.empty_scene()
    s3d.units("m")
    s3d.facets(14)

    # 1. Stout tapered mountain ash pole (z = -0.46 -> +0.58, palm at z = 0)
    shaft_stations = [
        (-0.460, 0.024),
        (-0.220, 0.027),
        ( 0.000, 0.029),  # palm grip center (29 mm sturdy ash pole)
        (+0.260, 0.029),
        (+0.480, 0.028),
        (+0.575, 0.025),
    ]
    shaft = s3d.loft(
        "alpenstock_shaft",
        *[s3d.at(s3d.circle(d), on=s3d.Frame((0.0, 0.0, z))) for z, d in shaft_stations],
    )
    # Subtle natural wooden staff irregularities (organic mountain ash feel)
    s3d.displace(shaft, amount=0.0008, size=0.055, noise="perlin", octaves=2, seed=111)

    # Cord-wrapped dark leather grip sleeve + antique brass distance bands
    grip_wrap = s3d.extrude(
        "alpenstock_grip",
        s3d.circle(0.0315),
        h=0.195,
        on=s3d.Frame((0.0, 0.0, -0.095)),
    )
    brass_bands: List[Tuple[bpy.types.Object, str]] = []
    for i, bz in enumerate([-0.097, +0.096, +0.320]):
        b = s3d.extrude(
            f"alpenstock_brass_band_{i}",
            s3d.circle(0.0335 if i < 2 else 0.0315),
            h=0.010,
            on=s3d.Frame((0.0, 0.0, bz)),
        )
        brass_bands.append((b, "aged_brass"))

    # Iron-shod butt ferrule at lower tip
    butt_ferrule = s3d.loft(
        "alpenstock_butt_ferrule",
        s3d.at(s3d.circle(0.027), on=s3d.Frame((0.0, 0.0, -0.440))),
        s3d.at(s3d.circle(0.025), on=s3d.Frame((0.0, 0.0, -0.495))),
        s3d.at(s3d.circle(0.011), on=s3d.Frame((0.0, 0.0, -0.535))),
        s3d.at(s3d.circle(0.003), on=s3d.Frame((0.0, 0.0, -0.560))),
    )

    # 2. Forged-iron alpine socket crown + curved trail/chamois hook (-Y forward) + ice-spike head (+Z)!
    socket = s3d.loft(
        "alpenstock_socket",
        s3d.at(s3d.circle(0.032), on=s3d.Frame((0.0, 0.0, 0.525))),
        s3d.at(s3d.circle(0.031), on=s3d.Frame((0.0, 0.0, 0.585))),
        s3d.at(s3d.circle(0.026), on=s3d.Frame((0.0, 0.0, 0.630))),
    )
    socket_ring = s3d.extrude(
        "alpenstock_socket_ring",
        s3d.circle(0.036),
        h=0.012,
        on=s3d.Frame((0.0, 0.0, 0.523)),
    )
    # Four-sided tapered forged alpine spike crowning the staff (z = +0.625 -> +0.800)
    spike_stations = [
        (0.625, 0.022),
        (0.675, 0.016),
        (0.735, 0.009),
        (0.785, 0.0035),
        (0.805, 0.0012),
    ]
    spike = s3d.loft(
        "alpenstock_spike",
        *[s3d.at(s3d.superellipse(w, w, n=2.8), on=s3d.Frame((0.0, 0.0, z))) for z, w in spike_stations],
    )
    # Forged curved alpine mountaineer's hook / pick-spur sweeping forward (-Y) & slightly downward!
    alpine_hook = s3d.wire(
        "alpenstock_hook",
        [
            (0.0,  0.000, 0.618),
            (0.0, -0.042, 0.622),
            (0.0, -0.088, 0.608),
            (0.0, -0.118, 0.578),
            (0.0, -0.128, 0.556),
        ],
        d=0.015,
        fillet=0.014,
    )
    # Small rear forged hammer lug (+Y) balancing the hook
    rear_lug = s3d.extrude(
        "alpenstock_rear_lug",
        s3d.rect(0.018, 0.022, r=0.004),
        h=0.036,
        on=s3d.Frame((0.0, +0.010, 0.616), normal=(0, 1, 0), up=(0, 0, 1)),
    )

    parts = [
        (shaft, "oiled_hickory"),
        (grip_wrap, "ribbed_leather"),
        *brass_bands,
        (butt_ferrule, "forged_iron"),
        (socket, "forged_iron"),
        (socket_ring, "forged_iron"),
        (spike, "honed_steel"),
        (alpine_hook, "forged_iron"),
        (rear_lug, "forged_iron"),
    ]
    return parts, 0.012


# ---------------------------------------------------------------------------
# 4. Off-Hand 1840s Iron-Caged Pitch & Oakum Expedition Torch (0.43 m overall)
#    Designed for EquipmentSlot.OffHand utility! Charred ash handle (palm at z=0),
#    forged-iron drip guard cup, riveted 4-bar wrought-iron fire-basket cage,
#    tarred oakum tow fuel core with warm glowing ember crown!
# ---------------------------------------------------------------------------
def make_pitch_torch() -> Tuple[List[Tuple[bpy.types.Object, str]], float]:
    s3d.empty_scene()
    s3d.units("m")
    s3d.facets(14)

    # 1. Charred ash torch handle (z = -0.115 -> +0.165, palm at z = 0)
    handle_stations = [
        (-0.115, 0.025),
        (-0.095, 0.032),  # flared pommel cap
        (-0.065, 0.027),
        ( 0.000, 0.028),  # palm grip center (28 mm sturdy grip)
        (+0.075, 0.030),
        (+0.135, 0.033),  # swell into drip collar
        (+0.170, 0.034),
    ]
    handle = s3d.loft(
        "torch_handle",
        *[s3d.at(s3d.circle(d), on=s3d.Frame((0.0, 0.0, z))) for z, d in handle_stations],
    )
    # Dark leather grip wrap + iron pommel band
    grip_wrap = s3d.extrude(
        "torch_grip_wrap",
        s3d.circle(0.0305),
        h=0.115,
        on=s3d.Frame((0.0, 0.0, -0.055)),
    )
    pommel_ring = s3d.extrude(
        "torch_pommel_ring",
        s3d.circle(0.033),
        h=0.011,
        on=s3d.Frame((0.0, 0.0, -0.098)),
    )

    # 2. Dished forged-iron pitch-drip guard saucer & collar protecting the hand (z = +0.125..+0.168)
    drip_cup = s3d.loft(
        "torch_drip_cup",
        s3d.at(s3d.circle(0.036), on=s3d.Frame((0.0, 0.0, 0.125))),
        s3d.at(s3d.circle(0.044), on=s3d.Frame((0.0, 0.0, 0.140))),
        s3d.at(s3d.circle(0.088), on=s3d.Frame((0.0, 0.0, 0.156))),  # wide pitch-catching saucer!
        s3d.at(s3d.circle(0.092), on=s3d.Frame((0.0, 0.0, 0.168))),
        s3d.at(s3d.circle(0.082), on=s3d.Frame((0.0, 0.0, 0.168))),
        s3d.at(s3d.circle(0.046), on=s3d.Frame((0.0, 0.0, 0.152))),
    )

    # 3. Riveted wrought-iron 4-bar brazier fire-basket cage (z = +0.162 -> +0.295)
    ring_lower = s3d.extrude(
        "torch_cage_ring_lower",
        s3d.circle(0.068),
        h=0.011,
        on=s3d.Frame((0.0, 0.0, 0.195)),
    )
    ring_upper = s3d.extrude(
        "torch_cage_ring_upper",
        s3d.circle(0.090),
        h=0.012,
        on=s3d.Frame((0.0, 0.0, 0.272)),
    )
    cage_bars: List[Tuple[bpy.types.Object, str]] = []
    for i in range(4):
        ang = (i * math.pi * 0.5) + math.pi * 0.25
        ca, sa = math.cos(ang), math.sin(ang)
        bar = s3d.wire(
            f"torch_cage_bar_{i}",
            [
                (0.026 * ca, 0.026 * sa, 0.156),
                (0.036 * ca, 0.036 * sa, 0.198),
                (0.046 * ca, 0.046 * sa, 0.255),
                (0.047 * ca, 0.047 * sa, 0.296),
                (0.038 * ca, 0.038 * sa, 0.308),
            ],
            d=0.0085,
            fillet=0.008,
        )
        cage_bars.append((bar, "forged_iron"))

    # 4. Tarred hemp/oakum fuel bundle packed inside the cage + glowing amber-ember crown!
    fuel_body = s3d.loft(
        "torch_pitch_bundle",
        s3d.at(s3d.circle(0.046), on=s3d.Frame((0.0, 0.0, 0.165))),
        s3d.at(s3d.circle(0.066), on=s3d.Frame((0.0, 0.0, 0.215))),
        s3d.at(s3d.circle(0.082), on=s3d.Frame((0.0, 0.0, 0.268))),
        s3d.at(s3d.circle(0.072), on=s3d.Frame((0.0, 0.0, 0.295))),
    )
    s3d.displace(fuel_body, amount=0.0022, size=0.022, noise="perlin", octaves=2, seed=121)

    ember_crown = s3d.loft(
        "torch_ember_crown",
        s3d.at(s3d.circle(0.070), on=s3d.Frame((0.0, 0.0, 0.282))),
        s3d.at(s3d.circle(0.064), on=s3d.Frame((0.0, 0.0, 0.302))),
        s3d.at(s3d.circle(0.042), on=s3d.Frame((0.0, 0.0, 0.320))),
        s3d.at(s3d.circle(0.014), on=s3d.Frame((0.0, 0.0, 0.330))),
    )
    s3d.displace(ember_crown, amount=0.0020, size=0.018, noise="perlin", octaves=2, seed=127)

    parts = [
        (handle, "oiled_hickory"),
        (grip_wrap, "ribbed_leather"),
        (pommel_ring, "forged_iron"),
        (drip_cup, "forged_iron"),
        (ring_lower, "forged_iron"),
        (ring_upper, "forged_iron"),
        *cage_bars,
        (fuel_body, "ribbed_leather"),
        (ember_crown, "lantern_glass"),  # warm emissive ember/flame crown!
    ]
    return parts, 0.012


BUILDERS = {
    "blacksmith_hammer": make_blacksmith_hammer,
    "carpenters_handsaw": make_carpenters_handsaw,
    "alpenstock": make_alpenstock,
    "pitch_torch": make_pitch_torch,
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
