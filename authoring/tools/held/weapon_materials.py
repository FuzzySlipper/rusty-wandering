#!/usr/bin/env python3
"""Shared Vagrant-256 painterly-pixel material cards, UV projection, inter-part
contact-AO darkening, GLB export, and studio contact-sheet rendering for
Wandering Years sand3d weapons, tools, and expedition equipment.

Designed to run inside Blender 5.x Python (`blender --background
--python-use-system-env --python ...`) with numpy only (no external PIL needed).
"""

from __future__ import annotations

import math
from pathlib import Path
from typing import Dict, Iterable, List, Optional, Tuple

import bpy
import bmesh
import numpy as np
from mathutils import Vector
from mathutils.bvhtree import BVHTree


# Material specs: (metallic, roughness, emission_strength, uv_scale_m, texture_kind)
MATERIAL_SPECS: Dict[str, Tuple[float, float, float, float, str]] = {
    "forged_iron":    (0.72, 0.68, 0.0, 0.22, "forged_iron"),
    "honed_steel":    (0.86, 0.32, 0.0, 0.20, "honed_steel"),
    "aged_brass":     (0.82, 0.38, 0.0, 0.18, "aged_brass"),
    "aged_copper":    (0.84, 0.40, 0.0, 0.18, "aged_brass"),
    "blackened_tin":  (0.65, 0.56, 0.0, 0.22, "blackened_tin"),
    "oiled_hickory":  (0.00, 0.72, 0.0, 0.28, "oiled_hickory"),
    "end_grain_wood": (0.00, 0.78, 0.0, 0.14, "end_grain_wood"),
    "ribbed_leather": (0.00, 0.76, 0.0, 0.12, "ribbed_leather"),
    "lantern_glass":  (0.05, 0.18, 2.2, 0.10, "lantern_glass"),
    "glass_lens":     (0.12, 0.14, 0.0, 0.10, "honed_steel"),
    "ivory_dial":     (0.00, 0.78, 0.0, 0.12, "end_grain_wood"),
}


def _tile_noise(size: int, grid: int, seed: int) -> np.ndarray:
    """Periodic value noise tiled seamlessly over [0, size) x [0, size)."""
    rng = np.random.default_rng(seed)
    coarse = rng.random((grid, grid), dtype=np.float32)
    ys = np.linspace(0.0, grid, size, endpoint=False, dtype=np.float32)
    xs = np.linspace(0.0, grid, size, endpoint=False, dtype=np.float32)
    yi = np.floor(ys).astype(np.int32)
    xi = np.floor(xs).astype(np.int32)
    yf = ys - yi
    xf = xs - xi
    # Smoothstep
    yf = yf * yf * (3.0 - 2.0 * yf)
    xf = xf * xf * (3.0 - 2.0 * xf)
    y0 = yi % grid
    y1 = (yi + 1) % grid
    x0 = xi % grid
    x1 = (xi + 1) % grid
    c00 = coarse[y0[:, None], x0[None, :]]
    c10 = coarse[y0[:, None], x1[None, :]]
    c01 = coarse[y1[:, None], x0[None, :]]
    c11 = coarse[y1[:, None], x1[None, :]]
    top = c00 * (1.0 - xf[None, :]) + c10 * xf[None, :]
    bot = c01 * (1.0 - xf[None, :]) + c11 * xf[None, :]
    return top * (1.0 - yf[:, None]) + bot * yf[:, None]


def _fbm(size: int, octaves: List[Tuple[int, float]], seed: int) -> np.ndarray:
    acc = np.zeros((size, size), dtype=np.float32)
    wsum = 0.0
    for i, (grid, weight) in enumerate(octaves):
        acc += _tile_noise(size, grid, seed + i * 97) * weight
        wsum += weight
    return acc / max(wsum, 1e-6)


def _quantize_painterly(rgb: np.ndarray, levels: int = 18, dither_amp: float = 0.014, seed: int = 1) -> np.ndarray:
    """Applies subtle ordered/stippled value stepping matching our Vagrant-256 register."""
    # 4x4 Bayer matrix normalized to [-0.5, 0.5]
    bayer = (
        np.array(
            [
                [0, 8, 2, 10],
                [12, 4, 14, 6],
                [3, 11, 1, 9],
                [15, 7, 13, 5],
            ],
            dtype=np.float32,
        )
        / 16.0
        - 0.5
    )
    h, w, _ = rgb.shape
    pat = np.tile(bayer, (h // 4 + 1, w // 4 + 1))[:h, :w, None]
    out = np.clip(rgb + pat * dither_amp, 0.0, 1.0)
    out = np.round(out * (levels - 1)) / (levels - 1)
    return np.clip(out, 0.0, 1.0)


def _generate_texture_rgba(kind: str, size: int = 256) -> Tuple[np.ndarray, np.ndarray]:
    """Generates (albedo_rgba, rough_rgba) uint8 arrays at 256x256 in Vagrant-256 style."""
    yy, xx = np.mgrid[0:size, 0:size].astype(np.float32) / float(size)

    if kind == "forged_iron":
        # Rough hammered dark forge scale: irregular dimples, charcoal-slate hue, subtle soot & warm rust flecks
        macro = _fbm(size, [(6, 0.50), (14, 0.30), (32, 0.20)], seed=101)
        dimples = _fbm(size, [(16, 0.55), (32, 0.35), (64, 0.10)], seed=202)
        # Hammer facet ridges (sharp dark-to-light transitions like hand-beaten iron)
        ham = np.abs(dimples - 0.5) * 2.0
        pits = np.clip((dimples - 0.68) * 3.0, 0.0, 1.0)
        rust = np.clip((_fbm(size, [(8, 0.6), (24, 0.4)], seed=303) - 0.67) * 3.5, 0.0, 1.0)
        v = np.clip(0.18 + 0.22 * macro + 0.16 * (1.0 - ham) - 0.12 * pits, 0.08, 0.52)
        r = v * 0.90 + rust * 0.12
        g = v * 0.95 + rust * 0.05
        b = v * 1.08
        rgb = np.stack([r, g, b], axis=-1)
        rgb = _quantize_painterly(rgb, levels=16, dither_amp=0.018, seed=11)
        rough = np.clip(0.58 + 0.26 * pits + 0.10 * (1.0 - macro), 0.40, 0.92)

    elif kind == "honed_steel":
        # Ground carbon steel bevel: directional grindstone striation + crisp cool steel brightness
        macro = _fbm(size, [(4, 0.55), (12, 0.30), (28, 0.15)], seed=404)
        streak_row = _tile_noise(size, 64, seed=405)
        streak_col = _tile_noise(size, 8, seed=406)
        striation = streak_row * 0.65 + streak_col * 0.35
        v = np.clip(0.62 + 0.18 * macro + 0.14 * (striation - 0.5), 0.48, 0.90)
        rgb = np.stack([v * 0.93, v * 0.97, v * 1.03], axis=-1)
        rgb = _quantize_painterly(rgb, levels=18, dither_amp=0.014, seed=12)
        rough = np.clip(0.22 + 0.16 * (1.0 - macro) + 0.08 * (1.0 - striation), 0.15, 0.48)

    elif kind == "aged_brass":
        # Rubbed antique 19th-century brass: warm gold highlights + darkened olive-brown tarnish
        macro = _fbm(size, [(5, 0.50), (14, 0.32), (32, 0.18)], seed=505)
        tarnish = np.clip((_fbm(size, [(8, 0.55), (20, 0.45)], seed=506) - 0.48) * 2.2, 0.0, 1.0)
        bright = np.clip(0.55 + 0.35 * macro - 0.32 * tarnish, 0.18, 0.92)
        r = bright * 0.86 + tarnish * 0.04
        g = bright * 0.70 + tarnish * 0.02
        b = bright * 0.29 + tarnish * 0.02
        rgb = np.stack([r, g, b], axis=-1)
        rgb = _quantize_painterly(rgb, levels=16, dither_amp=0.016, seed=13)
        rough = np.clip(0.28 + 0.32 * tarnish + 0.10 * (1.0 - macro), 0.20, 0.72)

    elif kind == "blackened_tin":
        # Soot-darkened iron/tin sheet with rubbed silvery wear flecks
        macro = _fbm(size, [(6, 0.50), (18, 0.30), (40, 0.20)], seed=606)
        scuff = np.clip((_fbm(size, [(12, 0.4), (36, 0.6)], seed=607) - 0.70) * 3.8, 0.0, 1.0)
        v = np.clip(0.11 + 0.14 * macro + 0.24 * scuff, 0.06, 0.46)
        rgb = np.stack([v * 0.92, v * 0.96, v * 1.06], axis=-1)
        rgb = _quantize_painterly(rgb, levels=14, dither_amp=0.016, seed=14)
        rough = np.clip(0.62 - 0.24 * scuff + 0.12 * (1.0 - macro), 0.28, 0.82)

    elif kind == "oiled_hickory":
        # Warm oiled hickory/ash wood grain running along V (handle axis Z) — natural longitudinal fibers, not zebra stripes
        warp = _fbm(size, [(4, 0.70), (10, 0.30)], seed=707)
        grain_coord = xx * 10.0 + warp * 1.8
        rings = 0.5 + 0.5 * np.sin(grain_coord * 2.0 * math.pi)
        fine_fibers = _tile_noise(size, 64, seed=708) * 0.45 + _tile_noise(size, 16, seed=709) * 0.55
        fiber_y = np.roll(fine_fibers, 1, axis=0) * 0.5 + fine_fibers * 0.5
        grain = np.clip(0.46 + 0.24 * (rings ** 1.15) + 0.26 * (fiber_y - 0.5), 0.20, 0.92)
        r = 0.26 + 0.46 * grain
        g = 0.15 + 0.32 * grain
        b = 0.07 + 0.16 * grain
        rgb = np.stack([r, g, b], axis=-1)
        rgb = _quantize_painterly(rgb, levels=16, dither_amp=0.015, seed=15)
        rough = np.clip(0.62 + 0.20 * (1.0 - rings), 0.48, 0.86)

    elif kind == "end_grain_wood":
        # Concentric cut wood end-grain visible at the proud axe/pickaxe eye tongue
        cx, cy = xx - 0.5, yy - 0.5
        rad = np.sqrt(cx * cx + cy * cy)
        warp = _fbm(size, [(6, 0.7), (16, 0.3)], seed=750)
        rings = 0.5 + 0.5 * np.sin((rad * 14.0 + warp * 1.4) * 2.0 * math.pi)
        v = np.clip(0.28 + 0.44 * rings, 0.16, 0.82)
        rgb = np.stack([0.22 + 0.42 * v, 0.13 + 0.29 * v, 0.06 + 0.15 * v], axis=-1)
        rgb = _quantize_painterly(rgb, levels=14, dither_amp=0.016, seed=16)
        rough = np.full((size, size), 0.80, dtype=np.float32)

    elif kind == "ribbed_leather":
        # Cord-ribbed black-brown sword grip leather with horizontal ridges and wear
        rib = 0.5 + 0.5 * np.sin(yy * 14.0 * 2.0 * math.pi)
        wear = _fbm(size, [(6, 0.6), (18, 0.4)], seed=808)
        v = np.clip(0.08 + 0.14 * (rib ** 1.6) + 0.10 * wear, 0.04, 0.34)
        rgb = np.stack([v * 1.12, v * 0.92, v * 0.80], axis=-1)
        rgb = _quantize_painterly(rgb, levels=12, dither_amp=0.015, seed=17)
        rough = np.clip(0.84 - 0.22 * rib, 0.55, 0.90)

    elif kind == "lantern_glass":
        # Warm glowing bullseye lantern flame core behind smoked curved glass
        cx, cy = (xx - 0.5) * 2.0, (yy - 0.5) * 2.0
        rad = np.clip(np.sqrt(cx * cx + cy * cy), 0.0, 1.0)
        flicker = _fbm(size, [(6, 0.6), (16, 0.4)], seed=909)
        glow = np.clip(1.0 - (rad ** 1.45) + 0.12 * (flicker - 0.5), 0.0, 1.0)
        r = np.clip(0.38 + 0.62 * (glow ** 0.65), 0.0, 1.0)
        g = np.clip(0.22 + 0.72 * (glow ** 1.05), 0.0, 1.0)
        b = np.clip(0.10 + 0.56 * (glow ** 2.10), 0.0, 1.0)
        rgb = np.stack([r, g, b], axis=-1)
        rgb = _quantize_painterly(rgb, levels=18, dither_amp=0.012, seed=18)
        rough = np.full((size, size), 0.18, dtype=np.float32)

    else:
        raise ValueError(f"Unknown material kind: {kind}")

    alpha = np.ones((size, size, 1), dtype=np.float32)
    albedo_rgba = np.concatenate([rgb, alpha], axis=-1)
    # glTF metallicRoughnessTexture stores Roughness in G channel (B = metallic if used, we keep uniform metallic scalar)
    rough_rgba = np.stack([rough, rough, rough, np.ones_like(rough)], axis=-1)
    return albedo_rgba, rough_rgba


def ensure_material_library(tex_dir: Path) -> Dict[str, bpy.types.Material]:
    """Generates (or loads) 256x256 Vagrant-256 material textures and creates Blender Principled BSDF materials."""
    tex_dir.mkdir(parents=True, exist_ok=True)
    mats: Dict[str, bpy.types.Material] = {}

    for name, (metallic, roughness, emission, _uv_scale, kind) in MATERIAL_SPECS.items():
        alb_path = tex_dir / f"{name}_albedo.png"
        albedo_rgba, _rough_rgba = _generate_texture_rgba(kind, size=256)

        # Save PNG via Blender Image API (zero external dependencies)
        img_name = f"tex_{name}_albedo"
        if img_name in bpy.data.images:
            bpy.data.images.remove(bpy.data.images[img_name])
        img = bpy.data.images.new(img_name, width=256, height=256, alpha=True)
        # Flip Y for standard image coords
        img.pixels.foreach_set(np.flipud(albedo_rgba).ravel().astype(np.float32))
        img.filepath_raw = str(alb_path)
        img.file_format = "PNG"
        img.save()
        img.pack()

        mat = bpy.data.materials.new(name=f"mat_{name}")
        mat.use_nodes = True
        nt = mat.node_tree
        nt.nodes.clear()

        out_node = nt.nodes.new("ShaderNodeOutputMaterial")
        bsdf = nt.nodes.new("ShaderNodeBsdfPrincipled")
        tex_node = nt.nodes.new("ShaderNodeTexImage")
        vcol_node = nt.nodes.new("ShaderNodeVertexColor")
        mix_node = nt.nodes.new("ShaderNodeMix")
        mix_node.data_type = "RGBA"
        mix_node.blend_type = "MULTIPLY"
        mix_node.inputs["Factor"].default_value = 1.0

        tex_node.image = img
        # Nearest-neighbor ("Closest") preserves crisp Vagrant-256 painterly texels!
        tex_node.interpolation = "Closest"
        vcol_node.layer_name = "Col"

        bsdf.inputs["Metallic"].default_value = metallic
        bsdf.inputs["Roughness"].default_value = roughness
        if emission > 0.0:
            bsdf.inputs["Emission Strength"].default_value = emission
            nt.links.new(tex_node.outputs["Color"], bsdf.inputs["Emission Color"])

        nt.links.new(tex_node.outputs["Color"], mix_node.inputs["A"])
        nt.links.new(vcol_node.outputs["Color"], mix_node.inputs["B"])
        nt.links.new(mix_node.outputs["Result"], bsdf.inputs["Base Color"])
        nt.links.new(bsdf.outputs["BSDF"], out_node.inputs["Surface"])

        mats[name] = mat
    return mats


def apply_box_uvs_and_material(obj: bpy.types.Object, mat_name: str, mats: Dict[str, bpy.types.Material]) -> None:
    """Applies world-scale triplanar box UVs aligned along object axes and assigns material."""
    if obj.type != "MESH" or obj.data is None:
        return
    mesh = obj.data
    _, _, _, uv_scale, _ = MATERIAL_SPECS[mat_name]
    inv_scale = 1.0 / max(uv_scale, 1e-4)

    bm = bmesh.new()
    bm.from_mesh(mesh)
    uv_layer = bm.loops.layers.uv.verify()

    # Use world coordinates so joined parts keep consistent texel density
    mw = obj.matrix_world
    rot = mw.to_3x3()
    for face in bm.faces:
        n = (rot @ face.normal).normalized()
        ax, ay, az = abs(n.x), abs(n.y), abs(n.z)
        for loop in face.loops:
            p = mw @ loop.vert.co
            if mat_name == "lantern_glass":
                # Center radial UVs cleanly on front face of bullseye lens (centered at x=0, z=-0.006, radius ~0.027)
                u = 0.5 + p.x / 0.058
                v = 0.5 + (p.z + 0.006) / 0.058
            elif ax >= ay and ax >= az:
                # Side face (X-normal): U=Y, V=Z (keeps wood grain along Z handle!)
                u, v = p.y * inv_scale, p.z * inv_scale
            elif ay >= ax and ay >= az:
                # Front/back face (Y-normal): U=X, V=Z (keeps wood grain along Z handle!)
                u, v = p.x * inv_scale, p.z * inv_scale
            else:
                # Top/bottom face (Z-normal): U=X, V=Y
                u, v = p.x * inv_scale, p.y * inv_scale
            loop[uv_layer].uv = (u, v)

    bm.to_mesh(mesh)
    bm.free()

    mesh.materials.clear()
    mesh.materials.append(mats[mat_name])


def bake_contact_ao_vertex_colors(
    part_objects: List[Tuple[bpy.types.Object, str]],
    contact_radius: float = 0.014,
    min_shade: float = 0.46,
) -> None:
    """Bakes crisp inter-part contact seam darkening & subtle upward lighting gradient into COLOR_0 (`Col`).

    Darkening vertices right where distinct constructed parts touch (iron eye meeting wooden haft,
    brass guard meeting steel ricasso, brass bezel meeting blackened tin drum) gives every
    constructed joint tactile Vagrant-Story weight.
    """
    depsgraph = bpy.context.evaluated_depsgraph_get()
    bvhs: List[Tuple[bpy.types.Object, str, BVHTree]] = []
    for obj, mat_name in part_objects:
        if obj.type != "MESH":
            continue
        bm = bmesh.new()
        bm.from_mesh(obj.data)
        bmesh.ops.transform(bm, matrix=obj.matrix_world, verts=bm.verts)
        bmesh.ops.triangulate(bm, faces=bm.faces)
        bvh = BVHTree.FromBMesh(bm)
        bm.free()
        bvhs.append((obj, mat_name, bvh))

    for obj, mat_name in part_objects:
        if obj.type != "MESH":
            continue
        mesh = obj.data
        if "Col" in mesh.color_attributes:
            mesh.color_attributes.remove(mesh.color_attributes["Col"])
        col_attr = mesh.color_attributes.new(name="Col", type="BYTE_COLOR", domain="CORNER")

        mw = obj.matrix_world
        rot = mw.to_3x3()
        vert_shades: List[float] = []
        for v in mesh.vertices:
            wp = mw @ v.co
            wn = (rot @ v.normal).normalized()
            # 1. Inter-part contact seam proximity (checks all OTHER parts)
            min_dist = contact_radius
            for other_obj, other_mat, other_bvh in bvhs:
                if other_obj == obj:
                    continue
                hit_loc, _hit_n, _hit_idx, dist = other_bvh.find_nearest(wp, contact_radius)
                if hit_loc is not None and dist < min_dist:
                    min_dist = dist
            contact_t = min_dist / contact_radius  # 0 at seam -> 1 away from seam
            contact_ao = min_shade + (1.0 - min_shade) * (contact_t ** 0.65)

            # 2. Gentle Vagrant-Story directional crevice shading (subtle underside darkening)
            up_bias = 0.90 + 0.10 * max(-1.0, min(1.0, wn.z * 0.65 - wn.y * 0.35))
            if mat_name == "lantern_glass":
                shade = 1.0
            else:
                shade = max(min_shade, min(1.0, contact_ao * up_bias))
            vert_shades.append(shade)

        for poly in mesh.polygons:
            for loop_idx in poly.loop_indices:
                vi = mesh.loops[loop_idx].vertex_index
                s = vert_shades[vi]
                col_attr.data[loop_idx].color = (s, s, s, 1.0)


def set_flat_or_auto_shading(obj: bpy.types.Object, angle_deg: float = 38.0) -> None:
    """Keeps crisp forged bevels sharp while smoothing curved wood hafts and cylindrical brass."""
    if obj.type != "MESH" or obj.data is None:
        return
    mesh = obj.data
    # Mark smooth on all faces, then split sharp edges > angle_deg via Edge Split modifier
    for poly in mesh.polygons:
        poly.use_smooth = True
    mod = obj.modifiers.new(name="SharpBevels", type="EDGE_SPLIT")
    mod.use_edge_angle = True
    mod.split_angle = math.radians(angle_deg)
    mod.use_edge_sharp = True


def export_assembled_glb(
    name: str,
    part_objects: List[Tuple[bpy.types.Object, str]],
    out_glb: Path,
) -> Tuple[int, int]:
    """Exports all named weapon/tool parts into a clean, Y-up glTF 2.0 GLB and returns (verts, tris)."""
    bpy.ops.object.select_all(action="DESELECT")
    # Convert Blender Z-up construction or keep direct Y-up?
    # Note: sand3d constructs in Blender world coords (X, Y, Z), and glTF export maps Blender +Z -> glTF +Y
    # UNLESS export_yup=False. Since we construct directly in our glTF target frame (+Y=business end, +Z=forward/edge),
    # exporting with export_yup=False preserves exact coordinates 1:1 with Rusty Engine & studio motion grip!
    total_verts = 0
    total_tris = 0
    for obj, _mat in part_objects:
        if obj.type != "MESH":
            continue
        # Remove any zero-area/degenerate triangles (e.g., razor blade tips or closed wire seams) so
        # Rusty Engine's strict `rusty asset check` admits every sand3d GLB with 0 diagnostics.
        bm = bmesh.new()
        bm.from_mesh(obj.data)
        bmesh.ops.triangulate(bm, faces=bm.faces[:])
        mw = obj.matrix_world
        bad_faces = []
        for f in bm.faces:
            vs = [mw @ v.co for v in f.verts]
            if len(vs) != 3:
                bad_faces.append(f)
                continue
            area = 0.5 * (vs[1] - vs[0]).cross(vs[2] - vs[0]).length
            if area < 1e-8:
                bad_faces.append(f)
        if bad_faces:
            bmesh.ops.delete(bm, geom=bad_faces, context="FACES")
        bm.to_mesh(obj.data)
        bm.free()
        obj.data.update()

    deps = bpy.context.evaluated_depsgraph_get()
    for obj, _mat in part_objects:
        if obj.type != "MESH":
            continue
        obj.select_set(True)
        ev = obj.evaluated_get(deps)
        me = ev.to_mesh()
        total_verts += len(me.vertices)
        total_tris += sum(max(0, len(p.vertices) - 2) for p in me.polygons)
        ev.to_mesh_clear()

    # Build in native Blender/sand3d Z-up (+Z=business end, -Y=cutting edge/lens forward, +X=right);
    # standard glTF export_yup=True maps directly to glTF (+Y=business end, +Z=cutting edge/lens forward, +X=right)!
    out_glb.parent.mkdir(parents=True, exist_ok=True)
    bpy.ops.export_scene.gltf(
        filepath=str(out_glb),
        export_format="GLB",
        use_selection=True,
        export_yup=True,
        export_apply=True,
        export_materials="EXPORT",
        export_texcoords=True,
        export_normals=True,
        export_vertex_color="MATERIAL",
    )
    return total_verts, total_tris


def render_turntable_proof(
    part_objects: List[Tuple[bpy.types.Object, str]],
    out_png: Path,
    title: str,
) -> None:
    """Renders a crisp 2x2 multi-angle studio contact sheet (side, opposite 3/4, top-3/4, close-up joinery) via EEVEE."""
    # Compute combined world bounding box
    pts: List[Vector] = []
    for obj, _ in part_objects:
        if obj.type != "MESH":
            continue
        for corner in obj.bound_box:
            pts.append(obj.matrix_world @ Vector(corner))
    if not pts:
        return
    bmin = Vector((min(p.x for p in pts), min(p.y for p in pts), min(p.z for p in pts)))
    bmax = Vector((max(p.x for p in pts), max(p.y for p in pts), max(p.z for p in pts)))
    center = (bmin + bmax) * 0.5
    span = bmax - bmin
    radius = max(span.x, span.y, span.z, 0.08) * 0.5

    scene = bpy.context.scene
    scene.render.engine = "BLENDER_EEVEE"
    scene.render.resolution_x = 768
    scene.render.resolution_y = 768
    scene.render.resolution_percentage = 100
    scene.render.image_settings.file_format = "PNG"

    # Neutral warm-slate studio background so both dark iron and bright steel edges pop cleanly
    world = bpy.data.worlds.new("ProofWorld")
    scene.world = world
    world.use_nodes = True
    bg = world.node_tree.nodes.get("Background")
    if bg:
        bg.inputs["Color"].default_value = (0.24, 0.27, 0.31, 1.0)
        bg.inputs["Strength"].default_value = 0.9

    # 3-point warm afternoon studio lighting
    def add_light(lname: str, ltype: str, pos: Tuple[float, float, float], energy: float, color: Tuple[float, float, float]):
        ld = bpy.data.lights.new(name=lname, type=ltype)
        ld.energy = energy
        ld.color = color
        if ltype == "AREA":
            ld.size = max(radius * 2.5, 0.4)
        lo = bpy.data.objects.new(name=lname, object_data=ld)
        scene.collection.objects.link(lo)
        lo.location = center + Vector(pos)
        direction = center - lo.location
        lo.rotation_euler = direction.to_track_quat("-Z", "Y").to_euler()
        return lo

    d = max(radius * 3.0, 0.45)
    add_light("Key", "AREA", (d * 0.9, -d * 0.85, d * 0.75), 18.0 * (d * d), (1.0, 0.96, 0.88))
    add_light("Fill", "AREA", (-d * 1.0, -d * 0.55, d * 0.25), 7.5 * (d * d), (0.80, 0.88, 1.0))
    add_light("Rim", "AREA", (-d * 0.4, d * 0.95, d * 0.85), 11.0 * (d * d), (1.0, 0.94, 0.82))

    cam_data = bpy.data.cameras.new("ProofCam")
    cam_data.lens = 58.0
    cam_obj = bpy.data.objects.new("ProofCam", cam_data)
    scene.collection.objects.link(cam_obj)
    scene.camera = cam_obj

    # 4 views (Blender Z-up, -Y forward):
    # (1) crisp side profile (+X looking -X), (2) hero 3/4 (+X,-Y,+Z),
    # (3) opposite 3/4 (-X,+Y,+Z), (4) close-up on primary joinery contact point!
    cam_dist = radius * 3.25
    joinery_target = Vector((center.x, center.y, bmin.z + span.z * 0.72 if span.z > span.x * 1.4 else center.z))
    if "sabre" in title.lower():
        # Focus close-up on hilt/guard/ricasso joinery (around z = +0.08)
        joinery_target = Vector((0.0, -0.03, 0.08))
    elif "lantern" in title.lower():
        joinery_target = Vector((0.0, -0.04, 0.02))
    elif "hatchet" in title.lower():
        joinery_target = Vector((0.0, -0.03, 0.27))
    elif "pickaxe" in title.lower():
        joinery_target = Vector((0.0, 0.0, 0.52))

    views = [
        (center + Vector((cam_dist, 0.0, 0.0)), center, "Y"),
        (center + Vector((cam_dist * 0.78, -cam_dist * 0.62, cam_dist * 0.24)), center, "Y"),
        (center + Vector((-cam_dist * 0.76, cam_dist * 0.58, cam_dist * 0.22)), center, "Y"),
        (joinery_target + Vector((radius * 1.15, -radius * 0.95, radius * 0.32)), joinery_target, "Y"),
    ]

    tiles: List[np.ndarray] = []
    tmp_dir = out_png.parent / ".tmp_views"
    tmp_dir.mkdir(parents=True, exist_ok=True)
    for idx, (eye, target, up_axis) in enumerate(views):
        cam_obj.location = eye
        cam_obj.rotation_euler = (target - eye).to_track_quat("-Z", up_axis).to_euler()
        tpath = tmp_dir / f"v{idx}.png"
        scene.render.filepath = str(tpath)
        bpy.ops.render.render(write_still=True)
        img = bpy.data.images.load(str(tpath))
        arr = np.array(img.pixels[:], dtype=np.float32).reshape((768, 768, 4))
        tiles.append(arr)
        bpy.data.images.remove(img)
        tpath.unlink(missing_ok=True)

    # Stitch 2x2 (1536x1536) with 4px dark divider border
    border = 4
    w = 768 * 2 + border
    canvas = np.full((w, w, 4), (0.12, 0.14, 0.16, 1.0), dtype=np.float32)
    # Note: Blender pixel buffer is bottom-to-top
    canvas[768 + border :, :768, :] = tiles[0]  # top-left: side profile
    canvas[768 + border :, 768 + border :, :] = tiles[1]  # top-right: hero 3/4
    canvas[:768, :768, :] = tiles[2]  # bottom-left: opposite 3/4
    canvas[:768, 768 + border :, :] = tiles[3]  # bottom-right: joinery close-up

    out_png.parent.mkdir(parents=True, exist_ok=True)
    out_img = bpy.data.images.new("ProofSheet", width=w, height=w, alpha=True)
    out_img.pixels.foreach_set(canvas.ravel())
    out_img.filepath_raw = str(out_png)
    out_img.file_format = "PNG"
    out_img.save()
    bpy.data.images.remove(out_img)
