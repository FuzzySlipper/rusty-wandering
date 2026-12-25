#!/usr/bin/env python3
"""Stage Wandering Years' runtime parahuman bundle, 1840s overlay, and Mixamo clip pack (#11641).

Produces three compact runtime artifacts under content/game/people/parahuman/:
  1. base/               - trimmed parahuman-data/1 bundle (MPFB2 .aspack packs, bone-map,
                           amiga-crisp iris, and the tintable hair + beard pieces referenced by
                           wy-townsman / wy-townswoman).
  2. overlay/            - parahuman-overlay/1 exported from authoring/assets/parahuman-overlay/
                           via Asset Studio (1840s faces, garment textures, hats, boots, belts).
  3. townsfolk.clips.glb - skeleton-only Mixamo clip pack with lowercase clip IDs
                           (idle, relaxed_idle, work, walk, stroll) and in-place hips motion.
"""

from __future__ import annotations

import argparse
import hashlib
import json
import math
import os
import shutil
import struct
import subprocess
import sys
import tempfile
from pathlib import Path


CORE_PACKS = [
    "mesh.aspack",
    "proxy-low.aspack",
    "skeleton.aspack",
    "targets-macro.aspack",
    "targets-detail.aspack",
    "garments.aspack",
]

BASE_IRISES = {"amiga-crisp"}

BASE_WARDROBE_IDS = {
    # Male & female tintable hair referenced by wy-townsman / wy-townswoman
    "swept-parted-tintable",
    "tousled-medium-tintable",
    "swept-short-tintable",
    "curly-short-tintable",
    "buzz-short-tintable",
    "braid-crown-tintable",
    "bob-wavy-tintable",
    "low-ponytail-tintable",
    "braid-side-tintable",
    # Male beards referenced by wy-townsman
    "trimmed-full-amiga",
    "goatee-pointed-amiga",
}

MIXAMO_CLIPS = [
    # (clip_id, pack_subdir, filename, strip_forward_motion)
    ("idle", "mixamo", "standing-idle.glb", False),
    ("relaxed_idle", "mixamo", "relaxed-idle.glb", False),
    ("work", "mixamo", "hands-on-hips-idle.glb", False),
    ("crossed_arms", "mixamo", "crossed-arms-idle.glb", False),
    ("idle_shift", "mixamo-fbx", "idle-2.glb", False),
    ("idle_look", "mixamo-fbx", "idle-3.glb", False),
    ("idle_casual", "mixamo-fbx", "idle-5.glb", False),
    ("walk", "mixamo", "walking.glb", True),
    ("walk_gentle", "mixamo", "walking-gentle.glb", True),
    ("walk_easy", "mixamo", "walking-easy.glb", True),
    ("stroll", "mixamo", "relaxed-stroll.glb", True),
    ("stroll_gentle", "mixamo", "relaxed-stroll-gentle.glb", True),
    ("hurry", "mixamo-fbx", "running.glb", True),
]

UAL_RETARGET_CLIPS = [
    # (clip_id, source_clip_name_in_UAL1_Standard, strip_forward_motion)
    ("talk", "Idle_Talking_Loop", False),
    ("interact", "Interact", False),
    ("kneel_work", "Fixing_Kneeling", False),
    ("sit_idle", "Sitting_Idle_Loop", False),
    ("hold_lantern", "Idle_Torch_Loop", False),
    ("walk_formal", "Walk_Formal_Loop", True),
    # Struck and still standing, and down (#12612). They rise by the fall played back, for want of a clip of anyone getting up.
    ("flinch", "Hit_Chest", False),
    ("fall", "Death01", False),
]


def quat_mul(a: tuple[float, float, float, float], b: tuple[float, float, float, float]) -> tuple[float, float, float, float]:
    ax, ay, az, aw = a
    bx, by, bz, bw = b
    return (
        aw * bx + ax * bw + ay * bz - az * by,
        aw * by - ax * bz + ay * bw + az * bx,
        aw * bz + ax * by - ay * bx + az * bw,
        aw * bw - ax * bx - ay * by - az * bz,
    )


def quat_norm(q: tuple[float, float, float, float]) -> tuple[float, float, float, float]:
    n = math.sqrt(q[0] * q[0] + q[1] * q[1] + q[2] * q[2] + q[3] * q[3])
    if n < 1e-12:
        return (0.0, 0.0, 0.0, 1.0)
    inv = 1.0 / n
    return (q[0] * inv, q[1] * inv, q[2] * inv, q[3] * inv)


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


def quat_to_mat4_col_major(q: tuple[float, float, float, float], t: tuple[float, float, float]) -> list[float]:
    """Packs rigid transform (unit quaternion q, translation t) as glTF column-major MAT4."""
    x, y, z, w = quat_norm(q)
    xx, yy, zz = x * x, y * y, z * z
    xy, xz, yz = x * y, x * z, y * z
    wx, wy, wz = w * x, w * y, w * z
    r00, r01, r02 = 1.0 - 2.0 * (yy + zz), 2.0 * (xy - wz), 2.0 * (xz + wy)
    r10, r11, r12 = 2.0 * (xy + wz), 1.0 - 2.0 * (xx + zz), 2.0 * (yz - wx)
    r20, r21, r22 = 2.0 * (xz - wy), 2.0 * (yz + wx), 1.0 - 2.0 * (xx + yy)
    return [
        r00, r10, r20, 0.0,
        r01, r11, r21, 0.0,
        r02, r12, r22, 0.0,
        t[0], t[1], t[2], 1.0,
    ]


def build_skin_ibms(nodes: list[dict], joint_indices: list[int]) -> bytes:
    """Computes column-major inverseBindMatrices for a unit-scale skeleton node hierarchy."""
    parent_of: dict[int, int] = {}
    for i, n in enumerate(nodes):
        for c in n.get("children", []):
            parent_of[c] = i

    world_cache: dict[int, tuple[tuple[float, float, float, float], tuple[float, float, float]]] = {}

    def world_pose(idx: int) -> tuple[tuple[float, float, float, float], tuple[float, float, float]]:
        if idx in world_cache:
            return world_cache[idx]
        n = nodes[idx]
        lr = n.get("rotation", [0.0, 0.0, 0.0, 1.0])
        lt = n.get("translation", [0.0, 0.0, 0.0])
        lq = quat_norm((float(lr[0]), float(lr[1]), float(lr[2]), float(lr[3])))
        lv = (float(lt[0]), float(lt[1]), float(lt[2]))
        p = parent_of.get(idx)
        if p is None:
            res = (lq, lv)
        else:
            pq, pv = world_pose(p)
            rv = quat_rotate_vec(pq, lv)
            res = (quat_norm(quat_mul(pq, lq)), (pv[0] + rv[0], pv[1] + rv[1], pv[2] + rv[2]))
        world_cache[idx] = res
        return res

    buf = bytearray()
    for j_idx in joint_indices:
        wq, wt = world_pose(j_idx)
        inv_q = (-wq[0], -wq[1], -wq[2], wq[3])
        inv_t = quat_rotate_vec(inv_q, (-wt[0], -wt[1], -wt[2]))
        m = quat_to_mat4_col_major(inv_q, inv_t)
        buf.extend(struct.pack("<16f", *m))
    return bytes(buf)


def hips_ancestor_transform(gltf: dict, hips_idx: int | None) -> tuple[tuple[float, float, float, float], float]:
    """Computes combined (rotation, uniform_scale) of all ancestor nodes above mixamorig:Hips."""
    if hips_idx is None:
        return (0.0, 0.0, 0.0, 1.0), 1.0
    nodes = gltf.get("nodes", [])
    parent_of: dict[int, int] = {}
    for i, n in enumerate(nodes):
        for c in n.get("children", []):
            parent_of[c] = i
    chain: list[int] = []
    cur = parent_of.get(hips_idx)
    while cur is not None:
        chain.append(cur)
        cur = parent_of.get(cur)
    rot = (0.0, 0.0, 0.0, 1.0)
    scale = 1.0
    for idx in reversed(chain):
        n = nodes[idx]
        r = n.get("rotation", [0.0, 0.0, 0.0, 1.0])
        s = n.get("scale", [1.0, 1.0, 1.0])
        rot = quat_norm(quat_mul(rot, (float(r[0]), float(r[1]), float(r[2]), float(r[3]))))
        scale *= float(s[0])
    return rot, scale


def sha256_file(path: Path) -> str:
    h = hashlib.sha256()
    with path.open("rb") as f:
        for chunk in iter(lambda: f.read(1 << 16), b""):
            h.update(chunk)
    return h.hexdigest()


def copy_file(src: Path, dst: Path) -> None:
    dst.parent.mkdir(parents=True, exist_ok=True)
    shutil.copy2(src, dst)


def build_base_bundle(base_src: Path, base_dst: Path) -> None:
    if base_dst.exists():
        shutil.rmtree(base_dst)
    base_dst.mkdir(parents=True, exist_ok=True)

    # 1. bone-map.json + core .aspack files
    copy_file(base_src / "bone-map.json", base_dst / "bone-map.json")
    for pack in CORE_PACKS:
        copy_file(base_src / "packs" / pack, base_dst / "packs" / pack)

    # 2. Trimmed faces/index.json (irises needed by Wandering Years; 1840s face layers come from overlay)
    src_faces = json.loads((base_src / "faces" / "index.json").read_text("utf-8"))
    out_faces = dict(src_faces)
    if "slots" in src_faces and isinstance(src_faces["slots"], dict):
        trimmed_slots = {}
        for slot, entries in src_faces["slots"].items():
            if slot == "irises":
                kept = [e for e in entries if e.get("id") in BASE_IRISES]
                for e in kept:
                    rel = e["file"]
                    copy_file(base_src / "faces" / rel, base_dst / "faces" / rel)
                trimmed_slots[slot] = kept
            else:
                trimmed_slots[slot] = []
        out_faces["slots"] = trimmed_slots
    else:
        for key in ["complexion", "facial_hair", "nose", "eyes", "brows", "lips", "irises"]:
            if key in src_faces and isinstance(src_faces[key], list):
                if key == "irises":
                    kept = [e for e in src_faces[key] if e.get("id") in BASE_IRISES]
                    for e in kept:
                        rel = e["file"]
                        copy_file(base_src / "faces" / rel, base_dst / "faces" / rel)
                    out_faces[key] = kept
                else:
                    out_faces[key] = []
    (base_dst / "faces").mkdir(parents=True, exist_ok=True)
    (base_dst / "faces" / "index.json").write_text(json.dumps(out_faces, indent=2) + "\n", "utf-8")

    # 3. Empty garments/index.json (1840s garment textures come from overlay)
    src_garments = json.loads((base_src / "garments" / "index.json").read_text("utf-8"))
    out_garments = dict(src_garments)
    out_garments["textures"] = []
    (base_dst / "garments").mkdir(parents=True, exist_ok=True)
    (base_dst / "garments" / "index.json").write_text(json.dumps(out_garments, indent=2) + "\n", "utf-8")

    # 4. Trimmed wardrobe/index.json (hair & beards referenced by Wandering Years archetypes)
    src_wardrobe = json.loads((base_src / "wardrobe" / "index.json").read_text("utf-8"))
    out_wardrobe = dict(src_wardrobe)
    kept_pieces = []
    for piece in src_wardrobe.get("pieces", []):
        if piece.get("id") not in BASE_WARDROBE_IDS:
            continue
        kept_pieces.append(piece)
        for field in ("file", "meta"):
            rel = piece.get(field)
            if rel:
                copy_file(base_src / "wardrobe" / rel, base_dst / "wardrobe" / rel)
    out_wardrobe["pieces"] = kept_pieces
    (base_dst / "wardrobe").mkdir(parents=True, exist_ok=True)
    (base_dst / "wardrobe" / "index.json").write_text(json.dumps(out_wardrobe, indent=2) + "\n", "utf-8")

    # 5. Generate manifest.json (parahuman-data/1) with exact byte sizes and SHA-256 hashes
    files_meta = []
    total_bytes = 0
    for path in sorted(base_dst.rglob("*")):
        if not path.is_file() or path.name == "manifest.json":
            continue
        rel = path.relative_to(base_dst).as_posix()
        size = path.stat().st_size
        total_bytes += size
        if rel == "bone-map.json":
            kind = "bone-map"
        elif rel.startswith("packs/"):
            kind = "pack"
        elif rel.startswith("faces/"):
            kind = "face-layer" if rel.endswith(".png") else "index"
        elif rel.startswith("garments/"):
            kind = "garment" if rel.endswith(".png") else "index"
        elif rel.startswith("wardrobe/"):
            kind = "wardrobe" if not rel.endswith("index.json") else "index"
        else:
            kind = "asset"
        files_meta.append({
            "path": rel,
            "bytes": size,
            "sha256": sha256_file(path),
            "kind": kind,
        })

    manifest = {
        "schema": "parahuman-data/1",
        "boneMap": "bone-map.json",
        "packsDir": "packs",
        "garmentsPack": "packs/garments.aspack",
        "facesIndex": "faces/index.json",
        "garmentsIndex": "garments/index.json",
        "wardrobeIndex": "wardrobe/index.json",
        "totalBytes": total_bytes,
        "fileCount": len(files_meta),
        "files": files_meta,
    }
    (base_dst / "manifest.json").write_text(json.dumps(manifest, indent=2) + "\n", "utf-8")
    print(f"Staged base parahuman-data/1: {len(files_meta)} files, {total_bytes / (1024*1024):.2f} MB -> {base_dst}")


def load_glb(path: Path) -> tuple[dict, bytes]:
    data = path.read_bytes()
    magic, version, length = struct.unpack_from("<4sII", data, 0)
    if magic != b"glTF" or version != 2:
        raise ValueError(f"Not a glTF 2.0 GLB: {path}")
    jlen, jtype = struct.unpack_from("<II", data, 12)
    if jtype != 0x4E4F534A:
        raise ValueError(f"Missing JSON chunk in {path}")
    gltf = json.loads(data[20 : 20 + jlen].decode("utf-8"))
    b_off = 20 + jlen
    blen, btype = struct.unpack_from("<II", data, b_off)
    if btype != 0x004E4942:
        raise ValueError(f"Missing BIN chunk in {path}")
    bin_data = data[b_off + 8 : b_off + 8 + blen]
    return gltf, bin_data


def accessor_bytes(gltf: dict, bin_data: bytes, acc_idx: int) -> tuple[dict, bytes]:
    acc = gltf["accessors"][acc_idx]
    bv = gltf["bufferViews"][acc["bufferView"]]
    comp_sizes = {5120: 1, 5121: 1, 5122: 2, 5123: 2, 5125: 4, 5126: 4}
    type_counts = {"SCALAR": 1, "VEC2": 2, "VEC3": 3, "VEC4": 4, "MAT2": 4, "MAT3": 9, "MAT4": 16}
    elem_size = comp_sizes[acc["componentType"]] * type_counts[acc["type"]]
    count = acc["count"]
    stride = bv.get("byteStride", elem_size)
    start = bv.get("byteOffset", 0) + acc.get("byteOffset", 0)
    if stride == elem_size:
        raw = bin_data[start : start + count * elem_size]
    else:
        chunks = [bin_data[start + i * stride : start + i * stride + elem_size] for i in range(count)]
        raw = b"".join(chunks)
    meta = {
        "componentType": acc["componentType"],
        "count": count,
        "type": acc["type"],
    }
    if "min" in acc:
        meta["min"] = acc["min"]
    if "max" in acc:
        meta["max"] = acc["max"]
    return meta, raw


def build_clip_pack(packs_root: Path, studio_bin: Path, out_glb: Path, bone_map_path: Path) -> None:
    """Packs canonical 22-joint Y-up Mixamo + retargeted UAL clips with continuity cleanup and dual QA audit gates."""
    hips_name = "mixamorig:Hips"

    with tempfile.TemporaryDirectory(prefix="wy_clips_") as tmp_dir:
        ual_tmp = Path(tmp_dir) / "ual_mixamo22.glb"
        ual_src = packs_root / "ual" / "UAL1_Standard.glb"
        ual_clip_names = ",".join(src_name for _, src_name, _ in UAL_RETARGET_CLIPS)
        subprocess.run(
            [
                str(studio_bin),
                "motion",
                "retarget",
                str(ual_src),
                "--clips",
                ual_clip_names,
                "--rig",
                "mixamo-22",
                "--out",
                str(ual_tmp),
            ],
            check=True,
        )

        # Use the retargeted canonical mixamo-22 skeleton (22 exact joints, 0° Y-up identity Armature, 0 extra finger bones).
        skel_gltf, skel_bin = load_glb(ual_tmp)
        mesh_node_indices = {i for i, n in enumerate(skel_gltf["nodes"]) if "mesh" in n}
        old_to_new: dict[int, int] = {}
        new_nodes: list[dict] = []
        for i, node in enumerate(skel_gltf["nodes"]):
            if i in mesh_node_indices:
                continue
            old_to_new[i] = len(new_nodes)
            copied = {k: v for k, v in node.items() if k not in ("mesh", "skin")}
            new_nodes.append(copied)

        for node in new_nodes:
            if "children" in node:
                kept_children = [old_to_new[c] for c in node["children"] if c in old_to_new]
                if kept_children:
                    node["children"] = kept_children
                else:
                    del node["children"]

        dst_name_to_node = {n.get("name"): i for i, n in enumerate(new_nodes) if n.get("name")}
        new_scene_nodes = [old_to_new[i] for i in skel_gltf["scenes"][0]["nodes"] if i in old_to_new]

        out_bin = bytearray()
        out_buffer_views: list[dict] = []
        out_accessors: list[dict] = []

        def append_accessor(meta: dict, raw: bytes) -> int:
            while len(out_bin) % 4 != 0:
                out_bin.append(0)
            offset = len(out_bin)
            out_bin.extend(raw)
            bv_idx = len(out_buffer_views)
            out_buffer_views.append({
                "buffer": 0,
                "byteOffset": offset,
                "byteLength": len(raw),
            })
            acc_idx = len(out_accessors)
            acc = dict(meta)
            acc["bufferView"] = bv_idx
            out_accessors.append(acc)
            return acc_idx

        out_skins: list[dict] = []
        if skel_gltf.get("skins"):
            src_skin = skel_gltf["skins"][0]
            skin_entry: dict = {
                "name": src_skin.get("name", "Armature"),
                "joints": [old_to_new[j] for j in src_skin["joints"] if j in old_to_new],
            }
            if "inverseBindMatrices" in src_skin:
                ibm_meta, ibm_raw = accessor_bytes(skel_gltf, skel_bin, src_skin["inverseBindMatrices"])
                skin_entry["inverseBindMatrices"] = append_accessor(ibm_meta, ibm_raw)
            out_skins.append(skin_entry)
        else:
            # Skeleton-only exports (e.g. Three.js GLTFExporter) omit `skins[]`, but Rusty Engine's
            # `Characters.CreateBody(..., restFrom)` discovers joints from `skins[0]`. Synthesize it from the 22 joints.
            joint_indices = [i for i, n in enumerate(new_nodes) if str(n.get("name", "")).startswith("mixamorig:")]
            ibm_raw = build_skin_ibms(new_nodes, joint_indices)
            ibm_acc = append_accessor(
                {"componentType": 5126, "count": len(joint_indices), "type": "MAT4"},
                ibm_raw,
            )
            out_skins.append({
                "name": "Armature",
                "inverseBindMatrices": ibm_acc,
                "joints": joint_indices,
            })

        out_animations: list[dict] = []
        total_flips_fixed = 0

        def pack_one_clip(clip_id: str, g: dict, b: bytes, anim: dict, strip_forward_motion: bool) -> None:
            nonlocal total_flips_fixed
            assert clip_id == clip_id.lower(), f"Clip ID must be lowercase: {clip_id}"
            src_names = [n.get("name") for n in g["nodes"]]
            hips_src_idx = next((i for i, nm in enumerate(src_names) if nm == hips_name), None)
            src_arm_rot, src_arm_scale = hips_ancestor_transform(g, hips_src_idx)
            has_arm_rot = abs(src_arm_rot[0]) > 1e-4 or abs(src_arm_rot[1]) > 1e-4 or abs(src_arm_rot[2]) > 1e-4

            new_samplers: list[dict] = []
            new_channels: list[dict] = []
            input_map: dict[int, int] = {}

            for ch in anim["channels"]:
                src_node_idx = ch["target"].get("node")
                if src_node_idx is None:
                    continue
                jname = src_names[src_node_idx]
                if jname not in dst_name_to_node:
                    continue
                dst_node_idx = dst_name_to_node[jname]
                path = ch["target"]["path"]
                # Skip non-hips translation and scale channels so differing source bone lengths never deform Parahuman limbs.
                if path == "scale" or (path == "translation" and jname != hips_name):
                    continue
                samp = anim["samplers"][ch["sampler"]]

                in_idx = samp["input"]
                if in_idx not in input_map:
                    in_meta, in_raw = accessor_bytes(g, b, in_idx)
                    times = list(struct.unpack(f"<{in_meta['count']}f", in_raw))
                    t0 = times[0] if times else 0.0
                    if t0 != 0.0:
                        times = [t - t0 for t in times]
                        in_raw = struct.pack(f"<{len(times)}f", *times)
                    in_meta["min"] = [min(times)]
                    in_meta["max"] = [max(times)]
                    input_map[in_idx] = append_accessor(in_meta, in_raw)

                out_meta, out_raw = accessor_bytes(g, b, samp["output"])
                if path == "translation" and jname == hips_name:
                    raw_vals = [struct.unpack_from("<fff", out_raw, i * 12) for i in range(out_meta["count"])]
                    if raw_vals:
                        # Fold source Armature scale + rotation into canonical Y-up metres (X=lateral, Y=height, Z=forward).
                        vals = [
                            list(quat_rotate_vec(src_arm_rot, (v[0] * src_arm_scale, v[1] * src_arm_scale, v[2] * src_arm_scale)))
                            for v in raw_vals
                        ]
                        base_x = vals[0][0]
                        base_z = vals[0][2]
                        if strip_forward_motion:
                            for v in vals:
                                v[0] -= base_x
                                v[2] = 0.0
                        else:
                            for v in vals:
                                v[0] -= base_x
                                v[2] -= base_z
                        out_raw = b"".join(struct.pack("<fff", v[0], v[1], v[2]) for v in vals)
                        out_meta["min"] = [min(v[k] for v in vals) for k in range(3)]
                        out_meta["max"] = [max(v[k] for v in vals) for k in range(3)]
                elif path == "rotation":
                    raw_qs = [struct.unpack_from("<ffff", out_raw, i * 16) for i in range(out_meta["count"])]
                    if raw_qs:
                        qs: list[tuple[float, float, float, float]] = []
                        for i, q in enumerate(raw_qs):
                            qn = quat_norm(q)
                            if jname == hips_name and has_arm_rot:
                                qn = quat_norm(quat_mul(src_arm_rot, qn))
                            if i > 0:
                                prev = qs[i - 1]
                                if (prev[0] * qn[0] + prev[1] * qn[1] + prev[2] * qn[2] + prev[3] * qn[3]) < 0.0:
                                    qn = (-qn[0], -qn[1], -qn[2], -qn[3])
                                    total_flips_fixed += 1
                            qs.append(qn)
                        out_raw = b"".join(struct.pack("<ffff", q[0], q[1], q[2], q[3]) for q in qs)
                        out_meta["min"] = [min(q[k] for q in qs) for k in range(4)]
                        out_meta["max"] = [max(q[k] for q in qs) for k in range(4)]

                out_acc = append_accessor(out_meta, out_raw)
                sampler_idx = len(new_samplers)
                new_samplers.append({
                    "input": input_map[in_idx],
                    "interpolation": samp.get("interpolation", "LINEAR"),
                    "output": out_acc,
                })
                new_channels.append({
                    "sampler": sampler_idx,
                    "target": {"node": dst_node_idx, "path": path},
                })

            out_animations.append({
                "name": clip_id,
                "channels": new_channels,
                "samplers": new_samplers,
            })

        # 1. Pack canonical Mixamo + Mixamo-FBX clips (folded into Y-up canonical mixamo-22).
        for clip_id, pack_sub, filename, strip_forward_motion in MIXAMO_CLIPS:
            g, b = load_glb(packs_root / pack_sub / filename)
            pack_one_clip(clip_id, g, b, g["animations"][0], strip_forward_motion)

        # 2. Pack Studio-retargeted UAL town-life clips (already on canonical mixamo-22).
        ual_anims_by_name = {a.get("name"): a for a in skel_gltf.get("animations", [])}
        for clip_id, ual_name, strip_forward_motion in UAL_RETARGET_CLIPS:
            if ual_name not in ual_anims_by_name:
                raise KeyError(f"Retargeted UAL GLB missing expected clip '{ual_name}'")
            pack_one_clip(clip_id, skel_gltf, skel_bin, ual_anims_by_name[ual_name], strip_forward_motion)

        while len(out_bin) % 4 != 0:
            out_bin.append(0)

        out_gltf: dict = {
            "asset": {"version": "2.0", "generator": "rusty-wandering pack_parahuman.py"},
            "scene": 0,
            "scenes": [{"name": "Scene", "nodes": new_scene_nodes}],
            "nodes": new_nodes,
            "animations": out_animations,
            "accessors": out_accessors,
            "bufferViews": out_buffer_views,
            "buffers": [{"byteLength": len(out_bin)}],
        }
        if out_skins:
            out_gltf["skins"] = out_skins

        json_bytes = json.dumps(out_gltf, separators=(",", ":")).encode("utf-8")
        while len(json_bytes) % 4 != 0:
            json_bytes += b" "

        total_len = 12 + 8 + len(json_bytes) + 8 + len(out_bin)
        out_glb.parent.mkdir(parents=True, exist_ok=True)
        with out_glb.open("wb") as f:
            f.write(struct.pack("<4sII", b"glTF", 2, total_len))
            f.write(struct.pack("<II", len(json_bytes), 0x4E4F534A))
            f.write(json_bytes)
            f.write(struct.pack("<II", len(out_bin), 0x004E4942))
            f.write(out_bin)
        print(
            f"Packed canonical mixamo-22 clip pack ({len(out_animations)} clips, "
            f"{total_flips_fixed} antipodal flips fixed, {total_len / 1024:.1f} KB) -> {out_glb}"
        )

    # Mandatory dual QA audit gates: local audit_clips.py + Studio full-FK audit-glb.
    audit_script = Path(__file__).resolve().with_name("audit_clips.py")
    if audit_script.exists() and bone_map_path.exists():
        subprocess.run(
            [sys.executable, str(audit_script), "--bone-map", str(bone_map_path), str(out_glb)],
            check=True,
        )
    if studio_bin.exists():
        subprocess.run(
            [str(studio_bin), "motion", "audit-glb", str(out_glb), "--target-rig", "mixamo-22"],
            check=True,
        )


def export_overlay(studio_bin: Path, overlay_src: Path, overlay_dst: Path) -> None:
    if overlay_dst.exists():
        shutil.rmtree(overlay_dst)
    subprocess.run(
        [str(studio_bin), "export-parahuman-data", "-overlay", "-source", str(overlay_src), str(overlay_dst)],
        check=True,
    )


def main() -> int:
    repo = Path(__file__).resolve().parents[3]
    parser = argparse.ArgumentParser()
    parser.add_argument("--base-src", type=Path, default=Path("/home/agent/dev/rusty-parahuman/data"))
    parser.add_argument("--overlay-src", type=Path, default=repo / "authoring/assets/parahuman-overlay")
    parser.add_argument("--packs-root", type=Path, default=Path("/home/agent/dev/asset-studio/packages/motion-data/packs"))
    parser.add_argument("--studio-bin", type=Path, default=Path("/home/agent/dev/asset-studio/bin/studio"))
    parser.add_argument("--out-dir", type=Path, default=repo / "content/game/people/parahuman")
    parser.add_argument("--clips-only", action="store_true", help="Only rebuild and audit townsfolk.clips.glb.")
    args = parser.parse_args()

    if not args.clips_only:
        build_base_bundle(args.base_src, args.out_dir / "base")
        export_overlay(args.studio_bin, args.overlay_src, args.out_dir / "overlay")
    build_clip_pack(args.packs_root, args.studio_bin, args.out_dir / "townsfolk.clips.glb", args.out_dir / "base" / "bone-map.json")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
