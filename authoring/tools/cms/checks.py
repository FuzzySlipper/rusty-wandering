"""The product checks the service runs (#11517, #11519): small dotnet tools that compile the product's own readers, built on
demand and rebuilt first when any file they are compiled from is newer than their build."""

import subprocess
from pathlib import Path

from router import ConflictError

BUILD_TIMEOUT_S = 300


def ensure_built(repo: Path, project: str, dll: str, sources, lock, what: str) -> Path:
    """`dll` under `repo`, built from `project` first when missing or older than any file under `sources`; one build at a time."""
    built_dll = repo / dll
    build = f"dotnet build {project} -c Release"
    with lock:
        built = built_dll.stat().st_mtime if built_dll.is_file() else None
        stale = built is None or any(
            path.stat().st_mtime > built
            for source in sources
            for path in ((repo / source).rglob("*") if (repo / source).is_dir() else [repo / source])
            if path.is_file() and "/bin/" not in path.as_posix() and "/obj/" not in path.as_posix())
        if stale:
            try:
                process = subprocess.run(build.split(), cwd=repo, capture_output=True, text=True, timeout=BUILD_TIMEOUT_S)
            except (OSError, subprocess.SubprocessError) as error:
                raise ConflictError(f"{what} could not be built ({error}): run {build}.")
            if process.returncode or not built_dll.is_file():
                tail = [line for line in process.stdout.splitlines() if "error" in line][-3:]
                raise ConflictError(f"{what} does not build: {' '.join(tail) or 'run ' + build}.")
    return built_dll
