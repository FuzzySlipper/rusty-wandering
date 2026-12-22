#!/usr/bin/env python3
"""Finish the rigged NB3 firearm masters for first person (NumPy, SciPy, Pillow).

    python3 -I authoring/tools/held/bake_firearm_texels.py [coach_gun ...] [--out-dir DIR]

Start from the unscaled batch GLBs under authoring/assets/held (assets-sync.sh pull).
The meshes are already unwrapped and painted. Keep their seams, contact colours,
mechanical clips and sockets. Lay out the charts at the final size of the prop,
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


def hammer_wear(tone, xyz, normals, bounds, grain):
    """Polished arrises, thumb serrations and the slot in the flintlock jaw screw."""
    low, high = bounds
    size = high - low
    x, y, z = xyz.T
    nx, ny, nz = normals.T
    centre = (low + high) / 2
    across = np.abs(x - centre[0]) * 2 / max(size[0], 1)
    edge = (across > 0.68) & (np.abs(nx) < 0.95)
    tone += np.where(edge, 28 + 12 * grain, 0)
    if size[1] > 32 and 28 < size[2] < 60:
        # The short, swept thumb spur projects right back towards the eye.
        cut = (y - low[1] + high[2] - z) / 1.42
        top = (nz > 0.35) & (cut < 30) & (across < 0.72)
        tone += np.where(top, 26 * np.cos(cut * 1.15), 0)
        below = high[2] - z
        # The pepperbox's lower pivot also has a flat rear face.
        end = (ny < -0.99) & (y < low[1] + 0.1) & (below < 12)
        file_marks = np.cos((x - centre[0]) * 1.55 + below * 0.8)
        tone[end] = (145 - 7 * below + 17 * file_marks + 5 * grain)[end]
    elif low[2] > 100 and size[1] < 21 and size[2] > 18:
        below = high[2] - z
        tone += np.where(below < 3, 30, 0)
        tone -= np.where((below > 10) & (below < 12), 23, 0)
        slot = np.abs(x - centre[0] + 0.35 * (y - centre[1]))
        tone[(nz > 0.95) & (slot < 1.2)] = 38


def finish(samples, source, material, joint, bounds, near):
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
            hammer_wear(tone, xyz, samples[:, 5:], bounds * 1000, grain)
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
        width = {"SCALAR": 1, "VEC2": 2, "VEC3": 3, "VEC4": 4}[acc["type"]]
        return np.frombuffer(data, dtype, acc["count"] * width, start).reshape(-1, width)

    bones = [gltf["nodes"][idx]["name"] for idx in gltf["skins"][0]["joints"]]
    for prim in gltf["meshes"][0]["primitives"]:
        mat = gltf["materials"][prim["material"]]["name"].removeprefix("nb3_")
        attrs = prim["attributes"]
        faces = read(prim["indices"]).reshape(-1, 3)
        positions = read(attrs["POSITION"]).astype(float)
        joints = read(attrs["JOINTS_0"])
        uv = read(attrs["TEXCOORD_0"])
        fields = np.column_stack((uv, positions, read(attrs["NORMAL"])))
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
                tile[mask] = finish(samples, source, mat, joint, bounds, near)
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


def bake(master, out_dir):
    name = master.stem
    gltf, data = read_glb(master)
    pistol = name in PISTOLS
    scale_firearm(gltf, data, PISTOL_SCALE if pistol else LONGARM_SCALE)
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
