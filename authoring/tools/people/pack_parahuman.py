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
import os
import shutil
import struct
import subprocess
import sys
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


def build_clip_pack(packs_root: Path, out_glb: Path, bone_map_path: Path) -> None:
    """Packs skeleton-only Mixamo clips by joint name with metre normalization, in-place hips, and QA audit gate."""
    first_gltf, first_bin = load_glb(packs_root / MIXAMO_CLIPS[0][1] / MIXAMO_CLIPS[0][2])

    # Keep only skeleton nodes + armature root (drop Beta_Joints / Beta_Surface mesh nodes).
    mesh_node_indices = {i for i, n in enumerate(first_gltf["nodes"]) if "mesh" in n}
    old_to_new: dict[int, int] = {}
    new_nodes: list[dict] = []
    for i, node in enumerate(first_gltf["nodes"]):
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
    new_scene_nodes = [old_to_new[i] for i in first_gltf["scenes"][0]["nodes"] if i in old_to_new]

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

    # Copy skin joints + inverseBindMatrices
    src_skin = first_gltf["skins"][0]
    ibm_meta, ibm_raw = accessor_bytes(first_gltf, first_bin, src_skin["inverseBindMatrices"])
    ibm_acc = append_accessor(ibm_meta, ibm_raw)
    out_skins = [{
        "name": src_skin.get("name", "Armature"),
        "inverseBindMatrices": ibm_acc,
        "joints": [old_to_new[j] for j in src_skin["joints"]],
    }]

    hips_name = "mixamorig:Hips"
    out_animations: list[dict] = []

    for clip_id, pack_sub, filename, strip_forward_motion in MIXAMO_CLIPS:
        assert clip_id == clip_id.lower(), f"Clip ID must be lowercase: {clip_id}"
        src_path = packs_root / pack_sub / filename
        g, b = load_glb(src_path)
        src_names = [n.get("name") for n in g["nodes"]]

        # Detect source armature scale (e.g. 0.01 cm on mixamo-fbx vs 1.0 m on mixamo) to normalize Hips translations to metres.
        hips_src_idx = next((i for i, nm in enumerate(src_names) if nm == hips_name), None)
        arm_scale = 1.0
        if hips_src_idx is not None:
            for n in g["nodes"]:
                if hips_src_idx in n.get("children", []):
                    sc = n.get("scale", [1.0, 1.0, 1.0])
                    arm_scale = float(sc[0])
                    break

        anim = g["animations"][0]
        new_samplers: list[dict] = []
        new_channels: list[dict] = []

        # Cache converted input time accessors within each clip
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
                vals = [list(struct.unpack_from("<fff", out_raw, i * 12)) for i in range(out_meta["count"])]
                if vals:
                    # Normalize source armature cm/m scale to target metres.
                    if abs(arm_scale - 1.0) > 1e-4:
                        for v in vals:
                            v[0] *= arm_scale
                            v[1] *= arm_scale
                            v[2] *= arm_scale
                    if strip_forward_motion:
                        # Zero horizontal forward drift (local Y under Z-up Armature wrapper) while preserving
                        # lateral sway (X) and vertical step bobbing (Z).
                        base_x = vals[0][0]
                        for v in vals:
                            v[0] = v[0] - base_x
                            v[1] = 0.0
                    else:
                        # Center resting horizontal offset on idle clips so residents stay centered on their anchor.
                        base_x = vals[0][0]
                        base_y = vals[0][1]
                        for v in vals:
                            v[0] = v[0] - base_x
                            v[1] = v[1] - base_y
                    out_raw = b"".join(struct.pack("<fff", v[0], v[1], v[2]) for v in vals)
                    out_meta["min"] = [min(v[k] for v in vals) for k in range(3)]
                    out_meta["max"] = [max(v[k] for v in vals) for k in range(3)]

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

    while len(out_bin) % 4 != 0:
        out_bin.append(0)

    out_gltf = {
        "asset": {"version": "2.0", "generator": "rusty-wandering pack_parahuman.py"},
        "scene": 0,
        "scenes": [{"name": "Scene", "nodes": new_scene_nodes}],
        "nodes": new_nodes,
        "skins": out_skins,
        "animations": out_animations,
        "accessors": out_accessors,
        "bufferViews": out_buffer_views,
        "buffers": [{"byteLength": len(out_bin)}],
    }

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
    print(f"Packed Mixamo clip pack ({len(out_animations)} clips: {[a['name'] for a in out_animations]}, {total_len / 1024:.1f} KB) -> {out_glb}")

    # Mandatory Parahuman rig/pivot/scale QA audit gate on the packed output.
    audit_script = Path(__file__).resolve().with_name("audit_clips.py")
    if audit_script.exists() and bone_map_path.exists():
        subprocess.run(
            [sys.executable, str(audit_script), "--bone-map", str(bone_map_path), str(out_glb)],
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
    build_clip_pack(args.packs_root, args.out_dir / "townsfolk.clips.glb", args.out_dir / "base" / "bone-map.json")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
