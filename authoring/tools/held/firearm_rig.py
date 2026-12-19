#!/usr/bin/env python3
"""Rigged 19th-century firearm armature builder, NLA clip baker, and glTF 2.0 GLB exporter
for Wandering Years (flintlocks & percussion caplocks).

Every firearm follows the exact same canonical held coordinate frame as all other
content/game/held/*.glb assets:
  Blender (0, 0, 0) = right hand palm grip on wrist/pistol grip
  Blender +Z -> glTF +Y = barrel / muzzle forward (maps to FPS -Z via CanonicalHeldTurn)
  Blender -Y -> glTF +Z = top of barrel / sights / hammer spur (maps to FPS +Y)
  Blender +X -> glTF +X = right side of firearm (lockplate, cock/hammer, frizzen, pan/nipple)

Moving mechanical groups are rigidly skin-weighted (1.0) to named bones under `bone_root`:
  - `bone_root`    : stock, barrel, lockplate, trigger guard, brass furniture
  - `bone_hammer`  : flintlock gooseneck cock + jaws + flint, OR percussion dolphin hammer
  - `bone_frizzen` : (flintlocks only) L-shaped steel frizzen + pan cover
  - `bone_trigger` : curved firing trigger
  - `bone_ramrod`  : under-barrel ramrod (slides out, aligns with hollow muzzle bore, rams, reseats)

Baked glTF animation clips exported via NLA tracks:
  - `idle`       : ready/half-cock resting pose, ramrod seated in pipes
  - `cock`       : hammer/cock draws back smoothly to full-cock
  - `fire`       : trigger pulls, hammer/cock snaps forward, flintlock frizzen kicks open
  - `reload_ram` : ramrod draws forward out of pipes, lifts to bore centerline, rams down hollow barrel, reseats
"""

from __future__ import annotations

import math
from dataclasses import dataclass, field
from pathlib import Path
from typing import Dict, List, Optional, Tuple

import bmesh
import bpy
from mathutils import Euler, Vector


@dataclass(frozen=True)
class FirearmRigSpec:
    """Exact Blender-space pivot coordinates and animation geometry for one rigged firearm."""

    lock_kind: str  # "flintlock" or "percussion"
    hammer_pivot: Tuple[float, float, float]
    trigger_pivot: Tuple[float, float, float]
    ramrod_pivot: Tuple[float, float, float]
    bore_y: float              # Blender Y of hollow barrel bore centerline
    muzzle_z: float            # Blender Z of muzzle mouth
    ramrod_y: float            # Blender Y of seated under-barrel ramrod centerline
    ramrod_draw_dz: float      # How far forward (+Z) ramrod slides to clear muzzle & flip
    ramrod_ram_depth: float    # How far down (-Z) ramrod plunges into the hollow barrel bore
    frizzen_pivot: Optional[Tuple[float, float, float]] = None
    # Hammer angles in degrees around local +X (negative = cock backward toward -Z/-Y, positive = fall forward toward +Z)
    hammer_rest_deg: float = 0.0
    hammer_half_cock_deg: float = -22.0
    hammer_full_cock_deg: float = -56.0
    hammer_strike_deg: float = +18.0
    frizzen_open_deg: float = +68.0
    trigger_pull_deg: float = +22.0
    # Maps object.name -> bone name (unlisted objects default to "bone_root")
    part_bones: Dict[str, str] = field(default_factory=dict)


def _clean_and_apply_bevels(obj: bpy.types.Object) -> None:
    """Applies any EDGE_SPLIT modifier, triangulates, and removes zero-area faces for strict rusty asset check."""
    bpy.context.view_layer.objects.active = obj
    for mod in list(obj.modifiers):
        if mod.type == "EDGE_SPLIT":
            try:
                bpy.ops.object.modifier_apply(modifier=mod.name)
            except RuntimeError:
                pass
    bm = bmesh.new()
    bm.from_mesh(obj.data)
    bmesh.ops.triangulate(bm, faces=bm.faces[:])
    mw = obj.matrix_world
    bad = []
    for f in bm.faces:
        vs = [mw @ v.co for v in f.verts]
        if len(vs) != 3 or 0.5 * (vs[1] - vs[0]).cross(vs[2] - vs[0]).length < 1e-8:
            bad.append(f)
    if bad:
        bmesh.ops.delete(bm, geom=bad, context="FACES")
    bm.to_mesh(obj.data)
    bm.free()
    obj.data.update()


def _create_armature(name: str, spec: FirearmRigSpec) -> bpy.types.Object:
    arm_data = bpy.data.armatures.new(f"{name}_armature")
    arm_obj = bpy.data.objects.new(f"{name}_rig", arm_data)
    bpy.context.collection.objects.link(arm_obj)
    bpy.context.view_layer.objects.active = arm_obj
    bpy.ops.object.mode_set(mode="EDIT")

    eb = arm_data.edit_bones

    def add_bone(bname: str, head: Tuple[float, float, float], tail_offset: Tuple[float, float, float], parent_name: Optional[str]) -> None:
        b = eb.new(bname)
        h = Vector(head)
        b.head = h
        b.tail = h + Vector(tail_offset)
        # In Blender, a bone pointing along world +Y has roll=0 -> X=-X_w, Z=-Z_w; roll=pi yields exact identity (X=+X_w, Y=+Y_w, Z=+Z_w)!
        b.roll = math.pi
        if parent_name:
            b.parent = eb[parent_name]
            b.use_connect = False

    # Note: bone tail along +Z gives clean canonical alignment where pose bone local X == world +X (left-right hinge axis!),
    # local Y == world +Y (downward toward trigger/ramrod), and local Z == world +Z (barrel forward!).
    # Wait: Blender edit-bone default +Y is along head->tail!
    # So if head->tail points along +Y (world down), then local X = world +X, local Y = world +Y, local Z = world +Z!
    # That makes pose bone location/rotation 1:1 with Blender world axes (+X right, +Y down, +Z forward)!
    add_bone("bone_root", (0.0, 0.0, 0.0), (0.0, 0.05, 0.0), None)
    add_bone("bone_hammer", spec.hammer_pivot, (0.0, 0.035, 0.0), "bone_root")
    if spec.frizzen_pivot is not None:
        add_bone("bone_frizzen", spec.frizzen_pivot, (0.0, 0.030, 0.0), "bone_root")
    add_bone("bone_trigger", spec.trigger_pivot, (0.0, 0.028, 0.0), "bone_root")
    add_bone("bone_ramrod", spec.ramrod_pivot, (0.0, 0.040, 0.0), "bone_root")

    bpy.ops.object.mode_set(mode="OBJECT")
    return arm_obj


def _key_pose(
    arm_obj: bpy.types.Object,
    frame: int,
    hammer_deg: float = 0.0,
    frizzen_deg: float = 0.0,
    trigger_deg: float = 0.0,
    ramrod_loc: Tuple[float, float, float] = (0.0, 0.0, 0.0),
    ramrod_rot_x_deg: float = 0.0,
) -> None:
    pb = arm_obj.pose.bones

    def set_rot(bname: str, deg_x: float) -> None:
        if bname not in pb:
            return
        b = pb[bname]
        b.rotation_mode = "XYZ"
        b.rotation_euler = Euler((math.radians(deg_x), 0.0, 0.0), "XYZ")
        b.keyframe_insert(data_path="rotation_euler", frame=frame)

    set_rot("bone_hammer", hammer_deg)
    set_rot("bone_frizzen", frizzen_deg)
    set_rot("bone_trigger", trigger_deg)

    if "bone_ramrod" in pb:
        rb = pb["bone_ramrod"]
        rb.rotation_mode = "XYZ"
        rb.location = Vector(ramrod_loc)
        rb.rotation_euler = Euler((math.radians(ramrod_rot_x_deg), 0.0, 0.0), "XYZ")
        rb.keyframe_insert(data_path="location", frame=frame)
        rb.keyframe_insert(data_path="rotation_euler", frame=frame)


def _push_action_to_nla(arm_obj: bpy.types.Object, action_name: str, start_frame: int, end_frame: int) -> None:
    action = arm_obj.animation_data.action
    action.name = action_name
    track = arm_obj.animation_data.nla_tracks.new()
    track.name = action_name
    strip = track.strips.new(action_name, start_frame, action)
    strip.action_frame_start = start_frame
    strip.action_frame_end = end_frame
    arm_obj.animation_data.action = None


def _build_firearm_clips(arm_obj: bpy.types.Object, spec: FirearmRigSpec) -> List[str]:
    """Creates 4 baked NLA animation clips: idle, cock, fire, reload_ram (30 fps)."""
    scene = bpy.context.scene
    scene.render.fps = 30
    arm_obj.animation_data_create()

    # Verify pose-bone local axes: head->tail = +Y, roll = 0 -> local X=+X, local Y=+Y, local Z=+Z!
    # Rotation around +X by +theta moves (0, -1, 0) [up/-Y] toward (0, 0, -1) [back/-Z]!
    # Wait: right-hand rule around +X: thumb along +X, fingers curl +Y -> +Z -> -Y -> -Z!
    # So +theta around +X moves -Y (up) -> +Z (forward!!), and -theta around +X moves -Y (up) -> -Z (backward/cocking!!)!
    # That matches hammer_full_cock_deg < 0 (cock backward!) and hammer_strike_deg > 0 (snap forward!) 100%!
    # And for trigger (hanging down along +Y): +theta moves +Y -> +Z (forward), so pulling trigger BACK toward -Z is -trigger_pull_deg!
    dy_to_bore = spec.bore_y - spec.ramrod_y  # negative (lifting up from under-barrel +Y to bore centerline -Y)
    dz_draw = spec.ramrod_draw_dz             # positive (sliding out forward +Z clear of muzzle)
    # After sliding forward & lifting onto bore axis, plunging down into hollow bore moves back in -Z by ramrod_ram_depth!
    dz_bore_entry = dz_draw * 0.92
    dz_bore_bottom = dz_bore_entry - spec.ramrod_ram_depth

    clips: List[str] = []

    # 1. `idle` (0.5s loop): hammer at half-cock ready, frizzen closed, ramrod seated
    arm_obj.animation_data.action = bpy.data.actions.new("idle")
    _key_pose(arm_obj, 1, hammer_deg=spec.hammer_half_cock_deg, frizzen_deg=0.0, trigger_deg=0.0)
    _key_pose(arm_obj, 16, hammer_deg=spec.hammer_half_cock_deg, frizzen_deg=0.0, trigger_deg=0.0)
    _push_action_to_nla(arm_obj, "idle", 1, 16)
    clips.append("idle")

    # 2. `cock` (0.37s): draws hammer/cock smoothly back from half-cock to full-cock notch
    arm_obj.animation_data.action = bpy.data.actions.new("cock")
    _key_pose(arm_obj, 1, hammer_deg=spec.hammer_half_cock_deg, frizzen_deg=0.0, trigger_deg=0.0)
    _key_pose(arm_obj, 8, hammer_deg=spec.hammer_full_cock_deg - 4.0, frizzen_deg=0.0, trigger_deg=0.0)
    _key_pose(arm_obj, 12, hammer_deg=spec.hammer_full_cock_deg, frizzen_deg=0.0, trigger_deg=0.0)
    _push_action_to_nla(arm_obj, "cock", 1, 12)
    clips.append("cock")

    # 3. `fire` (0.47s): trigger pulls back, hammer/cock snaps violently forward onto nipple/frizzen, frizzen flips open!
    arm_obj.animation_data.action = bpy.data.actions.new("fire")
    _key_pose(arm_obj, 1, hammer_deg=spec.hammer_full_cock_deg, frizzen_deg=0.0, trigger_deg=0.0)
    _key_pose(arm_obj, 3, hammer_deg=spec.hammer_full_cock_deg, frizzen_deg=0.0, trigger_deg=-spec.trigger_pull_deg)
    _key_pose(arm_obj, 5, hammer_deg=spec.hammer_strike_deg, frizzen_deg=spec.frizzen_open_deg * 0.55, trigger_deg=-spec.trigger_pull_deg)
    _key_pose(arm_obj, 7, hammer_deg=spec.hammer_strike_deg, frizzen_deg=spec.frizzen_open_deg, trigger_deg=-spec.trigger_pull_deg * 0.6)
    _key_pose(arm_obj, 15, hammer_deg=spec.hammer_strike_deg, frizzen_deg=spec.frizzen_open_deg, trigger_deg=0.0)
    _push_action_to_nla(arm_obj, "fire", 1, 15)
    clips.append("fire")

    # 4. `reload_ram` (1.60s): hammer lifts to half-cock, ramrod draws forward (+Z_w == -Z_b) out of under-barrel pipes,
    #    lifts cleanly to hollow muzzle bore centerline (+Y_b == +Y_w), tamps twice deep into the hollow barrel, withdraws, and reseats!
    arm_obj.animation_data.action = bpy.data.actions.new("reload_ram")
    _key_pose(arm_obj, 1,  hammer_deg=spec.hammer_half_cock_deg, frizzen_deg=spec.frizzen_open_deg, ramrod_loc=(0.0, 0.0, 0.0))
    # Draw ramrod straight forward out of pipes (+Z_world = -Z_bone)
    _key_pose(arm_obj, 10, hammer_deg=spec.hammer_half_cock_deg, frizzen_deg=spec.frizzen_open_deg, ramrod_loc=(0.0, 0.0, -dz_draw))
    # Lift up onto hollow muzzle bore axis
    _key_pose(arm_obj, 16, hammer_deg=spec.hammer_half_cock_deg, frizzen_deg=spec.frizzen_open_deg, ramrod_loc=(0.0, dy_to_bore, -dz_bore_entry))
    # Tamp 1 deep down the hollow barrel bore!
    _key_pose(arm_obj, 23, hammer_deg=spec.hammer_half_cock_deg, frizzen_deg=spec.frizzen_open_deg, ramrod_loc=(0.0, dy_to_bore, -dz_bore_bottom))
    # Lift slightly & Tamp 2 firmly seating ball & wadding!
    _key_pose(arm_obj, 27, hammer_deg=spec.hammer_half_cock_deg, frizzen_deg=spec.frizzen_open_deg, ramrod_loc=(0.0, dy_to_bore, -(dz_bore_bottom + spec.ramrod_ram_depth * 0.42)))
    _key_pose(arm_obj, 31, hammer_deg=spec.hammer_half_cock_deg, frizzen_deg=spec.frizzen_open_deg, ramrod_loc=(0.0, dy_to_bore, -dz_bore_bottom))
    # Withdraw straight out of bore
    _key_pose(arm_obj, 37, hammer_deg=spec.hammer_half_cock_deg, frizzen_deg=spec.frizzen_open_deg * 0.4, ramrod_loc=(0.0, dy_to_bore, -dz_bore_entry))
    # Drop back to under-barrel pipe line & close frizzen
    _key_pose(arm_obj, 42, hammer_deg=spec.hammer_half_cock_deg, frizzen_deg=0.0, ramrod_loc=(0.0, 0.0, -dz_draw))
    # Slide cleanly home into under-barrel brass pipes!
    _key_pose(arm_obj, 49, hammer_deg=spec.hammer_half_cock_deg, frizzen_deg=0.0, ramrod_loc=(0.0, 0.0, 0.0))
    _push_action_to_nla(arm_obj, "reload_ram", 1, 49)
    clips.append("reload_ram")

    # Reset pose to neutral rest before export
    _key_pose(arm_obj, 1, hammer_deg=0.0, frizzen_deg=0.0, trigger_deg=0.0, ramrod_loc=(0.0, 0.0, 0.0))
    for b in arm_obj.pose.bones:
        b.location = Vector((0.0, 0.0, 0.0))
        b.rotation_euler = Euler((0.0, 0.0, 0.0), "XYZ")
    return clips


def export_rigged_firearm_glb(
    name: str,
    part_objects: List[Tuple[bpy.types.Object, str]],
    spec: FirearmRigSpec,
    out_glb: Path,
) -> Tuple[int, int, List[str]]:
    """Skins all parts onto a clean bone armature, bakes idle/cock/fire/reload_ram NLA clips,
    and exports a single glTF 2.0 rigged GLB ready for Rusty Engine."""
    mesh_objs: List[bpy.types.Object] = []
    for obj, _mat in part_objects:
        if obj.type != "MESH":
            continue
        _clean_and_apply_bevels(obj)
        bone_name = spec.part_bones.get(obj.name, "bone_root")
        obj.vertex_groups.clear()
        vg = obj.vertex_groups.new(name=bone_name)
        all_idx = [v.index for v in obj.data.vertices]
        if all_idx:
            vg.add(all_idx, 1.0, "REPLACE")
        mesh_objs.append(obj)

    # Join all firearm parts into one clean skinned mesh (preserving per-part materials, UVs, Col vertex colors, and bone weights!)
    bpy.ops.object.select_all(action="DESELECT")
    for obj in mesh_objs:
        obj.select_set(True)
    bpy.context.view_layer.objects.active = mesh_objs[0]
    bpy.ops.object.transform_apply(location=True, rotation=True, scale=True)
    if len(mesh_objs) > 1:
        bpy.ops.object.join()
    joined = bpy.context.view_layer.objects.active
    joined.name = f"{name}_mesh"

    arm_obj = _create_armature(name, spec)
    joined.parent = arm_obj
    mod = joined.modifiers.new(name="Armature", type="ARMATURE")
    mod.object = arm_obj
    mod.use_vertex_groups = True

    clips = _build_firearm_clips(arm_obj, spec)

    total_verts = len(joined.data.vertices)
    total_tris = sum(max(0, len(p.vertices) - 2) for p in joined.data.polygons)

    bpy.ops.object.select_all(action="DESELECT")
    arm_obj.select_set(True)
    joined.select_set(True)
    bpy.context.view_layer.objects.active = arm_obj

    out_glb.parent.mkdir(parents=True, exist_ok=True)
    bpy.ops.export_scene.gltf(
        filepath=str(out_glb),
        export_format="GLB",
        use_selection=True,
        export_yup=True,
        export_apply=False,
        export_skins=True,
        export_animations=True,
        export_animation_mode="NLA_TRACKS",
        export_bake_animation=True,
        export_materials="EXPORT",
        export_texcoords=True,
        export_normals=True,
        export_vertex_color="MATERIAL",
    )
    return total_verts, total_tris, clips
