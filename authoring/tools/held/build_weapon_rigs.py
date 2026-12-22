#!/usr/bin/env python3
"""Generate standardized asset-studio.weapon-rig/1 metadata & solved grips for all Wandering Years held items.

Workflow (per asset-studio/docs/motion/fps-authoring.md):
  1. Inspect each canonical held GLB (+Y business end/barrel, +Z cutting edge/top, +X right)
     to extract exact vertex bounds, blade/head landmarks, and rigged bone pivots.
  2. Build Priority-0 authored `parts` and `movingParts` metadata JSON.
  3. Run `studio motion grip --rig-glb content/game/held/parahuman-traveler.glb --weapon-rig <meta>
     --out-weapon-rig content/game/held/rigs/<id>.weapon-rig.json` so palm seating, per-phalanx
     finger contacts, and `socket` (hand_r / hand_l local transform) are solved against our
     actual headless Traveler Parahuman hand geometry while preserving all authored parts.
"""

from __future__ import annotations

import argparse
import concurrent.futures
import json
import os
import shutil
import struct
import subprocess
import tempfile
from pathlib import Path
import numpy as np

REPO_ROOT = Path(__file__).resolve().parents[3]
HELD_DIR = REPO_ROOT / "content" / "game" / "held"
RIGS_DIR = HELD_DIR / "rigs"
PROOFS_DIR = REPO_ROOT / "authoring" / "assets" / "held" / "fps-proofs" / "weapon-rigs"
CHAR_GLB = HELD_DIR / "parahuman-traveler.glb"
ASSET_STUDIO = (REPO_ROOT.parent / "asset-studio").resolve()

# First-person size of each kind of melee weapon, written to `socket.scale`. A weapon drawn at its real size
# looks like a toy beside the hands, so first-person games draw it larger. Only the first-person view uses
# this: NPCs hold the same GLB at its true size. Firearm GLBs were already enlarged by scale_firearms.py, so
# long guns need nothing more here. An item can override its category with an `fpScale` option.
FIRST_PERSON_SCALE: dict[str, float] = {
    "melee_sword": 1.45,
    "melee_knife": 1.6,
    "melee_1h_tool": 1.55,
    "melee_2h_tool": 1.45,
    "melee_polearm": 1.45,
    "pistol": 1.05,
}

# Item catalog: (id, category, recipe, side, opts)
ITEMS: list[tuple[str, str, str, str, dict]] = [
    # --- Melee Blades (6) ---
    ("cavalry_sabre_1840", "melee_sword", "sword", "R", {"primaryY": 0.0, "edgeKind": "edge", "doubleEdged": False, "bladeHint": "honed"}),
    ("naval_cutlass_1841", "melee_sword", "sword", "R", {"primaryY": 0.0, "edgeKind": "edge", "doubleEdged": False, "bladeHint": "honed"}),
    ("officer_spadroon", "melee_sword", "sword", "R", {"primaryY": 0.0, "edgeKind": "edge", "doubleEdged": False, "bladeHint": "honed"}),
    ("sword_bayonet", "melee_sword", "sword", "R", {"primaryY": 0.0, "edgeKind": "edge", "doubleEdged": False, "bladeHint": "blade"}),
    ("bowie_knife", "melee_knife", "dagger", "R", {"primaryY": 0.0, "edgeKind": "edge", "doubleEdged": False, "bladeHint": "blade"}),
    ("sailors_dirk", "melee_knife", "dagger", "R", {"primaryY": 0.0, "edgeKind": "point", "doubleEdged": True, "bladeHint": "blade"}),

    # --- Axes & Chopping Tools (4) ---
    ("camp_hatchet", "melee_1h_tool", "axe", "R", {"primaryY": 0.0, "edgeKind": "edge", "bladeHint": "head"}),
    ("felling_axe", "melee_2h_tool", "axe", "R", {"fpScale": 1.45, "primaryY": 0.24, "offHandY": -0.04, "edgeKind": "edge", "bladeHint": "head"}),
    ("woodsman_billhook", "melee_1h_tool", "axe", "R", {"primaryY": 0.0, "edgeKind": "edge", "bladeHint": "blade"}),
    ("wood_maul", "melee_2h_tool", "axe", "R", {"primaryY": 0.24, "offHandY": -0.02, "edgeKind": "blunt", "bladeHint": "face_front"}),

    # --- Mining, Digging & Trade Tools (7) ---
    ("miners_pickaxe", "melee_2h_tool", "axe", "R", {"primaryY": 0.22, "offHandY": -0.04, "edgeKind": "point", "bladeHint": "pick"}),
    ("geologists_rock_pick", "melee_1h_tool", "axe", "R", {"primaryY": 0.0, "edgeKind": "point", "bladeHint": "head"}),
    ("blacksmith_hammer", "melee_1h_tool", "axe", "R", {"primaryY": 0.0, "edgeKind": "blunt", "bladeHint": "head"}),
    ("carpenters_handsaw", "melee_1h_tool", "axe", "R", {"fpScale": 1.4, "slide": -0.06, "primaryY": 0.0, "edgeKind": "edge", "bladeHint": "blade"}),
    ("trench_mattock", "melee_2h_tool", "axe", "R", {"primaryY": 0.24, "offHandY": -0.04, "edgeKind": "edge", "bladeHint": "adze"}),
    ("trench_spade", "melee_2h_tool", "staff", "R", {"fpScale": 1.35, "primaryY": 0.20, "offHandY": -0.08, "edgeKind": "edge", "bladeHint": "bevel"}),
    ("iron_crowbar", "melee_1h_tool", "axe", "R", {"primaryY": 0.04, "edgeKind": "blunt", "bladeHint": "claw"}),

    # --- Polearms & Staffs (3) ---
    ("boar_spear", "melee_polearm", "staff", "R", {"primaryY": -0.14, "offHandY": 0.20, "edgeKind": "point", "doubleEdged": True, "bladeHint": "blade"}),
    ("alpenstock", "melee_polearm", "staff", "R", {"primaryY": -0.14, "offHandY": 0.20, "edgeKind": "point", "bladeHint": "hook"}),
    ("harbour_gaff", "melee_polearm", "staff", "R", {"primaryY": -0.10, "offHandY": 0.22, "edgeKind": "point", "bladeHint": "hook"}),

    # --- Pistols & Revolvers (7) ---
    # `pitch` sets how far the barrel stands above the line of the hand: 82 - pitch degrees. A wrist bends about 30
    # that way, so keep it near 54; at 34 no arm could level the sights.
    # `web` seats the hand up the handle's back, so the thumb crosses over the wood and not through it.
    ("flintlock_pistol", "pistol", "pistol", "R", {"handleAt": (-0.02, 0.005), "web": .035, "pitch": 32, "slide": .06}),
    ("percussion_pistol", "pistol", "pistol", "R", {"handleAt": (-0.03, -0.01), "web": .048, "pitch": 18, "slide": 0.012}),
    ("dueling_pistol", "pistol", "pistol", "R", {"handleAt": (-0.035, -0.015), "web": .052, "pitch": 8, "slide": .03}),
    ("percussion_revolver", "pistol", "pistol", "R", {"handleAt": (-0.005, -0.005), "web": 0.052, "pitch": 4, "slide": 0.024}),
    ("dragoon_revolver", "pistol", "pistol", "R", {"handleAt": (-0.012, -0.035), "web": 0.055, "pitch": 4, "slide": 0.010, "offHandY": 0.16, "offHandZ": -0.012}),
    ("pepperbox_revolver", "pistol", "pistol", "R", {"handleAt": (-0.01, -0.02), "web": 0.052, "pitch": 6, "slide": 0.012}),
    ("pocket_derringer", "pistol", "pistol", "R", {"handleAt": (-0.015, -0.005), "web": .035, "pitch": 28, "slide": .055}),

    # --- Longarms (11) ---
    ("flintlock_musket", "longarm", "longarm", "R", {"primaryY": -0.02, "primaryZ": -0.012, "offHandY": 0.30}),
    ("rifled_musket", "longarm", "longarm", "R", {"primaryY": -0.02, "primaryZ": -0.012, "offHandY": 0.30}),
    ("military_rifle", "longarm", "longarm", "R", {"primaryY": -0.02, "primaryZ": -0.012, "offHandY": 0.28}),
    ("percussion_rifle", "longarm", "longarm", "R", {"primaryY": -0.02, "primaryZ": -0.012, "offHandY": 0.28}),
    ("kentucky_rifle", "longarm", "longarm", "R", {"primaryY": -0.02, "primaryZ": -0.012, "offHandY": 0.32}),
    ("cavalry_carbine", "longarm", "longarm", "R", {"primaryY": -0.02, "primaryZ": -0.012, "offHandY": 0.24}),
    ("breech_carbine", "longarm", "longarm", "R", {"primaryY": -0.02, "primaryZ": -0.012, "offHandY": 0.25}),
    ("revolving_rifle", "longarm", "longarm", "R", {"primaryY": -0.02, "primaryZ": -0.012, "offHandY": 0.28}),
    ("double_barrel_fowler", "longarm", "longarm", "R", {"primaryY": -0.02, "primaryZ": -0.012, "offHandY": 0.27}),
    ("coach_gun", "longarm", "longarm", "R", {"primaryY": -0.02, "primaryZ": -0.012, "offHandY": 0.24}),
    ("brass_blunderbuss", "longarm", "longarm", "R", {"primaryY": -0.02, "primaryZ": -0.012, "offHandY": 0.22}),

    # --- Primary Off-Hand Utilities (4) ---
    ("bullseye_lantern", "offhand", "torch", "L", {"handleAxis": "+Y"}),
    ("pitch_torch", "offhand", "torch", "L", {"handleAxis": "+Y"}),
    ("brass_spyglass", "offhand", "torch", "L", {"handleAxis": "+Y"}),
    ("pocket_compass", "offhand", "relaxed", "L", {"handleAxis": "+Y"}),

    # --- Firearm Loading, Fieldcraft, Camp & Apothecary Items (16) ---
    ("powder_horn", "offhand", "relaxed", "L", {}),
    ("powder_flask", "offhand", "relaxed", "L", {}),
    ("cartridge_box", "offhand", "relaxed", "L", {}),
    ("cap_pouch", "offhand", "relaxed", "L", {}),
    ("bullet_mold", "offhand", "relaxed", "L", {}),
    ("brass_oil_flask", "offhand", "relaxed", "L", {}),
    ("tin_canteen", "offhand", "relaxed", "L", {}),
    ("fishing_creel", "offhand", "relaxed", "L", {}),
    ("tinderbox", "offhand", "relaxed", "L", {}),
    ("map_case", "offhand", "torch", "L", {}),
    ("pocket_watch", "offhand", "relaxed", "L", {}),
    ("tin_coffee_pot", "offhand", "relaxed", "L", {}),
    ("ration_pack", "offhand", "relaxed", "L", {}),
    ("medical_roll", "offhand", "relaxed", "L", {}),
    ("apothecary_bottle", "offhand", "torch", "L", {}),
    ("straight_razor", "offhand", "dagger", "L", {}),
]

PILOT_IDS = {
    "cavalry_sabre_1840",
    "camp_hatchet",
    "felling_axe",
    "kentucky_rifle",
    "flintlock_pistol",
    "breech_carbine",
    "bullseye_lantern",
}


def find_studio() -> str:
    local_bin = ASSET_STUDIO / "bin" / "studio"
    if local_bin.is_file() and os.access(local_bin, os.X_OK):
        return str(local_bin)
    found = shutil.which("studio")
    if found:
        return found
    raise FileNotFoundError("studio CLI not found")


def read_glb_geometry(path: Path) -> tuple[np.ndarray, np.ndarray, dict[str, tuple[np.ndarray, np.ndarray, np.ndarray]], dict[str, np.ndarray], np.ndarray]:
    b = path.read_bytes()
    jlen = struct.unpack("<I", b[12:16])[0]
    g = json.loads(b[20 : 20 + jlen])
    boff = 20 + jlen
    blen = struct.unpack("<I", b[boff : boff + 4])[0]
    bd = b[boff + 8 : boff + 8 + blen]

    nodes = g.get("nodes", [])
    parent: dict[int, int] = {}
    for i, nd in enumerate(nodes):
        for c in nd.get("children", []):
            parent[c] = i

    def local_mat(nd: dict) -> np.ndarray:
        if "matrix" in nd:
            return np.array(nd["matrix"], dtype=np.float64).reshape(4, 4).T
        t = np.array(nd.get("translation", [0, 0, 0]), dtype=np.float64)
        s = np.array(nd.get("scale", [1, 1, 1]), dtype=np.float64)
        qx, qy, qz, qw = nd.get("rotation", [0, 0, 0, 1])
        R = np.array([
            [1 - 2 * (qy * qy + qz * qz), 2 * (qx * qy - qz * qw), 2 * (qx * qz + qy * qw)],
            [2 * (qx * qy + qz * qw), 1 - 2 * (qx * qx + qz * qz), 2 * (qy * qz - qx * qw)],
            [2 * (qx * qz - qy * qw), 2 * (qy * qz + qx * qw), 1 - 2 * (qx * qx + qy * qy)],
        ])
        M = np.eye(4)
        M[:3, :3] = R * s
        M[:3, 3] = t
        return M

    wm: dict[int, np.ndarray] = {}

    def get_wm(i: int) -> np.ndarray:
        if i in wm:
            return wm[i]
        M = local_mat(nodes[i])
        if i in parent:
            M = get_wm(parent[i]) @ M
        wm[i] = M
        return M

    all_pts = []
    node_bounds: dict[str, tuple[np.ndarray, np.ndarray, np.ndarray]] = {}
    bones: dict[str, np.ndarray] = {}
    for i, nd in enumerate(nodes):
        name = nd.get("name", f"node_{i}")
        M = get_wm(i)
        if name.startswith("bone_"):
            bones[name] = M[:3, 3].copy()
        if "mesh" in nd:
            mesh = g["meshes"][nd["mesh"]]
            pts = []
            for prim in mesh["primitives"]:
                acc = g["accessors"][prim["attributes"]["POSITION"]]
                bv = g["bufferViews"][acc["bufferView"]]
                off = bv.get("byteOffset", 0) + acc.get("byteOffset", 0)
                arr = np.frombuffer(bd, dtype=np.float32, count=acc["count"] * 3, offset=off).reshape(-1, 3)
                pts.append(arr)
            if pts:
                p = np.vstack(pts)
                wp = (M @ np.hstack([p, np.ones((len(p), 1))]).T).T[:, :3]
                node_bounds[name] = (wp.min(axis=0), wp.max(axis=0), wp.mean(axis=0))
                all_pts.append(wp)

    stacked = np.vstack(all_pts) if all_pts else np.zeros((1, 3))
    return stacked.min(axis=0), stacked.max(axis=0), node_bounds, bones, stacked


def barrel_lines(points: np.ndarray, muzzle_y: float) -> tuple[np.ndarray, np.ndarray, float]:
    """The rear and front sight of a gun as its mesh has them, and the height of its bore.

    The front sight is the highest metal near the muzzle. The rear is whatever stands highest behind it on the
    centre line: the breech, or a revolver's hammer, whose notch was its rear sight."""
    centre = points[np.abs(points[:, 0]) < 0.012]
    nose = centre[centre[:, 1] > muzzle_y - 0.06]
    front = nose[nose[:, 2].argmax()]
    behind = centre[(centre[:, 1] < 0.45 * muzzle_y) & (centre[:, 1] > -0.03)]
    # The one that hides most of the front sight from an eye behind the gun.
    slope = (behind[:, 2] - front[2]) / (front[1] - behind[:, 1])
    rear = behind[slope.argmax()]
    ring = points[points[:, 1] > muzzle_y - 0.01]
    widest = ring[np.abs(ring[:, 0]) > 0.98 * np.abs(ring[:, 0]).max()]
    return rear, front, float(widest[:, 2].mean())


def wooden_triangles(path: Path) -> np.ndarray:
    """Every triangle of a gun's wooden stock, seen from the side: (n, 3, 2) of weapon Y and Z."""
    b = path.read_bytes()
    size = struct.unpack("<I", b[12:16])[0]
    g, data = json.loads(b[20 : 20 + size]), b[28 + size :]

    def read(index: int, kind: str, width: int) -> np.ndarray:
        acc = g["accessors"][index]
        view = g["bufferViews"][acc["bufferView"]]
        start = view.get("byteOffset", 0) + acc.get("byteOffset", 0)
        return np.frombuffer(data, kind, acc["count"] * width, start).reshape(-1, width)

    found = []
    for mesh in g["meshes"]:
        for prim in mesh["primitives"]:
            if "hickory" in g["materials"][prim["material"]]["name"]:
                points = read(prim["attributes"]["POSITION"], "<f4", 3).astype(float)
                wide = g["accessors"][prim["indices"]]["componentType"] == 5125
                found.append(points[read(prim["indices"], "<u4" if wide else "<u2", 1).reshape(-1, 3)][:, :, 1:])
    return np.concatenate(found)


def handle_line(path: Path, near: tuple[float, float]) -> tuple[np.ndarray, np.ndarray, float]:
    """The middle of a gun's handle beside `near` (weapon Y, Z), the way it runs up to the barrel, and its half depth.

    A handle leaves the barrel at its own angle. A grip solved along the barrel instead leaves the wood across the
    wrist and closes the fingers on the trigger guard."""
    wood = wooden_triangles(path)
    edges = np.concatenate([wood[:, [0, 1]], wood[:, [1, 2]], wood[:, [2, 0]]])
    centre, axis = np.array(near, float), np.array([0.7, 0.7])

    def middle(at: np.ndarray, along: np.ndarray) -> tuple[np.ndarray, float]:
        across = np.array([-along[1], along[0]])
        side = (edges - at) @ along
        cut = side[:, 0] * side[:, 1] < 0
        a, b, d = edges[cut, 0], edges[cut, 1], side[cut]
        hits = ((a + (b - a) * (d[:, 0] / (d[:, 0] - d[:, 1]))[:, None]) - at) @ across
        hits = hits[np.abs(hits) < 0.045]
        return at + across * (hits.min() + hits.max()) / 2, float(hits.max() - hits.min()) / 2

    for _ in range(12):
        top, bottom = middle(centre + axis * 0.03, axis)[0], middle(centre - axis * 0.03, axis)[0]
        axis = (axis + (top - bottom) / np.linalg.norm(top - bottom)) / 2
        axis /= np.linalg.norm(axis)
        centre, half = middle(centre, axis)
    return centre, axis, half


def r4(v) -> list[float]:
    return [round(float(x), 4) for x in v]


def build_meta(item_id: str, category: str, recipe: str, side: str, opts: dict) -> dict:
    glb = HELD_DIR / f"{item_id}.glb"
    mn, mx, node_bounds, bones, points = read_glb_geometry(glb)
    parts: dict = {}
    moving: dict = {}

    if category.startswith("melee"):
        py = float(opts.get("primaryY", 0.0))
        parts["primaryGrip"] = {
            "point": r4([0.0, py, 0.0]),
            "axis": [0, 1, 0],
            "facing": [0, 0, 1],
            "radiusM": 0.015,
            "lengthM": 0.14 if category in ("melee_sword", "melee_knife") else 0.24,
        }
        if "offHandY" in opts:
            oy = float(opts["offHandY"])
            parts["offHand"] = {
                "point": r4([0.0, oy, 0.0]),
                "surfacePoint": r4([0.0, oy, 0.0]),
                "axis": [0, 1, 0],
                "normal": [0, 0, -1],
                "mode": "wrap",
                "halfWidthM": 0.014,
                "halfHeightM": 0.018,
            }

        # Locate cutting edge from blade/head node bounds (+Z canonical cutting edge)
        hint = opts.get("bladeHint", "blade")
        matched = [nb for k, nb in node_bounds.items() if hint in k.lower()]
        if matched:
            b_mn = np.min([m[0] for m in matched], axis=0)
            b_mx = np.max([m[1] for m in matched], axis=0)
        else:
            b_mn, b_mx = mn, mx

        edge_z = float(max(b_mx[2], 0.014))
        edge_y0 = float(b_mn[1])
        edge_y1 = float(b_mx[1])
        edge_ym = 0.5 * (edge_y0 + edge_y1)
        parts["cuttingEdge"] = {
            "point": r4([0.0, edge_ym, edge_z]),
            "start": r4([0.0, edge_y0, edge_z]),
            "end": r4([0.0, edge_y1, edge_z]),
            "dir": [0, 0, 1],
            "planeNormal": [1, 0, 0],
            "kind": opts.get("edgeKind", "edge"),
            "doubleEdged": bool(opts.get("doubleEdged", False)),
        }
        parts["tip"] = {"point": r4([0.0, mx[1], 0.0]), "dir": [0, 1, 0]}
        parts["pommel"] = {"point": r4([0.0, mn[1], 0.0]), "dir": [0, -1, 0]}

    elif category in ("pistol", "longarm"):
        py = float(opts.get("primaryY", -0.018))
        pz = float(opts.get("primaryZ", -0.012))
        rear, front, bore_z = barrel_lines(points, float(mx[1]))
        grip_axis, half = [0, 1, 0], 0.017
        if "handleAt" in opts:
            (py, pz), along, half = handle_line(glb, opts["handleAt"])
            grip_axis = r4([0.0, *along])
            # The hand closes round this point, so one up the handle's back leaves room for the web of the thumb.
            py, pz = np.array([py, pz]) + opts.get("web", 0.0) * np.array([-along[1], along[0]])
        parts["primaryGrip"] = {
            "point": r4([0.0, py, pz]),
            "axis": grip_axis,
            "facing": [0, 0, -1],
            "radiusM": round(half, 4),
            "lengthM": 0.11,
        }
        parts["muzzle"] = {
            "point": r4([0.0, mx[1], bore_z]),
            "dir": [0, 1, 0],
            "up": [0, 0, 1],
        }
        parts["sights"] = {
            "rear": r4([0.0, rear[1], rear[2]]),
            "front": r4([0.0, front[1], front[2]]),
            "up": [0, 0, 1],
        }
        if "bone_trigger" in bones:
            tp = bones["bone_trigger"]
            parts["trigger"] = {"point": r4(tp), "dir": [0, -1, 0]}
        else:
            parts["trigger"] = {"point": r4([0.0, 0.06, -0.015]), "dir": [0, -1, 0]}

        if category == "longarm" or "offHandY" in opts:
            oy = float(opts.get("offHandY", 0.28))
            oz = float(opts.get("offHandZ", 0.008))
            parts["offHand"] = {
                "point": r4([0.0, oy, oz]),
                "surfacePoint": r4([0.0, oy, oz - 0.020]),
                "axis": [0, 1, 0],
                "normal": [0, 0, -1],
                "mode": "cradle",
                "halfWidthM": 0.018,
                "halfHeightM": 0.022,
            }
        if category == "longarm":
            parts["buttstock"] = {"point": r4([0.0, mn[1], -0.02]), "dir": [0, -1, 0]}

        # Reload / breech landmarks & articulated movingParts from actual GLB bones
        custom: dict = {}
        if "bone_breech_block" in bones:
            bp = bones["bone_breech_block"]
            parts["breech"] = {"point": r4(bp), "dir": [0, 0, 1], "node": "bone_breech_block"}
            moving["breech"] = {
                "node": "bone_breech_block",
                "kind": "slide",
                "axis": [0, 0, -1],
                "range": [0, 0.032],
                "rest": 0,
            }
        if "bone_breech_lever" in bones:
            lp = bones["bone_breech_lever"]
            moving["lever"] = {
                "node": "bone_breech_lever",
                "kind": "hinge",
                "pivot": r4(lp),
                "axis": [1, 0, 0],
                "range": [0, -68],
                "rest": 0,
                "gripPoint": r4([0.0, lp[1] - 0.04, lp[2] - 0.03]),
                "gripMode": "wrap",
            }
        if "bone_cylinder" in bones:
            cp = bones["bone_cylinder"]
            parts["loadingGate"] = {"point": r4([0.02, cp[1], cp[2]]), "dir": [1, 0, 0], "node": "bone_cylinder"}
            moving["cylinder"] = {
                "node": "bone_cylinder",
                "kind": "rotate",
                "pivot": r4(cp),
                "axis": [0, 1, 0],
                "range": [0, 60],
                "rest": 0,
            }
        if "bone_loading_lever" in bones:
            llp = bones["bone_loading_lever"]
            moving["loading_lever"] = {
                "node": "bone_loading_lever",
                "kind": "hinge",
                "pivot": r4(llp),
                "axis": [1, 0, 0],
                "range": [0, -75],
                "rest": 0,
                "gripPoint": r4([0.0, llp[1] - 0.05, llp[2] - 0.018]),
                "gripMode": "wrap",
            }
        if "bone_hammer" in bones:
            hp = bones["bone_hammer"]
            moving["hammer"] = {
                "node": "bone_hammer",
                "kind": "hinge",
                "pivot": r4(hp),
                "axis": [1, 0, 0],
                "range": [0, -48],
                "rest": 0,
            }
        if "bone_hammer_l" in bones:
            hlp = bones["bone_hammer_l"]
            moving["hammer_l"] = {
                "node": "bone_hammer_l",
                "kind": "hinge",
                "pivot": r4(hlp),
                "axis": [1, 0, 0],
                "range": [0, -48],
                "rest": 0,
            }
        if "bone_frizzen" in bones:
            fp = bones["bone_frizzen"]
            moving["frizzen"] = {
                "node": "bone_frizzen",
                "kind": "hinge",
                "pivot": r4(fp),
                "axis": [1, 0, 0],
                "range": [0, 62],
                "rest": 0,
            }
        if "bone_trigger" in bones:
            tp = bones["bone_trigger"]
            moving["trigger"] = {
                "node": "bone_trigger",
                "kind": "trigger",
                "pivot": r4(tp),
                "axis": [1, 0, 0],
                "range": [0, 22],
                "rest": 0,
            }
        if "bone_ramrod" in bones:
            rp = bones["bone_ramrod"]
            parts["reload"] = {"point": r4([0.0, mx[1], bore_z]), "dir": [0, -1, 0], "node": "bone_ramrod"}
            moving["ramrod"] = {
                "node": "bone_ramrod",
                "kind": "slide",
                "axis": [0, 1, 0],
                "range": [0, round(float(min(0.45, mx[1] * 0.65)), 3)],
                "rest": 0,
            }
        if "bone_spring_bayonet" in bones:
            sbp = bones["bone_spring_bayonet"]
            moving["bayonet"] = {
                "node": "bone_spring_bayonet",
                "kind": "hinge",
                "pivot": r4(sbp),
                "axis": [1, 0, 0],
                "range": [0, 175],
                "rest": 0,
            }
        if "bone_bayonet" in bones:
            custom["bayonetMount"] = {"point": r4(bones["bone_bayonet"]), "dir": [0, 1, 0], "node": "bone_bayonet", "label": "Bayonet Mount"}
        if "bone_stock" in bones:
            custom["stockMount"] = {"point": r4(bones["bone_stock"]), "dir": [0, -1, 0], "node": "bone_stock", "label": "Detachable Stock Mount"}
        if custom:
            parts["custom"] = custom

    else:
        # Off-hand utilities, loading gear, fieldcraft, camp & apothecary items
        center = 0.5 * (mn + mx)
        grip_pt = np.array([0.0, 0.0, 0.0])
        if item_id == "bullseye_lantern" and "lantern_rear_grip" in node_bounds:
            grip_pt = node_bounds["lantern_rear_grip"][2]
        parts["primaryGrip"] = {
            "point": r4(grip_pt),
            "axis": [0, 1, 0],
            "facing": [0, 0, 1],
            "radiusM": round(float(max(0.012, min(0.035, 0.5 * (mx[0] - mn[0])))), 4),
            "lengthM": round(float(max(0.06, min(0.16, mx[1] - mn[1]))), 4),
        }
        parts["tip"] = {"point": r4([center[0], mx[1], center[2]]), "dir": [0, 1, 0]}

    meta: dict = {
        "schema": "asset-studio.weapon-rig/1",
        "id": item_id,
        "weapon": f"{item_id}.glb",
        "recipe": recipe,
        "side": side,
        "parts": parts,
    }
    if moving:
        meta["movingParts"] = moving
    return meta


def solve_one(studio: str, entry: tuple[str, str, str, str, dict], render_proof: bool, character: Path = CHAR_GLB) -> dict:
    item_id, category, recipe, side, opts = entry
    glb = HELD_DIR / f"{item_id}.glb"
    out_rig = RIGS_DIR / f"{item_id}.weapon-rig.json"
    meta = build_meta(item_id, category, recipe, side, opts)

    with tempfile.TemporaryDirectory() as td:
        meta_path = Path(td) / f"{item_id}.meta.json"
        meta_path.write_text(json.dumps(meta, indent=2))

        cmd = [
            studio, "motion", "grip", str(glb),
            "--recipe", recipe,
            "--hand", side,
            "--rig-glb", str(character),
            "--weapon-scale", str(opts.get("fpScale", FIRST_PERSON_SCALE.get(category, 1.0))),
            "--weapon-rig", str(meta_path),
            "--out-weapon-rig", str(out_rig),
            "--json",
        ]
        if category in ("pistol", "longarm"):
            cmd.extend(["--muzzle-axis", "+Y"])
            if "handleAt" in opts:  # The measured handle, held where `slide` says and not up against the guard.
                axis = ",".join(str(v) for v in meta["parts"]["primaryGrip"]["axis"])
                cmd.extend(["--handle-axis", axis, "--stop", "mid"])
        else:
            cmd.extend(["--handle-axis", opts.get("handleAxis", "+Y")])
        if "slide" in opts:  # Metres along the handle, where the seating rule stops short of the grip.
            cmd.extend(["--slide", str(opts["slide"])])
        if "pitch" in opts:
            cmd.extend(["--pitch", str(opts["pitch"])])

        if render_proof:
            PROOFS_DIR.mkdir(parents=True, exist_ok=True)
            cmd.extend(["--proof", str(PROOFS_DIR / f"{item_id}_grip.png"), "--weapon-gizmos"])

        res = subprocess.run(cmd, capture_output=True, text=True)
        if res.returncode != 0:
            return {"id": item_id, "ok": False, "error": (res.stderr or res.stdout)[:400]}

        rig = json.loads(out_rig.read_text())
        # Ensure authored parts & movingParts are authoritative and clean up any spurious auto-detected extras
        rig["id"] = item_id
        rig["weapon"] = f"{item_id}.glb"
        if "offHand" not in meta["parts"]:
            rig.get("parts", {}).pop("offHand", None)
        if category == "offhand" and item_id != "straight_razor":
            rig.get("parts", {}).pop("cuttingEdge", None)
        if "movingParts" in meta:
            rig["movingParts"] = meta["movingParts"]
        else:
            rig.pop("movingParts", None)
        out_rig.write_text(json.dumps(rig, indent=2) + "\n")

        fit = rig.get("fit", {})
        return {
            "id": item_id,
            "ok": True,
            "score": fit.get("score"),
            "touching": fit.get("touchingCount"),
            "palmGapMm": fit.get("palmGapMm"),
            "maxPenMm": fit.get("maxPenetrationMm"),
            "open": fit.get("openFingers"),
            "parts": sorted(rig.get("parts", {}).keys()),
            "movingParts": sorted(rig.get("movingParts", {}).keys()),
        }


def main() -> None:
    ap = argparse.ArgumentParser(description=__doc__)
    ap.add_argument("--pilot", action="store_true", help="Only run the 7 representative pilot items with proof sheets.")
    ap.add_argument("--proofs", action="store_true", help="Render 4-angle --weapon-gizmos proof sheets for pilot items.")
    ap.add_argument("--all-proofs", action="store_true", help="Render proof sheets for every item.")
    ap.add_argument("--only", nargs="*", help="Only solve specific item IDs.")
    ap.add_argument("--workers", type=int, default=4)
    ap.add_argument("--character", type=Path, default=CHAR_GLB, help="Arms GLB whose hand the grips are solved on.")
    args = ap.parse_args()

    studio = find_studio()
    RIGS_DIR.mkdir(parents=True, exist_ok=True)

    selected = ITEMS
    if args.only:
        want = set(args.only)
        selected = [e for e in ITEMS if e[0] in want]
    elif args.pilot:
        selected = [e for e in ITEMS if e[0] in PILOT_IDS]

    results = []
    with concurrent.futures.ThreadPoolExecutor(max_workers=max(1, args.workers)) as ex:
        futs = [
            ex.submit(solve_one, studio, e, args.all_proofs or (args.proofs and e[0] in PILOT_IDS) or args.pilot, args.character)
            for e in selected
        ]
        for fut in concurrent.futures.as_completed(futs):
            r = fut.result()
            results.append(r)
            status = "OK " if r["ok"] else "ERR"
            if r["ok"]:
                print(f"{status} {r['id']:24s} score={r['score']} touch={r['touching']}/5 gap={r['palmGapMm']}mm pen={r['maxPenMm']}mm open={r['open']}", flush=True)
            else:
                print(f"{status} {r['id']:24s} {r['error']}", flush=True)

    failed = [r for r in results if not r["ok"]]
    print(f"\nSolved {len(results) - len(failed)}/{len(results)} weapon-rig/1 sidecars into {RIGS_DIR}")
    if failed:
        raise SystemExit(1)


if __name__ == "__main__":
    main()
