#!/usr/bin/env python3
"""Export headless, textured 57-joint Wandering Years Parahuman FP arms GLB via rusty-parahuman + studio motion.

Pipeline:
  1. Bakes each archetype group of `motion-spec/1` clips onto the canonical 57-joint FPS skeleton
     (`studio motion bake --skeleton-only --rig mpfb-57-fps --fps-context ... --weapon-rig ...`)
     so all 6-DOF `weaponIk`, `leadWith: "cuttingEdge"`, and `lockOffHand: true` poses are solved
     against each archetype's exact `asset-studio.weapon-rig/1` sidecar and merged into one pack.
  2. `rusty-parahuman`'s `parahuman export --profile first-person --headless --eye-clearance`
     assembles the Wandering Years character (base + overlay) and fits rest rotations to the clip pack.
  3. Finish the Traveler's waxed coat sleeves and graft the rotation channels into the GLB
     for Engine `FirstPersonArms` playback. Use `--sleeves-only` to refresh the existing GLB
     with NumPy and Pillow, preserving all other mesh and animation data.

Each group's archetype gives the plain clips (`FPS_Pistol_Idle`). Every other weapon of the family has its own
copy, `FPS_Pistol_Idle@<weapon>`, with that weapon's grip and fingers at its first-person size; the game plays it
when the arms have one. Pistols (for their sights) and heavy tools (for the support hand) are solved weapon by
weapon; the rest follow the archetype's motion. Sharing one weapon's clip leaves the others' fingers open and
their support hand off the shaft, so a new weapon belongs in `held_families.py`. `check_held_fit.py` tests every one.

The Engine turns a hand back where a clip bends its wrist past the `wrist` range of `parahuman-traveler.rig.json`,
which moves the weapon off its solved place. That range is set to what these clips use.

`--groups sword,pistol` instead rebakes only the named clip groups and swaps them into the existing
`--out` GLB. The body and every other clip keep their exact data, so tuning melee cannot move the
firearm poses. `rifle` needs the off-hand post-solve and is only rebuilt by a full export; `stocked` rebuilds
the long guns' shots on their hold and refits the stocked revolver's copies of the rifle clips.

Use --import-fits DIR to install the output of studio motion retarget --first-person with the Traveler
as both source and --reference-rig, --source-forward +Z and identical source and target eyes. Put each
<weapon>.glb and <weapon>.weapon-rig.json pair in DIR. Include the family's idle, attack, equip (if used),
sights and reload clips, selecting the weapon-specific originals when available. For the percussion rifle
add --support-release FPS_Rifle_Reload,0.35,1.75. Run check_held_fit.py on the result.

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

from held_families import FAMILIES, LONG_GUNS, STOCKED, STOCKED_CLIPS
from wrist_range import turned_back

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

MELEE_GROUPS = ("sword", "knife", "hatchet", "heavy_tool", "spear")
MELEE_EQUIP = "FPS_Melee_Equip"  # Baked on the sabre; every other melee weapon has its own copy.
# Families whose weapons each get their own solve, for their support hand or their sights. In the others a weapon
# follows the family's motion with its own grip and fingers: solved alone, a strike can settle on another bend of the
# arm and fold the forearm over the weapon.
SOLVED_EACH = ("heavy_tool", "pistol")

# Aiming poses whose hand is placed per weapon, so each one's own sights sit just under the crosshair.
# Each names the clip whose carry the game adds to it (`clipOffsets` in the FPS context).
SIGHTED_POSES = {"fps_pistol_ads.pose.json": "FPS_Pistol_Ads"}
SIGHT_DROP_M = 0.004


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


def graft_clip_packs(model_glb: Path, pack_glbs: list[Path], out_glb: Path, recipe: Path | None = None) -> list[str]:
    g, bin_data = read_glb(model_glb)
    if recipe is not None:
        from traveler_sleeves import finish_coat
        finish_coat(g, bin_data, json.loads(recipe.read_text()))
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
    """Swap clips in `glb_path` for the same-named clips in `pack_glbs`, keeping clip order and all other data.

    A weapon's own copy (`clip@weapon`) that is not there yet is added after the rest."""
    src_g, src_bin = read_glb(glb_path)
    dst_by_name = {nd.get("name"): i for i, nd in enumerate(src_g["nodes"]) if nd.get("name")}
    fresh: dict[str, tuple[dict, dict, bytearray]] = {}
    for pack in pack_glbs:
        pack_g, pack_bin = read_glb(pack)
        for anim in pack_g.get("animations", []):
            fresh[anim["name"]] = (anim, pack_g, pack_bin)
    have = {a["name"] for a in src_g["animations"]}
    missing = {n for n in fresh if n not in have and "@" not in n}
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
    added = [{"name": n} for n in fresh if n not in have and "@" in n]
    for old in [*src_g["animations"], *added]:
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


def freeze_static_poses(glb_path: Path) -> None:
    """Holds the still firearm poses at their first frame, so the solver's warm-start differences never jitter."""
    g, bd = read_glb(glb_path)
    for anim in g["animations"]:
        if anim["name"].partition("@")[0] not in STATIC_POSE_CLIPS:
            continue
        for ch in anim["channels"]:
            acc = g["accessors"][anim["samplers"][ch["sampler"]]["output"]]
            start = g["bufferViews"][acc["bufferView"]].get("byteOffset", 0) + acc.get("byteOffset", 0)
            if ch["target"]["path"] == "rotation":
                bd[start : start + 16 * acc["count"]] = bytes(bd[start : start + 16]) * acc["count"]
    write_glb(glb_path, g, bd)


def post_solve_exported_glb(glb_path: Path, rifle_rig_path: Path, suffix: str = "") -> dict[str, dict]:
    """Run exact 2-bone analytical left-arm IK in the final exported Traveler skeleton space so the inner
    left palm cradles the wooden forend underside with 0mm air gap and a tucked-low elbow.
    With `suffix`, only the off hand of the clips so named is solved."""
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

    # Exact target-skeleton analytical 2-bone off-hand IK for longarms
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
    M_sock = _trs_mat(wr["socket"]["position"], wr["socket"]["quaternion"], [wr["socket"].get("scale", 1.0)] * 3)
    off_part = wr.get("parts", {}).get("offHand", {})
    # Seat inner palm hollow flush under the forend centerline: offsetting +36mm rightward (+X)
    # and +10mm upward (+Z) pulls the wooden stock firmly into the thumb-index palm cradle with
    # zero air gap instead of grazing the wood from the left edge.
    forend_base = off_part.get("surfacePoint") or wr.get("offHandGrip", {}).get("surfacePoint") or (0.0, 0.36, 0.018)
    forend_local = (float(forend_base[0]) + 0.036, float(forend_base[1]), float(forend_base[2]) + 0.010)

    stats: dict[str, dict] = {}
    for anim in g.get("animations", []):
        if anim["name"].removesuffix(suffix) not in LONGARM_OFFHAND_LOCK_CLIPS or not anim["name"].endswith(suffix):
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


def load_rig(weapon: str) -> dict:
    return json.loads((RIGS_DIR / f"{weapon}.weapon-rig.json").read_text())


def place_sights(pose: dict, weapon: str, clip: str) -> None:
    """Moves a level aiming pose's grip so the weapon's own sight line runs just under the crosshair.

    A pose is solved from the eye; the game then carries the arms by the clip's offset, which is taken off here."""
    rig = load_rig(weapon)
    size = rig["socket"].get("scale", 1.0)
    sights, grip = rig["parts"]["sights"], rig["parts"]["primaryGrip"]["point"]
    side, ahead, up = (size * (sights["rear"][i] - grip[i]) for i in range(3))
    # The sight line is level, not the bore: the gun tips by the angle between them.
    tip = -math.atan2(sights["front"][2] - sights["rear"][2], sights["front"][1] - sights["rear"][1])
    up = ahead * math.sin(tip) + up * math.cos(tip)
    offsets = json.loads(FPS_CTX.read_text())["clipOffsets"]
    carry = offsets[max((k for k in offsets if clip.startswith(k)), key=len)]
    hold = pose["weaponIk"]["R"]
    if hold["aim"] != [0, 0] or hold.get("rollDeg"):
        raise RuntimeError(f"{pose['name']}: a sighted pose aims straight ahead (aim [0, 0], rollDeg 0)")
    hold["aim"] = [0, round(math.degrees(tip), 3)]
    hold["pos"] = grip_direction(-side - carry[0], -up - SIGHT_DROP_M - carry[1], hold["pos"][2])


def grip_direction(right: float, up: float, distance: float) -> list[float]:
    """`weaponIk.pos` ([right deg, up deg, metres]) for a grip this far right of and above the view's centre."""
    pitch = math.asin(up / distance)
    return [round(math.degrees(math.asin(right / (distance * math.cos(pitch)))), 3), round(math.degrees(pitch), 3), distance]


def bake(studio: str, weapon: str | None, files: list[str], out_glb: Path, ref_rig: Path | None = None) -> Path:
    """Bakes clip specs held on one weapon (none: empty hands)."""
    specs = out_glb.with_suffix(".specs")
    shutil.copytree(CLIPS_DIR, specs, dirs_exist_ok=True)
    if weapon and "sights" in load_rig(weapon)["parts"]:
        for name, clip in SIGHTED_POSES.items():
            pose = json.loads((specs / name).read_text())
            place_sights(pose, weapon, clip)
            (specs / name).write_text(json.dumps(pose))
    cmd = [
        studio, "motion", "bake",
        "--clips", ",".join(str(specs / fn) for fn in files),
        "--skeleton-only", "--rig", "mpfb-57-fps",
        "--fps-context", str(FPS_CTX),
        "--out", str(out_glb), "--json",
    ]
    if ref_rig is not None and ref_rig.is_file():
        cmd.extend(["--reference-rig", str(ref_rig)])
    if weapon:
        cmd.extend([
            "--prop", str(HELD_DIR / f"{weapon}.glb"),
            "--weapon-rig", str(RIGS_DIR / f"{weapon}.weapon-rig.json"),
        ])
    else:
        cmd.extend(["--prop", "none"])
    res = subprocess.run(cmd, capture_output=True, text=True)
    if res.returncode != 0:
        raise RuntimeError(f"bake on '{weapon}' failed: {(res.stderr or res.stdout)[:500]}")
    return out_glb


def bake_groups(studio: str, names: list[str], out_dir: Path, ref_rig: Path | None) -> tuple[list[Path], list[Path]]:
    """Bakes the named groups: the packs of plain clips, in order, and the packs of the copies solved per weapon."""
    by_name = {g[0]: g for g in CLIP_GROUPS}
    plain = [(by_name[n][1], by_name[n][2], out_dir / f"pack-{n}.glb", False) for n in names]
    own = [(weapon, by_name[n][2], out_dir / f"own-{weapon}.glb", True)
           for n in names if n in SOLVED_EACH for weapon in FAMILIES[n][1:]]

    def run(job: tuple[str | None, list[str], Path, bool]) -> None:
        weapon, files, pack, is_own = job
        bake(studio, weapon, files, pack, ref_rig)
        if is_own:
            g, bd = read_glb(pack)
            for anim in g["animations"]:
                anim["name"] += f"@{weapon}"
            write_glb(pack, g, bd)

    with concurrent.futures.ThreadPoolExecutor(max_workers=4) as ex:
        list(ex.map(run, [*plain, *own]))
    return [j[2] for j in plain], [j[2] for j in own]


class ClipPoser:
    """One clip of a GLB, frame by frame: where its joints are, and turns that move them."""

    def __init__(self, g: dict, bd: bytearray, anim: dict) -> None:
        self.nodes = g["nodes"]
        self.parent = {c: i for i, n in enumerate(self.nodes) for c in n.get("children", [])}
        self.joint = {n.get("name"): i for i, n in enumerate(self.nodes) if n.get("name")}
        self.tracks: dict[int, np.ndarray] = {}
        for ch in anim["channels"]:
            acc = g["accessors"][anim["samplers"][ch["sampler"]]["output"]]
            start = g["bufferViews"][acc["bufferView"]].get("byteOffset", 0) + acc.get("byteOffset", 0)
            self.tracks[ch["target"]["node"]] = np.frombuffer(bd, np.float32, acc["count"] * 4, start).reshape(-1, 4).astype(float)
        self.frames = max(len(t) for t in self.tracks.values())

    def world(self, i: int, f: int) -> np.ndarray:
        n = self.nodes[i]
        q = self.tracks[i][min(f, len(self.tracks[i]) - 1)] if i in self.tracks else np.array(n.get("rotation", [0, 0, 0, 1]))
        m = _trs_mat(n.get("translation", [0, 0, 0]), q, n.get("scale", [1, 1, 1]))
        return self.world(self.parent[i], f) @ m if i in self.parent else m

    def at(self, i: int, f: int) -> np.ndarray:
        return self.world(i, f)[:3, 3]

    def turn_to(self, i: int, f: int, turn: np.ndarray) -> None:
        self.tracks[i][f] = _mat_to_q(self.world(self.parent[i], f)[:3, :3].T @ turn)

    def swing(self, i: int, f: int, was: np.ndarray, now: np.ndarray) -> None:
        self.turn_to(i, f, _q_to_mat(_q_from_two_vecs(was, now)) @ self.world(i, f)[:3, :3])

    def reach(self, side: str, f: int, wrist: np.ndarray, hand_turn: np.ndarray) -> None:
        """Puts a hand at `wrist`, turned to `hand_turn`, its elbow bending the way it did."""
        up, fo, hand = (self.joint[f"{n}_{side}"] for n in ("upperarm", "lowerarm", "hand"))
        shoulder, elbow, was = self.at(up, f), self.at(fo, f), self.at(hand, f)
        l1, l2 = float(np.linalg.norm(elbow - shoulder)), float(np.linalg.norm(was - elbow))
        along = wrist - shoulder
        d = min(float(np.linalg.norm(along)), (l1 + l2) * 0.999)
        along /= np.linalg.norm(along)
        bend = (elbow - shoulder) - along * float((elbow - shoulder) @ along)
        bend /= np.linalg.norm(bend)
        cos = (l1 * l1 + d * d - l2 * l2) / (2 * l1 * d)
        self.swing(up, f, elbow - shoulder, l1 * (along * cos + bend * math.sqrt(1 - cos * cos)))
        elbow = self.at(fo, f)
        self.swing(fo, f, self.at(hand, f) - elbow, wrist - elbow)
        self.turn_to(hand, f, hand_turn)

    def swivel_elbow(self, side: str, f: int, toward: np.ndarray) -> None:
        """Turns the elbow about the line from shoulder to hand until it points `toward`; the hand stays put."""
        up, fo, hand = (self.joint[f"{n}_{side}"] for n in ("upperarm", "lowerarm", "hand"))
        shoulder, elbow, wrist = self.at(up, f), self.at(fo, f), self.at(hand, f)
        hand_turn = self.world(hand, f)[:3, :3]
        axis = (wrist - shoulder) / np.linalg.norm(wrist - shoulder)
        out = (elbow - shoulder) - axis * float((elbow - shoulder) @ axis)
        goal = toward - axis * float(toward @ axis)
        angle = math.atan2(float(np.cross(out, goal) @ axis), float(out @ goal))
        turn = _q_to_mat(np.array([*(axis * math.sin(angle / 2)), math.cos(angle / 2)]))
        self.swing(up, f, elbow - shoulder, turn @ (elbow - shoulder))
        elbow = self.at(fo, f)
        self.swing(fo, f, self.at(hand, f) - elbow, wrist - elbow)
        self.turn_to(hand, f, hand_turn)


# Where an aiming elbow may point, lowest first: down with less or more to the right (the arms face +Z).
AIMING_ELBOWS = [np.array([-out, -1.0, 0.0]) for out in (0.0, 0.1, 0.2, 0.3, 0.4, 0.5, 0.6, 0.7, 0.85, 1.0, 1.2, 1.5, 2.0, 3.0)]


def drop_aiming_elbow(glb_path: Path) -> None:
    """Sends the forearm of an aimed pistol down out of the frame.

    A real one-handed aim runs the forearm along the line of sight, where it hides the hand and half the view. The
    elbow swings below the gun instead, as low as the wrist's range lets each pistol; the hand and the gun do not move."""
    g, bd = read_glb(glb_path)
    aimed = [a for a in g["animations"] if a["name"].startswith("FPS_Pistol_Ads")]
    for weapon in sorted({a["name"].partition("@")[2] for a in aimed}):
        for toward in AIMING_ELBOWS:
            posers = [(a, ClipPoser(g, bd, a)) for a in aimed if a["name"].partition("@")[2] == weapon]
            past = 0.0
            for _, poser in posers:
                joints = [poser.joint[f"{j}_r"] for j in ("upperarm", "lowerarm", "hand", "index_01", "middle_01", "pinky_01")]
                for f in range(poser.frames):
                    poser.swivel_elbow("r", f, toward)
                    past = max(past, turned_back(*(poser.at(j, f) for j in joints)))
            if past < 0.5:
                break
        else:
            raise RuntimeError(f"{weapon or FAMILIES['pistol'][0]}: no aiming elbow keeps the wrist in range")
        for anim, poser in posers:
            write_tracks(g, bd, anim, poser)
    write_glb(glb_path, g, bd)


def slide_support_hand(glb_path: Path) -> None:
    """Keeps the support hand of the heavy tools on the shaft through the strike.

    The shaft's lower grip passes out of the left arm's reach there, so the hand slides up the shaft just as far as it
    must and back, as it does in a real swing. It holds the shaft as it does in the ready pose, rolling round it to
    keep the wrist easy."""
    g, bd = read_glb(glb_path)
    clips = {a["name"]: a for a in g["animations"]}
    for weapon in FAMILIES["heavy_tool"]:
        rig = load_rig(weapon)
        size = rig["socket"]["scale"]
        socket = _trs_mat(rig["socket"]["position"], rig["socket"]["quaternion"])
        lower = np.array(rig["offHandGrip"]["center"]) * size
        axis = np.array(rig["offHandGrip"]["axis"], dtype=float)
        room = float((np.array(rig["parts"]["primaryGrip"]["point"]) * size - lower) @ axis) - 0.10  # Short of the other hand.
        own = f"@{weapon}" if weapon != FAMILIES["heavy_tool"][0] else ""
        ready = ClipPoser(g, bd, clips[f"FPS_Pickaxe_Idle{own}"])
        up, fo, hand, main_hand = (ready.joint[n] for n in ("upperarm_l", "lowerarm_l", "hand_l", "hand_r"))
        held = np.linalg.inv(ready.world(main_hand, 0) @ socket) @ ready.world(hand, 0)
        knuckles = [ready.nodes[ready.joint[f"{k}_01_l"]]["translation"] for k in ("index", "middle", "pinky")]
        arm = sum(float(np.linalg.norm(ready.at(b, 0) - ready.at(a, 0))) for a, b in ((up, fo), (fo, hand)))

        anim = clips[f"FPS_Pickaxe_Swing{own}"]
        poser = ClipPoser(g, bd, anim)
        rolls = [math.radians(r) for r in range(-90, 91, 5)]

        def hold(f: int, slide: float, roll: float) -> np.ndarray:
            turn = _trs_mat(axis * slide, [*(axis * math.sin(roll / 2)), math.cos(roll / 2)])
            about = _trs_mat(lower, [0, 0, 0, 1]) @ turn @ _trs_mat(-lower, [0, 0, 0, 1])
            return poser.world(main_hand, f) @ socket @ about @ held

        def smooth(v: np.ndarray, spread: float = 2.0) -> np.ndarray:
            k = np.exp(-0.5 * (np.arange(-6, 7) / spread) ** 2)
            return np.convolve(np.pad(v, 6, mode="edge"), k / k.sum(), mode="valid")

        # How far up the shaft the hand must be on each frame, eased in and out of the frames that need it most.
        slides = np.zeros(poser.frames)
        for f in range(poser.frames):
            shoulder = poser.at(up, f)
            for slide in np.linspace(0, room, 25):
                slides[f] = slide
                if np.linalg.norm(hold(f, slide, 0)[:3, 3] - shoulder) < 0.94 * arm:
                    break
        slides = smooth(np.array([slides[max(0, f - 3):f + 4].max() for f in range(poser.frames)]))
        turns = np.zeros(poser.frames)
        for f in range(poser.frames):
            shoulder, elbow = poser.at(up, f), poser.at(fo, f)

            def strain(roll: float) -> float:
                m = hold(f, float(slides[f]), roll)
                fingers = m[:3, :3] @ np.array(knuckles[1])
                fore = m[:3, 3] - (shoulder + elbow) / 2
                bent = math.acos(max(-1.0, min(1.0, float(fingers @ fore / np.linalg.norm(fingers) / np.linalg.norm(fore)))))
                far = max(0.0, float(np.linalg.norm(m[:3, 3] - shoulder)) - 0.97 * arm)
                past = turned_back(shoulder, elbow, m[:3, 3], *((m @ np.append(k, 1.0))[:3] for k in knuckles), left=True)
                return bent + 0.6 * abs(roll) + 0.2 * past + 200 * far + (0.8 * abs(roll - turns[f - 1]) if f else 0)

            turns[f] = min(rolls, key=strain)
        turns = smooth(turns)
        ease = np.minimum(1, np.minimum(np.arange(poser.frames), np.arange(poser.frames)[::-1]) / 5)
        for f in range(poser.frames):
            m = hold(f, float(slides[f] * ease[f]), float(turns[f] * ease[f]))
            poser.reach("l", f, m[:3, 3], m[:3, :3])
        write_tracks(g, bd, anim, poser)
    write_glb(glb_path, g, bd)


LONG_GUN_SHOTS = ("fps_rifle_fire", "fps_heavy_longarm_fire", "fps_rifle_ads_fire", "fps_heavy_longarm_ads_fire")


def steady_long_gun_shots(glb_path: Path) -> None:
    """Rebuilds the long guns' shots on their hold: the gun and both hands kick together as the spec's keys say.

    The kept rifle clips start on the hold, but their solve then settles up to 100 mm and 23 degrees off it, so a shot
    threw the gun across the view. The body and the elbows stay the hold's; the fingers keep the clip's motion."""
    g, bd = read_glb(glb_path)
    clips = {a["name"]: a for a in g["animations"]}
    for file in LONG_GUN_SHOTS:
        spec = json.loads((CLIPS_DIR / f"{file}.motion.json").read_text())
        keys = next(layer for layer in spec["layers"] if layer.get("weaponIk") == "R")["keys"]
        depth = json.loads((CLIPS_DIR / spec["anchor"]).read_text())["weaponIk"]["R"]["pos"][2]
        anim = clips[spec["name"]]
        poser = ClipPoser(g, bd, anim)
        times = g["accessors"][anim["samplers"][0]["input"]]
        start = g["bufferViews"][times["bufferView"]].get("byteOffset", 0) + times.get("byteOffset", 0)
        times = np.frombuffer(bd, np.float32, times["count"], start).astype(float)
        fingers = {i for name, i in poser.joint.items() if name.startswith(("index", "middle", "ring", "pinky", "thumb"))}
        for i, track in poser.tracks.items():
            if i not in fingers:
                track[:] = track[0]
        hands = {s: poser.world(poser.joint[f"hand_{s}"], 0) for s in "rl"}
        grip = hands["r"][:3, 3].copy()

        def kick(t: float) -> np.ndarray:
            """Right and up in degrees, ahead in metres, then yaw, pitch and roll in degrees."""
            k = max(i for i in range(len(keys) - 1) if keys[i]["t"] <= t + 1e-6)
            a, b = ([*key["pos"], *key["aim"], key["rollDeg"]] for key in keys[k:k + 2])
            u = min(1.0, (t - keys[k]["t"]) / (keys[k + 1]["t"] - keys[k]["t"]))
            u = 1 - (1 - u) ** 3 if k == 0 else u * u * (3 - 2 * u)  # The blast is sudden, the settling smooth.
            return np.array(a) + (np.array(b) - np.array(a)) * u

        for f in range(poser.frames):
            right, up, ahead, yaw, pitch, roll = kick(float(times[f]))
            # The arms face +Z with their right along -X.
            move = np.array([-math.radians(right) * depth, math.radians(up) * depth, ahead])
            turn = np.eye(3)
            for axis, degrees in (([0, 0, 1], roll), ([-1, 0, 0], pitch), ([0, -1, 0], yaw)):
                half = math.radians(degrees) / 2
                turn = _q_to_mat(np.array([*(np.array(axis) * math.sin(half)), math.cos(half)])) @ turn
            for side, hand in hands.items():
                poser.reach(side, f, grip + turn @ (hand[:3, 3] - grip) + move, turn @ hand[:3, :3])
        write_tracks(g, bd, anim, poser)
    write_glb(glb_path, g, bd)


# Where an aimed long gun's sights go, in metres above the view's centre line. The front sight is the aim: nothing else
# marks it once the crosshair is gone. The eye stays a little over the breech, so the barrel is seen from above.
LONG_GUN_SIGHTS_UP = {"rear": -0.026, "front": -0.002}
# The two centred-hammer revolvers' hammers stand far enough behind the sights that the camera's near plane slices them
# at standard musket depth, so both are held 35 mm further forward while preserving cheekward ADS draw-in from ready.
LONG_GUN_FORWARD_M = {"revolving_rifle": 0.035, "dragoon_revolver": 0.035}
LONG_GUN_AIMS = ("FPS_Rifle_Ads", "FPS_Rifle_Ads_Fire", "FPS_HeavyLongarm_Ads_Fire")


def sight_long_guns(glb_path: Path, out_pack: Path) -> Path:
    """Each long gun's own aimed clips, with the gun and both hands moved so its front sight is on the view's centre."""
    g, bd = read_glb(glb_path)
    clips = {a["name"]: a for a in g["animations"]}
    context = json.loads(FPS_CTX.read_text())
    right, up, ahead = context["clipOffsets"]["FPS_Rifle_Ads"]
    # A view point (right, up, ahead) in the arms' space, which faces +Z with its right along -X.
    centre = np.array(context["camera"]["eyeAnchorM"]) + np.array([right, -up, -ahead])
    fitted = []
    for weapon in [*LONG_GUNS, STOCKED]:
        rig = load_rig(weapon)
        # Weapons imported via --import-fits (e.g. percussion_rifle) already carry their own fitted grip and support solve.
        if rig.get("support"):
            continue
        # The stocked revolver already has copies of its own to start from.
        source = {c: clips.get(f"{c}@{weapon}" if weapon == STOCKED else c) for c in LONG_GUN_AIMS}
        aim = ClipPoser(g, bd, source["FPS_Rifle_Ads"])
        hand = aim.world(aim.joint["hand_r"], 0)
        socket = _q_to_mat(np.array(rig["socket"]["quaternion"])) * rig["socket"].get("scale", 1.0)
        rear, front = (hand[:3, :3] @ (np.array(rig["socket"]["position"]) + socket @ np.array(rig["parts"]["sights"][k]))
                       + hand[:3, 3] for k in ("rear", "front"))
        goal = {k: centre + [0, LONG_GUN_SIGHTS_UP[k], (p - centre)[2] + LONG_GUN_FORWARD_M.get(weapon, 0)] for k, p in (("rear", rear), ("front", front))}
        turn = _q_to_mat(_q_from_two_vecs(front - rear, goal["front"] - goal["rear"]))
        for name, anim in source.items():
            if anim is None:
                continue
            poser = ClipPoser(g, bd, anim)
            for f in range(poser.frames):
                for side, was in [(s, poser.world(poser.joint[f"hand_{s}"], f)) for s in "rl"]:
                    poser.reach(side, f, goal["front"] + turn @ (was[:3, 3] - front), turn @ was[:3, :3])
            own = {**anim, "name": f"{name}@{weapon}",
                   "samplers": [{**s, "output": append_accessor(g, bd, g, bd, s["output"])} for s in anim["samplers"]]}
            write_tracks(g, bd, own, poser)
            fitted.append(own)
    g["animations"] = fitted
    write_glb(out_pack, g, bd)
    return out_pack


def write_tracks(g: dict, bd: bytearray, anim: dict, poser: ClipPoser) -> None:
    for ch in anim["channels"]:
        acc = g["accessors"][anim["samplers"][ch["sampler"]]["output"]]
        start = g["bufferViews"][acc["bufferView"]].get("byteOffset", 0) + acc.get("byteOffset", 0)
        raw = poser.tracks[ch["target"]["node"]].astype(np.float32).tobytes()
        bd[start:start + len(raw)] = raw


def refit_clip(g: dict, bd: bytearray, anim: dict, was: dict, now: dict, name: str) -> dict:
    """A copy of a clip in which the weapon `now` moves as `was` did.

    Frame by frame it points where `was` pointed, with its grip (and a gun's sights) where that weapon's were; the
    right arm reaches the grip there and the fingers take this weapon's own solve."""

    def held(rig: dict) -> tuple[np.ndarray, np.ndarray]:
        """The weapon's turn in the hand, and where its grip lies in the hand (on a gun, the sights over the grip)."""
        turn = _q_to_mat(np.array(rig["socket"]["quaternion"]))
        point, sights = np.array(rig["parts"]["primaryGrip"]["point"], dtype=float), rig["parts"].get("sights")
        if sights:
            point = np.array(sights["rear"], dtype=float)
        return turn, np.array(rig["socket"]["position"]) + turn @ (point * rig["socket"].get("scale", 1.0))

    (turn_was, point_was), (turn_now, point_now) = held(was), held(now)
    poser = ClipPoser(g, bd, anim)
    for f in range(poser.frames):
        old = poser.world(poser.joint["hand_r"], f)
        hand_turn = old[:3, :3] @ turn_was @ turn_now.T
        poser.reach("r", f, old[:3, 3] + old[:3, :3] @ point_was - hand_turn @ point_now, hand_turn)
    added = []
    for finger, q in now["fingerQuaternions"].items():
        if poser.joint[finger] not in poser.tracks:
            added.append(poser.joint[finger])
            rest = poser.nodes[poser.joint[finger]].get("rotation", [0, 0, 0, 1])
            poser.tracks[poser.joint[finger]] = np.tile(np.array(rest, dtype=float), (len(poser.tracks[poser.joint["hand_r"]]), 1))
        # Keeps what the clip does with the finger, such as squeezing a trigger, over this weapon's solve.
        i, base = poser.joint[finger], _q_mul(np.array(q), _q_inv(np.array(was["fingerQuaternions"][finger])))
        poser.tracks[i] = np.array([_q_mul(base, k) for k in poser.tracks[i]])

    # A finger the clip left at rest gets a track of its own, laid out like an existing one.
    hand = next(c for c in anim["channels"] if c["target"]["node"] == poser.joint["hand_r"])
    still = [{"sampler": len(anim["samplers"]) + k, "target": {"node": i, "path": "rotation"}} for k, i in enumerate(added)]
    samplers = [{**s, "output": append_accessor(g, bd, g, bd, s["output"])}
                for s in [*anim["samplers"], *(anim["samplers"][hand["sampler"]] for _ in still)]]
    own = {"name": name, "samplers": samplers, "channels": [*(dict(c) for c in anim["channels"]), *still]}
    write_tracks(g, bd, own, poser)
    return own


def refit(glb_path: Path, names: list[str], out_pack: Path) -> Path:
    """The weapons' own copies that follow another weapon's clips in `glb_path`, for the named groups, as a pack."""
    g, bd = read_glb(glb_path)
    clips = {a["name"]: a for a in g["animations"]}
    by_name = {c[0]: c for c in CLIP_GROUPS}
    jobs: list[tuple[str, str, str]] = []  # A clip, the weapon it was baked on and the one that follows it.
    for n in names:
        if n == "stocked":
            jobs += [(c, "flintlock_musket", STOCKED) for c in STOCKED_CLIPS]
        if n not in MELEE_GROUPS:
            continue
        first, *others = FAMILIES[n]
        sabre = FAMILIES["sword"][0]
        jobs += [(MELEE_EQUIP, sabre, w) for w in FAMILIES[n] if w != sabre]
        if n not in SOLVED_EACH:
            titles = [json.loads((CLIPS_DIR / f).read_text())["name"] for f in by_name[n][2]]
            jobs += [(c, first, w) for w in others for c in titles if c not in (MELEE_EQUIP, "FPS_Melee_Walk")]
    g["animations"] = [refit_clip(g, bd, clips[c], load_rig(was), load_rig(now), f"{c}@{now}") for c, was, now in jobs]
    write_glb(out_pack, g, bd)
    if "stocked" in names:
        post_solve_exported_glb(out_pack, RIGS_DIR / f"{STOCKED}.weapon-rig.json", f"@{STOCKED}")
    return out_pack


def reach_fitted_hand(poser: ClipPoser, frame: int, side: str, target: np.ndarray, weapon: str, clip: str) -> None:
    """Trade the Studio arms-only shoulder translation for clavicle and elbow turns on the Traveler."""
    clav, upper, lower, hand = (poser.joint[f"{bone}_{side}"] for bone in ("clavicle", "upperarm", "lowerarm", "hand"))
    wrist = target[:3, 3].copy()
    shoulder, pole = None, None
    # Model-space clavicle direction and elbow pole. A fixed pole keeps the elbow
    # on the same side throughout the shot, even when the arm is nearly straight.
    aiming = clip.startswith("FPS_Pistol_Ads")
    if weapon == "flintlock_pistol":
        if aiming:
            # Draw in along the line of sight to put the cuff below the aimed view.
            wrist[2] -= 0.125
            shoulder, pole = [-0.8208, 0.4009, -0.407], [-0.0982, -0.3421, 0.9345]
        else:
            shoulder, pole = [-0.524, -0.04, 0.851], [-0.273, 0.067, 0.96]
    elif weapon == "percussion_rifle":
        if side == "r":
            shoulder, pole = [-0.354, 0.545, -0.76], [-0.08, -0.317, -0.945]
        else:
            lift = math.sin(math.pi * frame / max(1, poser.frames - 1)) ** 2 if "Reload" in clip else 0
            shoulder = [0.9264 - 0.0592 * lift, 0.004 + 0.2952 * lift, 0.3766 + 0.0215 * lift]
            pole = [-0.0216 + 0.0358 * lift, -0.9973 + 0.0017 * lift, -0.0699 + 0.1621 * lift]

    root = poser.at(clav, frame)
    if shoulder is not None:
        poser.swing(clav, frame, poser.at(upper, frame) - root, np.array(shoulder))
    arm, elbow = poser.at(upper, frame), poser.at(lower, frame)
    span = np.linalg.norm(elbow - arm) + np.linalg.norm(poser.at(hand, frame) - elbow)
    reach = span * (0.986 if side == "l" else 1.0 if aiming and weapon == "flintlock_pistol" else 0.97)
    if np.linalg.norm(wrist - arm) > reach:
        # Intersect the clavicle sphere with the arm's reach sphere. Move the
        # shoulder along the shortest arc to that circle, keeping both bone lengths.
        length = np.linalg.norm(arm - root)
        axis = wrist - root
        distance = np.linalg.norm(axis)
        axis /= distance
        cosine = np.clip((length**2 + distance**2 - reach**2) / (2 * length * distance), -1, 1)
        across = (arm - root) - axis * ((arm - root) @ axis)
        direction = axis * cosine + across / np.linalg.norm(across) * math.sqrt(1 - cosine * cosine)
        poser.swing(clav, frame, arm - root, direction * length)
    poser.reach(side, frame, wrist, target[:3, :3])
    if pole is not None:
        poser.swivel_elbow(side, frame, np.array(pole))
    elif aiming:
        poser.swivel_elbow(side, frame, np.array([0., -1., 0.]))


def fitted_clips(g: dict, bd: bytearray, pack_path: Path, rig: dict) -> list[dict]:
    """Resample Studio's sparse local tracks on each original clip clock and solve the posed arm chain."""
    pack, data = read_glb(pack_path)
    clips = {a["name"]: a for a in g["animations"]}
    joint = {node["name"]: i for i, node in enumerate(pack["nodes"]) if "name" in node}
    parent = {c: i for i, node in enumerate(pack["nodes"]) for c in node.get("children", [])}

    def read(doc, blob, index):
        acc = doc["accessors"][index]
        start = doc["bufferViews"][acc["bufferView"]].get("byteOffset", 0) + acc.get("byteOffset", 0)
        width = {"SCALAR": 1, "VEC3": 3, "VEC4": 4}[acc["type"]]
        return np.frombuffer(blob, np.float32, acc["count"] * width, start).astype(float).reshape(-1, width)

    def resample(anim, times):
        tracks = {}
        for channel in anim["channels"]:
            sampler = anim["samplers"][channel["sampler"]]
            src = read(pack, data, sampler["input"]).ravel()
            values = read(pack, data, sampler["output"])
            if values.shape[1] == 4:
                # Adjacent quaternions need the same hemisphere before interpolation.
                dots = np.sum(values[1:] * values[:-1], axis=1)
                values[1:] *= np.cumprod(np.where(dots < 0, -1, 1))[:, None]
            sampled = np.column_stack([np.interp(times, src, col) for col in values.T])
            if values.shape[1] == 4:
                sampled /= np.linalg.norm(sampled, axis=1)[:, None]
            target = channel["target"]
            tracks[target["node"], target["path"]] = sampled
        return tracks

    def world(i, frame):
        node = pack["nodes"][i]

        def component(path, default):
            track = tracks.get((i, path))
            return track[frame] if track is not None else node.get(path, default)

        local = _trs_mat(component("translation", [0, 0, 0]), component("rotation", [0, 0, 0, 1]), node.get("scale", [1] * 3))
        return world(parent[i], frame) @ local if i in parent else local

    output = []
    for anim in pack["animations"]:
        name = anim["name"]
        original = clips[name]
        hand = next(c for c in original["channels"] if g["nodes"][c["target"]["node"]]["name"] == "hand_r")
        sampler = original["samplers"][hand["sampler"]]
        tracks = resample(anim, read(g, bd, sampler["input"]).ravel())
        poser = ClipPoser(g, bd, original)
        channels = list(original["channels"])
        samplers = [dict(s) for s in original["samplers"]]
        for side in ("rl" if rig.get("support") else "r"):
            for frame in range(poser.frames):
                target = world(joint["hand_" + side], frame)
                reach_fitted_hand(poser, frame, side, target, rig["id"], name)
            for digit in ("thumb", "index", "middle", "ring", "pinky"):
                for segment in (1, 2, 3):
                    bone = f"{digit}_0{segment}_{side}"
                    i = poser.joint[bone]
                    if i not in poser.tracks:
                        channels.append({"sampler": len(samplers), "target": {"node": i, "path": "rotation"}})
                        samplers.append(dict(sampler))
                    poser.tracks[i] = tracks[joint[bone], "rotation"]
        # Never edit the shared source pose. Other weapons still use it.
        for s in samplers:
            s["output"] = append_accessor(g, bd, g, bd, s["output"])
        own = name.partition("@")[0] + "@" + rig["id"]
        out = {"name": own, "samplers": samplers, "channels": channels}
        write_tracks(g, bd, out, poser)
        output.append(out)
    return output


def import_fits(arms: Path, folder: Path) -> list[str]:
    g, bd = read_glb(arms)
    fitted, rigs = [], {}
    for path in sorted(folder.glob("*.weapon-rig.json")):
        rig = json.loads(path.read_text())
        fitted.extend(fitted_clips(g, bd, folder / (rig["id"] + ".glb"), rig))
        rigs[path.name] = path
    if not fitted:
        return []
    g["animations"] = fitted
    with tempfile.TemporaryDirectory() as td:
        pack = Path(td) / "fitted.glb"
        write_glb(pack, g, bd)
        names = replace_clips(arms, [pack])
    target = arms.parent / "rigs"
    target.mkdir(exist_ok=True)
    for name, src in rigs.items():
        shutil.copyfile(src, target / name)
    return names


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
    ap.add_argument("--body-only", action="store_true", help="re-export the body/textures from --recipe while preserving all clips in --out verbatim")
    ap.add_argument("--sleeves-only", action="store_true", help="refresh the waxed coat in --out without regenerating the body or clips")
    ap.add_argument("--import-fits", type=Path, help="merge Studio first-person <weapon>.glb and <weapon>.weapon-rig.json pairs into --out and its adjacent rigs/")
    args = ap.parse_args()
    if args.import_fits:
        names = import_fits(Path(args.out).resolve(), args.import_fits)
        print(json.dumps({"out": args.out, "fitted": names}, indent=2))
        return

    if args.sleeves_only:
        from traveler_sleeves import finish_coat
        out_path = Path(args.out).resolve()
        g, data = read_glb(out_path)
        finish_coat(g, data, json.loads(Path(args.recipe).read_text()))
        write_glb(out_path, g, data)
        return

    studio = find_studio()
    if args.groups:
        names = [n.strip() for n in args.groups.split(",") if n.strip()]
        swappable = [*(g[0] for g in CLIP_GROUPS if g[0] != "rifle"), "stocked"]
        unknown = [n for n in names if n not in swappable]
        if unknown:
            ap.error(f"--groups: {', '.join(unknown)} not one of {', '.join(swappable)}")
        out_path = Path(args.out).resolve()
        with tempfile.TemporaryDirectory() as td:
            plain, own = bake_groups(studio, [n for n in names if n != "stocked"], Path(td), out_path)
            clips = replace_clips(out_path, [*plain, *own]) if plain else []
            if "stocked" in names:
                steady_long_gun_shots(out_path)
            clips += replace_clips(out_path, [refit(out_path, names, Path(td) / "refit.glb")])
            if "stocked" in names:
                clips += replace_clips(out_path, [sight_long_guns(out_path, Path(td) / "sighted.glb")])
            freeze_static_poses(out_path)
            if "heavy_tool" in names:
                slide_support_hand(out_path)
            if "pistol" in names:
                drop_aiming_elbow(out_path)
        print(json.dumps({"out": str(out_path), "bytes": out_path.stat().st_size, "replaced": clips}, indent=2))
        return

    parahuman = find_parahuman()
    recipe_path = Path(args.recipe).resolve()
    bundle_dir = Path(args.bundle).resolve()
    overlay_dir = Path(args.overlay).resolve() if args.overlay else None
    out_path = Path(args.out).resolve()

    if args.body_only:
        if not out_path.is_file():
            ap.error(f"--body-only needs an existing GLB to preserve clips from; {out_path} is missing")
        with tempfile.TemporaryDirectory() as td:
            td_path = Path(td)
            saved_clips = td_path / "existing-clips.glb"
            shutil.copy2(out_path, saved_clips)
            raw_glb = td_path / "body-57.glb"
            export_cmd = [
                parahuman, "export", str(bundle_dir), str(recipe_path), str(raw_glb),
                "--lod", args.lod,
                "--headless",
                "--profile", "first-person",
                "--eye-clearance", str(args.eye_clearance),
                "--clip-pack", str(saved_clips),
            ]
            if overlay_dir is not None and overlay_dir.is_dir():
                export_cmd.extend(["--overlay", str(overlay_dir)])
            res = subprocess.run(export_cmd, check=True, capture_output=True, text=True)
            meta = json.loads(res.stdout)
            clips = graft_clip_packs(raw_glb, [saved_clips], out_path, recipe_path)
        eye = meta["firstPersonAnchors"]["eye_rest"]
        sh_r = meta["firstPersonAnchors"]["shoulder_r_rest"]
        shoulder_cam = [round(-(sh_r[0] - eye[0]), 4), round(sh_r[1] - eye[1], 4), round(-(sh_r[2] - eye[2]), 4)]
        print(json.dumps({
            "out": str(out_path),
            "bytes": out_path.stat().st_size,
            "joints": meta["joints"],
            "tris": meta["tris"],
            "clipCount": len(clips),
            "bodyOnly": True,
            "eyeAnchorRest": eye,
            "shoulderFromEyeCam": shoulder_cam,
            "materials": meta["materials"],
        }, indent=2))
        return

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
        ref_rig = out_path if out_path.is_file() else None
        group_packs, own_packs = bake_groups(studio, list(by_name), td_path, ref_rig)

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
        clips = graft_clip_packs(raw_glb, group_packs, out_path, recipe_path)
        offhand_stats = post_solve_exported_glb(out_path, RIGS_DIR / "flintlock_musket.weapon-rig.json")
        if kept_pack is not None:
            replace_clips(out_path, [kept_pack])
        replace_clips(out_path, own_packs)
        steady_long_gun_shots(out_path)
        replace_clips(out_path, [refit(out_path, [*by_name, "stocked"], td_path / "refit.glb")])
        replace_clips(out_path, [sight_long_guns(out_path, td_path / "sighted.glb")])
        freeze_static_poses(out_path)
        slide_support_hand(out_path)
        drop_aiming_elbow(out_path)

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
