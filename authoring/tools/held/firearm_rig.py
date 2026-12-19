#!/usr/bin/env python3
"""Rigged 19th-century firearm armature builder, NLA clip baker, and glTF 2.0 GLB exporter
for Wandering Years (flintlocks, percussion caplocks, double-barrel fowlers, and cap-and-ball revolvers).

Every firearm follows the exact same canonical held coordinate frame as all other
content/game/held/*.glb assets:
  Blender (0, 0, 0) = right hand palm grip on wrist/pistol grip
  Blender +Z -> glTF +Y = barrel / muzzle forward (maps to FPS -Z via CanonicalHeldTurn)
  Blender -Y -> glTF +Z = top of barrel / sights / hammer spur (maps to FPS +Y)
  Blender +X -> glTF +X = right side of firearm (lockplate, cock/hammer, frizzen, pan/nipple)

Moving mechanical groups are rigidly skin-weighted (1.0) to named bones under `bone_root`:
  - `bone_root`          : stock, barrel(s), frame/lockplate, trigger guard, brass furniture
  - `bone_hammer`        : primary/right hammer (flintlock gooseneck cock, dolphin hammer, or central revolver hammer)
  - `bone_hammer_l`      : (double-barrel only) left dolphin percussion hammer
  - `bone_frizzen`       : (flintlocks only) L-shaped steel frizzen + pan cover
  - `bone_trigger`       : primary/front firing trigger
  - `bone_trigger_l`     : (double-barrel only) rear/left firing trigger
  - `bone_ramrod`        : (muzzleloaders) under-barrel ramrod (slides out, aligns with hollow bore(s), rams, reseats; or swings out on captive cavalry swivel)
  - `bone_cylinder`      : (revolvers) 6-chamber rotating percussion cylinder (indexes 60 deg on cock & reload)
  - `bone_loading_lever` : (revolvers) hinged under-barrel rammer lever (swings down to seat balls in reload_ram)
  - `bone_bayonet`       : (military long arms) standardized muzzle mount joint for attaching standalone socket/sword bayonet GLBs via MeshJointAttachment
  - `bone_stock`         : (dragoon revolver) standardized rear grip mount joint for attaching a detachable shoulder stock GLB via MeshJointAttachment
  - `bone_spring_bayonet`: (blunderbuss) animated under-barrel folding spring bayonet (snaps forward in `bayonet_deploy`)

Baked glTF animation clips exported via NLA tracks:
  - `idle`           : ready/half-cock resting pose, ramrod seated / lever latched / spring bayonet folded
  - `cock`           : hammer(s) draw back smoothly to full-cock (plus cylinder indexes 60 deg on revolvers)
  - `fire`           : trigger pulls, hammer snaps forward (flintlock frizzen kicks open)
  - `fire_left`      : (double-barrel only) rear trigger pulls, left hammer snaps forward onto left cap
  - `reload_ram`     : muzzleloaders draw ramrod & tamp hollow bore(s); cavalry carbines swing captive swivel ramrod; revolvers cycle hinged loading lever
  - `bayonet_deploy` : (spring-bayonet arms only) snaps folded under-barrel spring bayonet forward into locked thrust position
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

    lock_kind: str  # "flintlock", "percussion", "double_percussion", or "revolver"
    hammer_pivot: Tuple[float, float, float]
    trigger_pivot: Tuple[float, float, float]
    ramrod_pivot: Optional[Tuple[float, float, float]] = None
    bore_y: float = -0.044
    muzzle_z: float = 0.30
    ramrod_y: float = -0.014
    ramrod_draw_dz: float = 0.0
    ramrod_ram_depth: float = 0.0
    # Optional flintlock frizzen
    frizzen_pivot: Optional[Tuple[float, float, float]] = None
    # Optional double-barrel left hammer, left trigger, and twin bore X offsets (+X right, -X left)
    hammer_l_pivot: Optional[Tuple[float, float, float]] = None
    trigger_l_pivot: Optional[Tuple[float, float, float]] = None
    twin_bore_half_x: float = 0.0
    # Optional percussion revolver rotating cylinder & hinged under-barrel loading lever
    cylinder_pivot: Optional[Tuple[float, float, float]] = None
    cylinder_step_deg: float = 60.0  # 60 deg for 6-chamber revolvers/pepperboxes, 72 deg for 5-chamber revolving rifle
    loading_lever_pivot: Optional[Tuple[float, float, float]] = None
    loading_lever_open_deg: float = +52.0
    # Optional Sharps-style falling-block breech-loader under-lever & vertical sliding breech block
    breech_lever_pivot: Optional[Tuple[float, float, float]] = None
    breech_lever_open_deg: float = -68.0  # negative swings rearward (-Z) trigger-guard loop downward (+Y)
    breech_block_pivot: Optional[Tuple[float, float, float]] = None
    breech_block_drop_dy: float = 0.026   # positive local +Y (= world +Y) drops vertical steel breech block open
    # Optional standardized muzzle bayonet mount joint (`bone_bayonet`) for runtime MeshJointAttachment
    bayonet_mount_pivot: Optional[Tuple[float, float, float]] = None
    # Optional standardized rear shoulder-stock mount joint (`bone_stock`) for runtime MeshJointAttachment
    stock_mount_pivot: Optional[Tuple[float, float, float]] = None
    # Optional animated folding under-barrel spring bayonet (e.g. naval blunderbuss)
    spring_bayonet_pivot: Optional[Tuple[float, float, float]] = None
    spring_bayonet_deploy_deg: float = -176.0  # swings down-and-forward from folded (-Z) to locked forward (+Z)!
    # Optional captive hinged swivel ramrod (cavalry carbines) swinging out on its muzzle stirrup instead of sliding free
    captive_swivel_ramrod: bool = False
    swivel_open_deg: float = +135.0
    # Angles in degrees around bone local +X (with roll=pi: negative=cock back toward -Z, positive=strike forward / lever swing down)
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
        # With tail along world +Y and roll=pi, Blender's bone matrix is diag(-1, +1, -1):
        #   local +X = -X_w (so negative X-rot cocks hammer back, positive X-rot strikes forward / opens frizzen / swings lever down)
        #   local +Y = +Y_w (so negative Y-loc lifts up toward bore)
        #   local +Z = -Z_w (so negative Z-loc slides forward toward muzzle, and Z-rot rotates cylinder cleanly around barrel axis!)
        b.roll = math.pi
        if parent_name:
            b.parent = eb[parent_name]
            b.use_connect = False

    add_bone("bone_root", (0.0, 0.0, 0.0), (0.0, 0.05, 0.0), None)
    add_bone("bone_hammer", spec.hammer_pivot, (0.0, 0.035, 0.0), "bone_root")
    if spec.hammer_l_pivot is not None:
        add_bone("bone_hammer_l", spec.hammer_l_pivot, (0.0, 0.035, 0.0), "bone_root")
    if spec.frizzen_pivot is not None:
        add_bone("bone_frizzen", spec.frizzen_pivot, (0.0, 0.030, 0.0), "bone_root")
    add_bone("bone_trigger", spec.trigger_pivot, (0.0, 0.028, 0.0), "bone_root")
    if spec.trigger_l_pivot is not None:
        add_bone("bone_trigger_l", spec.trigger_l_pivot, (0.0, 0.028, 0.0), "bone_root")
    if spec.ramrod_pivot is not None:
        add_bone("bone_ramrod", spec.ramrod_pivot, (0.0, 0.040, 0.0), "bone_root")
    if spec.cylinder_pivot is not None:
        add_bone("bone_cylinder", spec.cylinder_pivot, (0.0, 0.030, 0.0), "bone_root")
    if spec.loading_lever_pivot is not None:
        add_bone("bone_loading_lever", spec.loading_lever_pivot, (0.0, 0.035, 0.0), "bone_root")
    if spec.breech_lever_pivot is not None:
        add_bone("bone_breech_lever", spec.breech_lever_pivot, (0.0, 0.035, 0.0), "bone_root")
    if spec.breech_block_pivot is not None:
        add_bone("bone_breech_block", spec.breech_block_pivot, (0.0, 0.030, 0.0), "bone_root")
    if spec.bayonet_mount_pivot is not None:
        # Canonical held glTF orientation on `bone_bayonet`: tail along +Z_B (+Y_glTF forward), roll=0 ->
        # bone (+X, +Y, +Z) == glTF (+X right, +Y forward, +Z up), matching every standalone bayonet GLB with Identity rotation!
        bb = eb.new("bone_bayonet")
        bh = Vector(spec.bayonet_mount_pivot)
        bb.head = bh
        bb.tail = bh + Vector((0.0, 0.0, 0.040))
        bb.roll = 0.0
        bb.parent = eb["bone_root"]
        bb.use_connect = False
    if spec.stock_mount_pivot is not None:
        # Same canonical held glTF orientation on `bone_stock` so detachable shoulder stocks attach with Identity rotation!
        bs = eb.new("bone_stock")
        sh = Vector(spec.stock_mount_pivot)
        bs.head = sh
        bs.tail = sh + Vector((0.0, 0.0, 0.040))
        bs.roll = 0.0
        bs.parent = eb["bone_root"]
        bs.use_connect = False
    if spec.spring_bayonet_pivot is not None:
        add_bone("bone_spring_bayonet", spec.spring_bayonet_pivot, (0.0, 0.035, 0.0), "bone_root")

    bpy.ops.object.mode_set(mode="OBJECT")
    return arm_obj


def _key_pose(
    arm_obj: bpy.types.Object,
    frame: int,
    hammer_deg: float = 0.0,
    hammer_l_deg: Optional[float] = None,
    frizzen_deg: float = 0.0,
    trigger_deg: float = 0.0,
    trigger_l_deg: float = 0.0,
    ramrod_loc: Tuple[float, float, float] = (0.0, 0.0, 0.0),
    ramrod_rot_x_deg: float = 0.0,
    cylinder_deg: float = 0.0,
    lever_deg: float = 0.0,
    breech_lever_deg: float = 0.0,
    breech_block_dy: float = 0.0,
    spring_bayonet_deg: float = 0.0,
) -> None:
    pb = arm_obj.pose.bones

    def set_rot(bname: str, rx_deg: float = 0.0, rz_deg: float = 0.0) -> None:
        if bname not in pb:
            return
        b = pb[bname]
        b.rotation_mode = "XYZ"
        b.rotation_euler = Euler((math.radians(rx_deg), 0.0, math.radians(rz_deg)), "XYZ")
        b.keyframe_insert(data_path="rotation_euler", frame=frame)

    set_rot("bone_hammer", rx_deg=hammer_deg)
    set_rot("bone_hammer_l", rx_deg=hammer_deg if hammer_l_deg is None else hammer_l_deg)
    set_rot("bone_frizzen", rx_deg=frizzen_deg)
    set_rot("bone_trigger", rx_deg=trigger_deg)
    set_rot("bone_trigger_l", rx_deg=trigger_l_deg)
    set_rot("bone_cylinder", rz_deg=cylinder_deg)
    set_rot("bone_loading_lever", rx_deg=lever_deg)
    set_rot("bone_breech_lever", rx_deg=breech_lever_deg)
    set_rot("bone_spring_bayonet", rx_deg=spring_bayonet_deg)

    if "bone_breech_block" in pb:
        bb = pb["bone_breech_block"]
        bb.location = Vector((0.0, breech_block_dy, 0.0))
        bb.keyframe_insert(data_path="location", frame=frame)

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
    """Creates baked NLA animation clips: idle, cock, fire, (fire_left), reload_ram (30 fps)."""
    scene = bpy.context.scene
    scene.render.fps = 30
    arm_obj.animation_data_create()

    dy_to_bore = spec.bore_y - spec.ramrod_y
    dz_draw = spec.ramrod_draw_dz
    dz_bore_entry = dz_draw * 0.92
    dz_bore_bottom = dz_bore_entry - spec.ramrod_ram_depth
    is_revolver = spec.lock_kind == "revolver"
    is_double = spec.lock_kind == "double_percussion"
    is_breech = spec.lock_kind == "breech_percussion"
    cyl_step = spec.cylinder_step_deg
    clips: List[str] = []

    # 1. `idle` (0.5s loop): hammer(s) at half-cock ready, frizzen closed, ramrod seated / lever latched
    arm_obj.animation_data.action = bpy.data.actions.new("idle")
    _key_pose(arm_obj, 1, hammer_deg=spec.hammer_half_cock_deg, frizzen_deg=0.0, trigger_deg=0.0, cylinder_deg=0.0, lever_deg=0.0)
    _key_pose(arm_obj, 16, hammer_deg=spec.hammer_half_cock_deg, frizzen_deg=0.0, trigger_deg=0.0, cylinder_deg=0.0, lever_deg=0.0)
    _push_action_to_nla(arm_obj, "idle", 1, 16)
    clips.append("idle")

    # 2. `cock` (0.37s): draws hammer(s) smoothly back to full-cock (and rotates revolver cylinder one chamber!)
    arm_obj.animation_data.action = bpy.data.actions.new("cock")
    _key_pose(arm_obj, 1, hammer_deg=spec.hammer_half_cock_deg, cylinder_deg=0.0)
    _key_pose(arm_obj, 8, hammer_deg=spec.hammer_full_cock_deg - 4.0, cylinder_deg=(cyl_step * 0.87) if is_revolver else 0.0)
    _key_pose(arm_obj, 12, hammer_deg=spec.hammer_full_cock_deg, cylinder_deg=cyl_step if is_revolver else 0.0)
    _push_action_to_nla(arm_obj, "cock", 1, 12)
    clips.append("cock")

    # 3. `fire` (0.47s): primary/right trigger pulls, primary/right hammer snaps forward, flintlock frizzen kicks open!
    arm_obj.animation_data.action = bpy.data.actions.new("fire")
    l_hold = spec.hammer_full_cock_deg if is_double else None
    _key_pose(arm_obj, 1, hammer_deg=spec.hammer_full_cock_deg, hammer_l_deg=l_hold, frizzen_deg=0.0, trigger_deg=0.0)
    _key_pose(arm_obj, 3, hammer_deg=spec.hammer_full_cock_deg, hammer_l_deg=l_hold, frizzen_deg=0.0, trigger_deg=-spec.trigger_pull_deg)
    _key_pose(arm_obj, 5, hammer_deg=spec.hammer_strike_deg, hammer_l_deg=l_hold, frizzen_deg=spec.frizzen_open_deg * 0.55, trigger_deg=-spec.trigger_pull_deg)
    _key_pose(arm_obj, 7, hammer_deg=spec.hammer_strike_deg, hammer_l_deg=l_hold, frizzen_deg=spec.frizzen_open_deg, trigger_deg=-spec.trigger_pull_deg * 0.6)
    _key_pose(arm_obj, 15, hammer_deg=spec.hammer_strike_deg, hammer_l_deg=l_hold, frizzen_deg=spec.frizzen_open_deg, trigger_deg=0.0)
    _push_action_to_nla(arm_obj, "fire", 1, 15)
    clips.append("fire")

    # 3b. `fire_left` (double-barrel fowler only): left trigger pulls, left hammer snaps onto left percussion cap!
    if is_double:
        arm_obj.animation_data.action = bpy.data.actions.new("fire_left")
        _key_pose(arm_obj, 1, hammer_deg=spec.hammer_strike_deg, hammer_l_deg=spec.hammer_full_cock_deg, trigger_l_deg=0.0)
        _key_pose(arm_obj, 3, hammer_deg=spec.hammer_strike_deg, hammer_l_deg=spec.hammer_full_cock_deg, trigger_l_deg=-spec.trigger_pull_deg)
        _key_pose(arm_obj, 5, hammer_deg=spec.hammer_strike_deg, hammer_l_deg=spec.hammer_strike_deg, trigger_l_deg=-spec.trigger_pull_deg)
        _key_pose(arm_obj, 15, hammer_deg=spec.hammer_strike_deg, hammer_l_deg=spec.hammer_strike_deg, trigger_l_deg=0.0)
        _push_action_to_nla(arm_obj, "fire_left", 1, 15)
        clips.append("fire_left")

    # 4. `reload_ram`:
    arm_obj.animation_data.action = bpy.data.actions.new("reload_ram")
    if is_revolver:
        # Cap-and-ball revolver / revolving rifle reload: hammer at half-cock, under-barrel hinged loading lever swings
        # downward to seat lead balls into cylinder chambers while cylinder rotates cleanly between chambers!
        lev = spec.loading_lever_open_deg
        _key_pose(arm_obj, 1,  hammer_deg=spec.hammer_half_cock_deg, cylinder_deg=0.0,            lever_deg=0.0)
        _key_pose(arm_obj, 10, hammer_deg=spec.hammer_half_cock_deg, cylinder_deg=cyl_step * 0.5, lever_deg=lev)
        _key_pose(arm_obj, 16, hammer_deg=spec.hammer_half_cock_deg, cylinder_deg=cyl_step * 0.5, lever_deg=lev * 0.22)
        _key_pose(arm_obj, 23, hammer_deg=spec.hammer_half_cock_deg, cylinder_deg=cyl_step * 1.5, lever_deg=lev)
        _key_pose(arm_obj, 30, hammer_deg=spec.hammer_half_cock_deg, cylinder_deg=cyl_step * 1.5, lever_deg=lev * 0.22)
        _key_pose(arm_obj, 38, hammer_deg=spec.hammer_half_cock_deg, cylinder_deg=cyl_step * 2.5, lever_deg=lev * 0.90)
        _key_pose(arm_obj, 48, hammer_deg=spec.hammer_half_cock_deg, cylinder_deg=cyl_step * 3.0, lever_deg=0.0)
        _push_action_to_nla(arm_obj, "reload_ram", 1, 48)
    elif is_breech:
        # Sharps-style falling-block breech-loader reload: hammer at half-cock, under-lever trigger guard swings down
        # and drops the vertical sliding steel breech block cleanly open to expose the rear chamber, then snaps shut!
        bl = spec.breech_lever_open_deg
        bd = spec.breech_block_drop_dy
        _key_pose(arm_obj, 1,  hammer_deg=spec.hammer_half_cock_deg, breech_lever_deg=0.0, breech_block_dy=0.0)
        _key_pose(arm_obj, 10, hammer_deg=spec.hammer_half_cock_deg, breech_lever_deg=bl,  breech_block_dy=bd)
        _key_pose(arm_obj, 26, hammer_deg=spec.hammer_half_cock_deg, breech_lever_deg=bl,  breech_block_dy=bd)
        _key_pose(arm_obj, 36, hammer_deg=spec.hammer_half_cock_deg, breech_lever_deg=0.0, breech_block_dy=0.0)
        _key_pose(arm_obj, 42, hammer_deg=spec.hammer_half_cock_deg, breech_lever_deg=0.0, breech_block_dy=0.0)
        _push_action_to_nla(arm_obj, "reload_ram", 1, 42)
    elif is_double and spec.twin_bore_half_x > 0.0:
        # Double-barrel fowler reload: draws ramrod forward, tamps right hollow bore (-X_b = +X_w), then shifts
        # over to left hollow bore (+X_b = -X_w) to tamp second barrel, then withdraws and reseats!
        bx_r = -spec.twin_bore_half_x  # world +X == bone -X
        bx_l = +spec.twin_bore_half_x  # world -X == bone +X
        _key_pose(arm_obj, 1,  hammer_deg=spec.hammer_half_cock_deg, ramrod_loc=(0.0, 0.0, 0.0))
        _key_pose(arm_obj, 9,  hammer_deg=spec.hammer_half_cock_deg, ramrod_loc=(0.0, 0.0, -dz_draw))
        _key_pose(arm_obj, 15, hammer_deg=spec.hammer_half_cock_deg, ramrod_loc=(bx_r, dy_to_bore, -dz_bore_entry))
        _key_pose(arm_obj, 22, hammer_deg=spec.hammer_half_cock_deg, ramrod_loc=(bx_r, dy_to_bore, -dz_bore_bottom))
        _key_pose(arm_obj, 27, hammer_deg=spec.hammer_half_cock_deg, ramrod_loc=(bx_r, dy_to_bore, -dz_bore_entry))
        _key_pose(arm_obj, 31, hammer_deg=spec.hammer_half_cock_deg, ramrod_loc=(bx_l, dy_to_bore, -dz_bore_entry))
        _key_pose(arm_obj, 37, hammer_deg=spec.hammer_half_cock_deg, ramrod_loc=(bx_l, dy_to_bore, -dz_bore_bottom))
        _key_pose(arm_obj, 42, hammer_deg=spec.hammer_half_cock_deg, ramrod_loc=(bx_l, dy_to_bore, -dz_bore_entry))
        _key_pose(arm_obj, 46, hammer_deg=spec.hammer_half_cock_deg, ramrod_loc=(0.0, 0.0, -dz_draw))
        _key_pose(arm_obj, 53, hammer_deg=spec.hammer_half_cock_deg, ramrod_loc=(0.0, 0.0, 0.0))
        _push_action_to_nla(arm_obj, "reload_ram", 1, 53)
    elif spec.captive_swivel_ramrod:
        # Cavalry carbine captive hinged swivel ramrod: swings downward/forward around its muzzle stirrup hinge
        # into alignment with the hollow bore, tamps down twice inside the bore, then swings back under the barrel!
        # With bone roll=pi: negative rx swings the rear (-Z_w) end of the rod DOWN (+Y_w) and FORWARD (+Z_w) 180 deg!
        # Verify: axis=(-1,0,0), v=(0,0,-L) -> axis x v = (0,-L,0) [UP]; so NEGATIVE rx swings v toward +Y_w [DOWN] and forward to +Z_w!
        _key_pose(arm_obj, 1,  hammer_deg=spec.hammer_half_cock_deg, ramrod_loc=(0.0, 0.0, 0.0), ramrod_rot_x_deg=0.0)
        _key_pose(arm_obj, 10, hammer_deg=spec.hammer_half_cock_deg, ramrod_loc=(0.0, 0.0, -0.025), ramrod_rot_x_deg=-95.0)
        _key_pose(arm_obj, 18, hammer_deg=spec.hammer_half_cock_deg, ramrod_loc=(0.0, dy_to_bore, -0.035), ramrod_rot_x_deg=-180.0)
        _key_pose(arm_obj, 25, hammer_deg=spec.hammer_half_cock_deg, ramrod_loc=(0.0, dy_to_bore, +spec.ramrod_ram_depth), ramrod_rot_x_deg=-180.0)
        _key_pose(arm_obj, 29, hammer_deg=spec.hammer_half_cock_deg, ramrod_loc=(0.0, dy_to_bore, +spec.ramrod_ram_depth * 0.45), ramrod_rot_x_deg=-180.0)
        _key_pose(arm_obj, 33, hammer_deg=spec.hammer_half_cock_deg, ramrod_loc=(0.0, dy_to_bore, +spec.ramrod_ram_depth), ramrod_rot_x_deg=-180.0)
        _key_pose(arm_obj, 40, hammer_deg=spec.hammer_half_cock_deg, ramrod_loc=(0.0, dy_to_bore, -0.035), ramrod_rot_x_deg=-180.0)
        _key_pose(arm_obj, 48, hammer_deg=spec.hammer_half_cock_deg, ramrod_loc=(0.0, 0.0, -0.025), ramrod_rot_x_deg=-95.0)
        _key_pose(arm_obj, 55, hammer_deg=spec.hammer_half_cock_deg, ramrod_loc=(0.0, 0.0, 0.0), ramrod_rot_x_deg=0.0)
        _push_action_to_nla(arm_obj, "reload_ram", 1, 55)
    else:
        # Single-barrel flintlock / percussion muzzleloader reload_ram
        _key_pose(arm_obj, 1,  hammer_deg=spec.hammer_half_cock_deg, frizzen_deg=spec.frizzen_open_deg, ramrod_loc=(0.0, 0.0, 0.0))
        _key_pose(arm_obj, 10, hammer_deg=spec.hammer_half_cock_deg, frizzen_deg=spec.frizzen_open_deg, ramrod_loc=(0.0, 0.0, -dz_draw))
        _key_pose(arm_obj, 16, hammer_deg=spec.hammer_half_cock_deg, frizzen_deg=spec.frizzen_open_deg, ramrod_loc=(0.0, dy_to_bore, -dz_bore_entry))
        _key_pose(arm_obj, 23, hammer_deg=spec.hammer_half_cock_deg, frizzen_deg=spec.frizzen_open_deg, ramrod_loc=(0.0, dy_to_bore, -dz_bore_bottom))
        _key_pose(arm_obj, 27, hammer_deg=spec.hammer_half_cock_deg, frizzen_deg=spec.frizzen_open_deg, ramrod_loc=(0.0, dy_to_bore, -(dz_bore_bottom + spec.ramrod_ram_depth * 0.42)))
        _key_pose(arm_obj, 31, hammer_deg=spec.hammer_half_cock_deg, frizzen_deg=spec.frizzen_open_deg, ramrod_loc=(0.0, dy_to_bore, -dz_bore_bottom))
        _key_pose(arm_obj, 37, hammer_deg=spec.hammer_half_cock_deg, frizzen_deg=spec.frizzen_open_deg * 0.4, ramrod_loc=(0.0, dy_to_bore, -dz_bore_entry))
        _key_pose(arm_obj, 42, hammer_deg=spec.hammer_half_cock_deg, frizzen_deg=0.0, ramrod_loc=(0.0, 0.0, -dz_draw))
        _key_pose(arm_obj, 49, hammer_deg=spec.hammer_half_cock_deg, frizzen_deg=0.0, ramrod_loc=(0.0, 0.0, 0.0))
        _push_action_to_nla(arm_obj, "reload_ram", 1, 49)
    clips.append("reload_ram")

    # 5. Optional `bayonet_deploy` (spring-bayonet naval blunderbuss): snaps folded under-barrel blade forward!
    if spec.spring_bayonet_pivot is not None:
        arm_obj.animation_data.action = bpy.data.actions.new("bayonet_deploy")
        dep = spec.spring_bayonet_deploy_deg
        _key_pose(arm_obj, 1,  hammer_deg=spec.hammer_half_cock_deg, spring_bayonet_deg=0.0)
        _key_pose(arm_obj, 6,  hammer_deg=spec.hammer_half_cock_deg, spring_bayonet_deg=dep * 0.55)
        _key_pose(arm_obj, 10, hammer_deg=spec.hammer_half_cock_deg, spring_bayonet_deg=dep * 1.03)
        _key_pose(arm_obj, 13, hammer_deg=spec.hammer_half_cock_deg, spring_bayonet_deg=dep)
        _key_pose(arm_obj, 22, hammer_deg=spec.hammer_half_cock_deg, spring_bayonet_deg=dep)
        _push_action_to_nla(arm_obj, "bayonet_deploy", 1, 22)
        clips.append("bayonet_deploy")

    # Reset pose to neutral rest before export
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
    """Skins all parts onto a clean bone armature, bakes NLA clips, and exports a single glTF 2.0 rigged GLB."""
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
