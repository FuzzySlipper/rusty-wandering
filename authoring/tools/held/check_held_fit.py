#!/usr/bin/env python3
"""Checks that every held weapon fits the arm clips it plays in first person.

    python3 authoring/tools/held/check_held_fit.py [--arms ARMS.glb]

For each weapon, in the clips the game picks for it (its own `<clip>@<weapon>`, else the family's plain one):
  - its fingers are its own solved grip, not another weapon's;
  - a tool or blade is held at its grip, not further along the handle;
  - on two-handed tools and long guns the support hand is on the shaft, in the ready pose and through the strike;
  - no wrist bends so far that the Engine would turn the hand, and the weapon with it, off the clip;
  - a gun comes back to its hold after a shot;
  - the percussion rifle opens its support hand, clears the stock and closes on the same grip;
  - a pistol is held by its handle, not by its trigger guard;
  - no pistol's handle runs through the thumb that should cross over it;
  - an aimed pistol's sleeve stays out of the view;
  - a gun at the hip points loosely ahead with its muzzle low, not at the crosshair;
  - an aimed gun points down the view with its front sight on the middle of the view and draws cheekward from ready;
  - the camera's near plane never slices an aimed gun open, held still, cocked, or kicking, including moving hammers.

It reads the shipped GLB and the weapon rigs, needs only the standard library, and runs in scripts/check-product.sh.
"""

import argparse
import json
import math
import struct
from array import array
from bisect import bisect_left
from functools import lru_cache
from pathlib import Path

from held_families import FAMILIES, LONG_GUNS, STOCKED
from wrist_range import turned_back

ROOT = Path(__file__).resolve().parents[3]
HELD = ROOT / "content/game/held"
CLIPS = {
    "sword": ("FPS_Sword_Idle", "FPS_Sword_Slash", "FPS_Sword_Equip"),
    "knife": ("FPS_Knife_Idle", "FPS_Knife_Slash", "FPS_Knife_Equip"),
    "hatchet": ("FPS_Hatchet_Idle", "FPS_Hatchet_Chop", "FPS_Hatchet_Equip"),
    "heavy_tool": ("FPS_Pickaxe_Idle", "FPS_Pickaxe_Swing", "FPS_Pickaxe_Equip"),
    "spear": ("FPS_Spear_Idle", "FPS_Spear_Thrust", "FPS_Spear_Equip"),
    "pistol": ("FPS_Pistol_Idle", "FPS_Pistol_Fire", "FPS_Pistol_Ads", "FPS_Pistol_Ads_Fire", "FPS_Pistol_Reload"),
}
# What plays from each hold and comes back to it. A draw only comes to it.
HOLDS = {
    "FPS_Sword_Idle": ("FPS_Sword_Equip", "FPS_Sword_Slash"),
    "FPS_Knife_Idle": ("FPS_Knife_Equip", "FPS_Knife_Slash"),
    "FPS_Hatchet_Idle": ("FPS_Hatchet_Equip", "FPS_Hatchet_Chop"),
    "FPS_Pickaxe_Idle": ("FPS_Pickaxe_Equip", "FPS_Pickaxe_Swing"),
    "FPS_Spear_Idle": ("FPS_Spear_Equip", "FPS_Spear_Thrust"),
    "FPS_Pistol_Idle": ("FPS_Pistol_Fire", "FPS_Pistol_Reload"),
    "FPS_Pistol_Ads": ("FPS_Pistol_Ads_Fire",),
    "FPS_Rifle_Idle": ("FPS_Firearm_Equip", "FPS_Rifle_Fire", "FPS_HeavyLongarm_Fire", "FPS_Rifle_Reload", "FPS_Stocked_Reload"),
    "FPS_Rifle_Ads": ("FPS_Rifle_Ads_Fire", "FPS_HeavyLongarm_Ads_Fire"),
}
RIFLE_CLIPS = ("FPS_Rifle_Idle", "FPS_Rifle_Fire", "FPS_Rifle_Ads", "FPS_Rifle_Ads_Fire")

# The guns FirstPersonHeldView gives its HeavyLongarmProfile.
HEAVY_SHOTS = ("flintlock_musket", "rifled_musket", "double_barrel_fowler", "coach_gun", "brass_blunderbuss")
FPS = 60
FINGER_DEG = 3.0  # The index finger is left out: it works the trigger.
SHAFT_MM = 30.0  # From the middle of the closed fingers to the shaft's axis. The shafts' radius is about 22.
CRADLE_MM = 115.0  # An open hand under a fore-end: its knuckles hang below the wood.
SIGHT_TURN_DEG = 2.0
LONG_GUN_TIP_DEG = 4.0
FRONT_SIGHT_DEG = 0.5  # No crosshair shows while aiming, so the front sight has to be where the shot goes.
WRIST_DEG = 1.0
GRIP_MM = 45.0  # The fingers' middle from the grip point, along the handle.
SETTLE_MM = 5.0
SETTLE_DEG = 2.0
SHAKE_MM = 12.0  # How far a hand may be from midway between the frames beside it in a draw or reload, while it is ahead of the eye.
RELEASE_MM = 60.0  # A clear palm-width withdrawal, measured at the original hand-to-stock contact.
OPEN_DEG = 20.0  # The hand must open as well as leave the stock.
HANDLE_RAKE_DEG = 20.0  # A pistol's handle leaves the barrel by at least this much.
HANDLE_MM = 45.0  # From the middle of the three closed fingers' joints to the wood.
SLEEVE_TOP = 0.25  # An aimed pistol's sleeve stays in the bottom of the lower half of the view.
CUFF_M, SLEEVE_RADIUS_M = 0.05, 0.05
AIM_FOV_DEG = json.loads((ROOT / "authoring/motion/fps-context-pistol-aim.json").read_text())["camera"]["fovDeg"]
NEAR_M = 0.05  # PlayerConstants.CameraNearDistance: nearer than this the camera slices the gun open.
HIP_OFF_AXIS_DEG = 7.0  # A barrel nearer than this to the view's direction points at the crosshair. The shot is a raycast.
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


class Rig:
    def __init__(self, path):
        raw = path.read_bytes()
        size = struct.unpack("<I", raw[12:16])[0]
        self.gltf, self.data = json.loads(raw[20:20 + size]), raw[28 + size:]
        self.nodes = self.gltf["nodes"]
        self.by_name = {n["name"]: i for i, n in enumerate(self.nodes) if "name" in n}
        self.parent = {c: i for i, n in enumerate(self.nodes) for c in n.get("children", [])}
        self.clips, self.length = {}, {}
        for a in self.gltf["animations"]:
            tracks = [(c["target"], *(self.read(a["samplers"][c["sampler"]][k]) for k in ("input", "output"))) for c in a["channels"]]
            self.length[a["name"]] = max((times[-1] for _, times, _ in tracks), default=0.0)
            self.clips[a["name"]] = {(t["node"], t["path"]): (times, values) for t, times, values in tracks}

    def read(self, index):
        acc = self.gltf["accessors"][index]
        view = self.gltf["bufferViews"][acc["bufferView"]]
        start = view.get("byteOffset", 0) + acc.get("byteOffset", 0)
        width = {"SCALAR": 1, "VEC3": 3, "VEC4": 4, "MAT4": 16}[acc["type"]]
        values = array({5121: "B", 5123: "H", 5126: "f"}[acc["componentType"]])
        values.frombytes(self.data[start:start + values.itemsize * width * acc["count"]])
        return values

    def frames(self, clip):
        """How many frames the clip has at FPS. Its tracks have keys only where they bend, so frames are sampled."""
        return round(self.length[clip] * FPS) + 1

    def sample(self, clip, frame, node, path, rest):
        track = self.clips[clip].get((node, path))
        if track is None:
            return self.nodes[node].get(path, rest)
        times, values = track
        width, at = len(rest), min(frame / FPS, times[-1])
        i = max(1, min(bisect_left(times, at), len(times) - 1))
        if len(times) == 1:
            return values[:width]
        one, two = values[width * (i - 1):width * i], values[width * i:width * (i + 1)]
        share = min(1.0, max(0.0, (at - times[i - 1]) / (times[i] - times[i - 1])))
        if width == 4 and dot(one, two) < 0:
            two = [-c for c in two]
        return [p + (q - p) * share for p, q in zip(one, two)]

    def turn(self, clip, frame, node):
        return self.sample(clip, frame, node, "rotation", (0, 0, 0, 1))

    def place(self, clip, frame, name):
        return self.world(clip, frame, self.by_name[name])

    @lru_cache(maxsize=4096)
    def world(self, clip, frame, node):
        here = Place(self.sample(clip, frame, node, "translation", (0, 0, 0)), self.turn(clip, frame, node),
                     self.sample(clip, frame, node, "scale", (1, 1, 1)))
        return self.world(clip, frame, self.parent[node]).then(here) if node in self.parent else here


def degrees_apart(a, b):
    size = math.sqrt(dot(a, a) * dot(b, b))
    return math.degrees(2 * math.acos(min(1.0, abs(dot(a, b)) / size)))


def angle_between(a, b):
    """Degrees between two turns given as rows."""
    return math.degrees(math.acos(max(-1.0, min(1.0, (sum(dot(p, q) for p, q in zip(a, b)) - 1) / 2))))


def hammer_sweep(path):
    """Points swept out by the rigid hammers, from the gun's own clips.

    The mesh at bind pose does not include even the half-cock turn played at idle.
    Each hammer rotates about a fixed pivot. glTF stores its inverse bind matrix
    column first, taking a mesh point into the joint's local space.
    """
    gun = Rig(path)
    skins = gun.gltf.get("skins", [])
    if not skins:
        return
    skin = skins[0]
    matrices = gun.read(skin["inverseBindMatrices"])
    for joint, node in enumerate(skin["joints"]):
        name = gun.nodes[node]["name"]
        if name not in ("bone_hammer", "bone_hammer_l"):
            continue
        inv = matrices[16 * joint:16 * (joint + 1)]
        points = set()
        for prim in gun.gltf["meshes"][0]["primitives"]:
            attrs = prim["attributes"]
            positions = gun.read(attrs["POSITION"])
            for i, bone in enumerate(gun.read(attrs["JOINTS_0"])[::4]):
                if bone == joint:
                    p = positions[3 * i:3 * i + 3]
                    points.add(tuple(dot(inv[k:12:4], p) + inv[12 + k] for k in range(3)))
        turns = set()
        for clip in ("idle", "cock", "fire", "fire_left"):
            if clip not in gun.clips:
                continue
            for frame in range(gun.frames(clip)):
                turn = tuple(gun.turn(clip, frame, node))
                if turn not in turns:
                    turns.add(turn)
                    pose = gun.place(clip, frame, name)
                    yield name, clip, frame, [pose.point(p) for p in points]


def wood(path, all_parts=False):
    """The corners of every triangle of a gun's wooden stock, or of the whole gun."""
    raw = path.read_bytes()
    size = struct.unpack("<I", raw[12:16])[0]
    gltf, data = json.loads(raw[20:20 + size]), raw[28 + size:]

    def read(index, kind):
        acc = gltf["accessors"][index]
        start = gltf["bufferViews"][acc["bufferView"]].get("byteOffset", 0) + acc.get("byteOffset", 0)
        width = 3 if acc["type"] == "VEC3" else 1
        return struct.unpack_from(f"<{acc['count'] * width}{kind}", data, start)

    found = []
    for mesh in gltf["meshes"]:
        for prim in mesh["primitives"]:
            if all_parts or "hickory" in gltf["materials"][prim["material"]]["name"]:
                p = read(prim["attributes"]["POSITION"], "f")
                order = read(prim["indices"], "I" if gltf["accessors"][prim["indices"]]["componentType"] == 5125 else "H")
                corners = [p[3 * i:3 * i + 3] for i in order]
                found += zip(corners[::3], corners[1::3], corners[2::3])
    return found


def cross(a, b):
    return [a[1] * b[2] - a[2] * b[1], a[2] * b[0] - a[0] * b[2], a[0] * b[1] - a[1] * b[0]]


def crosses(start, end, triangles):
    """Whether the line between two points goes through any of the triangles."""
    way = sub(end, start)
    for a, b, c in triangles:
        one, two = sub(b, a), sub(c, a)
        h = cross(way, two)
        d = dot(one, h)
        if abs(d) < 1e-15:
            continue
        s = sub(start, a)
        u = dot(s, h) / d
        q = cross(s, one)
        v = dot(way, q) / d
        if u >= 0 and v >= 0 and u + v <= 1 and 0 <= dot(two, q) / d <= 1:
            return True
    return False


def sliced(corners, half, wide):
    """Whether a triangle, in the camera's metres right, up and ahead, crosses the near plane inside the view."""
    for a, b in zip(corners, corners[1:] + corners[:1]):
        if (a[2] - NEAR_M) * (b[2] - NEAR_M) < 0:
            u = (NEAR_M - a[2]) / (b[2] - a[2])
            if abs(a[0] + u * (b[0] - a[0])) < wide and abs(a[1] + u * (b[1] - a[1])) < half:
                return True
    return False


def sleeve_top(view, elbow, wrist):
    """How far up the lower half of the aimed view the sleeve reaches: 0 at its bottom edge, 1 at its middle."""
    half = math.tan(math.radians(AIM_FOV_DEG / 2))
    length, top = math.dist(elbow, wrist), 0.0
    for step in range(int((length - CUFF_M) / 0.01)):
        t = (CUFF_M + 0.01 * step) / length
        right, up, ahead = view([w + (e - w) * t for w, e in zip(wrist, elbow)])
        if ahead > 0.05 and abs(right) < 1.7778 * half * ahead:
            top = max(top, 1 + (up + SLEEVE_RADIUS_M) / (ahead * half))
    return top


def main():
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument("--arms", type=Path, default=HELD / "parahuman-traveler.glb")
    arms = Rig(ap.parse_args().arms)
    context = json.loads((ROOT / "authoring/motion/fps-context.json").read_text())
    rigs = {p.name.removesuffix(".weapon-rig.json"): json.loads(p.read_text()) for p in (HELD / "rigs").glob("*.weapon-rig.json")}
    problems = []

    def view(p):
        """A model point as the game's camera sees it: metres right, up and ahead. The arms are rooted at the eye."""
        return [-p[0], p[1], p[2]]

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
        if not clip.startswith("FPS_Rifle"):
            gun = clip.startswith("FPS_Pistol")
            held = arms.place(played, 0, "hand_r").then(socket)
            fingers = ("middle", "ring", "pinky") if gun else ("index", "middle", "ring", "pinky")  # A gun's is at the trigger.
            knuckles = [arms.place(played, 0, f"{f}_02_r").move for f in fingers]
            grip = rig["parts"]["primaryGrip"]
            axis = held.direction(grip["axis"])
            axis = [c / math.sqrt(dot(axis, axis)) for c in axis]
            away = sub([sum(k[i] for k in knuckles) / len(knuckles) for i in range(3)], held.point(grip["point"]))
            along = 1000 * dot(away, axis)
            if abs(along) > GRIP_MM:
                problems.append(f"{weapon} in {played}: the hand is {along:.0f} mm along the handle from its grip")
            if gun:
                rake = math.degrees(math.acos(min(1.0, abs(dot(grip["axis"], rig["parts"]["muzzle"]["dir"])))))
                if rake < HANDLE_RAKE_DEG:
                    problems.append(f"{weapon}: its grip runs along the barrel ({rake:.0f}° off it), not down the handle")
                stock = [[held.point(p) for p in t] for t in wood(HELD / f"{weapon}.glb")]
                thumb = [arms.place(played, 0, f"thumb_0{n}_r").move for n in (1, 2, 3)]
                if any(crosses(a, b, stock) for a, b in zip(thumb, thumb[1:])):
                    problems.append(f"{weapon} in {played}: the handle runs through the thumb")
                middle = [sum(k[i] for k in knuckles) / 3 for i in range(3)]
                off = 1000 * min(math.dist(middle, p) for t in stock for p in t)
                if off > HANDLE_MM:
                    problems.append(f"{weapon} in {played}: the closed fingers are {off:.0f} mm off the handle")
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
        if clip in ("FPS_Pistol_Idle", "FPS_Rifle_Idle"):
            muzzle, held = rig["parts"]["muzzle"], arms.place(played, 0, "hand_r").then(socket)
            barrel = sub(view(held.point([p + d for p, d in zip(muzzle["point"], muzzle["dir"])])), view(held.point(muzzle["point"])))
            off = math.degrees(math.acos(barrel[2] / math.sqrt(dot(barrel, barrel))))
            if off < HIP_OFF_AXIS_DEG:
                problems.append(f"{weapon} in {played}: the gun points at the crosshair ({off:.0f}° off it); drop its muzzle")
        if clip.endswith("_Ads"):
            held = arms.place(played, 0, "hand_r").then(socket)
            rear, front = (view(held.point(rig["parts"]["sights"][k])) for k in ("rear", "front"))
            line = sub(front, rear)
            pitch, yaw = (math.degrees(math.atan2(line[i], line[2])) for i in (1, 0))
            # A long gun tips up a little to bring its front sight to the centre from under the eye.
            if abs(yaw) > SIGHT_TURN_DEG or abs(pitch) > (SIGHT_TURN_DEG if clip.startswith("FPS_Pistol") else LONG_GUN_TIP_DEG):
                problems.append(f"{weapon} in {played}: the sight line points {pitch:.1f}° up and {yaw:.1f}° right")
            right, up = (math.degrees(math.atan2(front[i], front[2])) for i in (0, 1))
            if max(abs(right), abs(up)) > FRONT_SIGHT_DEG:
                problems.append(f"{weapon} in {played}: the front sight is {right:.1f}° right, {up:.1f}° up of the view's centre")
            if clip.startswith("FPS_Pistol"):
                top = sleeve_top(view, *(arms.place(played, 0, j).move for j in ("lowerarm_r", "hand_r")))
                if top > SLEEVE_TOP:
                    problems.append(f"{weapon} in {played}: the sleeve stands {100 * top:.0f}% up the lower half of the view")
                for name, p in (("rear", rear), ("front", front)):
                    right, up = (math.degrees(math.atan2(p[i], p[2])) for i in (0, 1))
                    if abs(right) > PISTOL_SIGHT_DEG / 3 or not -PISTOL_SIGHT_DEG < up < 0:
                        problems.append(f"{weapon} in {played}: the {name} sight is {right:.1f}° right, {up:.1f}° up of the crosshair")

    def settles(weapon, hold, clip):
        """A clip meets the weapon's hold, with both hands, where it leaves it and comes back."""
        held, played = (f"{c}@{weapon}" if f"{c}@{weapon}" in arms.clips else c for c in (hold, clip))
        if played not in arms.clips:
            problems.append(f"{weapon}: no clip {clip}")
            return
        if (held, played) in settled:
            return
        settled.add((held, played))
        last = arms.frames(played) - 1
        for name, frame in (("ends", last),) if clip.endswith("_Equip") else (("starts", 0), ("ends", last)):
            off = max(1000 * math.dist(arms.place(held, 0, h).move, arms.place(played, frame, h).move) for h in ("hand_r", "hand_l"))
            turn = max(angle_between(arms.place(held, 0, h).turn, arms.place(played, frame, h).turn) for h in ("hand_r", "hand_l"))
            if off > SETTLE_MM or turn > SETTLE_DEG:
                problems.append(f"{weapon}: {played} {name} {off:.0f} mm and {turn:.0f}° from {held}")
        if clip.endswith(("_Equip", "_Reload")):
            for h in ("hand_r", "hand_l"):
                path = [arms.place(played, f, h).move for f in range(last + 1)]
                jump, at = max(((1000 * math.dist(b, [(p + q) / 2 for p, q in zip(a, c)]), f)
                                for f, (a, b, c) in enumerate(zip(path, path[1:], path[2:]), 1) if view(b)[2] > 0), default=(0, 0))
                if jump > SHAKE_MM:
                    problems.append(f"{weapon}: {h} jumps {jump:.0f} mm in {played} at frame {at}")

    settled = set()
    for family, weapons in [*FAMILIES.items(), ("rifle", [*LONG_GUNS, STOCKED])]:
        mine = ("FPS_Rifle_Idle", "FPS_Rifle_Ads") if family == "rifle" else [c for c in CLIPS[family] if c in HOLDS]
        for weapon in weapons:
            for hold in mine:
                for clip in HOLDS[hold]:
                    others = {"FPS_Stocked_Reload": weapon != STOCKED, "FPS_Rifle_Reload": weapon == STOCKED}
                    if clip.endswith("_Fire") and family == "rifle":
                        others[clip] = ("Heavy" in clip) != (weapon in HEAVY_SHOTS)
                    if not others.get(clip):
                        settles(weapon, hold, clip)

    # The other long guns use the shared reload. Inspect this rifle's own
    # take and compare the two sockets in model space as the weapon moves.
    reload = "FPS_Rifle_Reload@percussion_rifle"
    rifle = rigs["percussion_rifle"]
    if reload not in arms.clips or not rifle.get("support"):
        problems.append("percussion_rifle: missing fitted support hand or release clip")
    else:
        support = rifle["support"]
        def contact(socket):
            mount = Place(socket["position"], socket["quaternion"], [socket.get("scale", 1)] * 3)
            return mount.point(rifle["parts"]["offHand"]["point"])

        left_contact = contact(support["handLocal"])
        right_contact = contact(rifle["socket"])
        fingers = support["fingerQuaternions"]
        distances, bends = [], []
        for f in range(arms.frames(reload)):
            left = arms.place(reload, f, "hand_l").point(left_contact)
            right = arms.place(reload, f, "hand_r").point(right_contact)
            distances.append(1000 * math.dist(left, right))
            bends.append({key: degrees_apart(arms.turn(reload, f, arms.by_name[key]), value)
                          for key, value in fingers.items()})
        for f in (0, -1):
            if distances[f] > SETTLE_MM or max(bends[f].values()) > FINGER_DEG:
                problems.append(f"{reload}: support hand misses its fitted grip at frame {f}")
        if not any(d >= RELEASE_MM and min(b["thumb_01_l"], b["middle_02_l"]) >= OPEN_DEG
                   for d, b in zip(distances, bends)):
            problems.append(f"{reload}: support hand never opens clear of the stock")
        for side in ("l", "r"):
            past = max(turned_back(*(arms.place(reload, f, f"{j}_{side}").move for j in
                                     ("upperarm", "lowerarm", "hand", "index_01", "middle_01", "pinky_01")),
                                   left=side == "l") for f in range(arms.frames(reload)))
            if past > WRIST_DEG:
                problems.append(f"{reload}: {side} wrist exceeds the playable range by {past:.1f}°")

    # An aimed gun is right under the eye: preserve cheekward draw-in from ready, and ensure neither the fixed body
    # nor any moving hammer (idle half-cock, full-cock, or firing through recoil) crosses the 50 mm near plane.
    for weapon, shot in [*((w, "FPS_Pistol_Ads_Fire") for w in FAMILIES["pistol"]),
                         *((w, "FPS_HeavyLongarm_Ads_Fire" if w in HEAVY_SHOTS else "FPS_Rifle_Ads_Fire") for w in [*LONG_GUNS, STOCKED])]:
        rig = rigs[weapon]
        socket = Place(rig["socket"]["position"], rig["socket"]["quaternion"], [rig["socket"].get("scale", 1)] * 3)
        gun = wood(HELD / f"{weapon}.glb", all_parts=True)
        vertices = {p for t in gun for p in t}
        hammers = list(hammer_sweep(HELD / f"{weapon}.glb"))
        ready_clip = "FPS_Pistol_Idle" if "Pistol" in shot else "FPS_Rifle_Idle"
        ads_clip = "FPS_Pistol_Ads" if "Pistol" in shot else "FPS_Rifle_Ads"
        if "Pistol" not in shot:
            ready_played = f"{ready_clip}@{weapon}" if f"{ready_clip}@{weapon}" in arms.clips else ready_clip
            ads_played = f"{ads_clip}@{weapon}" if f"{ads_clip}@{weapon}" in arms.clips else ads_clip
            rear_ready_z = view(arms.place(ready_played, 0, "hand_r").then(socket).point(rig["parts"]["sights"]["rear"]))[2]
            rear_ads_z = view(arms.place(ads_played, 0, "hand_r").then(socket).point(rig["parts"]["sights"]["rear"]))[2]
            if rear_ads_z >= rear_ready_z - 0.01:
                problems.append(f"{weapon}: ADS does not draw cheekward from ready (rear sight {1000 * rear_ready_z:.0f} mm -> {1000 * rear_ads_z:.0f} mm)")
        half = NEAR_M * math.tan(math.radians((AIM_FOV_DEG if "Pistol" in shot else context["camera"]["fovDeg"]) / 2))
        for clip in (ads_clip, shot):
            played = f"{clip}@{weapon}" if f"{clip}@{weapon}" in arms.clips else clip
            for frame in range(arms.frames(played)):
                held = arms.place(played, frame, "hand_r").then(socket)
                # Check moving hammer vertices across idle, cock, and fire poses.
                closest = min(((min(view(held.point(p))[2] for p in points), name, action, key)
                               for name, action, key, points in hammers), default=None)
                if closest and closest[0] < NEAR_M:
                    depth, name, action, key = closest
                    problems.append(f"{weapon} in {played} frame {frame}: {name} reaches {1000 * depth:.0f} mm "
                                    f"during {action} key {key}, inside the {1000 * NEAR_M:.0f} mm near plane")
                    break
                seen = {p: view(held.point(p)) for p in vertices}
                if any(sliced([seen[p] for p in t], half, half * context["camera"]["aspect"]) for t in gun):
                    problems.append(f"{weapon} in {played}: the camera's near plane slices the gun open in view at frame {frame}")
                    break

    checked = set()
    for family, weapons in FAMILIES.items():
        for weapon in weapons:
            checked.add(weapon)
            for clip in CLIPS[family]:
                check(weapon, clip, SHAFT_MM if family == "heavy_tool" else 0)
            if weapon != weapons[0]:
                problems += [f"{weapon}: has no {c}@{weapon}, so it would play the {weapons[0]}'s hands"
                             for c in CLIPS[family] if f"{c}@{weapon}" not in arms.clips]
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
