#!/usr/bin/env python3
"""HISTORICAL: do not rerun. The JSON specs in authoring/motion/fps/ are the source now and have been
re-keyed since; running this overwrites them with the old holds and swings.

Generate all Wandering Years FPS ready poses (motion-pose/1) and camera-space weaponIk
motion specs (motion-spec/1) using the updated asset-studio FPS authoring pipeline.

Key properties:
  - Shared `motion-pose/1` ready anchors per archetype (zero blend pops between idle/attack/reload/equip/walk)
  - Camera-space `weaponIk` with `leadWith: "cuttingEdge"` + explicit `edgeDir` on every melee ready & strike
    clip (eliminating backwards axes and flat-of-blade slashes at the root)
  - Offline 6-DOF `lockOffHand: true` on all 2H axes, pickaxes, polearms, and shouldered longarms
  - Expressive easing (`anticipation`, `whipIn`, `snapOut`, `backOut`, `spring`) + `cameraImpulses`
  - Automatic per-clip `studio motion validate --fps --fps-context` check reporting clearance & 2H slip
"""

from __future__ import annotations

import argparse
import concurrent.futures
import json
import os
import shutil
import subprocess
from pathlib import Path

REPO_ROOT = Path(__file__).resolve().parents[3]
FPS_DIR = REPO_ROOT / "authoring" / "motion" / "fps"
FPS_CTX = REPO_ROOT / "authoring" / "motion" / "fps-context.json"
RIGS_DIR = REPO_ROOT / "content" / "game" / "held" / "rigs"
HELD_DIR = REPO_ROOT / "content" / "game" / "held"
ASSET_STUDIO = (REPO_ROOT.parent / "asset-studio").resolve()

RIG_NAME = "parahuman-mpfb-123-v1"


def find_studio() -> str:
    local_bin = ASSET_STUDIO / "bin" / "studio"
    if local_bin.is_file() and os.access(local_bin, os.X_OK):
        return str(local_bin)
    found = shutil.which("studio")
    if found:
        return found
    raise FileNotFoundError("studio CLI not found")


def write_json(path: Path, data: dict) -> Path:
    path.parent.mkdir(parents=True, exist_ok=True)
    path.write_text(json.dumps(data, indent=2) + "\n")
    return path


def pose_doc(name: str, values: dict, weapon_ik: dict | None = None) -> dict:
    doc = {
        "schema": "motion-pose/1",
        "rig": RIG_NAME,
        "name": name,
        "stance": "relaxed",
        "values": values,
    }
    if weapon_ik is not None:
        doc["weaponIk"] = weapon_ik
    return doc


def spec_doc(
    spec_id: str,
    name: str,
    description: str,
    duration: float,
    loop: bool,
    layers: list[dict],
    *,
    anchor: str | None = None,
    values: dict | None = None,
    marks: dict | None = None,
    events: list[dict] | None = None,
    camera_impulses: list[dict] | None = None,
) -> dict:
    doc: dict = {
        "schema": "motion-spec/1",
        "rig": RIG_NAME,
        "id": spec_id,
        "name": name,
        "description": description,
        "fps": 30,
        "duration": duration,
        "loop": loop,
        "stance": "relaxed",
    }
    if anchor:
        doc["anchor"] = anchor
    if values:
        doc["values"] = values
    if marks:
        doc["marks"] = marks
    if events:
        doc["events"] = events
    if camera_impulses:
        doc["cameraImpulses"] = camera_impulses
    doc["layers"] = layers
    return doc


def build_all_specs() -> list[tuple[str, str | None]]:
    """Write all 7 ready poses and 22 motion specs. Returns [(spec_filename, archetype_glb_stem_or_None)]."""
    FPS_DIR.mkdir(parents=True, exist_ok=True)

    # =========================================================================
    # 1. SHARED READY POSES (motion-pose/1) — Heroic 70° FOV FPS framing
    # =========================================================================

    # Sword Ready: upright right-side cavalry/cutlass guard, cutting edge straight forward [0, 0, 1]
    SWORD_POS = [22, -11, 0.40]
    SWORD_AIM = [-8, 48]
    write_json(FPS_DIR / "fps_sword_ready.pose.json", pose_doc(
        "FPS_Sword_Ready",
        {
            "spine.twist": -14,
            "head.turn": 14,
            "R.hand.curl": 0.96,
            "R.hand.thumb": 0.85,
            "L.arm.raise": -20,
            "L.arm.direction": -10,
            "L.elbow.bend": 22,
            "L.hand.curl": 0.55,
            "L.hand.thumb": 0.45,
        },
        {
            "R": {
                "pos": SWORD_POS,
                "aim": SWORD_AIM,
                "leadWith": "cuttingEdge",
                "edgeDir": [0, 0, 1],
                "elbowDrop": 0.50,
            }
        },
    ))

    # Knife Ready: compact close-quarters Bowie/dirk guard, cutting edge forward [0, 0, 1]
    KNIFE_POS = [20, -10, 0.38]
    KNIFE_AIM = [-10, 42]
    write_json(FPS_DIR / "fps_knife_ready.pose.json", pose_doc(
        "FPS_Knife_Ready",
        {
            "spine.twist": -12,
            "head.turn": 12,
            "R.hand.curl": 0.96,
            "R.hand.thumb": 0.86,
            "L.arm.raise": -20,
            "L.arm.direction": -10,
            "L.elbow.bend": 22,
            "L.hand.curl": 0.55,
            "L.hand.thumb": 0.45,
        },
        {
            "R": {
                "pos": KNIFE_POS,
                "aim": KNIFE_AIM,
                "leadWith": "cuttingEdge",
                "edgeDir": [0, 0, 1],
                "elbowDrop": 0.48,
            }
        },
    ))

    # 1H Hatchet / Trade Tool Ready: sharp axe bit / billhook / saw teeth strictly forward [0, 0, 1]
    HATCHET_POS = [20, -4, 0.40]
    HATCHET_AIM = [-6, 54]
    write_json(FPS_DIR / "fps_hatchet_ready.pose.json", pose_doc(
        "FPS_Hatchet_Ready",
        {
            "spine.twist": -14,
            "head.turn": 14,
            "R.hand.curl": 0.96,
            "R.hand.thumb": 0.86,
            "L.arm.raise": -20,
            "L.arm.direction": -10,
            "L.elbow.bend": 22,
            "L.hand.curl": 0.55,
            "L.hand.thumb": 0.45,
        },
        {
            "R": {
                "pos": HATCHET_POS,
                "aim": HATCHET_AIM,
                "leadWith": "cuttingEdge",
                "edgeDir": [0, 0, 1],
                "elbowDrop": 0.48,
            }
        },
    ))

    # 2H Heavy Tool Ready (Felling Axe / Pickaxe / Mattock / Wood Maul / Spade):
    # Right hand upper haft, left hand locked to lower haft (`lockOffHand: true`), cutting edge forward!
    HEAVY_POS = [16, -10, 0.42]
    HEAVY_AIM = [-18, 48]
    write_json(FPS_DIR / "fps_heavy_tool_ready.pose.json", pose_doc(
        "FPS_HeavyTool_Ready",
        {
            "spine.twist": -24,
            "head.turn": 24,
            "spine.bend": 4,
            "head.nod": -4,
            "L.shoulder.reach": 22,
            "R.hand.curl": 0.95,
            "R.hand.thumb": 0.84,
            "L.hand.curl": 0.92,
            "L.hand.thumb": 0.80,
        },
        {
            "R": {
                "pos": HEAVY_POS,
                "aim": HEAVY_AIM,
                "leadWith": "cuttingEdge",
                "edgeDir": [0, 0, 1],
                "elbowDrop": 0.50,
                "lockOffHand": True,
            }
        },
    ))

    # 2H Spear / Polearm Ready (Boar Spear / Alpenstock / Harbour Gaff):
    # Couched forward thrust posture, right hand rear shaft, left guide hand locked forward (`lockOffHand: true`)!
    SPEAR_POS = [22, -19, 0.41]
    SPEAR_AIM = [-8, 6]
    write_json(FPS_DIR / "fps_spear_ready.pose.json", pose_doc(
        "FPS_Spear_Ready",
        {
            "spine.twist": -20,
            "head.turn": 20,
            "spine.bend": 4,
            "head.nod": -4,
            "L.shoulder.reach": 16,
            "R.hand.curl": 0.94,
            "R.hand.thumb": 0.82,
            "L.hand.curl": 0.88,
            "L.hand.thumb": 0.76,
        },
        {
            "R": {
                "pos": SPEAR_POS,
                "aim": SPEAR_AIM,
                "rollDeg": 0,
                "elbowDrop": 0.72,
                "lockOffHand": True,
            }
        },
    ))

    # Pistol / Revolver Ready: crisp frontier dueling hold aimed cleanly at crosshair
    PISTOL_POS = [15, -10, 0.42]
    write_json(FPS_DIR / "fps_pistol_ready.pose.json", pose_doc(
        "FPS_Pistol_Ready",
        {
            "spine.twist": -14,
            "head.turn": 14,
            "spine.bend": 3,
            "head.nod": -3,
            "R.hand.curl": 0.92,
            "R.hand.trigger": 0.18,
            "R.hand.thumb": 0.74,
            "L.arm.raise": -22,
            "L.arm.direction": -12,
            "L.elbow.bend": 20,
            "L.hand.curl": 0.52,
            "L.hand.thumb": 0.42,
        },
        {
            "R": {
                "pos": PISTOL_POS,
                "aim": "crosshair",
                "rollDeg": 0,
                "elbowDrop": 0.55,
            }
        },
    ))

    # Rifle / Musket / Carbine / Coach Gun / Blunderbuss Ready:
    # Shouldered 2H stance aimed at crosshair with left palm locked directly under wooden forend!
    RIFLE_POS = [16, -13, 0.34]
    write_json(FPS_DIR / "fps_rifle_ready.pose.json", pose_doc(
        "FPS_Rifle_Ready",
        {
            "spine.twist": -30,
            "head.turn": 30,
            "spine.bend": 5,
            "head.nod": -5,
            "L.shoulder.reach": 25,
            "R.hand.curl": 0.92,
            "R.hand.trigger": 0.20,
            "R.hand.thumb": 0.74,
            "L.hand.curl": 0.78,
            "L.hand.thumb": 0.62,
        },
        {
            "R": {
                "pos": RIFLE_POS,
                "aim": "crosshair",
                "rollDeg": 0,
                "elbowDrop": 0.55,
                "lockOffHand": True,
            }
        },
    ))

    # =========================================================================
    # 2. MOTION SPECS (22 clips, exact runtime names)
    # =========================================================================
    specs: list[tuple[str, str | None]] = []

    def emit(filename: str, archetype_rig: str | None, doc: dict) -> None:
        write_json(FPS_DIR / filename, doc)
        specs.append((filename, archetype_rig))

    # --- SWORDS ---
    emit("fps_sword_idle.motion.json", "cavalry_sabre_1840", spec_doc(
        "fps_sword_idle", "FPS_Sword_Idle",
        "19th-century sabre/cutlass/spadroon upright guard with edge strictly forward and calm breathing sway.",
        duration=2.4, loop=True, anchor="./fps_sword_ready.pose.json",
        layers=[{
            "weaponIk": "R", "mode": "add", "leadWith": "cuttingEdge",
            "keys": [
                {"t": 0.0, "pos": [0.0, 0.0, 0.0], "aim": [0.0, 0.0], "edgeDir": [0, 0, 1], "ease": "inOut"},
                {"t": 0.6, "pos": [0.8, 1.0, 0.006], "aim": [-0.8, 1.2], "edgeDir": [0, 0, 1], "ease": "inOut"},
                {"t": 1.2, "pos": [0.0, 0.2, 0.0], "aim": [0.0, 0.0], "edgeDir": [0, 0, 1], "ease": "inOut"},
                {"t": 1.8, "pos": [-0.8, -0.9, -0.005], "aim": [0.8, -1.0], "edgeDir": [0, 0, 1], "ease": "inOut"},
                {"t": 2.4, "pos": [0.0, 0.0, 0.0], "aim": [0.0, 0.0], "edgeDir": [0, 0, 1]},
            ],
        }],
    ))

    emit("fps_sword_slash.motion.json", "cavalry_sabre_1840", spec_doc(
        "fps_sword_slash", "FPS_Sword_Slash",
        "Edge-leading diagonal cavalry sabre slash: anticipation pullback, whipIn diagonal cleave, snapOut follow-through.",
        duration=0.68, loop=False, anchor="./fps_sword_ready.pose.json",
        marks={"start": 0.0, "strike": 0.24, "recover": 0.44, "end": 0.68},
        events=[{"time": 0.14, "name": "SwingStart"}, {"time": 0.24, "name": "Hit"}, {"time": 0.44, "name": "Recover"}],
        camera_impulses=[{"time": 0.24, "pitchDeg": -1.4, "yawDeg": -2.2, "rollDeg": 2.4, "fovKickDeg": 1.4, "decaySec": 0.18}],
        layers=[{
            "weaponIk": "R", "mode": "set", "leadWith": "cuttingEdge", "elbowDrop": 0.45,
            "keys": [
                {"t": 0.00, "pos": SWORD_POS, "aim": SWORD_AIM, "edgeDir": [0, 0, 1], "ease": "anticipation"},
                {"t": 0.14, "pos": [30, 4, 0.36], "aim": [14, 60], "edgeDir": [-0.72, -0.58, 0.38], "ease": "whipIn"},
                {"t": 0.24, "pos": [-2, -6, 0.45], "aim": [-32, 16], "edgeDir": [-0.82, -0.48, 0.32], "ease": "snapOut"},
                {"t": 0.36, "pos": [-10, -14, 0.42], "aim": [-40, 4], "edgeDir": [-0.72, -0.60, 0.35], "ease": "backOut"},
                {"t": 0.68, "pos": SWORD_POS, "aim": SWORD_AIM, "edgeDir": [0, 0, 1]},
            ],
        }],
    ))

    # --- KNIVES ---
    emit("fps_knife_idle.motion.json", "bowie_knife", spec_doc(
        "fps_knife_idle", "FPS_Knife_Idle",
        "Close-quarters Bowie knife / sailor's dirk guard with edge forward and alert breathing.",
        duration=2.0, loop=True, anchor="./fps_knife_ready.pose.json",
        layers=[{
            "weaponIk": "R", "mode": "add", "leadWith": "cuttingEdge",
            "keys": [
                {"t": 0.0, "pos": [0.0, 0.0, 0.0], "aim": [0.0, 0.0], "edgeDir": [0, 0, 1], "ease": "inOut"},
                {"t": 0.5, "pos": [0.7, 0.9, 0.006], "aim": [-0.8, 1.0], "edgeDir": [0, 0, 1], "ease": "inOut"},
                {"t": 1.0, "pos": [0.0, 0.0, 0.0], "aim": [0.0, 0.0], "edgeDir": [0, 0, 1], "ease": "inOut"},
                {"t": 1.5, "pos": [-0.7, -0.8, -0.005], "aim": [0.8, -1.0], "edgeDir": [0, 0, 1], "ease": "inOut"},
                {"t": 2.0, "pos": [0.0, 0.0, 0.0], "aim": [0.0, 0.0], "edgeDir": [0, 0, 1]},
            ],
        }],
    ))

    emit("fps_knife_slash.motion.json", "bowie_knife", spec_doc(
        "fps_knife_slash", "FPS_Knife_Slash",
        "Fast edge-leading Bowie knife slash across center reticle.",
        duration=0.50, loop=False, anchor="./fps_knife_ready.pose.json",
        marks={"start": 0.0, "strike": 0.17, "recover": 0.32, "end": 0.50},
        events=[{"time": 0.09, "name": "SwingStart"}, {"time": 0.17, "name": "Hit"}],
        camera_impulses=[{"time": 0.17, "pitchDeg": -0.9, "yawDeg": -1.5, "rollDeg": 1.8, "fovKickDeg": 0.9, "decaySec": 0.14}],
        layers=[{
            "weaponIk": "R", "mode": "add", "leadWith": "cuttingEdge",
            "keys": [
                {"t": 0.00, "pos": [0, 0, 0], "aim": [0, 0], "edgeDir": [0, 0, 1], "ease": "anticipation"},
                {"t": 0.09, "pos": [8, 8, -0.03], "aim": [12, 10], "edgeDir": [-0.78, -0.52, 0.34], "ease": "whipIn"},
                {"t": 0.17, "pos": [-12, -2, 0.06], "aim": [-22, -16], "edgeDir": [-0.85, -0.42, 0.30], "ease": "snapOut"},
                {"t": 0.28, "pos": [-16, -8, 0.02], "aim": [-26, -20], "edgeDir": [-0.76, -0.56, 0.32], "ease": "backOut"},
                {"t": 0.50, "pos": [0, 0, 0], "aim": [0, 0], "edgeDir": [0, 0, 1]},
            ],
        }],
    ))

    # --- 1H HATCHET & TRADE TOOLS ---
    emit("fps_hatchet_idle.motion.json", "camp_hatchet", spec_doc(
        "fps_hatchet_idle", "FPS_Hatchet_Idle",
        "1H camp hatchet / billhook / hammer / handsaw woodcraft carry with sharp bit strictly forward.",
        duration=2.4, loop=True, anchor="./fps_hatchet_ready.pose.json",
        layers=[{
            "weaponIk": "R", "mode": "add", "leadWith": "cuttingEdge",
            "keys": [
                {"t": 0.0, "pos": [0.0, 0.0, 0.0], "aim": [0.0, 0.0], "edgeDir": [0, 0, 1], "ease": "inOut"},
                {"t": 0.6, "pos": [0.7, 1.0, 0.005], "aim": [-0.6, 1.2], "edgeDir": [0, 0, 1], "ease": "inOut"},
                {"t": 1.2, "pos": [0.0, 0.0, 0.0], "aim": [0.0, 0.0], "edgeDir": [0, 0, 1], "ease": "inOut"},
                {"t": 1.8, "pos": [-0.7, -0.9, -0.005], "aim": [0.6, -1.0], "edgeDir": [0, 0, 1], "ease": "inOut"},
                {"t": 2.4, "pos": [0.0, 0.0, 0.0], "aim": [0.0, 0.0], "edgeDir": [0, 0, 1]},
            ],
        }],
    ))

    emit("fps_hatchet_chop.motion.json", "camp_hatchet", spec_doc(
        "fps_hatchet_chop", "FPS_Hatchet_Chop",
        "Edge-leading vertical camp hatchet & hammer chop: high cock, whipIn downward bite, snappy recovery.",
        duration=0.66, loop=False, anchor="./fps_hatchet_ready.pose.json",
        marks={"start": 0.0, "strike": 0.26, "recover": 0.44, "end": 0.66},
        events=[{"time": 0.15, "name": "SwingStart"}, {"time": 0.26, "name": "Hit"}],
        camera_impulses=[{"time": 0.26, "pitchDeg": -2.0, "yawDeg": -0.5, "rollDeg": 1.5, "fovKickDeg": 1.2, "decaySec": 0.16}],
        layers=[{
            "weaponIk": "R", "mode": "set", "leadWith": "cuttingEdge", "elbowDrop": 0.45,
            "keys": [
                {"t": 0.00, "pos": HATCHET_POS, "aim": HATCHET_AIM, "edgeDir": [0, 0, 1], "ease": "anticipation"},
                {"t": 0.15, "pos": [24, 6, 0.36], "aim": [0, 68], "edgeDir": [0, -0.22, 0.98], "ease": "whipIn"},
                {"t": 0.26, "pos": [6, -10, 0.45], "aim": [-12, 16], "edgeDir": [-0.14, -0.84, 0.52], "ease": "snapOut"},
                {"t": 0.38, "pos": [4, -16, 0.43], "aim": [-14, 6], "edgeDir": [-0.18, -0.88, 0.44], "ease": "backOut"},
                {"t": 0.66, "pos": HATCHET_POS, "aim": HATCHET_AIM, "edgeDir": [0, 0, 1]},
            ],
        }],
    ))

    # --- 2H HEAVY TOOLS (Felling Axe / Pickaxe / Mattock / Wood Maul / Spade) ---
    emit("fps_pickaxe_idle.motion.json", "felling_axe", spec_doc(
        "fps_pickaxe_idle", "FPS_Pickaxe_Idle",
        "2H heavy felling axe / pickaxe / mattock ready carry with both hands locked on haft and bit strictly forward.",
        duration=2.6, loop=True, anchor="./fps_heavy_tool_ready.pose.json",
        layers=[{
            "weaponIk": "R", "mode": "add", "leadWith": "cuttingEdge", "lockOffHand": True,
            "keys": [
                {"t": 0.00, "pos": [0.0, 0.0, 0.0], "aim": [0.0, 0.0], "edgeDir": [0, 0, 1], "ease": "inOut"},
                {"t": 0.65, "pos": [0.7, 0.9, 0.005], "aim": [-0.5, 1.0], "edgeDir": [0, 0, 1], "ease": "inOut"},
                {"t": 1.30, "pos": [0.0, 0.0, 0.0], "aim": [0.0, 0.0], "edgeDir": [0, 0, 1], "ease": "inOut"},
                {"t": 1.95, "pos": [-0.7, -0.8, -0.004], "aim": [0.5, -0.9], "edgeDir": [0, 0, 1], "ease": "inOut"},
                {"t": 2.60, "pos": [0.0, 0.0, 0.0], "aim": [0.0, 0.0], "edgeDir": [0, 0, 1]},
            ],
        }],
    ))

    emit("fps_pickaxe_swing.motion.json", "felling_axe", spec_doc(
        "fps_pickaxe_swing", "FPS_Pickaxe_Swing",
        "2H felling axe / pickaxe edge-leading downward cleave with locked support hand and authoritative strike.",
        duration=0.82, loop=False, anchor="./fps_heavy_tool_ready.pose.json",
        marks={"start": 0.0, "strike": 0.34, "recover": 0.54, "end": 0.82},
        events=[{"time": 0.18, "name": "SwingStart"}, {"time": 0.34, "name": "Hit"}],
        camera_impulses=[{"time": 0.34, "pitchDeg": -2.4, "yawDeg": -0.6, "rollDeg": 1.8, "fovKickDeg": 1.6, "decaySec": 0.20}],
        layers=[{
            "weaponIk": "R", "mode": "set", "leadWith": "cuttingEdge", "lockOffHand": True, "elbowDrop": 0.45,
            "keys": [
                {"t": 0.00, "pos": HEAVY_POS, "aim": HEAVY_AIM, "edgeDir": [0, 0, 1], "ease": "anticipation"},
                {"t": 0.18, "pos": [18, 2, 0.40], "aim": [-12, 62], "edgeDir": [0, -0.20, 0.98], "ease": "whipIn"},
                {"t": 0.34, "pos": [6, -12, 0.45], "aim": [-8, 14], "edgeDir": [-0.10, -0.82, 0.56], "ease": "snapOut"},
                {"t": 0.48, "pos": [6, -16, 0.44], "aim": [-10, 6], "edgeDir": [-0.12, -0.86, 0.50], "ease": "backOut"},
                {"t": 0.82, "pos": HEAVY_POS, "aim": HEAVY_AIM, "edgeDir": [0, 0, 1]},
            ],
        }],
    ))

    # --- 2H POLEARMS (Boar Spear / Alpenstock / Harbour Gaff) ---
    emit("fps_spear_idle.motion.json", "boar_spear", spec_doc(
        "fps_spear_idle", "FPS_Spear_Idle",
        "2H couched boar spear / alpenstock / harbour gaff stance with left guide hand locked on forward shaft.",
        duration=2.5, loop=True, anchor="./fps_spear_ready.pose.json",
        layers=[{
            "weaponIk": "R", "mode": "add", "lockOffHand": True,
            "keys": [
                {"t": 0.00, "pos": [0.0, 0.0, 0.0], "aim": [0.0, 0.0], "rollDeg": 0.0, "ease": "inOut"},
                {"t": 0.62, "pos": [0.6, 0.8, 0.006], "aim": [-0.5, 0.8], "rollDeg": 0.0, "ease": "inOut"},
                {"t": 1.25, "pos": [0.0, 0.0, 0.0], "aim": [0.0, 0.0], "rollDeg": 0.0, "ease": "inOut"},
                {"t": 1.88, "pos": [-0.6, -0.8, -0.005], "aim": [0.5, -0.7], "rollDeg": 0.0, "ease": "inOut"},
                {"t": 2.50, "pos": [0.0, 0.0, 0.0], "aim": [0.0, 0.0], "rollDeg": 0.0},
            ],
        }],
    ))

    emit("fps_spear_thrust.motion.json", "boar_spear", spec_doc(
        "fps_spear_thrust", "FPS_Spear_Thrust",
        "2H boar spear axial pullback and snappy forward thrust with locked guide hand.",
        duration=0.64, loop=False, anchor="./fps_spear_ready.pose.json",
        marks={"start": 0.0, "strike": 0.22, "recover": 0.40, "end": 0.64},
        events=[{"time": 0.12, "name": "ThrustStart"}, {"time": 0.22, "name": "Hit"}],
        camera_impulses=[{"time": 0.22, "pitchDeg": -0.8, "yawDeg": 0.4, "rollDeg": 0.8, "fovKickDeg": 1.8, "decaySec": 0.16}],
        layers=[{
            "weaponIk": "R", "mode": "add", "lockOffHand": True,
            "keys": [
                {"t": 0.00, "pos": [0, 0, 0], "aim": [0, 0], "rollDeg": 0.0, "ease": "anticipation"},
                {"t": 0.12, "pos": [2, -2, -0.05], "aim": [2, -2], "rollDeg": 0.0, "ease": "whipIn"},
                {"t": 0.22, "pos": [-4, 2, 0.07], "aim": [-2, 1], "rollDeg": 0.0, "ease": "snapOut"},
                {"t": 0.36, "pos": [-2, 0, 0.03], "aim": [-1, 0], "rollDeg": 0.0, "ease": "backOut"},
                {"t": 0.64, "pos": [0, 0, 0], "aim": [0, 0], "rollDeg": 0.0},
            ],
        }],
    ))

    # --- BARE-KNUCKLE FISTS (Shared motion-pose/1 anchor so both tight vertical fists frame cleanly in 70° FOV) ---
    write_json(FPS_DIR / "fps_fists_ready.pose.json", pose_doc(
        "FPS_Fists_Ready",
        {
            "spine.twist": -6, "head.turn": 6, "spine.bend": 4, "head.nod": -4,
            "R.shrug": -4, "R.shoulder.reach": 16,
            "R.arm.raise": 62, "R.arm.direction": 66, "R.arm.twist": -10,
            "R.elbow.bend": 82, "R.forearm.turn": -18, "R.wrist.bend": 4, "R.wrist.tilt": -4,
            "R.hand.curl": 1.0, "R.hand.thumb": 0.96, "R.hand.spread": -0.22,
            "L.shrug": -4, "L.shoulder.reach": 20,
            "L.arm.raise": 66, "L.arm.direction": 60, "L.arm.twist": -8,
            "L.elbow.bend": 74, "L.forearm.turn": -18, "L.wrist.bend": 4, "L.wrist.tilt": -4,
            "L.hand.curl": 1.0, "L.hand.thumb": 0.96, "L.hand.spread": -0.22,
        },
    ))
    emit("fps_fists_idle.motion.json", None, spec_doc(
        "fps_fists_idle", "FPS_Fists_Idle",
        "Bare-knuckle 19th-century prize-fighter guard with tight vertical closed fists and bobbing rhythm.",
        duration=2.2, loop=True, anchor="./fps_fists_ready.pose.json",
        layers=[
            {"track": "R.arm.raise", "mode": "add", "ease": "inOut", "keys": [[0.0, 0.0], [0.55, 2.2], [1.1, 0.0], [1.65, -2.0], [2.2, 0.0]]},
            {"track": "L.arm.raise", "mode": "add", "ease": "inOut", "keys": [[0.0, 0.0], [0.55, -1.8], [1.1, 0.0], [1.65, 2.0], [2.2, 0.0]]},
            {"track": "spine.bend", "mode": "add", "ease": "inOut", "keys": [[0.0, 0.0], [1.1, 1.4], [2.2, 0.0]]},
        ],
    ))

    emit("fps_fists_punch.motion.json", None, spec_doc(
        "fps_fists_punch", "FPS_Fists_Punch",
        "Crisp bare-knuckle right cross punch driving forward from vertical guard with full knuckle rotation.",
        duration=0.48, loop=False, anchor="./fps_fists_ready.pose.json",
        marks={"start": 0.0, "strike": 0.16, "recover": 0.28, "end": 0.48},
        events=[{"time": 0.08, "name": "SwingStart"}, {"time": 0.16, "name": "Hit"}],
        camera_impulses=[{"time": 0.16, "pitchDeg": -0.8, "yawDeg": -1.4, "rollDeg": 1.4, "fovKickDeg": 1.1, "decaySec": 0.14}],
        layers=[
            {"track": "R.arm.raise", "mode": "add", "keys": [[0.0, 0.0, "anticipation"], [0.08, -4.0, "whipIn"], [0.16, 18.0, "snapOut"], [0.28, 6.0, "backOut"], [0.48, 0.0]]},
            {"track": "R.arm.direction", "mode": "add", "keys": [[0.0, 0.0, "anticipation"], [0.08, -8.0, "whipIn"], [0.16, 20.0, "snapOut"], [0.48, 0.0]]},
            {"track": "R.elbow.bend", "mode": "add", "keys": [[0.0, 0.0, "anticipation"], [0.08, 12.0, "whipIn"], [0.16, -64.0, "snapOut"], [0.28, -18.0, "backOut"], [0.48, 0.0]]},
            {"track": "R.forearm.turn", "mode": "add", "keys": [[0.0, 0.0], [0.16, -42.0, "snapOut"], [0.48, 0.0]]},
            {"track": "spine.twist", "mode": "add", "keys": [[0.0, 0.0], [0.08, -8.0], [0.16, 20.0, "snapOut"], [0.48, 0.0]]},
            {"track": "head.turn", "mode": "add", "keys": [[0.0, 0.0], [0.08, 8.0], [0.16, -20.0, "snapOut"], [0.48, 0.0]]},
        ],
    ))

    # --- MELEE EQUIP & WALK ---
    emit("fps_melee_equip.motion.json", "cavalry_sabre_1840", spec_doc(
        "fps_melee_equip", "FPS_Melee_Equip",
        "Brisk weapon draw rising cleanly from lower hip into edge-forward melee guard.",
        duration=0.40, loop=False, anchor="./fps_sword_ready.pose.json",
        marks={"start": 0.0, "strike": 0.24, "recover": 0.34, "end": 0.40},
        layers=[{
            "weaponIk": "R", "mode": "add", "leadWith": "cuttingEdge",
            "keys": [
                {"t": 0.00, "pos": [10, -24, -0.06], "aim": [16, -28], "edgeDir": [0, 0, 1], "ease": "out"},
                {"t": 0.24, "pos": [-1, 3, 0.02], "aim": [-2, 4], "edgeDir": [0, 0, 1], "ease": "backOut"},
                {"t": 0.40, "pos": [0, 0, 0], "aim": [0, 0], "edgeDir": [0, 0, 1]},
            ],
        }],
    ))

    emit("fps_melee_walk.motion.json", "cavalry_sabre_1840", spec_doc(
        "fps_melee_walk", "FPS_Melee_Walk",
        "Loop-exact figure-8 stride bob keeping melee cutting edge forward and crosshair clear.",
        duration=0.80, loop=True, anchor="./fps_sword_ready.pose.json",
        layers=[{
            "weaponIk": "R", "mode": "add", "leadWith": "cuttingEdge",
            "keys": [
                {"t": 0.00, "pos": [0.0, 0.0, 0.0], "aim": [0.0, 0.0], "edgeDir": [0, 0, 1], "ease": "inOut"},
                {"t": 0.20, "pos": [2.2, -1.8, 0.008], "aim": [-1.2, -1.5], "edgeDir": [0, 0, 1], "ease": "inOut"},
                {"t": 0.40, "pos": [0.0, 1.0, 0.0], "aim": [0.0, 1.0], "edgeDir": [0, 0, 1], "ease": "inOut"},
                {"t": 0.60, "pos": [-2.2, -1.8, -0.006], "aim": [1.2, -1.5], "edgeDir": [0, 0, 1], "ease": "inOut"},
                {"t": 0.80, "pos": [0.0, 0.0, 0.0], "aim": [0.0, 0.0], "edgeDir": [0, 0, 1]},
            ],
        }],
    ))

    # --- PISTOLS & REVOLVERS ---
    emit("fps_pistol_idle.motion.json", "flintlock_pistol", spec_doc(
        "fps_pistol_idle", "FPS_Pistol_Idle",
        "19th-century pistol & revolver ready aim aligned to crosshair with calm breathing sway.",
        duration=2.4, loop=True, anchor="./fps_pistol_ready.pose.json",
        layers=[{
            "weaponIk": "R", "mode": "add",
            "keys": [
                {"t": 0.0, "pos": [0.0, 0.0, 0.0], "aim": [0.0, 0.0], "rollDeg": 0.0, "ease": "inOut"},
                {"t": 0.6, "pos": [0.6, 0.7, 0.005], "aim": [-0.4, 0.5], "rollDeg": -0.6, "ease": "inOut"},
                {"t": 1.2, "pos": [0.0, 0.0, 0.0], "aim": [0.0, 0.0], "rollDeg": 0.0, "ease": "inOut"},
                {"t": 1.8, "pos": [-0.6, -0.7, -0.004], "aim": [0.4, -0.5], "rollDeg": 0.6, "ease": "inOut"},
                {"t": 2.4, "pos": [0.0, 0.0, 0.0], "aim": [0.0, 0.0], "rollDeg": 0.0},
            ],
        }],
    ))

    emit("fps_pistol_fire.motion.json", "flintlock_pistol", spec_doc(
        "fps_pistol_fire", "FPS_Pistol_Fire",
        "Black-powder pistol/revolver shot: trigger squeeze, sharp snapOut muzzle whip-kick, backOut settle, camera kick.",
        duration=0.56, loop=False, anchor="./fps_pistol_ready.pose.json",
        marks={"start": 0.0, "strike": 0.07, "recover": 0.28, "end": 0.56},
        events=[{"time": 0.07, "name": "Fire"}],
        camera_impulses=[{"time": 0.07, "pitchDeg": 2.1, "yawDeg": -0.4, "rollDeg": -0.8, "fovKickDeg": 1.1, "decaySec": 0.17}],
        layers=[
            {
                "weaponIk": "R", "mode": "add",
                "keys": [
                    {"t": 0.00, "pos": [0.0, 0.0, 0.0], "aim": [0.0, 0.0], "rollDeg": 0.0, "ease": "snapOut"},
                    {"t": 0.07, "pos": [1.0, 4.5, -0.045], "aim": [-1.2, 16.0], "rollDeg": -4.0, "ease": "backOut"},
                    {"t": 0.28, "pos": [-0.2, -0.6, 0.004], "aim": [0.2, -1.2], "rollDeg": 0.5, "ease": "out"},
                    {"t": 0.56, "pos": [0.0, 0.0, 0.0], "aim": [0.0, 0.0], "rollDeg": 0.0},
                ],
            },
            {"track": "R.hand.trigger", "mode": "set", "ease": "snapOut", "keys": [[0.0, 0.18], [0.05, 0.96], [0.20, 0.18], [0.56, 0.18]]},
        ],
    ))

    emit("fps_pistol_reload.motion.json", "flintlock_pistol", spec_doc(
        "fps_pistol_reload", "FPS_Pistol_Reload",
        "19th-century pistol/revolver reload cant: tilts 3/4 inward to display hammer, cylinder/lever, and ramrod.",
        duration=1.80, loop=False, anchor="./fps_pistol_ready.pose.json",
        marks={"start": 0.0, "strike": 0.90, "recover": 1.45, "end": 1.80},
        events=[{"time": 0.30, "name": "HalfCock"}, {"time": 0.90, "name": "RamOrCap"}, {"time": 1.50, "name": "Ready"}],
        layers=[
            {
                "weaponIk": "R", "mode": "add",
                "keys": [
                    {"t": 0.00, "pos": [0.0, 0.0, 0.0], "aim": [0.0, 0.0], "rollDeg": 0.0, "ease": "inOut"},
                    {"t": 0.34, "pos": [-5.0, 4.0, -0.04], "aim": [-14.0, 30.0], "rollDeg": -26.0, "ease": "inOut"},
                    {"t": 0.90, "pos": [-6.0, 6.0, -0.04], "aim": [-16.0, 34.0], "rollDeg": -30.0, "ease": "inOut"},
                    {"t": 1.38, "pos": [-4.0, 2.0, -0.03], "aim": [-10.0, 22.0], "rollDeg": -20.0, "ease": "backOut"},
                    {"t": 1.80, "pos": [0.0, 0.0, 0.0], "aim": [0.0, 0.0], "rollDeg": 0.0},
                ],
            },
            {"track": "L.arm.raise", "mode": "add", "keys": [[0.0, 0.0], [0.38, 56.0, "inOut"], [0.85, 62.0, "inOut"], [1.36, 54.0, "inOut"], [1.80, 0.0]]},
            {"track": "L.arm.direction", "mode": "add", "keys": [[0.0, 0.0], [0.38, 72.0, "inOut"], [0.85, 78.0, "inOut"], [1.36, 68.0, "inOut"], [1.80, 0.0]]},
            {"track": "L.elbow.bend", "mode": "add", "keys": [[0.0, 0.0], [0.38, 54.0, "inOut"], [0.85, 44.0, "inOut"], [1.36, 52.0, "inOut"], [1.80, 0.0]]},
            {"track": "L.forearm.turn", "mode": "add", "keys": [[0.0, 0.0], [0.38, -48.0, "inOut"], [1.36, -48.0, "inOut"], [1.80, 0.0]]},
            {"track": "L.hand.curl", "mode": "set", "keys": [[0.0, 0.52], [0.38, 0.94, "inOut"], [1.36, 0.92, "inOut"], [1.80, 0.52]]},
        ],
    ))

    # --- LONGARMS, CARBINES, MUSKETS, SHOTGUNS, BLUNDERBUSS ---
    emit("fps_rifle_idle.motion.json", "kentucky_rifle", spec_doc(
        "fps_rifle_idle", "FPS_Rifle_Idle",
        "Shouldered 19th-century longarm aim aligned to crosshair with locked 2H forend cradle and calm breathing.",
        duration=2.6, loop=True, anchor="./fps_rifle_ready.pose.json",
        layers=[{
            "weaponIk": "R", "mode": "add", "lockOffHand": True,
            "keys": [
                {"t": 0.00, "pos": [0.0, 0.0, 0.0], "aim": [0.0, 0.0], "rollDeg": 0.0, "ease": "inOut"},
                {"t": 0.65, "pos": [0.5, 0.6, 0.004], "aim": [-0.3, 0.4], "rollDeg": -0.5, "ease": "inOut"},
                {"t": 1.30, "pos": [0.0, 0.0, 0.0], "aim": [0.0, 0.0], "rollDeg": 0.0, "ease": "inOut"},
                {"t": 1.95, "pos": [-0.5, -0.6, -0.004], "aim": [0.3, -0.4], "rollDeg": 0.5, "ease": "inOut"},
                {"t": 2.60, "pos": [0.0, 0.0, 0.0], "aim": [0.0, 0.0], "rollDeg": 0.0},
            ],
        }],
    ))

    emit("fps_rifle_fire.motion.json", "kentucky_rifle", spec_doc(
        "fps_rifle_fire", "FPS_Rifle_Fire",
        "Crisp shouldered rifle/carbine recoil impulse with locked 2H forend, snapOut kick, and backOut settle.",
        duration=0.58, loop=False, anchor="./fps_rifle_ready.pose.json",
        marks={"start": 0.0, "strike": 0.07, "recover": 0.28, "end": 0.58},
        events=[{"time": 0.07, "name": "Fire"}],
        camera_impulses=[{"time": 0.07, "pitchDeg": 1.9, "yawDeg": -0.3, "rollDeg": -0.6, "fovKickDeg": 1.0, "decaySec": 0.16}],
        layers=[
            {
                "weaponIk": "R", "mode": "add", "lockOffHand": True,
                "keys": [
                    {"t": 0.00, "pos": [0.0, 0.0, 0.0], "aim": [0.0, 0.0], "rollDeg": 0.0, "ease": "snapOut"},
                    {"t": 0.07, "pos": [0.5, 2.8, -0.048], "aim": [-0.6, 6.8], "rollDeg": -2.4, "ease": "backOut"},
                    {"t": 0.28, "pos": [-0.1, -0.4, 0.003], "aim": [0.1, -0.8], "rollDeg": 0.3, "ease": "out"},
                    {"t": 0.58, "pos": [0.0, 0.0, 0.0], "aim": [0.0, 0.0], "rollDeg": 0.0},
                ],
            },
            {"track": "R.hand.trigger", "mode": "set", "ease": "snapOut", "keys": [[0.0, 0.20], [0.05, 0.96], [0.18, 0.20], [0.58, 0.20]]},
        ],
    ))

    emit("fps_heavy_longarm_fire.motion.json", "kentucky_rifle", spec_doc(
        "fps_heavy_longarm_fire", "FPS_HeavyLongarm_Fire",
        "Heavy black-powder musket, fowler, coach gun, and blunderbuss shoulder blast with deep kick and climb.",
        duration=0.72, loop=False, anchor="./fps_rifle_ready.pose.json",
        marks={"start": 0.0, "strike": 0.07, "recover": 0.36, "end": 0.72},
        events=[{"time": 0.07, "name": "Fire"}],
        camera_impulses=[{"time": 0.07, "pitchDeg": 3.0, "yawDeg": -0.6, "rollDeg": -1.2, "fovKickDeg": 1.6, "decaySec": 0.22}],
        layers=[
            {
                "weaponIk": "R", "mode": "add", "lockOffHand": True,
                "keys": [
                    {"t": 0.00, "pos": [0.0, 0.0, 0.0], "aim": [0.0, 0.0], "rollDeg": 0.0, "ease": "snapOut"},
                    {"t": 0.07, "pos": [0.8, 4.2, -0.062], "aim": [-1.2, 10.5], "rollDeg": -3.8, "ease": "backOut"},
                    {"t": 0.36, "pos": [-0.2, -0.6, 0.005], "aim": [0.2, -1.2], "rollDeg": 0.4, "ease": "out"},
                    {"t": 0.72, "pos": [0.0, 0.0, 0.0], "aim": [0.0, 0.0], "rollDeg": 0.0},
                ],
            },
            {"track": "R.hand.trigger", "mode": "set", "ease": "snapOut", "keys": [[0.0, 0.20], [0.05, 0.98], [0.24, 0.20], [0.72, 0.20]]},
        ],
    ))

    emit("fps_rifle_reload.motion.json", "kentucky_rifle", spec_doc(
        "fps_rifle_reload", "FPS_Rifle_Reload",
        "19th-century longarm reload cant: rolls cleanly 3/4 forward-up to display lock, breech block, and ramrod with zero lens blocking.",
        duration=2.10, loop=False, anchor="./fps_rifle_ready.pose.json",
        marks={"start": 0.0, "strike": 1.05, "recover": 1.65, "end": 2.10},
        events=[{"time": 0.35, "name": "HalfCock"}, {"time": 1.05, "name": "RamOrBreech"}, {"time": 1.75, "name": "Ready"}],
        layers=[{
            "weaponIk": "R", "mode": "add", "lockOffHand": True,
            "keys": [
                {"t": 0.00, "pos": [0.0, 0.0, 0.0], "aim": [0.0, 0.0], "rollDeg": 0.0, "ease": "inOut"},
                {"t": 0.38, "pos": [-2.5, -2.5, 0.04], "aim": [-8.0, 14.0], "rollDeg": -22.0, "ease": "inOut"},
                {"t": 1.05, "pos": [-3.0, -2.0, 0.05], "aim": [-10.0, 16.0], "rollDeg": -26.0, "ease": "inOut"},
                {"t": 1.65, "pos": [-1.5, -1.5, 0.02], "aim": [-5.0, 8.0], "rollDeg": -12.0, "ease": "backOut"},
                {"t": 2.10, "pos": [0.0, 0.0, 0.0], "aim": [0.0, 0.0], "rollDeg": 0.0},
            ],
        }],
    ))

    emit("fps_firearm_equip.motion.json", "kentucky_rifle", spec_doc(
        "fps_firearm_equip", "FPS_Firearm_Equip",
        "Brisk shoulder/draw presentation bringing firearm cleanly into crosshair ready aim.",
        duration=0.45, loop=False, anchor="./fps_rifle_ready.pose.json",
        marks={"start": 0.0, "strike": 0.28, "recover": 0.38, "end": 0.45},
        layers=[{
            "weaponIk": "R", "mode": "add", "lockOffHand": True,
            "keys": [
                {"t": 0.00, "pos": [3.0, -10.0, -0.02], "aim": [6.0, -12.0], "rollDeg": 8.0, "ease": "out"},
                {"t": 0.28, "pos": [-0.5, 1.5, 0.01], "aim": [-0.8, 2.0], "rollDeg": -1.5, "ease": "backOut"},
                {"t": 0.45, "pos": [0.0, 0.0, 0.0], "aim": [0.0, 0.0], "rollDeg": 0.0},
            ],
        }],
    ))

    return specs


def validate_one(studio: str, filename: str, archetype: str | None) -> dict:
    spec_path = FPS_DIR / filename
    cmd = [
        studio, "motion", "validate", str(spec_path),
        "--fps", "--fps-context", str(FPS_CTX),
        "--json",
    ]
    if archetype:
        cmd.extend([
            "--prop", str(HELD_DIR / f"{archetype}.glb"),
            "--weapon-rig", str(RIGS_DIR / f"{archetype}.weapon-rig.json"),
        ])
    else:
        cmd.extend(["--prop", "none"])
    res = subprocess.run(cmd, capture_output=True, text=True)
    try:
        data = json.loads(res.stdout)
        rep = data.get("report", data)
    except Exception:
        return {"file": filename, "ok": False, "err": (res.stderr or res.stdout)[:300]}

    wik = rep.get("weaponIk") if isinstance(rep.get("weaponIk"), dict) else {}
    fps_rep = rep.get("fpsReport") if isinstance(rep.get("fpsReport"), dict) else (data.get("fpsReport") if isinstance(data.get("fpsReport"), dict) else {})
    oht = fps_rep.get("offHandTracking") if isinstance(fps_rep.get("offHandTracking"), dict) else {}
    return {
        "file": filename,
        "ok": rep.get("ok", False),
        "errors": rep.get("errors", []),
        "warnings": rep.get("warnings", []),
        "posErrMm": wik.get("maxPosErrorMm"),
        "rotErrDeg": wik.get("maxRotErrorDeg"),
        "offErrMm": wik.get("maxOffHandPosErrorMm"),
        "slipMm": oht.get("maxSlipMm"),
        "minClearCm": fps_rep.get("minClearanceCm") or fps_rep.get("minClearanceM"),
    }


def main() -> None:
    ap = argparse.ArgumentParser(description=__doc__)
    ap.add_argument("--no-validate", action="store_true")
    ap.add_argument("--workers", type=int, default=6)
    args = ap.parse_args()

    specs = build_all_specs()
    print(f"Wrote 7 ready poses + {len(specs)} weaponIk FPS motion specs to {FPS_DIR}")

    if args.no_validate:
        return

    studio = find_studio()
    results = []
    with concurrent.futures.ThreadPoolExecutor(max_workers=max(1, args.workers)) as ex:
        futs = [ex.submit(validate_one, studio, fn, arch) for fn, arch in specs]
        for fut in concurrent.futures.as_completed(futs):
            results.append(fut.result())

    results.sort(key=lambda r: r["file"])
    bad = 0
    for r in results:
        st = "OK  " if r.get("ok") and not r.get("errors") else "FAIL"
        if st != "OK  ":
            bad += 1
        print(
            f"{st} {r['file']:34s} posErr={str(r.get('posErrMm')):>6s}mm "
            f"rotErr={str(r.get('rotErrDeg')):>5s}d offErr={str(r.get('offErrMm')):>6s}mm "
            f"slip={str(r.get('slipMm')):>5s}mm warn={len(r.get('warnings', []))} err={len(r.get('errors', []))}"
        )
        for e in r.get("errors", []):
            print(f"       ERR:  {e}")
        for w in r.get("warnings", []):
            print(f"       WARN: {w}")
    if bad:
        raise SystemExit(1)


if __name__ == "__main__":
    main()
