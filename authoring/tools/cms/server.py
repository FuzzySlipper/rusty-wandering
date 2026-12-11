#!/usr/bin/env python3
"""Serve the Rusty Wandering authoring API to Asset Studio's world, towns and globe plugins.

Studio starts it as the project's `wandering-api` service (asset-studio.json) and proxies each plugin's requests to it:
the golden-seed export, the town blocks, the traversal spots, the globe sketch, the files under /media/ they name, and the
plugins' own bundles under /plugin/. Catalog, provenance and reviews are Studio's own.
"""

import argparse
from http import HTTPStatus
from http.server import SimpleHTTPRequestHandler, ThreadingHTTPServer
import gzip
import json
import socket
import subprocess
from pathlib import Path
from urllib.parse import unquote, urlsplit

from cache import FileCache
import data as data_module
import golden as golden_module
import inspect_asset as inspect_module
from golden import GoldenStore
from library import CMS, REPO, Library
import towns as towns_module
import traversal as traversal_module
import worldsketch as worldsketch_module
from router import Router

# The plugins' bundles (web/dist, tracked), which Studio loads through the service as plugin/NAME.mjs.
PLUGIN_MOUNT = "/plugin/"
PLUGINS = CMS / "web/dist"
SERVICE = "Rusty Wandering API"
# Studio passes the port it picked; the default is for running the service by hand.
DEFAULT_PORT = 8790
# Studio reaches the service on loopback and proxies it to the LAN; it never listens on every interface itself.
DEFAULT_HOST = "127.0.0.1"
GIT_TIMEOUT_S = 5
# JSON answers larger than this go gzipped to a browser that accepts it (the export's cave list is megabytes).
GZIP_FROM_BYTES = 256 * 1024
# The service edits nothing in git; it reports what is uncommitted under the content the plugins show.
WATCHED = ("content/game", "content", "authoring/tools", "authoring/assets")


class Workspace:
    """Composition root: the library's roots, one file cache, and the domain stores."""

    def __init__(self, library: Library, cache: FileCache | None = None, exporter: Path | None = None):
        self.library = library
        self.cache = cache if cache is not None else FileCache()
        self.golden = GoldenStore(library, self.cache, exporter)

    def git_status(self):
        repo = self.library.repo
        try:
            process = subprocess.run(["git", "status", "--porcelain", "--untracked-files=all", "--", *WATCHED],
                                     cwd=repo, capture_output=True, text=True, timeout=GIT_TIMEOUT_S)
        except (OSError, subprocess.SubprocessError):
            return {"gitAvailable": False, "modified": []}
        if process.returncode:
            return {"gitAvailable": False, "modified": []}
        modified = [{"status": line[:2].strip() or "M", "path": line[3:].strip()} for line in process.stdout.splitlines() if len(line) > 3]
        return {"gitAvailable": True, "modified": modified}


def create_router(workspace: Workspace) -> Router:
    router = Router()
    router.get("/health", lambda _req: {"service": SERVICE})
    # The plugins rebase every string in a JSON answer that starts with one of these, so it is reached through Studio.
    router.get("/api/mounts", lambda _req: {"mounts": [*workspace.library.mounts, PLUGIN_MOUNT]})
    router.get("/api/workspace/status", lambda _req: workspace.git_status())
    data_module.register_routes(router, workspace)
    golden_module.register_routes(router, workspace)
    inspect_module.register_routes(router, workspace)
    traversal_module.register_routes(router, workspace)
    towns_module.register_routes(router, workspace)
    worldsketch_module.register_routes(router, workspace)
    return router


class Handler(SimpleHTTPRequestHandler):
    workspace: Workspace
    router: Router

    def log_message(self, format, *args):
        pass

    def end_headers(self):
        self.send_header("Cache-Control", "no-cache")
        super().end_headers()

    def send_data(self, data, content_type, status=HTTPStatus.OK, headers=None):
        self.send_response(status)
        self.send_header("Content-Type", content_type)
        self.send_header("Content-Length", str(len(data)))
        for name, value in (headers or {}).items():
            self.send_header(name, value)
        self.end_headers()
        self.wfile.write(data)

    def json_response(self, data, status=HTTPStatus.OK):
        self.send_data(json.dumps(data).encode("utf-8"), "application/json; charset=utf-8", status)

    def translate_path(self, path):
        """Media mounts serve the repository's content roots and /plugin/ the plugins' bundles; nothing else is served."""
        path = unquote(urlsplit(path).path)
        for mount, root in (*self.workspace.library.mounts.items(), (PLUGIN_MOUNT, PLUGINS)):
            if path.startswith(mount):
                root = root.resolve()
                file = (root / path.removeprefix(mount)).resolve()
                if file.is_relative_to(root):
                    return str(file)
        return str(PLUGINS / "missing")

    def guess_type(self, path):
        if str(path).endswith((".mjs", ".js")):
            return "text/javascript"
        if str(path).endswith((".glb",)):
            return "model/gltf-binary"
        if str(path).endswith((".f32", ".u8", ".i16")):
            return "application/octet-stream"
        return super().guess_type(path)

    def _read_body(self):
        try:
            length = int(self.headers.get("Content-Length") or 0)
        except ValueError:
            return b""
        return self.rfile.read(max(0, length)) if length else b""

    def _handle(self, method: str, allow_static: bool = False):
        try:
            body = None if method == "GET" else self._read_body()
            response = self.router.dispatch(method, self.path, body)
            if response is None and allow_static:
                super().do_GET()
                return
            if response is None:
                self.json_response({"error": "Not found."}, HTTPStatus.NOT_FOUND)
                return
            payload, content_type = response.encode()
            headers = dict(response.headers)
            if (len(payload) >= GZIP_FROM_BYTES and "Content-Encoding" not in headers and content_type.startswith("application/json")
                    and "gzip" in (self.headers.get("Accept-Encoding") or "")):
                payload = gzip.compress(payload, compresslevel=5)
                headers["Content-Encoding"] = "gzip"
            self.send_data(payload, content_type, response.status, headers)
        except FileNotFoundError:
            self.send_error(HTTPStatus.NOT_FOUND)
        except OSError as error:
            self.json_response({"error": str(error)}, HTTPStatus.INTERNAL_SERVER_ERROR)

    def do_GET(self):
        self._handle("GET", allow_static=True)

    def do_POST(self):
        self._handle("POST")


def make_server(host: str, port: int, workspace: Workspace) -> ThreadingHTTPServer:
    class BoundHandler(Handler):
        pass

    BoundHandler.workspace = workspace
    BoundHandler.router = create_router(workspace)
    return ThreadingHTTPServer((host, port), BoundHandler)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--host", default=DEFAULT_HOST, help="the address to bind (default loopback: Studio proxies it)")
    parser.add_argument("--port", type=int, default=DEFAULT_PORT)
    parser.add_argument("--repo", type=Path, default=REPO)
    parser.add_argument("--golden", type=Path, default=None, help="the golden-seed export folder (default authoring/assets/golden-seed)")
    parser.add_argument("--exporter", type=Path, default=None, help="the built exporter that makes cave views (default its Release build)")
    args = parser.parse_args()
    repo = args.repo.resolve()
    library = Library(repo=repo, golden_dir=args.golden.resolve() if args.golden else None)
    workspace = Workspace(library, exporter=args.exporter.resolve() if args.exporter else None)
    with make_server(args.host, args.port, workspace) as server:
        shown = socket.gethostname() if args.host == "0.0.0.0" else args.host
        print(f"{SERVICE} at http://{shown}:{server.server_port}", flush=True)
        server.serve_forever()


if __name__ == "__main__":
    main()
