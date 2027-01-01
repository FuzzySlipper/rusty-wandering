"""How far the Engine lets a first-person wrist bend (FirstPersonArms' `Limit`, with the `wrist` range of the arms' rig).

Where a clip bends a wrist further, the Engine first swings the elbow and then turns the hand back, so the weapon leaves
the place the clip put it. A clip has to stay in range for the game to draw what was baked."""

import json
import math
from pathlib import Path

RIG = Path(__file__).resolve().parents[3] / "content/game/held/parahuman-traveler.rig.json"
FLEXION, EXTENSION, RADIAL, ULNAR, ROLL, ELBOW = (
    json.loads(RIG.read_text())["wrist"][k] for k in ("flexion", "extension", "radial", "ulnar", "roll", "elbow"))
# An elbow nearer than this to the line from shoulder to wrist, in metres, bends no way in particular, so the forearm's roll says nothing.
STRAIGHT = 0.0005


def _sub(a, b):
    return [p - q for p, q in zip(a, b)]


def _dot(a, b):
    return sum(p * q for p, q in zip(a, b))


def _cross(a, b):
    return [a[1] * b[2] - a[2] * b[1], a[2] * b[0] - a[0] * b[2], a[0] * b[1] - a[1] * b[0]]


def _unit(a):
    n = math.sqrt(_dot(a, a))
    return [c / n for c in a]


def _off(a, axis):
    k = _dot(a, axis)
    return [c - k * x for c, x in zip(a, axis)]


def turned_back(shoulder, elbow, wrist, index, middle, little, left=False, swing_limit=ELBOW) -> float:
    """Degrees by which the Engine turns this hand back into range (0 when it draws the clip as it is).

    `index`, `middle` and `little` are the first joints of those fingers; all points are in one space."""
    side = -1 if left else 1
    y = _unit(_sub(middle, wrist))
    x = _unit(_off(_sub(index, little) if left else _sub(little, index), y))
    z = _cross(x, y)
    along = _unit(_sub(wrist, shoulder))
    arm = _sub(elbow, shoulder)
    reach, radius = _dot(arm, along), math.sqrt(_dot(_off(arm, along), _off(arm, along)))
    bend = _unit(_off(arm, along))
    across = _cross(along, bend)

    def past(swing: float) -> float:
        c, s = math.cos(math.radians(swing)), math.sin(math.radians(swing))
        b = [c * p + s * q for p, q in zip(bend, across)]
        fore = _unit(_sub(wrist, [o + reach * a + radius * p for o, a, p in zip(shoulder, along, b)]))
        fx, fy, fz = _dot(fore, x), _dot(fore, y), _dot(fore, z)
        flexion = math.degrees(math.atan2(fz, fy))
        ulnar = -math.degrees(math.asin(max(-1.0, min(1.0, fx * side))))
        inside, thumb = _off([-p for p in b], fore), _off([-side * p for p in x], fore)
        roll = math.degrees(math.atan2(_dot(_cross(inside, thumb), fore) * side, _dot(inside, thumb)))
        if radius < STRAIGHT:
            roll = 0.0
        return math.hypot(max(0, flexion - FLEXION) + max(0, -flexion - EXTENSION),
                          max(0, ulnar - ULNAR) + max(0, -ulnar - RADIAL), max(0, abs(roll) - ROLL))

    if swing_limit <= 0 or past(0) <= 0:
        return past(0)
    return min(past(sign * swing_limit * i / 12) for i in range(13) for sign in (1, -1))
