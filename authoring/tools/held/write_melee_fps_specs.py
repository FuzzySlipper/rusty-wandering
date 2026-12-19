#!/usr/bin/env python3
"""Generate first-pass Wandering Years melee & tool FPS motion specs under authoring/motion/fps/.

Each archetype defines a shared ready stance (with a closed-fist hilt grip: R.hand.curl ~0.96,
R.hand.thumb ~0.86, R.hand.spread ~-0.34) plus paired looping Idle and one-shot Attack specs.
All specs target `parahuman-mpfb-123-v1` and bake cleanly onto the 57-joint MPFB2 first-person
arms rig (`content/game/held/parahuman-traveler.glb`) via `export-parahuman-arms.py`.

Every generated `.motion.json` file is directly editable in Asset Studio Hub's `FPS Studio` tab.
"""

from __future__ import annotations

import json
from pathlib import Path

REPO_ROOT = Path(__file__).resolve().parents[3]
OUT_DIR = REPO_ROOT / "authoring" / "motion" / "fps"

# Base left-arm low rest so the off-hand stays clear unless FirstPersonHeldView's OffAim IK raises it
# for an equipped lantern, torch, spyglass, or field utility.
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
# Forearm clearly framed in lower-right showing sleeve cuff + tight fist around grip.
# R.forearm.turn tilts cutting edge gently inward (~14 deg) for a heroic 3/4 silhouette read.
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
    "R.arm.raise": 63.0,
    "R.arm.direction": 62.0,
    "R.arm.twist": -14.0,
    "R.elbow.bend": 76.0,
    "R.forearm.turn": 12.0,
    "R.wrist.bend": -6.0,
    "R.wrist.tilt": -10.0,
    "R.hand.curl": 0.96,
    "R.hand.spread": -0.32,
    "R.hand.thumb": 0.85,
})

# 4. PICKAXE / MATTOCK / SPADE / MAUL — Weighty diagonal mining/digging carry
PICKAXE_READY = merge_stance({
    "spine.bend": 3.0,
    "spine.lean": -1.0,
    "spine.twist": -6.0,
    "R.shrug": -7.0,
    "R.shoulder.reach": 8.0,
    "R.arm.raise": 60.0,
    "R.arm.direction": 58.0,
    "R.arm.twist": -16.0,
    "R.elbow.bend": 78.0,
    "R.forearm.turn": 8.0,
    "R.wrist.bend": -4.0,
    "R.wrist.tilt": -12.0,
    "R.hand.curl": 0.96,
    "R.hand.spread": -0.32,
    "R.hand.thumb": 0.85,
})

# 5. SPEAR / ALPENSTOCK / GAFF — Couched forward-angled hunting guard (NOT vertical flagpole)
SPEAR_READY = merge_stance({
    "spine.bend": 3.0,
    "spine.lean": 0.0,
    "spine.twist": -8.0,
    "R.shrug": -6.0,
    "R.shoulder.reach": 6.0,
    "R.arm.raise": 56.0,
    "R.arm.direction": 64.0,
    "R.arm.twist": -8.0,
    "R.elbow.bend": 86.0,
    "R.forearm.turn": 20.0,
    "R.wrist.bend": -10.0,
    "R.wrist.tilt": -26.0,
    "R.hand.curl": 0.95,
    "R.hand.spread": -0.30,
    "R.hand.thumb": 0.84,
})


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

    # 1b. FPS_Sword_Slash — Diagonal upper-right to lower-left saber cleave
    written.append(write_spec(
        "fps_sword_slash",
        "FPS_Sword_Slash",
        "Crisp diagonal upper-right to lower-left saber slash across the crosshair with edge alignment and spring settle.",
        duration=0.68,
        loop=False,
        stance_values=SWORD_READY,
        marks={"start": 0.0, "strike": 0.24, "recover": 0.42, "end": 0.68},
        events=[{"time": 0.14, "name": "SwingStart"}, {"time": 0.24, "name": "Hit"}, {"time": 0.42, "name": "Recover"}],
        layers=[
            {"track": "R.arm.raise", "mode": "add", "keys": [
                [0.00, 0.0, "linear"], [0.15, 28.0, "in"], [0.24, -14.0, "out"], [0.34, -22.0, "inOut"], [0.54, 2.0, "inOut"], [0.68, 0.0, "inOut"]
            ]},
            {"track": "R.arm.direction", "mode": "add", "keys": [
                [0.00, 0.0, "linear"], [0.15, -34.0, "in"], [0.24, 46.0, "out"], [0.34, 54.0, "inOut"], [0.54, -3.0, "inOut"], [0.68, 0.0, "inOut"]
            ]},
            {"track": "R.elbow.bend", "mode": "add", "keys": [
                [0.00, 0.0, "linear"], [0.15, 16.0, "in"], [0.24, -40.0, "out"], [0.34, -24.0, "inOut"], [0.68, 0.0, "inOut"]
            ]},
            {"track": "R.forearm.turn", "mode": "add", "keys": [
                [0.00, 0.0, "linear"], [0.15, -24.0, "in"], [0.24, 38.0, "out"], [0.34, 42.0, "inOut"], [0.68, 0.0, "inOut"]
            ]},
            {"track": "R.wrist.tilt", "mode": "add", "keys": [
                [0.00, 0.0, "linear"], [0.15, 16.0, "in"], [0.24, -22.0, "out"], [0.36, -16.0, "inOut"], [0.68, 0.0, "inOut"]
            ]},
            {"track": "spine.twist", "mode": "add", "keys": [
                [0.00, 0.0, "linear"], [0.15, -10.0, "in"], [0.24, 16.0, "out"], [0.36, 12.0, "inOut"], [0.68, 0.0, "inOut"]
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
                [0.00, 0.0, "linear"], [0.10, 14.0, "in"], [0.17, -10.0, "out"], [0.25, -14.0, "inOut"], [0.50, 0.0, "inOut"]
            ]},
            {"track": "R.arm.direction", "mode": "add", "keys": [
                [0.00, 0.0, "linear"], [0.10, -24.0, "in"], [0.17, 42.0, "out"], [0.25, 46.0, "inOut"], [0.50, 0.0, "inOut"]
            ]},
            {"track": "R.elbow.bend", "mode": "add", "keys": [
                [0.00, 0.0, "linear"], [0.10, 14.0, "in"], [0.17, -36.0, "out"], [0.26, -18.0, "inOut"], [0.50, 0.0, "inOut"]
            ]},
            {"track": "R.forearm.turn", "mode": "add", "keys": [
                [0.00, 0.0, "linear"], [0.10, -18.0, "in"], [0.17, 36.0, "out"], [0.26, 32.0, "inOut"], [0.50, 0.0, "inOut"]
            ]},
            {"track": "R.wrist.tilt", "mode": "add", "keys": [
                [0.00, 0.0, "linear"], [0.10, 14.0, "in"], [0.17, -24.0, "out"], [0.50, 0.0, "inOut"]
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

    # 3b. FPS_Hatchet_Chop — Decisive high-right to center-down hacking chop
    written.append(write_spec(
        "fps_hatchet_chop",
        "FPS_Hatchet_Chop",
        "Decisive overhead-right to center-down hatchet/axe chop with crisp forward wrist snap into the cut.",
        duration=0.66,
        loop=False,
        stance_values=HATCHET_READY,
        marks={"start": 0.0, "strike": 0.26, "recover": 0.42, "end": 0.66},
        events=[{"time": 0.15, "name": "SwingStart"}, {"time": 0.26, "name": "Hit"}, {"time": 0.42, "name": "Recover"}],
        layers=[
            {"track": "R.arm.raise", "mode": "add", "keys": [
                [0.00, 0.0, "linear"], [0.16, 34.0, "in"], [0.26, -10.0, "out"], [0.35, -16.0, "inOut"], [0.54, 2.0, "inOut"], [0.66, 0.0, "inOut"]
            ]},
            {"track": "R.arm.direction", "mode": "add", "keys": [
                [0.00, 0.0, "linear"], [0.16, -18.0, "in"], [0.26, 24.0, "out"], [0.35, 28.0, "inOut"], [0.66, 0.0, "inOut"]
            ]},
            {"track": "R.elbow.bend", "mode": "add", "keys": [
                [0.00, 0.0, "linear"], [0.16, 24.0, "in"], [0.26, -34.0, "out"], [0.36, -18.0, "inOut"], [0.66, 0.0, "inOut"]
            ]},
            {"track": "R.forearm.turn", "mode": "add", "keys": [
                [0.00, 0.0, "linear"], [0.16, -12.0, "in"], [0.26, 16.0, "out"], [0.36, 18.0, "inOut"], [0.66, 0.0, "inOut"]
            ]},
            {"track": "R.wrist.tilt", "mode": "add", "keys": [
                [0.00, 0.0, "linear"], [0.16, 22.0, "in"], [0.26, -28.0, "out"], [0.36, -22.0, "inOut"], [0.66, 0.0, "inOut"]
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
        "Weighty mining pickaxe/mattock/maul first-person ready carry with solid closed haft grip.",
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
                [0.00, 0.0, "linear"], [0.22, 42.0, "in"], [0.34, -12.0, "out"], [0.44, -20.0, "inOut"], [0.66, 2.5, "inOut"], [0.82, 0.0, "inOut"]
            ]},
            {"track": "R.arm.direction", "mode": "add", "keys": [
                [0.00, 0.0, "linear"], [0.22, -16.0, "in"], [0.34, 22.0, "out"], [0.44, 24.0, "inOut"], [0.82, 0.0, "inOut"]
            ]},
            {"track": "R.elbow.bend", "mode": "add", "keys": [
                [0.00, 0.0, "linear"], [0.22, 28.0, "in"], [0.34, -38.0, "out"], [0.46, -20.0, "inOut"], [0.82, 0.0, "inOut"]
            ]},
            {"track": "R.forearm.turn", "mode": "add", "keys": [
                [0.00, 0.0, "linear"], [0.22, -10.0, "in"], [0.34, 14.0, "out"], [0.82, 0.0, "inOut"]
            ]},
            {"track": "R.wrist.tilt", "mode": "add", "keys": [
                [0.00, 0.0, "linear"], [0.22, 26.0, "in"], [0.34, -32.0, "out"], [0.46, -26.0, "inOut"], [0.82, 0.0, "inOut"]
            ]},
            {"track": "spine.bend", "mode": "add", "keys": [
                [0.00, 0.0, "linear"], [0.22, -6.0, "in"], [0.34, 9.0, "out"], [0.82, 0.0, "inOut"]
            ]},
        ],
    ))

    # 5a. FPS_Spear_Idle
    written.append(write_spec(
        "fps_spear_idle",
        "FPS_Spear_Idle",
        "Couched forward-leveled boar spear / polearm hunting guard with firm shaft grasp.",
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
                [0.00, 0.0, "linear"], [0.12, -10.0, "in"], [0.22, 18.0, "out"], [0.32, 14.0, "inOut"], [0.62, 0.0, "inOut"]
            ]},
            {"track": "R.arm.direction", "mode": "add", "keys": [
                [0.00, 0.0, "linear"], [0.12, -12.0, "in"], [0.22, 16.0, "out"], [0.32, 14.0, "inOut"], [0.62, 0.0, "inOut"]
            ]},
            {"track": "R.elbow.bend", "mode": "add", "keys": [
                [0.00, 0.0, "linear"], [0.12, 22.0, "in"], [0.22, -62.0, "out"], [0.32, -52.0, "inOut"], [0.62, 0.0, "inOut"]
            ]},
            {"track": "R.wrist.tilt", "mode": "add", "keys": [
                [0.00, 0.0, "linear"], [0.12, 6.0, "in"], [0.22, -14.0, "out"], [0.62, 0.0, "inOut"]
            ]},
            {"track": "spine.twist", "mode": "add", "keys": [
                [0.00, 0.0, "linear"], [0.12, -8.0, "in"], [0.22, 14.0, "out"], [0.62, 0.0, "inOut"]
            ]},
        ],
    ))

    print(f"Wrote {len(written)} FPS motion specs to {OUT_DIR}:")
    for p in written:
        print(f"  - {p.name}")


if __name__ == "__main__":
    main()
