"""The data collections' check (#11519): Studio's data editor (asset-studio.json `dataCollections`, each with
`validate: {"service": "wandering-api", "endpoint": "/api/data/validate"}`) asks it before saving a record, and the product's
own reader for the file answers (authoring/tools/cms/DataCheck), so a saved file reads in the game as the test lanes read it.
The globe's names (#11520) are WorldSketch's, so WorldSketch's own reader answers for them (`--check-names`), against the
design they name.

Studio sends the whole file as it would save it, or, for a dry run, the one record: a record is put in the file as it stands
first, under the file's collection and the record's id.

A culture tradition's linked art (#11565: emblemArt, muralArt, altarArt, displayArt, waysideArt) is an Asset Studio asset
id; past the product's reader, the check holds each to an asset of the project's catalog (asset-studio.json `catalog`) of its
kind, an image or a mesh, so Studio's asset field shows its preview.

It also serves the culture preview (#11565, `/api/culture/preview`): the golden seed's settlements in their valleys with the
traditions the product's rules draw for them, from DataCheck's `culture` mode over the catalog and the golden-seed export.
"""

import json
import subprocess
import tempfile
import threading
from pathlib import Path

from checks import ensure_built
from library import REPO
from router import BadRequestError, ConflictError, NotFoundError

CHECK_TIMEOUT_S = 60
CONTENT = "content/game/"
GLOBE_DESIGN = "authoring/tools/WorldSketch/designs/wandering-globe.json"
CULTURE_CATALOG = "content/game/culture/catalog.json"
PEOPLE_FILES = (
    "content/game/people/settlements.json",
    "content/game/people/roles.json",
    "content/game/people/cultures.json",
    "content/game/people/looks.json",
    "content/game/people/schedules.json",
    "content/game/people/notables.json",
)
WILDLIFE_KINDS = "content/game/wildlife/kinds.json"
BIRDS_KINDS = "content/game/birds/birds.json"
# A tradition's linked art: each field, and whether it links an image (else a mesh).
CULTURE_ART = {"emblemArt": True, "muralArt": True, "altarArt": False, "displayArt": False, "waysideArt": False}
IMAGE_SUFFIXES = (".png", ".jpg", ".jpeg", ".webp")
MESH_SUFFIXES = (".glb", ".gltf", ".prop-mesh.json")
MANIFEST = "asset-studio.json"
# What the culture preview reads from the golden-seed export.
CULTURE_EXPORT = ("places.json", "drainage.json", "manifest.json")
# What the wildlife preview reads from the golden-seed export.
WILDLIFE_EXPORT = ("manifest.json", "continent/biome.u8", "continent/water.u8")
WILDLIFE_OPTIONAL_EXPORT = ("places.json", "drainage.json", "drainage-shape.bin")


class Checker:
    """A dotnet tool that reads a candidate file as its owner does and prints {"problems": [...]}."""

    def __init__(self, what, project, dll, sources, arguments):
        self.what, self.project, self.dll, self.sources, self.arguments = what, project, dll, sources, arguments


PRODUCT = Checker("The data check", "authoring/tools/cms/DataCheck", "authoring/tools/cms/DataCheck/bin/Release/net10.0/DataCheck.dll",
                  ("authoring/tools/cms/DataCheck", "src/CraftSurvive.Game/Modules/Towns", "src/CraftSurvive.Game/Modules/People",
                   "src/CraftSurvive.Game/Modules/WorldGen", "src/CraftSurvive.Game/Modules/Wildlife",
                   "src/CraftSurvive.Game/Modules/Birds", "src/CraftSurvive.Game/Modules/Audio", "Directory.Build.props"),
                  lambda repo, path, candidate: [str(repo / CONTENT), path.removeprefix(CONTENT), str(candidate)])
GLOBE = Checker("The globe names check", "authoring/tools/WorldSketch", "authoring/tools/WorldSketch/bin/Release/net10.0/WorldSketch.dll",
                ("authoring/tools/WorldSketch",),
                lambda repo, path, candidate: ["--design", str(repo / GLOBE_DESIGN), "--check-names", str(candidate)])

# Each checked file, from the repository root: the key its records sit under, and who reads it.
COLLECTIONS = {
    "content/game/towns/services.json": ("services", PRODUCT),
    "content/game/settlements/names.json": ("kinds", PRODUCT),
    "content/game/culture/catalog.json": ("traditions", PRODUCT),
    "content/game/people/settlements.json": ("settlements", PRODUCT),
    "content/game/people/roles.json": ("roles", PRODUCT),
    "content/game/people/cultures.json": ("shadings", PRODUCT),
    "content/game/people/looks.json": ("profiles", PRODUCT),
    "content/game/people/schedules.json": ("schedules", PRODUCT),
    "content/game/people/notables.json": ("notables", PRODUCT),
    "content/game/wildlife/kinds.json": ("kinds", PRODUCT),
    "content/game/birds/birds.json": ("kinds", PRODUCT),
    "content/game/music/catalog.json": ("buckets", PRODUCT),
    "authoring/tools/WorldSketch/designs/wandering-globe.names.json": ("labels", GLOBE),
}


class DataCheck:
    def __init__(self, library):
        self.library = library
        # The checks are the service's own checkout's code; the files are the library's (a worktree's, when Studio saves there).
        self.code = REPO
        self.build_lock = threading.Lock()
        self.preview_lock = threading.Lock()
        self.preview = (None, None)
        self.people_lock = threading.Lock()
        self.people = (None, None)
        self.wildlife_lock = threading.Lock()
        self.wildlife = (None, None)

    def _file(self, path):
        relative = str(path or "").replace("\\", "/")
        if relative not in COLLECTIONS:
            raise BadRequestError(f"No check reads {path!r}: it checks {', '.join(COLLECTIONS)}.")
        return relative

    def candidate(self, relative, content, record_id, record):
        """The whole file to check: `content` when it is the file, else the file as it stands with the record put in."""
        key = COLLECTIONS[relative][0]
        if record_id in (None, "") and isinstance(record, dict) and key in record:
            return json.dumps(record, ensure_ascii=False)
        try:
            sent = json.loads(content) if content else None
        except json.JSONDecodeError as error:
            raise BadRequestError(f"The content is not JSON: {error}")
        if isinstance(sent, dict) and key in sent:
            return content
        if record_id in (None, ""):
            raise BadRequestError("Send the whole file, or a record with its id.")
        current = json.loads((self.library.repo / relative).read_text(encoding="utf-8"))
        collection = current.get(key)
        if isinstance(collection, dict):
            collection[str(record_id)] = record if record is not None else sent
        elif isinstance(collection, list):
            replacement = record if record is not None else sent
            match = next((i for i, item in enumerate(collection)
                          if isinstance(item, dict) and str(item.get("id", "")) == str(record_id)), None)
            if match is not None:
                collection[match] = replacement
            elif str(record_id).isdigit():
                index = int(record_id)
                collection[index:index + 1] = [replacement]
            else:
                collection.append(replacement)
        else:
            raise ConflictError(f"{relative} has no {key!r} collection.")
        return json.dumps(current, ensure_ascii=False)

    def validate(self, body):
        if not isinstance(body, dict):
            raise BadRequestError("Send {path, content, recordId, record} as Studio's data editor does.")
        relative = self._file(body.get("path"))
        text = self.candidate(relative, body.get("content"), body.get("recordId"), body.get("record"))
        checker = COLLECTIONS[relative][1]
        dll = ensure_built(self.code, checker.project, checker.dll, checker.sources, self.build_lock, checker.what)
        with tempfile.NamedTemporaryFile("w", suffix=".json", encoding="utf-8", delete=False) as file:
            file.write(text)
            candidate = Path(file.name)
        try:
            process = subprocess.run(["dotnet", str(dll), *checker.arguments(self.library.repo, relative, candidate)],
                                     cwd=self.code, capture_output=True, text=True, timeout=CHECK_TIMEOUT_S)
        except (OSError, subprocess.SubprocessError) as error:
            raise ConflictError(f"{checker.what} did not run: {error}")
        finally:
            candidate.unlink(missing_ok=True)
        if process.returncode:
            raise ConflictError(f"{checker.what} failed: {(process.stderr or process.stdout).strip()[-300:]}")
        problems = json.loads(process.stdout)["problems"]
        if not problems and relative == CULTURE_CATALOG:
            problems = self.art_problems(json.loads(text))
        return {"ok": not problems, "errors": [{"path": "", "message": problem} for problem in problems], "warnings": []}


    def _asset_files(self, asset):
        """The runtime files an asset id names: under each catalog category of its first segment, the rest of its path."""
        manifest = json.loads((self.library.repo / MANIFEST).read_text(encoding="utf-8"))
        category, _, rest = asset.partition("/")
        found = []
        for entry in manifest.get("catalog", {}).get("categories", []):
            if entry.get("id") != category or not entry.get("runtime"):
                continue
            base = self.library.repo / entry["runtime"]
            stem = base / rest
            if stem.is_dir():
                found.extend(path for path in stem.rglob("*") if path.is_file())
            elif stem.parent.is_dir():
                found.extend(path for path in stem.parent.iterdir() if path.is_file() and path.name.split(".", 1)[0] == stem.name)
        return found

    def art_problems(self, catalog):
        """Each tradition's linked art that names no catalog asset, or one of the wrong kind."""
        problems = []
        for tradition_id, tradition in (catalog.get("traditions") or {}).items():
            for field, image in CULTURE_ART.items():
                asset = str(tradition.get(field) or "").strip()
                if not asset:
                    continue
                files = [path.name.lower() for path in self._asset_files(asset)]
                kind, suffixes = ("an image", IMAGE_SUFFIXES) if image else ("a mesh", MESH_SUFFIXES)
                if not files:
                    problems.append(f"{tradition_id}'s {field} '{asset}' names no asset in Studio's catalog.")
                elif not any(name.endswith(suffixes) for name in files):
                    problems.append(f"{tradition_id}'s {field} '{asset}' is not {kind}.")
        return problems

    def culture_preview(self):
        """The culture preview, run again only when the catalog, the export or the check has changed since the last."""
        golden = self.library.golden
        missing = [name for name in CULTURE_EXPORT if not (golden / name).is_file()]
        if missing:
            raise NotFoundError(f"The golden-seed export has no {', '.join(missing)}: run the golden-seed export first.")
        dll = ensure_built(self.code, PRODUCT.project, PRODUCT.dll, PRODUCT.sources, self.build_lock, PRODUCT.what)
        watched = [
            self.library.repo / CULTURE_CATALOG,
            dll,
            *(golden / name for name in CULTURE_EXPORT),
            *sorted((self.library.content / "towns" / "blocks").glob("*.json")),
        ]
        towns_index = golden / "towns" / "index.json"
        if towns_index.is_file():
            watched.append(towns_index)
        stamp = tuple((str(path), path.stat().st_mtime_ns) for path in watched)
        with self.preview_lock:
            if self.preview[0] == stamp:
                return self.preview[1]
            try:
                process = subprocess.run(["dotnet", str(dll), "culture", str(self.library.content), str(golden)],
                                         cwd=self.code, capture_output=True, text=True, timeout=CHECK_TIMEOUT_S)
            except (OSError, subprocess.SubprocessError) as error:
                raise ConflictError(f"The culture preview did not run: {error}")
            if process.returncode:
                raise ConflictError(f"The culture preview failed: {(process.stderr or process.stdout).strip()[-300:]}")
            preview = json.loads(process.stdout)
            world = json.loads((golden / "manifest.json").read_text(encoding="utf-8")).get("world", {})
            preview["world"] = {key: world.get(key) for key in ("seed", "generatorVersion", "radius")}
            self.preview = (stamp, preview)
            return preview

    def people_preview(self):
        """The golden-seed people census preview (#11637), cached until people/culture configs, the export or DataCheck move."""
        golden = self.library.golden
        missing = [name for name in CULTURE_EXPORT if not (golden / name).is_file()]
        if missing:
            raise NotFoundError(f"The golden-seed export has no {', '.join(missing)}: run the golden-seed export first.")
        dll = ensure_built(self.code, PRODUCT.project, PRODUCT.dll, PRODUCT.sources, self.build_lock, PRODUCT.what)
        watched = [
            *(self.library.repo / rel for rel in PEOPLE_FILES),
            self.library.repo / CULTURE_CATALOG,
            dll,
            *(golden / name for name in CULTURE_EXPORT),
        ]
        towns_index = golden / "towns" / "index.json"
        if towns_index.is_file():
            watched.append(towns_index)
        stamp = tuple((str(path), path.stat().st_mtime_ns) for path in watched)
        with self.people_lock:
            if self.people[0] == stamp:
                return self.people[1]
            try:
                process = subprocess.run(["dotnet", str(dll), "people", str(self.library.content), str(golden)],
                                         cwd=self.code, capture_output=True, text=True, timeout=CHECK_TIMEOUT_S)
            except (OSError, subprocess.SubprocessError) as error:
                raise ConflictError(f"The people preview did not run: {error}")
            if process.returncode:
                raise ConflictError(f"The people preview failed: {(process.stderr or process.stdout).strip()[-300:]}")
            preview = json.loads(process.stdout)
            self.people = (stamp, preview)
            return preview

    def wildlife_preview(self):
        """The wildlife chart preview (#10616), cached until kinds.json, birds.json, the export or DataCheck moves."""
        golden = self.library.golden
        missing = [name for name in WILDLIFE_EXPORT if not (golden / name).is_file()]
        if missing:
            raise NotFoundError(f"The golden-seed export has no {', '.join(missing)}: run the golden-seed export first.")
        dll = ensure_built(self.code, PRODUCT.project, PRODUCT.dll, PRODUCT.sources, self.build_lock, PRODUCT.what)
        watched = [self.library.repo / WILDLIFE_KINDS, self.library.repo / BIRDS_KINDS, dll, *(golden / name for name in WILDLIFE_EXPORT)]
        watched.extend(golden / name for name in WILDLIFE_OPTIONAL_EXPORT if (golden / name).is_file())
        stamp = tuple((str(path), path.stat().st_mtime_ns) for path in watched)
        with self.wildlife_lock:
            if self.wildlife[0] == stamp:
                return self.wildlife[1]
            try:
                process = subprocess.run(["dotnet", str(dll), "wildlife", str(self.library.content), str(golden)],
                                         cwd=self.code, capture_output=True, text=True, timeout=CHECK_TIMEOUT_S)
            except (OSError, subprocess.SubprocessError) as error:
                raise ConflictError(f"The wildlife preview did not run: {error}")
            if process.returncode:
                raise ConflictError(f"The wildlife preview failed: {(process.stderr or process.stdout).strip()[-300:]}")
            preview = json.loads(process.stdout)
            self.wildlife = (stamp, preview)
            return preview

    def wildlife_herds(self, min_x, min_z, max_x, max_z):
        """Exact seeded wildlife herds (neutral and hostile) inside a world-metre viewport rectangle (#10616)."""
        try:
            bounds = [float(value) for value in (min_x, min_z, max_x, max_z)]
        except (TypeError, ValueError) as error:
            raise BadRequestError("Pass numeric minX, minZ, maxX and maxZ query parameters.") from error
        golden = self.library.golden
        missing = [name for name in WILDLIFE_EXPORT if not (golden / name).is_file()]
        if missing:
            raise NotFoundError(f"The golden-seed export has no {', '.join(missing)}: run the golden-seed export first.")
        dll = ensure_built(self.code, PRODUCT.project, PRODUCT.dll, PRODUCT.sources, self.build_lock, PRODUCT.what)
        try:
            process = subprocess.run(
                ["dotnet", str(dll), "wildlife-herds", str(self.library.content), str(golden), *(str(b) for b in bounds)],
                cwd=self.code, capture_output=True, text=True, timeout=CHECK_TIMEOUT_S,
            )
        except (OSError, subprocess.SubprocessError) as error:
            raise ConflictError(f"The wildlife herds query did not run: {error}")
        if process.returncode:
            raise ConflictError(f"The wildlife herds query failed: {(process.stderr or process.stdout).strip()[-300:]}")
        return json.loads(process.stdout)


def register_routes(router, workspace):
    check = DataCheck(workspace.library)
    router.post("/api/data/validate", lambda req: check.validate(req.json()))
    router.get("/api/culture/preview", lambda _req: check.culture_preview())
    router.get("/api/people/preview", lambda _req: check.people_preview())
    router.get("/api/wildlife/preview", lambda _req: check.wildlife_preview())
    router.get("/api/wildlife/herds", lambda req: check.wildlife_herds(req.arg("minX"), req.arg("minZ"), req.arg("maxX"), req.arg("maxZ")))
