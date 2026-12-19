#!/usr/bin/env python3
"""Renders a 2x2 mechanical animation proof sheet directly from an exported rigged firearm GLB
so we can visually verify every animated joint (hammer/cock, frizzen, left hammer, rotating
cylinder, hinged loading lever, and ramrod entering the hollow muzzle bore(s)) before live playtesting.

Usage:
  blender --background --python authoring/tools/held/render_firearm_anim_proof.py -- \
    --glb authoring/assets/held/batch8-firearms/percussion_revolver.glb \
    --out authoring/assets/held/batch8-firearms/proofs/percussion_revolver_anim_proof.png
"""

from __future__ import annotations

import argparse
import math
import sys
from pathlib import Path
from typing import List, Tuple

import bpy
import numpy as np
from mathutils import Vector


def _imported_bounds() -> Tuple[Vector, Vector]:
    depsgraph = bpy.context.evaluated_depsgraph_get()
    pts: List[Vector] = []
    for obj in bpy.context.scene.objects:
        if obj.type != "MESH":
            continue
        ev = obj.evaluated_get(depsgraph)
        me = ev.to_mesh()
        mw = ev.matrix_world
        for v in me.vertices:
            pts.append(mw @ v.co)
        ev.to_mesh_clear()
    bmin = Vector((min(p.x for p in pts), min(p.y for p in pts), min(p.z for p in pts)))
    bmax = Vector((max(p.x for p in pts), max(p.y for p in pts), max(p.z for p in pts)))
    return bmin, bmax


def _setup_scene(center: Vector, span: Vector, tile_px: int = 512) -> bpy.types.Object:
    scene = bpy.context.scene
    scene.render.engine = "BLENDER_EEVEE"
    scene.render.resolution_x = tile_px
    scene.render.resolution_y = tile_px
    scene.render.resolution_percentage = 100
    scene.render.image_settings.file_format = "PNG"
    scene.render.image_settings.color_mode = "RGBA"
    scene.render.film_transparent = False

    world = bpy.data.worlds.new("AnimProofWorld")
    scene.world = world
    world.use_nodes = True
    bg = world.node_tree.nodes.get("Background")
    if bg:
        bg.inputs["Color"].default_value = (0.14, 0.16, 0.19, 1.0)
        bg.inputs["Strength"].default_value = 0.85

    d = max(span.length, 0.35) * 1.9
    for lname, pos, energy, col in [
        ("Key", (d * 1.1, -d * 0.6, d * 0.9), 26.0 * d * d, (1.0, 0.97, 0.92)),
        ("Fill", (-d * 0.9, d * 0.6, d * 0.6), 14.0 * d * d, (0.86, 0.92, 1.0)),
        ("Rim", (0.0, d * 1.1, -d * 0.4), 10.0 * d * d, (1.0, 0.95, 0.88)),
    ]:
        ld = bpy.data.lights.new(name=lname, type="AREA")
        ld.energy = energy
        ld.color = col
        ld.size = d * 0.9
        lo = bpy.data.objects.new(name=lname, object_data=ld)
        scene.collection.objects.link(lo)
        lo.location = center + Vector(pos)
        lo.rotation_euler = (center - lo.location).to_track_quat("-Z", "Y").to_euler()

    cam_data = bpy.data.cameras.new("ProofCam")
    cam_data.type = "ORTHO"
    cam_data.ortho_scale = max(span.x, span.y, span.z) * 1.12
    cam_data.clip_start = 0.005
    cam_data.clip_end = 25.0
    cam_obj = bpy.data.objects.new("ProofCam", cam_data)
    scene.collection.objects.link(cam_obj)
    scene.camera = cam_obj
    return cam_obj


def _select_action(arm_obj: bpy.types.Object, clip_name: str, frac: float) -> None:
    if not arm_obj.animation_data:
        return
    # Mute all NLA tracks and assign the target action directly for exact frame evaluation
    for tr in arm_obj.animation_data.nla_tracks:
        tr.mute = True
    act = bpy.data.actions.get(clip_name)
    if act is None:
        return
    arm_obj.animation_data.action = act
    f0, f1 = act.frame_range
    target = f0 + (f1 - f0) * frac
    bpy.context.scene.frame_set(int(round(target)))
    bpy.context.view_layer.update()


def main() -> int:
    argv = sys.argv[sys.argv.index("--") + 1 :] if "--" in sys.argv else []
    ap = argparse.ArgumentParser()
    ap.add_argument("--glb", type=Path, required=True)
    ap.add_argument("--out", type=Path, required=True)
    ap.add_argument("--tile", type=int, default=512)
    args = ap.parse_args(argv)

    bpy.ops.wm.read_factory_settings(use_empty=True)
    bpy.ops.import_scene.gltf(filepath=str(args.glb))

    arm_obj = next((o for o in bpy.context.scene.objects if o.type == "ARMATURE"), None)
    if arm_obj is None:
        raise SystemExit(f"No armature found in {args.glb}")

    # Default 4 proof stages tailored to what clips exist!
    # Each tuple: (clip, frac, eye_dir, focus_z_frac_or_None, zoom_factor)
    has_fire_left = bpy.data.actions.get("fire_left") is not None
    has_cylinder = "bone_cylinder" in arm_obj.pose.bones
    has_spring_bayonet = bpy.data.actions.get("bayonet_deploy") is not None

    if has_spring_bayonet:
        # Naval brass blunderbuss: idle (bayonet folded), cock, fire, bayonet_deploy (spring bayonet snapped forward!)
        stages = [
            ("idle", 0.5, (1.0, -0.18, 0.22), 0.52, 0.92),
            ("cock", 1.0, (0.88, -0.32, 0.42), 0.44, 0.56),
            ("fire", 0.55, (0.88, -0.32, 0.42), 0.44, 0.56),
            ("bayonet_deploy", 0.85, (0.95, -0.18, 0.25), 0.62, 1.08),
        ]
    elif has_fire_left:
        # Double-barrel fowler: tight lock closeups for cock/fire/fire_left, and muzzle+ramrod closeup for reload_ram!
        stages = [
            ("cock", 1.0, (0.90, -0.35, 0.45), 0.34, 0.36),
            ("fire", 0.55, (0.85, -0.30, 0.40), 0.34, 0.34),
            ("fire_left", 0.55, (-0.85, -0.30, 0.40), 0.34, 0.34),
            ("reload_ram", 0.44, (0.72, -0.25, 0.72), 0.86, 0.56),
        ]
    elif has_cylinder:
        # Percussion revolver: tight frame/cylinder/hammer views + full side view of hinged loading lever open!
        stages = [
            ("idle", 0.5, (1.0, -0.18, 0.22), 0.48, 0.92),
            ("cock", 1.0, (0.88, -0.32, 0.42), 0.42, 0.62),
            ("fire", 0.55, (0.90, -0.22, 0.32), 0.42, 0.62),
            ("reload_ram", 0.21, (0.95, -0.12, 0.25), 0.58, 0.98),
        ]
    else:
        # Single-barrel flintlock / percussion muzzleloader: lock closeups + muzzle ramrod-in-bore view!
        stages = [
            ("idle", 0.5, (1.0, -0.18, 0.22), 0.42, 0.52),
            ("cock", 1.0, (0.88, -0.32, 0.42), 0.38, 0.42),
            ("fire", 0.55, (0.88, -0.32, 0.42), 0.38, 0.42),
            ("reload_ram", 0.48, (0.70, -0.20, 0.72), 0.86, 0.58),
        ]

    bmin, bmax = _imported_bounds()
    base_span = bmax - bmin
    base_max = max(base_span.x, base_span.y, base_span.z)
    center = (bmin + bmax) * 0.5
    cam_obj = _setup_scene(center, base_span, tile_px=args.tile)

    tmp_dir = args.out.parent / ".tmp_anim"
    tmp_dir.mkdir(parents=True, exist_ok=True)
    tiles: List[np.ndarray] = []

    for idx, (clip, frac, eye_dir, focus_z_frac, zoom_fac) in enumerate(stages):
        _select_action(arm_obj, clip, frac)
        s_min, s_max = _imported_bounds()
        s_ctr = (s_min + s_max) * 0.5
        if focus_z_frac is not None:
            s_ctr.z = s_min.z + (s_max.z - s_min.z) * focus_z_frac
        cam_obj.data.ortho_scale = max(base_max * zoom_fac, 0.24)
        vdir = Vector(eye_dir).normalized()
        cam_obj.location = s_ctr + vdir * max(base_max * 2.2, 1.2)
        cam_obj.rotation_euler = (s_ctr - cam_obj.location).to_track_quat("-Z", "Y").to_euler()
        bpy.context.view_layer.update()

        tpath = tmp_dir / f"stage_{idx}.png"
        bpy.context.scene.render.filepath = str(tpath)
        bpy.ops.render.render(write_still=True)
        im = bpy.data.images.load(str(tpath))
        arr = np.flipud(np.array(im.pixels[:], dtype=np.float32).reshape((args.tile, args.tile, 4)))
        bpy.data.images.remove(im)
        tpath.unlink(missing_ok=True)
        tiles.append(arr)

    s = args.tile
    sheet = np.zeros((s * 2, s * 2, 4), dtype=np.float32)
    for arr, (ry, rx) in zip(tiles, [(0, 0), (0, s), (s, 0), (s, s)]):
        sheet[ry : ry + s, rx : rx + s, :] = arr

    args.out.parent.mkdir(parents=True, exist_ok=True)
    out_im = bpy.data.images.new(args.out.stem, width=s * 2, height=s * 2, alpha=True)
    out_im.pixels.foreach_set(np.flipud(sheet).ravel().astype(np.float32))
    out_im.filepath_raw = str(args.out)
    out_im.file_format = "PNG"
    out_im.save()
    bpy.data.images.remove(out_im)
    print(f"[ANIM-PROOF] {args.out}")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
