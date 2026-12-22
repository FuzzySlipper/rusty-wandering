#!/usr/bin/env python3
"""Export headless, textured 57-joint Wandering Years Parahuman FP arms GLB via rusty-parahuman + studio motion.

Pipeline:
  1. Bakes each archetype group of `motion-spec/1` clips onto the canonical 57-joint FPS skeleton
     (`studio motion bake --skeleton-only --rig mpfb-57-fps --fps-context ... --weapon-rig ...`)
     so all 6-DOF `weaponIk`, `leadWith: "cuttingEdge"`, and `lockOffHand: true` poses are solved
     against each archetype's exact `asset-studio.weapon-rig/1` sidecar and merged into one pack.
  2. `rusty-parahuman`'s `parahuman export --profile first-person --headless --eye-clearance`
     assembles the Wandering Years character (base + overlay) and fits rest rotations to the clip pack.
  3. Rotation channels for the 57 joints are grafted into the exported GLB so Engine `FirstPersonArms`
     loads and plays all 23 clips directly.

`--groups sword,spear` instead rebakes only the named clip groups and swaps them into the existing
`--out` GLB. The body and every other clip keep their exact data, so tuning melee cannot move the
firearm poses. Firearm groups need the off-hand post-solve and are only rebuilt by a full export.

A full export keeps the `rifle` clips of the existing `--out` GLB (`--keep rifle`, the default). They were
baked before the 2026-12-21 arm solver from targets the arm cannot quite reach, and rebaking them puts the
support sleeve over the gun and rolls the sights off centre. Re-key `fps_rifle_ready` and `fps_rifle_ads`
to a reachable hold first, then rebake with `--keep none`.
"""

import argparse
import concurrent.futures
import json
import math
import os
import shutil
import struct
import subprocess
import tempfile
from pathlib import Path

import numpy as np

REPO_ROOT = Path(__file__).resolve().parents[3]
ASSET_STUDIO = (REPO_ROOT.parent / "asset-studio").resolve()
RUSTY_PARAHUMAN = (REPO_ROOT.parent / "rusty-parahuman").resolve()
CLIPS_DIR = REPO_ROOT / "authoring" / "motion" / "fps"
FPS_CTX = REPO_ROOT / "authoring" / "motion" / "fps-context.json"
HELD_DIR = REPO_ROOT / "content" / "game" / "held"
RIGS_DIR = HELD_DIR / "rigs"
DEFAULT_BUNDLE = REPO_ROOT / "content" / "game" / "people" / "parahuman" / "base"
DEFAULT_OVERLAY = REPO_ROOT / "content" / "game" / "people" / "parahuman" / "overlay"

# (group_name, archetype_stem_or_None, clip_filenames)
CLIP_GROUPS: list[tuple[str, str | None, list[str]]] = [
    ("unarmed", None, [
        "grip.motion.json",
        "fps_fists_idle.motion.json",
        "fps_fists_punch.motion.json",
    ]),
    ("sword", "cavalry_sabre_1840", [
        "fps_sword_idle.motion.json",
        "fps_sword_slash.motion.json",
        "fps_melee_equip.motion.json",
        "fps_melee_walk.motion.json",
    ]),
    ("knife", "bowie_knife", [
        "fps_knife_idle.motion.json",
        "fps_knife_slash.motion.json",
    ]),
    ("hatchet", "camp_hatchet", [
        "fps_hatchet_idle.motion.json",
        "fps_hatchet_chop.motion.json",
    ]),
    ("heavy_tool", "miners_pickaxe", [
        "fps_pickaxe_idle.motion.json",
        "fps_pickaxe_swing.motion.json",
    ]),
    ("spear", "boar_spear", [
        "fps_spear_idle.motion.json",
        "fps_spear_thrust.motion.json",
    ]),
    ("pistol", "flintlock_pistol", [
        "fps_pistol_idle.motion.json",
        "fps_pistol_fire.motion.json",
        "fps_pistol_ads.motion.json",
        "fps_pistol_ads_fire.motion.json",
        "fps_pistol_reload.motion.json",
    ]),
    ("rifle", "flintlock_musket", [
        "fps_rifle_idle.motion.json",
        "fps_rifle_fire.motion.json",
        "fps_heavy_longarm_fire.motion.json",
        "fps_rifle_ads.motion.json",
        "fps_rifle_ads_fire.motion.json",
        "fps_heavy_longarm_ads_fire.motion.json",
        "fps_rifle_reload.motion.json",
        "fps_firearm_equip.motion.json",
    ]),
]


def find_studio() -> str:
    local_bin = ASSET_STUDIO / "bin" / "studio"
    if local_bin.is_file() and os.access(local_bin, os.X_OK):
        return str(local_bin)
    found = shutil.which("studio")
    if found:
        return found
    raise FileNotFoundError("studio CLI not found in ../asset-studio/bin/studio or PATH")


def find_parahuman() -> str:
    for rel in ("target/release/parahuman", "target/debug/parahuman"):
        p = RUSTY_PARAHUMAN / rel
        if p.is_file() and os.access(p, os.X_OK):
            return str(p)
    raise FileNotFoundError("parahuman CLI not built in ../rusty-parahuman/target/{release,debug}/parahuman")


def read_glb(path: Path) -> tuple[dict, bytearray]:
    b = path.read_bytes()
    jlen = struct.unpack("<I", b[12:16])[0]
    g = json.loads(b[20 : 20 + jlen])
    boff = 20 + jlen
    blen = struct.unpack("<I", b[boff : boff + 4])[0]
    bin_data = bytearray(b[boff + 8 : boff + 8 + blen])
    return g, bin_data


def write_glb(path: Path, g: dict, bin_data: bytearray) -> None:
    while len(bin_data) % 4:
        bin_data.append(0)
    g["buffers"][0]["byteLength"] = len(bin_data)
    jbytes = bytearray(json.dumps(g, separators=(",", ":")).encode("utf-8"))
    while len(jbytes) % 4:
        jbytes.append(0x20)
    total = 12 + 8 + len(jbytes) + 8 + len(bin_data)
    path.parent.mkdir(parents=True, exist_ok=True)
    with open(path, "wb") as f:
        f.write(b"glTF")
        f.write(struct.pack("<II", 2, total))
        f.write(struct.pack("<I", len(jbytes)) + b"JSON" + jbytes)
        f.write(struct.pack("<I", len(bin_data)) + b"BIN\x00" + bin_data)


def append_accessor(dst_g: dict, dst_bin: bytearray, src_g: dict, src_bin: bytearray, src_acc_idx: int) -> int:
    acc = dict(src_g["accessors"][src_acc_idx])
    bv = src_g["bufferViews"][acc["bufferView"]]
    start = bv.get("byteOffset", 0) + acc.get("byteOffset", 0)
    comp_bytes = {5120: 1, 5121: 1, 5122: 2, 5123: 2, 5125: 4, 5126: 4}[acc["componentType"]]
    num_comps = {"SCALAR": 1, "VEC2": 2, "VEC3": 3, "VEC4": 4, "MAT4": 16}[acc["type"]]
    nbytes = acc["count"] * num_comps * comp_bytes
    chunk = src_bin[start : start + nbytes]
    while len(dst_bin) % 4:
        dst_bin.append(0)
    new_off = len(dst_bin)
    dst_bin.extend(chunk)
    new_bv_idx = len(dst_g["bufferViews"])
    dst_g["bufferViews"].append({"buffer": 0, "byteOffset": new_off, "byteLength": len(chunk)})
    acc["bufferView"] = new_bv_idx
    acc.pop("byteOffset", None)
    new_acc_idx = len(dst_g["accessors"])
    dst_g["accessors"].append(acc)
    return new_acc_idx


def graft_clip_packs(model_glb: Path, pack_glbs: list[Path], out_glb: Path) -> list[str]:
    g, bin_data = read_glb(model_glb)
    dst_by_name = {nd.get("name"): i for i, nd in enumerate(g["nodes"]) if nd.get("name")}
    anims = []
    for pack_glb in pack_glbs:
        pack_g, pack_bin = read_glb(pack_glb)
        pack_node_names = {i: nd.get("name") for i, nd in enumerate(pack_g["nodes"])}
        acc_cache: dict[int, int] = {}
        for anim in pack_g.get("animations", []):
            samplers = []
            channels = []
            for ch in anim["channels"]:
                t = ch["target"]
                if "node" not in t or t["path"] != "rotation":
                    continue
                jname = pack_node_names.get(t["node"])
                if jname not in dst_by_name:
                    continue
                src_s = anim["samplers"][ch["sampler"]]
                in_acc = acc_cache.get(src_s["input"])
                if in_acc is None:
                    in_acc = append_accessor(g, bin_data, pack_g, pack_bin, src_s["input"])
                    acc_cache[src_s["input"]] = in_acc
                out_acc = acc_cache.get(src_s["output"])
                if out_acc is None:
                    out_acc = append_accessor(g, bin_data, pack_g, pack_bin, src_s["output"])
                    acc_cache[src_s["output"]] = out_acc
                s_idx = len(samplers)
                samplers.append({"input": in_acc, "output": out_acc, "interpolation": src_s.get("interpolation", "LINEAR")})
                channels.append({"sampler": s_idx, "target": {"node": dst_by_name[jname], "path": "rotation"}})
            anims.append({"name": anim["name"], "samplers": samplers, "channels": channels})
    g["animations"] = anims
    write_glb(out_glb, g, bin_data)
    return [a["name"] for a in anims]


def replace_clips(glb_path: Path, pack_glbs: list[Path]) -> list[str]:
    """Swap clips in `glb_path` for the same-named clips in `pack_glbs`, keeping clip order and all other data."""
    src_g, src_bin = read_glb(glb_path)
    dst_by_name = {nd.get("name"): i for i, nd in enumerate(src_g["nodes"]) if nd.get("name")}
    fresh: dict[str, tuple[dict, dict, bytearray]] = {}
    for pack in pack_glbs:
        pack_g, pack_bin = read_glb(pack)
        for anim in pack_g.get("animations", []):
            fresh[anim["name"]] = (anim, pack_g, pack_bin)
    missing = set(fresh) - {a["name"] for a in src_g["animations"]}
    if missing:
        raise RuntimeError(f"{glb_path.name} has no clips named {sorted(missing)}; run a full export")

    # Clip data is one block at the end of the file: cut there, then write every clip back in order.
    first_acc = min(s[k] for a in src_g["animations"] for s in a["samplers"] for k in ("input", "output"))
    first_bv = min(acc["bufferView"] for acc in src_g["accessors"][first_acc:])
    cut = src_g["bufferViews"][first_bv]["byteOffset"]
    kept = src_g["bufferViews"][:first_bv]
    if any(bv.get("byteOffset", 0) + bv["byteLength"] > cut for bv in kept) or any(
        img.get("bufferView", -1) >= first_bv for img in src_g.get("images", [])
    ):
        raise RuntimeError(f"{glb_path.name}: clip data is not at the end of the file; run a full export")
    g = {**src_g, "accessors": src_g["accessors"][:first_acc], "bufferViews": list(kept)}
    bin_data = bytearray(src_bin[:cut])

    anims = []
    for old in src_g["animations"]:
        anim, from_g, from_bin = fresh.get(old["name"], (old, src_g, src_bin))
        is_new = old["name"] in fresh
        acc_cache: dict[int, int] = {}
        samplers, channels = [], []
        for ch in anim["channels"]:
            t = ch["target"]
            node = t["node"]
            if is_new:
                node = dst_by_name.get(from_g["nodes"][node].get("name"))
                if t["path"] != "rotation" or node is None:
                    continue
            s = anim["samplers"][ch["sampler"]]
            for k in ("input", "output"):
                if s[k] not in acc_cache:
                    acc_cache[s[k]] = append_accessor(g, bin_data, from_g, from_bin, s[k])
            channels.append({"sampler": len(samplers), "target": {"node": node, "path": t["path"]}})
            samplers.append({**s, "input": acc_cache[s["input"]], "output": acc_cache[s["output"]]})
        anims.append({**old, "samplers": samplers, "channels": channels})
    g["animations"] = anims
    tmp = glb_path.with_suffix(".tmp.glb")
    write_glb(tmp, g, bin_data)
    os.replace(tmp, glb_path)
    return sorted(fresh)


STATIC_POSE_CLIPS: set[str] = {
    "FPS_Rifle_Idle",
    "FPS_Rifle_Ads",
    "FPS_Pistol_Idle",
    "FPS_Pistol_Ads",
}

LONGARM_OFFHAND_LOCK_CLIPS: set[str] = {
    "FPS_Rifle_Idle",
    "FPS_Rifle_Ads",
    "FPS_Rifle_Fire",
    "FPS_Rifle_Ads_Fire",
    "FPS_HeavyLongarm_Fire",
    "FPS_HeavyLongarm_Ads_Fire",
}


def _q_norm(q: np.ndarray) -> np.ndarray:
    q = np.asarray(q, dtype=float)
    n = float(np.linalg.norm(q))
    return q / n if n > 1e-12 else np.array([0.0, 0.0, 0.0, 1.0])


def _q_mul(a: np.ndarray, b: np.ndarray) -> np.ndarray:
    ax, ay, az, aw = a
    bx, by, bz, bw = b
    return np.array([
        aw * bx + ax * bw + ay * bz - az * by,
        aw * by - ax * bz + ay * bw + az * bx,
        aw * bz + ax * by - ay * bx + az * bw,
        aw * bw - ax * bx - ay * by - az * bz,
    ])


def _q_inv(q: np.ndarray) -> np.ndarray:
    x, y, z, w = _q_norm(q)
    return np.array([-x, -y, -z, w])


def _q_to_mat(q: np.ndarray) -> np.ndarray:
    x, y, z, w = _q_norm(q)
    return np.array([
        [1.0 - 2.0 * (y * y + z * z), 2.0 * (x * y - z * w), 2.0 * (x * z + y * w)],
        [2.0 * (x * y + z * w), 1.0 - 2.0 * (x * x + z * z), 2.0 * (y * z - x * w)],
        [2.0 * (x * z - y * w), 2.0 * (y * z + x * w), 1.0 - 2.0 * (x * x + y * y)],
    ], dtype=float)


def _mat_to_q(R: np.ndarray) -> np.ndarray:
    tr = float(R[0, 0] + R[1, 1] + R[2, 2])
    if tr > 0.0:
        s = 2.0 * math.sqrt(tr + 1.0)
        return _q_norm(np.array([(R[2, 1] - R[1, 2]) / s, (R[0, 2] - R[2, 0]) / s, (R[1, 0] - R[0, 1]) / s, 0.25 * s]))
    if R[0, 0] > R[1, 1] and R[0, 0] > R[2, 2]:
        s = 2.0 * math.sqrt(1.0 + R[0, 0] - R[1, 1] - R[2, 2])
        return _q_norm(np.array([0.25 * s, (R[0, 1] + R[1, 0]) / s, (R[0, 2] + R[2, 0]) / s, (R[2, 1] - R[1, 2]) / s]))
    if R[1, 1] > R[2, 2]:
        s = 2.0 * math.sqrt(1.0 + R[1, 1] - R[0, 0] - R[2, 2])
        return _q_norm(np.array([(R[0, 1] + R[1, 0]) / s, 0.25 * s, (R[1, 2] + R[2, 1]) / s, (R[0, 2] - R[2, 0]) / s]))
    s = 2.0 * math.sqrt(1.0 + R[2, 2] - R[0, 0] - R[1, 1])
    return _q_norm(np.array([(R[0, 2] + R[2, 0]) / s, (R[1, 2] + R[2, 1]) / s, 0.25 * s, (R[1, 0] - R[0, 1]) / s]))


def _q_from_two_vecs(u: np.ndarray, v: np.ndarray) -> np.ndarray:
    u = u / max(float(np.linalg.norm(u)), 1e-12)
    v = v / max(float(np.linalg.norm(v)), 1e-12)
    d = float(np.clip(np.dot(u, v), -1.0, 1.0))
    if d > 0.999999:
        return np.array([0.0, 0.0, 0.0, 1.0])
    if d < -0.999999:
        axis = np.cross(np.array([1.0, 0.0, 0.0]), u)
        if float(np.linalg.norm(axis)) < 1e-4:
            axis = np.cross(np.array([0.0, 1.0, 0.0]), u)
        axis = axis / float(np.linalg.norm(axis))
        return np.array([axis[0], axis[1], axis[2], 0.0])
    c = np.cross(u, v)
    return _q_norm(np.array([c[0], c[1], c[2], 1.0 + d]))


def _trs_mat(t, q, s=(1.0, 1.0, 1.0)) -> np.ndarray:
    M = np.eye(4)
    M[:3, :3] = _q_to_mat(q) * np.asarray(s, dtype=float)[None, :]
    M[:3, 3] = t
    return M


def post_solve_exported_glb(glb_path: Path, rifle_rig_path: Path) -> dict[str, dict]:
    """Freeze static firearm pose clips to frame 0 (eliminating solver warm-start jitter) and run
    exact 2-bone analytical left-arm IK in the final exported Traveler skeleton space so the inner
    left palm cradles the wooden forend underside with 0mm air gap and a tucked-low elbow."""
    g, bd = read_glb(glb_path)
    nodes = g["nodes"]
    par = {c: i for i, n in enumerate(nodes) for c in n.get("children", [])}
    nidx = {n.get("name"): i for i, n in enumerate(nodes) if n.get("name")}
    wr = json.loads(rifle_rig_path.read_text())

    def read_acc(idx: int) -> np.ndarray:
        acc = g["accessors"][idx]
        bv = g["bufferViews"][acc["bufferView"]]
        off = bv.get("byteOffset", 0) + acc.get("byteOffset", 0)
        nc = {"SCALAR": 1, "VEC2": 2, "VEC3": 3, "VEC4": 4}[acc["type"]]
        arr = np.frombuffer(bd, dtype=np.float32, count=acc["count"] * nc, offset=off).copy()
        return arr.reshape(acc["count"], nc) if nc > 1 else arr

    def write_acc(idx: int, arr: np.ndarray) -> None:
        acc = g["accessors"][idx]
        bv = g["bufferViews"][acc["bufferView"]]
        off = bv.get("byteOffset", 0) + acc.get("byteOffset", 0)
        raw = np.asarray(arr, dtype=np.float32).tobytes()
        bd[off : off + len(raw)] = raw

    # 1. Freeze static pose clips to frame 0 so weaponIk warm-start deltas on frame 1..N never jitter
    for anim in g.get("animations", []):
        if anim["name"] not in STATIC_POSE_CLIPS:
            continue
        for ch in anim["channels"]:
            if ch["target"]["path"] != "rotation":
                continue
            acc_i = anim["samplers"][ch["sampler"]]["output"]
            arr = read_acc(acc_i)
            if len(arr) > 1:
                arr[:] = arr[0]
                write_acc(acc_i, arr)

    # 2. Exact target-skeleton analytical 2-bone off-hand IK for longarms
    i_hr = nidx["hand_r"]
    i_cl = nidx["clavicle_l"]
    i_up = nidx["upperarm_l"]
    i_fo = nidx["lowerarm_l"]
    i_hl = nidx["hand_l"]
    i_tw1 = nidx.get("lowerarm_twist_01_l")
    i_tw2 = nidx.get("lowerarm_twist_02_l")

    W_rest: dict[int, np.ndarray] = {}
    def gwr(i: int) -> np.ndarray:
        if i not in W_rest:
            n = nodes[i]
            M = _trs_mat(n.get("translation", [0, 0, 0]), n.get("rotation", [0, 0, 0, 1]), n.get("scale", [1, 1, 1]))
            if i in par:
                M = gwr(par[i]) @ M
            W_rest[i] = M
        return W_rest[i]

    M_hl_inv = np.linalg.inv(gwr(i_hl))
    p_mid = (M_hl_inv @ np.append(gwr(nidx["middle_01_l"])[:3, 3], 1.0))[:3]
    p_idx = (M_hl_inv @ np.append(gwr(nidx["index_01_l"])[:3, 3], 1.0))[:3]
    p_pnk = (M_hl_inv @ np.append(gwr(nidx["pinky_01_l"])[:3, 3], 1.0))[:3]
    palm_F = p_mid / float(np.linalg.norm(p_mid))
    palm_T = p_idx - p_pnk
    palm_T = palm_T - palm_F * float(np.dot(palm_T, palm_F))
    palm_T /= float(np.linalg.norm(palm_T))
    palm_N = -np.cross(palm_T, palm_F)
    palm_N /= float(np.linalg.norm(palm_N))
    palm_F = np.cross(palm_N, palm_T)
    palm_F /= float(np.linalg.norm(palm_F))
    R_palm_in_hl = np.column_stack([palm_N, palm_T, palm_F])
    # Seat inner palm surface (~15mm from knuckle-mid bone plane) directly onto wood underside
    p_palm_in_hl = 0.52 * p_mid + 0.015 * palm_N

    L1 = float(np.linalg.norm(gwr(i_fo)[:3, 3] - gwr(i_up)[:3, 3]))
    L2 = float(np.linalg.norm(gwr(i_hl)[:3, 3] - gwr(i_fo)[:3, 3]))
    M_sock = _trs_mat(wr["socket"]["position"], wr["socket"]["quaternion"])
    off_part = wr.get("parts", {}).get("offHand", {})
    # Seat inner palm hollow flush under the forend centerline: offsetting +36mm rightward (+X)
    # and +10mm upward (+Z) pulls the wooden stock firmly into the thumb-index palm cradle with
    # zero air gap instead of grazing the wood from the left edge.
    forend_base = off_part.get("surfacePoint") or wr.get("offHandGrip", {}).get("surfacePoint") or (0.0, 0.36, 0.018)
    forend_local = (float(forend_base[0]) + 0.036, float(forend_base[1]), float(forend_base[2]) + 0.010)

    stats: dict[str, dict] = {}
    for anim in g.get("animations", []):
        if anim["name"] not in LONGARM_OFFHAND_LOCK_CLIPS:
            continue
        ch_by_node = {
            ch["target"]["node"]: anim["samplers"][ch["sampler"]]["output"]
            for ch in anim["channels"]
            if ch["target"]["path"] == "rotation"
        }
        if not ({i_hr, i_up, i_fo, i_hl} <= set(ch_by_node)):
            continue
        track_data = {nid: read_acc(acc_i) for nid, acc_i in ch_by_node.items()}
        n_frames = len(track_data[i_hr])
        max_clamp_mm = 0.0
        last_palm_loc = np.zeros(3)

        for fi in range(n_frames):
            def get_rot(nid: int) -> np.ndarray:
                if nid in track_data:
                    return _q_norm(track_data[nid][min(fi, len(track_data[nid]) - 1)])
                return _q_norm(nodes[nid].get("rotation", [0, 0, 0, 1]))

            def get_world(nid: int) -> np.ndarray:
                chain = []
                cur: int | None = nid
                while cur is not None:
                    chain.append(cur)
                    cur = par.get(cur)
                M = np.eye(4)
                for c in reversed(chain):
                    M = M @ _trs_mat(nodes[c].get("translation", [0, 0, 0]), get_rot(c), nodes[c].get("scale", [1, 1, 1]))
                return M

            M_weap = get_world(i_hr) @ M_sock
            R_w = M_weap[:3, :3]
            b_right = R_w[:, 0] / float(np.linalg.norm(R_w[:, 0]))
            b_fwd = R_w[:, 1] / float(np.linalg.norm(R_w[:, 1]))
            b_up = R_w[:, 2] / float(np.linalg.norm(R_w[:, 2]))

            # Anatomically natural rifle forend cradle: inner palm presses UP & gently right into
            # the wood underside so the thumb hugs the left cheek and fingers curl up the right wall.
            t_N = 0.94 * b_up + 0.34 * b_right
            t_N /= float(np.linalg.norm(t_N))
            t_T = b_fwd - t_N * float(np.dot(b_fwd, t_N))
            t_T /= float(np.linalg.norm(t_T))
            t_F = np.cross(t_N, t_T)
            t_F /= float(np.linalg.norm(t_F))
            ang = math.radians(12.0)
            t_T2 = math.cos(ang) * t_T + math.sin(ang) * t_F
            t_F2 = -math.sin(ang) * t_T + math.cos(ang) * t_F
            R_hl_target_w = np.column_stack([t_N, t_T2, t_F2]) @ R_palm_in_hl.T
            q_hl_target_w = _mat_to_q(R_hl_target_w)

            p_palm_w = (M_weap @ np.append(forend_local, 1.0))[:3]
            T = p_palm_w - R_hl_target_w @ p_palm_in_hl

            # Optional clavicle_l protraction (up to 18 deg) if wrist target exceeds comfortable arm reach
            S = get_world(i_up)[:3, 3]
            max_r = L1 + L2 - 0.005
            if float(np.linalg.norm(T - S)) > max_r - 0.005 and i_cl in track_data:
                C = get_world(i_cl)[:3, 3]
                q_cl_par = _mat_to_q(get_world(par[i_cl])[:3, :3])
                q_cl_old = _mat_to_q(get_world(i_cl)[:3, :3])
                q_full = _q_from_two_vecs(S - C, T - C)
                # Clamp rotation angle to at most 18 deg so shoulder never pops awkwardly
                ang_cl = 2.0 * math.acos(min(1.0, abs(float(q_full[3]))))
                if ang_cl > 1e-4:
                    cap = min(ang_cl, math.radians(32.0))
                    ax = q_full[:3] / float(np.linalg.norm(q_full[:3]))
                    if q_full[3] < 0:
                        ax = -ax
                    q_step = np.array([ax[0] * math.sin(cap / 2), ax[1] * math.sin(cap / 2), ax[2] * math.sin(cap / 2), math.cos(cap / 2)])
                    track_data[i_cl][fi] = _q_norm(_q_mul(_q_inv(q_cl_par), _q_mul(q_step, q_cl_old)))
                    S = get_world(i_up)[:3, 3]

            E_cur = get_world(i_fo)[:3, 3]
            to_T = T - S
            raw_d = float(np.linalg.norm(to_T))
            min_r = abs(L1 - L2) + 0.01
            d = max(min_r, min(max_r, raw_d))
            dir_u = to_T / max(raw_d, 1e-6)
            max_clamp_mm = max(max_clamp_mm, max(0.0, raw_d - d) * 1000.0)

            # Tucked-low downward-inward elbow pole drops the forearm straight beneath the walnut stock
            # so the coat sleeve exits off the bottom edge instead of cutting diagonally across lower-left
            pole = np.array([-0.60, -1.0, -0.45])
            pole = pole - dir_u * float(np.dot(pole, dir_u))
            pole /= float(np.linalg.norm(pole))
            cos_a = max(-1.0, min(1.0, (L1 * L1 + d * d - L2 * L2) / (2.0 * L1 * d)))
            sin_a = math.sqrt(max(0.0, 1.0 - cos_a * cos_a))
            E_new = S + dir_u * (L1 * cos_a) + pole * (L1 * sin_a)

            q_up_par = _mat_to_q(get_world(par[i_up])[:3, :3])
            q_up_old = _mat_to_q(get_world(i_up)[:3, :3])
            track_data[i_up][fi] = _q_norm(_q_mul(_q_inv(q_up_par), _q_mul(_q_from_two_vecs(E_cur - S, E_new - S), q_up_old)))

            M_fo_cur = get_world(i_fo)
            M_hl_cur = get_world(i_hl)
            E_aft = M_fo_cur[:3, 3]
            H_aft = M_hl_cur[:3, 3]
            q_fo_old = _mat_to_q(M_fo_cur[:3, :3])
            q_fo_par = _mat_to_q(get_world(par[i_fo])[:3, :3])
            q_fo_local = _q_norm(_q_mul(_q_inv(q_fo_par), _q_mul(_q_from_two_vecs(H_aft - E_aft, T - E_aft), q_fo_old)))
            track_data[i_fo][fi] = q_fo_local

            q_hl_par = _mat_to_q(get_world(par[i_hl])[:3, :3])
            q_hl_local = _q_norm(_q_mul(_q_inv(q_hl_par), q_hl_target_w))
            tw_q = _q_norm(np.array([0.0, q_hl_local[1], 0.0, q_hl_local[3]]))
            tw_ang = 2.0 * math.atan2(float(tw_q[1]), float(tw_q[3]))
            if tw_ang > math.pi:
                tw_ang -= 2.0 * math.pi
            if tw_ang < -math.pi:
                tw_ang += 2.0 * math.pi
            q_fore_tw = np.array([0.0, math.sin(0.55 * tw_ang / 2.0), 0.0, math.cos(0.55 * tw_ang / 2.0)])
            track_data[i_fo][fi] = _q_norm(_q_mul(q_fo_local, q_fore_tw))
            q_hl_par2 = _mat_to_q(get_world(par[i_hl])[:3, :3])
            track_data[i_hl][fi] = _q_norm(_q_mul(_q_inv(q_hl_par2), q_hl_target_w))
            if i_tw1 is not None and i_tw1 in track_data:
                track_data[i_tw1][fi] = np.array([0.0, math.sin(0.15 * tw_ang / 2.0), 0.0, math.cos(0.15 * tw_ang / 2.0)])
            if i_tw2 is not None and i_tw2 in track_data:
                track_data[i_tw2][fi] = np.array([0.0, math.sin(0.35 * tw_ang / 2.0), 0.0, math.cos(0.35 * tw_ang / 2.0)])

            if fi == 0:
                p_palm_fin = (get_world(i_hl) @ np.append(p_palm_in_hl, 1.0))[:3]
                last_palm_loc = (np.linalg.inv(M_weap) @ np.append(p_palm_fin, 1.0))[:3]

        for nid in (i_cl, i_up, i_fo, i_hl, i_tw1, i_tw2):
            if nid is not None and nid in ch_by_node:
                write_acc(ch_by_node[nid], track_data[nid])
        stats[anim["name"]] = {
            "clampErrMm": round(max_clamp_mm, 2),
            "palmLocal": [round(float(v), 4) for v in last_palm_loc],
        }

    write_glb(glb_path, g, bd)
    return stats


def bake_group(studio: str, group: tuple[str, str | None, list[str]], out_glb: Path, ref_rig: Path | None = None) -> Path:
    gname, arch, files = group
    clip_paths = [str((CLIPS_DIR / fn).resolve()) for fn in files]
    cmd = [
        studio, "motion", "bake",
        "--clips", ",".join(clip_paths),
        "--skeleton-only", "--rig", "mpfb-57-fps",
        "--fps-context", str(FPS_CTX),
        "--out", str(out_glb), "--json",
    ]
    if ref_rig is not None and ref_rig.is_file():
        cmd.extend(["--reference-rig", str(ref_rig)])
    if arch:
        cmd.extend([
            "--prop", str(HELD_DIR / f"{arch}.glb"),
            "--weapon-rig", str(RIGS_DIR / f"{arch}.weapon-rig.json"),
        ])
    else:
        cmd.extend(["--prop", "none"])
    res = subprocess.run(cmd, capture_output=True, text=True)
    if res.returncode != 0:
        raise RuntimeError(f"bake group '{gname}' failed: {(res.stderr or res.stdout)[:500]}")
    return out_glb


def main() -> None:
    ap = argparse.ArgumentParser(description=__doc__)
    ap.add_argument("--recipe", default=str(REPO_ROOT / "authoring/assets/held/parahuman-traveler.json"))
    ap.add_argument("--bundle", default=str(DEFAULT_BUNDLE))
    ap.add_argument("--overlay", default=str(DEFAULT_OVERLAY))
    ap.add_argument("--out", default=str(REPO_ROOT / "content/game/held/parahuman-traveler.glb"))
    ap.add_argument("--lod", default="medium", choices=["low", "medium"])
    ap.add_argument("--eye-clearance", type=float, default=0.24)
    ap.add_argument("--groups", help="comma-separated clip groups to rebake into the existing --out GLB")
    ap.add_argument("--keep", default="rifle", help="comma-separated clip groups a full export copies from --keep-from ('none' rebakes all)")
    ap.add_argument("--keep-from", help="GLB to copy the kept clips from (default: the existing --out GLB)")
    args = ap.parse_args()

    studio = find_studio()
    if args.groups:
        names = [n.strip() for n in args.groups.split(",") if n.strip()]
        swappable = {g[0]: g for g in CLIP_GROUPS if g[0] not in ("pistol", "rifle")}
        unknown = [n for n in names if n not in swappable]
        if unknown:
            ap.error(f"--groups: {', '.join(unknown)} not one of {', '.join(swappable)}")
        out_path = Path(args.out).resolve()
        with tempfile.TemporaryDirectory() as td:
            packs = [Path(td) / f"pack-{n}.glb" for n in names]
            with concurrent.futures.ThreadPoolExecutor(max_workers=4) as ex:
                list(ex.map(lambda n, p: bake_group(studio, swappable[n], p, out_path), names, packs))
            clips = replace_clips(out_path, packs)
        print(json.dumps({"out": str(out_path), "bytes": out_path.stat().st_size, "replaced": clips}, indent=2))
        return

    parahuman = find_parahuman()
    recipe_path = Path(args.recipe).resolve()
    bundle_dir = Path(args.bundle).resolve()
    overlay_dir = Path(args.overlay).resolve() if args.overlay else None
    out_path = Path(args.out).resolve()
    by_name = {g[0]: g for g in CLIP_GROUPS}
    keep = [n.strip() for n in args.keep.split(",") if n.strip() and n.strip() != "none"]
    if unknown := [n for n in keep if n not in by_name]:
        ap.error(f"--keep: {', '.join(unknown)} not one of {', '.join(by_name)}")
    keep_from = Path(args.keep_from).resolve() if args.keep_from else out_path

    with tempfile.TemporaryDirectory() as td:
        td_path = Path(td)
        kept_pack = None
        if keep:
            if not keep_from.is_file():
                ap.error(f"--keep needs an existing GLB to copy from; {keep_from} is missing")
            wanted = {json.loads((CLIPS_DIR / f).read_text())["name"] for n in keep for f in by_name[n][2]}
            kept_pack = td_path / "kept.glb"
            kept_g, kept_bin = read_glb(keep_from)
            kept_g["animations"] = [a for a in kept_g["animations"] if a["name"] in wanted]
            if lost := wanted - {a["name"] for a in kept_g["animations"]}:
                ap.error(f"--keep: {keep_from.name} has no clips named {', '.join(sorted(lost))}")
            write_glb(kept_pack, kept_g, kept_bin)
        group_packs: list[Path] = [td_path / f"pack-{g[0]}.glb" for g in CLIP_GROUPS]

        ref_rig = out_path if out_path.is_file() else None
        with concurrent.futures.ThreadPoolExecutor(max_workers=4) as ex:
            futs = [ex.submit(bake_group, studio, g, p, ref_rig) for g, p in zip(CLIP_GROUPS, group_packs)]
            for fut in futs:
                fut.result()

        merged_pack = td_path / "pack-57.glb"
        graft_clip_packs(group_packs[0], group_packs, merged_pack)

        raw_glb = td_path / "body-57.glb"
        export_cmd = [
            parahuman, "export", str(bundle_dir), str(recipe_path), str(raw_glb),
            "--lod", args.lod,
            "--headless",
            "--profile", "first-person",
            "--eye-clearance", str(args.eye_clearance),
            "--clip-pack", str(merged_pack),
        ]
        if overlay_dir is not None and overlay_dir.is_dir():
            export_cmd.extend(["--overlay", str(overlay_dir)])

        res = subprocess.run(export_cmd, check=True, capture_output=True, text=True)
        meta = json.loads(res.stdout)
        clips = graft_clip_packs(raw_glb, group_packs, out_path)
        offhand_stats = post_solve_exported_glb(out_path, RIGS_DIR / "flintlock_musket.weapon-rig.json")
        if kept_pack is not None:
            replace_clips(out_path, [kept_pack])

    eye = meta["firstPersonAnchors"]["eye_rest"]
    sh_r = meta["firstPersonAnchors"]["shoulder_r_rest"]
    shoulder_cam = [round(-(sh_r[0] - eye[0]), 4), round(sh_r[1] - eye[1], 4), round(-(sh_r[2] - eye[2]), 4)]
    print(json.dumps({
        "out": str(out_path),
        "bytes": out_path.stat().st_size,
        "joints": meta["joints"],
        "tris": meta["tris"],
        "clips": clips,
        "keptGroups": keep,
        "offHandSolve": offhand_stats,
        "eyeAnchorRest": eye,
        "shoulderFromEyeCam": shoulder_cam,
        "materials": meta["materials"],
    }, indent=2))


if __name__ == "__main__":
    main()
