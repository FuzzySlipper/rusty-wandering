"""The wandering-api service against a scratch repository: the golden-seed export, towns, traversal, the globe sketch and the server."""

import json
import re
import tempfile
import threading
import unittest
import unittest.mock
import urllib.error
import urllib.parse
import urllib.request
from pathlib import Path

from cache import FileCache
from data import COLLECTIONS, DataCheck
from golden import GoldenStore
from library import REPO, Library
from router import BadRequestError, NotFoundError
from server import PLUGINS, Workspace, make_server
from towns import TownStore
import worldsketch


def write(path: Path, data) -> Path:
    path.parent.mkdir(parents=True, exist_ok=True)
    if isinstance(data, bytes):
        path.write_bytes(data)
    else:
        path.write_text(data if isinstance(data, str) else json.dumps(data), encoding="utf-8")
    return path


def scratch_repo(root: Path) -> Path:
    game = root / "content/game"
    write(game / "creatures/mole/mole.glb", b"glTF")
    # Beside content/game, so a media path that climbs out of its mount would reach it.
    write(root / "content/creatures.sources.json", {"purpose": "creatures"})
    return root


def golden_export(root: Path) -> Path:
    folder = root / "authoring/assets/golden-seed"
    write(folder / "manifest.json", {"format": 1, "world": {"seed": 7, "size": 4096, "radius": 2048, "fingerprint": "abc"},
                                     "config": {"seed": 7, "size": 4096, "pixels": 2, "windows": {}},
                                     "source": {"commit": None, "dirty": False}, "windows": []})
    write(folder / "drainage.json", {"reaches": [{"id": 0, "flow": 0.5, "points": []}, {"id": 1, "flow": 9, "points": []}]})
    write(folder / "places.json", {"towns": [], "lakes": [], "sites": []})
    write(folder / "windows/home.json", {"x": 0, "z": 0, "places": []})
    write(folder / "tiles/index.json", [{"tile": [0, 0], "places": {"CaveMouth": 1}, "caves": 1, "crossings": 0}, {"tile": [1, 0], "sea": True}])
    tile = {"tile": [0, 0], "cells": 4096, "places": [[-3, 4, 3, -700, 1100, 40, 5, 2, 1]], "caves": [{"id": "poi:-3:4"}], "crossings": []}
    import gzip
    write(folder / "tiles/0_0.json.gz", gzip.compress(json.dumps(tile).encode()))
    write(folder / "caves.json", {"caves": [{"id": "poi:-3:4", "x": -700, "z": 1100, "ground": 40, "seed": "00", "setting": [0.5, 0.5, 30], "tile": [0, 0]}]})
    ug_sys = {"id": "ug:medium:0:0:0", "tile": [0, 0], "x": -500, "z": 600, "boxes": [], "links": [], "mouths": [], "bigSpaces": []}
    write(folder / "underground/manifest.json", {"format": 1, "provisional": True, "solubilityRaster": {"file": "underground/solubility.f32", "pixels": 2, "metresPerPixel": 2048}, "levels": [{"name": "medium"}]})
    write(folder / "underground/medium/summary.json.gz", gzip.compress(json.dumps({"level": "medium", "systems": [{"id": "ug:medium:0:0:0"}]}).encode()))
    write(folder / "underground/medium/tiles/0_0.json.gz", gzip.compress(json.dumps({"tile": [0, 0], "level": "medium", "systems": [ug_sys]}).encode()))
    return folder


class GoldenTests(unittest.TestCase):
    def setUp(self):
        self.temp = tempfile.TemporaryDirectory()
        self.root = scratch_repo(Path(self.temp.name))
        self.library = Library(repo=self.root)

    def tearDown(self):
        self.temp.cleanup()

    def test_without_an_export_the_command_is_offered(self):
        overview = GoldenStore(self.library, FileCache()).overview()
        self.assertFalse(overview["available"])
        self.assertIn("authoring/tools/golden-seed", overview["command"])

    def test_drainage_is_filtered_by_flow_and_windows_by_name(self):
        golden_export(self.root)
        store = GoldenStore(self.library, FileCache())
        self.assertTrue(store.overview()["available"])
        self.assertEqual([reach["id"] for reach in store.drainage(1)["reaches"]], [1])
        self.assertEqual(store.drainage(0)["total"], 2)
        self.assertTrue(store.window("home")["heightUrl"].endswith("windows/home.height.i16"))
        with self.assertRaises(Exception):
            store.window("../manifest")


class InfluenceTests(unittest.TestCase):
    def setUp(self):
        self.temp = tempfile.TemporaryDirectory()
        self.root = scratch_repo(Path(self.temp.name))
        self.library = Library(repo=self.root)

    def tearDown(self):
        self.temp.cleanup()

    def test_influences_offer_their_command_until_exported_then_serve_their_manifest(self):
        store = GoldenStore(self.library, FileCache())
        self.assertFalse(store.influences()["available"])
        self.assertIn("influences", store.influences()["command"])
        folder = self.root / "authoring/assets/golden-seed/influences"
        folder.mkdir(parents=True)
        (folder / "manifest.json").write_text(json.dumps({"rules": [{"id": "belt:0"}], "source": {"commit": None}}))
        served = GoldenStore(self.library, FileCache()).influences()
        self.assertTrue(served["available"])
        self.assertEqual(served["manifest"]["rules"][0]["id"], "belt:0")
        self.assertTrue(served["mediaBase"].endswith("influences/"))
        proposal = self.root / "authoring/assets/golden-seed/influences-canyons"
        proposal.mkdir()
        (proposal / "manifest.json").write_text(json.dumps({"rules": [], "source": {"commit": None}}))
        store = GoldenStore(self.library, FileCache())
        self.assertEqual(store.influence_exports(), ["influences", "influences-canyons"])
        self.assertTrue(store.influences("influences-canyons")["mediaBase"].endswith("influences-canyons/"))
        with self.assertRaises(Exception):
            store.influences("../manifest")


class ServerTests(unittest.TestCase):
    def setUp(self):
        self.temp = tempfile.TemporaryDirectory()
        root = self.root = scratch_repo(Path(self.temp.name))
        golden_export(root)
        workspace = Workspace(Library(repo=root))
        self.server = make_server("127.0.0.1", 0, workspace)
        threading.Thread(target=self.server.serve_forever, daemon=True).start()
        self.base = f"http://127.0.0.1:{self.server.server_port}"

    def tearDown(self):
        self.server.shutdown()
        self.server.server_close()
        self.temp.cleanup()

    def get(self, path):
        with urllib.request.urlopen(self.base + path) as response:
            return response.status, response.read()

    def post(self, path, body):
        request = urllib.request.Request(self.base + path, data=json.dumps(body).encode(), method="POST",
                                         headers={"content-type": "application/json"})
        with urllib.request.urlopen(request) as response:
            return json.loads(response.read())

    def test_media_mounts_are_named_and_served(self):
        mounts = json.loads(self.get("/api/mounts")[1])["mounts"]
        self.assertEqual(mounts, ["/media/content/", "/media/authoring/", "/media/golden/", "/plugin/"])
        self.assertEqual(self.get("/media/content/creatures/mole/mole.glb"), (200, b"glTF"))

    def test_plugin_bundles_are_served_and_nothing_else(self):
        bundle = next(PLUGINS.glob("*.mjs"), None)
        if bundle is not None:
            with urllib.request.urlopen(f"{self.base}/plugin/{bundle.name}") as response:
                self.assertEqual(response.headers["Content-Type"], "text/javascript")
        for path in ("/", "/index.html", "/plugin/../server.py", "/api/catalog", "/api/reviews"):
            with self.assertRaises(urllib.error.HTTPError, msg=path) as raised:
                self.get(path)
            self.assertEqual(raised.exception.code, 404, path)
            raised.exception.close()

    def test_media_cannot_leave_its_root(self):
        with self.assertRaises(urllib.error.HTTPError) as raised:
            self.get("/media/content/../../content/creatures.sources.json")
        self.assertEqual(raised.exception.code, 404)
        raised.exception.close()

    def test_tiles_are_sent_compressed_and_caves_listed(self):
        request = urllib.request.Request(self.base + "/api/golden/tiles/0/0", headers={"Accept-Encoding": "gzip"})
        with urllib.request.urlopen(request) as response:
            self.assertEqual(response.headers["Content-Encoding"], "gzip")
            import gzip
            self.assertEqual(json.loads(gzip.decompress(response.read()))["places"][0][2], 3)
        self.assertEqual(json.loads(self.get("/api/golden/tiles")[1])[1]["sea"], True)
        self.assertEqual(json.loads(self.get("/api/golden/caves")[1])["caves"][0]["id"], "poi:-3:4")
        with self.assertRaises(urllib.error.HTTPError) as missing:
            self.get("/api/golden/tiles/5/5")
        self.assertEqual(missing.exception.code, 404)
        missing.exception.close()

    def test_walked_relief_offers_its_command_until_baked_then_sends_tiles_compressed(self):
        import gzip
        self.assertFalse(json.loads(self.get("/api/golden/relief")[1])["available"])
        folder = self.root / "authoring/assets/golden-seed/relief"
        write(folder / "manifest.json", {"format": 1, "step": 32, "side": 2, "folder": "32", "tiles": [[0, 0]],
                                         "source": {"map": "m1", "terrain": "t1", "commit": None}})
        write(folder / "32/0_0.i16.gz", gzip.compress(b"\x01\x00\x02\x00\x03\x00\x04\x00"))
        relief = json.loads(self.get("/api/golden/relief")[1])
        self.assertTrue(relief["available"])
        self.assertEqual(relief["manifest"]["step"], 32)
        request = urllib.request.Request(self.base + "/api/golden/relief/0/0", headers={"Accept-Encoding": "gzip"})
        with urllib.request.urlopen(request) as response:
            self.assertEqual(response.headers["Content-Encoding"], "gzip")
            self.assertEqual(len(gzip.decompress(response.read())), 8)
        for path in ("/api/golden/relief/3/3", "/api/golden/relief/x/0"):
            with self.assertRaises(urllib.error.HTTPError) as missing:
                self.get(path)
            self.assertEqual(missing.exception.code, 404)
            missing.exception.close()

    def test_towns_name_the_census_command_until_written_then_serve_each_town_with_its_ground(self):
        with self.assertRaises(urllib.error.HTTPError) as missing:
            self.get("/api/golden/towns")
        self.assertEqual(missing.exception.code, 404)
        self.assertIn("-- towns", json.loads(missing.exception.read())["error"])
        missing.exception.close()
        folder = self.root / "authoring/assets/golden-seed/towns"
        write(folder / "index.json", {"generatorVersion": 92, "towns": [{"slug": "kelpmouth", "name": "Kelpmouth"}], "rejected": []})
        write(folder / "kelpmouth.json", {"slug": "kelpmouth", "patch": {"ground": "towns/kelpmouth.ground.f32", "water": "towns/kelpmouth.water.f32"}})
        index = json.loads(self.get("/api/golden/towns")[1])
        self.assertEqual(index["towns"][0]["slug"], "kelpmouth")
        self.assertIn("-- towns", index["command"])
        town = json.loads(self.get("/api/golden/towns/kelpmouth")[1])
        self.assertEqual(town["patch"]["groundUrl"], "/media/golden/towns/kelpmouth.ground.f32")
        self.assertEqual(town["patch"]["waterUrl"], "/media/golden/towns/kelpmouth.water.f32")
        for path in ("/api/golden/towns/highwater", "/api/golden/towns/..%2Fmanifest", "/api/golden/towns/Kelp_mouth"):
            with self.assertRaises(urllib.error.HTTPError) as raised:
                self.get(path)
            self.assertEqual(raised.exception.code, 404, path)
            raised.exception.close()

    def test_a_cave_needs_a_mouth_id_and_the_built_exporter(self):
        for path, code in (("/api/golden/caves/not-a-cave", 404), ("/api/golden/caves/poi:-3:4", 503)):
            with self.assertRaises(urllib.error.HTTPError) as raised:
                self.get(path)
            self.assertEqual(raised.exception.code, code, path)
            raised.exception.close()

    def test_drainage_is_filtered_by_flow(self):
        drainage = json.loads(self.get("/api/golden/drainage?minFlow=5")[1])
        self.assertEqual(len(drainage["reaches"]), 1)

    def test_underground_plan_endpoints(self):
        manifest = json.loads(self.get("/api/golden/underground")[1])
        self.assertTrue(manifest["available"])
        self.assertEqual(manifest["manifest"]["levels"][0]["name"], "medium")
        req = urllib.request.Request(self.base + "/api/golden/underground/medium/summary", headers={"Accept-Encoding": "gzip"})
        with urllib.request.urlopen(req) as resp:
            self.assertEqual(resp.headers["Content-Encoding"], "gzip")
            import gzip
            self.assertEqual(json.loads(gzip.decompress(resp.read()))["systems"][0]["id"], "ug:medium:0:0:0")
        sys_resp = json.loads(self.get("/api/golden/underground/medium/systems/ug:medium:0:0:0")[1])
        self.assertEqual(sys_resp["system"]["id"], "ug:medium:0:0:0")
        for path, code in (("/api/golden/underground/medium/systems/bad-id", 404), ("/api/golden/underground/medium/detail/ug:medium:0:0:0", 503)):
            with self.assertRaises(urllib.error.HTTPError) as raised:
                self.get(path)
            self.assertEqual(raised.exception.code, code, path)
            raised.exception.close()

    def test_traversal_spots_are_listed_and_read(self):
        root = Path(self.temp.name) / "authoring/assets/traversal-spots/M4-M3-a"
        write(root / "spot.json", {"kind": "traversal-spot", "origin": [0, 0, 0], "size": 1})
        write(root / "stall.json", {"from": 4, "to": 3, "along": 248.7, "wayLength": 554})
        write(root / "why.txt", "spot feet 0,0,0\nverdict: model: the steps disagree\n")
        listing = json.loads(self.get("/api/traversal")[1])
        self.assertEqual(listing["spots"][0]["name"], "M4-M3-a")
        self.assertEqual(listing["spots"][0]["verdict"], "model: the steps disagree")
        spot = json.loads(self.get("/api/traversal/M4-M3-a")[1])
        self.assertEqual(spot["spot"]["kind"], "traversal-spot")
        self.assertEqual(spot["stall"]["along"], 248.7)
        for name in ("missing", "..%2F..%2Fcontent"):
            with self.assertRaises(urllib.error.HTTPError) as raised:
                self.get("/api/traversal/" + name)
            self.assertEqual(raised.exception.code, 404, name)
            raised.exception.close()

    def test_globe_sketch_lists_designs_saves_working_copies_and_reads_runs(self):
        root = Path(self.temp.name)
        write(root / "authoring/tools/WorldSketch/designs/globe.json",
              '// a "quoted" comment\n{ "Name": "globe", "Seed": 11, /* inline */ "Land": [], }\n')
        write(root / "authoring/tools/WorldSketch/designs/globe.names.json",
              '{ "labels": { "land:Example": { "name": "Example" } } }\n')
        overview = json.loads(self.get("/api/worldsketch")[1])
        self.assertEqual([(d["source"], d["name"], d["seed"]) for d in overview["designs"]], [("tracked", "globe", 11)])
        with self.assertRaises(urllib.error.HTTPError) as raised:
            self.get("/api/worldsketch/designs/tracked/globe.names")
        self.assertEqual(raised.exception.code, 404)
        raised.exception.close()
        design = json.loads(self.get("/api/worldsketch/designs/tracked/globe")[1])
        self.assertIn('"Seed": 11', design["text"])
        saved = self.post("/api/worldsketch/designs/working/globe-draft", {"text": design["text"].replace("11", "12")})
        self.assertEqual((saved["source"], saved["seed"], saved["path"]), ("working", 12, "authoring/assets/worldsketch/designs/globe-draft.json"))
        for name, text, code in (("globe", design["text"], 409), ("broken", "{ nope", 400), ("Bad Name", "{}", 404)):
            with self.assertRaises(urllib.error.HTTPError) as raised:
                self.post(f"/api/worldsketch/designs/working/{urllib.parse.quote(name)}", {"text": text})
            self.assertEqual(raised.exception.code, code, name)
            raised.exception.close()
        folder = root / "authoring/assets/worldsketch-out/globe-seed11"
        write(folder / "run.json", {"Name": "globe", "Seed": 11, "Design": str(root / "authoring/tools/WorldSketch/designs/globe.json"),
                                    "RadiusKm": 6371, "Width": 1024, "Height": 512, "Files": ["design.png", "chaos.png", "stats.txt"]})
        write(folder / "design.png", b"\x89PNG")
        write(folder / "stats.txt", "WorldSketch: globe\n")
        run = json.loads(self.get("/api/worldsketch/runs/globe-seed11")[1])
        self.assertEqual((run["pictures"], run["stats"], run["design"]), (["design.png"], "WorldSketch: globe\n", "authoring/tools/WorldSketch/designs/globe.json"))
        self.assertEqual(self.get(run["base"] + "design.png"), (200, b"\x89PNG"))
        self.assertEqual(json.loads(self.get("/api/worldsketch")[1])["runs"][0]["folder"], "globe-seed11")
        for path, body, code in (("/api/worldsketch/plan", {"source": "tracked", "name": "missing"}, 404),
                                 ("/api/worldsketch/plan", {"source": "tracked", "name": "globe", "width": 99999}, 400)):
            with self.assertRaises(urllib.error.HTTPError) as raised:
                self.post(path, body)
            self.assertEqual(raised.exception.code, code, body)
            raised.exception.close()
        with self.assertRaises(urllib.error.HTTPError) as raised:
            self.get("/api/worldsketch/runs/..%2F..%2Fcontent")
        self.assertEqual(raised.exception.code, 404)
        raised.exception.close()

    def test_globe_sketch_keeps_a_design_that_is_not_an_object_listed_and_refuses_saving_one(self):
        root = Path(self.temp.name)
        write(root / "authoring/assets/worldsketch/designs/bare.json", "[]")
        overview = json.loads(self.get("/api/worldsketch")[1])
        self.assertEqual([(d["name"], d.get("error")) for d in overview["designs"]], [("bare", "The design is not a JSON object.")])
        self.assertEqual(json.loads(self.get("/api/worldsketch/designs/working/bare")[1])["text"], "[]")
        for text in ("[]", "null", "// a comment\n3"):
            with self.assertRaises(urllib.error.HTTPError) as raised:
                self.post("/api/worldsketch/designs/working/other", {"text": text})
            self.assertEqual(raised.exception.code, 400, text)
            raised.exception.close()
        with self.assertRaises(urllib.error.HTTPError) as raised:
            self.post("/api/worldsketch/plan", {"source": "working", "name": "bare"})
        self.assertEqual(raised.exception.code, 400)
        raised.exception.close()
        fixed = self.post("/api/worldsketch/designs/working/bare", {"text": '{ "Name": "bare" }'})
        self.assertEqual((fixed["seed"], fixed.get("error")), (1, None))

    def test_globe_sketch_plans_every_override_and_names_the_folder_by_changes_from_the_design(self):
        root = Path(self.temp.name)
        write(root / "authoring/assets/worldsketch/designs/small.json", '{ "Name": "small", "Seed": 4, "RadiusKm": 5200, "Width": 512 }')

        def plan(body):
            return self.post("/api/worldsketch/plan", {"source": "working", "name": "small"} | body)

        # The CMS's usual values, asked for on a design that has others: both reach the tool and name the folder.
        asked = plan({"radius": 6371, "width": 1024})
        self.assertEqual(asked, {"tool": "worldsketch", "folder": "small-seed4-r6371-w1024",
                                 "args": {"design": "authoring/assets/worldsketch/designs/small.json", "seed": 4, "radius": 6371, "width": 1024,
                                          "out": "authoring/assets/worldsketch-out/small-seed4-r6371-w1024"},
                                 "command": "dotnet run --project authoring/tools/WorldSketch -c Release -- --design authoring/assets/worldsketch/designs/small.json"
                                            " --seed 4 --radius 6371 --width 1024 --out authoring/assets/worldsketch-out/small-seed4-r6371-w1024"})
        # The design's own values asked for: sent all the same, the folder the plain run's.
        own = plan({"radius": 5200, "width": 512, "random": 0})
        self.assertEqual(({key: own["args"].get(key) for key in ("radius", "width", "random")}, own["folder"]),
                         ({"radius": 5200, "width": 512, "random": 0}, "small-seed4-c0"))
        plain = plan({})
        self.assertEqual((sorted(plain["args"]), plain["folder"]), (["design", "out", "seed"], "small-seed4"))
        every = plan({"seed": 9, "peninsula": False, "freedom": 1.5, "detail": 4096})
        self.assertEqual((every["args"] | {"design": "", "out": ""}, every["folder"]),
                         ({"design": "", "out": "", "seed": 9, "noPeninsula": True, "freedom": 1.5, "detail": "4096"}, "small-seed9-nopeninsula-f1.5-d4096"))
        self.assertEqual(json.loads(self.get("/api/worldsketch")[1])["designs"][0] | {"modified": 0},
                         {"source": "working", "name": "small", "path": "authoring/assets/worldsketch/designs/small.json", "modified": 0,
                          "title": "small", "seed": 4, "radiusKm": 5200, "width": 512})

    def test_globe_sketch_plan_matches_studios_tool_job(self):
        """asset-studio.json's worldsketch job takes every argument a plan gives, with the same flags and limits."""
        config = json.loads((REPO / "asset-studio.json").read_text(encoding="utf-8"))
        job = next(tool for tool in config["toolJobs"] if tool["id"] == worldsketch.TOOL_JOB)
        specs = {arg["key"]: arg for arg in job["args"]}
        self.assertEqual({key: spec["flag"] for key, spec in specs.items()}, worldsketch.FLAGS)
        for key, (low, high) in worldsketch.LIMITS.items():
            self.assertEqual((specs[key]["min"], specs[key]["max"]), (low, high), key)
        self.assertEqual(specs["freedom"]["max"], worldsketch.MAX_FREEDOM)
        self.assertEqual(specs["detail"]["choices"], [str(width) for width in worldsketch.DETAIL_WIDTHS])
        self.assertEqual(job["command"], [*worldsketch.COMMAND.split(), "--"])
        self.assertEqual(job["lockMode"], "reject")

    def test_town_blocks_carry_their_kit_and_name_missing_pieces(self):
        game = Path(self.temp.name) / "content/game/towns"
        write(game / "kit.json", {"pieces": {"inn": {"kind": "building", "mesh": "towns/kit/inn.glb", "entrance": [0, 1.3, 3.1]},
                                             "barrel": {"kind": "dressing", "mesh": "towns/kit/barrel.glb"}}})
        write(game / "blocks/inn-yard.json", {"key": "inn-yard", "role": "inn", "ground": ["S" * 16] * 16,
                                              "buildings": [{"slot": "inn", "fill": ["inn"]}],
                                              "pieces": [{"piece": "barrel"}, {"piece": "cart"}]})
        write(game / "blocks/broken.json", "{")
        document = json.loads(self.get("/api/towns/blocks")[1])
        blocks = {block["key"]: block for block in document["blocks"]}
        self.assertEqual(blocks["inn-yard"]["missing"], ["cart"])
        self.assertEqual(blocks["inn-yard"]["file"], "content/game/towns/blocks/inn-yard.json")
        self.assertIn("not JSON", blocks["broken"]["error"])
        self.assertEqual(document["kit"]["inn"]["mesh"], "/media/content/towns/kit/inn.glb")
        self.assertEqual(document["kit"]["inn"]["entrance"], [0, 1.3, 3.1])

    def post_status(self, path, body):
        try:
            return 200, self.post(path, body)
        except urllib.error.HTTPError as error:
            with error:
                return error.code, json.loads(error.read())

    def test_a_block_is_saved_only_once_it_passes_the_check_and_keeps_its_gardens(self):
        game = Path(self.temp.name) / "content/game/towns"
        laid = {"key": "houses", "role": "houses", "ground": ["Y" * 16] * 16,
                "pieces": [{"piece": "barrel", "at": [4, 4], "yaw": 0}, {"piece": "garden-greens", "at": [10, 2], "yaw": 0}]}
        path = write(game / "blocks/houses.json", laid)
        moved = laid | {"pieces": [{"piece": "barrel", "at": [6, 4], "yaw": 90}, {"piece": "garden-greens", "at": [1, 1], "yaw": 0}],
                        "file": "content/game/towns/blocks/houses.json", "missing": []}
        document = json.loads(self.get("/api/towns/blocks")[1])
        self.assertEqual(document["generated"][0]["by"], "authoring/tools/towns/garden_pieces.py")
        self.assertIn("garden-", document["generated"][0]["prefixes"])
        with unittest.mock.patch.object(TownStore, "check", return_value=["houses: piece 'barrel' at (6, 4) stands on the street or a lane"]):
            status, refused = self.post_status("/api/towns/blocks/houses", {"block": moved, "allowMain": True})
        self.assertEqual(status, 422)
        self.assertIn("nothing was saved", refused["error"])
        self.assertEqual(refused["issues"][0]["message"], "houses: piece 'barrel' at (6, 4) stands on the street or a lane")
        self.assertEqual(json.loads(path.read_text()), laid)
        with unittest.mock.patch.object(TownStore, "check", return_value=[]) as check:
            status, saved = self.post_status("/api/towns/blocks/houses", {"block": moved, "allowMain": True})
        self.assertEqual((status, saved["saved"], saved["changed"]), (200, "content/game/towns/blocks/houses.json", True))
        written = json.loads(path.read_text())
        # The listing's own fields are left out, and the garden stays where garden_pieces.py laid it.
        self.assertEqual(written["pieces"], [{"piece": "barrel", "at": [6, 4], "yaw": 90}, {"piece": "garden-greens", "at": [10, 2], "yaw": 0}])
        self.assertNotIn("file", written)
        self.assertEqual(check.call_args.args[1]["pieces"], written["pieces"])
        self.assertIn('"at": [6, 4]', path.read_text(), "number pairs stay on one line, as the blocks are written")

    def test_a_block_save_is_refused_on_the_main_checkout_unless_unlocked_and_for_a_wrong_key(self):
        game = Path(self.temp.name) / "content/game/towns"
        write(game / "blocks/houses.json", {"key": "houses", "ground": []})
        with unittest.mock.patch.object(TownStore, "editing", return_value={"worktree": False}), \
                unittest.mock.patch.object(TownStore, "check", return_value=[]):
            self.assertEqual(self.post_status("/api/towns/blocks/houses", {"block": {"key": "houses", "ground": []}})[0], 409)
            self.assertEqual(self.post_status("/api/towns/blocks/houses", {"block": {"key": "inn", "ground": []}, "allowMain": True})[0], 400)
            self.assertEqual(self.post_status("/api/towns/blocks/nowhere", {"block": {"key": "nowhere"}, "allowMain": True})[0], 404)
            self.assertEqual(self.post_status("/api/towns/blocks/houses", {"block": {"key": "houses", "ground": []}, "allowMain": True})[0], 200)

    def test_inspector_joins_a_file_to_the_game_data_and_provenance_that_name_it(self):
        game = Path(self.temp.name) / "content/game"
        write(game / "wildlife/kinds.json", {"kinds": [{"id": "mole", "name": "Giant mole", "mesh": {"file": "creatures/mole/mole.glb"}}]})
        write(game / "creatures/style-kinds.json", {"kinds": [{"name": "mole", "mesh": "creatures/mole/mole.glb"}]})
        write(game / "creatures/mole/mole.manifest.json", {"species": "mole", "clips": {"walk": {}, "idle": {}}})
        write(game / "flora/catalog.json", {"species": {"oak": {"role": "tree", "bark": "oak", "leaves": "oak"}}, "barks": {"oak": {"pattern": "fissured"}}})
        write(game / "towns/kit.json", {"pieces": {"inn": {"kind": "building", "mesh": "towns/kit/inn.glb", "wear": {"worn": {"mesh": "towns/kit/inn-worn.glb"}}}}})
        write(game / "towns/blocks/inn-yard.json", {"role": "inn", "buildings": [{}], "pieces": []})
        write(Path(self.temp.name) / "content/creatures.sources.json", {"items": [{"mesh": "content/game/creatures/mole/mole.glb", "tool": "tripo"}]})

        def inspect(path):
            return json.loads(self.get("/api/inspect?path=" + urllib.parse.quote(path))[1])

        mole = inspect("content/game/creatures/mole/mole.glb")
        self.assertEqual([row["label"] for row in mole["data"]], ["Wildlife kind mole", "Style kind", "Manifest"])
        self.assertEqual(mole["data"][2]["value"]["clips"], ["idle", "walk"])
        self.assertEqual([(entry["source"], entry["pointer"]) for entry in mole["provenance"]], [("content/creatures.sources.json", "/items/0")])
        self.assertEqual([row["label"] for row in inspect("content/game/models/trees/oak-p2-far.prop-mesh.json")["data"]], ["Flora species oak"])
        self.assertEqual(inspect("content/game/textures/trees/oak-bark.png")["data"][0]["value"]["bark"], {"pattern": "fissured"})
        self.assertEqual([row["label"] for row in inspect("content/game/towns/kit/inn-worn.glb")["data"]], ["Kit piece inn"])
        block = inspect("content/game/towns/blocks/inn-yard.json")
        self.assertEqual((block["data"][0]["value"]["buildings"], block["links"][0]["view"]), (1, "/town-blocks/inn-yard"))
        for path in ("", "../etc/passwd", "/etc/passwd"):
            with self.assertRaises(urllib.error.HTTPError) as raised:
                self.get("/api/inspect?path=" + urllib.parse.quote(path))
            self.assertEqual(raised.exception.code, 400, path)
            raised.exception.close()


class TownBlockCheckTests(unittest.TestCase):
    """The town block check itself (authoring/tools/towns/BlockCheck), on the repository's own blocks: it is built if need be."""

    def setUp(self):
        self.store = TownStore(Library(), FileCache())
        self.houses = json.loads((self.store.library.content / "towns/blocks/houses.json").read_text())

    def test_an_authored_block_is_sound(self):
        self.assertEqual(self.store.check("houses", self.houses), [])

    def test_a_block_off_its_snap_or_over_its_socket_is_refused_with_each_rule_it_breaks(self):
        ground = list(self.houses["ground"])
        ground[7] = "Y" + ground[7][1:]
        bad = self.houses | {"ground": ground, "pieces": self.houses.get("pieces", []) + [{"piece": "barrel", "at": [8.3, 9], "yaw": 10}]}
        problems = self.store.check("houses", bad)
        self.assertTrue(any("0.5 m snap" in problem for problem in problems), problems)
        self.assertTrue(any("multiple of 15 degrees" in problem for problem in problems), problems)
        self.assertTrue(any("socket tiles" in problem for problem in problems), problems)


class DataCheckTests(unittest.TestCase):
    """The data collections' check (authoring/tools/cms/DataCheck), on the repository's own files: it is built if need be."""

    def setUp(self):
        self.check = DataCheck(Library())

    def file(self, relative):
        return (self.check.library.repo / relative).read_text(encoding="utf-8")

    def test_the_shipped_files_are_sound(self):
        for relative in COLLECTIONS:
            self.assertEqual(self.check.validate({"path": relative, "content": self.file(relative)})["errors"], [], relative)

    def test_a_record_alone_is_checked_in_the_file_as_it_stands(self):
        names = json.loads(self.file("content/game/settlements/names.json"))
        town_name = names["kinds"]["Town"]["english"][0]
        port = names["kinds"]["Port"] | {"english": names["kinds"]["Port"]["english"] + [town_name]}
        result = self.check.validate({"path": "content/game/settlements/names.json", "recordId": "Port", "record": port,
                                      "content": json.dumps(port)})
        self.assertFalse(result["ok"])
        self.assertIn(town_name, result["errors"][0]["message"])

    def test_the_game_readers_refuse_what_the_game_would(self):
        roles = json.loads(self.file("content/game/people/roles.json"))
        roles["roles"]["keeper"]["schedule"] = "no-such-schedule"
        result = self.check.validate({"path": "content/game/people/roles.json", "content": json.dumps(roles)})
        self.assertFalse(result["ok"])
        self.assertIn("schedule", result["errors"][0]["message"])
        with self.assertRaises(BadRequestError):
            self.check.validate({"path": "content/game/towns/kit.json", "content": "{}"})

    def test_the_globe_names_answer_to_worldsketch(self):
        path = "authoring/tools/WorldSketch/designs/wandering-globe.names.json"
        names = json.loads(self.file(path))
        self.assertIn("random:seeded", names["labels"], "wandering-globe.names.json must provide a random:... seeded-continent pool (#11728)")
        self.assertGreaterEqual(len(names["labels"]["random:seeded"].get("names", [])), 2)
        result = self.check.validate({"path": path, "recordId": "land:The old countrie", "record": {"name": "Halden"}, "content": "{}"})
        self.assertEqual([e["message"] for e in result["errors"]], ["land:The old countrie names nothing in the design wandering-globe"])
        names["labels"]["sea:crossing"].pop("at")
        result = self.check.validate({"path": path, "content": json.dumps(names)})
        self.assertIn("say where it stands", result["errors"][0]["message"])

    def test_the_culture_catalog_answers_to_the_product(self):
        path = "content/game/culture/catalog.json"
        catalog = json.loads(self.file(path))
        for entry in catalog["traditions"].values():
            entry["austere"] = False
        result = self.check.validate({"path": path, "content": json.dumps(catalog)})
        self.assertIn("No Lee-wide tradition is austere", result["errors"][0]["message"])
        catalog = json.loads(self.file(path))
        catalog["traditions"]["salt-saints"]["affinities"] = ["bogus-biome"]
        result = self.check.validate({"path": path, "content": json.dumps(catalog)})
        self.assertIn("unknown tag 'bogus-biome'", result["errors"][0]["message"])
        catalog = json.loads(self.file(path))
        catalog["traditions"]["salt-saints"]["affinities"] = "dry"
        result = self.check.validate({"path": path, "content": json.dumps(catalog)})
        self.assertFalse(result["ok"])
        self.assertIn("affinities must be a JSON array", result["errors"][0]["message"])

    def test_music_catalog_answers_to_the_product(self):
        path = "content/game/music/catalog.json"
        saved_text = self.file(path)
        catalog = json.loads(saved_text)
        self.assertEqual(self.check.validate({"path": path, "content": saved_text})["errors"], [])
        catalog["defaults"]["fadeSeconds"] = -1
        result = self.check.validate({"path": path, "content": json.dumps(catalog)})
        self.assertFalse(result["ok"])
        self.assertIn("fadeSeconds", result["errors"][0]["message"])
        whole_record_res = self.check.validate({"path": path, "recordId": "", "record": catalog, "content": saved_text})
        self.assertFalse(whole_record_res["ok"])
        self.assertIn("fadeSeconds", whole_record_res["errors"][0]["message"])

    def test_a_traditions_linked_art_names_a_catalog_asset_of_its_kind(self):
        path = "content/game/culture/catalog.json"
        catalog = json.loads(self.file(path))
        cairns = catalog["traditions"]["cairn-counters"]
        cairns |= {"waysideArt": "models/places/cairn", "emblemArt": "textures/places/cairn", "muralArt": ""}
        self.assertEqual(self.check.validate({"path": path, "content": json.dumps(catalog)})["errors"], [])
        cairns["altarArt"] = "towns/kit/no-such-altar"
        cairns["muralArt"] = "models/places/cairn"
        messages = [e["message"] for e in self.check.validate({"path": path, "content": json.dumps(catalog)})["errors"]]
        self.assertEqual(messages, ["cairn-counters's muralArt 'models/places/cairn' is not an image.",
                                    "cairn-counters's altarArt 'towns/kit/no-such-altar' names no asset in Studio's catalog."])

    def test_the_culture_preview_places_each_settlement_in_its_valley(self):
        with tempfile.TemporaryDirectory() as temp:
            golden = Path(temp)
            # A tributary (0, 1) meets a trunk (2); 3 is a lone creek. One settlement has no reach.
            reaches = [{"key": f"reach:{k}", "id": k, "downstream": down, "catchmentKm2": area, "points": [k * 1000, 0, k * 1000 + 500, 0]}
                       for k, (down, area) in enumerate([(1, 10), (2, 300), (-1, 9000), (-1, 50)])]
            settlements = [{"key": f"village:V{k}", "name": f"V{k}", "kind": "Village", "x": k * 1000.0, "z": 0.0, "reach": reach}
                           for k, reach in enumerate([0, 1, 3, -1])] + [{"key": "town:Port Lee", "name": "Port Lee", "kind": "Port", "x": 0.0, "z": 0.0, "reach": 2}]
            (golden / "drainage.json").write_text(json.dumps({"reaches": reaches}))
            (golden / "places.json").write_text(json.dumps({"settlements": settlements}))
            (golden / "manifest.json").write_text(json.dumps({"world": {"seed": 19, "generatorVersion": 108}}))
            preview = DataCheck(Library(golden_dir=golden)).culture_preview()
        valley = {s["key"]: s["valley"] for s in preview["settlements"]}
        self.assertEqual(valley["village:V0"], "reach:1")
        self.assertEqual(valley["village:V1"], "reach:1")
        self.assertEqual(valley["village:V2"], "reach:3")
        self.assertTrue(valley["village:V3"].startswith("cell:"))
        self.assertEqual(valley["town:Port Lee"], "reach:2")
        self.assertEqual(preview["world"]["seed"], 19)
        self.assertEqual(len(preview["trunks"]), 1)
        port = next(s for s in preview["settlements"] if s["kind"] == "Port")
        self.assertGreater(port["leeWide"], port["slots"] / 2)
        self.assertGreaterEqual(port["institutional"], 2, "Port Lee must expose institutional Reckoning/harbour offices in culture preview")
        austere_ids = {t["id"] for t in preview["traditions"] if t["austere"]}
        self.assertGreaterEqual(len(austere_ids), 3, "expanded catalog must expose >= 3 austere institutional traditions (#11728)")
        self.assertGreaterEqual(sum(port["draws"].get(tid, 0) for tid in austere_ids), 2,
                                "Port Lee offices must draw austere Lee-wide traditions")
        self.assertGreaterEqual(sum(t["byKind"].get("Port", 0) for t in preview["traditions"] if t["austere"]), 2)
        with tempfile.TemporaryDirectory() as temp, self.assertRaises(NotFoundError):
            DataCheck(Library(golden_dir=Path(temp))).culture_preview()

    def test_wildlife_kinds_and_birds_answer_to_the_product(self):
        path = "content/game/wildlife/kinds.json"
        kinds = json.loads(self.file(path))
        sloth = next(k for k in kinds["kinds"] if k["id"] == "ground-sloth")
        bad_sloth = sloth | {"habitat": {"NoSuchBiome": 1.0}}
        result = self.check.validate({"path": path, "recordId": "ground-sloth", "record": bad_sloth, "content": json.dumps(bad_sloth)})
        self.assertFalse(result["ok"])
        self.assertIn("NoSuchBiome", result["errors"][0]["message"])

        birds_path = "content/game/birds/birds.json"
        birds = json.loads(self.file(birds_path))
        birds["kinds"][0]["habitat"] = {"NoSuchBiome": 1.0}
        result = self.check.validate({"path": birds_path, "content": json.dumps(birds)})
        self.assertFalse(result["ok"])
        self.assertIn("NoSuchBiome", result["errors"][0]["message"])

    def test_the_wildlife_preview_and_viewport_herds_seed_from_golden_export(self):
        with tempfile.TemporaryDirectory() as temp:
            golden = Path(temp)
            pixels = 8
            size = 16384.0
            radius = size / 2.0
            mpp = size / pixels
            # Half Grassland (6), half Desert (8), all land (water=0) except row 0 which is Sea (biome 0, water 1).
            biome = bytearray(pixels * pixels)
            water = bytearray(pixels * pixels)
            for y in range(pixels):
                for x in range(pixels):
                    i = y * pixels + x
                    if y == 0:
                        biome[i], water[i] = 0, 1
                    elif x < pixels // 2:
                        biome[i], water[i] = 6, 0  # Grassland
                    else:
                        biome[i], water[i] = 8, 0  # Desert
            (golden / "continent").mkdir()
            (golden / "continent/biome.u8").write_bytes(bytes(biome))
            (golden / "continent/water.u8").write_bytes(bytes(water))
            (golden / "manifest.json").write_text(json.dumps({
                "world": {
                    "seed": 19, "size": size, "radius": radius, "generatorVersion": 108,
                    "biomes": ["Sea", "IceField", "Tundra", "BorealForest", "ColdSteppe", "TemperateForest", "Grassland", "Shrubland", "Desert", "Rainforest", "Alpine"],
                    "biomeColours": ["#2c5560"] * 11,
                },
                "continent": {"pixels": pixels, "metresPerPixel": mpp},
            }))
            (golden / "places.json").write_text(json.dumps({"towns": []}))
            (golden / "drainage.json").write_text(json.dumps({"reaches": [
                {"id": 0, "width": 8.0, "points": [-4000, 0, -4000, 4000, -4000, 8000]},
            ]}))

            checker = DataCheck(Library(golden_dir=golden))
            preview = checker.wildlife_preview()
            self.assertEqual(preview["world"]["seed"], 19)
            self.assertGreater(preview["summary"]["totalNeutralHerds"], 0)
            self.assertGreater(preview["summary"]["overlapKm2"], 0)
            desert = next(b for b in preview["biomes"] if b["name"] == "Desert")
            self.assertEqual(desert["status"], "overlap")
            grassland = next(b for b in preview["biomes"] if b["name"] == "Grassland")
            self.assertEqual(grassland["status"], "neutral")
            self.assertTrue(any(b["id"] == "line-shag" and b["countryKm2"] > 0 for b in preview["birds"]))

            herds = checker.wildlife_herds(-6000, 0, 6000, 6000)
            self.assertFalse(herds["truncated"])
            self.assertGreater(len(herds["herds"]), 0)
            for herd in herds["herds"]:
                self.assertGreaterEqual(herd["x"], -6000)
                self.assertLessEqual(herd["x"], 6000)
                self.assertGreaterEqual(herd["z"], 0)
                self.assertLessEqual(herd["z"], 6000)
            with self.assertRaises(BadRequestError):
                checker.wildlife_herds("not-a-number", 0, 100, 100)

            # R10616-1: a reach whose stream has sunk dry (dry: [0, N]) supplies zero banks and seeds zero giant-beaver herds,
            # while the same curved reach wet seeds giant-beaver herds via RiverShaping.Shape.
            (golden / "continent/biome.u8").write_bytes(bytes([3] * (pixels * pixels)))  # all BorealForest (beaver habitat 0.6)
            (golden / "continent/water.u8").write_bytes(bytes([0] * (pixels * pixels)))
            curved_pts = [-6000, -6000, -4500, -4200, -2800, -2000, -1000, 500, 1200, 3000, 3800, 5600]
            (golden / "drainage.json").write_text(json.dumps({"reaches": [
                {"id": 0, "width": 10.0, "points": curved_pts, "dry": [0, len(curved_pts) // 2]},
            ]}))
            dry_preview = DataCheck(Library(golden_dir=golden)).wildlife_preview()
            dry_beaver = next(k for k in dry_preview["kinds"] if k["id"] == "giant-beaver")
            self.assertEqual(dry_beaver["seededHerds"], 0)

            (golden / "drainage.json").write_text(json.dumps({"reaches": [
                {"id": 0, "width": 10.0, "points": curved_pts},
            ]}))
            wet_preview = DataCheck(Library(golden_dir=golden)).wildlife_preview()
            wet_beaver = next(k for k in wet_preview["kinds"] if k["id"] == "giant-beaver")
            self.assertGreater(wet_beaver["seededHerds"], 0)
        with tempfile.TemporaryDirectory() as temp, self.assertRaises(NotFoundError):
            DataCheck(Library(golden_dir=Path(temp))).wildlife_preview()

    def test_people_validate_and_preview(self):
        checker = DataCheck(Library())
        for rel in (
            "content/game/people/settlements.json",
            "content/game/people/roles.json",
            "content/game/people/cultures.json",
            "content/game/people/looks.json",
            "content/game/people/schedules.json",
            "content/game/people/notables.json",
        ):
            result = checker.validate({"path": rel, "content": (StudioManifestTests.ROOT / rel).read_text(encoding="utf-8")})
            self.assertTrue(result["ok"], f"{rel} failed validation: {result['errors']}")

        # A broken cross-file palette reference in cultures.json, schedule reference in roles.json, and role reference in notables.json must be rejected.
        bad_cultures = (StudioManifestTests.ROOT / "content/game/people/cultures.json").read_text(encoding="utf-8").replace("slate-blue", "no-such-palette")
        rejected = checker.validate({"path": "content/game/people/cultures.json", "content": bad_cultures})
        self.assertFalse(rejected["ok"])
        bad_roles = (StudioManifestTests.ROOT / "content/game/people/roles.json").read_text(encoding="utf-8").replace("\"shopkeeper\"", "\"no-such-schedule\"")
        rejected_roles = checker.validate({"path": "content/game/people/roles.json", "content": bad_roles})
        self.assertFalse(rejected_roles["ok"])
        bad_notables = (StudioManifestTests.ROOT / "content/game/people/notables.json").read_text(encoding="utf-8").replace("\"reckoner\"", "\"no-such-role\"")
        rejected_notables = checker.validate({"path": "content/game/people/notables.json", "content": bad_notables})
        self.assertFalse(rejected_notables["ok"])

        with tempfile.TemporaryDirectory() as temp:
            golden = Path(temp)
            (golden / "manifest.json").write_text(json.dumps({"world": {"seed": 19, "generatorVersion": 108, "radius": 275000}}))
            (golden / "drainage.json").write_text(json.dumps({
                "reaches": [
                    {"id": 0, "key": "reach:100:200", "downstream": -1, "catchmentKm2": 5000.0, "points": [0, 0, 1000, 1000]},
                ],
            }))
            (golden / "places.json").write_text(json.dumps({
                "settlements": [
                    {"key": "town:Port Lee", "name": "Port Lee", "kind": "Port", "reason": "Mouth", "x": 100, "z": 200, "reach": 0, "capital": True, "farmed": False},
                    {"key": "town:Alder Reach", "name": "Alder Reach", "kind": "Town", "reason": "Confluence", "x": -109078, "z": 138606.9, "reach": 0, "capital": False, "farmed": True},
                    {"key": "village:Kettlewell", "name": "Kettlewell", "kind": "Village", "reason": "StreamMeeting", "x": -4000, "z": 3000, "reach": 0, "capital": False, "farmed": True},
                    {"key": "village:Belle Rive", "name": "Belle Rive", "kind": "Village", "reason": "Crossroads", "x": 4500, "z": -2000, "reach": -1, "capital": False, "farmed": True},
                    {"key": "tradingpost:Cairn Post", "name": "Cairn Post", "kind": "TradingPost", "reason": "PassFoot", "x": 9000, "z": -3000, "reach": -1, "capital": False, "farmed": False},
                ],
            }))
            towns_dir = golden / "towns"
            towns_dir.mkdir()
            (towns_dir / "index.json").write_text(json.dumps({
                "towns": [
                    {"key": "town:Alder Reach", "slug": "alder-reach", "name": "Alder Reach", "kind": "Town", "columns": 3, "rows": 3, "fit": "Level"},
                    {"key": "village:Kettlewell", "slug": "kettlewell", "name": "Kettlewell", "kind": "Village", "columns": 2, "rows": 2, "fit": "Level"},
                    {"key": "village:Belle Rive", "slug": "belle-rive", "name": "Belle Rive", "kind": "Village", "columns": 1, "rows": 1, "fit": "Level"},
                ],
            }))
            # Complete 2x2 village export WITH cells (including a superseded pre-#11727 layout) and 1x1 Crossroads village export WITH cells.
            (towns_dir / "kettlewell.json").write_text(json.dumps({
                "key": "village:Kettlewell",
                "slug": "kettlewell",
                "name": "Kettlewell",
                "kind": "Village",
                "inland": False,
                "x": -4000,
                "z": 3000,
                "height": 8,
                "facing": [1.0, 0.0],
                "arrival": {"side": "south", "column": 0, "row": 1},
                "grid": {"columns": 2, "rows": 2, "acrossMin": -32, "fit": "Level"},
                "plan": {"source": "rules"},
                "cells": [
                    {"column": 0, "row": 0, "block": "village-houses", "turn": 0, "flip": False, "level": 8},
                    {"column": 0, "row": 1, "block": "village-store", "turn": 0, "flip": False, "level": 8},
                    {"column": 1, "row": 0, "block": "village-yard", "turn": 90, "flip": False, "level": 8},
                    {"column": 1, "row": 1, "block": "village-inn", "turn": 90, "flip": False, "level": 8},
                ],
            }))
            (towns_dir / "belle-rive.json").write_text(json.dumps({
                "key": "village:Belle Rive",
                "slug": "belle-rive",
                "name": "Belle Rive",
                "kind": "Village",
                "inland": True,
                "x": 4500,
                "z": -2000,
                "height": 10,
                "facing": [1.0, 0.0],
                "arrival": {"side": "south", "column": 0, "row": 0},
                "grid": {"columns": 1, "rows": 1, "acrossMin": -16, "fit": "Level"},
                "plan": {"source": "rules"},
                "cells": [
                    {"column": 0, "row": 0, "block": "village-inn", "turn": 0, "flip": False, "level": 10},
                ],
            }))
            (towns_dir / "alder-reach.json").write_text(json.dumps({
                "key": "town:Alder Reach",
                "slug": "alder-reach",
                "name": "Alder Reach",
                "kind": "Town",
                "inland": False,
                "x": -109078,
                "z": 138606.9,
                "height": 8,
                "facing": [-0.4423, -0.8969],
                "arrival": {"side": "south", "column": 0, "row": 2},
                "grid": {"columns": 3, "rows": 3, "acrossMin": -48, "fit": "Level"},
                "plan": {"source": "rules"},
                "cells": [
                    {"column": 0, "row": 0, "block": "houses-close", "turn": 270, "flip": True, "level": 9},
                    {"column": 0, "row": 1, "block": "inn-yard", "turn": 90, "flip": False, "level": 10},
                    {"column": 0, "row": 2, "block": "market-square", "turn": 270, "flip": False, "level": 9},
                    {"column": 1, "row": 0, "block": "houses-corner", "turn": 0, "flip": False, "level": 8},
                    {"column": 1, "row": 1, "block": "houses-tee", "turn": 180, "flip": True, "level": 9},
                    {"column": 1, "row": 2, "block": "provisioner-cross", "turn": 90, "flip": False, "level": 9},
                    {"column": 2, "row": 0, "block": "landing-quay", "turn": 0, "flip": False, "level": 8},
                    {"column": 2, "row": 1, "block": "mill-quay", "turn": 0, "flip": True, "level": 8},
                    {"column": 2, "row": 2, "block": "quay-crane", "turn": 0, "flip": True, "level": 8},
                ],
            }))
            preview = DataCheck(Library(golden_dir=golden)).people_preview()
            culture_prev = DataCheck(Library(golden_dir=golden)).culture_preview()
            self.assertEqual(preview["totals"]["settlements"], 5)
            self.assertGreater(preview["totals"]["people"], 0)
            self.assertGreater(preview["totals"]["households"], 0)
            reckoner_def = next(r for r in preview["roleDefs"] if r["id"] == "reckoner")
            self.assertTrue(reckoner_def["placed"], "reckoner role must be marked placed=true (#11727)")
            self.assertGreaterEqual(preview["roles"].get("reckoner", 0), 4, "Port Lee, Alder Reach, Kettlewell, and Belle Rive must all staff resident reckoners")
            austere_ids = {t["id"] for t in culture_prev["traditions"] if t["austere"]}
            for key in ("town:Port Lee", "town:Alder Reach", "village:Kettlewell", "village:Belle Rive"):
                p_entry = next(s for s in preview["settlements"] if s["key"] == key)
                c_entry = next(s for s in culture_prev["settlements"] if s["key"] == key)
                self.assertGreaterEqual(p_entry["roles"].get("reckoner", 0), 1, f"{key} must staff a resident reckoner in people preview")
                self.assertGreaterEqual(sum(p_entry["traditions"].get(tid, 0) for tid in austere_ids), 1, f"{key} must draw an austere Lee-wide tradition in people preview")
                self.assertGreaterEqual(c_entry["institutional"], 1, f"{key} must expose an institutional slot in culture preview")
                self.assertGreaterEqual(sum(c_entry["draws"].get(tid, 0) for tid in austere_ids), 1, f"{key} must draw an austere Lee-wide tradition in culture preview")
            alder = next(s for s in preview["settlements"] if s["key"] == "town:Alder Reach")
            self.assertGreater(alder["peopleCount"], 0)
            self.assertGreaterEqual(alder["roles"].get("millwright", 0), 1, "exported river town with mill-quay must preserve millwright even when replanned for office")
            alder_mill_works = [p["work"] for p in alder["people"] if p["role"] == "millwright"]
            self.assertTrue(alder_mill_works and all(w.startswith("2,1/mill/") for w in alder_mill_works),
                            f"replanned millwrights must stay on measured wet row 1 (2,1/mill), got {alder_mill_works}")
            self.assertGreaterEqual(preview["roles"].get("millwright", 0), 1)
            post = next(s for s in preview["settlements"] if s["key"] == "tradingpost:Cairn Post")
            self.assertGreater(post["peopleCount"], 0)

        with tempfile.TemporaryDirectory() as temp, self.assertRaises(NotFoundError):
            DataCheck(Library(golden_dir=Path(temp))).people_preview()

    def test_every_checked_collection_names_the_check(self):
        manifest = json.loads((StudioManifestTests.ROOT / "asset-studio.json").read_text())
        checked_collections = [c for c in manifest["dataCollections"] if c.get("validate")]
        self.assertEqual({c["source"]["path"] for c in checked_collections}, set(COLLECTIONS))
        for collection in checked_collections:
            path = collection["source"]["path"]
            self.assertEqual(collection["validate"], {"service": "wandering-api", "endpoint": "/api/data/validate"})
            allowed_keys = {COLLECTIONS[path][0]}
            if path == "content/game/music/catalog.json":
                allowed_keys.add("tracks")
            self.assertIn(collection["source"]["collectionPath"], allowed_keys)


class StudioManifestTests(unittest.TestCase):
    """The repository's Asset Studio files, read as they are."""

    ROOT = Path(__file__).resolve().parents[3]

    def test_style_carries_the_palette_the_stylisers_read(self):
        style = json.loads((self.ROOT / "authoring/style.json").read_text())
        palette = json.loads((self.ROOT / "content/style/palette.json").read_text())
        self.assertEqual(style["palette"]["ramps"], palette["ramps"])

    def test_every_plugin_bundle_is_built(self):
        manifest = json.loads((self.ROOT / "asset-studio.json").read_text())
        for plugin in manifest["plugins"]:
            module = plugin["uiModule"]
            if plugin.get("apiProxy"):
                self.assertTrue(module.startswith("plugin/"), module)
                self.assertTrue((PLUGINS / module.removeprefix("plugin/")).is_file(), module)
            else:
                self.assertTrue(module.startswith("authoring/tools/cms/web/dist/"), module)
                self.assertTrue((self.ROOT / module).is_file(), module)

    def test_the_stylesheet_stays_inside_the_plugin_root(self):
        css = re.sub(r"/\*.*?\*/", "", (Path(__file__).parent / "web/style.css").read_text(), flags=re.S)
        opened = css.index(".wandering-cms {")
        self.assertEqual(css[:opened].strip(), "")
        depth = 0
        for at, char in enumerate(css[opened:], opened):
            depth += {"{": 1, "}": -1}.get(char, 0)
            self.assertGreaterEqual(depth, 0, f"unmatched brace near {css[max(0, at - 60):at]!r}")
            if depth == 0 and char == "}":
                self.assertEqual(css[at + 1:].strip(), "", f"rules after the root closes near {css[at:at + 80]!r}")
                break
        self.assertEqual(depth, 0)


if __name__ == "__main__":
    unittest.main()
