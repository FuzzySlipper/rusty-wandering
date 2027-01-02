#!/usr/bin/env python3
"""Generate 3D-projected, pixel-crisp 19th-century painted glove `body_skin` layers
for the MPFB2 canonical skin atlas (`content/game/people/parahuman/overlay/faces/body_skin/`).

Projects the exact 3D hand + wrist triangles of the Traveler's Parahuman body onto a
256x256 pixel-art raster (upscaled nearest to 512x512) using exact 3D bone weights,
surface normals, knuckle joint distances, and wrist coordinates so every stitched seam,
dorsal pintuck rib, palm reinforcement patch, wrist cuff hem, and fingerless cut-edge
aligns millimeter-accurately with zero geometry or clearance bloat.
"""

from __future__ import annotations

import hashlib
import json
import math
import os
import struct
import subprocess
import tempfile
from pathlib import Path

import numpy as np
from PIL import Image

REPO_ROOT = Path(__file__).resolve().parents[3]
TRAVELER = REPO_ROOT / "authoring/specs/arms/arms.json"
PARAHUMAN = Path(os.environ.get("RUSTY_PARAHUMAN") or REPO_ROOT.parent / "rusty-parahuman")
OVERLAY_DIR = REPO_ROOT / "content" / "game" / "people" / "parahuman" / "overlay"
BODY_SKIN_DIR = OVERLAY_DIR / "faces" / "body_skin"
FACES_INDEX = OVERLAY_DIR / "faces" / "index.json"
OVERLAY_MANIFEST = OVERLAY_DIR / "manifest.json"

BAYER4 = np.array([
    [0, 8, 2, 10],
    [12, 4, 14, 6],
    [3, 11, 1, 9],
    [15, 7, 13, 5],
], dtype=np.float32) / 16.0 - 0.5


def read_glb(path: Path) -> tuple[dict, bytes]:
    b = path.read_bytes()
    jlen = struct.unpack("<I", b[12:16])[0]
    g = json.loads(b[20 : 20 + jlen])
    boff = 20 + jlen
    blen = struct.unpack("<I", b[boff : boff + 4])[0]
    bd = b[boff + 8 : boff + 8 + blen]
    return g, bd


def read_acc(g: dict, bd: bytes, idx: int) -> np.ndarray:
    acc = g["accessors"][idx]
    bv = g["bufferViews"][acc["bufferView"]]
    off = bv.get("byteOffset", 0) + acc.get("byteOffset", 0)
    dt = {5121: np.uint8, 5123: np.uint16, 5125: np.uint32, 5126: np.float32}[acc["componentType"]]
    nc = {"SCALAR": 1, "VEC2": 2, "VEC3": 3, "VEC4": 4}[acc["type"]]
    arr = np.frombuffer(bd, dtype=dt, count=acc["count"] * nc, offset=off)
    return arr.reshape(acc["count"], nc) if nc > 1 else arr


def q_to_mat(q) -> np.ndarray:
    qa = np.asarray(q, dtype=np.float64)
    x, y, z, w = qa / max(float(np.linalg.norm(qa)), 1e-12)
    return np.array([
        [1 - 2 * (y * y + z * z), 2 * (x * y - z * w), 2 * (x * z + y * w)],
        [2 * (x * y + z * w), 1 - 2 * (x * x + z * z), 2 * (y * z - x * w)],
        [2 * (x * z - y * w), 2 * (y * z + x * w), 1 - 2 * (x * x + y * y)],
    ], dtype=np.float64)


def trs_mat(n: dict) -> np.ndarray:
    M = np.eye(4)
    M[:3, :3] = q_to_mat(n.get("rotation", [0, 0, 0, 1])) * np.asarray(n.get("scale", [1, 1, 1]), dtype=np.float64)[None, :]
    M[:3, 3] = n.get("translation", [0, 0, 0])
    return M


def traveler_body() -> tuple[dict, bytes]:
    """The Traveler's whole body, its skin on the canonical atlas. The arms the game draws have a sheet of their own."""
    tool = next((p for kind in ("release", "debug") if (p := PARAHUMAN / f"target/{kind}/parahuman").is_file()), None)
    if not tool:
        raise SystemExit(f"No parahuman command in {PARAHUMAN}/target: run `cargo build --release` there, or set RUSTY_PARAHUMAN.")
    with tempfile.TemporaryDirectory() as td:
        recipe, body = Path(td) / "body.json", Path(td) / "body.glb"
        recipe.write_text(json.dumps(json.loads(TRAVELER.read_text())["base"]))
        subprocess.run([tool, "export", PARAHUMAN / "data", recipe, body, "--headless", "--profile", "first-person"], check=True, stdout=subprocess.DEVNULL)
        return read_glb(body)


def build_hand_uv_fields(size: int = 256) -> dict[str, np.ndarray]:
    """Rasterize exact 3D hand + wrist-cuff attributes into canonical UV space."""
    g, bd = traveler_body()
    nodes = g["nodes"]
    par = {c: i for i, n in enumerate(nodes) for c in n.get("children", [])}
    nidx = {n.get("name"): i for i, n in enumerate(nodes) if n.get("name")}
    skin = g["skins"][0]
    jnames = [nodes[j].get("name") or "" for j in skin["joints"]]

    W_rest: dict[int, np.ndarray] = {}
    def gw(i: int) -> np.ndarray:
        if i not in W_rest:
            M = trs_mat(nodes[i])
            if i in par:
                M = gw(par[i]) @ M
            W_rest[i] = M
        return W_rest[i]

    # Build canonical local frames for left & right hands in rest pose:
    # +F = wrist -> middle knuckle (along hand length)
    # +T = pinky -> index (across hand toward thumb)
    # +N = inner palm normal (facing out of palm)
    hand_frames: dict[str, dict] = {}
    for side in ("l", "r"):
        p_w = gw(nidx[f"hand_{side}"])[:3, 3]
        p_mid = gw(nidx[f"middle_01_{side}"])[:3, 3]
        p_idx = gw(nidx[f"index_01_{side}"])[:3, 3]
        p_pnk = gw(nidx[f"pinky_01_{side}"])[:3, 3]
        p_rng = gw(nidx[f"ring_01_{side}"])[:3, 3]
        p_th1 = gw(nidx[f"thumb_01_{side}"])[:3, 3]
        p_th2 = gw(nidx[f"thumb_02_{side}"])[:3, 3]

        f_ax = p_mid - p_w
        f_len = float(np.linalg.norm(f_ax))
        f_ax = f_ax / f_len
        t_ax = p_idx - p_pnk
        t_ax = t_ax - f_ax * float(np.dot(t_ax, f_ax))
        t_ax /= float(np.linalg.norm(t_ax))
        # Cross product gives palm normal (sign verified on left: -cross(T, F); right is mirrored: +cross(T, F))
        n_ax = (-np.cross(t_ax, f_ax)) if side == "l" else np.cross(t_ax, f_ax)
        n_ax /= float(np.linalg.norm(n_ax))
        # Re-orthogonalize t_ax against n_ax and f_ax without ever flipping f_ax!
        t_ax = t_ax - n_ax * float(np.dot(t_ax, n_ax)) - f_ax * float(np.dot(t_ax, f_ax))
        t_ax /= float(np.linalg.norm(t_ax))
        assert float(np.dot(f_ax, p_mid - p_w)) > 0.0

        # Collect key 3D joint positions for knuckle / finger-crease shading
        mcp_pts = np.array([
            gw(nidx[f"{fn}_01_{side}"])[:3, 3]
            for fn in ("index", "middle", "ring", "pinky")
        ])
        pip_pts = np.array([
            gw(nidx[f"{fn}_02_{side}"])[:3, 3]
            for fn in ("index", "middle", "ring", "pinky", "thumb")
        ])
        dip_pts = np.array([
            gw(nidx[f"{fn}_03_{side}"])[:3, 3]
            for fn in ("index", "middle", "ring", "pinky", "thumb")
        ])
        # Dorsal metacarpal rib lines (wrist toward index, middle, ring knuckles)
        rib_t_coords = [
            float(np.dot(pt - p_w, t_ax))
            for pt in (p_idx, p_mid, p_rng)
        ]

        hand_frames[side] = {
            "wrist": p_w,
            "f_ax": f_ax,
            "t_ax": t_ax,
            "n_ax": n_ax,
            "f_len": f_len,
            "mcp": mcp_pts,
            "pip": pip_pts,
            "dip": dip_pts,
            "thumb1": p_th1,
            "thumb2": p_th2,
            "ribs_t": rib_t_coords,
        }

    # Find skin primitive
    skin_prim = None
    for m in g["meshes"]:
        for p in m["primitives"]:
            if g["materials"][p["material"]].get("name") == "skin":
                skin_prim = p
                break
    assert skin_prim is not None

    pos = read_acc(g, bd, skin_prim["attributes"]["POSITION"]).astype(np.float64)
    nrm = read_acc(g, bd, skin_prim["attributes"]["NORMAL"]).astype(np.float64)
    uv = read_acc(g, bd, skin_prim["attributes"]["TEXCOORD_0"]).astype(np.float64)
    j0 = read_acc(g, bd, skin_prim["attributes"]["JOINTS_0"])
    w0 = read_acc(g, bd, skin_prim["attributes"]["WEIGHTS_0"]).astype(np.float64)
    idx = read_acc(g, bd, skin_prim["indices"]).reshape(-1, 3)

    # Compute per-vertex hand weight and fingertip weight
    hand_w = {"l": np.zeros(len(pos)), "r": np.zeros(len(pos))}
    fore_w = {"l": np.zeros(len(pos)), "r": np.zeros(len(pos))}
    tip_w = np.zeros(len(pos))      # distal/mid phalanx weight (for fingerless glove cutoff!)
    finger_w = np.zeros(len(pos))   # any finger phalanx weight
    thumb_w = np.zeros(len(pos))

    for k in range(4):
        jk = j0[:, k]
        wk = w0[:, k]
        for ji, jn in enumerate(jnames):
            m = (jk == ji)
            if not np.any(m):
                continue
            for side in ("l", "r"):
                if jn.endswith(f"_{side}"):
                    if any(tok in jn for tok in ("hand_", "thumb_", "index_", "middle_", "ring_", "pinky_")):
                        hand_w[side][m] += wk[m]
                    if "lowerarm" in jn:
                        fore_w[side][m] += wk[m]
            if any(tok in jn for tok in ("_02_", "_03_")):
                tip_w[m] += wk[m]
            if any(tok in jn for tok in ("thumb_", "index_", "middle_", "ring_", "pinky_")):
                finger_w[m] += wk[m]
            if "thumb_" in jn:
                thumb_w[m] += wk[m]

    # Precompute per-vertex hand-local scalar attributes for triangles belonging to L or R hand + wrist cuff
    v_side = np.full(len(pos), -1, dtype=np.int8)  # 0=L, 1=R
    v_along = np.zeros(len(pos))      # metres along hand from wrist (+ toward fingertips, - up forearm)
    v_across = np.zeros(len(pos))     # metres across palm (+ toward thumb/index, - toward pinky)
    v_palm_dot = np.zeros(len(pos))   # +1 inner palm, -1 dorsal back-of-hand
    v_mcp_dist = np.full(len(pos), 1.0)
    v_pip_dist = np.full(len(pos), 1.0)
    v_dip_dist = np.full(len(pos), 1.0)
    v_rib_dist = np.full(len(pos), 1.0)
    v_cut_prog = np.zeros(len(pos))   # fingerless cut progress: < 0 inside glove, > 0 exposed fingertip

    for si, side in enumerate(("l", "r")):
        fr = hand_frames[side]
        # Include enough lower arm for the glove to tuck into the chosen sleeve.
        rel = pos - fr["wrist"][None, :]
        along = rel @ fr["f_ax"]
        across = rel @ fr["t_ax"]
        # Strictly exclude feet/body by requiring arm/hand weight AND 3D proximity to wrist/hand
        dist_w = np.linalg.norm(rel, axis=1)
        is_c = ((hand_w[side] > 0.05) | ((fore_w[side] > 0.05) & (along > -0.055))) & (dist_w < 0.28)
        v_side[is_c] = si
        v_along[is_c] = along[is_c]
        v_across[is_c] = across[is_c]
        v_palm_dot[is_c] = nrm[is_c] @ fr["n_ax"]

        pts = pos[is_c]
        if len(pts):
            # Min 3D distance to MCP, PIP, DIP joints
            v_mcp_dist[is_c] = np.linalg.norm(pts[:, None, :] - fr["mcp"][None, :, :], axis=2).min(axis=1)
            v_pip_dist[is_c] = np.linalg.norm(pts[:, None, :] - fr["pip"][None, :, :], axis=2).min(axis=1)
            v_dip_dist[is_c] = np.linalg.norm(pts[:, None, :] - fr["dip"][None, :, :], axis=2).min(axis=1)
            # Distance to 3 dorsal pintuck ribs (index, middle, ring metacarpals)
            rdist = np.min(np.abs(across[is_c, None] - np.array(fr["ribs_t"])[None, :]), axis=1)
            v_rib_dist[is_c] = rdist
            # Fingerless cutoff: expose fingers slightly past the PIP joint (middle_02/index_02/etc.)
            # and thumb slightly past thumb_02!
            # Compute signed progress past PIP along each finger bone direction
            cut = np.full(len(pts), -0.05)
            # Four fingers: past MCP+2.2cm along f_ax
            # Thumb: past thumb_02 along thumb1->thumb2 direction
            th_dir = fr["thumb2"] - fr["thumb1"]
            th_dir /= float(np.linalg.norm(th_dir))
            th_prog = (pts - fr["thumb2"][None, :]) @ th_dir
            # Compare against MCP average + 0.022m (just past first finger joint so knuckles stay covered)
            # Per-finger exact cut: nearest MCP point, progress along f_ax from that MCP!
            nearest_mcp_i = np.argmin(np.linalg.norm(pts[:, None, :] - fr["mcp"][None, :, :], axis=2), axis=1)
            mcp_matched = fr["mcp"][nearest_mcp_i]
            f_prog = (pts - mcp_matched) @ fr["f_ax"] - 0.033
            is_th = thumb_w[is_c] > 0.35
            cut = np.where(is_th, th_prog - 0.015, f_prog)
            # Never cut the palm/back of hand itself
            cut = np.where(finger_w[is_c] < 0.20, -0.05, cut)
            v_cut_prog[is_c] = cut

    # Rasterize hand + cuff triangles into size x size UV buffers
    # Note: glTF V=0 is TOP of PNG image (confirmed by Traveler skin texture!).
    mask = np.zeros((size, size), dtype=bool)
    non_hand_mask = np.zeros((size, size), dtype=bool)
    f_along = np.zeros((size, size), dtype=np.float32)
    f_across = np.zeros((size, size), dtype=np.float32)
    f_palm = np.zeros((size, size), dtype=np.float32)
    f_mcp = np.ones((size, size), dtype=np.float32)
    f_pip = np.ones((size, size), dtype=np.float32)
    f_dip = np.ones((size, size), dtype=np.float32)
    f_rib = np.ones((size, size), dtype=np.float32)
    f_finger = np.zeros((size, size), dtype=np.float32)
    f_thumb = np.zeros((size, size), dtype=np.float32)
    f_cut = np.full((size, size), -0.05, dtype=np.float32)
    f_side = np.full((size, size), -1, dtype=np.int8)

    uv_px = uv * (size - 1)

    for tri in idx:
        i0, i1, i2 = int(tri[0]), int(tri[1]), int(tri[2])
        s0, s1, s2 = v_side[i0], v_side[i1], v_side[i2]
        is_hand_tri = (s0 >= 0) and (s1 >= 0) and (s2 >= 0) and (s0 == s1 == s2)
        p0, p1, p2 = uv_px[i0], uv_px[i1], uv_px[i2]
        x0 = max(0, int(math.floor(min(p0[0], p1[0], p2[0]))))
        x1 = min(size - 1, int(math.ceil(max(p0[0], p1[0], p2[0]))))
        y0 = max(0, int(math.floor(min(p0[1], p1[1], p2[1]))))
        y1 = min(size - 1, int(math.ceil(max(p0[1], p1[1], p2[1]))))
        if x1 < x0 or y1 < y0:
            continue
        denom = (p1[1] - p2[1]) * (p0[0] - p2[0]) + (p2[0] - p1[0]) * (p0[1] - p2[1])
        if abs(denom) < 1e-8:
            continue
        xs = np.arange(x0, x1 + 1, dtype=np.float64)[None, :]
        ys = np.arange(y0, y1 + 1, dtype=np.float64)[:, None]
        l0 = ((p1[1] - p2[1]) * (xs - p2[0]) + (p2[0] - p1[0]) * (ys - p2[1])) / denom
        l1 = ((p2[1] - p0[1]) * (xs - p2[0]) + (p0[0] - p2[0]) * (ys - p2[1])) / denom
        l2 = 1.0 - l0 - l1
        inside = (l0 >= -1e-4) & (l1 >= -1e-4) & (l2 >= -1e-4)
        if not np.any(inside):
            continue
        yy, xx = np.where(inside)
        gy = y0 + yy
        gx = x0 + xx
        if not is_hand_tri:
            non_hand_mask[gy, gx] = True
            continue
        a0, a1, a2 = l0[yy, xx], l1[yy, xx], l2[yy, xx]
        mask[gy, gx] = True
        f_side[gy, gx] = s0
        f_along[gy, gx] = a0 * v_along[i0] + a1 * v_along[i1] + a2 * v_along[i2]
        f_across[gy, gx] = a0 * v_across[i0] + a1 * v_across[i1] + a2 * v_across[i2]
        f_palm[gy, gx] = a0 * v_palm_dot[i0] + a1 * v_palm_dot[i1] + a2 * v_palm_dot[i2]
        f_mcp[gy, gx] = a0 * v_mcp_dist[i0] + a1 * v_mcp_dist[i1] + a2 * v_mcp_dist[i2]
        f_pip[gy, gx] = a0 * v_pip_dist[i0] + a1 * v_pip_dist[i1] + a2 * v_pip_dist[i2]
        f_dip[gy, gx] = a0 * v_dip_dist[i0] + a1 * v_dip_dist[i1] + a2 * v_dip_dist[i2]
        f_rib[gy, gx] = a0 * v_rib_dist[i0] + a1 * v_rib_dist[i1] + a2 * v_rib_dist[i2]
        f_finger[gy, gx] = a0 * finger_w[i0] + a1 * finger_w[i1] + a2 * finger_w[i2]
        f_thumb[gy, gx] = a0 * thumb_w[i0] + a1 * thumb_w[i1] + a2 * thumb_w[i2]
        f_cut[gy, gx] = a0 * v_cut_prog[i0] + a1 * v_cut_prog[i1] + a2 * v_cut_prog[i2]

    # Dilate hand fields by 3 texels into empty gutter space ONLY (never into non_hand_mask!)
    fields = {
        "along": f_along, "across": f_across, "palm": f_palm,
        "mcp": f_mcp, "pip": f_pip, "dip": f_dip, "rib": f_rib,
        "finger": f_finger, "thumb": f_thumb, "cut": f_cut,
    }
    cur_mask = mask.copy()
    for _ in range(3):
        new_mask = cur_mask.copy()
        for dy, dx in ((-1, 0), (1, 0), (0, -1), (0, 1)):
            shifted = np.zeros_like(cur_mask)
            sy0, sy1 = max(0, -dy), size - max(0, dy)
            sx0, sx1 = max(0, -dx), size - max(0, dx)
            ty0, ty1 = max(0, dy), size - max(0, -dy)
            tx0, tx1 = max(0, dx), size - max(0, -dx)
            shifted[ty0:ty1, tx0:tx1] = cur_mask[sy0:sy1, sx0:sx1]
            fill = shifted & (~new_mask) & (~non_hand_mask)
            if np.any(fill):
                new_mask |= fill
                fy, fx = np.where(fill)
                for arr in fields.values():
                    arr[fy, fx] = arr[fy - dy, fx - dx]
        cur_mask = new_mask

    fields["mask"] = cur_mask
    return fields


def paint_glove_variant(fields: dict[str, np.ndarray], style: str) -> Image.Image:
    """Synthesize a crisp 256x256 Vagrant Story pixel-art grayscale tint-alpha glove map,
    upscaled nearest-neighbor to 512x512."""
    mask = fields["mask"]
    H, W = mask.shape
    along = fields["along"]
    across = fields["across"]
    palm = fields["palm"]
    mcp = fields["mcp"]
    pip = fields["pip"]
    dip = fields["dip"]
    rib = fields["rib"]
    finger = fields["finger"]
    thumb = fields["thumb"]
    cut = fields["cut"]

    # Deterministic fine leather pebble noise (seeded so builds are bit-identical)
    rng = np.random.default_rng(184401 if style == "leather" else (184402 if style == "buckskin" else 184403))
    grain = rng.normal(0.0, 1.0, (H, W)).astype(np.float32)
    bayer = np.tile(BAYER4, (H // 4, W // 4))

    # Cuff extends 3.6 cm up the wrist so it tucks cleanly inside bent coat/shirt sleeves with zero bare-wrist gap
    cuff_start = -0.036
    in_glove = mask & (along >= cuff_start)
    if style == "fingerless":
        in_glove = in_glove & (cut <= 0.002)

    # Base luminance value in [0..1] (multiplied by defaultTint / bodySkinColor in tint-alpha mode!)
    # Aim for high contrast Vagrant Story lighting: midtone ~0.78, bright knuckle/rib highlights ~0.98,
    # deep stitched creases & finger webs ~0.32..0.44 so every contour reads crisply in FPS!
    val = np.full((H, W), 0.78, dtype=np.float32)

    # 1. Directional form shading: dorsal (back of hand) catches top light brighter; palm is deeper worn leather
    dorsal_w = np.clip(-palm, 0.0, 1.0)
    palmar_w = np.clip(palm, 0.0, 1.0)
    side_w = 1.0 - np.abs(palm)  # side edges of fingers/hand (gussets & seams!)

    val += 0.08 * dorsal_w - 0.10 * palmar_w

    # 2. Knuckle & finger-joint shading (bright worn leather ridge right over knuckles, dark fold crease beside it)
    knuckle_hi = np.exp(-((mcp / 0.014) ** 2)) * 0.16 * (0.35 + 0.65 * dorsal_w)
    pip_hi = np.exp(-((pip / 0.010) ** 2)) * 0.12 * (0.35 + 0.65 * dorsal_w)
    dip_hi = np.exp(-((dip / 0.009) ** 2)) * 0.08 * (0.35 + 0.65 * dorsal_w)
    # Palmar flexion creases across MCP & PIP underside
    palm_crease = (
        np.exp(-(((mcp - 0.006) / 0.005) ** 2)) * 0.22 * palmar_w
        + np.exp(-(((pip - 0.003) / 0.004) ** 2)) * 0.20 * palmar_w
        + np.exp(-(((along - 0.055) / 0.007) ** 2)) * 0.14 * palmar_w * (1.0 - finger)
    )
    val += knuckle_hi + pip_hi + dip_hi - palm_crease

    # 3. Side-gusset & finger-web dark Vagrant Story ink seam along finger sides (separates low-poly fingers!)
    finger_seam = side_w * np.clip(finger * 1.4, 0.0, 1.0) * 0.22
    val -= finger_seam

    # 4. Style-specific 19th-century tailoring details
    if style == "leather":
        # Classic 19th-century riding/driving glove: 3 crisp raised dorsal pintuck ribs!
        in_rib_zone = (along > 0.014) & (along < 0.082) & (dorsal_w > 0.35) & (thumb < 0.35)
        rib_center = np.exp(-((rib / 0.0022) ** 2)) * in_rib_zone
        rib_groove = np.exp(-(((np.abs(rib) - 0.0040) / 0.0018) ** 2)) * in_rib_zone
        val += 0.18 * rib_center - 0.28 * rib_groove

        # Subtle sheen & fine calfskin grain
        val += grain * 0.030

        # Stitched cuff piping at wrist edge (along in [-0.036..-0.010])
        cuff_band = (along >= cuff_start) & (along < -0.008)
        cuff_seam = np.exp(-(((along + 0.008) / 0.0024) ** 2))
        cuff_edge = (along < cuff_start + 0.0050)
        val = np.where(cuff_band, val * 0.86, val)
        val -= 0.34 * cuff_seam
        val = np.where(cuff_edge, val * 0.65, val)

    elif style == "buckskin":
        # Frontier buckskin work glove: heavier matte suede grain + reinforced darker palm/thumb patch
        val += grain * 0.055

        # Reinforced palm wear patch (covers central palm + thumb crotch where stock/reins rub!)
        palm_dist = np.sqrt(((along - 0.054) / 0.036) ** 2 + ((across - 0.006) / 0.034) ** 2)
        in_patch = (palmar_w > 0.25) & (palm_dist < 1.0) & (along > 0.012)
        patch_edge = (palmar_w > 0.20) & (np.abs(palm_dist - 1.0) < 0.09) & (along > 0.010)
        val = np.where(in_patch, val * 0.78 - 0.04, val)
        # Dashed saddle-stitching around palm patch perimeter
        stitch_phase = ((np.floor((along + across) * 260).astype(np.int32)) & 1) == 0
        val = np.where(patch_edge & stitch_phase, 0.98, np.where(patch_edge, 0.30, val))

        # Back-of-hand knuckle strap band across MCP knuckles
        knuckle_strap = (dorsal_w > 0.35) & (along > 0.068) & (along < 0.092) & (thumb < 0.35)
        strap_edge = (dorsal_w > 0.35) & ((np.abs(along - 0.068) < 0.0025) | (np.abs(along - 0.092) < 0.0025)) & (thumb < 0.35)
        val = np.where(knuckle_strap, val * 0.88 + 0.04, val)
        val = np.where(strap_edge, 0.32, val)

        # Whip-stitched heavier gauntlet cuff band at wrist
        cuff_band = (along >= cuff_start) & (along < 0.002)
        cuff_seam = np.exp(-(((along - 0.002) / 0.0024) ** 2))
        val = np.where(cuff_band, val * 0.82, val)
        val -= 0.32 * cuff_seam

    elif style == "fingerless":
        # Marksman / shooter's fingerless leather glove: ribbed dorsal leather + dark rolled cut hems
        in_rib_zone = (along > 0.014) & (along < 0.080) & (dorsal_w > 0.35) & (thumb < 0.35)
        rib_center = np.exp(-((rib / 0.0022) ** 2)) * in_rib_zone
        rib_groove = np.exp(-(((np.abs(rib) - 0.0040) / 0.0018) ** 2)) * in_rib_zone
        val += 0.16 * rib_center - 0.26 * rib_groove
        val += grain * 0.038

        # Reinforced darker palm grip pad
        palm_pad = (palmar_w > 0.30) & (along > 0.018) & (along < 0.085)
        val = np.where(palm_pad, val * 0.82, val)

        # Crisp dark rolled-leather cut hem right at each fingerless opening (cut in [-0.004..+0.002])
        cut_hem = (cut > -0.0045) & (cut <= 0.002)
        cut_stitch = (cut > -0.0075) & (cut <= -0.0045)
        stitch_dot = ((np.floor((across + along) * 320).astype(np.int32)) & 1) == 0
        val = np.where(cut_hem, 0.34, val)
        val = np.where(cut_stitch & stitch_dot, 0.96, val)

        # Stitched wrist strap band
        cuff_band = (along >= cuff_start) & (along < -0.002)
        cuff_seam = np.exp(-(((along + 0.002) / 0.0022) ** 2))
        val = np.where(cuff_band, val * 0.84, val)
        val -= 0.34 * cuff_seam

    # Subtle Bayer 4x4 10-step pixel-art quantization so gloves match our crisp 256px Amiga/Vagrant Story look
    val = np.clip(val + bayer * 0.065, 0.18, 1.0)
    steps = 10.0
    val_q = np.clip(np.round(val * steps) / steps, 0.18, 1.0)

    rgba = np.zeros((H, W, 4), dtype=np.uint8)
    lum = np.round(val_q * 255.0).astype(np.uint8)
    rgba[:, :, 0] = np.where(in_glove, lum, 0)
    rgba[:, :, 1] = np.where(in_glove, lum, 0)
    rgba[:, :, 2] = np.where(in_glove, lum, 0)
    rgba[:, :, 3] = np.where(in_glove, 255, 0)

    im_256 = Image.fromarray(rgba, mode="RGBA")
    return im_256.resize((512, 512), Image.Resampling.NEAREST)


def update_overlay_indices(entries: list[dict]) -> None:
    # 1. Update overlay/faces/index.json (replace existing entries with same slot+id)
    idx_doc = json.loads(FACES_INDEX.read_text())
    layers: list[dict] = idx_doc["layers"]
    for ent in entries:
        layers = [l for l in layers if not (l.get("slot") == ent["slot"] and l.get("id") == ent["id"])]
        layers.append(ent)
    idx_doc["layers"] = layers
    FACES_INDEX.write_text(json.dumps(idx_doc, indent=2) + "\n")

    # 2. Update overlay/manifest.json with accurate byte sizes & sha256 for added/updated files
    man = json.loads(OVERLAY_MANIFEST.read_text())
    files_by_path = {f["path"]: f for f in man["files"]}
    to_refresh = ["faces/index.json"] + [f"faces/{e['file']}" for e in entries]
    for rel in to_refresh:
        fp = OVERLAY_DIR / rel
        data = fp.read_bytes()
        files_by_path[rel] = {
            "path": rel,
            "bytes": len(data),
            "sha256": hashlib.sha256(data).hexdigest(),
            "kind": "index" if rel.endswith("index.json") else "asset",
        }
    man["files"] = [files_by_path[k] for k in sorted(files_by_path)]
    man["fileCount"] = len(man["files"])
    man["totalBytes"] = sum(f["bytes"] for f in man["files"])
    OVERLAY_MANIFEST.write_text(json.dumps(man, indent=2) + "\n")


def main() -> None:
    BODY_SKIN_DIR.mkdir(parents=True, exist_ok=True)
    fields = build_hand_uv_fields(size=256)
    print(f"Rasterized hand UV field: {int(fields['mask'].sum())} hand/cuff texels on 256x256 grid.")

    variants = [
        (
            "wy-gloves-leather",
            "leather",
            "Wandering Years Dark Leather Riding Gloves (19th-Century, Tintable)",
            "#6b4a36",
            ["wandering-years", "1840s", "gloves", "leather", "tintable", "amiga", "pixel"],
        ),
        (
            "wy-gloves-buckskin",
            "buckskin",
            "Wandering Years Weathered Buckskin Work Gloves (19th-Century, Tintable)",
            "#c4935a",
            ["wandering-years", "1840s", "gloves", "buckskin", "frontier", "tintable", "amiga", "pixel"],
        ),
        (
            "wy-gloves-fingerless",
            "fingerless",
            "Wandering Years Marksman Fingerless Leather Gloves (19th-Century, Tintable)",
            "#6b4c38",
            ["wandering-years", "1840s", "gloves", "fingerless", "shooter", "tintable", "amiga", "pixel"],
        ),
    ]

    entries: list[dict] = []
    for gid, style, label, default_tint, tags in variants:
        im = paint_glove_variant(fields, style)
        out_png = BODY_SKIN_DIR / f"{gid}.png"
        im.save(out_png)
        cov = int((np.array(im)[:, :, 3] > 0).sum())
        print(f"  Wrote {out_png.relative_to(REPO_ROOT)} ({out_png.stat().st_size} bytes, {cov} opaque px @ 512x512)")
        entries.append({
            "id": gid,
            "slot": "body_skin",
            "label": label,
            "file": f"body_skin/{gid}.png",
            "blendMode": "tint-alpha",
            "defaultTint": default_tint,
            "tags": tags,
            "source": "3d-projected-pixel-glove",
        })

    update_overlay_indices(entries)
    print("Updated overlay/faces/index.json and overlay/manifest.json.")


if __name__ == "__main__":
    main()
