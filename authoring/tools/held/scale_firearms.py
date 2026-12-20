#!/usr/bin/env python3
"""Uniformly scale Wandering Years 19th-century firearm GLBs and their weapon-rig/1 sidecars
for heroic first-person & third-person silhouette readability (preserving baked NB3 textures,
normals, skin weights, and mechanical bone animations).

Records `heroicScale` in each `.weapon-rig.json` (and skips already-scaled files unless
re-scaling relative to previous `heroicScale`) so repeated runs are safely idempotent.
"""

from __future__ import annotations

import json
import struct
from pathlib import Path

REPO_ROOT = Path(__file__).resolve().parents[3]
HELD_DIR = REPO_ROOT / "content" / "game" / "held"
RIGS_DIR = HELD_DIR / "rigs"

LONGARM_SCALE = 1.38
PISTOL_SCALE = 1.45

LONGARMS = [
    "flintlock_musket",
    "rifled_musket",
    "military_rifle",
    "percussion_rifle",
    "kentucky_rifle",
    "cavalry_carbine",
    "breech_carbine",
    "revolving_rifle",
    "double_barrel_fowler",
    "coach_gun",
    "brass_blunderbuss",
]

PISTOLS = [
    "flintlock_pistol",
    "percussion_pistol",
    "dueling_pistol",
    "percussion_revolver",
    "dragoon_revolver",
    "pepperbox_revolver",
    "pocket_derringer",
]

# Dedicated firearm-only attachments that ride bone_bayonet / bone_stock via MeshJointAttachment
ATTACHMENTS = [
    ("socket_bayonet", LONGARM_SCALE),
    ("dragoon_shoulder_stock", PISTOL_SCALE),
]


def scale_glb_uniform(path: Path, scale: float) -> None:
    data = path.read_bytes()
    magic, version, _ = struct.unpack_from("<III", data, 0)
    jlen, _ = struct.unpack_from("<II", data, 12)
    gltf = json.loads(data[20 : 20 + jlen])
    b_hdr = 20 + jlen
    blen, _ = struct.unpack_from("<II", data, b_hdr)
    bin_buf = bytearray(data[b_hdr + 8 : b_hdr + 8 + blen])

    def acc_slice(idx: int):
        acc = gltf["accessors"][idx]
        bv = gltf["bufferViews"][acc["bufferView"]]
        off = bv.get("byteOffset", 0) + acc.get("byteOffset", 0)
        stride = bv.get("byteStride", 0)
        return acc, bv, off, stride

    # 1. Scale all vertex POSITION accessors and update min/max bounds
    scaled_pos: set[int] = set()
    for mesh in gltf.get("meshes", []):
        for prim in mesh.get("primitives", []):
            idx = prim.get("attributes", {}).get("POSITION")
            if idx is None or idx in scaled_pos:
                continue
            scaled_pos.add(idx)
            acc, _, off, stride = acc_slice(idx)
            step = stride if stride else 12
            mins = [1e30, 1e30, 1e30]
            maxs = [-1e30, -1e30, -1e30]
            for i in range(acc["count"]):
                o = off + i * step
                x, y, z = struct.unpack_from("<fff", bin_buf, o)
                x *= scale
                y *= scale
                z *= scale
                struct.pack_into("<fff", bin_buf, o, x, y, z)
                if x < mins[0]:
                    mins[0] = x
                if y < mins[1]:
                    mins[1] = y
                if z < mins[2]:
                    mins[2] = z
                if x > maxs[0]:
                    maxs[0] = x
                if y > maxs[1]:
                    maxs[1] = y
                if z > maxs[2]:
                    maxs[2] = z
            acc["min"] = mins
            acc["max"] = maxs

    # 2. Scale skin inverseBindMatrices translation column (floats 12..14)
    scaled_ibm: set[int] = set()
    for skin in gltf.get("skins", []):
        idx = skin.get("inverseBindMatrices")
        if idx is None or idx in scaled_ibm:
            continue
        scaled_ibm.add(idx)
        acc, _, off, stride = acc_slice(idx)
        step = stride if stride else 64
        for i in range(acc["count"]):
            o = off + i * step
            tx, ty, tz = struct.unpack_from("<fff", bin_buf, o + 48)
            struct.pack_into("<fff", bin_buf, o + 48, tx * scale, ty * scale, tz * scale)

    # 3. Scale node translations
    for node in gltf.get("nodes", []):
        if "translation" in node:
            node["translation"] = [v * scale for v in node["translation"]]

    # 4. Scale animation translation keyframes (e.g. ramrod slides, breech blocks)
    scaled_anim: set[int] = set()
    for anim in gltf.get("animations", []):
        for ch in anim.get("channels", []):
            if ch.get("target", {}).get("path") == "translation":
                idx = anim["samplers"][ch["sampler"]]["output"]
                if idx in scaled_anim:
                    continue
                scaled_anim.add(idx)
                acc, _, off, stride = acc_slice(idx)
                step = stride if stride else 12
                for i in range(acc["count"]):
                    o = off + i * step
                    x, y, z = struct.unpack_from("<fff", bin_buf, o)
                    struct.pack_into("<fff", bin_buf, o, x * scale, y * scale, z * scale)
                if "min" in acc:
                    acc["min"] = [v * scale for v in acc["min"]]
                if "max" in acc:
                    acc["max"] = [v * scale for v in acc["max"]]

    jbytes = json.dumps(gltf, separators=(",", ":")).encode("utf-8")
    while len(jbytes) % 4:
        jbytes += b" "
    while len(bin_buf) % 4:
        bin_buf += b"\x00"
    total = 12 + 8 + len(jbytes) + 8 + len(bin_buf)
    out = bytearray()
    out += struct.pack("<III", magic, version, total)
    out += struct.pack("<II", len(jbytes), 0x4E4F534A)
    out += jbytes
    out += struct.pack("<II", len(bin_buf), 0x004E4942)
    out += bin_buf
    path.write_bytes(bytes(out))


def scale_rig_json(path: Path, scale: float, target_scale: float) -> None:
    d = json.loads(path.read_text())

    def sc_vec(v):
        return [round(x * scale, 5) for x in v]

    def sc_num(v):
        return round(v * scale, 5)

    if "palmFrame" in d:
        pf = d["palmFrame"]
        if "offHandSocket" in pf:
            pf["offHandSocket"] = sc_vec(pf["offHandSocket"])
        if "tipOffset" in pf:
            pf["tipOffset"] = sc_vec(pf["tipOffset"])
    if "aim" in d:
        for k in ("origin", "muzzle"):
            if k in d["aim"]:
                d["aim"][k] = sc_vec(d["aim"][k])
    if "offHandSocket" in d:
        d["offHandSocket"] = sc_vec(d["offHandSocket"])
    if "offHandGrip" in d:
        oh = d["offHandGrip"]
        for k in ("center", "surfacePoint"):
            if k in oh:
                oh[k] = sc_vec(oh[k])
        for k in ("halfWidthM", "halfHeightM"):
            if k in oh:
                oh[k] = sc_num(oh[k])
    if "sightLine" in d:
        for k in ("rear", "front"):
            if k in d["sightLine"]:
                d["sightLine"][k] = sc_vec(d["sightLine"][k])
    if "parts" in d:
        for pname, part in d["parts"].items():
            if not isinstance(part, dict):
                continue
            if pname == "custom":
                for cp in part.values():
                    if isinstance(cp, dict) and "point" in cp:
                        cp["point"] = sc_vec(cp["point"])
                continue
            for k in ("point", "surfacePoint", "rear", "front"):
                if k in part and isinstance(part[k], list):
                    part[k] = sc_vec(part[k])
            for k in ("lengthM", "radiusM", "halfWidthM", "halfHeightM"):
                if k in part:
                    part[k] = sc_num(part[k])
    if "movingParts" in d:
        for mp in d["movingParts"].values():
            if "pivot" in mp:
                mp["pivot"] = sc_vec(mp["pivot"])
            if mp.get("kind") == "slide" and "range" in mp:
                mp["range"] = [sc_num(x) for x in mp["range"]]
    if "handle" in d:
        h = d["handle"]
        for k in ("center", "tipLocal", "offHandLocal", "crossSectionM"):
            if k in h and isinstance(h[k], list):
                h[k] = sc_vec(h[k])
        for k in ("lengthM", "radiusM", "guardOffsetM", "buttOffsetM", "overallLengthM"):
            if k in h:
                h[k] = sc_num(h[k])
        if "offHandGrip" in h:
            oh = h["offHandGrip"]
            for k in ("center", "surfacePoint"):
                if k in oh:
                    oh[k] = sc_vec(oh[k])
            for k in ("halfWidthM", "halfHeightM"):
                if k in oh:
                    oh[k] = sc_num(oh[k])

    d["heroicScale"] = target_scale
    path.write_text(json.dumps(d, indent=2) + "\n")


def main() -> None:
    targets = [(wid, LONGARM_SCALE) for wid in LONGARMS] + [(wid, PISTOL_SCALE) for wid in PISTOLS]
    for wid, target_scale in targets:
        glb = HELD_DIR / f"{wid}.glb"
        rig = RIGS_DIR / f"{wid}.weapon-rig.json"
        d = json.loads(rig.read_text())
        prev_scale = float(d.get("heroicScale", 1.0))
        ratio = target_scale / prev_scale
        if abs(ratio - 1.0) < 1e-4:
            print(f"SKIP {wid:24s} (already at {target_scale:.2f}x)")
            continue
        scale_glb_uniform(glb, ratio)
        scale_rig_json(rig, ratio, target_scale)
        print(f"OK   {wid:24s} {prev_scale:.2f}x -> {target_scale:.2f}x")

    # Attachments have no weapon-rig sidecar; record marker in glTF asset.extras.heroicScale
    for wid, target_scale in ATTACHMENTS:
        glb = HELD_DIR / f"{wid}.glb"
        data = glb.read_bytes()
        jlen = struct.unpack_from("<I", data, 12)[0]
        gltf = json.loads(data[20 : 20 + jlen])
        prev_scale = float(gltf.get("asset", {}).get("extras", {}).get("heroicScale", 1.0))
        ratio = target_scale / prev_scale
        if abs(ratio - 1.0) < 1e-4:
            print(f"SKIP {wid:24s} (already at {target_scale:.2f}x)")
            continue
        scale_glb_uniform(glb, ratio)
        # Stamp asset.extras.heroicScale cleanly
        data = glb.read_bytes()
        magic, version, _ = struct.unpack_from("<III", data, 0)
        jlen, _ = struct.unpack_from("<II", data, 12)
        gltf = json.loads(data[20 : 20 + jlen])
        gltf.setdefault("asset", {}).setdefault("extras", {})["heroicScale"] = target_scale
        b_hdr = 20 + jlen
        blen, _ = struct.unpack_from("<II", data, b_hdr)
        bin_buf = bytearray(data[b_hdr + 8 : b_hdr + 8 + blen])
        jbytes = json.dumps(gltf, separators=(",", ":")).encode("utf-8")
        while len(jbytes) % 4:
            jbytes += b" "
        while len(bin_buf) % 4:
            bin_buf += b"\x00"
        total = 12 + 8 + len(jbytes) + 8 + len(bin_buf)
        out = bytearray()
        out += struct.pack("<III", magic, version, total)
        out += struct.pack("<II", len(jbytes), 0x4E4F534A)
        out += jbytes
        out += struct.pack("<II", len(bin_buf), 0x004E4942)
        out += bin_buf
        glb.write_bytes(bytes(out))
        print(f"OK   {wid:24s} {prev_scale:.2f}x -> {target_scale:.2f}x (attachment)")


if __name__ == "__main__":
    main()
