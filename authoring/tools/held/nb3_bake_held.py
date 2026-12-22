#!/usr/bin/env python3
"""4-view orthographic clay renderer + Nano Banana 3 (NB3) paint-over back-projector
for Wandering Years sand3d weapons, tools, and expedition equipment.

Workflow:
  1. Render a calibrated 2x2 orthographic clay sheet (Left -X, Right +X, Front -Y, Back +Y)
     of the exact sand3d geometry with color-coded part materials:
       PYTHONPATH=/home/agent/.local/lib/sand3d-py313 \\
         blender --background --python-use-system-env --python authoring/tools/held/nb3_bake_held.py \\
         -- --mode render-clay --prop camp_hatchet
  2. Paint over the 2x2 clay sheet in Nano Banana 3 using a Living Worlds concept plate
     as style reference (keeping the 2x2 orthographic layout & silhouettes pixel-locked).
  3. Back-project the painted 2x2 sheet onto a clean non-overlapping pixel-art UV atlas
     (default 256x256, Closest/nearest-neighbor filtering, dominant-view crisp sampling,
     per-quadrant automatic bbox registration, BVH occlusion, and gutter dilation):
       PYTHONPATH=/home/agent/.local/lib/sand3d-py313 \\
         blender --background --python-use-system-env --python authoring/tools/held/nb3_bake_held.py \\
         -- --mode bake-paint --prop camp_hatchet --painted path/to/painted.png --res 256
  4. For rigged firearms, keep that unscaled GLB as the batch master (use --res 384).
     Finish the first-person UVs and publish the scaled model with system Python:
       python3 -I authoring/tools/held/bake_firearm_texels.py flintlock_musket
"""

from __future__ import annotations

import argparse
import json
import math
import sys
from pathlib import Path
from typing import Dict, List, Optional, Tuple

import bpy
import bmesh
import numpy as np
from mathutils import Vector
from mathutils.bvhtree import BVHTree

THIS_DIR = Path(__file__).resolve().parent
if str(THIS_DIR) not in sys.path:
    sys.path.insert(0, str(THIS_DIR))

import build_starter_held as starter  # noqa: E402
import build_blades_batch2 as batch2  # noqa: E402
import build_tools_batch3 as batch3  # noqa: E402
import build_trade_batch4 as batch4  # noqa: E402
import build_expedition_batch5 as batch5  # noqa: E402
import build_fieldcraft_batch6 as batch6  # noqa: E402
import build_firearms_batch7 as batch7  # noqa: E402
import build_firearms_batch8 as batch8  # noqa: E402
import build_firearms_batch9 as batch9  # noqa: E402
import build_firearms_batch10 as batch10  # noqa: E402
import build_firearms_batch11 as batch11  # noqa: E402
import build_loading_gear_batch12 as batch12  # noqa: E402
import build_fieldcraft_batch13 as batch13  # noqa: E402
import build_provisions_batch14 as batch14  # noqa: E402
import firearm_rig as frig  # noqa: E402
import weapon_materials as wm  # noqa: E402

ALL_BUILDERS = {
    **starter.BUILDERS,
    **batch2.BUILDERS,
    **batch3.BUILDERS,
    **batch4.BUILDERS,
    **batch5.BUILDERS,
    **batch6.BUILDERS,
    **batch7.BUILDERS,
    **batch8.BUILDERS,
    **batch9.BUILDERS,
    **batch10.BUILDERS,
    **batch11.BUILDERS,
    **batch12.BUILDERS,
    **batch13.BUILDERS,
    **batch14.BUILDERS,
}

RIG_BUILDERS = {
    **batch7.RIG_BUILDERS,
    **batch8.RIG_BUILDERS,
    **batch9.RIG_BUILDERS,
    **batch10.RIG_BUILDERS,
    **batch11.RIG_BUILDERS,
}

PROP_OUT_DIRS = {
    **{k: starter.OUT_DIR for k in starter.BUILDERS},
    **{k: batch2.OUT_DIR for k in batch2.BUILDERS},
    **{k: batch3.OUT_DIR for k in batch3.BUILDERS},
    **{k: batch4.OUT_DIR for k in batch4.BUILDERS},
    **{k: batch5.OUT_DIR for k in batch5.BUILDERS},
    **{k: batch6.OUT_DIR for k in batch6.BUILDERS},
    **{k: batch7.OUT_DIR for k in batch7.BUILDERS},
    **{k: batch8.OUT_DIR for k in batch8.BUILDERS},
    **{k: batch9.OUT_DIR for k in batch9.BUILDERS},
    **{k: batch10.OUT_DIR for k in batch10.BUILDERS},
    **{k: batch11.OUT_DIR for k in batch11.BUILDERS},
    **{k: batch12.OUT_DIR for k in batch12.BUILDERS},
    **{k: batch13.OUT_DIR for k in batch13.BUILDERS},
    **{k: batch14.OUT_DIR for k in batch14.BUILDERS},
}


# Color-coded clay tints so NB3 immediately distinguishes wood vs forged iron vs brass vs steel vs leather vs glass vs ivory vs copper
CLAY_COLORS: Dict[str, Tuple[float, float, float]] = {
    "forged_iron":    (0.24, 0.27, 0.31),
    "honed_steel":    (0.68, 0.72, 0.76),
    "aged_brass":     (0.76, 0.59, 0.24),
    "aged_copper":    (0.74, 0.36, 0.20),
    "blackened_tin":  (0.18, 0.21, 0.25),
    "oiled_hickory":  (0.56, 0.36, 0.19),
    "end_grain_wood": (0.48, 0.30, 0.16),
    "ribbed_leather": (0.18, 0.14, 0.12),
    "lantern_glass":  (0.98, 0.78, 0.32),
    "glass_lens":     (0.18, 0.34, 0.48),
    "ivory_dial":     (0.88, 0.84, 0.72),
}

# 4 calibrated orthographic views in Blender Z-up (+Z business end, -Y cutting edge / lens forward, +X right)
# Each entry: (name, view_dir_from_center_to_eye, right_vec, up_vec)
ORTHO_VIEWS = [
    ("right", ( 1.0,  0.0, 0.0), ( 0.0,  1.0, 0.0), (0.0, 0.0, 1.0)),  # Top-left:  looking from +X toward -X
    ("left",  (-1.0,  0.0, 0.0), ( 0.0, -1.0, 0.0), (0.0, 0.0, 1.0)),  # Top-right: looking from -X toward +X
    ("front", ( 0.0, -1.0, 0.0), ( 1.0,  0.0, 0.0), (0.0, 0.0, 1.0)),  # Bot-left:  looking from -Y toward +Y (edge/lens)
    ("back",  ( 0.0,  1.0, 0.0), (-1.0,  0.0, 0.0), (0.0, 0.0, 1.0)),  # Bot-right: looking from +Y toward -Y (spine/grip)
]


def _world_bbox(parts: List[Tuple[bpy.types.Object, str]]) -> Tuple[Vector, Vector]:
    bpy.context.view_layer.update()
    pts: List[Vector] = []
    for obj, _ in parts:
        if obj.type != "MESH":
            continue
        for c in obj.bound_box:
            pts.append(obj.matrix_world @ Vector(c))
    bmin = Vector((min(p.x for p in pts), min(p.y for p in pts), min(p.z for p in pts)))
    bmax = Vector((max(p.x for p in pts), max(p.y for p in pts), max(p.z for p in pts)))
    return bmin, bmax


def _assign_clay_materials(parts: List[Tuple[bpy.types.Object, str]]) -> None:
    cache: Dict[str, bpy.types.Material] = {}
    for obj, mat_name in parts:
        if mat_name not in cache:
            mat = bpy.data.materials.new(name=f"clay_{mat_name}")
            mat.use_nodes = True
            bsdf = mat.node_tree.nodes.get("Principled BSDF")
            r, g, b = CLAY_COLORS.get(mat_name, (0.5, 0.5, 0.5))
            bsdf.inputs["Base Color"].default_value = (r, g, b, 1.0)
            bsdf.inputs["Roughness"].default_value = 0.65 if mat_name != "lantern_glass" else 0.2
            bsdf.inputs["Metallic"].default_value = 0.25 if mat_name in ("forged_iron", "honed_steel", "aged_brass", "blackened_tin") else 0.0
            if mat_name == "lantern_glass":
                bsdf.inputs["Emission Color"].default_value = (1.0, 0.78, 0.30, 1.0)
                bsdf.inputs["Emission Strength"].default_value = 1.6
            cache[mat_name] = mat
        obj.data.materials.clear()
        obj.data.materials.append(cache[mat_name])
        wm.set_flat_or_auto_shading(obj, angle_deg=38.0)


def _setup_ortho_scene(center: Vector, ortho_scale: float, tile_px: int = 512) -> bpy.types.Object:
    scene = bpy.context.scene
    scene.render.engine = "BLENDER_EEVEE"
    scene.render.resolution_x = tile_px
    scene.render.resolution_y = tile_px
    scene.render.resolution_percentage = 100
    scene.render.image_settings.file_format = "PNG"
    scene.render.image_settings.color_mode = "RGBA"
    scene.render.film_transparent = True

    world = bpy.data.worlds.new("ClayWorld")
    scene.world = world
    world.use_nodes = True
    bg = world.node_tree.nodes.get("Background")
    if bg:
        bg.inputs["Color"].default_value = (0.85, 0.85, 0.85, 1.0)
        bg.inputs["Strength"].default_value = 0.8

    # Soft, even, shadow-gentle lighting so clay forms read clearly for NB3 without harsh cast shadows
    d = max(ortho_scale * 2.2, 0.8)
    for lname, pos, energy, col in [
        ("Key1", ( d, -d,  d), 22.0 * d * d, (1.0, 0.98, 0.94)),
        ("Key2", (-d,  d,  d), 16.0 * d * d, (0.94, 0.97, 1.0)),
        ("Key3", (-d, -d, -d * 0.4), 10.0 * d * d, (1.0, 0.98, 0.95)),
        ("Key4", ( d,  d, -d * 0.4), 10.0 * d * d, (0.95, 0.97, 1.0)),
    ]:
        ld = bpy.data.lights.new(name=lname, type="AREA")
        ld.energy = energy
        ld.color = col
        ld.size = d * 1.4
        lo = bpy.data.objects.new(name=lname, object_data=ld)
        scene.collection.objects.link(lo)
        lo.location = center + Vector(pos)
        lo.rotation_euler = (center - lo.location).to_track_quat("-Z", "Y").to_euler()

    cam_data = bpy.data.cameras.new("OrthoCam")
    cam_data.type = "ORTHO"
    cam_data.ortho_scale = ortho_scale
    cam_data.clip_start = 0.01
    cam_data.clip_end = 20.0
    cam_obj = bpy.data.objects.new("OrthoCam", cam_data)
    scene.collection.objects.link(cam_obj)
    scene.camera = cam_obj
    return cam_obj


def _alpha_bbox(alpha: np.ndarray, thresh: float = 0.5) -> Optional[List[int]]:
    ys, xs = np.where(alpha > thresh)
    if len(xs) == 0:
        return None
    return [int(xs.min()), int(ys.min()), int(xs.max()), int(ys.max())]


def render_clay_4view(prop_name: str, out_dir: Path, tile_px: int = 512) -> None:
    parts, _contact_r = ALL_BUILDERS[prop_name]()
    _assign_clay_materials(parts)
    bmin, bmax = _world_bbox(parts)
    center = (bmin + bmax) * 0.5
    span = bmax - bmin
    ortho_scale = max(span.x, span.y, span.z) * 1.14

    cam_obj = _setup_ortho_scene(center, ortho_scale, tile_px=tile_px)
    dist = ortho_scale * 2.5

    tmp_dir = out_dir / ".tmp_clay"
    tmp_dir.mkdir(parents=True, exist_ok=True)
    tiles_rgba: List[np.ndarray] = []
    view_meta: List[dict] = []

    for idx, (vname, vdir, rvec, uvec) in enumerate(ORTHO_VIEWS):
        eye = center + Vector(vdir) * dist
        cam_obj.location = eye
        cam_obj.rotation_euler = (center - eye).to_track_quat("-Z", "Y").to_euler()
        # Verify exact Blender camera basis vectors in world space!
        bpy.context.view_layer.update()
        cam_mat = cam_obj.matrix_world.to_3x3()
        actual_right = (cam_mat @ Vector((1, 0, 0))).normalized()
        actual_up = (cam_mat @ Vector((0, 1, 0))).normalized()
        actual_view = (cam_mat @ Vector((0, 0, 1))).normalized()  # points from target toward camera

        tpath = tmp_dir / f"{prop_name}_{vname}.png"
        bpy.context.scene.render.filepath = str(tpath)
        bpy.ops.render.render(write_still=True)

        img = bpy.data.images.load(str(tpath))
        # Flip vertically into standard top-to-bottom numpy (H, W, 4)
        arr = np.flipud(np.array(img.pixels[:], dtype=np.float32).reshape((tile_px, tile_px, 4)))
        bpy.data.images.remove(img)
        tpath.unlink(missing_ok=True)

        tiles_rgba.append(arr)
        bbox = _alpha_bbox(arr[:, :, 3], thresh=0.2)
        view_meta.append({
            "name": vname,
            "quadrant": idx,
            "right": [float(actual_right.x), float(actual_right.y), float(actual_right.z)],
            "up": [float(actual_up.x), float(actual_up.y), float(actual_up.z)],
            "view_dir": [float(actual_view.x), float(actual_view.y), float(actual_view.z)],
            "clay_bbox": bbox,
        })

    # Stitch 2x2 alpha sheet AND flat light-grey (#d8d8d8) NB3 clay sheet
    s = tile_px
    full_alpha = np.zeros((s * 2, s * 2, 4), dtype=np.float32)
    coords = [(0, 0), (0, s), (s, 0), (s, s)]
    for arr, (ry, rx) in zip(tiles_rgba, coords):
        full_alpha[ry : ry + s, rx : rx + s, :] = arr

    bg_val = 0.847  # #d8d8d8 neutral studio grey
    full_clay = np.empty_like(full_alpha)
    a = full_alpha[:, :, 3:4]
    full_clay[:, :, :3] = full_alpha[:, :, :3] * a + bg_val * (1.0 - a)
    full_clay[:, :, 3] = 1.0

    def save_rgba_topdown(arr: np.ndarray, path: Path) -> None:
        h, w, _ = arr.shape
        im = bpy.data.images.new(path.stem, width=w, height=h, alpha=True)
        im.pixels.foreach_set(np.flipud(arr).ravel().astype(np.float32))
        im.filepath_raw = str(path)
        im.file_format = "PNG"
        im.save()
        bpy.data.images.remove(im)

    clay_png = out_dir / f"{prop_name}_clay_4view.png"
    alpha_png = out_dir / f"{prop_name}_clay_alpha.png"
    meta_json = out_dir / f"{prop_name}_ortho.json"
    save_rgba_topdown(full_clay, clay_png)
    save_rgba_topdown(full_alpha, alpha_png)
    meta_json.write_text(
        json.dumps(
            {
                "prop": prop_name,
                "tile_px": tile_px,
                "center": [float(center.x), float(center.y), float(center.z)],
                "ortho_scale": float(ortho_scale),
                "views": view_meta,
            },
            indent=2,
        )
        + "\n",
        encoding="utf-8",
    )
    print(f"[CLAY] {clay_png} (ortho_scale={ortho_scale:.3f}m)")


def _dilate_rgb_nearest(rgb: np.ndarray, mask: np.ndarray, iterations: int = 12) -> np.ndarray:
    """Dilates opaque RGB pixels into masked-out background/gutter pixels so edge sampling never bleeds grey."""
    out = rgb.copy()
    valid = mask.copy()
    for _ in range(iterations):
        if valid.all():
            break
        acc = np.zeros_like(out)
        cnt = np.zeros(valid.shape, dtype=np.float32)
        for dy, dx in [(-1, 0), (1, 0), (0, -1), (0, 1), (-1, -1), (-1, 1), (1, -1), (1, 1)]:
            shifted_v = np.roll(np.roll(valid, dy, axis=0), dx, axis=1)
            # Prevent wrap-around across borders
            if dy > 0:
                shifted_v[:dy, :] = False
            elif dy < 0:
                shifted_v[dy:, :] = False
            if dx > 0:
                shifted_v[:, :dx] = False
            elif dx < 0:
                shifted_v[:, dx:] = False
            shifted_rgb = np.roll(np.roll(out, dy, axis=0), dx, axis=1)
            w = shifted_v.astype(np.float32)
            acc += shifted_rgb * w[:, :, None]
            cnt += w
        fill = (~valid) & (cnt > 0.0)
        if not fill.any():
            break
        out[fill] = acc[fill] / cnt[fill, None]
        valid[fill] = True
    return out


def _extract_quadrant_aligned(
    painted_tile: np.ndarray,
    clay_alpha_tile: np.ndarray,
    clay_bbox: List[int],
) -> np.ndarray:
    """Segments painted foreground from neutral studio backdrop, dilates interior RGB, and aligns tight bbox to clay_bbox."""
    h, w, _ = painted_tile.shape
    # Sample corner patches to estimate backdrop color per quadrant
    corners = np.concatenate(
        [
            painted_tile[:16, :16, :3].reshape(-1, 3),
            painted_tile[:16, -16:, :3].reshape(-1, 3),
            painted_tile[-16:, :16, :3].reshape(-1, 3),
            painted_tile[-16:, -16:, :3].reshape(-1, 3),
        ],
        axis=0,
    )
    bg_rgb = np.median(corners, axis=0)
    diff = np.linalg.norm(painted_tile[:, :, :3] - bg_rgb[None, None, :], axis=-1)
    # Exclude light grey backdrop + subtle JPEG anti-alias fringe
    fg = diff > 0.095

    # Remove tiny isolated specks near edges by checking 3x3 neighbor count
    nb = np.zeros(fg.shape, dtype=np.int32)
    for dy in (-1, 0, 1):
        for dx in (-1, 0, 1):
            nb += np.roll(np.roll(fg.astype(np.int32), dy, axis=0), dx, axis=1)
    fg = fg & (nb >= 4)

    # Border erosion by 2px before interior dilation eliminates bright backdrop fringe halo on thin guards
    fg_inner = fg.copy()
    for _ in range(2):
        nxt = fg_inner.copy()
        for dy, dx in [(-1, 0), (1, 0), (0, -1), (0, 1)]:
            nxt &= np.roll(np.roll(fg_inner, dy, axis=0), dx, axis=1)
        if nxt.sum() >= 60:
            fg_inner = nxt

    ys, xs = np.where(fg_inner)
    if len(xs) < 40:
        # Fallback: no shift alignment
        return painted_tile[:, :, :3].copy()

    px0, py0, px1, py1 = int(xs.min()), int(ys.min()), int(xs.max()), int(ys.max())
    cx0, cy0, cx1, cy1 = clay_bbox

    # Dilate interior RGB into outside before warping so edges stay rich painted color (zero grey fringe!)
    clean_rgb = _dilate_rgb_nearest(painted_tile[:, :, :3], fg_inner, iterations=20)

    # Map every pixel (x, y) in clay coordinate space -> corresponding pixel in painted quadrant
    pw = max(1, px1 - px0)
    ph = max(1, py1 - py0)
    cw = max(1, cx1 - cx0)
    ch = max(1, cy1 - cy0)

    gx = np.arange(w, dtype=np.float32)
    gy = np.arange(h, dtype=np.float32)
    sx = px0 + (gx - cx0) * (pw / float(cw))
    sy = py0 + (gy - cy0) * (ph / float(ch))
    sx_i = np.clip(np.round(sx).astype(np.int32), 0, w - 1)
    sy_i = np.clip(np.round(sy).astype(np.int32), 0, h - 1)
    aligned = clean_rgb[sy_i[:, None], sx_i[None, :], :]
    return aligned


def _unwrap_all_parts_shared_atlas(parts: List[Tuple[bpy.types.Object, str]]) -> None:
    """Packs all constructed parts into one clean, non-overlapping [0,1] UV atlas with Smart UV Project."""
    bpy.ops.object.select_all(action="DESELECT")
    mesh_objs = [obj for obj, _ in parts if obj.type == "MESH"]
    for obj in mesh_objs:
        # Apply transforms so UV island areas reflect real world surface area!
        obj.select_set(True)
    bpy.context.view_layer.objects.active = mesh_objs[0]
    bpy.ops.object.transform_apply(location=False, rotation=True, scale=True)
    bpy.ops.object.mode_set(mode="EDIT")
    bpy.ops.mesh.select_all(action="SELECT")
    bpy.ops.uv.smart_project(angle_limit=math.radians(60.0), island_margin=0.025, area_weight=1.0, correct_aspect=True)
    bpy.ops.object.mode_set(mode="OBJECT")


def bake_nb3_painted_glb(
    prop_name: str,
    painted_path: Path,
    work_dir: Path,
    out_glb: Path,
    proof_png: Path,
    atlas_res: int = 256,
) -> None:
    meta_path = work_dir / f"{prop_name}_ortho.json"
    alpha_path = work_dir / f"{prop_name}_clay_alpha.png"
    meta = json.loads(meta_path.read_text("utf-8"))

    rig_spec = None
    if prop_name in RIG_BUILDERS:
        parts, contact_r, rig_spec = RIG_BUILDERS[prop_name]()
    else:
        parts, contact_r = ALL_BUILDERS[prop_name]()
    for obj, _ in parts:
        wm.set_flat_or_auto_shading(obj, angle_deg=38.0)

    # 1. Shared non-overlapping UV atlas across all constructed parts
    _unwrap_all_parts_shared_atlas(parts)
    bpy.context.view_layer.update()

    # 2. Load NB3 painted 2x2 sheet & clay alpha mask
    tile_px = int(meta["tile_px"])
    p_img = bpy.data.images.load(str(painted_path))
    pw, ph = p_img.size[0], p_img.size[1]
    if pw != tile_px * 2 or ph != tile_px * 2:
        p_img.scale(tile_px * 2, tile_px * 2)
    painted_full = np.flipud(np.array(p_img.pixels[:], dtype=np.float32).reshape((tile_px * 2, tile_px * 2, 4)))
    bpy.data.images.remove(p_img)

    a_img = bpy.data.images.load(str(alpha_path))
    alpha_full = np.flipud(np.array(a_img.pixels[:], dtype=np.float32).reshape((tile_px * 2, tile_px * 2, 4)))
    bpy.data.images.remove(a_img)

    # Align each of the 4 painted quadrants tightly onto the clay render's exact silhouette bbox
    aligned_views: List[Tuple[np.ndarray, Vector, Vector, Vector]] = []
    coords = [(0, 0), (0, tile_px), (tile_px, 0), (tile_px, tile_px)]
    for vinfo, (ry, rx) in zip(meta["views"], coords):
        p_tile = painted_full[ry : ry + tile_px, rx : rx + tile_px, :]
        a_tile = alpha_full[ry : ry + tile_px, rx : rx + tile_px, 3]
        aligned_rgb = _extract_quadrant_aligned(p_tile, a_tile, vinfo["clay_bbox"])
        aligned_views.append((
            aligned_rgb,
            Vector(vinfo["right"]),
            Vector(vinfo["up"]),
            Vector(vinfo["view_dir"]),
        ))

    # 3. Build combined world-space BVHTree for self-occlusion checks
    bm_all = bmesh.new()
    for obj, _ in parts:
        if obj.type != "MESH":
            continue
        tmp = bmesh.new()
        tmp.from_mesh(obj.data)
        bmesh.ops.transform(tmp, matrix=obj.matrix_world, verts=tmp.verts)
        bmesh.ops.triangulate(tmp, faces=tmp.faces)
        # Copy into bm_all
        vmap = [bm_all.verts.new(v.co) for v in tmp.verts]
        for f in tmp.faces:
            try:
                bm_all.faces.new([vmap[v.index] for v in f.verts])
            except ValueError:
                pass
        tmp.free()
    bvh = BVHTree.FromBMesh(bm_all)
    bm_all.free()

    # 4. Software-rasterize every triangle into atlas_res x atlas_res UV space -> dominant-view crisp NB3 lookup!
    center = Vector(meta["center"])
    ortho_scale = float(meta["ortho_scale"])
    atlas_rgb = np.zeros((atlas_res, atlas_res, 3), dtype=np.float32)
    atlas_mask = np.zeros((atlas_res, atlas_res), dtype=bool)

    for obj, mat_name in parts:
        if obj.type != "MESH":
            continue
        bm = bmesh.new()
        bm.from_mesh(obj.data)
        bmesh.ops.triangulate(bm, faces=bm.faces)
        uv_layer = bm.loops.layers.uv.active
        mw = obj.matrix_world
        rot = mw.to_3x3()

        for face in bm.faces:
            if len(face.loops) != 3:
                continue
            loops = face.loops
            uvs = [loops[i][uv_layer].uv for i in range(3)]
            wpos = [mw @ loops[i].vert.co for i in range(3)]
            wnorm = (rot @ face.normal).normalized()

            # Pixel bounding box in UV space (top-to-bottom: v=1 is row 0, v=0 is row atlas_res-1)
            px = [u.x * (atlas_res - 1) for u in uvs]
            py = [(1.0 - u.y) * (atlas_res - 1) for u in uvs]
            x0 = max(0, int(math.floor(min(px))))
            x1 = min(atlas_res - 1, int(math.ceil(max(px))))
            y0 = max(0, int(math.floor(min(py))))
            y1 = min(atlas_res - 1, int(math.ceil(max(py))))

            # Barycentric setup
            v0x, v0y = px[1] - px[0], py[1] - py[0]
            v1x, v1y = px[2] - px[0], py[2] - py[0]
            denom = v0x * v1y - v1x * v0y
            if abs(denom) < 1e-8:
                continue
            inv_denom = 1.0 / denom

            for iy in range(y0, y1 + 1):
                for ix in range(x0, x1 + 1):
                    # Test pixel center (+0.0 since coords already scaled to [0..atlas_res-1])
                    rx_p = ix - px[0]
                    ry_p = iy - py[0]
                    b1 = (rx_p * v1y - v1x * ry_p) * inv_denom
                    b2 = (v0x * ry_p - rx_p * v0y) * inv_denom
                    b0 = 1.0 - b1 - b2
                    if b0 < -0.02 or b1 < -0.02 or b2 < -0.02:
                        continue
                    # Clamp slightly outside for clean edge coverage
                    b0c, b1c, b2c = max(0.0, b0), max(0.0, b1), max(0.0, b2)
                    bsum = b0c + b1c + b2c
                    b0c /= bsum
                    b1c /= bsum
                    b2c /= bsum
                    p = wpos[0] * b0c + wpos[1] * b1c + wpos[2] * b2c

                    # Pick the single best-aligned visible orthographic view (keeps drawn pixel strokes razor sharp!)
                    best_score = -1.0
                    best_rgb = None
                    rel = p - center
                    for v_rgb, rvec, uvec, vdir in aligned_views:
                        align = max(0.0, float(wnorm.dot(vdir)))
                        if align <= 0.02:
                            continue
                        # Raycast toward view_dir to test self-occlusion
                        hit_loc, _hn, _hi, _hd = bvh.ray_cast(p + wnorm * 0.0018, vdir, 2.0)
                        vis = 1.0 if hit_loc is None else 0.01
                        score = (align ** 3.0) * vis
                        if score > best_score:
                            tu = float(rel.dot(rvec)) / ortho_scale + 0.5
                            tv = 0.5 - float(rel.dot(uvec)) / ortho_scale
                            if 0.0 <= tu <= 1.0 and 0.0 <= tv <= 1.0:
                                sx_v = min(tile_px - 1, max(0, int(round(tu * (tile_px - 1)))))
                                sy_v = min(tile_px - 1, max(0, int(round(tv * (tile_px - 1)))))
                                best_score = score
                                best_rgb = v_rgb[sy_v, sx_v]
                    if best_rgb is None:
                        # Grazing fallback: pick nearest normal alignment regardless of occlusion
                        best_al = -2.0
                        for v_rgb, rvec, uvec, vdir in aligned_views:
                            al = float(wnorm.dot(vdir))
                            if al > best_al:
                                tu = min(1.0, max(0.0, float(rel.dot(rvec)) / ortho_scale + 0.5))
                                tv = min(1.0, max(0.0, 0.5 - float(rel.dot(uvec)) / ortho_scale))
                                sx_v = min(tile_px - 1, max(0, int(round(tu * (tile_px - 1)))))
                                sy_v = min(tile_px - 1, max(0, int(round(tv * (tile_px - 1)))))
                                best_al = al
                                best_rgb = v_rgb[sy_v, sx_v]
                    atlas_rgb[iy, ix] = best_rgb
                    atlas_mask[iy, ix] = True
        bm.free()

    # 5. Dilate gutter margins cleanly (10px nearest-opaque dilation)
    atlas_rgb = _dilate_rgb_nearest(atlas_rgb, atlas_mask, iterations=12)

    # Save crisp nearest-neighbor atlas PNG & pack into per-material Principled BSDFs (preserving metallic/roughness per part!)
    atlas_rgba = np.concatenate([np.clip(atlas_rgb, 0.0, 1.0), np.ones((atlas_res, atlas_res, 1), dtype=np.float32)], axis=-1)
    atlas_png = work_dir / f"{prop_name}_atlas_{atlas_res}.png"
    img = bpy.data.images.new(f"atlas_{prop_name}", width=atlas_res, height=atlas_res, alpha=True)
    img.pixels.foreach_set(np.flipud(atlas_rgba).ravel().astype(np.float32))
    img.filepath_raw = str(atlas_png)
    img.file_format = "PNG"
    img.save()
    img.pack()

    # Bake gentle contact-AO (min_shade=0.72 so NB3's own painted shading stays vibrant and never gets crushed!)
    wm.bake_contact_ao_vertex_colors(parts, contact_radius=contact_r, min_shade=0.72)

    # Create one material per part-kind sharing the single packed NB3 pixel-art atlas with Closest (nearest) filtering!
    mat_cache: Dict[str, bpy.types.Material] = {}
    for obj, mat_name in parts:
        if mat_name not in mat_cache:
            metallic, roughness, emission, _uvs, _k = wm.MATERIAL_SPECS[mat_name]
            # Keep metallic moderate (0.45-0.60) so painted NB3 iron/steel grit & brushwork stay super legible!
            eff_metal = metallic * 0.65
            eff_rough = min(0.88, roughness + 0.08)
            mat = bpy.data.materials.new(name=f"nb3_{mat_name}")
            mat.use_nodes = True
            nt = mat.node_tree
            nt.nodes.clear()
            out_n = nt.nodes.new("ShaderNodeOutputMaterial")
            bsdf = nt.nodes.new("ShaderNodeBsdfPrincipled")
            tex = nt.nodes.new("ShaderNodeTexImage")
            vcol = nt.nodes.new("ShaderNodeVertexColor")
            mix = nt.nodes.new("ShaderNodeMix")
            mix.data_type = "RGBA"
            mix.blend_type = "MULTIPLY"
            mix.inputs["Factor"].default_value = 1.0

            tex.image = img
            tex.interpolation = "Closest"  # Crisp pixel-art texels!
            vcol.layer_name = "Col"
            bsdf.inputs["Metallic"].default_value = eff_metal
            bsdf.inputs["Roughness"].default_value = eff_rough
            if emission > 0.0:
                bsdf.inputs["Emission Strength"].default_value = 1.8
                nt.links.new(tex.outputs["Color"], bsdf.inputs["Emission Color"])

            nt.links.new(tex.outputs["Color"], mix.inputs["A"])
            nt.links.new(vcol.outputs["Color"], mix.inputs["B"])
            nt.links.new(mix.outputs["Result"], bsdf.inputs["Base Color"])
            nt.links.new(bsdf.outputs["BSDF"], out_n.inputs["Surface"])
            mat_cache[mat_name] = mat
        obj.data.materials.clear()
        obj.data.materials.append(mat_cache[mat_name])

    # Render turntable proof BEFORE joining/skinning parts (render_turntable_proof expects separate parts)
    wm.render_turntable_proof(parts, proof_png, title=prop_name)
    print(f"[NB3-PROOF] {proof_png}")

    if rig_spec is not None:
        verts, tris, clips = frig.export_rigged_firearm_glb(prop_name, parts, rig_spec, out_glb)
        size_kb = out_glb.stat().st_size / 1024.0
        print(f"[NB3-RIGGED] {out_glb.name} -> {verts} verts, {tris} tris, clips={clips}, atlas={atlas_res}px, {size_kb:.1f} KB")
    else:
        verts, tris = wm.export_assembled_glb(prop_name, parts, out_glb)
        size_kb = out_glb.stat().st_size / 1024.0
        print(f"[NB3-BAKED] {out_glb.name} -> {verts} verts, {tris} tris, atlas={atlas_res}px, {size_kb:.1f} KB")


def main() -> int:
    argv = sys.argv[sys.argv.index("--") + 1 :] if "--" in sys.argv else []
    parser = argparse.ArgumentParser()
    parser.add_argument("--mode", choices=["render-clay", "bake-paint"], required=True)
    parser.add_argument("--prop", choices=list(ALL_BUILDERS.keys()), required=True)
    parser.add_argument("--work-dir", type=Path, default=None)
    parser.add_argument("--painted", type=Path, default=None)
    parser.add_argument("--res", type=int, default=256)
    args = parser.parse_args(argv)

    base_out = PROP_OUT_DIRS[args.prop]
    work_dir = args.work_dir or (base_out / "nb3_paint")
    work_dir.mkdir(parents=True, exist_ok=True)
    if args.mode == "render-clay":
        render_clay_4view(args.prop, work_dir, tile_px=512)
    else:
        if args.painted is None:
            raise SystemExit("--painted is required in bake-paint mode")
        out_glb = base_out / f"{args.prop}.glb"
        proof_dir = base_out / "proofs"
        proof_dir.mkdir(parents=True, exist_ok=True)
        proof_png = proof_dir / f"{args.prop}_nb3_proof.png"
        bake_nb3_painted_glb(args.prop, args.painted, work_dir, out_glb, proof_png, atlas_res=args.res)
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
