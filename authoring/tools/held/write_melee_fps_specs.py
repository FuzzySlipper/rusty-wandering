#!/usr/bin/env python3
"""HISTORICAL: do not rerun. The JSON specs in authoring/motion/fps/ are the source now and have been
re-keyed since; running this overwrites them with the old holds and swings.

Generate Wandering Years melee & tool FPS motion specs under authoring/motion/fps/.

Pass 2 bank (15 clips):
  - grip (neutral 0.25 base for FirstPersonArms off-hand IK calibration)
  - FPS_Sword_Idle / FPS_Sword_Slash (sabre, cutlass, spadroon, sword bayonet)
  - FPS_Knife_Idle / FPS_Knife_Slash (bowie, dirk)
  - FPS_Hatchet_Idle / FPS_Hatchet_Chop (hatchet, felling axe, billhook, hammer, rock pick, handsaw, crowbar)
  - FPS_Pickaxe_Idle / FPS_Pickaxe_Swing (pickaxe, mattock, spade, splitting maul)
  - FPS_Spear_Idle / FPS_Spear_Thrust (boar spear, alpenstock, harbour gaff)
  - FPS_Fists_Idle / FPS_Fists_Punch (two-handed bare-knuckle frontier guard & right cross)
  - FPS_Melee_Equip (low-carry weapon draw with subtle settle)
  - FPS_Melee_Walk (two-step figure-8 melee locomotion bob)

All specs target `parahuman-mpfb-123-v1`, validate cleanly with `studio motion validate --fps`,
and bake onto the 57-joint MPFB2 first-person arms rig (`content/game/held/parahuman-traveler.glb`)
via `export-parahuman-arms.py`.
"""

from __future__ import annotations

import json
from pathlib import Path

REPO_ROOT = Path(__file__).resolve().parents[3]
OUT_DIR = REPO_ROOT / "authoring" / "motion" / "fps"

# Base left-arm low rest so the off-hand stays clear unless FirstPersonHeldView's OffAim IK raises it
# for an equipped lantern/utility OR two-handed shaft support on heavy tools & polearms.
BASE_LEFT_ARM = {
    "L.shrug": -6.0,
    "L.shoulder.reach": 4.0,
    "L.arm.raise": 14.0,
    "L.arm.direction": 22.0,
    "L.arm.twist": -6.0,
    "L.elbow.bend": 28.0,
    "L.forearm.turn": 14.0,
    "L.wrist.bend": -6.0,
    "L.wrist.tilt": 0.0,
    "L.hand.curl": 0.42,
    "L.hand.spread": -0.18,
    "L.hand.thumb": 0.35,
    "head.nod": 0.0,
    "head.tilt": 0.0,
    "head.turn": 0.0,
}


def merge_stance(right_pose: dict[str, float]) -> dict[str, float]:
    out = dict(BASE_LEFT_ARM)
    out.update(right_pose)
    return out


# 1. SWORD / SABRE / CUTLASS / SPADROON — 19th-century duelist guard
SWORD_READY = merge_stance({
    "spine.bend": 2.0,
    "spine.lean": 0.0,
    "spine.twist": -4.0,
    "R.shrug": -6.0,
    "R.shoulder.reach": 10.0,
    "R.arm.raise": 64.0,
    "R.arm.direction": 66.0,
    "R.arm.twist": -12.0,
    "R.elbow.bend": 74.0,
    "R.forearm.turn": 16.0,
    "R.wrist.bend": -8.0,
    "R.wrist.tilt": -14.0,
    "R.hand.curl": 0.96,
    "R.hand.spread": -0.34,
    "R.hand.thumb": 0.86,
})

# 2. KNIFE / BOWIE / DIRK — Nimble close-quarters guard, slightly closer & higher
KNIFE_READY = merge_stance({
    "spine.bend": 3.0,
    "spine.lean": 0.0,
    "spine.twist": -2.0,
    "R.shrug": -5.0,
    "R.shoulder.reach": 12.0,
    "R.arm.raise": 68.0,
    "R.arm.direction": 74.0,
    "R.arm.twist": -10.0,
    "R.elbow.bend": 82.0,
    "R.forearm.turn": 22.0,
    "R.wrist.bend": -10.0,
    "R.wrist.tilt": -18.0,
    "R.hand.curl": 0.98,
    "R.hand.spread": -0.36,
    "R.hand.thumb": 0.88,
})

# 3. HATCHET / AXE / HAMMER / TRADE TOOLS — Practical woodcraft carry, edge forward + 3/4 inward cant
HATCHET_READY = merge_stance({
    "spine.bend": 2.0,
    "spine.lean": 0.0,
    "spine.twist": -4.0,
    "R.shrug": -6.0,
    "R.shoulder.reach": 8.0,
    "R.arm.raise": 64.0,
    "R.arm.direction": 66.0,
    "R.arm.twist": -14.0,
    "R.elbow.bend": 78.0,
    "R.forearm.turn": 14.0,
    "R.wrist.bend": -6.0,
    "R.wrist.tilt": -10.0,
    "R.hand.curl": 0.96,
    "R.hand.spread": -0.32,
    "R.hand.thumb": 0.85,
})

# 4. PICKAXE / FELLING AXE / MATTOCK / SPADE / MAUL — Extended forward slightly so both hands frame cleanly
# with right hand higher on upper-right haft and left hand lower-left near butt (zero forearm lens blocking).
PICKAXE_READY = merge_stance({
    "spine.bend": 3.0,
    "spine.lean": -1.0,
    "spine.twist": -4.0,
    "R.shrug": -6.0,
    "R.shoulder.reach": 14.0,
    "R.arm.raise": 64.0,
    "R.arm.direction": 62.0,
    "R.arm.twist": -12.0,
    "R.elbow.bend": 62.0,
    "R.forearm.turn": -12.0,
    "R.wrist.bend": -6.0,
    "R.wrist.tilt": -10.0,
    "R.hand.curl": 0.96,
    "R.hand.spread": -0.32,
    "R.hand.thumb": 0.85,
})

# 5. SPEAR / ALPENSTOCK / GAFF — Extended couched hunting guard so both sleeves sit sleekly side-by-side
# without the left forearm filling the lens, aiming the spearhead cleanly toward center crosshair.
SPEAR_READY = merge_stance({
    "spine.bend": 3.0,
    "spine.lean": 0.0,
    "spine.twist": -6.0,
    "R.shrug": -6.0,
    "R.shoulder.reach": 16.0,
    "R.arm.raise": 56.0,
    "R.arm.direction": 58.0,
    "R.arm.twist": -8.0,
    "R.elbow.bend": 62.0,
    "R.forearm.turn": 16.0,
    "R.wrist.bend": -6.0,
    "R.wrist.tilt": -24.0,
    "R.hand.curl": 0.95,
    "R.hand.spread": -0.30,
    "R.hand.thumb": 0.84,
})

# 6. FISTS — 19th-century bare-knuckle frontier boxing guard: pronated forearms (negative forearm.turn!)
# so the backs of the fists & knuckles face forward-up rather than open supinated palms.
FISTS_READY = {
    "head.nod": 0.0,
    "head.tilt": 0.0,
    "head.turn": 0.0,
    "spine.bend": 4.0,
    "spine.lean": 0.0,
    "spine.twist": -6.0,
    "R.shrug": -4.0,
    "R.shoulder.reach": 16.0,
    "R.arm.raise": 60.0,
    "R.arm.direction": 68.0,
    "R.arm.twist": -10.0,
    "R.elbow.bend": 74.0,
    "R.forearm.turn": -48.0,
    "R.wrist.bend": 6.0,
    "R.wrist.tilt": -6.0,
    "R.hand.curl": 1.0,
    "R.hand.spread": -0.18,
    "R.hand.thumb": 0.96,
    "L.shrug": -4.0,
    "L.shoulder.reach": 20.0,
    "L.arm.raise": 64.0,
    "L.arm.direction": 62.0,
    "L.arm.twist": -8.0,
    "L.elbow.bend": 66.0,
    "L.forearm.turn": -46.0,
    "L.wrist.bend": 6.0,
    "L.wrist.tilt": -6.0,
    "L.hand.curl": 1.0,
    "L.hand.spread": -0.18,
    "L.hand.thumb": 0.96,
}


def write_spec(
    spec_id: str,
    name: str,
    description: str,
    duration: float,
    loop: bool,
    stance_values: dict[str, float],
    layers: list[dict],
    marks: dict[str, float] | None = None,
    events: list[dict] | None = None,
) -> Path:
    spec: dict = {
        "schema": "motion-spec/1",
        "rig": "parahuman-mpfb-123-v1",
        "id": spec_id,
        "name": name,
        "description": description,
        "fps": 30,
        "duration": duration,
        "loop": loop,
        "stance": {
            "from": "relaxed",
            "values": stance_values,
        },
        "layers": layers,
    }
    if marks:
        spec["marks"] = marks
    if events:
        spec["events"] = events
    path = OUT_DIR / f"{spec_id}.motion.json"
    path.write_text(json.dumps(spec, indent=2) + "\n", encoding="utf-8")
    return path


def breathing_layers(duration: float, amp_raise: float = 1.6, amp_dir: float = 1.0, amp_elbow: float = 1.8) -> list[dict]:
    q1 = round(duration * 0.25, 4)
    q2 = round(duration * 0.50, 4)
    q3 = round(duration * 0.75, 4)
    return [
        {"track": "R.arm.raise", "mode": "add", "ease": "inOut", "keys": [[0.0, 0.0], [q1, amp_raise], [q2, 0.0], [q3, -amp_raise * 0.85], [duration, 0.0]]},
        {"track": "R.arm.direction", "mode": "add", "ease": "inOut", "keys": [[0.0, 0.0], [q1, -amp_dir], [q2, 0.0], [q3, amp_dir], [duration, 0.0]]},
        {"track": "R.elbow.bend", "mode": "add", "ease": "inOut", "keys": [[0.0, 0.0], [q2, amp_elbow], [duration, 0.0]]},
        {"track": "R.wrist.tilt", "mode": "add", "ease": "inOut", "keys": [[0.0, 0.0], [q1, -1.2], [q2, 0.0], [q3, 1.2], [duration, 0.0]]},
        {"track": "spine.bend", "mode": "add", "ease": "inOut", "keys": [[0.0, 0.0], [q2, 1.0], [duration, 0.0]]},
    ]


def main() -> None:
    OUT_DIR.mkdir(parents=True, exist_ok=True)
    written: list[Path] = []

    # 0. Reference grip clip required by FirstPersonArms ArmRig.Clip ("grip")
    # Kept at neutral 0.25 curl to match parahuman-traveler.rig.json measured OffAim digit deltas.
    written.append(write_spec(
        "grip",
        "grip",
        "Neutral reference clip for FirstPersonArms rig calibration (off-hand IK base).",
        duration=1.0,
        loop=True,
        stance_values=merge_stance({
            "R.hand.curl": 0.25,
            "L.hand.curl": 0.25,
        }),
        layers=[
            {"track": "R.hand.curl", "mode": "set", "ease": "linear", "keys": [[0.0, 0.25], [1.0, 0.25]]},
            {"track": "L.hand.curl", "mode": "set", "ease": "linear", "keys": [[0.0, 0.25], [1.0, 0.25]]},
        ],
    ))

    # 1a. FPS_Sword_Idle
    written.append(write_spec(
        "fps_sword_idle",
        "FPS_Sword_Idle",
        "19th-century sabre/cutlass/spadroon first-person guard with closed leather-hilt grasp and calm breathing sway.",
        duration=2.4,
        loop=True,
        stance_values=SWORD_READY,
        layers=breathing_layers(2.4, amp_raise=1.6, amp_dir=1.1, amp_elbow=1.8),
    ))

    # 1b. FPS_Sword_Slash — Diagonal upper-right to center-left saber cleave (hand & blade stay framed at impact)
    written.append(write_spec(
        "fps_sword_slash",
        "FPS_Sword_Slash",
        "Crisp diagonal upper-right to center-left saber slash across the crosshair with edge alignment and spring settle.",
        duration=0.68,
        loop=False,
        stance_values=SWORD_READY,
        marks={"start": 0.0, "strike": 0.24, "recover": 0.42, "end": 0.68},
        events=[{"time": 0.14, "name": "SwingStart"}, {"time": 0.24, "name": "Hit"}, {"time": 0.42, "name": "Recover"}],
        layers=[
            {"track": "R.arm.raise", "mode": "add", "keys": [
                [0.00, 0.0, "linear"], [0.15, 24.0, "in"], [0.24, -2.0, "out"], [0.34, -10.0, "inOut"], [0.54, 2.0, "inOut"], [0.68, 0.0, "inOut"]
            ]},
            {"track": "R.arm.direction", "mode": "add", "keys": [
                [0.00, 0.0, "linear"], [0.15, -30.0, "in"], [0.24, 42.0, "out"], [0.34, 48.0, "inOut"], [0.54, -3.0, "inOut"], [0.68, 0.0, "inOut"]
            ]},
            {"track": "R.elbow.bend", "mode": "add", "keys": [
                [0.00, 0.0, "linear"], [0.15, 14.0, "in"], [0.24, -34.0, "out"], [0.34, -20.0, "inOut"], [0.68, 0.0, "inOut"]
            ]},
            {"track": "R.forearm.turn", "mode": "add", "keys": [
                [0.00, 0.0, "linear"], [0.15, -22.0, "in"], [0.24, 34.0, "out"], [0.34, 38.0, "inOut"], [0.68, 0.0, "inOut"]
            ]},
            {"track": "R.wrist.tilt", "mode": "add", "keys": [
                [0.00, 0.0, "linear"], [0.15, 16.0, "in"], [0.24, -20.0, "out"], [0.36, -14.0, "inOut"], [0.68, 0.0, "inOut"]
            ]},
            {"track": "spine.twist", "mode": "add", "keys": [
                [0.00, 0.0, "linear"], [0.15, -10.0, "in"], [0.24, 15.0, "out"], [0.36, 10.0, "inOut"], [0.68, 0.0, "inOut"]
            ]},
        ],
    ))

    # 2a. FPS_Knife_Idle
    written.append(write_spec(
        "fps_knife_idle",
        "FPS_Knife_Idle",
        "Tight close-quarters Bowie/dirk first-person guard with closed fist and nimble breathing sway.",
        duration=2.0,
        loop=True,
        stance_values=KNIFE_READY,
        layers=breathing_layers(2.0, amp_raise=1.3, amp_dir=0.9, amp_elbow=1.5),
    ))

    # 2b. FPS_Knife_Slash — Fast close-quarters diagonal slash
    written.append(write_spec(
        "fps_knife_slash",
        "FPS_Knife_Slash",
        "Fast snappy frontier knife diagonal slash across center with crisp wrist flick and rapid guard recovery.",
        duration=0.50,
        loop=False,
        stance_values=KNIFE_READY,
        marks={"start": 0.0, "strike": 0.16, "recover": 0.30, "end": 0.50},
        events=[{"time": 0.09, "name": "SwingStart"}, {"time": 0.16, "name": "Hit"}, {"time": 0.30, "name": "Recover"}],
        layers=[
            {"track": "R.arm.raise", "mode": "add", "keys": [
                [0.00, 0.0, "linear"], [0.10, 12.0, "in"], [0.17, -4.0, "out"], [0.25, -8.0, "inOut"], [0.50, 0.0, "inOut"]
            ]},
            {"track": "R.arm.direction", "mode": "add", "keys": [
                [0.00, 0.0, "linear"], [0.10, -22.0, "in"], [0.17, 38.0, "out"], [0.25, 42.0, "inOut"], [0.50, 0.0, "inOut"]
            ]},
            {"track": "R.elbow.bend", "mode": "add", "keys": [
                [0.00, 0.0, "linear"], [0.10, 12.0, "in"], [0.17, -32.0, "out"], [0.26, -16.0, "inOut"], [0.50, 0.0, "inOut"]
            ]},
            {"track": "R.forearm.turn", "mode": "add", "keys": [
                [0.00, 0.0, "linear"], [0.10, -16.0, "in"], [0.17, 32.0, "out"], [0.26, 28.0, "inOut"], [0.50, 0.0, "inOut"]
            ]},
            {"track": "R.wrist.tilt", "mode": "add", "keys": [
                [0.00, 0.0, "linear"], [0.10, 14.0, "in"], [0.17, -22.0, "out"], [0.50, 0.0, "inOut"]
            ]},
            {"track": "spine.twist", "mode": "add", "keys": [
                [0.00, 0.0, "linear"], [0.10, -6.0, "in"], [0.17, 12.0, "out"], [0.50, 0.0, "inOut"]
            ]},
        ],
    ))

    # 3a. FPS_Hatchet_Idle
    written.append(write_spec(
        "fps_hatchet_idle",
        "FPS_Hatchet_Idle",
        "Grounded woodcraft hatchet/axe/hammer carry with edge forward (3/4 cant), firm haft grasp, and subtle breathing.",
        duration=2.4,
        loop=True,
        stance_values=HATCHET_READY,
        layers=breathing_layers(2.4, amp_raise=1.5, amp_dir=0.8, amp_elbow=1.6),
    ))

    # 3b. FPS_Hatchet_Chop — Decisive high-right to center chopping hack (stays cleanly framed through impact)
    written.append(write_spec(
        "fps_hatchet_chop",
        "FPS_Hatchet_Chop",
        "Decisive overhead-right to center hatchet/axe chop with crisp forward wrist snap into the cut.",
        duration=0.66,
        loop=False,
        stance_values=HATCHET_READY,
        marks={"start": 0.0, "strike": 0.26, "recover": 0.42, "end": 0.66},
        events=[{"time": 0.15, "name": "SwingStart"}, {"time": 0.26, "name": "Hit"}, {"time": 0.42, "name": "Recover"}],
        layers=[
            {"track": "R.arm.raise", "mode": "add", "keys": [
                [0.00, 0.0, "linear"], [0.16, 30.0, "in"], [0.26, 2.0, "out"], [0.35, -8.0, "inOut"], [0.54, 2.0, "inOut"], [0.66, 0.0, "inOut"]
            ]},
            {"track": "R.arm.direction", "mode": "add", "keys": [
                [0.00, 0.0, "linear"], [0.16, -16.0, "in"], [0.26, 22.0, "out"], [0.35, 24.0, "inOut"], [0.66, 0.0, "inOut"]
            ]},
            {"track": "R.elbow.bend", "mode": "add", "keys": [
                [0.00, 0.0, "linear"], [0.16, 22.0, "in"], [0.26, -28.0, "out"], [0.36, -16.0, "inOut"], [0.66, 0.0, "inOut"]
            ]},
            {"track": "R.forearm.turn", "mode": "add", "keys": [
                [0.00, 0.0, "linear"], [0.16, -12.0, "in"], [0.26, 16.0, "out"], [0.36, 18.0, "inOut"], [0.66, 0.0, "inOut"]
            ]},
            {"track": "R.wrist.tilt", "mode": "add", "keys": [
                [0.00, 0.0, "linear"], [0.16, 22.0, "in"], [0.26, -28.0, "out"], [0.36, -20.0, "inOut"], [0.66, 0.0, "inOut"]
            ]},
            {"track": "spine.bend", "mode": "add", "keys": [
                [0.00, 0.0, "linear"], [0.16, -4.0, "in"], [0.26, 7.0, "out"], [0.66, 0.0, "inOut"]
            ]},
        ],
    ))

    # 4a. FPS_Pickaxe_Idle
    written.append(write_spec(
        "fps_pickaxe_idle",
        "FPS_Pickaxe_Idle",
        "Weighty mining pickaxe/mattock/maul first-person ready carry angled for two-hand off-hand support.",
        duration=2.6,
        loop=True,
        stance_values=PICKAXE_READY,
        layers=breathing_layers(2.6, amp_raise=1.4, amp_dir=0.7, amp_elbow=1.4),
    ))

    # 4b. FPS_Pickaxe_Swing — Heavy overhead mining strike
    written.append(write_spec(
        "fps_pickaxe_swing",
        "FPS_Pickaxe_Swing",
        "Deliberate high overhead pickaxe windup into a heavy downward mining strike with weighty hoist recovery.",
        duration=0.82,
        loop=False,
        stance_values=PICKAXE_READY,
        marks={"start": 0.0, "strike": 0.34, "recover": 0.52, "end": 0.82},
        events=[{"time": 0.20, "name": "SwingStart"}, {"time": 0.34, "name": "Hit"}, {"time": 0.52, "name": "Recover"}],
        layers=[
            {"track": "R.arm.raise", "mode": "add", "keys": [
                [0.00, 0.0, "linear"], [0.22, 36.0, "in"], [0.34, 0.0, "out"], [0.44, -10.0, "inOut"], [0.66, 2.5, "inOut"], [0.82, 0.0, "inOut"]
            ]},
            {"track": "R.arm.direction", "mode": "add", "keys": [
                [0.00, 0.0, "linear"], [0.22, -16.0, "in"], [0.34, 20.0, "out"], [0.44, 22.0, "inOut"], [0.82, 0.0, "inOut"]
            ]},
            {"track": "R.elbow.bend", "mode": "add", "keys": [
                [0.00, 0.0, "linear"], [0.22, 24.0, "in"], [0.34, -32.0, "out"], [0.46, -18.0, "inOut"], [0.82, 0.0, "inOut"]
            ]},
            {"track": "R.forearm.turn", "mode": "add", "keys": [
                [0.00, 0.0, "linear"], [0.22, -10.0, "in"], [0.34, 14.0, "out"], [0.82, 0.0, "inOut"]
            ]},
            {"track": "R.wrist.tilt", "mode": "add", "keys": [
                [0.00, 0.0, "linear"], [0.22, 24.0, "in"], [0.34, -30.0, "out"], [0.46, -22.0, "inOut"], [0.82, 0.0, "inOut"]
            ]},
            {"track": "spine.bend", "mode": "add", "keys": [
                [0.00, 0.0, "linear"], [0.22, -6.0, "in"], [0.34, 8.0, "out"], [0.82, 0.0, "inOut"]
            ]},
        ],
    ))

    # 5a. FPS_Spear_Idle
    written.append(write_spec(
        "fps_spear_idle",
        "FPS_Spear_Idle",
        "Couched forward-leveled boar spear / polearm hunting guard positioned for two-hand fore-shaft guide grip.",
        duration=2.5,
        loop=True,
        stance_values=SPEAR_READY,
        layers=breathing_layers(2.5, amp_raise=1.2, amp_dir=0.8, amp_elbow=1.5),
    ))

    # 5b. FPS_Spear_Thrust — Crisp chamber-back and straight-line forward lunge thrust
    written.append(write_spec(
        "fps_spear_thrust",
        "FPS_Spear_Thrust",
        "Linear spear thrust: elbow chambers straight back, then drives cleanly forward through the crosshair before retracting.",
        duration=0.62,
        loop=False,
        stance_values=SPEAR_READY,
        marks={"start": 0.0, "strike": 0.22, "recover": 0.38, "end": 0.62},
        events=[{"time": 0.12, "name": "SwingStart"}, {"time": 0.22, "name": "Hit"}, {"time": 0.38, "name": "Recover"}],
        layers=[
            {"track": "R.shoulder.reach", "mode": "add", "keys": [
                [0.00, 0.0, "linear"], [0.12, -12.0, "in"], [0.22, 22.0, "out"], [0.32, 18.0, "inOut"], [0.62, 0.0, "inOut"]
            ]},
            {"track": "R.arm.raise", "mode": "add", "keys": [
                [0.00, 0.0, "linear"], [0.12, -8.0, "in"], [0.22, 16.0, "out"], [0.32, 12.0, "inOut"], [0.62, 0.0, "inOut"]
            ]},
            {"track": "R.arm.direction", "mode": "add", "keys": [
                [0.00, 0.0, "linear"], [0.12, -10.0, "in"], [0.22, 14.0, "out"], [0.32, 12.0, "inOut"], [0.62, 0.0, "inOut"]
            ]},
            {"track": "R.elbow.bend", "mode": "add", "keys": [
                [0.00, 0.0, "linear"], [0.12, 20.0, "in"], [0.22, -56.0, "out"], [0.32, -46.0, "inOut"], [0.62, 0.0, "inOut"]
            ]},
            {"track": "R.wrist.tilt", "mode": "add", "keys": [
                [0.00, 0.0, "linear"], [0.12, 6.0, "in"], [0.22, -12.0, "out"], [0.62, 0.0, "inOut"]
            ]},
            {"track": "spine.twist", "mode": "add", "keys": [
                [0.00, 0.0, "linear"], [0.12, -8.0, "in"], [0.22, 14.0, "out"], [0.62, 0.0, "inOut"]
            ]},
        ],
    ))

    # 6a. FPS_Fists_Idle — Two-handed bare-knuckle frontier brawler guard
    written.append(write_spec(
        "fps_fists_idle",
        "FPS_Fists_Idle",
        "19th-century bare-knuckle brawler guard with both fists raised cleanly in lower-left and lower-right framing.",
        duration=2.2,
        loop=True,
        stance_values=FISTS_READY,
        layers=[
            {"track": "R.arm.raise", "mode": "add", "ease": "inOut", "keys": [[0.0, 0.0], [0.55, 2.2], [1.1, 0.0], [1.65, -1.8], [2.2, 0.0]]},
            {"track": "L.arm.raise", "mode": "add", "ease": "inOut", "keys": [[0.0, 0.0], [0.55, -1.6], [1.1, 0.0], [1.65, 2.0], [2.2, 0.0]]},
            {"track": "R.elbow.bend", "mode": "add", "ease": "inOut", "keys": [[0.0, 0.0], [1.1, 2.4], [2.2, 0.0]]},
            {"track": "L.elbow.bend", "mode": "add", "ease": "inOut", "keys": [[0.0, 0.0], [1.1, -2.0], [2.2, 0.0]]},
            {"track": "spine.bend", "mode": "add", "ease": "inOut", "keys": [[0.0, 0.0], [1.1, 1.4], [2.2, 0.0]]},
        ],
    ))

    # 6b. FPS_Fists_Punch — Crisp bare-knuckle right cross straight through crosshair
    written.append(write_spec(
        "fps_fists_punch",
        "FPS_Fists_Punch",
        "Snappy bare-knuckle right cross straight toward the crosshair with forearm pronation while left fist braces guard.",
        duration=0.48,
        loop=False,
        stance_values=FISTS_READY,
        marks={"start": 0.0, "strike": 0.16, "recover": 0.28, "end": 0.48},
        events=[{"time": 0.08, "name": "SwingStart"}, {"time": 0.16, "name": "Hit"}, {"time": 0.28, "name": "Recover"}],
        layers=[
            {"track": "R.shoulder.reach", "mode": "add", "keys": [
                [0.00, 0.0, "linear"], [0.08, -10.0, "in"], [0.16, 26.0, "out"], [0.24, 20.0, "inOut"], [0.48, 0.0, "inOut"]
            ]},
            {"track": "R.arm.raise", "mode": "add", "keys": [
                [0.00, 0.0, "linear"], [0.08, -4.0, "in"], [0.16, 16.0, "out"], [0.26, 10.0, "inOut"], [0.48, 0.0, "inOut"]
            ]},
            {"track": "R.arm.direction", "mode": "add", "keys": [
                [0.00, 0.0, "linear"], [0.08, -12.0, "in"], [0.16, 22.0, "out"], [0.26, 16.0, "inOut"], [0.48, 0.0, "inOut"]
            ]},
            {"track": "R.elbow.bend", "mode": "add", "keys": [
                [0.00, 0.0, "linear"], [0.08, 12.0, "in"], [0.16, -56.0, "out"], [0.26, -40.0, "inOut"], [0.48, 0.0, "inOut"]
            ]},
            {"track": "R.forearm.turn", "mode": "add", "keys": [
                [0.00, 0.0, "linear"], [0.08, 10.0, "in"], [0.16, -34.0, "out"], [0.26, -24.0, "inOut"], [0.48, 0.0, "inOut"]
            ]},
            # Left guard fist tucks protectively back during the right cross
            {"track": "L.arm.raise", "mode": "add", "keys": [
                [0.00, 0.0, "linear"], [0.16, -8.0, "out"], [0.48, 0.0, "inOut"]
            ]},
            {"track": "L.elbow.bend", "mode": "add", "keys": [
                [0.00, 0.0, "linear"], [0.16, 16.0, "out"], [0.48, 0.0, "inOut"]
            ]},
            {"track": "spine.twist", "mode": "add", "keys": [
                [0.00, 0.0, "linear"], [0.08, -10.0, "in"], [0.16, 22.0, "out"], [0.28, 14.0, "inOut"], [0.48, 0.0, "inOut"]
            ]},
        ],
    ))

    # 7. FPS_Melee_Equip — Snappy low-carry draw raise into ready guard
    written.append(write_spec(
        "fps_melee_equip",
        "FPS_Melee_Equip",
        "Snappy low-carry weapon draw raising smoothly from hip into ready guard with slight settle.",
        duration=0.42,
        loop=False,
        stance_values=SWORD_READY,
        marks={"start": 0.0, "strike": 0.28, "recover": 0.36, "end": 0.42},
        events=[{"time": 0.28, "name": "Ready"}],
        layers=[
            {"track": "R.arm.raise", "mode": "add", "keys": [
                [0.00, -34.0, "out"], [0.26, 4.0, "inOut"], [0.36, -1.0, "inOut"], [0.42, 0.0, "inOut"]
            ]},
            {"track": "R.arm.direction", "mode": "add", "keys": [
                [0.00, -18.0, "out"], [0.28, 3.0, "inOut"], [0.42, 0.0, "inOut"]
            ]},
            {"track": "R.elbow.bend", "mode": "add", "keys": [
                [0.00, -22.0, "out"], [0.28, 4.0, "inOut"], [0.42, 0.0, "inOut"]
            ]},
            {"track": "R.wrist.tilt", "mode": "add", "keys": [
                [0.00, -24.0, "out"], [0.28, 4.0, "inOut"], [0.42, 0.0, "inOut"]
            ]},
        ],
    ))

    # 8. FPS_Melee_Walk — Reusable two-step figure-8 melee locomotion bob
    written.append(write_spec(
        "fps_melee_walk",
        "FPS_Melee_Walk",
        "Two-step figure-8 first-person melee locomotion bob synchronized with brisk walking footfalls.",
        duration=0.84,
        loop=True,
        stance_values=SWORD_READY,
        layers=[
            {"track": "R.arm.raise", "mode": "add", "ease": "inOut", "keys": [[0.0, 1.4], [0.21, -3.4], [0.42, 1.6], [0.63, -3.4], [0.84, 1.4]]},
            {"track": "R.arm.direction", "mode": "add", "ease": "inOut", "keys": [[0.0, 0.0], [0.21, 2.8], [0.42, 0.0], [0.63, -2.8], [0.84, 0.0]]},
            {"track": "R.elbow.bend", "mode": "add", "ease": "inOut", "keys": [[0.0, 0.0], [0.21, 2.8], [0.42, -1.2], [0.63, 2.8], [0.84, 0.0]]},
            {"track": "R.forearm.turn", "mode": "add", "ease": "inOut", "keys": [[0.0, 0.0], [0.21, -3.6], [0.42, 0.0], [0.63, 3.6], [0.84, 0.0]]},
            {"track": "spine.twist", "mode": "add", "ease": "inOut", "keys": [[0.0, 0.0], [0.21, -2.0], [0.42, 0.0], [0.63, 2.0], [0.84, 0.0]]},
        ],
    ))

    print(f"Wrote {len(written)} FPS motion specs to {OUT_DIR}:")
    for p in written:
        print(f"  - {p.name}")


if __name__ == "__main__":
    main()
