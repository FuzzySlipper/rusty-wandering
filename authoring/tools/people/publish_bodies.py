#!/usr/bin/env python3
"""Transfer Studio's approved builds to the painted, settled game wardrobe.

Run with the Studio root. Requires numpy and scipy. The neutral geometry
stays intact and each approved body adds one named glTF morph target.
"""
import argparse
import json
import os
import struct
import subprocess
import tempfile
from pathlib import Path

import numpy as np
from scipy.ndimage import gaussian_filter, map_coordinates
from scipy.spatial import cKDTree

HERE = Path(__file__).resolve().parent
GAME = HERE.parents[2]
FITTED = GAME / "content/game/people/fitted"
TAIL = "wanderingBodyTargets"


def load(path):
    return json.loads(path.read_text())


def write(path, data):
    path.write_text(json.dumps(data, indent=2) + "\n")


class Mesh:
    """The Studio exports and fitted pieces are single-buffer, packed GLBs."""

    def __init__(self, path):
        raw = path.read_bytes()
        size = struct.unpack_from("<I", raw, 12)[0]
        self.doc = json.loads(raw[20:20 + size])
        self.data = bytearray(raw[28 + size:])

    def points(self, accessor):
        a = self.doc["accessors"][accessor]
        v = self.doc["bufferViews"][a["bufferView"]]
        offset = a.get("byteOffset", 0) + v.get("byteOffset", 0)
        return np.frombuffer(self.data, "<f4", a["count"] * 3, offset).reshape(-1, 3).copy()

    def skin(self):
        return self.points(self.doc["meshes"][0]["primitives"][0]["attributes"]["POSITION"])

    def append(self, delta):
        views, access = self.doc["bufferViews"], self.doc["accessors"]
        views.append(dict(buffer=0, byteOffset=len(self.data), byteLength=delta.nbytes, target=34962))
        self.data.extend(delta.tobytes())
        access.append(dict(bufferView=len(views) - 1, componentType=5126, count=len(delta),
                           type="VEC3", min=delta.min(axis=0).tolist(), max=delta.max(axis=0).tolist()))
        return {"POSITION": len(access) - 1}

    def fit(self, path, field, keys):
        doc = self.doc
        extras = doc.setdefault("extras", {})
        old = extras.get(TAIL)
        # Only discard our own final ranges. Otherwise a later mesh edit or
        # an unrelated authored expression could be lost on republishing.
        if old:
            if [len(self.data), len(doc["bufferViews"]), len(doc["accessors"])] != old["end"]:
                raise ValueError(f"{path} changed after body fitting. Re-export its neutral cut first.")
            size, views, access = old["start"]
            del self.data[size:]
            del doc["bufferViews"][views:]
            del doc["accessors"][access:]
        start = [len(self.data), len(doc["bufferViews"]), len(doc["accessors"])]
        targets = {}
        for mesh in doc["meshes"]:
            if not old and any(p.get("targets") for p in mesh["primitives"]):
                raise ValueError(f"{path} already has authored morphs. Keep it out of the clothing pass.")
            mesh.setdefault("extras", {})["targetNames"] = keys
            mesh["weights"] = [0] * len(keys)
            for part in mesh["primitives"]:
                source = part["attributes"]["POSITION"]
                if source not in targets:
                    targets[source] = [self.append(d) for d in field.sample(self.points(source))]
                part["targets"] = targets[source]
        extras[TAIL] = dict(start=start, end=[len(self.data), len(doc["bufferViews"]), len(doc["accessors"])])
        doc["buffers"][0]["byteLength"] = len(self.data)
        text = json.dumps(doc, separators=(",", ":")).encode()
        text += b" " * (-len(text) % 4)
        with path.open("wb") as out:
            out.write(struct.pack("<5I", 0x46546C67, 2, 28 + len(text) + len(self.data), len(text), 0x4E4F534A))
            out.write(text)
            out.write(struct.pack("<2I", len(self.data), 0x004E4942))
            out.write(self.data)


class Displacement:
    """A continuous bind-space offset shared by skin, cloth, straps and linings.

    Interpolate the differences between corresponding Studio vertices onto
    a 15 mm lattice. Smoothing across the lattice lets a loose coat follow
    the torso without tracing individual muscles or splitting at seams.
    """
    step = 0.015

    def __init__(self, neutral, shapes, stature):
        tree = cKDTree(neutral)
        self.origin = neutral.min(axis=0) - [0.04, 0.01, 0.22]
        limit = neutral.max(axis=0) + [0.04, 0.01, 0.07]
        dims = np.ceil((limit - self.origin) / self.step).astype(int) + 1
        grid = np.indices(dims).reshape(3, -1).T * self.step + self.origin
        distance, index = tree.query(grid, k=12, workers=3)
        weights = 1 / (distance ** 2 + 0.009 ** 2)
        weights /= weights.sum(axis=1, keepdims=True)
        # Retain the shared face seam and let the lower garment hang free.
        x, y, z = grid.T
        collar = np.clip((y / stature - .74) / .04, 0, 1) * np.clip((.145 - abs(x)) / .05, 0, 1)
        fade = np.clip((.26 - distance[:, 0]) / .18, 0, 1)
        influence = (1 - collar) * fade
        self.fields = []
        for shape in shapes:
            delta = shape - neutral
            values = np.einsum("ij,ijk->ki", weights, delta[index]) * influence
            field = gaussian_filter(values.reshape((3, *dims)).astype("<f4"), (0, 1, 1, 1))
            # Cloth falls from the widest part of the middle. Following skin
            # back underneath it would shrink a loose shirt against the belly.
            # Preserve the cut's existing folds and fade the added room out
            # across the thighs. Don't project the chest onto the waist.
            waist = int((.62 * stature - self.origin[1]) / self.step)
            forward = field[2, :, :waist, :]
            reach = np.maximum.accumulate(forward[:, ::-1, :], axis=1)[:, ::-1, :]
            hang = np.clip((y / stature - .355) / .115, 0, 1) * np.clip((z - .045) / .09, 0, 1)
            forward += (reach - forward) * hang.reshape(dims)[:, :waist, :]
            self.fields.append(field)

    def sample(self, positions):
        points = (positions - self.origin).T / self.step
        for field in self.fields:
            delta = np.stack([map_coordinates(axis, points, order=1, mode="nearest") for axis in field], axis=1)
            # Rounding sub-millimetre noise also keeps untouched vertices sparse.
            yield delta.round(4)


def pieces(frame):
    paths = {cut["mesh"] for cut in frame["outfits"]}
    for cut in frame["outfits"]:
        for kit in cut.get("kits", []):
            if kit.get("carry"):
                paths.add("gear/" + kit["carry"] + ".glb")
            if kit.get("neck"):
                paths.update("gear/" + f["id"] + "-" + kit["neck"] + ".glb" for f in frame["faces"])
                for wearer in frame.get("notables", []):
                    if wearer["cut"] == cut["id"] and wearer.get("kit") == kit["id"]:
                        paths.add("gear/" + wearer["id"] + "-" + kit["neck"] + ".glb")
    return sorted(paths)


def publish(studio, work, folder):
    library = load(GAME / "parahuman-bodies.json")
    frames = load(FITTED / "wardrobe.json")["frames"]
    plan = load(HERE / "wardrobe/plan.json")["bodies"]
    # Add the untouched references only to an isolated Studio project.
    refs = [frame["id"] + "-original" for frame in frames]
    write(work / "parahuman-bodies.json", {**library, "approved": library["approved"] + refs})
    subprocess.run([studio / "bin/studio", "parahuman", "bodies", "export",
                    "--project", work, "--out", folder, "--json"], check=True, stdout=subprocess.DEVNULL)
    entries = {e["key"]: e for e in load(folder / "index.json")["bodies"]}
    staged = work / "publish"
    (staged / "gear").mkdir(parents=True)
    roster = {}
    for frame, ref in zip(frames, refs):
        name = frame["id"]
        column = "man" if frame["gender"] == "male" else "woman"
        builds = [{"key": b[column], **{m: b[m] for m in ("urban", "mixed", "rural")}}
                  for b in plan["builds"] if b[column] in library["approved"]]
        keys = [b["key"] for b in builds]
        # A missing frame would leave residents with no body, and a different
        # reference skeleton would put the hands and feet outside their clothes.
        if not keys or any(entries[k]["frame"] != name for k in keys):
            raise ValueError(f"Check Body Library approvals and the build list for {name}.")
        print(name, " ".join(keys), flush=True)
        def skin(key):
            return Mesh(folder / entries[key]["mesh"]).skin()
        height = entries[ref]["statureM"]
        field = Displacement(skin(ref), map(skin, keys), height)
        paths = pieces(frame)
        for path in paths:
            Mesh(FITTED / path).fit(staged / path, field, keys)
        roster[name] = dict(statureM=height, centreCm=plan["frames"][name]["centreCm"], builds=builds)
        print(f"Prepared {len(paths)} painted pieces", flush=True)
    write(staged / "bodies.json", dict(frames=roster, heights=plan["heights"]))
    # Finish all Studio and geometry work before changing any shipped files.
    for path in [*staged.rglob("*.glb"), staged / "bodies.json"]:
        destination = FITTED / path.relative_to(staged)
        if not destination.exists() or path.read_bytes() != destination.read_bytes():
            os.replace(path, destination)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("studio", type=Path)
    parser.add_argument("--masters", type=Path, help="Keep the Studio exports for the Wardrobe preview pass.")
    args = parser.parse_args()
    scratch = GAME / ".runtime"
    scratch.mkdir(exist_ok=True)
    with tempfile.TemporaryDirectory(dir=scratch, prefix="body-fit-") as temp:
        publish(args.studio.resolve(), Path(temp), args.masters or Path(temp) / "export")
