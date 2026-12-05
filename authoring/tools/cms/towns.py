"""Town blocks (#11401): every authored block in content/game/towns/blocks with the kit pieces it places.

The page draws them; the product's validator (Modules/Towns/TownBlocks.cs, run by tests/Towns) holds them to the
rules. The CMS only reports what it can see without that validator: a piece or building the kit lacks.
"""

from cache import dir_stamp
from library import CONTENT_MOUNT

BLOCKS = "towns/blocks"
KIT = "towns/kit.json"


class TownStore:
    def __init__(self, library, cache):
        self.library = library
        self.cache = cache

    def blocks(self):
        root = self.library.content / BLOCKS
        kit_file = self.library.content / KIT
        stamp = (dir_stamp(root, "*.json"), dir_stamp(kit_file.parent, kit_file.name))
        return self.cache.get(("town-blocks",), stamp, lambda: self._load(root, kit_file))

    def _load(self, root, kit_file):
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
            "kit": {key: {"kind": piece.get("kind"), "mesh": CONTENT_MOUNT + piece["mesh"], "bounds": piece.get("bounds"),
                          "entrance": piece.get("entrance"), "keeper": piece.get("keeper")}
                    for key, piece in kit.items() if piece.get("mesh")},
            "blockMetres": 32,
            "tileMetres": 2,
        }


def register_routes(router, workspace):
    store = TownStore(workspace.library, workspace.cache)
    router.get("/api/towns/blocks", lambda _req: store.blocks())
