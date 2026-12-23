"""First-person finish for the Traveler's tobacco waxed-canvas coat.

Parahuman packs each tapered half-sleeve into roughly 64 x 30 texels. Keep the
body panels at their original scale and give each arm a continuous strip, with
the cuff along the short edge. All coordinates are in the bind mesh, so the
cloth follows the original skinning through every clip.
"""
import io

import numpy as np
from PIL import Image

COAT = "wy-waxed-barn-coat"
TEXTURE = f"{COAT}-first-person"
PANEL_WIDTH = 256
BODY_ROWS = 152  # torso panels end above V=0.55 in the Parahuman coat atlas
BORDER = 4
LENGTH = PANEL_WIDTH - 2 * BORDER
AROUND = 192
ATLAS_SIZE = (PANEL_WIDTH * 2, BODY_ROWS + AROUND + 2 * BORDER)


def panel_uv(points, uv, side):
    """Unroll both sides around the arm using the two shared rows of seam vertices."""
    panel = uv[:, 1] > 0.8
    _, welded = np.unique(points, axis=0, return_inverse=True)
    seam = np.isin(welded, np.intersect1d(welded[panel], welded[~panel]))
    result = np.empty_like(uv)
    for front, direction in ((True, 1), (False, -1)):
        face = panel == front
        u, v = uv[face].T
        # Each edge is straight in the original pattern, tapering towards
        # the wrist. The cuff runs between the last points on these edges.
        outer = seam[face] & (v > (v.min() + v.max()) / 2)
        inner = seam[face] & ~outer
        lo = np.polyval(np.polyfit(u[inner], v[inner], 1), u)
        hi = np.polyval(np.polyfit(u[outer], v[outer], 1), u)
        across = np.clip((v - lo) / (hi - lo), 0, 1)
        cuff = u[inner].max() * (1 - across) + u[outer].max() * across
        length = (cuff - u) / (cuff - uv[:, 0].min())
        result[face, 0] = side * PANEL_WIDTH + BORDER + length * LENGTH
        result[face, 1] = BODY_ROWS + BORDER + (1 + direction * across) * AROUND / 2
    return result


def canvas(side):
    """Waxed canvas, rubbed crests, a turned cuff and rows of topstitching."""
    y, x = np.mgrid[:AROUND, :LENGTH]
    angle = y * (2 * np.pi / AROUND)
    rng = np.random.default_rng(184401 + side)
    # Break up the bands with long, low contrast warp threads and small
    # blocks of wax wear. The large folds wrap without a join underneath.
    grain = rng.normal(0, 3, x.shape)
    grain += rng.normal(0, 3, (AROUND, LENGTH // 4)).repeat(4, axis=1)
    grain += rng.normal(0, 3, (AROUND // 2, LENGTH // 2)).repeat(2, axis=0).repeat(2, axis=1)
    value = 119 + 7 * np.sin(3 * angle + x / 47) + 5 * np.cos(5 * angle - x / 21 + side)
    value += 5 * np.sin(2 * angle - x / 72) + grain

    # A raised lip and a softer trough, strongest where the cloth bunches
    # against the cuff or gathers at the inside of the elbow.
    for at, bend, phase, width, depth in (
        (30, 5, 0.4, 2.8, 17), (43, -9, 1.4, 4, 18), (67, 15, 2.7, 5, 15),
        (90, -16, 0.2, 4, 19), (105, 10, 0.8, 4, 24), (120, 13, 2.7, 4, 18),
        (142, -18, 1.7, 6, 14), (186, 25, 3.6, 7, 11), (214, -16, 1.3, 6, 10),
    ):
        curve = angle + phase + side * 0.4
        d = (x - at - bend * np.sin(curve) - 2 * np.sin(3 * curve)) / width
        fold = 0.72 * np.exp(-((d + 1.2) ** 2)) - np.exp(-(d ** 2))
        value += depth * (0.62 + 0.38 * np.cos(curve * 2)) * fold

    # The longitudinal seams run over the actual meeting edges of the two
    # panels. Hem and stitch spacing are in cloth texels on both sleeves.
    seam = y % (AROUND // 2)
    value += np.where(seam == 0, -29, np.where(seam == 1, 18, 0))
    value += np.where((seam == 3) & (x % 5 < 3), 14, 0)
    cuff = 22
    value[:, :cuff] -= 13
    value[:, [0, 1, cuff - 1, cuff, cuff + 1]] -= [32, 12, 15, 36, 11]
    value[:, [2, cuff - 2]] += [18, 22]
    stitch = np.arange(AROUND)[:, None] % 4 < 2
    value[:, [4, cuff - 4]] += np.where(stitch, 27, -8)

    # A restrained ramp keeps the folds readable in sun and shadow without
    # a black crease or a bright stripe eclipsing the weapon.
    ramp = np.array([[61, 42, 30], [89, 62, 42], [112, 81, 54],
                     [134, 101, 68], [157, 123, 85], [179, 148, 107]])
    stepped = np.clip(np.rint(value / 5) * 5, 60, 180)
    rgb = np.stack([np.interp(stepped, [60, 88, 112, 135, 158, 180], c) for c in ramp.T], axis=-1)
    return np.pad(np.pad(rgb.astype(np.uint8), ((BORDER, BORDER), (0, 0), (0, 0)), mode="wrap"),
                  ((0, 0), (BORDER, BORDER), (0, 0)), mode="edge")


def finish_riding_gloves(g, data, layers):
    """Extend the riding leather beneath a bent cuff on the Traveler's own skin atlas."""
    from generate_painted_gloves import build_hand_uv_fields

    skin = next(m for m in g["materials"] if m["name"] == "skin")
    texture = skin["pbrMetallicRoughness"]["baseColorTexture"]["index"]
    image = g["images"][g["textures"][texture]["source"]]
    view = g["bufferViews"][image["bufferView"]]
    start = view["byteOffset"]
    atlas = np.array(Image.open(io.BytesIO(data[start:start + view["byteLength"]])).convert("RGBA"))
    # The sleeve ends at least 55 mm behind the wrist. The shorter shared
    # glove leaves bare skin around that opening, especially in a rifle hold.
    fields = build_hand_uv_fields(len(atlas), model=(g, data), wrist_depth=0.19)
    depth = -fields["along"]
    wrist = fields["mask"] & (depth >= 0.009) & (depth <= 0.145)
    tint = np.array(list(bytes.fromhex(layers.get("bodySkinColor", "#6b4a36").lstrip("#"))))
    # Turned leather band, recessed piping and short saddle stitches.
    mm = depth * 1000
    around = fields["across"] * 1000
    grain = np.random.default_rng(1844).normal(0, 0.035, depth.shape)
    value = 0.62 + 0.08 * fields["palm"] + grain
    value -= 0.15 * np.clip((mm - 54) / 50, 0, 1)
    value += 0.12 * ((mm > 19) & (mm < 40))
    value -= 0.23 * ((abs(mm - 18) < 3) | (abs(mm - 42) < 3))
    value += 0.32 * ((abs(mm - 25) < 3) & (np.mod(around, 14) < 8))
    atlas[wrist, :3] = np.clip(np.round(value[wrist, None] * tint), 0, 255).astype(np.uint8)
    atlas[wrist, 3] = 255
    write_atlas(g, data, view, atlas)


def finish_coat(g, data, recipe):
    """Bake only the player's embedded coat. Leave the common NPC overlay alone."""
    if recipe.get("garmentTextures", {}).get("cloak") != COAT:
        return
    layers = recipe.get("faceLayers", {})
    if layers.get("bodySkin") == "wy-gloves-leather":
        finish_riding_gloves(g, data, layers)
    for mesh in g["meshes"]:
        for prim in mesh["primitives"]:
            mat = g["materials"][prim["material"]]
            if mat["name"] == "garment/cloak:coat":
                bake(g, data, prim, mat)
                return


def bake(g, data, prim, material):
    def attribute(key, width):
        acc = g["accessors"][prim["attributes"][key]]
        view = g["bufferViews"][acc["bufferView"]]
        start = view.get("byteOffset", 0) + acc.get("byteOffset", 0)
        return np.frombuffer(data, "<f4", acc["count"] * width, start).reshape(-1, width)

    texture = material["pbrMetallicRoughness"]["baseColorTexture"]["index"]
    image = g["images"][g["textures"][texture]["source"]]
    view = g["bufferViews"][image["bufferView"]]
    start = view["byteOffset"]
    end = start + view["byteLength"]
    original = np.asarray(Image.open(io.BytesIO(data[start:end])).convert("RGB"))
    atlas = np.zeros((*ATLAS_SIZE[::-1], 3), dtype=np.uint8)
    atlas[:BODY_ROWS, :PANEL_WIDTH] = original[:BODY_ROWS, :PANEL_WIDTH]
    if image.get("name") != TEXTURE:
        # The upper row of the canonical atlas holds the three torso panels.
        # Its bottom two rows contain both halves of each sleeve.
        uv = attribute("TEXCOORD_0", 2)
        positions = attribute("POSITION", 3)
        pixels = uv * PANEL_WIDTH
        for side in (0, 1):
            sleeve = (uv[:, 1] > 0.6) & ((uv[:, 0] >= 0.5) == side)
            pixels[sleeve] = panel_uv(positions[sleeve], uv[sleeve], side)
        uv[:] = pixels / ATLAS_SIZE
        del uv, positions
    for side in (0, 1):
        atlas[BODY_ROWS:, side * PANEL_WIDTH:(side + 1) * PANEL_WIDTH] = canvas(side)

    image["name"] = TEXTURE
    write_atlas(g, data, view, atlas)


def write_atlas(g, data, view, atlas):
    start = view["byteOffset"]
    end = start + view["byteLength"]
    png = io.BytesIO()
    Image.fromarray(atlas).save(png, "PNG")
    payload = png.getvalue()
    view["byteLength"] = len(payload)
    end = (end + 3) & ~3
    padded = payload + bytes(-len(payload) % 4)
    data[start:end] = padded
    for other in g["bufferViews"]:
        if other.get("byteOffset", 0) >= end:
            other["byteOffset"] += len(padded) - (end - start)
