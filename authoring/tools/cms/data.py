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
# A tradition's linked art: each field, and whether it links an image (else a mesh).
CULTURE_ART = {"emblemArt": True, "muralArt": True, "altarArt": False, "displayArt": False, "waysideArt": False}
IMAGE_SUFFIXES = (".png", ".jpg", ".jpeg", ".webp")
MESH_SUFFIXES = (".glb", ".gltf", ".prop-mesh.json")
MANIFEST = "asset-studio.json"
# What the culture preview reads from the golden-seed export.
CULTURE_EXPORT = ("places.json", "drainage.json", "manifest.json")


class Checker:
    """A dotnet tool that reads a candidate file as its owner does and prints {"problems": [...]}."""

    def __init__(self, what, project, dll, sources, arguments):
        self.what, self.project, self.dll, self.sources, self.arguments = what, project, dll, sources, arguments


PRODUCT = Checker("The data check", "authoring/tools/cms/DataCheck", "authoring/tools/cms/DataCheck/bin/Release/net10.0/DataCheck.dll",
                  ("authoring/tools/cms/DataCheck", "src/CraftSurvive.Game/Modules/Towns", "src/CraftSurvive.Game/Modules/WorldGen",
                   "Directory.Build.props"),
                  lambda repo, path, candidate: [str(repo / CONTENT), path.removeprefix(CONTENT), str(candidate)])
GLOBE = Checker("The globe names check", "authoring/tools/WorldSketch", "authoring/tools/WorldSketch/bin/Release/net10.0/WorldSketch.dll",
                ("authoring/tools/WorldSketch",),
                lambda repo, path, candidate: ["--design", str(repo / GLOBE_DESIGN), "--check-names", str(candidate)])

# Each checked file, from the repository root: the key its records sit under, and who reads it.
COLLECTIONS = {
    "content/game/towns/people.json": ("people", PRODUCT),
    "content/game/towns/services.json": ("services", PRODUCT),
    "content/game/settlements/names.json": ("kinds", PRODUCT),
    "content/game/culture/catalog.json": ("traditions", PRODUCT),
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

    def _file(self, path):
        relative = str(path or "").replace("\\", "/")
        if relative not in COLLECTIONS:
            raise BadRequestError(f"No check reads {path!r}: it checks {', '.join(COLLECTIONS)}.")
        return relative

    def candidate(self, relative, content, record_id, record):
        """The whole file to check: `content` when it is the file, else the file as it stands with the record put in."""
        key = COLLECTIONS[relative][0]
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
            index = int(record_id)
            collection[index:index + 1] = [record if record is not None else sent]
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
        stamp = tuple(path.stat().st_mtime_ns for path in [self.library.repo / CULTURE_CATALOG, dll, *(golden / name for name in CULTURE_EXPORT)])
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


def register_routes(router, workspace):
    check = DataCheck(workspace.library)
    router.post("/api/data/validate", lambda req: check.validate(req.json()))
    router.get("/api/culture/preview", lambda _req: check.culture_preview())
