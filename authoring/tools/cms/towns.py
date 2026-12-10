"""Town blocks (#11401): every authored block in content/game/towns/blocks with the kit pieces it places, and the interior
blocks (#11406) in content/game/towns/interiors that fill a building's room for its trade.

The page draws them; the product's validator (Modules/Towns/TownBlocks.cs, run by tests/Towns) holds them to the
rules. The CMS only reports what it can see without that validator: a piece or building the kit lacks.
"""

from cache import dir_stamp
from library import CONTENT_MOUNT

BLOCKS = "towns/blocks"
INTERIORS = "towns/interiors"
KIT = "towns/kit.json"


class TownStore:
    def __init__(self, library, cache):
        self.library = library
        self.cache = cache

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
        }


def register_routes(router, workspace):
    store = TownStore(workspace.library, workspace.cache)
    router.get("/api/towns/blocks", lambda _req: store.blocks())
