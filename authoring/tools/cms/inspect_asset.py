"""What the game says about one content file, for Studio's asset inspector (the `wandering-inspector` plugin).

Studio's catalog groups content/game by folder; the game's own data joins those files to what they are: a wildlife or
style kind for a creature, a flora species for a tree mesh or bark texture, a kit piece for a town mesh, a block for a
block file. This answers those joins for one file, with the provenance entries in content/*.sources.json that name it.
"""

from __future__ import annotations

from collections import defaultdict
import json
import re
from pathlib import Path, PurePosixPath

from cache import dir_stamp
from router import BadRequestError

GAME = "content/game/"
PROVENANCE_GLOB = "*.sources.json"
EXTRA_PROVENANCE = ("game/towns/audio-provenance.json",)
PATH_PATTERN = re.compile(r"(?:content/game/|content/|authoring/)?[\w.\-/]+\.[a-z0-9]{2,5}|(?:content|authoring)/[\w.\-/]+/?")
# A provenance entry is summarised, not dumped whole.
MAX_ENTRY_CHARS = 4000
SPECIES_MESH = re.compile(r"^(?P<species>.+?)-p?\d+(?:-far)?\.prop-mesh\.json$")
FLORA_TEXTURE = re.compile(r"^(?P<name>.+)-(?P<part>bark|leaves)\.png$")


def compact(value, limit=MAX_ENTRY_CHARS):
    text = json.dumps(value)
    return value if len(text) <= limit else {"summary": text[:limit] + "…"}


class ProvenanceIndex:
    """Every file path the provenance files name, with the entry (and its JSON pointer) that names it."""

    def __init__(self, library):
        self.library = library
        self.by_path: dict[str, list[dict]] = defaultdict(list)
        meta = library.repo / "content"
        files = sorted(meta.glob(PROVENANCE_GLOB)) + [meta / extra for extra in EXTRA_PROVENANCE if (meta / extra).is_file()]
        for file in files:
            try:
                data = json.loads(file.read_text(encoding="utf-8"))
            except (OSError, json.JSONDecodeError):
                continue
            self.walk(library.rel(file), data, "")

    def walk(self, source: str, node, pointer: str):
        if isinstance(node, dict):
            named = set()
            for key, value in node.items():
                strings = [value] if isinstance(value, str) else [v for v in value if isinstance(v, str)] if isinstance(value, list) else []
                for text in strings:
                    for match in PATH_PATTERN.findall(text):
                        path = match.strip().rstrip(",;:)/")
                        if path.startswith(("content/", "authoring/")) and path not in named:
                            named.add(path)
                            self.by_path[path].append({"source": source, "pointer": pointer or "/", "field": key,
                                                       "entry": compact({k: v for k, v in node.items() if not isinstance(v, (dict, list)) or len(json.dumps(v)) < 400})})
            for key, value in node.items():
                if isinstance(value, (dict, list)):
                    self.walk(source, value, f"{pointer}/{key}")
        elif isinstance(node, list):
            for index, value in enumerate(node):
                self.walk(source, value, f"{pointer}/{index}")

    def for_path(self, rel: str) -> list[dict]:
        """Entries naming the file itself or a folder it is in."""
        found, parts = [], rel.split("/")
        for end in range(len(parts), 1, -1):
            found.extend(self.by_path.get("/".join(parts[:end]), ()))
        return found


class AssetInspector:
    def __init__(self, library, cache):
        self.library = library
        self.cache = cache

    def provenance(self) -> ProvenanceIndex:
        meta = self.library.repo / "content"
        stamp = (dir_stamp(meta, PROVENANCE_GLOB), dir_stamp(meta, EXTRA_PROVENANCE[0]))
        return self.cache.get(("inspect-provenance",), stamp, lambda: ProvenanceIndex(self.library))

    def game_json(self, relative: str, default=None):
        return self.cache.json(self.library.content / relative, default)

    def inspect(self, path: str | None) -> dict:
        if not path:
            raise BadRequestError("Name the file: ?path=content/game/….")
        rel = PurePosixPath(path).as_posix()
        if rel.startswith("/") or ".." in PurePosixPath(rel).parts:
            raise BadRequestError("A path is relative to the repository.")
        data, links = [], []
        if rel.startswith(GAME):
            self.describe(rel.removeprefix(GAME), data, links)
        return {"path": rel, "data": data, "links": links, "provenance": self.provenance().for_path(rel)}

    def describe(self, game: str, data: list, links: list):
        parts = game.split("/")
        name = parts[-1]
        if parts[0] == "creatures" and len(parts) > 2:
            self.creature(parts[1], data)
        elif parts[:2] in (["models", "trees"], ["models", "scatter"]) and (found := SPECIES_MESH.match(name)):
            self.species(found["species"], data)
        elif parts[:2] == ["textures", "trees"] and (found := FLORA_TEXTURE.match(name)):
            flora = self.game_json("flora/catalog.json", {}) or {}
            key = "bark" if found["part"] == "bark" else "leaves"
            for species, definition in (flora.get("species") or {}).items():
                if definition.get(key) == found["name"]:
                    self.species(species, data)
        elif parts[0] == "towns":
            self.town(parts, game, data, links)

    def creature(self, key: str, data: list):
        folder = f"creatures/{key}/"
        for kind in (self.game_json("wildlife/kinds.json", {}) or {}).get("kinds", []):
            if kind.get("id") == key or str((kind.get("mesh") or {}).get("file", "")).startswith(folder):
                data.append({"label": f"Wildlife kind {kind.get('id')}", "source": "content/game/wildlife/kinds.json", "value": kind})
        for kind in (self.game_json("creatures/style-kinds.json", {}) or {}).get("kinds", []):
            if isinstance(kind, dict) and (str(kind.get("mesh", "")).startswith(folder) or key in (kind.get("id"), kind.get("name"), kind.get("species"))):
                data.append({"label": "Style kind", "source": "content/game/creatures/style-kinds.json", "value": kind})
        for manifest in sorted((self.library.content / folder).glob("*.manifest.json")):
            value = self.cache.json(manifest, {}) or {}
            data.append({"label": "Manifest", "source": self.library.rel(manifest),
                         "value": {"species": value.get("species"), "family": value.get("family"), "clips": sorted((value.get("clips") or {}).keys())}})

    def species(self, key: str, data: list):
        flora = self.game_json("flora/catalog.json", {}) or {}
        definition = (flora.get("species") or {}).get(key)
        if definition is None:
            return
        value = {"species": definition}
        if definition.get("bark") in (flora.get("barks") or {}):
            value["bark"] = flora["barks"][definition["bark"]]
        if definition.get("leaves") in (flora.get("foliage") or {}):
            value["foliage"] = flora["foliage"][definition["leaves"]]
        data.append({"label": f"Flora species {key}", "source": "content/game/flora/catalog.json", "value": value})

    def town(self, parts: list[str], game: str, data: list, links: list):
        if parts[1:2] == ["kit"]:
            kit = self.game_json("towns/kit.json", {}) or {}
            for key, piece in (kit.get("pieces") or {}).items():
                meshes = {piece.get("mesh"), *((wear or {}).get("mesh") for wear in (piece.get("wear") or {}).values())}
                if game in meshes or (parts[-1].endswith(".png") and parts[-1] in json.dumps(piece)):
                    data.append({"label": f"Kit piece {key}", "source": "content/game/towns/kit.json", "value": piece})
        elif parts[1:2] in (["blocks"], ["interiors"]) and parts[-1].endswith(".json"):
            block = self.cache.json(self.library.content / game, {}) or {}
            key = Path(parts[-1]).stem
            kind = "block" if parts[1] == "blocks" else "interior"
            data.append({"label": f"Town {kind} {key}", "source": f"content/game/{game}",
                         "value": {"role": block.get("role"), "size": block.get("size"), "buildings": len(block.get("buildings", [])),
                                   "pieces": len(block.get("pieces", []))}})
            links.append({"plugin": "towns", "view": f"/town-blocks/{'interior:' if kind == 'interior' else ''}{key}", "label": f"Open the {kind} in Towns"})


def register_routes(router, workspace):
    inspector = AssetInspector(workspace.library, workspace.cache)
    router.get("/api/inspect", lambda req: inspector.inspect(req.arg("path")))
