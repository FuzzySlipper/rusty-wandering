#!/usr/bin/env python3
"""HISTORICAL: do not rerun. The JSON specs in authoring/motion/fps/ are the source now and have been
re-keyed since; running this overwrites them with the old holds and swings.

Generate Wandering Years 19th-century firearm FPS motion specs under authoring/motion/fps/.

Firearm bank (8 clips):
  - FPS_Pistol_Idle       : One-hand duelist/frontier pistol & revolver ready aim (index finger on trigger)
  - FPS_Pistol_Fire       : Crisp trigger squeeze -> black-powder whip-kick muzzle climb -> steady recovery
  - FPS_Pistol_Reload     : Inward 3/4 cant to inspect/cap/ram pistol or load revolver cylinder & lever
  - FPS_Rifle_Idle        : Shouldered longarm / carbine stance paired with live left-hand forend cradle IK
  - FPS_Rifle_Fire        : Crisp shoulder kickback and fast front-sight re-centering (rifles & carbines)
  - FPS_HeavyLongarm_Fire : Deep shoulder punch & muzzle climb (muskets, fowler, coach gun, blunderbuss)
  - FPS_Rifle_Reload      : Dramatic 3/4 inward cant & slight muzzle-up tilt showing lock, ramrod, or breech
  - FPS_Firearm_Equip     : Clean low-port raise into shouldered/aimed readiness

All specs target `parahuman-mpfb-123-v1`, validate cleanly with `studio motion validate --fps`,
and bake onto `content/game/held/parahuman-traveler.glb` via `export-parahuman-arms.py`.
"""

from __future__ import annotations

import json
from pathlib import Path

REPO_ROOT = Path(__file__).resolve().parents[3]
OUT_DIR = REPO_ROOT / "authoring" / "motion" / "fps"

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


def merge_stance(pose: dict[str, float]) -> dict[str, float]:
    out = dict(BASE_LEFT_ARM)
    out.update(pose)
    return out


# 1. PISTOL / REVOLVER / DERRINGER — Extended 19th-century frontier one-hand ready aim
# Right arm extends forward-right with straight wrist & index finger poised on the trigger.
PISTOL_READY = merge_stance({
    "spine.bend": 2.0,
    "spine.lean": 0.0,
    "spine.twist": -4.0,
    "R.shrug": -5.0,
    "R.shoulder.reach": 16.0,
    "R.arm.raise": 64.0,
    "R.arm.direction": 72.0,
    "R.arm.twist": -6.0,
    "R.elbow.bend": 48.0,
    "R.forearm.turn": 6.0,
    "R.wrist.bend": -6.0,
    "R.wrist.tilt": -10.0,
    "R.hand.curl": 0.90,
    "R.hand.spread": -0.32,
    "R.hand.trigger": -0.45,
    "R.hand.thumb": 0.74,
})

# 2. RIFLE / MUSKET / CARBINE / COACH GUN / BLUNDERBUSS — Shouldered two-hand ready stance
# Right wrist tucked closer to shoulder pocket so the walnut buttstock seats solidly into the shoulder
# while the barrel points straight downrange and FirstPersonHeldView's OffAim IK cradles the forend.
RIFLE_READY = merge_stance({
    "spine.bend": 2.0,
    "spine.lean": 0.0,
    "spine.twist": 6.0,
    "R.shrug": -6.0,
    "R.shoulder.reach": 10.0,
    "R.arm.raise": 54.0,
    "R.arm.direction": 66.0,
    "R.arm.twist": -12.0,
    "R.elbow.bend": 78.0,
    "R.forearm.turn": 8.0,
    "R.wrist.bend": -10.0,
    "R.wrist.tilt": -8.0,
    "R.hand.curl": 0.88,
    "R.hand.spread": -0.30,
    "R.hand.trigger": -0.45,
    "R.hand.thumb": 0.70,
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


def main() -> None:
    OUT_DIR.mkdir(parents=True, exist_ok=True)
    written: list[Path] = []

    # 1. FPS_Pistol_Idle
    written.append(write_spec(
        "fps_pistol_idle",
        "FPS_Pistol_Idle",
        "19th-century one-hand duelist/frontier pistol & revolver ready aim with steady figure-8 sight breathing.",
        duration=2.4,
        loop=True,
        stance_values=PISTOL_READY,
        layers=[
            {"track": "R.arm.raise", "mode": "add", "ease": "inOut", "keys": [[0.0, 0.0], [0.6, 1.1], [1.2, 0.0], [1.8, -0.9], [2.4, 0.0]]},
            {"track": "R.arm.direction", "mode": "add", "ease": "inOut", "keys": [[0.0, 0.0], [0.6, -0.7], [1.2, 0.0], [1.8, 0.7], [2.4, 0.0]]},
            {"track": "R.wrist.tilt", "mode": "add", "ease": "inOut", "keys": [[0.0, 0.0], [0.6, 0.7], [1.2, 0.0], [1.8, -0.7], [2.4, 0.0]]},
            {"track": "spine.bend", "mode": "add", "ease": "inOut", "keys": [[0.0, 0.0], [1.2, 0.8], [2.4, 0.0]]},
        ],
    ))

    # 2. FPS_Pistol_Fire — Crisp trigger squeeze + sharp black-powder whip-kick climb
    written.append(write_spec(
        "fps_pistol_fire",
        "FPS_Pistol_Fire",
        "19th-century pistol & revolver firing recoil: trigger squeeze, sharp upward black-powder whip-kick, and calm sight settle.",
        duration=0.56,
        loop=False,
        stance_values=PISTOL_READY,
        marks={"start": 0.0, "strike": 0.07, "recover": 0.28, "end": 0.56},
        events=[{"time": 0.07, "name": "Fire"}],
        layers=[
            {"track": "R.hand.trigger", "mode": "set", "keys": [[0.0, -0.45, "linear"], [0.06, 0.68, "out"], [0.22, -0.45, "inOut"], [0.56, -0.45, "linear"]]},
            {"track": "R.arm.raise", "mode": "add", "keys": [
                [0.00, 0.0, "linear"], [0.06, -1.0, "in"], [0.13, 15.0, "out"], [0.28, 4.5, "inOut"], [0.42, -1.5, "inOut"], [0.56, 0.0, "inOut"]
            ]},
            {"track": "R.elbow.bend", "mode": "add", "keys": [
                [0.00, 0.0, "linear"], [0.06, 1.0, "in"], [0.13, 14.0, "out"], [0.28, 3.0, "inOut"], [0.56, 0.0, "inOut"]
            ]},
            {"track": "R.wrist.tilt", "mode": "add", "keys": [
                [0.00, 0.0, "linear"], [0.06, -1.5, "in"], [0.13, 28.0, "out"], [0.28, 6.0, "inOut"], [0.44, -2.5, "inOut"], [0.56, 0.0, "inOut"]
            ]},
            {"track": "R.forearm.turn", "mode": "add", "keys": [
                [0.00, 0.0, "linear"], [0.13, 8.0, "out"], [0.32, 2.0, "inOut"], [0.56, 0.0, "inOut"]
            ]},
            {"track": "spine.bend", "mode": "add", "keys": [
                [0.00, 0.0, "linear"], [0.13, -2.5, "out"], [0.56, 0.0, "inOut"]
            ]},
        ],
    ))

    # 3. FPS_Pistol_Reload — Cant inward 3/4 so lock, cylinder/loading lever, or ramrod reads crisply while left hand loads
    written.append(write_spec(
        "fps_pistol_reload",
        "FPS_Pistol_Reload",
        "19th-century pistol & revolver reload cant: tilts inward-up in 3/4 view to show hammer, cylinder/lever, or ramrod seating.",
        duration=1.80,
        loop=False,
        stance_values=PISTOL_READY,
        marks={"start": 0.0, "strike": 0.90, "recover": 1.45, "end": 1.80},
        events=[{"time": 0.30, "name": "HalfCock"}, {"time": 0.90, "name": "RamOrCap"}, {"time": 1.50, "name": "Ready"}],
        layers=[
            {"track": "R.arm.raise", "mode": "add", "keys": [
                [0.00, 0.0, "linear"], [0.32, -4.0, "inOut"], [0.90, -2.0, "inOut"], [1.36, -6.0, "inOut"], [1.80, 0.0, "inOut"]
            ]},
            {"track": "R.arm.direction", "mode": "add", "keys": [
                [0.00, 0.0, "linear"], [0.32, 16.0, "inOut"], [1.36, 16.0, "inOut"], [1.80, 0.0, "inOut"]
            ]},
            {"track": "R.elbow.bend", "mode": "add", "keys": [
                [0.00, 0.0, "linear"], [0.32, 24.0, "inOut"], [1.36, 22.0, "inOut"], [1.80, 0.0, "inOut"]
            ]},
            {"track": "R.forearm.turn", "mode": "add", "keys": [
                [0.00, 0.0, "linear"], [0.32, 38.0, "inOut"], [0.90, 42.0, "inOut"], [1.36, 34.0, "inOut"], [1.80, 0.0, "inOut"]
            ]},
            {"track": "R.wrist.tilt", "mode": "add", "keys": [
                [0.00, 0.0, "linear"], [0.32, 22.0, "inOut"], [0.90, 26.0, "inOut"], [1.36, 18.0, "inOut"], [1.80, 0.0, "inOut"]
            ]},
            # Left hand rises pronated in reload choreography right beside the pistol barrel/ramrod
            {"track": "L.arm.raise", "mode": "add", "keys": [
                [0.00, 0.0, "linear"], [0.38, 54.0, "inOut"], [0.75, 62.0, "inOut"], [1.05, 52.0, "inOut"], [1.38, 56.0, "inOut"], [1.80, 0.0, "inOut"]
            ]},
            {"track": "L.arm.direction", "mode": "add", "keys": [
                [0.00, 0.0, "linear"], [0.38, 76.0, "inOut"], [0.90, 82.0, "inOut"], [1.38, 72.0, "inOut"], [1.80, 0.0, "inOut"]
            ]},
            {"track": "L.elbow.bend", "mode": "add", "keys": [
                [0.00, 0.0, "linear"], [0.38, 38.0, "inOut"], [0.85, 32.0, "inOut"], [1.10, 42.0, "inOut"], [1.80, 0.0, "inOut"]
            ]},
            {"track": "L.forearm.turn", "mode": "add", "keys": [
                [0.00, 0.0, "linear"], [0.38, -52.0, "inOut"], [1.38, -52.0, "inOut"], [1.80, 0.0, "inOut"]
            ]},
            {"track": "L.hand.curl", "mode": "set", "keys": [
                [0.00, 0.42, "linear"], [0.38, 0.94, "inOut"], [1.38, 0.92, "inOut"], [1.80, 0.42, "inOut"]
            ]},
        ],
    ))

    # 4. FPS_Rifle_Idle — Shouldered longarm/carbine aim
    written.append(write_spec(
        "fps_rifle_idle",
        "FPS_Rifle_Idle",
        "19th-century shouldered rifle, musket, carbine, and fowler ready aim with calm breathing sway.",
        duration=2.6,
        loop=True,
        stance_values=RIFLE_READY,
        layers=[
            {"track": "R.arm.raise", "mode": "add", "ease": "inOut", "keys": [[0.0, 0.0], [0.65, 0.9], [1.3, 0.0], [1.95, -0.8], [2.6, 0.0]]},
            {"track": "R.arm.direction", "mode": "add", "ease": "inOut", "keys": [[0.0, 0.0], [0.65, -0.5], [1.3, 0.0], [1.95, 0.5], [2.6, 0.0]]},
            {"track": "R.wrist.tilt", "mode": "add", "ease": "inOut", "keys": [[0.0, 0.0], [0.65, 0.6], [1.3, 0.0], [1.95, -0.6], [2.6, 0.0]]},
            {"track": "spine.bend", "mode": "add", "ease": "inOut", "keys": [[0.0, 0.0], [1.3, 0.7], [2.6, 0.0]]},
        ],
    ))

    # 5. FPS_Rifle_Fire — Crisp rifle/carbine recoil into the shoulder
    written.append(write_spec(
        "fps_rifle_fire",
        "FPS_Rifle_Fire",
        "Crisp shouldered rifle & carbine recoil impulse with axial push-back, subtle climb, and steady sight recovery.",
        duration=0.58,
        loop=False,
        stance_values=RIFLE_READY,
        marks={"start": 0.0, "strike": 0.07, "recover": 0.28, "end": 0.58},
        events=[{"time": 0.07, "name": "Fire"}],
        layers=[
            {"track": "R.hand.trigger", "mode": "set", "keys": [[0.0, -0.45, "linear"], [0.06, 0.68, "out"], [0.22, -0.45, "inOut"], [0.58, -0.45, "linear"]]},
            {"track": "R.arm.raise", "mode": "add", "keys": [
                [0.00, 0.0, "linear"], [0.06, -0.8, "in"], [0.13, 10.5, "out"], [0.28, 3.0, "inOut"], [0.44, -1.2, "inOut"], [0.58, 0.0, "inOut"]
            ]},
            {"track": "R.elbow.bend", "mode": "add", "keys": [
                [0.00, 0.0, "linear"], [0.06, 1.0, "in"], [0.13, 13.0, "out"], [0.28, 4.0, "inOut"], [0.58, 0.0, "inOut"]
            ]},
            {"track": "R.wrist.tilt", "mode": "add", "keys": [
                [0.00, 0.0, "linear"], [0.13, 12.0, "out"], [0.30, 2.5, "inOut"], [0.46, -1.5, "inOut"], [0.58, 0.0, "inOut"]
            ]},
            {"track": "spine.bend", "mode": "add", "keys": [
                [0.00, 0.0, "linear"], [0.13, -3.2, "out"], [0.58, 0.0, "inOut"]
            ]},
            {"track": "spine.twist", "mode": "add", "keys": [
                [0.00, 0.0, "linear"], [0.13, -3.0, "out"], [0.58, 0.0, "inOut"]
            ]},
        ],
    ))

    # 6. FPS_HeavyLongarm_Fire — Deep musket, coach gun, fowler, and blunderbuss shoulder kick
    written.append(write_spec(
        "fps_heavy_longarm_fire",
        "FPS_HeavyLongarm_Fire",
        "Heavy black-powder musket, fowler, coach gun, and blunderbuss blast with deep shoulder punch and authoritative climb.",
        duration=0.72,
        loop=False,
        stance_values=RIFLE_READY,
        marks={"start": 0.0, "strike": 0.07, "recover": 0.36, "end": 0.72},
        events=[{"time": 0.07, "name": "Fire"}],
        layers=[
            {"track": "R.hand.trigger", "mode": "set", "keys": [[0.0, -0.45, "linear"], [0.06, 0.72, "out"], [0.24, -0.45, "inOut"], [0.72, -0.45, "linear"]]},
            {"track": "R.arm.raise", "mode": "add", "keys": [
                [0.00, 0.0, "linear"], [0.06, -1.0, "in"], [0.14, 17.5, "out"], [0.34, 6.0, "inOut"], [0.54, -2.0, "inOut"], [0.72, 0.0, "inOut"]
            ]},
            {"track": "R.elbow.bend", "mode": "add", "keys": [
                [0.00, 0.0, "linear"], [0.06, 1.5, "in"], [0.14, 19.0, "out"], [0.36, 6.5, "inOut"], [0.72, 0.0, "inOut"]
            ]},
            {"track": "R.wrist.tilt", "mode": "add", "keys": [
                [0.00, 0.0, "linear"], [0.14, 18.0, "out"], [0.36, 5.0, "inOut"], [0.56, -2.5, "inOut"], [0.72, 0.0, "inOut"]
            ]},
            {"track": "R.forearm.turn", "mode": "add", "keys": [
                [0.00, 0.0, "linear"], [0.14, 7.0, "out"], [0.40, 2.0, "inOut"], [0.72, 0.0, "inOut"]
            ]},
            {"track": "spine.bend", "mode": "add", "keys": [
                [0.00, 0.0, "linear"], [0.14, -5.0, "out"], [0.72, 0.0, "inOut"]
            ]},
            {"track": "spine.twist", "mode": "add", "keys": [
                [0.00, 0.0, "linear"], [0.14, -4.5, "out"], [0.72, 0.0, "inOut"]
            ]},
        ],
    ))

    # 7. FPS_Rifle_Reload — 3/4 inward cant & slight muzzle-up tilt showing lock, falling breech, cylinder, or ramrod
    written.append(write_spec(
        "fps_rifle_reload",
        "FPS_Rifle_Reload",
        "19th-century longarm reload cant: tilts rifle/musket/carbine inward-up to display hammer, breech/cylinder, and ramrod seating.",
        duration=2.10,
        loop=False,
        stance_values=RIFLE_READY,
        marks={"start": 0.0, "strike": 1.05, "recover": 1.65, "end": 2.10},
        events=[{"time": 0.35, "name": "HalfCock"}, {"time": 1.05, "name": "RamOrBreech"}, {"time": 1.70, "name": "Shoulder"}],
        layers=[
            {"track": "R.arm.raise", "mode": "add", "keys": [
                [0.00, 0.0, "linear"], [0.38, -2.0, "inOut"], [1.05, 0.0, "inOut"], [1.60, -2.0, "inOut"], [2.10, 0.0, "inOut"]
            ]},
            {"track": "R.arm.direction", "mode": "add", "keys": [
                [0.00, 0.0, "linear"], [0.38, 12.0, "inOut"], [1.60, 12.0, "inOut"], [2.10, 0.0, "inOut"]
            ]},
            {"track": "R.elbow.bend", "mode": "add", "keys": [
                [0.00, 0.0, "linear"], [0.38, -14.0, "inOut"], [1.05, -16.0, "inOut"], [1.60, -12.0, "inOut"], [2.10, 0.0, "inOut"]
            ]},
            {"track": "R.forearm.turn", "mode": "add", "keys": [
                [0.00, 0.0, "linear"], [0.38, 24.0, "inOut"], [1.05, 28.0, "inOut"], [1.60, 22.0, "inOut"], [2.10, 0.0, "inOut"]
            ]},
            {"track": "R.wrist.tilt", "mode": "add", "keys": [
                [0.00, 0.0, "linear"], [0.38, 14.0, "inOut"], [1.05, 18.0, "inOut"], [1.60, 12.0, "inOut"], [2.10, 0.0, "inOut"]
            ]},
            {"track": "spine.twist", "mode": "add", "keys": [
                [0.00, 0.0, "linear"], [0.38, 4.0, "inOut"], [1.60, 4.0, "inOut"], [2.10, 0.0, "inOut"]
            ]},
        ],
    ))

    # 8. FPS_Firearm_Equip — Low-port draw raise into aimed readiness
    written.append(write_spec(
        "fps_firearm_equip",
        "FPS_Firearm_Equip",
        "Clean low-port firearm draw raising smoothly from hip into ready aim.",
        duration=0.46,
        loop=False,
        stance_values=RIFLE_READY,
        marks={"start": 0.0, "strike": 0.30, "recover": 0.38, "end": 0.46},
        events=[{"time": 0.30, "name": "Ready"}],
        layers=[
            {"track": "R.arm.raise", "mode": "add", "keys": [
                [0.00, -28.0, "out"], [0.30, 3.0, "inOut"], [0.39, -0.8, "inOut"], [0.46, 0.0, "inOut"]
            ]},
            {"track": "R.arm.direction", "mode": "add", "keys": [
                [0.00, -14.0, "out"], [0.30, 2.0, "inOut"], [0.46, 0.0, "inOut"]
            ]},
            {"track": "R.wrist.tilt", "mode": "add", "keys": [
                [0.00, -22.0, "out"], [0.30, 3.0, "inOut"], [0.46, 0.0, "inOut"]
            ]},
        ],
    ))

    print(f"Wrote {len(written)} firearm FPS motion specs to {OUT_DIR}:")
    for p in written:
        print(f"  - {p.name}")


if __name__ == "__main__":
    main()
