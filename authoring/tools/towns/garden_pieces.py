"""Lay a town block's gardens as kit pieces over its garden tiles (#11423).

    python3 authoring/tools/towns/garden_pieces.py [block-key ...]

Gardens are placed pieces, not terrain: the ground under them is the town's trodden earth. For each block in
content/game/towns/blocks (or the named ones) this replaces the block's garden pieces (`garden-*`, `wattle-fence`) with:

- garden patches, one per 4 m cell of the block's garden ground, each two raised beds of one crop (greens, roots or
  beans on poles), the crop drawn from the block's key so the block always grows the same garden;
- wattle fences along every side of a garden that faces a yard or a lane, where people walk past.

The garden ground is cut into the largest rectangles of garden tiles first, so patches sit in tidy rows. Every other
piece in the block is kept as authored. The block validator (`TownBlock.Problems`, run by tests/Towns) checks the result.
"""

from __future__ import annotations

import hashlib
import json
import math
import re
import sys
from pathlib import Path

ROOT = Path(__file__).resolve().parents[3]
BLOCKS = ROOT / "content/game/towns/blocks"
KIT = ROOT / "content/game/towns/kit.json"
CLEAR = 0.5  # metres a garden keeps from a building, another piece or a marker
TILES = 16
TILE_METRES = 2
CELL_TILES = 2  # a patch's cell: 4 m square
CROPS = ("garden-greens", "garden-greens", "garden-roots", "garden-roots", "garden-beans")
FENCE = "wattle-fence"
FENCE_INSET = 0.5  # metres inside a garden's edge; the fence's line stands 0.4 m behind its origin, 0.1 m in
WALKED = {"Y", "L"}  # tiles that a garden's side is fenced from
GARDEN_PIECES = ("garden-", FENCE)


def draw(key: str, *parts) -> int:
    digest = hashlib.sha256("/".join([key, *map(str, parts)]).encode()).digest()
    return int.from_bytes(digest[:8], "little")


def place(at, yaw, local):
    """A point of a placement's frame in the block's frame (TownBlock.Place): x across, z toward its front."""
    turn = math.radians(yaw or 0)
    return (at[0] + local[0] * math.cos(turn) + local[1] * math.sin(turn), at[1] - local[0] * math.sin(turn) + local[1] * math.cos(turn))


def occupied(block: dict, kit: dict) -> list[tuple[float, float, float, float]]:
    """What a garden keeps clear of: building slots, the pieces kept as authored and markers, as boxes (x0, z0, x1, z1)."""
    boxes = []

    def box(at, yaw, low, high):
        corners = [place(at, yaw, (x, z)) for x in (low[0], high[0]) for z in (low[1], high[1])]
        boxes.append((min(c[0] for c in corners) - CLEAR, min(c[1] for c in corners) - CLEAR,
                      max(c[0] for c in corners) + CLEAR, max(c[1] for c in corners) + CLEAR))

    for building in block.get("buildings", []):
        half = (building["footprint"][0] / 2, building["footprint"][1] / 2)
        box(building["at"], building.get("yaw", 0), (-half[0], -half[1]), half)
    for piece in block.get("pieces", []):
        bounds = kit["pieces"][piece["piece"]]["bounds"]
        box(piece["at"], piece.get("yaw", 0), (bounds["min"][0], bounds["min"][2]), (bounds["max"][0], bounds["max"][2]))
    for marker in block.get("markers", []):
        box(marker["at"], 0, (0, 0), (0, 0))
    return boxes


def rectangles(ground: list[str], boxes) -> list[tuple[int, int, int, int]]:
    """The garden tiles clear of everything else, as rectangles (row, column, rows, columns), largest first, each at least a
    cell each way."""

    def clear(r: int, c: int) -> bool:
        x0, z0 = c * TILE_METRES, r * TILE_METRES
        return not any(x0 < b[2] and x0 + TILE_METRES > b[0] and z0 < b[3] and z0 + TILE_METRES > b[1] for b in boxes)

    free = [[ground[r][c] == "G" and clear(r, c) for c in range(TILES)] for r in range(TILES)]
    found = []
    while True:
        best = None
        for r in range(TILES):
            for c in range(TILES):
                if not free[r][c]:
                    continue
                width = TILES - c
                for h in range(TILES - r):
                    run = 0
                    while run < width and free[r + h][c + run]:
                        run += 1
                    width = min(width, run)
                    if width == 0:
                        break
                    rows, cols = h + 1, width
                    if rows >= CELL_TILES and cols >= CELL_TILES:
                        area = (rows // CELL_TILES) * (cols // CELL_TILES)
                        if best is None or area > best[0]:
                            best = (area, r, c, rows, cols)
        if best is None:
            return found
        _, r, c, rows, cols = best
        # Keep whole cells only; leftover garden tiles stay open ground.
        rows, cols = rows - rows % CELL_TILES, cols - cols % CELL_TILES
        for rr in range(r, r + rows):
            for cc in range(c, c + cols):
                free[rr][cc] = False
        found.append((r, c, rows, cols))


def lay(key: str, block: dict, kit: dict) -> list[dict]:
    ground = block["ground"]
    pieces = []
    for index, (r, c, rows, cols) in enumerate(rectangles(ground, occupied(block, kit))):
        # Patches run along the garden's longer side.
        yaw = 0 if cols >= rows else 90
        for cr in range(0, rows, CELL_TILES):
            for cc in range(0, cols, CELL_TILES):
                x = (c + cc + 1) * TILE_METRES
                z = (r + cr + 1) * TILE_METRES
                crop = CROPS[draw(key, index, cr, cc) % len(CROPS)]
                pieces.append({"piece": crop, "at": [x, z], **({"yaw": yaw} if yaw else {})})

        def walked(rr: int, cc: int) -> bool:
            return 0 <= rr < TILES and 0 <= cc < TILES and ground[rr][cc] in WALKED

        # A side is fenced cell by cell where the tiles beyond it are walked ground.
        top, bottom, left, right = r * TILE_METRES, (r + rows) * TILE_METRES, c * TILE_METRES, (c + cols) * TILE_METRES
        for cc in range(0, cols, CELL_TILES):
            x = (c + cc + 1) * TILE_METRES
            if walked(r - 1, c + cc) or walked(r - 1, c + cc + 1):
                pieces.append({"piece": FENCE, "at": [x, top + FENCE_INSET]})
            if walked(r + rows, c + cc) or walked(r + rows, c + cc + 1):
                pieces.append({"piece": FENCE, "at": [x, bottom - FENCE_INSET], "yaw": 180})
        for cr in range(0, rows, CELL_TILES):
            z = (r + cr + 1) * TILE_METRES
            if walked(r + cr, c - 1) or walked(r + cr + 1, c - 1):
                pieces.append({"piece": FENCE, "at": [left + FENCE_INSET, z], "yaw": 90})
            if walked(r + cr, c + cols) or walked(r + cr + 1, c + cols):
                pieces.append({"piece": FENCE, "at": [right - FENCE_INSET, z], "yaw": 270})
    return pieces


def dumps(block: dict) -> str:
    """The blocks' own layout: one-space indents, number pairs on one line."""
    text = json.dumps(block, indent=1)
    return re.sub(r"\[\s*(-?[\d.]+(?:,\s*-?[\d.]+)*)\s*\]", lambda m: "[" + ", ".join(v.strip() for v in m.group(1).split(",")) + "]", text)


def main(keys: list[str]) -> None:
    paths = [BLOCKS / f"{key}.json" for key in keys] if keys else sorted(BLOCKS.glob("*.json"))
    kit = json.loads(KIT.read_text())
    for path in paths:
        block = json.loads(path.read_text())
        kept = [piece for piece in block.get("pieces", []) if not piece["piece"].startswith(GARDEN_PIECES)]
        garden = lay(path.stem, {**block, "pieces": kept}, kit)
        block["pieces"] = kept + garden
        path.write_text(dumps(block) + "\n")
        print(f"{path.stem}: {sum(p['piece'] != FENCE for p in garden)} garden patches, {sum(p['piece'] == FENCE for p in garden)} fences")


if __name__ == "__main__":
    main(sys.argv[1:])
