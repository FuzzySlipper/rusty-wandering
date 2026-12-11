"""Town blocks (#11401): every authored block in content/game/towns/blocks with the kit pieces it places, and the interior
blocks (#11406) in content/game/towns/interiors that fill a building's room for its trade.

The page draws them, and edits a block within the rules (#11517): every save is checked first by the town block check
(authoring/tools/towns/BlockCheck), which runs the product's own validator (Modules/Towns/TownBlocks.cs, the one tests/Towns
runs) over the content with the edited block in place, and a block with a problem is refused. The listing itself only
reports what it can see without that validator: a piece or building the kit lacks.

The pieces garden_pieces.py lays (#11423) are its own: the page shows them read-only, and a save keeps them as they were.
"""

import importlib.util
import json
import re
import subprocess
import tempfile
import threading
from http import HTTPStatus
from pathlib import Path

from cache import dir_stamp
from library import CONTENT_MOUNT, REPO
from router import BadRequestError, ConflictError, NotFoundError, Response

BLOCKS = "towns/blocks"
INTERIORS = "towns/interiors"
KIT = "towns/kit.json"
CHECK_PROJECT = "authoring/tools/towns/BlockCheck"
CHECK_DLL = f"{CHECK_PROJECT}/bin/Release/net10.0/BlockCheck.dll"
CHECK_BUILD = f"dotnet build {CHECK_PROJECT} -c Release"
# What the check is compiled from: a newer file than its build is rebuilt before the next check.
CHECK_SOURCES = (CHECK_PROJECT, "src/CraftSurvive.Game/Modules/Towns", "src/CraftSurvive.Game/Modules/WorldGen", "Directory.Build.props")
CHECK_TIMEOUT_S = 60
BUILD_TIMEOUT_S = 300
GIT_TIMEOUT_S = 5
KEY = re.compile(r"^[a-z0-9][a-z0-9-]{0,63}$")
# What the listing adds to a block's file, which a save leaves out again.
LISTED = ("file", "missing", "error")
GARDENS = "authoring/tools/towns/garden_pieces.py"


def _garden_pieces(repo: Path):
    """garden_pieces.py, for the pieces it lays and the blocks' own JSON layout, so neither is written twice."""
    spec = importlib.util.spec_from_file_location("garden_pieces", repo / GARDENS)
    module = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(module)
    return module


class TownStore:
    def __init__(self, library, cache):
        self.library = library
        self.cache = cache
        # The check and garden_pieces.py are the service's own checkout's code; the blocks are the library's content.
        self.code = REPO
        self.gardens = _garden_pieces(self.code)
        # One check build at a time; checks themselves are a second each and run side by side.
        self.build_lock = threading.Lock()

    def blocks(self):
        root = self.library.content / BLOCKS
        interiors = self.library.content / INTERIORS
        kit_file = self.library.content / KIT
        stamp = (dir_stamp(root, "*.json"), dir_stamp(interiors, "*.json"), dir_stamp(kit_file.parent, kit_file.name))
        return self.cache.get(("town-blocks",), stamp, lambda: self._load(root, interiors, kit_file))

    def _interiors(self, root, kit):
        interiors = []
        for path in sorted(root.glob("*.json")) if root.is_dir() else []:
            try:
                interior = self.cache.json(path)
            except ValueError as error:
                interiors.append({"key": path.stem, "file": self.library.rel(path), "error": f"not JSON: {error}"})
                continue
            missing = sorted({piece.get("piece") for piece in interior.get("pieces", []) if piece.get("piece") not in kit})
            interiors.append(interior | {"file": self.library.rel(path), "missing": missing})
        return interiors

    def _load(self, root, interiors_root, kit_file):
        kit = (self.cache.json(kit_file, {}) or {}).get("pieces") or {}
        blocks = []
        for path in sorted(root.glob("*.json")) if root.is_dir() else []:
            try:
                block = self.cache.json(path)
            except ValueError as error:
                blocks.append({"key": path.stem, "file": self.library.rel(path), "error": f"not JSON: {error}"})
                continue
            used = [fill for building in block.get("buildings", []) for fill in building.get("fill", [])]
            used += [piece.get("piece") for piece in block.get("pieces", [])]
            missing = sorted({key for key in used if key not in kit})
            blocks.append(block | {"file": self.library.rel(path), "missing": missing})
        return {
            "blocks": blocks,
            "interiors": self._interiors(interiors_root, kit),
            "kit": {key: {"kind": piece.get("kind"), "mesh": CONTENT_MOUNT + piece["mesh"], "bounds": piece.get("bounds"),
                          "entrance": piece.get("entrance"), "keeper": piece.get("keeper"), "counter": piece.get("counter", False),
                          "space": piece.get("space"), "clear": piece.get("clear"),
                          "design": piece.get("design"), "set": piece.get("set"), "variant": piece.get("variant"),
                          "settlements": piece.get("settlements"), "wealth": piece.get("wealth"),
                          "wear": {level: CONTENT_MOUNT + wear["mesh"] for level, wear in piece.get("wear", {}).items()},
                          "wheel": {"mesh": CONTENT_MOUNT + piece["wheel"]["mesh"], "pit": CONTENT_MOUNT + piece["wheel"]["pit"]["mesh"],
                                    "axle": piece["wheel"]["axle"]} if piece.get("wheel") else None}
                    for key, piece in kit.items() if piece.get("mesh")},
            "blockMetres": 32,
            "tileMetres": 2,
            # The pieces a script lays, by their key's start: the editor shows them read-only.
            "generated": [{"prefixes": list(self.gardens.GARDEN_PIECES), "by": GARDENS}],
        }

    def editing(self):
        """Where a save lands: a worktree's checkout, or the shared main one, which the editor unlocks first."""
        def git(*args):
            try:
                process = subprocess.run(["git", *args], cwd=self.library.repo, capture_output=True, text=True, timeout=GIT_TIMEOUT_S)
            except (OSError, subprocess.SubprocessError):
                return None
            return process.stdout.strip() if process.returncode == 0 else None
        git_dir, common = git("rev-parse", "--absolute-git-dir"), git("rev-parse", "--path-format=absolute", "--git-common-dir")
        return {"worktree": bool(git_dir and common and Path(git_dir) != Path(common)), "check": CHECK_DLL, "build": CHECK_BUILD}

    def _check_built(self):
        """The check's build, rebuilt first when the validator or the check has changed since."""
        repo = self.code
        dll = repo / CHECK_DLL
        with self.build_lock:
            built = dll.stat().st_mtime if dll.is_file() else None
            stale = built is None or any(
                path.stat().st_mtime > built
                for source in CHECK_SOURCES
                for path in ((repo / source).rglob("*") if (repo / source).is_dir() else [repo / source])
                if path.is_file() and "/bin/" not in path.as_posix() and "/obj/" not in path.as_posix())
            if stale:
                try:
                    process = subprocess.run(CHECK_BUILD.split(), cwd=repo, capture_output=True, text=True, timeout=BUILD_TIMEOUT_S)
                except (OSError, subprocess.SubprocessError) as error:
                    raise ConflictError(f"The town block check could not be built ({error}): run {CHECK_BUILD}.")
                if process.returncode or not dll.is_file():
                    tail = [line for line in process.stdout.splitlines() if "error" in line][-3:]
                    raise ConflictError(f"The town block check does not build: {' '.join(tail) or 'run ' + CHECK_BUILD}.")
        return dll

    def _candidate(self, key, body):
        if not KEY.match(key or ""):
            raise NotFoundError("A block's key is lower case letters, digits and dashes.")
        block = body.get("block") if isinstance(body, dict) else None
        if not isinstance(block, dict):
            raise BadRequestError("Send the block as {\"block\": {...}}.")
        if block.get("key") != key:
            raise BadRequestError(f"The block's key is {block.get('key')!r}, not {key!r}: a block is stored under its own key.")
        return {name: value for name, value in block.items() if name not in LISTED}

    def _kept_gardens(self, key, block):
        """The block with its garden pieces as the file has them: the editor never moves what garden_pieces.py lays."""
        path = self.library.content / BLOCKS / f"{key}.json"
        if not path.is_file():
            return block
        laid = [piece for piece in json.loads(path.read_text(encoding="utf-8")).get("pieces", [])
                if str(piece.get("piece", "")).startswith(self.gardens.GARDEN_PIECES)]
        own = [piece for piece in block.get("pieces", []) if not str(piece.get("piece", "")).startswith(self.gardens.GARDEN_PIECES)]
        return block | {"pieces": own + laid}

    def check(self, key, block):
        """The problems the product's validator finds with `block` in place of its file: none for a sound block."""
        dll = self._check_built()
        with tempfile.NamedTemporaryFile("w", suffix=".json", encoding="utf-8", delete=False) as file:
            file.write(self.gardens.dumps(block) + "\n")
            candidate = Path(file.name)
        try:
            process = subprocess.run(["dotnet", str(dll), str(self.library.content), key, str(candidate)],
                                     cwd=self.code, capture_output=True, text=True, timeout=CHECK_TIMEOUT_S)
        except (OSError, subprocess.SubprocessError) as error:
            raise ConflictError(f"The town block check did not run: {error}")
        finally:
            candidate.unlink(missing_ok=True)
        if process.returncode:
            raise ConflictError(f"The town block check failed: {(process.stderr or process.stdout).strip()[-300:]}")
        return json.loads(process.stdout)["problems"]

    def save(self, key, body):
        """Write a block that passes the check, in the blocks' own layout; refuse one that does not, writing nothing."""
        block = self._kept_gardens(key, self._candidate(key, body))
        if not self.editing()["worktree"] and not body.get("allowMain"):
            raise ConflictError("This is the shared main checkout: open a worktree (&wt=) to edit, or unlock editing on main.")
        problems = self.check(key, block)
        if problems:
            return Response({"error": f"{key} breaks {len(problems)} town block rule{'s' if len(problems) != 1 else ''}; nothing was saved.",
                             "issues": [{"message": problem} for problem in problems]}, HTTPStatus.UNPROCESSABLE_ENTITY)
        path = self.library.content / BLOCKS / f"{key}.json"
        if not path.is_file():
            raise NotFoundError(f"No town block {key}: the editor changes the blocks there are.")
        text = self.gardens.dumps(block) + "\n"
        unchanged = path.is_file() and path.read_text(encoding="utf-8") == text
        if not unchanged:
            path.write_text(text, encoding="utf-8")
        return {"saved": self.library.rel(path), "changed": not unchanged, "problems": []}


def register_routes(router, workspace):
    store = TownStore(workspace.library, workspace.cache)
    router.get("/api/towns/blocks", lambda _req: store.blocks() | {"editing": store.editing()})
    router.post("/api/towns/blocks/{key}/check", lambda req: {"problems": store.check(req.params["key"], store._kept_gardens(
        req.params["key"], store._candidate(req.params["key"], req.json())))})
    router.post("/api/towns/blocks/{key}", lambda req: store.save(req.params["key"], req.json()))
