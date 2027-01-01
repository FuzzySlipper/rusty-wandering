#!/usr/bin/env python3
"""The Traveler's first-person clips: what each was traced from, what its spec asks for now, and the arms that play them.

    fps_clips.py bake                       Bakes every spec into content/game/held/parahuman-traveler.glb.
    fps_clips.py bake --check               Fails when the shipped arms were baked from other specs, or the game's marks are not theirs.
    fps_clips.py save CLIP --spec JSON      Takes an edited spec (the FPS Studio tab's Save), then bakes.
    fps_clips.py fit WEAPON                 Gives a new weapon, or one whose grip was solved again, its family's clips, then bakes.
    fps_clips.py body                       Exports the Traveler's body and coat again from its recipe, then bakes.

A spec in authoring/motion/fps holds the weapon's path as keys, seen from the eye. authoring/motion/fps/source holds the clip
each was traced from, with the spec as it was then. A bake is the source clip moved by whatever changed between the two
specs, so an untouched spec bakes its source exactly, fingers, reload and all. Never edit the source specs.

A weapon plays its own copy of a clip, `<clip>@<weapon>`, with its own grip and fingers, or else the plain one. One spec moves them
all. A new weapon belongs in held_families.py; `build_weapon_rigs.py` solves its grip, `fit` gives it its clips and
check_held_fit.py tests them.

The arms are on the first-person rig fp-view-68, rooted at the eye: see docs/motion/fps-authoring.md in asset-studio.

A spec with a `hold` belongs to that still pose. Saving the hold takes the spec's keys along: all of them (`"keys": "all"`,
what a gun does from its hold) or just those that stand in it (`"keys": "ends"`, a strike that starts and ends there).
"""

from __future__ import annotations

import argparse
import hashlib
import json
import os
import re
import shutil
import subprocess
import sys
import tempfile
from pathlib import Path

try:
    import numpy as np
except ImportError:  # `fps_clips.py bake --check` runs on machines without it.
    np = None

from arms_glb import put_clips, read_glb, write_glb
from held_families import FAMILIES, LONG_GUNS
from wrist_range import EXTENSION, FLEXION, RADIAL, ULNAR

ROOT = Path(__file__).resolve().parents[3]
SPECS = ROOT / "authoring/motion/fps"
SOURCE = SPECS / "source"
SOURCE_CLIPS = SOURCE / "arms.clips.glb"
ARMS = ROOT / "content/game/held/parahuman-traveler.glb"
RIGS = ROOT / "content/game/held/rigs"
RECIPE = ROOT / "authoring/assets/held/parahuman-traveler.json"
PEOPLE = ROOT / "content/game/people/parahuman"
# The exporter stands the body as this skeleton stands, so a new body meets the clips like the last one. Its eye is in the
# exporter's metres, from the floor.
STANCE = SOURCE / "body-stance.glb"
BODY_EYE = "-0.003,1.66,0.138"
CONTEXT = json.loads((ROOT / "authoring/motion/fps-context.json").read_text())
# A key stands in its hold when its grip is this near the hold's and its aim this near the hold's.
STANDS_M, STANDS_DEG = 0.003, 0.5
# Here the game says when each attack strikes and recovers, as shares of its clip. A bake keeps that on the specs' marks.
HELD_VIEW = ROOT / "src/CraftSurvive.Game/Modules/Combat/FirstPersonHeldView.cs"
MARK_WITHIN = 0.005


def studio() -> str:
    for path in (os.environ.get("STUDIO"), ROOT.parent / "asset-studio/bin/studio", shutil.which("studio"), Path.home() / "dev/asset-studio/bin/studio"):
        if path and os.access(path, os.X_OK):
            return str(path)
    raise SystemExit("No studio command: build asset-studio beside this repository, or set STUDIO to it.")


def specs(folder: Path = SPECS) -> dict[str, Path]:
    return {json.loads(p.read_text())["name"]: p for p in sorted(folder.glob("*.motion.json"))}


def layer(spec: dict) -> dict:
    return next(part for part in spec["layers"] if part.get("weaponIk") == "R" and part.get("mode", "set") == "set")


def rig_of(clip: str, spec: dict) -> Path:
    return RIGS / f"{clip.partition('@')[2] or spec['weapon']}.weapon-rig.json"


def run(*command: object) -> str:
    done = subprocess.run([str(c) for c in command], capture_output=True, text=True)
    if done.returncode:
        raise SystemExit(done.stderr.strip() or done.stdout.strip())
    return done.stdout.rstrip()


def rekeyed(jobs: list[dict]) -> tuple[tuple[dict, bytearray], str]:
    """The source clips as `jobs` (see `studio motion rekey`) change them, and what it says of them."""
    wrist = {"flexion": FLEXION, "extension": EXTENSION, "radial": RADIAL, "ulnar": ULNAR}
    with tempfile.TemporaryDirectory() as td:
        (Path(td) / "jobs.json").write_text(json.dumps([{"camera": CONTEXT["camera"], "wrist": wrist, **job} for job in jobs]))
        said = run(studio(), "motion", "rekey", "--clips-glb", SOURCE_CLIPS, "--jobs", f"{td}/jobs.json", "--out", f"{td}/clips.glb")
        return read_glb(Path(td) / "clips.glb"), said.rpartition("\n")[0]


def baked(now: dict[str, dict]) -> tuple[dict, bytearray]:
    """The shipped arms playing what the specs `now` ask for."""
    source, was = read_glb(SOURCE_CLIPS), {n: json.loads(p.read_text()) for n, p in specs(SOURCE).items()}
    names = [a["name"] for a in source[0]["animations"]]
    if lost := set(now) ^ set(was):
        raise SystemExit(f"These specs are in only one of {SPECS.name}/ and {SOURCE.name}/: {', '.join(sorted(lost))}")
    jobs = [{"clip": n, "sourceSpec": was[of], "spec": now[of], "weaponRig": str(rig_of(n, now[of]))}
            for n in names if (of := n.partition("@")[0]) in now and asks(now[of]) != asks(was[of])]
    packs = [source]
    if jobs:
        pack, said = rekeyed(jobs)
        print(said)
        packs.append(pack)
    g, data = put_clips(read_glb(ARMS), packs, names)
    g["asset"].setdefault("extras", {})["fpsClips"] = made_from(now)
    return g, data


def asks(spec: dict) -> str:
    return json.dumps([spec["duration"], layer(spec)], sort_keys=True)


# ---- Holds ------------------------------------------------------------------------------------------


def way(yaw: float, pitch: float) -> np.ndarray:
    """Right, up and ahead."""
    yaw, pitch = np.radians([yaw, pitch])
    return np.array([np.sin(yaw) * np.cos(pitch), np.sin(pitch), np.cos(yaw) * np.cos(pitch)])


def angles(v: np.ndarray) -> list[float]:
    v = v / np.linalg.norm(v)
    return [round(float(np.degrees(np.arctan2(v[0], v[2]))), 2), round(float(np.degrees(np.arcsin(np.clip(v[1], -1, 1)))), 2)]


def stance(key: dict) -> tuple[np.ndarray, np.ndarray]:
    """Where a key has the grip, and how the weapon is turned: its length, its edge and across both."""
    aim = way(*key["aim"])
    edge = np.array(key["edgeDir"], dtype=float)
    edge -= aim * (edge @ aim)
    edge /= np.linalg.norm(edge)
    return way(*key["pos"][:2]) * key["pos"][2], np.column_stack([aim, edge, np.cross(aim, edge)])


def stands(key: dict, hold: dict) -> bool:
    (a, turn_a), (b, turn_b) = stance(key), stance(hold)
    apart = np.degrees(np.arccos(np.clip((np.trace(turn_a.T @ turn_b) - 1) / 2, -1, 1)))
    return bool(np.linalg.norm(a - b) <= STANDS_M and apart <= STANDS_DEG)


def carried(key: dict, was: dict, now: dict) -> dict:
    """`key` moved as its hold moved from `was` to `now`."""
    (from_at, from_turn), (to_at, to_turn), (at, turn) = stance(was), stance(now), stance(key)
    move = to_turn @ from_turn.T
    at, turn = move @ (at - from_at) + to_at, move @ turn
    out = {**key, "pos": [*angles(at), round(float(np.linalg.norm(at)), 4)], "aim": angles(turn[:, 0]), "edgeDir": [round(float(c), 4) for c in turn[:, 1]]}
    for arm in ("forearm", "offForearm"):
        if arm in key:
            out[arm] = [round(float(c), 3) for c in move @ np.array(key[arm], dtype=float)]
    return out


POSE = ("pos", "aim", "edgeDir", "forearm", "offForearm")


def follow(hold: str, was: dict, now: dict, all_specs: dict[str, dict]) -> list[str]:
    """Takes the clips that belong to a hold along with it, in place. Names those it moved."""
    a, b = layer(was)["keys"][0], layer(now)["keys"][0]
    if all(a.get(k) == b.get(k) for k in POSE):
        return []
    moved = []
    for name, spec in all_specs.items():
        if (belongs := spec.get("hold")) and belongs["clip"] == hold:
            keys = layer(spec)["keys"]
            for i, key in enumerate(keys):
                if stands(key, a):
                    keys[i] = {**key, **{k: b[k] for k in POSE if k in key and k in b}}
                elif belongs["keys"] == "all":
                    keys[i] = carried(key, a, b)
            moved.append(name)
    return moved


# ---- Commands ---------------------------------------------------------------------------------------


def write_spec(path: Path, spec: dict) -> None:
    """Indented, with each key on a line of its own."""
    lines = []

    def flat(match: re.Match) -> str:
        lines.append(json.dumps(json.loads(match.group(0)), separators=(", ", ": ")))
        return lines[-1]

    text = json.dumps(spec, indent=2, ensure_ascii=False)
    path.write_text(re.sub(r"\{\s+\"(?:t|time)\": [^{}]*\}", flat, text) + "\n")


def marks_moved(was: dict, now: dict) -> dict:
    """The clip's marks, each at the same part of the swing when its keys were retimed."""
    old, new = ([0, *(k["t"] for k in layer(s)["keys"]), s["duration"]] for s in (was, now))
    if len(old) != len(new):
        old, new = [0, was["duration"]], [0, now["duration"]]
    return {m: round(float(np.interp(t, old, new)), 4) for m, t in now["marks"].items()}


def marks_told(now: dict[str, dict]) -> tuple[str, list[str]]:
    """The game's own code with every clip's marks as its spec has them, and the clips whose marks that changed."""
    changed = []

    def tell(found: re.Match) -> str:
        clip, strike, recover = found.group(2), float(found.group(4)), float(found.group(6))
        spec = now.get(clip, {})
        if not spec.get("marks"):
            return found.group(0)
        want = [spec["marks"][m] / spec["duration"] for m in ("strike", "recover")]
        if max(abs(strike - want[0]), abs(recover - want[1])) <= MARK_WITHIN:
            return found.group(0)
        changed.append(clip)
        return f"{found.group(1)}{clip}{found.group(3)}{want[0]:.3f}{found.group(5)}{want[1]:.3f}"

    code = re.sub(r'(new ArmClip\(")(\w+)(", new ClipMarks\(Start: 0f, Strike: )([\d.]+)(f, Recover: )([\d.]+)', tell, HELD_VIEW.read_text())
    return code, sorted(set(changed))


def made_from(now: dict[str, dict]) -> str:
    """A name for everything a bake comes from but the body."""
    parts = [SOURCE_CLIPS.read_bytes(), *(f"{n} {asks(s)}".encode() for d in (now, {n: json.loads(p.read_text()) for n, p in specs(SOURCE).items()}) for n, s in sorted(d.items()))]
    return hashlib.sha256(b"\n".join(parts)).hexdigest()[:16]


def current() -> dict[str, dict]:
    return {n: json.loads(p.read_text()) for n, p in specs().items()}


def ship(now: dict[str, dict], arms: tuple[dict, bytearray]) -> None:
    write_glb(ARMS, *arms)
    print(f"{ARMS.relative_to(ROOT)}: {len(arms[0]['animations'])} clips, {ARMS.stat().st_size / 1e6:.1f} MB")
    code, moved = marks_told(now)
    if moved:
        HELD_VIEW.write_text(code)
        print(f"Moved the strike and recover marks of {', '.join(moved)} in {HELD_VIEW.name}: build the game again")


def bake() -> None:
    now = current()
    ship(now, baked(now))


def check() -> None:
    now = current()
    problems = [f"{HELD_VIEW.name} has other marks for {c} than its spec: run authoring/tools/held/fps_clips.py bake" for c in marks_told(now)[1]]
    if read_glb(ARMS)[0]["asset"].get("extras", {}).get("fpsClips") != made_from(now):
        problems.append(f"{ARMS.relative_to(ROOT)} was not baked from these specs: run authoring/tools/held/fps_clips.py bake")
    if problems:
        raise SystemExit("\n".join(problems))
    print(f"the shipped arms play what their {len(now)} specs ask for")


def save(clip: str, text: str) -> None:
    paths, now = specs(), current()
    clip = clip.partition("@")[0]
    if clip not in now:
        raise SystemExit(f"{clip} has no spec")
    was, spec = now[clip], json.loads(text)
    if spec.get("name") != clip or not layer(spec)["keys"]:
        raise SystemExit(f"That is not a spec of {clip} with weapon keys")
    # The tab edits keys and times. The rest stays as the file has it.
    now[clip] = {**was, "duration": spec["duration"], "layers": spec["layers"]}
    if was.get("marks"):
        now[clip]["marks"] = marks_moved(was, now[clip])
    moved = follow(clip, was, now[clip], now)
    # Nothing is written unless everything bakes.
    arms = baked(now)
    for name in [clip, *moved]:
        write_spec(paths[name], now[name])
    ship(now, arms)
    if moved:
        print(f"Took along, as they belong to this hold: {', '.join(moved)}")


def fit(weapon: str) -> None:
    family = next((f for f in [*FAMILIES.values(), LONG_GUNS] if weapon in f), None)
    if not family or weapon == family[0]:
        raise SystemExit(f"{weapon} is {'the first of its family, whose clips the others follow' if family else 'in no family of held_families.py'}")
    lead, others = family[0], [w for w in family[1:] if w != weapon]
    source, was = read_glb(SOURCE_CLIPS), {n: json.loads(p.read_text()) for n, p in specs(SOURCE).items()}
    names = [a["name"] for a in source[0]["animations"]]
    # What most of the family has a copy of. The long guns share one grip, so only their aimed clips differ.
    clips = [c for c in was if sum(f"{c}@{w}" in names for w in others) * 2 > len(others)]
    pack, _ = rekeyed([{"clip": f"{c}@{lead}" if f"{c}@{lead}" in names else c, "as": f"{c}@{weapon}", "sourceSpec": was[c], "spec": was[c],
                        "weaponRig": str(RIGS / f"{lead}.weapon-rig.json"), "refit": str(RIGS / f"{weapon}.weapon-rig.json")} for c in clips])
    made = [f"{c}@{weapon}" for c in clips]
    write_glb(SOURCE_CLIPS, *put_clips(source, [source, pack], [*names, *(n for n in made if n not in names)]))
    print(f"{weapon} holds {len(made)} clips as the {lead} does: {', '.join(clips)}")
    bake()


def body() -> None:
    from traveler_sleeves import finish_coat

    parahuman = next((p for kind in ("release", "debug") if os.access(p := ROOT.parent / f"rusty-parahuman/target/{kind}/parahuman", os.X_OK)), None)
    if not parahuman or not RECIPE.exists():
        raise SystemExit(f"This needs {RECIPE.relative_to(ROOT)} and the parahuman command, built in rusty-parahuman beside this repository.")
    with tempfile.TemporaryDirectory() as td:
        plain = Path(td) / "body.glb"
        run(parahuman, "export", PEOPLE / "base", RECIPE, plain, "--lod", "medium", "--headless", "--profile", "first-person",
            "--eye-clearance", "0.24", "--clip-pack", STANCE, "--overlay", PEOPLE / "overlay")
        g, data = read_glb(plain)
        finish_coat(g, data, json.loads(RECIPE.read_text()))
        write_glb(plain, g, data)
        run(studio(), "motion", "convert-rig", plain, "--rig", "fp-view-68", f"--eye-anchor={BODY_EYE}", "--out", ARMS)
    bake()


def main() -> None:
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    does = ap.add_subparsers(dest="does", required=True)
    does.add_parser("bake").add_argument("--check", action="store_true")
    one = does.add_parser("save")
    one.add_argument("clip")
    one.add_argument("--spec", required=True, help="the edited spec as JSON, or - to read it")
    does.add_parser("fit").add_argument("weapon")
    does.add_parser("body")
    args = ap.parse_args()
    if args.does == "bake":
        check() if args.check else bake()
    elif args.does == "fit":
        fit(args.weapon)
    elif args.does == "body":
        body()
    else:
        save(args.clip, sys.stdin.read() if args.spec == "-" else args.spec)


if __name__ == "__main__":
    main()
