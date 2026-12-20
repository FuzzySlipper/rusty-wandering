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
"""

import argparse
import concurrent.futures
import json
import os
import shutil
import struct
import subprocess
import tempfile
from pathlib import Path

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
    ("heavy_tool", "felling_axe", [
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
    ("rifle", "kentucky_rifle", [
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


def bake_group(studio: str, group: tuple[str, str | None, list[str]], out_glb: Path) -> Path:
    gname, arch, files = group
    clip_paths = [str((CLIPS_DIR / fn).resolve()) for fn in files]
    cmd = [
        studio, "motion", "bake",
        "--clips", ",".join(clip_paths),
        "--skeleton-only", "--rig", "mpfb-57-fps",
        "--fps-context", str(FPS_CTX),
        "--out", str(out_glb), "--json",
    ]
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
    args = ap.parse_args()

    studio = find_studio()
    parahuman = find_parahuman()
    recipe_path = Path(args.recipe).resolve()
    bundle_dir = Path(args.bundle).resolve()
    overlay_dir = Path(args.overlay).resolve() if args.overlay else None
    out_path = Path(args.out).resolve()

    with tempfile.TemporaryDirectory() as td:
        td_path = Path(td)
        group_packs: list[Path] = [td_path / f"pack-{g[0]}.glb" for g in CLIP_GROUPS]

        with concurrent.futures.ThreadPoolExecutor(max_workers=4) as ex:
            futs = [ex.submit(bake_group, studio, g, p) for g, p in zip(CLIP_GROUPS, group_packs)]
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

    eye = meta["firstPersonAnchors"]["eye_rest"]
    sh_r = meta["firstPersonAnchors"]["shoulder_r_rest"]
    shoulder_cam = [round(-(sh_r[0] - eye[0]), 4), round(sh_r[1] - eye[1], 4), round(-(sh_r[2] - eye[2]), 4)]
    print(json.dumps({
        "out": str(out_path),
        "bytes": out_path.stat().st_size,
        "joints": meta["joints"],
        "tris": meta["tris"],
        "clips": clips,
        "eyeAnchorRest": eye,
        "shoulderFromEyeCam": shoulder_cam,
        "materials": meta["materials"],
    }, indent=2))


if __name__ == "__main__":
    main()
