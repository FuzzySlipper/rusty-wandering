"""The data collections' check (#11519): Studio's data editor (asset-studio.json `dataCollections`, each with
`validate: {"service": "wandering-api", "endpoint": "/api/data/validate"}`) asks it before saving a record, and the product's
own reader for the file answers (authoring/tools/cms/DataCheck), so a saved file reads in the game as the test lanes read it.

Studio sends the whole file as it would save it, or, for a dry run, the one record: a record is put in the file as it stands
first, under the file's collection and the record's id.
"""

import json
import subprocess
import tempfile
import threading
from pathlib import Path

from checks import ensure_built
from library import REPO
from router import BadRequestError, ConflictError

CHECK_PROJECT = "authoring/tools/cms/DataCheck"
CHECK_DLL = f"{CHECK_PROJECT}/bin/Release/net10.0/DataCheck.dll"
CHECK_SOURCES = (CHECK_PROJECT, "src/CraftSurvive.Game/Modules/Towns", "src/CraftSurvive.Game/Modules/WorldGen", "Directory.Build.props")
CHECK_TIMEOUT_S = 60
CONTENT = "content/game/"
# Each checked file, under content/game, and the key its records sit under.
COLLECTIONS = {
    "towns/people.json": "people",
    "towns/services.json": "services",
    "settlements/names.json": "kinds",
}


class DataCheck:
    def __init__(self, library):
        self.library = library
        # The check is the service's own checkout's code; the files are the library's content.
        self.code = REPO
        self.build_lock = threading.Lock()

    def _file(self, path):
        relative = str(path or "").replace("\\", "/")
        if relative.startswith(CONTENT):
            relative = relative[len(CONTENT):]
        if relative not in COLLECTIONS:
            raise BadRequestError(f"No check reads {path!r}: it checks {', '.join(CONTENT + name for name in COLLECTIONS)}.")
        return relative

    def candidate(self, relative, content, record_id, record):
        """The whole file to check: `content` when it is the file, else the file as it stands with the record put in."""
        key = COLLECTIONS[relative]
        try:
            sent = json.loads(content) if content else None
        except json.JSONDecodeError as error:
            raise BadRequestError(f"The content is not JSON: {error}")
        if isinstance(sent, dict) and key in sent:
            return content
        if record_id in (None, ""):
            raise BadRequestError("Send the whole file, or a record with its id.")
        current = json.loads((self.library.content / relative).read_text(encoding="utf-8"))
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
        dll = ensure_built(self.code, CHECK_PROJECT, CHECK_DLL, CHECK_SOURCES, self.build_lock, "The data check")
        with tempfile.NamedTemporaryFile("w", suffix=".json", encoding="utf-8", delete=False) as file:
            file.write(text)
            candidate = Path(file.name)
        try:
            process = subprocess.run(["dotnet", str(dll), str(self.library.content), relative, str(candidate)],
                                     cwd=self.code, capture_output=True, text=True, timeout=CHECK_TIMEOUT_S)
        except (OSError, subprocess.SubprocessError) as error:
            raise ConflictError(f"The data check did not run: {error}")
        finally:
            candidate.unlink(missing_ok=True)
        if process.returncode:
            raise ConflictError(f"The data check failed: {(process.stderr or process.stdout).strip()[-300:]}")
        problems = json.loads(process.stdout)["problems"]
        return {"ok": not problems, "errors": [{"path": "", "message": problem} for problem in problems], "warnings": []}


def register_routes(router, workspace):
    check = DataCheck(workspace.library)
    router.post("/api/data/validate", lambda req: check.validate(req.json()))
