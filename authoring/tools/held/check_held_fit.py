#!/usr/bin/env python3
"""Checks that every held weapon fits the arm clips it plays in first person.

    python3 authoring/tools/held/check_held_fit.py [--arms ARMS.glb]

For each weapon, in the clips the game picks for it (its own `<clip>@<weapon>`, else the family's plain one):
  - its fingers are its own solved grip, not another weapon's;
  - a tool or blade is held at its grip, not further along the handle;
  - on two-handed tools and long guns the support hand is on the shaft, in the ready pose and through the strike;
  - no wrist bends so far that the Engine would turn the hand, and the weapon with it, off the clip;
  - a gun comes back to its hold after a shot;
  - an aimed gun points down the view with its sights just under the crosshair.

It reads the shipped GLB and the weapon rigs, needs only the standard library, and runs in scripts/check-product.sh.
"""

import argparse
import json
import math
import struct
from array import array
from pathlib import Path

from held_families import FAMILIES, LONG_GUNS, STOCKED
from wrist_range import turned_back

ROOT = Path(__file__).resolve().parents[3]
HELD = ROOT / "content/game/held"
CLIPS = {
    "sword": ("FPS_Sword_Idle", "FPS_Sword_Slash"),
    "knife": ("FPS_Knife_Idle", "FPS_Knife_Slash"),
    "hatchet": ("FPS_Hatchet_Idle", "FPS_Hatchet_Chop"),
    "heavy_tool": ("FPS_Pickaxe_Idle", "FPS_Pickaxe_Swing"),
    "spear": ("FPS_Spear_Idle", "FPS_Spear_Thrust"),
    "pistol": ("FPS_Pistol_Idle", "FPS_Pistol_Fire", "FPS_Pistol_Ads", "FPS_Pistol_Ads_Fire", "FPS_Pistol_Reload"),
}
RIFLE_CLIPS = ("FPS_Rifle_Idle", "FPS_Rifle_Fire", "FPS_Rifle_Ads", "FPS_Rifle_Ads_Fire")

FINGER_DEG = 3.0  # The index finger is left out: it works the trigger.
SHAFT_MM = 30.0  # From the middle of the closed fingers to the shaft's axis. The shafts' radius is about 22.
CRADLE_MM = 115.0  # An open hand under a fore-end: its knuckles hang below the wood.
SIGHT_TURN_DEG = 2.0
WRIST_DEG = 1.0
GRIP_MM = 45.0  # The fingers' middle from the grip point, along the handle.
SETTLE_MM = 5.0
PISTOL_SIGHT_DEG = 3.0  # How far each sight may sit from the crosshair.


def quat_turn(q):
    n = math.sqrt(sum(c * c for c in q))
    x, y, z, w = (c / n for c in q)
    return [[1 - 2 * (y * y + z * z), 2 * (x * y - z * w), 2 * (x * z + y * w)],
            [2 * (x * y + z * w), 1 - 2 * (x * x + z * z), 2 * (y * z - x * w)],
            [2 * (x * z - y * w), 2 * (y * z + x * w), 1 - 2 * (x * x + y * y)]]


def sub(a, b):
    return [p - q for p, q in zip(a, b)]


def dot(a, b):
    return sum(p * q for p, q in zip(a, b))


class Place:
    """A turn with scale, then a move."""

    def __init__(self, move=(0, 0, 0), quat=(0, 0, 0, 1), size=(1, 1, 1)):
        self.turn = [[c * s for c, s in zip(row, size)] for row in quat_turn(quat)]
        self.move = list(move)

    def direction(self, v):
        return [dot(row, v) for row in self.turn]

    def point(self, p):
        return [a + b for a, b in zip(self.direction(p), self.move)]

    def then(self, inner):
        out = Place()
        columns = list(zip(*inner.turn))
        out.turn = [[dot(row, c) for c in columns] for row in self.turn]
        out.move = self.point(inner.move)
        return out


class Arms:
    def __init__(self, path):
        raw = path.read_bytes()
        size = struct.unpack("<I", raw[12:16])[0]
        self.gltf, self.data = json.loads(raw[20:20 + size]), raw[28 + size:]
        self.nodes = self.gltf["nodes"]
        self.by_name = {n["name"]: i for i, n in enumerate(self.nodes) if "name" in n}
        self.parent = {c: i for i, n in enumerate(self.nodes) for c in n.get("children", [])}
        self.clips = {}
        for a in self.gltf["animations"]:
            self.clips[a["name"]] = {
                c["target"]["node"]: self.read(a["samplers"][c["sampler"]]["output"])
                for c in a["channels"] if c["target"]["path"] == "rotation"
            }

    def read(self, index):
        acc = self.gltf["accessors"][index]
        view = self.gltf["bufferViews"][acc["bufferView"]]
        start = view.get("byteOffset", 0) + acc.get("byteOffset", 0)
        return array("f", self.data[start:start + 16 * acc["count"]])

    def frames(self, clip):
        return max(len(t) // 4 for t in self.clips[clip].values())

    def turn(self, clip, frame, node):
        track = self.clips[clip].get(node)
        if track is None:
            return self.nodes[node].get("rotation", (0, 0, 0, 1))
        at = 4 * min(frame, len(track) // 4 - 1)
        return track[at:at + 4]

    def place(self, clip, frame, name):
        node, out = self.by_name[name], Place()
        while node is not None:
            n = self.nodes[node]
            out = Place(n.get("translation", (0, 0, 0)), self.turn(clip, frame, node), n.get("scale", (1, 1, 1))).then(out)
            node = self.parent.get(node)
        return out


def degrees_apart(a, b):
    size = math.sqrt(dot(a, a) * dot(b, b))
    return math.degrees(2 * math.acos(min(1.0, abs(dot(a, b)) / size)))


def main():
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument("--arms", type=Path, default=HELD / "parahuman-traveler.glb")
    arms = Arms(ap.parse_args().arms)
    context = json.loads((ROOT / "authoring/motion/fps-context.json").read_text())
    eye, offsets = context["camera"]["eyeAnchorM"], context["clipOffsets"]
    rigs = {p.name.removesuffix(".weapon-rig.json"): json.loads(p.read_text()) for p in (HELD / "rigs").glob("*.weapon-rig.json")}
    problems = []

    def view(clip, p):
        """A model point as the game's camera sees it: metres right, up and ahead."""
        right, up, ahead = offsets[max((k for k in offsets if clip.startswith(k)), key=len)]
        return [eye[0] - p[0] + right, p[1] - eye[1] + up, p[2] - eye[2] + ahead]

    def check(weapon, clip, support):
        played = f"{clip}@{weapon}" if f"{clip}@{weapon}" in arms.clips else clip
        if played not in arms.clips:
            problems.append(f"{weapon}: no clip {clip}")
            return
        rig = rigs[weapon]
        socket = Place(rig["socket"]["position"], rig["socket"]["quaternion"], [rig["socket"].get("scale", 1)] * 3)
        worst = max((degrees_apart(arms.turn(played, 0, arms.by_name[f]), q), f)
                    for f, q in rig["fingerQuaternions"].items() if not f.startswith("index"))
        if worst[0] > FINGER_DEG:
            problems.append(f"{weapon} in {played}: {worst[1]} is {worst[0]:.0f}° from the weapon's solved grip")
        if not clip.startswith(("FPS_Pistol", "FPS_Rifle")):
            held = arms.place(played, 0, "hand_r").then(socket)
            knuckles = [arms.place(played, 0, f"{f}_02_r").move for f in ("index", "middle", "ring", "pinky")]
            grip = rig["parts"]["primaryGrip"]
            axis = held.direction(grip["axis"])
            away = sub([sum(k[i] for k in knuckles) / 4 for i in range(3)], held.point(grip["point"]))
            along = 1000 * dot(away, axis) / math.sqrt(dot(axis, axis))
            if abs(along) > GRIP_MM:
                problems.append(f"{weapon} in {played}: the hand is {along:.0f} mm along the handle from its grip")
        for side in ("r", "l") if support == SHAFT_MM else ("r",):
            joints = ("upperarm", "lowerarm", "hand", "index_01", "middle_01", "pinky_01")
            past, at = max((turned_back(*(arms.place(played, f, f"{j}_{side}").move for j in joints), left=side == "l"), f)
                           for f in range(arms.frames(played)))
            if past > WRIST_DEG:
                hand = "right" if side == "r" else "support"
                problems.append(f"{weapon} in {played}: the {hand} wrist is {past:.0f}° past the Engine's range at frame {at}")
        if support:
            off, at = 0.0, 0
            for frame in range(arms.frames(played)):
                held = arms.place(played, frame, "hand_r").then(socket)
                knuckles = [arms.place(played, frame, f"{f}_02_l").move for f in ("index", "middle", "ring", "pinky")]
                middle = [sum(k[i] for k in knuckles) / 4 for i in range(3)]
                axis = held.direction(rig["offHandGrip"]["axis"])
                axis = [c / math.sqrt(dot(axis, axis)) for c in axis]
                away = sub(middle, held.point(rig["offHandGrip"]["center"]))
                along = dot(away, axis)
                away = 1000 * math.sqrt(max(0.0, dot(away, away) - along * along))
                if away > off:
                    off, at = away, frame
            if off > support:
                problems.append(f"{weapon} in {played}: the support hand is {off:.0f} mm off the shaft at frame {at}")
        if clip.endswith("_Ads"):
            held = arms.place(played, 0, "hand_r").then(socket)
            rear, front = (view(clip, held.point(rig["parts"]["sights"][k])) for k in ("rear", "front"))
            line = sub(front, rear)
            pitch, yaw = (math.degrees(math.atan2(line[i], line[2])) for i in (1, 0))
            if max(abs(pitch), abs(yaw)) > SIGHT_TURN_DEG:
                problems.append(f"{weapon} in {played}: the sight line points {pitch:.1f}° up and {yaw:.1f}° right")
            if clip.startswith("FPS_Pistol"):
                for name, p in (("rear", rear), ("front", front)):
                    right, up = (math.degrees(math.atan2(p[i], p[2])) for i in (0, 1))
                    if abs(right) > PISTOL_SIGHT_DEG / 3 or not -PISTOL_SIGHT_DEG < up < 0:
                        problems.append(f"{weapon} in {played}: the {name} sight is {right:.1f}° right, {up:.1f}° up of the crosshair")

    # A gun comes back to its hold after the shot.
    for ready, shots in (("FPS_Rifle_Idle", ("FPS_Rifle_Fire", "FPS_HeavyLongarm_Fire")),
                         ("FPS_Rifle_Ads", ("FPS_Rifle_Ads_Fire", "FPS_HeavyLongarm_Ads_Fire")),
                         ("FPS_Pistol_Idle", ("FPS_Pistol_Fire",)), ("FPS_Pistol_Ads", ("FPS_Pistol_Ads_Fire",))):
        for played in arms.clips:
            shot, _, weapon = played.partition("@")
            if shot in shots:
                base = f"{ready}@{weapon}" if weapon else ready
                last = arms.frames(played) - 1
                off = max(1000 * math.dist(arms.place(base, 0, h).move, arms.place(played, last, h).move) for h in ("hand_r", "hand_l"))
                if off > SETTLE_MM:
                    problems.append(f"{played}: ends {off:.0f} mm from {base}")

    checked = set()
    for family, weapons in FAMILIES.items():
        for weapon in weapons:
            checked.add(weapon)
            for clip in CLIPS[family]:
                check(weapon, clip, SHAFT_MM if family == "heavy_tool" else 0)
            if weapon != weapons[0]:
                problems += [f"{weapon}: has no {c}@{weapon}, so it would play the {weapons[0]}'s hands"
                             for c in CLIPS[family] if f"{c}@{weapon}" not in arms.clips]
            if family != "pistol":
                check(weapon, "FPS_Melee_Equip", 0)
    for weapon in [*LONG_GUNS, STOCKED]:
        checked.add(weapon)
        for clip in RIFLE_CLIPS:
            check(weapon, clip, CRADLE_MM)
    problems += [f"{w}: held in the right hand but in no family of held_families.py"
                 for w, rig in sorted(rigs.items()) if rig["side"] == "R" and w not in checked]

    for p in problems:
        print(p)
    print(f"{len(checked)} weapons checked, {len(problems)} problems")
    raise SystemExit(1 if problems else 0)


if __name__ == "__main__":
    main()
