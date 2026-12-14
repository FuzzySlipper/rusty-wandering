#!/usr/bin/env python3
"""Parahuman runtime clip & rig QA auditor (#11713).

Validates candidate `.glb` animation clips (and packed multi-clip GLBs like
`content/game/people/parahuman/townsfolk.clips.glb`) against Wandering Years'
runtime Parahuman skeleton (`content/game/people/parahuman/base/bone-map.json`,
`mixamo-22+eyes`) and canonical Mixamo rest pose.

Catches common multi-source animation hazards before they hit runtime:
  - Missing or non-Mixamo joint names (e.g., UAL / MPFB-125 / Viggle rigs)
  - Armature root pivot / axis-up / facing mismatches
  - Centimetre vs metre root scale traps (`scale=0.01` with Hips at -104)
  - Per-joint rest-pose quaternion divergence vs canonical Mixamo bind pose
  - Hips height out of human standing range or horizontal root drift on loops
  - Loop seam discontinuities (start vs end frame rotation/translation jumps)
  - Frame-to-frame angular velocity spikes (gimbal flips / 180-deg pops)
"""

from __future__ import annotations

import argparse
import json
import math
import struct
import sys
from pathlib import Path
from typing import Any

COMP_FMT = {5120: "b", 5121: "B", 5122: "h", 5123: "H", 5125: "I", 5126: "f"}
COMP_SIZE = {5120: 1, 5121: 1, 5122: 2, 5123: 2, 5125: 4, 5126: 4}
TYPE_COUNT = {"SCALAR": 1, "VEC2": 2, "VEC3": 3, "VEC4": 4, "MAT2": 4, "MAT3": 9, "MAT4": 16}

# Canonical Parahuman Mixamo skeletons accept either identity Y-up (studio mixamo-22) or Blender's +90° X wrapper.
CANONICAL_IDENTITY_ROT = (0.0, 0.0, 0.0, 1.0)
CANONICAL_BLENDER_ROT = (0.70710678, 0.0, 0.0, 0.70710678)


def quat_rotate_vec(q: tuple[float, float, float, float], v: tuple[float, float, float]) -> tuple[float, float, float]:
    qx, qy, qz, qw = q
    vx, vy, vz = v
    tx = 2.0 * (qy * vz - qz * vy)
    ty = 2.0 * (qz * vx - qx * vz)
    tz = 2.0 * (qx * vy - qy * vx)
    return (
        vx + qw * tx + (qy * tz - qz * ty),
        vy + qw * ty + (qz * tx - qx * tz),
        vz + qw * tz + (qx * ty - qy * tx),
    )


def load_glb(path: Path) -> tuple[dict[str, Any], bytes]:
    data = path.read_bytes()
    magic, version, _ = struct.unpack_from("<4sII", data, 0)
    if magic != b"glTF" or version != 2:
        raise ValueError(f"Not a glTF 2.0 GLB: {path}")
    jlen, jtype = struct.unpack_from("<II", data, 12)
    if jtype != 0x4E4F534A:
        raise ValueError(f"Missing JSON chunk: {path}")
    gltf = json.loads(data[20 : 20 + jlen].decode("utf-8"))
    b_off = 20 + jlen
    blen, btype = struct.unpack_from("<II", data, b_off)
    if btype != 0x004E4942:
        raise ValueError(f"Missing BIN chunk: {path}")
    return gltf, data[b_off + 8 : b_off + 8 + blen]


def read_accessor(gltf: dict[str, Any], bin_data: bytes, acc_idx: int) -> list[tuple[float, ...]]:
    acc = gltf["accessors"][acc_idx]
    bv = gltf["bufferViews"][acc["bufferView"]]
    ctype = acc["componentType"]
    tcount = TYPE_COUNT[acc["type"]]
    csize = COMP_SIZE[ctype]
    elem_size = csize * tcount
    stride = bv.get("byteStride", elem_size)
    start = bv.get("byteOffset", 0) + acc.get("byteOffset", 0)
    fmt = "<" + (COMP_FMT[ctype] * tcount)
    out = []
    for i in range(acc["count"]):
        out.append(struct.unpack_from(fmt, bin_data, start + i * stride))
    return out


def quat_norm(q: tuple[float, float, float, float]) -> tuple[float, float, float, float]:
    n = math.sqrt(sum(c * c for c in q))
    if n < 1e-8:
        return (0.0, 0.0, 0.0, 1.0)
    return tuple(c / n for c in q)  # type: ignore[return-value]


def quat_angle_deg(a: tuple[float, float, float, float], b: tuple[float, float, float, float]) -> float:
    qa = quat_norm(a)
    qb = quat_norm(b)
    dot = abs(sum(x * y for x, y in zip(qa, qb)))
    dot = min(1.0, max(0.0, dot))
    return math.degrees(2.0 * math.acos(dot))


def load_core_joints(bone_map_path: Path) -> list[str]:
    bm = json.loads(bone_map_path.read_text("utf-8"))
    return [j["id"] for j in bm["joints"] if not j.get("optional", False)]


def quat_mul(a: tuple[float, float, float, float], b: tuple[float, float, float, float]) -> tuple[float, float, float, float]:
    ax, ay, az, aw = a
    bx, by, bz, bw = b
    return (
        aw * bx + ax * bw + ay * bz - az * by,
        aw * by - ax * bz + ay * bw + az * bx,
        aw * bz + ax * by - ay * bx + az * bw,
        aw * bw - ax * bx - ay * by - az * bz,
    )


def extract_rest_rotations(gltf: dict[str, Any]) -> dict[str, tuple[float, float, float, float]]:
    out: dict[str, tuple[float, float, float, float]] = {}
    for node in gltf.get("nodes", []):
        name = node.get("name")
        if name:
            r = node.get("rotation", [0.0, 0.0, 0.0, 1.0])
            out[name] = quat_norm((float(r[0]), float(r[1]), float(r[2]), float(r[3])))
    # Fold armature wrapper rotation into mixamorig:Hips so canonical 0° Y-up and Blender +90°X compare in world space.
    _, arm = find_armature_node(gltf)
    if arm is not None and "mixamorig:Hips" in out:
        r = arm.get("rotation", [0.0, 0.0, 0.0, 1.0])
        arm_rot = quat_norm((float(r[0]), float(r[1]), float(r[2]), float(r[3])))
        out["mixamorig:Hips"] = quat_norm(quat_mul(arm_rot, out["mixamorig:Hips"]))
    return out


def find_armature_node(gltf: dict[str, Any]) -> tuple[int | None, dict[str, Any] | None]:
    nodes = gltf.get("nodes", [])
    hips_idx = next((i for i, n in enumerate(nodes) if n.get("name") == "mixamorig:Hips"), None)
    if hips_idx is not None:
        for i, n in enumerate(nodes):
            if hips_idx in n.get("children", []):
                return i, n
    roots = gltf.get("scenes", [{}])[0].get("nodes", [])
    if roots:
        return roots[0], nodes[roots[0]]
    return None, None


def audit_glb(
    path: Path,
    core_joints: list[str],
    ref_rest: dict[str, tuple[float, float, float, float]] | None = None,
    check_loop: bool = True,
    allow_cm_scale: bool = False,
) -> dict[str, Any]:
    gltf, bin_data = load_glb(path)
    nodes = gltf.get("nodes", [])
    node_names = {n.get("name"): i for i, n in enumerate(nodes) if n.get("name")}
    errors: list[str] = []
    warnings: list[str] = []

    # 1. Core joint coverage against Parahuman bone-map.json (22 required mixamorig:* joints)
    present = [j for j in core_joints if j in node_names]
    missing = [j for j in core_joints if j not in node_names]
    if missing:
        errors.append(
            f"rig mismatch: missing {len(missing)}/{len(core_joints)} core mixamorig:* joints "
            f"(first 5: {missing[:5]})"
        )
    elif not gltf.get("skins"):
        errors.append("missing glTF skins[0] entry (required by Rusty Engine Characters.CreateBody restFrom)")

    # 2. Armature root pivot, axis-up rotation, and cm vs m scale
    arm_idx, arm = find_armature_node(gltf)
    arm_scale = 1.0
    arm_rot_err_deg = 0.0
    arm_rot = CANONICAL_IDENTITY_ROT
    if arm is not None:
        s = arm.get("scale", [1.0, 1.0, 1.0])
        arm_scale = float(s[0])
        if max(abs(s[0] - s[1]), abs(s[1] - s[2])) > 1e-3:
            errors.append(f"non-uniform armature scale: {s}")
        elif abs(arm_scale - 1.0) > 1e-3:
            if abs(arm_scale - 0.01) < 1e-4:
                msg = f"centimetre armature scale ({arm_scale:.4f}); Hips translations require 0.01x normalization when packing"
                if allow_cm_scale:
                    warnings.append(msg)
                else:
                    errors.append(msg)
            else:
                errors.append(f"unexpected armature scale {s} (expected 1.0 metres or 0.01 cm)")
        r = arm.get("rotation", [0.0, 0.0, 0.0, 1.0])
        arm_rot = (float(r[0]), float(r[1]), float(r[2]), float(r[3]))
        err_id = quat_angle_deg(arm_rot, CANONICAL_IDENTITY_ROT)
        err_bl = quat_angle_deg(arm_rot, CANONICAL_BLENDER_ROT)
        arm_rot_err_deg = min(err_id, err_bl)
        if arm_rot_err_deg > 5.0:
            errors.append(f"armature root pivot rotation off canonical Y-up (0°) or Mixamo (+90°X) by {arm_rot_err_deg:.1f} deg (R={[round(x,3) for x in r]})")
        t = arm.get("translation", [0.0, 0.0, 0.0])
        if math.sqrt(sum(c * c for c in t)) > 0.05:
            warnings.append(f"armature root has non-zero translation offset {[round(x,3) for x in t]}")

    # 3. Per-joint bind/rest-pose orientation delta vs canonical Parahuman Mixamo rest pose
    rest_deltas: list[tuple[str, float]] = []
    if ref_rest and not missing:
        cur_rest = extract_rest_rotations(gltf)
        for j in core_joints:
            if j in cur_rest and j in ref_rest:
                deg = quat_angle_deg(cur_rest[j], ref_rest[j])
                if deg > 20.0:
                    rest_deltas.append((j, round(deg, 1)))
        if rest_deltas:
            worst = sorted(rest_deltas, key=lambda x: -x[1])[:5]
            errors.append(f"rest-pose pivot divergence >20 deg on {len(rest_deltas)} joints: {worst}")

    # 4. Per-clip animation diagnostics (hips height, horizontal drift, loop seam, angular spikes)
    clip_reports: list[dict[str, Any]] = []
    for anim in gltf.get("animations", []):
        cname = anim.get("name", "<unnamed>")
        c_errors: list[str] = []
        c_warnings: list[str] = []
        duration = 0.0
        animated_core: set[str] = set()
        hips_drift_m = 0.0
        hips_height_range: list[float] = []
        max_step_deg = 0.0
        worst_spike_joint = ""
        max_seam_deg = 0.0
        worst_seam_joint = ""
        antipodal_flips = 0

        for ch in anim.get("channels", []):
            node_idx = ch["target"].get("node")
            if node_idx is None:
                continue
            jname = nodes[node_idx].get("name", "")
            path_type = ch["target"]["path"]
            samp = anim["samplers"][ch["sampler"]]
            times = [t[0] for t in read_accessor(gltf, bin_data, samp["input"])]
            if not times:
                continue
            duration = max(duration, times[-1] - times[0])
            vals = read_accessor(gltf, bin_data, samp["output"])
            if jname in core_joints:
                animated_core.add(jname)

            if path_type == "translation" and jname == "mixamorig:Hips" and vals:
                # Transform Hips translation through armature wrapper into world Y-up metres.
                world_pts = [quat_rotate_vec(arm_rot, (v[0] * arm_scale, v[1] * arm_scale, v[2] * arm_scale)) for v in vals]
                xs = [p[0] for p in world_pts]
                hs = [p[1] for p in world_pts]
                zs = [p[2] for p in world_pts]
                hips_height_range = [round(min(hs), 3), round(max(hs), 3)]
                dx = max(xs) - min(xs)
                dz = max(zs) - min(zs)
                hips_drift_m = round(math.hypot(dx, dz), 3)
                if min(hs) < 0.25 or max(hs) > 1.85:
                    c_errors.append(f"hips height out of human bounds: {hips_height_range}m (scale trap or bad vertical pivot)")
                if hips_drift_m > 0.60:
                    c_warnings.append(f"hips horizontal excursion {hips_drift_m:.2f}m (strip forward drift for in-place locomotion)")
            elif path_type == "rotation" and jname in core_joints and len(vals) >= 2:
                # Check frame-to-frame angular velocity spikes and antipodal quaternion sign flips.
                for i in range(1, len(vals)):
                    p0, p1 = vals[i - 1], vals[i]
                    dot = p0[0] * p1[0] + p0[1] * p1[1] + p0[2] * p1[2] + p0[3] * p1[3]
                    if dot < -1e-4:
                        antipodal_flips += 1
                    dt = max(times[i] - times[i - 1], 1e-4)
                    ang = quat_angle_deg(p0, p1)  # type: ignore[arg-type]
                    # Scale spike check per 30fps frame (~0.033s)
                    per_frame = ang * min(1.0, 0.0333 / dt)
                    if per_frame > max_step_deg:
                        max_step_deg = per_frame
                        worst_spike_joint = jname
                if check_loop:
                    seam = quat_angle_deg(vals[0], vals[-1])  # type: ignore[arg-type]
                    if seam > max_seam_deg:
                        max_seam_deg = seam
                        worst_seam_joint = jname

        if antipodal_flips > 0:
            c_errors.append(f"{antipodal_flips} antipodal quaternion sign flip(s) (enforce sign continuity when packing)")

        if max_step_deg > 55.0:
            c_errors.append(f"angular spike {max_step_deg:.1f} deg/frame on {worst_spike_joint} (possible gimbal flip)")
        elif max_step_deg > 35.0:
            c_warnings.append(f"fast joint snap {max_step_deg:.1f} deg/frame on {worst_spike_joint}")

        if check_loop and max_seam_deg > 35.0:
            c_warnings.append(f"loop seam jump {max_seam_deg:.1f} deg on {worst_seam_joint}")

        if not missing and len(animated_core) < 12:
            c_warnings.append(f"only {len(animated_core)}/{len(core_joints)} core joints animated (upper-body/partial clip?)")

        errors.extend(f"[{cname}] {e}" for e in c_errors)
        warnings.extend(f"[{cname}] {w}" for w in c_warnings)
        clip_reports.append({
            "name": cname,
            "duration": round(duration, 3),
            "animatedCoreJoints": len(animated_core),
            "hipsHeightM": hips_height_range,
            "hipsDriftM": hips_drift_m,
            "maxStepDegPer30fps": round(max_step_deg, 1),
            "worstSpikeJoint": worst_spike_joint,
            "loopSeamDeg": round(max_seam_deg, 1),
            "worstSeamJoint": worst_seam_joint,
            "errors": c_errors,
            "warnings": c_warnings,
        })

    return {
        "file": str(path),
        "status": "FAIL" if errors else ("WARN" if warnings else "OK"),
        "coreJointsPresent": f"{len(present)}/{len(core_joints)}",
        "armatureScale": arm_scale,
        "armatureRotErrDeg": round(arm_rot_err_deg, 2),
        "errors": errors,
        "warnings": warnings,
        "clips": clip_reports,
    }


def main() -> int:
    repo = Path(__file__).resolve().parents[3]
    parser = argparse.ArgumentParser(description="Audit GLB animation clips for Parahuman runtime compatibility.")
    parser.add_argument("files", nargs="+", type=Path, help="One or more .glb clip files or packs to audit.")
    parser.add_argument("--bone-map", type=Path, default=repo / "content/game/people/parahuman/base/bone-map.json")
    parser.add_argument("--ref-glb", type=Path, default=Path("/home/agent/dev/asset-studio/packages/motion-data/packs/mixamo/standing-idle.glb"))
    parser.add_argument("--allow-cm-scale", action="store_true", help="Treat Mixamo-FBX 0.01 cm scale as warning instead of error.")
    parser.add_argument("--no-loop-check", action="store_true", help="Skip start/end loop seam check (for one-shot clips).")
    parser.add_argument("--json", action="store_true", help="Emit machine-readable JSON report.")
    args = parser.parse_args()

    core_joints = load_core_joints(args.bone_map)
    ref_rest = None
    if args.ref_glb.exists():
        ref_gltf, _ = load_glb(args.ref_glb)
        ref_rest = extract_rest_rotations(ref_gltf)

    results = []
    any_fail = False
    for f in args.files:
        rep = audit_glb(
            f,
            core_joints,
            ref_rest=ref_rest,
            check_loop=not args.no_loop_check,
            allow_cm_scale=args.allow_cm_scale,
        )
        results.append(rep)
        if rep["status"] == "FAIL":
            any_fail = True

    if args.json:
        print(json.dumps(results, indent=2))
    else:
        for r in results:
            tag = r["status"]
            print(f"[{tag:4s}] {Path(r['file']).name:28s} joints={r['coreJointsPresent']} scale={r['armatureScale']:g} armErr={r['armatureRotErrDeg']}°")
            for c in r["clips"]:
                print(f"       clip={c['name']:18s} dur={c['duration']:5.2f}s core={c['animatedCoreJoints']:2d} hipsY={c['hipsHeightM']} drift={c['hipsDriftM']:.2f}m spike={c['maxStepDegPer30fps']}° seam={c['loopSeamDeg']}°")
            for e in r["errors"]:
                print(f"       ERROR: {e}")
            for w in r["warnings"]:
                print(f"       WARN:  {w}")

    return 1 if any_fail else 0


if __name__ == "__main__":
    raise SystemExit(main())
