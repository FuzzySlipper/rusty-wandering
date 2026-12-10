"""WorldSketch (#11494, #11503): the whole globe's planning sketch, run from the CMS and shown with its pictures and stats.

The tool (`authoring/tools/WorldSketch`) reads a world design and writes its pictures, `stats.txt` and `run.json` to a
folder under `authoring/assets/worldsketch-out/`, which the command line uses too. The tracked designs are the tool's
`designs/`; the CMS edits nothing in git, so a design edited here is saved as a working design under
`authoring/assets/worldsketch/designs/` (ignored, backed up by assets-sync.sh).
"""

import json
import re
import subprocess
import threading
import time

from router import ApiError, BadRequestError, ConflictError, NotFoundError

TOOL = "authoring/tools/WorldSketch"
TRACKED_DESIGNS = f"{TOOL}/designs"
# Both under authoring/assets.
WORKING_DESIGNS = "worldsketch/designs"
OUTPUT = "worldsketch-out"
COMMAND = f"dotnet run --project {TOOL} -c Release"
SOURCES = ("tracked", "working")
# The first run after a change to the tool builds it (half a minute or so); a sketch itself takes a few seconds.
RUN_TIMEOUT_S = 300
NAME = re.compile(r"^[a-z0-9][a-z0-9._-]{0,63}$")
FOLDER = re.compile(r"^[A-Za-z0-9][A-Za-z0-9._-]{0,127}$")
DESIGN_MAX_BYTES = 1 << 20
RUNS_LISTED = 60
# What a run may set, and the range the tool answers in seconds (a 1536-wide grid takes about four times as long as 1024).
LIMITS = {"seed": (0, 2_147_483_647), "radius": (1000, 20000), "width": (256, 1536), "random": (0, 12)}
# The detailed globe's widths (`--detail`): 5120 (about 8 km a cell) takes some 40 s (80 s smudged) and 3.5 GB; wider runs out of memory.
DETAIL_WIDTHS = (2048, 4096, 5120)
# Freedom past 1 smudges the world (WorldSketch ReliefModel.MaxFreedom).
MAX_FREEDOM = 2.0
# The tool's own values where a design leaves them out (Design.cs).
DEFAULTS = {"radius": 6371, "width": 1024}
PICTURES = ("design.png", "detail-map.png", "detail.png", "peninsula.png", "climate.png", "chaos.png", "relief.png")


def lenient_json(text):
    """The design as the tool reads it: JSON with // and /* */ comments and trailing commas."""
    out, i, n, in_string = [], 0, len(text), False
    while i < n:
        c = text[i]
        if in_string:
            out.append(c)
            if c == "\\" and i + 1 < n:
                out.append(text[i + 1])
                i += 1
            elif c == '"':
                in_string = False
        elif c == '"':
            in_string = True
            out.append(c)
        elif text.startswith("//", i):
            i = text.find("\n", i)
            if i < 0:
                break
            continue
        elif text.startswith("/*", i):
            end = text.find("*/", i + 2)
            i = n if end < 0 else end + 2
            continue
        else:
            out.append(c)
        i += 1
    return json.loads(re.sub(r",(\s*[}\]])", r"\1", "".join(out)))


class WorldSketchStore:
    def __init__(self, library):
        self.library = library
        # One sketch at a time: each fills the cores for a few seconds.
        self.run_lock = threading.Lock()

    @property
    def output(self):
        return self.library.authoring_assets / OUTPUT

    def folder(self, source):
        if source == "tracked":
            return self.library.repo / TRACKED_DESIGNS
        if source == "working":
            return self.library.authoring_assets / WORKING_DESIGNS
        raise NotFoundError("A design is tracked or working.")

    def design_file(self, source, name):
        if not NAME.match(name or ""):
            raise NotFoundError("A design's name is lower case letters, digits, dots, dashes and underscores.")
        return self.folder(source) / f"{name}.json"

    def _design_row(self, source, path):
        row = {"source": source, "name": path.stem, "path": self.library.rel(path), "modified": path.stat().st_mtime}
        try:
            data = lenient_json(path.read_text(encoding="utf-8"))
        except (OSError, ValueError) as error:
            return row | {"error": str(error)}
        # Listed with its error rather than failing the listing, so the editor can still open it and put it right.
        if not isinstance(data, dict):
            return row | {"error": "The design is not a JSON object."}
        return row | {"title": data.get("Name"), "seed": data.get("Seed", 1),
                      "radiusKm": data.get("RadiusKm", DEFAULTS["radius"]), "width": data.get("Width", DEFAULTS["width"])}

    def designs(self):
        rows = []
        for source in SOURCES:
            folder = self.folder(source)
            if folder.is_dir():
                rows += [self._design_row(source, path) for path in sorted(folder.glob("*.json")) if NAME.match(path.stem)]
        return rows

    def design(self, source, name):
        path = self.design_file(source, name)
        if not path.is_file():
            raise NotFoundError(f"No {source} design {name}.")
        return self._design_row(source, path) | {"text": path.read_text(encoding="utf-8")}

    def save(self, name, body):
        """A working design, written as given: the tool reads it, comments and all."""
        text = (body or {}).get("text")
        if not isinstance(text, str) or not text.strip():
            raise BadRequestError("A design needs its text.")
        if len(text.encode("utf-8")) > DESIGN_MAX_BYTES:
            raise BadRequestError("That design is larger than a megabyte.")
        path = self.design_file("working", name)
        if self.design_file("tracked", name).is_file():
            raise ConflictError(f"{name} is a tracked design's name; save the working copy under another.")
        try:
            data = lenient_json(text)
        except ValueError as error:
            raise BadRequestError(f"The design is not JSON: {error}") from error
        if not isinstance(data, dict):
            raise BadRequestError("A design is a JSON object, { … }.")
        path.parent.mkdir(parents=True, exist_ok=True)
        path.write_text(text, encoding="utf-8")
        return self.design("working", name)

    def _run_row(self, folder):
        info = self.library.url(folder) or ""
        run = json.loads((folder / "run.json").read_text(encoding="utf-8"))
        files = [name for name in run.get("Files", []) if (folder / name).is_file()]
        design = run.get("Design") or ""
        if design.startswith(str(self.library.repo)):
            design = self.library.rel(self.library.repo / design)
        return {"folder": folder.name, "name": run.get("Name"), "seed": run.get("Seed"), "design": design,
                "radiusKm": run.get("RadiusKm"), "freedom": run.get("Freedom"), "width": run.get("Width"), "height": run.get("Height"), "created": run.get("Created"),
                "modified": (folder / "run.json").stat().st_mtime, "base": info.rstrip("/") + "/",
                "pictures": [name for name in PICTURES if name in files], "hasStats": "stats.txt" in files,
                "detail": run.get("Detail")}

    def runs(self):
        rows = []
        if self.output.is_dir():
            for folder in self.output.iterdir():
                if folder.is_dir() and (folder / "run.json").is_file():
                    try:
                        rows.append(self._run_row(folder))
                    except (OSError, ValueError):
                        continue
        rows.sort(key=lambda row: row["modified"], reverse=True)
        return rows[:RUNS_LISTED]

    def run(self, folder):
        path = self.output / folder
        if not FOLDER.match(folder or "") or not (path / "run.json").is_file():
            raise NotFoundError(f"No sketch {folder}.")
        stats = path / "stats.txt"
        return self._run_row(path) | {"stats": stats.read_text(encoding="utf-8") if stats.is_file() else ""}

    def overview(self):
        return {"command": COMMAND, "limits": LIMITS, "detailWidths": DETAIL_WIDTHS, "defaults": DEFAULTS, "running": self.run_lock.locked(),
                "trackedFolder": TRACKED_DESIGNS, "workingFolder": f"authoring/assets/{WORKING_DESIGNS}",
                "outputFolder": f"authoring/assets/{OUTPUT}", "designs": self.designs(), "runs": self.runs()}

    def _option(self, body, key):
        value = body.get(key)
        if value is None or value == "":
            return None
        low, high = LIMITS[key]
        number = float(value)
        if not low <= number <= high:
            raise BadRequestError(f"{key} runs from {low} to {high}.")
        return int(number)

    def sketch(self, body):
        """Runs the tool on a design with the asked changes, into a folder named by them, and answers with the run."""
        body = body if isinstance(body, dict) else {}
        design = self.design(body.get("source", "tracked"), body.get("name", ""))
        options = {key: self._option(body, key) for key in LIMITS}
        peninsula = body.get("peninsula", True) is not False
        freedom = body.get("freedom")
        if freedom not in (None, ""):
            freedom = float(freedom)
            if not 0 <= freedom <= MAX_FREEDOM:
                raise BadRequestError(f"freedom runs from 0 to {MAX_FREEDOM:g}.")
        else:
            freedom = None
        detail = body.get("detail")
        if detail not in (None, "", 0) and detail not in DETAIL_WIDTHS:
            raise BadRequestError(f"detail is one of {', '.join(map(str, DETAIL_WIDTHS))}.")
        seed = options["seed"] if options["seed"] is not None else design.get("seed")
        if seed is None:
            raise BadRequestError(f"The design does not read: {design.get('error')}")
        # A working design never takes a tracked one's name, so the name alone keeps their runs apart.
        parts = [design["name"], f"seed{seed}"]
        args = ["--design", str(self.library.repo / design["path"]), "--seed", str(seed)]
        own = {"radius": design.get("radiusKm"), "width": design.get("width")}
        for key, flag, tag in (("radius", "--radius", "r"), ("width", "--width", "w"), ("random", "--random", "c")):
            value = options[key]
            if value is None:
                continue
            # Every value asked for goes to the tool; the folder names those that differ from the design's own.
            args += [flag, str(value)]
            if key not in own or value != own[key]:
                parts.append(f"{tag}{value}")
        if not peninsula:
            args.append("--no-peninsula")
            parts.append("nopeninsula")
        if freedom is not None:
            # How far the world may stray from the design's outlines (the design's own Freedom otherwise).
            args += ["--freedom", f"{freedom:g}"]
            parts.append(f"f{freedom:g}")
        if detail:
            args += ["--detail", str(detail)]
            parts.append(f"d{detail}")
        folder = "-".join(parts)
        if not self.run_lock.acquire(blocking=False):
            raise ConflictError("A sketch is already running; try again when it is done.")
        try:
            started = time.monotonic()
            try:
                process = subprocess.run(["dotnet", "run", "--project", TOOL, "-c", "Release", "--", *args, "--out", str(self.output / folder)],
                                         cwd=self.library.repo, capture_output=True, text=True, timeout=RUN_TIMEOUT_S)
            except subprocess.TimeoutExpired as error:
                raise ApiError(504, f"The sketch took longer than {RUN_TIMEOUT_S} s.") from error
            except OSError as error:
                raise ApiError(503, f"Could not run dotnet: {error}") from error
        finally:
            self.run_lock.release()
        if process.returncode:
            lines = [line for line in (process.stderr or process.stdout).splitlines() if line.strip()]
            reason = next((line for line in lines if "Exception:" in line), lines[-1] if lines else "no output")
            raise ApiError(500, f"The sketch failed: {reason.strip().removeprefix('Unhandled exception. ')}", details={"command": f"{COMMAND} -- {' '.join(args)}"})
        return self.run(folder) | {"seconds": round(time.monotonic() - started, 1)}


def register_routes(router, workspace):
    store = WorldSketchStore(workspace.library)
    router.get("/api/worldsketch", lambda _req: store.overview())
    router.get("/api/worldsketch/designs/{source}/{name}", lambda req: store.design(req.params["source"], req.params["name"]))
    router.post("/api/worldsketch/designs/working/{name}", lambda req: store.save(req.params["name"], req.json()))
    router.get("/api/worldsketch/runs/{folder}", lambda req: store.run(req.params["folder"]))
    router.post("/api/worldsketch/runs", lambda req: store.sketch(req.json()))
