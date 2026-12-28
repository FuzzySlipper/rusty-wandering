#!/usr/bin/env python3
"""Finish the rigged NB3 firearm masters for first person (NumPy, SciPy, Pillow).

    python3 -I authoring/tools/held/bake_firearm_texels.py [coach_gun ...] [--out-dir DIR]

Start from the unscaled batch GLBs under authoring/assets/held (assets-sync.sh pull).
The meshes are already unwrapped and painted. Fit the side hammers before laying
out the charts, retaining the original mechanical clips and sockets. Work at final size,
giving the near lockwork enough samples for a stepped, worn metal finish.
"""
import argparse
import io
import sys
from pathlib import Path

import numpy as np
from PIL import Image
from scipy.ndimage import distance_transform_edt, map_coordinates
from scipy.sparse import coo_matrix
from scipy.sparse.csgraph import connected_components

sys.path.insert(0, str(Path(__file__).resolve().parent))
from scale_firearms import (HELD_DIR, LONGARMS, LONGARM_SCALE, PISTOLS, PISTOL_SCALE,
                            REPO_ROOT, read_glb, scale_firearm, write_glb)

MASTERS = REPO_ROOT / "authoring/assets/held"
GUTTER = 2
# Texels per metre after scaling. A lock at the shoulder projects much
# larger than one at arm's length, even with the pistol's narrower FOV.
BODY_DENSITY = 368
LONGARM_LOCK_DENSITY = 640
PISTOL_LOCK_DENSITY = 440
STEEL = ("honed_steel", "forged_iron")
HUB_RADIUS = 0.014
SPUR_ROOT = 0.009
LONGARM_SPUR_HEIGHT = 0.074
# Cap percussion longarm full-cock travel so side hammers never swing inside the 50 mm first-person near plane
# during aimed hold or recoil while keeping full-cock clearly distinct from half-cock idle (-22..-24 deg).
LONGARM_PERCUSSION_MAX_COCK_DEG = 36.0


def fit_side_hammer(points, normals, pivot, flintlock, pistol):
    """Shorten the high arch and the thumb spur, keeping the axle and striking edge fixed.

    Coordinates are in metres from the hinge, +Y down the barrel and +Z up.
    Both halves of a double gun use the same profile. The three centre hammers
    also serve as rear sights, so they keep their measured outline.
    """
    local = points - pivot
    # The lower edge of the forward cup meets the cap. The flintlock has
    # several meshes sharing the hinge, with the flint ahead of the jaws.
    if flintlock:
        contact = 0.078 if pistol else 0.069
        rise = 0.14 if pistol else 0.21
    else:
        nose = local[local[:, 1] == local[:, 1].max()]
        contact = nose[:, 2].min()
        rise = 0.13 if pistol else 0.18
        trim = 0.30 if pistol else 0.60
        # Roll the long gun's thumb spur down towards the arch. A tall
        # upturned end swings back through the bottom of the aimed view.
        reach = max(-local[:, 1].min() - SPUR_ROOT, 0.0)
        peak = local[:, 2].max()
        slope = 0.18 * trim
        if not pistol and reach:
            excess = peak - rise * (peak - HUB_RADIUS) - LONGARM_SPUR_HEIGHT
            slope = max(slope, excess / reach)

    def profile(local):
        x, y, z = local.T
        above_boss = np.maximum(z - HUB_RADIUS, 0)
        crown = np.maximum(z - contact, 0)
        if flintlock:
            # Bring the screw and swan neck down together. Fade to zero at
            # the forward jaw so the edge of the flint stays put.
            rear = np.clip((0.042 - y) / 0.028, 0, 1)
            forward = (0.004 if pistol else 0.010) * np.minimum(above_boss / 0.060, 1)
            y = y + forward * rear
            z = z - rise * above_boss * rear - 0.29 * crown * (1 - rear)
        else:
            # Pull in the swept-back tab. Its reach towards the camera
            # magnifies the last few millimetres disproportionately.
            rear = np.clip((0.030 - y) / 0.016, 0, 1)
            overhang = np.maximum(-y - SPUR_ROOT, 0) * np.minimum(above_boss / 0.040, 1)
            y = y + trim * overhang
            z = z - rise * above_boss * rear - 0.38 * crown * (1 - rear) - slope * overhang
        return np.column_stack((x, y, z))

    # Transform the painted mesh's split normals with the local inverse
    # transpose, preserving the smooth arch and the flat ends.
    step = 1e-6
    transpose = np.stack([(profile(local + d) - profile(local - d)) / (2 * step)
                          for d in np.eye(3) * step], axis=1)
    turned = np.linalg.solve(transpose, normals[:, :, None])[:, :, 0]
    return profile(local) + pivot, turned / np.linalg.norm(turned, axis=1, keepdims=True)


def components(triangles):
    """Label faces connected by common vertex indices."""
    a, b, c = triangles.T
    edges = coo_matrix((np.ones(2 * len(a)), (np.r_[a, b], np.r_[b, c])), shape=(int(triangles.max()) + 1,) * 2)
    return connected_components(edges, directed=False)[1][a]


def chart_uv(uv, positions, triangles, density):
    """Match area on the mesh, including bevels foreshortened by Smart UV Project."""
    # On a flat end use the actual cross-section. The side projection can
    # otherwise flatten the face of a hammer spur more than twofold.
    if np.ptp(positions[:, 1]) < 1e-6:
        face = positions[:, [0, 2]] * [1, -1]
        return (face - face.min(axis=0)) * density + GUTTER
    a, b, c = triangles.T
    surface = np.linalg.norm(np.cross(positions[b] - positions[a], positions[c] - positions[a]), axis=1)
    s, t = uv[b] - uv[a], uv[c] - uv[a]
    flat = np.abs(s[:, 0] * t[:, 1] - s[:, 1] * t[:, 0])
    scale = density * np.sqrt(surface.sum() / max(flat.sum(), 1e-12))
    return (uv - uv.min(axis=0)) * scale + GUTTER


def raster(uv, faces, attrs, shape):
    """Interpolate mesh attributes at texel centres. Thin bevels can be under one texel."""
    samples = np.zeros((*shape, attrs.shape[1]))
    covered = np.zeros(shape, bool)
    for tri in faces:
        p = uv[tri]
        a, b = p[1:] - p[0]
        det = a[0] * b[1] - a[1] * b[0]
        if abs(det) < 1e-9:
            continue
        x0, y0 = np.floor(p.min(axis=0)).astype(int)
        x1, y1 = np.ceil(p.max(axis=0)).astype(int)
        y, x = np.mgrid[y0:y1, x0:x1]
        dx, dy = x + 0.5 - p[0, 0], y + 0.5 - p[0, 1]
        s = (dx * b[1] - dy * b[0]) / det
        t = (dy * a[0] - dx * a[1]) / det
        inside = (s >= 0) & (t >= 0) & (s + t <= 1)
        ij = y[inside], x[inside]
        covered[ij] = True
        start, end, last = attrs[tri]
        samples[ij] = start + s[inside, None] * (end - start) + t[inside, None] * (last - start)
    if not covered.any():
        ij = tuple(uv.mean(axis=0).astype(int)[::-1])
        covered[ij] = True
        samples[ij] = attrs.mean(axis=0)
    return covered, samples[covered]


def hammer_wear(tone, xyz, normals, bounds, grain, detail):
    """Polished arrises, thumb serrations and the slot in the flintlock jaw screw."""
    low, high = bounds
    size = high - low
    x, y, z = xyz.T
    nx, ny, nz = normals.T
    centre = (low + high) / 2
    across = np.abs(x - centre[0]) * 2 / max(size[0], 1)
    edge = (across > 0.68) & (np.abs(nx) < 0.95)
    tone += np.where(edge, 28 + 12 * grain, 0)
    if detail == "spur":
        # The short, swept thumb spur projects right back towards the eye.
        cut = (y - low[1] + high[2] - z) / 1.42
        top = (nz > 0.35) & (cut < 30) & (across < 0.72)
        tone += np.where(top, 26 * np.cos(cut * 1.15), 0)
        below = high[2] - z
        # The pepperbox's lower pivot also has a flat rear face.
        end = (ny < -0.99) & (y < low[1] + 0.1) & (below < 12)
        file_marks = np.cos((x - centre[0]) * 1.55 + below * 0.8)
        tone[end] = (145 - 7 * below + 17 * file_marks + 5 * grain)[end]
    elif detail == "screw":
        below = high[2] - z
        tone += np.where(below < 3, 30, 0)
        tone -= np.where((below > 10) & (below < 12), 23, 0)
        slot = np.abs(x - centre[0] + 0.35 * (y - centre[1]))
        tone[(nz > 0.95) & (slot < 1.2)] = 38


def finish(samples, source, material, joint, bounds, near, detail):
    # The original orthographic bake sampled [0, size-1]. Reconstruct its
    # broad strokes here, then paint individual steps in the new UV grid.
    coords = samples[:, :2].T[::-1] * (np.array(source.shape[:2]) - 1)[:, None]
    paint = np.column_stack([map_coordinates(c, coords, order=1, mode="nearest")
                             for c in source.transpose(2, 0, 1)])
    xyz = samples[:, 2:5] * 1000
    x, y, z = xyz.T
    nx, _, nz = samples[:, 5:].T
    # Object-space strokes run along the grain, and turn with the moving piece.
    grain = np.sin(1.7 * x + 0.16 * y + 0.7 * z + np.sin(0.55 * z))
    fleck = np.sin(x * 2.7 + z * 1.1) * np.cos(y * 2.3 - z * 1.7)
    if material in STEEL:
        # The four paint views see the sides and top, never the ends facing
        # the eye. Keep the painted values on the barrel, but give the rear
        # faces and lock their own blue-black iron and polished steel ramps.
        steel = material == "honed_steel"
        moving = joint.startswith("bone_hammer") or joint == "bone_frizzen"
        value = paint.mean(axis=1)
        tone = (104 if steel else 77) + np.clip(value - 88, -48, 70) * 0.36
        tone += 14 * nz - 6 * nx + 6 * grain + 6 * fleck
        if moving:
            hammer_wear(tone, xyz, samples[:, 5:], bounds * 1000, grain, detail)
        metal = tone[:, None] * [0.95, 0.985, 1.04]
        weight = 0.88 if moving else 0.68 if near else 0.30
        paint = paint * (1 - weight) + metal * weight
    elif material in ("aged_copper", "aged_brass"):
        tint = [1.34, 0.78, 0.49] if material == "aged_copper" else [1.27, 1.02, 0.58]
        gold = (paint.mean(axis=1) * 0.48 + 61 + 9 * nz + 7 * fleck)[:, None] * tint
        paint = 0.36 * paint + 0.64 * gold
    elif material == "oiled_hickory":
        paint += (6 * grain + 4 * fleck)[:, None]
    return np.clip(np.round(paint / 6) * 6, 0, 255).astype(np.uint8)


def charts(gltf, data, source, pistol):
    def read(index):
        acc = gltf["accessors"][index]
        view = gltf["bufferViews"][acc["bufferView"]]
        start = view.get("byteOffset", 0) + acc.get("byteOffset", 0)
        dtype = {5121: "u1", 5123: "<u2", 5125: "<u4", 5126: "<f4"}[acc["componentType"]]
        width = {"SCALAR": 1, "VEC2": 2, "VEC3": 3, "VEC4": 4, "MAT4": 16}[acc["type"]]
        return np.frombuffer(data, dtype, acc["count"] * width, start).reshape(-1, width)

    skin = gltf["skins"][0]
    bones = [gltf["nodes"][idx]["name"] for idx in skin["joints"]]
    inverse_binds = read(skin["inverseBindMatrices"]).reshape(-1, 4, 4)
    pivots = {i: np.linalg.inv(inverse_binds[i].T.astype(float))[:3, 3]
              for i, name in enumerate(bones) if name in ("bone_hammer", "bone_hammer_l")}
    for prim in gltf["meshes"][0]["primitives"]:
        mat = gltf["materials"][prim["material"]]["name"].removeprefix("nb3_")
        attrs = prim["attributes"]
        faces = read(prim["indices"]).reshape(-1, 3)
        xyz = read(attrs["POSITION"])
        master = xyz.copy()
        normals = read(attrs["NORMAL"])
        joints = read(attrs["JOINTS_0"])
        for joint, pivot in pivots.items():
            selected = joints[:, 0] == joint
            if abs(pivot[0]) < 0.001 or not selected.any():
                continue
            xyz[selected], normals[selected] = fit_side_hammer(
                xyz[selected], normals[selected], pivot, "bone_frizzen" in bones, pistol)
            accessor = gltf["accessors"][attrs["POSITION"]]
            accessor["min"] = xyz.min(axis=0).tolist()
            accessor["max"] = xyz.max(axis=0).tolist()
        positions = xyz.astype(float)
        uv = read(attrs["TEXCOORD_0"])
        fields = np.column_stack((uv, positions, normals))
        # Weld coincident points only to identify the part. For UVs keep
        # the export's hard-normal splits, even where two islands touch.
        _, welded = np.unique(positions, axis=0, return_inverse=True)
        parts = components(welded.ravel()[faces])
        islands = components(faces)
        for part in np.unique(parts):
            verts = np.unique(faces[parts == part])
            points = positions[verts]
            bounds = np.array([points.min(axis=0), points.max(axis=0)])
            joint = bones[joints[verts[0], 0]]
            # Identify the original parts before the shorter spurs and jaws
            # become similar in size. Paint on the final surface below.
            detail = None
            if joint.startswith("bone_hammer"):
                _, length, height = np.ptp(master[verts], axis=0)
                if length > 0.032 and 0.028 < height < 0.060:
                    detail = "spur"
                elif master[verts, 2].min() > 0.100 and length < 0.021 and height > 0.018:
                    detail = "screw"
            # Grip is the origin, +Y is down the barrel, +Z is up.
            # Include fixed lockplates, tangs and caps with the moving parts,
            # but exclude long pieces passing through this region.
            near = (points[:, 1].mean() < 0.24 and points[:, 2].max() > 0
                    and np.ptp(points[:, 1]) < 0.32)
            density = (PISTOL_LOCK_DENSITY if pistol else LONGARM_LOCK_DENSITY) if near else BODY_DENSITY
            for island in np.unique(islands[parts == part]):
                ids, indices = np.unique(faces[islands == island], return_inverse=True)
                tris = indices.reshape(-1, 3)
                # The rear face of a long gun's thumb spur comes about a
                # third closer than the curved arm, even at half cock.
                tip = not pistol and joint.startswith("bone_hammer") and np.all(fields[ids, 6] < -0.99)
                local = chart_uv(fields[ids, :2], positions[ids], tris, density * (1.5 if tip else 1))
                size = np.ceil(local.max(axis=0)).astype(int) + GUTTER
                mask, samples = raster(local, tris, fields[ids], tuple(size[::-1]))
                tile = np.zeros((*mask.shape, 3), np.uint8)
                tile[mask] = finish(samples, source, mat, joint, bounds, near, detail)
                nearest = distance_transform_edt(~mask, return_distances=False, return_indices=True)
                yield tile[tuple(nearest)], uv, ids, local


def pack(tiles):
    """Pack padded islands tallest first. Each retains its physical texel size."""
    tiles.sort(key=lambda item: -item[0].shape[0])
    area = sum(tile.shape[0] * tile.shape[1] for tile, *_ in tiles)
    width = max(max(tile.shape[1] for tile, *_ in tiles), int(np.sqrt(area)))
    heights = np.zeros(width, int)
    placed = []
    for tile, uv, ids, xy in tiles:
        h, w = tile.shape[:2]
        tops = np.lib.stride_tricks.sliding_window_view(heights, w).max(axis=1)
        x = tops.argmin()
        y = tops[x]
        placed.append((x, y))
        heights[x:x + w] = y + h
    atlas = np.zeros((heights.max(), width, 3), np.uint8)
    for (x, y), (tile, uv, ids, xy) in zip(placed, tiles):
        h, w = tile.shape[:2]
        atlas[y:y + h, x:x + w] = tile
        uv[ids] = (xy + [x, y]) / [width, len(atlas)]
    return atlas


def cap_percussion_hammer_cock(gltf, data, max_cock_deg=LONGARM_PERCUSSION_MAX_COCK_DEG):
    """Remap hammer rotation keys deeper than half-cock idle into [-max_cock_deg, idle_deg].

    Preserves half-cock idle, strike angle, and sear-latch overshoot while keeping percussion longarm
    side hammers clear of the 50 mm first-person camera near plane through cock and aimed recoil.
    """
    nodes = gltf.get("nodes", [])
    bone_names = {n.get("name", "") for n in nodes}
    if "bone_frizzen" in bone_names:
        return
    hammer_nodes = {i for i, n in enumerate(nodes) if n.get("name") in ("bone_hammer", "bone_hammer_l")}
    if not hammer_nodes:
        return

    def qmul(a, b):
        x1, y1, z1, w1 = a
        x2, y2, z2, w2 = b
        return np.array([
            w1 * x2 + x1 * w2 + y1 * z2 - z1 * y2,
            w1 * y2 - x1 * z2 + y1 * w2 + z1 * x2,
            w1 * z2 + x1 * y2 - y1 * x2 + z1 * w2,
            w1 * w2 - x1 * x2 - y1 * y2 - z1 * z2,
        ], dtype=float)

    def read_quats(anim, ch):
        acc = gltf["accessors"][anim["samplers"][ch["sampler"]]["output"]]
        bv = gltf["bufferViews"][acc["bufferView"]]
        start = bv.get("byteOffset", 0) + acc.get("byteOffset", 0)
        return start, np.frombuffer(data, "<f4", acc["count"] * 4, start).reshape(-1, 4).copy()

    def rel_angle_deg(q0, q):
        q0_inv = np.array([-q0[0], -q0[1], -q0[2], q0[3]], dtype=float)
        qr = qmul(q0_inv, q)
        if qr[3] < 0:
            qr = -qr
        return float(np.degrees(2.0 * np.arctan2(qr[0], qr[3])))

    def write_rel_angle(q0, deg):
        half = np.radians(deg) * 0.5
        q_rel = np.array([np.sin(half), 0.0, 0.0, np.cos(half)], dtype=float)
        out = qmul(q0, q_rel)
        out /= np.linalg.norm(out)
        return out.astype("<f4")

    idle_deg = {}
    min_deg = {}
    for anim in gltf.get("animations", []):
        for ch in anim.get("channels", []):
            ni = ch["target"].get("node")
            if ni not in hammer_nodes or ch["target"].get("path") != "rotation":
                continue
            q0 = np.array(nodes[ni].get("rotation", [0.0, 0.0, 0.0, 1.0]), dtype=float)
            _, qs = read_quats(anim, ch)
            angs = [rel_angle_deg(q0, q) for q in qs]
            if anim["name"] == "idle":
                idle_deg[ni] = angs[0]
            min_deg[ni] = min(min_deg.get(ni, 0.0), min(angs))

    for anim in gltf.get("animations", []):
        for ch in anim.get("channels", []):
            ni = ch["target"].get("node")
            if ni not in hammer_nodes or ch["target"].get("path") != "rotation":
                continue
            idle = idle_deg.get(ni, -22.0)
            deepest = min_deg.get(ni, idle)
            if deepest >= -max_cock_deg - 1e-3 or deepest >= idle - 1e-3:
                continue
            q0 = np.array(nodes[ni].get("rotation", [0.0, 0.0, 0.0, 1.0]), dtype=float)
            start, qs = read_quats(anim, ch)
            changed = False
            for idx, q in enumerate(qs):
                ang = rel_angle_deg(q0, q)
                if ang < idle - 1e-4:
                    t = (ang - idle) / (deepest - idle)
                    new_ang = idle + t * (-max_cock_deg - idle)
                    qs[idx] = write_rel_angle(q0, new_ang)
                    changed = True
            if changed:
                raw = qs.tobytes()
                data[start:start + len(raw)] = raw


def bake(master, out_dir):
    name = master.stem
    gltf, data = read_glb(master)
    pistol = name in PISTOLS
    scale_firearm(gltf, data, PISTOL_SCALE if pistol else LONGARM_SCALE)
    if not pistol:
        cap_percussion_hammer_cock(gltf, data)
    texture = gltf["images"][0]
    view = gltf["bufferViews"][texture["bufferView"]]
    start = view["byteOffset"]
    end = start + view["byteLength"]
    source = np.asarray(Image.open(io.BytesIO(data[start:end])).convert("RGB"), dtype=float)
    atlas = pack(list(charts(gltf, data, source, pistol)))
    png = io.BytesIO()
    Image.fromarray(atlas).save(png, "PNG")
    payload = png.getvalue()
    texture["name"] = f"{name}_atlas"
    view["byteLength"] = len(payload)
    end = (end + 3) & ~3
    padded = payload + bytes(-len(payload) % 4)
    shift = len(padded) - (end - start)
    data[start:end] = padded
    for other in gltf["bufferViews"]:
        if other.get("byteOffset", 0) >= end:
            other["byteOffset"] += shift
    write_glb(out_dir / master.name, gltf, data)
    print(f"{name}: {atlas.shape[1]} x {atlas.shape[0]}")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("weapons", nargs="*")
    parser.add_argument("--out-dir", type=Path, default=HELD_DIR)
    args = parser.parse_args()
    args.out_dir.mkdir(exist_ok=True, parents=True)
    guns = LONGARMS + PISTOLS
    masters = {p.stem: p for p in MASTERS.glob("batch*-firearms/*.glb") if p.stem in guns}
    for prop in args.weapons or guns:
        if prop not in masters:
            print(f"Skipping {prop}: no firearm master under {MASTERS}. Check the name or run assets-sync.sh pull.",
                  file=sys.stderr)
            continue
        bake(masters[prop], args.out_dir)
