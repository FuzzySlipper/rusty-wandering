#!/usr/bin/env python3
"""
Generates 128x128 transparent-background Frontier Ledger item icons in content/game/pictures/<id>.png
for every CatalogItem in ItemCatalog.cs (#13110 R13110-2, docs/screens.md).

Drawn at 256x256 and LANCZOS-downsampled to 128x128 for crisp dark-ink outlines and warm hand-tinted
1840s walnut/brass/iron/parchment fills. Deterministic and self-contained (Pillow only).
"""

from __future__ import annotations

import math
from pathlib import Path
from PIL import Image, ImageDraw

SIZE = 256
OUT_SIZE = 128

# 1840s Frontier Ledger palette
INK = (28, 20, 14, 255)
INK_SOFT = (52, 38, 26, 220)
WOOD = (126, 82, 46, 255)
WOOD_DARK = (86, 52, 28, 255)
WOOD_LIGHT = (166, 114, 68, 255)
MAPLE = (174, 116, 54, 255)
STEEL = (156, 166, 174, 255)
STEEL_LIGHT = (206, 214, 220, 255)
STEEL_DARK = (92, 100, 108, 255)
IRON = (74, 76, 80, 255)
IRON_LIGHT = (118, 122, 128, 255)
BRASS = (198, 156, 74, 255)
BRASS_LIGHT = (232, 198, 118, 255)
BRASS_DARK = (138, 102, 42, 255)
COPPER = (186, 108, 66, 255)
COPPER_LIGHT = (224, 148, 104, 255)
LEATHER = (132, 82, 48, 255)
LEATHER_DARK = (82, 48, 28, 255)
LEATHER_LIGHT = (172, 114, 72, 255)
OILSKIN = (64, 72, 58, 255)
OILSKIN_DARK = (44, 50, 40, 255)
LINEN = (224, 212, 184, 255)
LINEN_DARK = (176, 160, 130, 255)
PARCHMENT = (232, 218, 182, 255)
RED = (176, 62, 52, 255)
RED_DARK = (122, 38, 32, 255)
MEAT_RED = (164, 66, 56, 255)
MEAT_FAT = (228, 210, 184, 255)
FLAME_OUT = (226, 116, 38, 255)
FLAME_IN = (248, 214, 102, 255)
AMBER = (176, 104, 34, 255)
AMBER_LIGHT = (224, 158, 66, 255)
OLIVE = (104, 114, 76, 255)
OLIVE_DARK = (72, 80, 52, 255)
PEWTER = (146, 152, 156, 255)
WICKER = (182, 138, 78, 255)
WICKER_DARK = (132, 96, 48, 255)
HORN = (212, 196, 156, 255)
HORN_DARK = (142, 122, 86, 255)
SILVER = (212, 218, 224, 255)


def new_canvas() -> tuple[Image.Image, ImageDraw.ImageDraw]:
    img = Image.new("RGBA", (SIZE, SIZE), (0, 0, 0, 0))
    return img, ImageDraw.Draw(img)


def rot_pts(pts: list[tuple[float, float]], deg: float, cx: float = 128.0, cy: float = 128.0) -> list[tuple[float, float]]:
    rad = math.radians(deg)
    c, s = math.cos(rad), math.sin(rad)
    out = []
    for x, y in pts:
        dx, dy = x - cx, y - cy
        out.append((cx + dx * c - dy * s, cy + dx * s + dy * c))
    return out


def poly(d: ImageDraw.ImageDraw, pts: list[tuple[float, float]], fill, outline=INK, width: int = 6):
    d.polygon(pts, fill=fill, outline=outline)
    if outline and width > 1:
        closed = list(pts) + [pts[0]]
        d.line(closed, fill=outline, width=width, joint="curve")


def rrect(d: ImageDraw.ImageDraw, box: tuple[float, float, float, float], r: float, fill, outline=INK, width: int = 6):
    d.rounded_rectangle(box, radius=r, fill=fill, outline=outline, width=width)


def ell(d: ImageDraw.ImageDraw, box: tuple[float, float, float, float], fill, outline=INK, width: int = 6):
    d.ellipse(box, fill=fill, outline=outline, width=width)


def draw_flame(d: ImageDraw.ImageDraw, cx: float, cy: float, rx: float, ry: float):
    outer = [
        (cx, cy - ry * 1.15),
        (cx + rx * 0.72, cy - ry * 0.25),
        (cx + rx, cy + ry * 0.35),
        (cx + rx * 0.45, cy + ry),
        (cx, cy + ry * 0.85),
        (cx - rx * 0.45, cy + ry),
        (cx - rx, cy + ry * 0.35),
        (cx - rx * 0.72, cy - ry * 0.25),
    ]
    inner = [
        (cx, cy - ry * 0.55),
        (cx + rx * 0.48, cy + ry * 0.2),
        (cx + rx * 0.24, cy + ry * 0.72),
        (cx, cy + ry * 0.65),
        (cx - rx * 0.24, cy + ry * 0.72),
        (cx - rx * 0.48, cy + ry * 0.2),
    ]
    poly(d, outer, FLAME_OUT, INK, 5)
    poly(d, inner, FLAME_IN, None, 0)


def draw_sword(
    d: ImageDraw.ImageDraw,
    *,
    blade_w: float = 16,
    curved: bool = False,
    basket: bool = False,
    gilt: bool = False,
    clip_point: bool = False,
    short: bool = False,
    bayonet_yataghan: bool = False,
    blade_col=STEEL,
    guard_col=BRASS,
):
    # Drawn horizontally then rotated -42 deg so tip is top-right, hilt bottom-left
    ang = -42.0
    length = 112 if short else 156
    x0 = 128 - length * 0.52
    x1 = x0 + length
    guard_x = x0 + (38 if short else 44)
    grip_x = x0

    # Blade
    if bayonet_yataghan:
        pts = [
            (guard_x, 128 - blade_w * 0.55),
            (guard_x + 42, 128 - blade_w * 0.35),
            (guard_x + 84, 128 - blade_w * 0.78),
            (x1, 128 - blade_w * 0.15),
            (guard_x + 86, 128 + blade_w * 0.28),
            (guard_x + 42, 128 + blade_w * 0.48),
            (guard_x, 128 + blade_w * 0.55),
        ]
    elif curved:
        pts = [
            (guard_x, 128 - blade_w * 0.5),
            (guard_x + 48, 128 - blade_w * 0.72),
            (guard_x + 92, 128 - blade_w * 1.15),
            (x1 + 6, 128 - blade_w * 0.75),
            (guard_x + 90, 128 - blade_w * 0.12),
            (guard_x + 46, 128 + blade_w * 0.35),
            (guard_x, 128 + blade_w * 0.5),
        ]
    elif clip_point:
        pts = [
            (guard_x, 128 - blade_w * 0.58),
            (x1 - 36, 128 - blade_w * 0.58),
            (x1 - 14, 128 - blade_w * 0.22),
            (x1 + 6, 128 + blade_w * 0.05),
            (x1 - 24, 128 + blade_w * 0.62),
            (guard_x, 128 + blade_w * 0.58),
        ]
    else:
        pts = [
            (guard_x, 128 - blade_w * 0.5),
            (x1 - 22, 128 - blade_w * 0.36),
            (x1 + 8, 128),
            (x1 - 22, 128 + blade_w * 0.36),
            (guard_x, 128 + blade_w * 0.5),
        ]
    poly(d, rot_pts(pts, ang), blade_col, INK, 6)
    # Fuller highlight
    fuller = rot_pts([(guard_x + 12, 128 - 2), (x1 - 24, 128 - (8 if curved else 2))], ang)
    d.line(fuller, fill=STEEL_LIGHT, width=4)

    # Grip
    grip = rot_pts([
        (grip_x + 8, 128 - 9),
        (guard_x, 128 - 8),
        (guard_x, 128 + 8),
        (grip_x + 8, 128 + 9),
    ], ang)
    poly(d, grip, LEATHER_DARK if not gilt else WOOD_DARK, INK, 6)

    # Pommel
    pc = rot_pts([(grip_x + 4, 128)], ang)[0]
    ell(d, (pc[0] - 11, pc[1] - 11, pc[0] + 11, pc[1] + 11), guard_col, INK, 5)

    # Guard
    if basket:
        guard = rot_pts([
            (guard_x - 4, 128 - 22),
            (guard_x + 6, 128 - 22),
            (guard_x + 10, 128 + 26),
            (grip_x + 6, 128 + 22),
            (grip_x + 10, 128 + 12),
            (guard_x - 2, 128 + 14),
        ], ang)
        poly(d, guard, IRON, INK, 6)
    else:
        guard = rot_pts([
            (guard_x - 6, 128 - 24),
            (guard_x + 6, 128 - 24),
            (guard_x + 6, 128 + 24),
            (guard_x - 6, 128 + 24),
        ], ang)
        poly(d, guard, guard_col, INK, 6)
        if gilt:
            bow = rot_pts([(guard_x, 128 + 22), (grip_x + 18, 128 + 20), (grip_x + 6, 128 + 10)], ang)
            d.line(bow, fill=BRASS_LIGHT, width=6)


def draw_long_gun(
    d: ImageDraw.ImageDraw,
    *,
    stock_col=WOOD,
    barrel_col=IRON,
    brass_col=BRASS,
    full_stock: bool = True,
    bands: int = 2,
    short: bool = False,
    double_barrel: bool = False,
    flintlock: bool = False,
    blunderbuss: bool = False,
    revolving: bool = False,
    breech_lever: bool = False,
    saddle_ring: bool = False,
    bayonet_lug: bool = False,
):
    ang = -32.0
    x_butt = 30 if not short else 48
    x_muzzle = 232 if not short else 212
    x_lock = 104

    # Buttstock & forestock
    fore_end = x_muzzle - (18 if full_stock else 66)
    stock = [
        (x_butt, 140),
        (x_butt + 8, 166),
        (x_lock - 14, 146),
        (x_lock + 12, 142),
        (fore_end, 134),
        (fore_end, 125),
        (x_lock, 126),
        (x_lock - 24, 130),
        (x_butt + 4, 132),
    ]
    poly(d, rot_pts(stock, ang), stock_col, INK, 6)

    # Barrel(s)
    if blunderbuss:
        barrel = [
            (x_lock - 6, 118),
            (x_muzzle - 36, 118),
            (x_muzzle + 4, 108),
            (x_muzzle + 4, 138),
            (x_muzzle - 36, 128),
            (x_lock - 6, 128),
        ]
        poly(d, rot_pts(barrel, ang), brass_col, INK, 6)
    else:
        bh = 12 if double_barrel else 9
        barrel = [
            (x_lock - 8, 126 - bh),
            (x_muzzle, 126 - bh),
            (x_muzzle, 126),
            (x_lock - 8, 126),
        ]
        poly(d, rot_pts(barrel, ang), barrel_col, INK, 6)
        if double_barrel:
            d.line(rot_pts([(x_lock, 120), (x_muzzle - 2, 120)], ang), fill=STEEL_LIGHT, width=3)

    # Revolving cylinder
    if revolving:
        cyl = rot_pts([(x_lock - 2, 114), (x_lock + 24, 114), (x_lock + 24, 134), (x_lock - 2, 134)], ang)
        poly(d, cyl, brass_col, INK, 6)

    # Lock plate & hammer/cock
    lock = rot_pts([(x_lock - 12, 124), (x_lock + 14, 124), (x_lock + 14, 138), (x_lock - 12, 138)], ang)
    poly(d, lock, brass_col if revolving else IRON_LIGHT, INK, 4)
    hammer_pts = [(x_lock - 2, 124), (x_lock - 10, 108), (x_lock + 2, 104)] if flintlock else [(x_lock, 124), (x_lock - 6, 111), (x_lock + 6, 112)]
    d.line(rot_pts(hammer_pts, ang), fill=INK, width=7)
    d.line(rot_pts(hammer_pts, ang), fill=STEEL_LIGHT, width=3)
    if flintlock:
        frizzen = rot_pts([(x_lock + 8, 124), (x_lock + 12, 111)], ang)
        d.line(frizzen, fill=STEEL, width=5)

    # Trigger guard / under-lever
    tg = rot_pts([(x_lock - 18, 142), (x_lock - 8, 154), (x_lock + 8, 152), (x_lock + 12, 141)], ang)
    d.line(tg, fill=brass_col, width=5)
    if breech_lever:
        lev = rot_pts([(x_lock - 18, 144), (x_lock - 4, 160), (x_lock + 14, 154)], ang)
        d.line(lev, fill=IRON, width=6)

    # Barrel bands
    for i in range(bands):
        bx = x_lock + 32 + i * ((fore_end - x_lock - 38) / max(1, bands))
        band = rot_pts([(bx, 115), (bx + 7, 115), (bx + 7, 135), (bx, 135)], ang)
        poly(d, band, brass_col, INK, 3)

    # Patchbox / buttplate
    bp = rot_pts([(x_butt, 132), (x_butt + 8, 132), (x_butt + 13, 165), (x_butt + 5, 166)], ang)
    poly(d, bp, brass_col, INK, 3)

    if saddle_ring:
        rc = rot_pts([(x_lock - 4, 144)], ang)[0]
        ell(d, (rc[0] - 9, rc[1] - 9, rc[0] + 9, rc[1] + 9), None, STEEL_LIGHT, 4)

    if bayonet_lug:
        lug = rot_pts([(x_muzzle - 14, 127), (x_muzzle - 4, 134)], ang)
        d.line(lug, fill=STEEL_LIGHT, width=5)


def draw_pistol(
    d: ImageDraw.ImageDraw,
    *,
    stock_col=WOOD,
    barrel_col=IRON,
    brass_col=BRASS,
    flintlock: bool = False,
    revolver: bool = False,
    pepperbox: bool = False,
    compact: bool = False,
    dueling: bool = False,
    heavy: bool = False,
):
    ang = -16.0
    x_grip = 68 if not compact else 84
    x_muzzle = 216 if not compact else 184
    if dueling:
        x_muzzle = 226

    # Grip
    grip = [
        (x_grip, 178 if not compact else 166),
        (x_grip + 26, 184 if not compact else 172),
        (x_grip + 38, 134),
        (x_grip + 14, 130),
    ]
    poly(d, rot_pts(grip, ang), stock_col, INK, 6)
    # Butt cap
    cap = rot_pts([(x_grip, 174), (x_grip + 26, 180), (x_grip + 24, 188), (x_grip - 2, 182)], ang)
    poly(d, cap, brass_col, INK, 4)

    # Frame & barrel
    if pepperbox:
        barrels = [(x_grip + 30, 108), (x_muzzle - 12, 108), (x_muzzle - 12, 140), (x_grip + 30, 140)]
        poly(d, rot_pts(barrels, ang), STEEL, INK, 6)
        for y in (118, 129):
            d.line(rot_pts([(x_grip + 34, y), (x_muzzle - 16, y)], ang), fill=IRON, width=4)
    else:
        bh = 16 if heavy else (14 if compact else 12)
        barrel = [(x_grip + 26, 126 - bh), (x_muzzle, 126 - bh), (x_muzzle, 126), (x_grip + 26, 126)]
        poly(d, rot_pts(barrel, ang), barrel_col, INK, 6)
        if not revolver:
            fore = [(x_grip + 26, 126), (x_muzzle - (14 if not compact else 8), 126), (x_muzzle - 18, 136), (x_grip + 26, 138)]
            poly(d, rot_pts(fore, ang), stock_col, INK, 5)

    if revolver:
        cyl = rot_pts([(x_grip + 38, 114), (x_grip + 74, 114), (x_grip + 74, 142), (x_grip + 38, 142)], ang)
        poly(d, cyl, STEEL_DARK if heavy else STEEL, INK, 6)
        d.line(rot_pts([(x_grip + 42, 128), (x_grip + 70, 128)], ang), fill=STEEL_LIGHT, width=3)
        # Loading lever under barrel
        lev = rot_pts([(x_grip + 74, 134), (x_muzzle - 16, 132), (x_muzzle - 16, 126)], ang)
        d.line(lev, fill=IRON_LIGHT, width=5)

    # Hammer / cock
    hm = [(x_grip + 26, 116), (x_grip + 16, 100), (x_grip + 28, 98)] if flintlock else [(x_grip + 28, 116), (x_grip + 20, 102), (x_grip + 32, 104)]
    d.line(rot_pts(hm, ang), fill=INK, width=7)
    d.line(rot_pts(hm, ang), fill=STEEL_LIGHT, width=3)

    # Trigger guard
    tg = rot_pts([(x_grip + 34, 138), (x_grip + 42, 158), (x_grip + 62, 156), (x_grip + 64, 138)], ang)
    d.line(tg, fill=brass_col, width=5)


def draw_axe_tool(d: ImageDraw.ImageDraw, kind: str):
    ang = -38.0
    # Handle
    hx0 = 42 if kind in ("felling_axe", "pickaxe", "mattock", "wood_maul", "spade") else 58
    hx1 = 204
    shaft = rot_pts([(hx0, 122), (hx1, 122), (hx1, 134), (hx0, 134)], ang)
    poly(d, shaft, WOOD, INK, 6)

    if kind in ("hatchet", "felling_axe"):
        hx = 186
        head = rot_pts([
            (hx - 14, 114),
            (hx + 16, 114),
            (hx + 22, 166 if kind == "felling_axe" else 156),
            (hx - 24, 162 if kind == "felling_axe" else 152),
        ], ang)
        poly(d, head, IRON, INK, 6)
        edge = rot_pts([(hx - 20, 152), (hx + 18, 156)], ang)
        d.line(edge, fill=STEEL_LIGHT, width=6)
    elif kind == "pickaxe":
        hx = 188
        head = rot_pts([
            (hx - 10, 74),
            (hx + 8, 96),
            (hx + 14, 128),
            (hx + 8, 162),
            (hx - 14, 188),
            (hx - 6, 146),
            (hx - 12, 128),
            (hx - 6, 106),
        ], ang)
        poly(d, head, IRON, INK, 6)
        d.line(rot_pts([(hx - 10, 78), (hx + 4, 106)], ang), fill=STEEL_LIGHT, width=4)
    elif kind == "mattock":
        hx = 188
        head = rot_pts([
            (hx - 14, 80),
            (hx + 14, 80),
            (hx + 12, 128),
            (hx + 16, 178),
            (hx - 8, 182),
            (hx - 12, 128),
        ], ang)
        poly(d, head, IRON, INK, 6)
    elif kind == "rock_pick":
        hx = 184
        head = rot_pts([
            (hx - 14, 98),
            (hx + 12, 98),
            (hx + 14, 134),
            (hx - 2, 178),
            (hx - 12, 134),
        ], ang)
        poly(d, head, STEEL, INK, 6)
    elif kind == "blacksmith_hammer":
        hx = 184
        head = rot_pts([
            (hx - 18, 96),
            (hx + 18, 96),
            (hx + 18, 154),
            (hx, 166),
            (hx - 18, 154),
        ], ang)
        poly(d, head, IRON, INK, 6)
        d.line(rot_pts([(hx - 14, 102), (hx + 14, 102)], ang), fill=STEEL_LIGHT, width=5)
    elif kind == "wood_maul":
        hx = 184
        head = rot_pts([(hx - 22, 92), (hx + 22, 92), (hx + 22, 164), (hx - 22, 164)], ang)
        poly(d, head, WOOD_LIGHT, INK, 6)
        for y in (100, 154):
            band = rot_pts([(hx - 23, y), (hx + 23, y), (hx + 23, y + 8), (hx - 23, y + 8)], ang)
            poly(d, band, IRON, INK, 3)
    elif kind == "spade":
        # D-grip at hx0 and forged spade blade at hx1
        dg = rot_pts([(hx0 - 18, 114), (hx0 + 4, 114), (hx0 + 4, 142), (hx0 - 18, 142)], ang)
        poly(d, dg, WOOD_DARK, INK, 6)
        blade = rot_pts([
            (hx1 - 8, 100),
            (hx1 + 42, 104),
            (hx1 + 52, 128),
            (hx1 + 42, 152),
            (hx1 - 8, 156),
        ], ang)
        poly(d, blade, IRON_LIGHT, INK, 6)


def draw_item(item_id: str) -> Image.Image:
    img, d = new_canvas()

    if item_id == "meat":
        ell(d, (40, 62, 216, 198), MEAT_RED, INK, 7)
        ell(d, (54, 76, 202, 182), (186, 82, 68, 255), MEAT_FAT, 6)
        ell(d, (92, 104, 134, 146), MEAT_FAT, INK, 5)
        ell(d, (104, 116, 122, 134), MEAT_RED, None, 0)
        d.line([(146, 98), (182, 118)], fill=MEAT_FAT, width=6)
        d.line([(142, 144), (176, 160)], fill=MEAT_FAT, width=5)

    elif item_id == "hide":
        pts = [
            (72, 42), (128, 56), (184, 42), (206, 74), (190, 128),
            (212, 182), (178, 214), (128, 196), (78, 214), (44, 182),
            (66, 128), (50, 74),
        ]
        poly(d, pts, LEATHER, INK, 7)
        inner = [(int(128 + (x - 128) * 0.72), int(128 + (y - 128) * 0.72)) for x, y in pts]
        poly(d, inner, LEATHER_LIGHT, LEATHER_DARK, 4)

    elif item_id == "claw":
        pts = [(64, 196), (78, 124), (118, 66), (186, 46), (196, 56), (144, 96), (126, 150), (114, 204)]
        poly(d, pts, HORN, INK, 7)
        d.line([(86, 178), (108, 112), (168, 62)], fill=HORN_DARK, width=6)

    elif item_id == "cloth":
        rrect(d, (46, 68, 210, 194), 18, LINEN, INK, 7)
        rrect(d, (56, 86, 200, 174), 14, LINEN_DARK, INK, 5)
        rrect(d, (66, 62, 194, 146), 14, LINEN, INK, 6)
        d.line([(66, 108), (194, 108)], fill=LINEN_DARK, width=5)

    elif item_id == "oil":
        rrect(d, (104, 40, 152, 66), 6, WOOD, INK, 6)
        rrect(d, (108, 62, 148, 92), 6, AMBER_LIGHT, INK, 6)
        ell(d, (66, 84, 190, 218), AMBER, INK, 7)
        ell(d, (80, 104, 176, 204), AMBER_LIGHT, None, 0)
        d.arc((84, 102, 140, 164), 190, 260, fill=PARCHMENT, width=6)

    elif item_id == "ration":
        rrect(d, (44, 62, 212, 196), 22, (194, 152, 92, 255), INK, 7)
        rrect(d, (60, 78, 196, 180), 14, (214, 174, 114, 255), WOOD_DARK, 4)
        for gx in (88, 128, 168):
            for gy in (104, 128, 152):
                ell(d, (gx - 6, gy - 6, gx + 6, gy + 6), WOOD_DARK, None, 0)

    elif item_id == "bandage":
        rrect(d, (56, 72, 204, 190), 28, LINEN, INK, 7)
        ell(d, (56, 72, 116, 190), LINEN_DARK, INK, 6)
        ell(d, (72, 96, 100, 166), WOOD_DARK, INK, 4)
        # Red cross
        rrect(d, (144, 102, 166, 160), 4, RED, None, 0)
        rrect(d, (126, 120, 184, 142), 4, RED, None, 0)

    elif item_id == "torch":
        shaft = rot_pts([(60, 120), (176, 116), (176, 140), (60, 136)], -42)
        poly(d, shaft, WOOD, INK, 6)
        wrap = rot_pts([(152, 112), (182, 112), (182, 144), (152, 144)], -42)
        poly(d, wrap, LEATHER_DARK, INK, 6)
        draw_flame(d, 178, 78, 28, 42)

    elif item_id == "hat":
        ell(d, (28, 138, 228, 192), LEATHER_DARK, INK, 7)
        poly(d, [(72, 152), (86, 78), (128, 68), (170, 78), (184, 152)], LEATHER, INK, 7)
        rrect(d, (76, 134, 180, 152), 6, BRASS_DARK, INK, 5)
        rrect(d, (118, 132, 138, 154), 3, BRASS_LIGHT, INK, 4)

    elif item_id == "coat":
        pts = [
            (94, 44), (162, 44), (206, 78), (218, 154), (192, 160), (180, 104),
            (188, 214), (68, 214), (76, 104), (64, 160), (38, 154), (50, 78),
        ]
        poly(d, pts, OILSKIN, INK, 7)
        poly(d, [(94, 44), (128, 92), (162, 44), (172, 68), (128, 108), (84, 68)], OILSKIN_DARK, INK, 5)
        d.line([(128, 106), (128, 212)], fill=INK, width=5)
        for y in (122, 148, 174):
            ell(d, (134, y - 5, 144, y + 5), BRASS_LIGHT, INK, 3)

    elif item_id == "gloves":
        for ox in (-36, 36):
            cx = 128 + ox
            rrect(d, (cx - 28, 92, cx + 28, 198), 16, LEATHER, INK, 6)
            for fx in (-20, -6, 8, 20):
                rrect(d, (cx + fx - 7, 54, cx + fx + 7, 106), 7, LEATHER_LIGHT, INK, 5)
            rrect(d, (cx - 32, 168, cx + 32, 202), 8, LEATHER_DARK, INK, 5)

    elif item_id == "boots":
        for ox, shift in ((-30, 0), (26, 12)):
            pts = [
                (82 + ox, 54 + shift), (130 + ox, 54 + shift), (130 + ox, 152 + shift),
                (176 + ox, 166 + shift), (178 + ox, 194 + shift), (78 + ox, 194 + shift),
            ]
            poly(d, pts, LEATHER if ox > 0 else LEATHER_DARK, INK, 6)
            rrect(d, (76 + ox, 184 + shift, 180 + ox, 198 + shift), 4, INK, INK, 2)

    elif item_id == "blade":
        draw_sword(d, blade_w=16, guard_col=BRASS)
    elif item_id == "cutlass":
        draw_sword(d, blade_w=22, curved=True, basket=True, guard_col=IRON)
    elif item_id == "spadroon":
        draw_sword(d, blade_w=11, gilt=True, guard_col=BRASS_LIGHT)
    elif item_id == "bowie":
        draw_sword(d, blade_w=22, clip_point=True, short=True, guard_col=BRASS)
    elif item_id == "dirk":
        draw_sword(d, blade_w=13, short=True, guard_col=BRASS_LIGHT)
    elif item_id == "sword_bayonet":
        draw_sword(d, blade_w=18, bayonet_yataghan=True, guard_col=BRASS)

    elif item_id == "socket_bayonet":
        ang = -40.0
        sock = rot_pts([(46, 114), (82, 114), (82, 142), (46, 142)], ang)
        poly(d, sock, IRON_LIGHT, INK, 6)
        blade = rot_pts([(82, 124), (218, 128), (82, 134)], ang)
        poly(d, blade, STEEL, INK, 6)

    elif item_id == "spear":
        ang = -42.0
        shaft = rot_pts([(36, 123), (172, 123), (172, 133), (36, 133)], ang)
        poly(d, shaft, WOOD, INK, 6)
        lug = rot_pts([(166, 108), (176, 108), (176, 148), (166, 148)], ang)
        poly(d, lug, IRON, INK, 5)
        head = rot_pts([(172, 116), (226, 128), (172, 140)], ang)
        poly(d, head, STEEL, INK, 6)

    elif item_id in ("hatchet", "felling_axe", "pickaxe", "mattock", "rock_pick", "blacksmith_hammer", "wood_maul", "spade"):
        draw_axe_tool(d, item_id)

    elif item_id == "billhook":
        ang = -40.0
        poly(d, rot_pts([(48, 120), (124, 120), (124, 136), (48, 136)], ang), WOOD, INK, 6)
        blade = rot_pts([(122, 118), (196, 114), (212, 142), (194, 162), (174, 140), (122, 138)], ang)
        poly(d, blade, STEEL, INK, 6)

    elif item_id == "handsaw":
        ang = -24.0
        grip = rot_pts([(46, 104), (92, 104), (92, 158), (46, 158)], ang)
        poly(d, grip, WOOD, INK, 6)
        blade = rot_pts([(86, 110), (218, 118), (218, 142), (86, 150)], ang)
        poly(d, blade, STEEL, INK, 6)
        for bx in range(96, 212, 14):
            t = rot_pts([(bx, 148), (bx + 6, 158), (bx + 12, 147)], ang)
            poly(d, t, STEEL, INK, 3)

    elif item_id == "alpenstock":
        ang = -45.0
        poly(d, rot_pts([(32, 122), (210, 122), (210, 134), (32, 134)], ang), WOOD_LIGHT, INK, 6)
        poly(d, rot_pts([(198, 120), (232, 128), (198, 136)], ang), STEEL, INK, 6)
        d.line(rot_pts([(196, 122), (186, 102), (172, 104)], ang), fill=IRON, width=7)

    elif item_id == "harbour_gaff":
        ang = -42.0
        poly(d, rot_pts([(36, 122), (182, 122), (182, 134), (36, 134)], ang), WOOD, INK, 6)
        poly(d, rot_pts([(178, 122), (226, 128), (178, 134)], ang), IRON_LIGHT, INK, 6)
        d.line(rot_pts([(182, 132), (192, 158), (168, 162)], ang), fill=IRON, width=8)

    elif item_id == "crowbar":
        ang = -38.0
        d.line(rot_pts([(44, 136), (186, 124), (206, 104), (192, 92)], ang), fill=INK, width=18)
        d.line(rot_pts([(44, 136), (186, 124), (206, 104), (192, 92)], ang), fill=IRON_LIGHT, width=10)

    elif item_id == "lantern":
        d.arc((88, 34, 168, 92), 180, 360, fill=BRASS, width=7)
        rrect(d, (80, 68, 176, 94), 8, BRASS, INK, 6)
        rrect(d, (76, 94, 180, 188), 14, AMBER_LIGHT, INK, 6)
        draw_flame(d, 128, 142, 22, 32)
        d.line([(96, 94), (96, 188)], fill=BRASS_DARK, width=6)
        d.line([(160, 94), (160, 188)], fill=BRASS_DARK, width=6)
        rrect(d, (66, 186, 190, 214), 10, BRASS, INK, 6)

    elif item_id == "pitch_torch":
        ang = -42.0
        poly(d, rot_pts([(48, 122), (154, 122), (154, 134), (48, 134)], ang), WOOD_DARK, INK, 6)
        cage = rot_pts([(146, 104), (190, 100), (190, 156), (146, 152)], ang)
        poly(d, cage, IRON, INK, 6)
        draw_flame(d, 182, 74, 28, 40)

    elif item_id == "buckler":
        ell(d, (46, 46, 210, 210), IRON, INK, 7)
        ell(d, (62, 62, 194, 194), WOOD, INK, 6)
        ell(d, (102, 102, 154, 154), STEEL, INK, 6)
        for a in range(0, 360, 45):
            rx = 128 + math.cos(math.radians(a)) * 74
            ry = 128 + math.sin(math.radians(a)) * 74
            ell(d, (rx - 4, ry - 4, rx + 4, ry + 4), STEEL_LIGHT, INK, 2)

    elif item_id == "spyglass":
        ang = -32.0
        poly(d, rot_pts([(42, 114), (118, 112), (118, 144), (42, 142)], ang), LEATHER, INK, 6)
        poly(d, rot_pts([(118, 115), (170, 114), (170, 142), (118, 141)], ang), BRASS, INK, 6)
        poly(d, rot_pts([(170, 118), (218, 117), (218, 139), (170, 138)], ang), BRASS_LIGHT, INK, 6)

    elif item_id == "compass":
        ell(d, (54, 62, 202, 210), BRASS, INK, 7)
        ell(d, (72, 80, 184, 192), PARCHMENT, INK, 5)
        poly(d, [(128, 90), (140, 136), (128, 130), (116, 136)], RED, INK, 3)
        poly(d, [(128, 182), (140, 136), (128, 142), (116, 136)], IRON, INK, 3)
        ell(d, (112, 36, 144, 66), None, BRASS_LIGHT, 6)

    elif item_id == "oil_flask":
        rrect(d, (110, 40, 146, 74), 6, BRASS, INK, 6)
        ell(d, (64, 72, 192, 214), COPPER, INK, 7)
        rrect(d, (64, 132, 192, 166), 6, LEATHER_DARK, INK, 5)
        ell(d, (88, 90, 128, 124), COPPER_LIGHT, None, 0)

    # --- Firearms ---
    elif item_id == "flintlock_pistol":
        draw_pistol(d, flintlock=True, barrel_col=STEEL_DARK, brass_col=BRASS)
    elif item_id == "percussion_pistol":
        draw_pistol(d, barrel_col=IRON, brass_col=BRASS)
    elif item_id == "percussion_revolver":
        draw_pistol(d, revolver=True, barrel_col=STEEL_DARK, brass_col=BRASS)
    elif item_id == "dragoon_revolver":
        draw_pistol(d, revolver=True, heavy=True, barrel_col=IRON, brass_col=BRASS_LIGHT)
    elif item_id == "pepperbox_revolver":
        draw_pistol(d, pepperbox=True, compact=True, barrel_col=STEEL, brass_col=SILVER)
    elif item_id == "pocket_derringer":
        draw_pistol(d, compact=True, barrel_col=STEEL_DARK, brass_col=SILVER)
    elif item_id == "dueling_pistol":
        draw_pistol(d, flintlock=True, dueling=True, stock_col=WOOD_DARK, barrel_col=WOOD_DARK, brass_col=SILVER)

    elif item_id == "percussion_rifle":
        draw_long_gun(d, full_stock=False, bands=1, barrel_col=IRON, brass_col=BRASS)
    elif item_id == "flintlock_musket":
        draw_long_gun(d, full_stock=True, bands=3, flintlock=True, barrel_col=STEEL_DARK, brass_col=BRASS)
    elif item_id == "double_barrel_fowler":
        draw_long_gun(d, full_stock=False, bands=0, double_barrel=True, barrel_col=STEEL_DARK, brass_col=BRASS)
    elif item_id == "rifled_musket":
        draw_long_gun(d, full_stock=True, bands=3, barrel_col=STEEL_LIGHT, brass_col=IRON_LIGHT, bayonet_lug=True)
    elif item_id == "military_rifle":
        draw_long_gun(d, full_stock=True, bands=2, barrel_col=STEEL_DARK, brass_col=BRASS_LIGHT, bayonet_lug=True)
    elif item_id == "brass_blunderbuss":
        draw_long_gun(d, short=True, flintlock=True, blunderbuss=True, bands=1, brass_col=BRASS_LIGHT)
    elif item_id == "cavalry_carbine":
        draw_long_gun(d, short=True, full_stock=False, bands=1, saddle_ring=True, barrel_col=IRON)
    elif item_id == "kentucky_rifle":
        draw_long_gun(d, full_stock=True, bands=0, flintlock=True, stock_col=MAPLE, barrel_col=IRON, brass_col=BRASS_LIGHT)
    elif item_id == "coach_gun":
        draw_long_gun(d, short=True, full_stock=False, bands=0, double_barrel=True, barrel_col=IRON)
    elif item_id == "breech_carbine":
        draw_long_gun(d, short=True, full_stock=False, bands=1, breech_lever=True, saddle_ring=True, barrel_col=STEEL_DARK)
    elif item_id == "revolving_rifle":
        draw_long_gun(d, full_stock=False, bands=1, revolving=True, barrel_col=IRON, brass_col=BRASS_LIGHT)

    elif item_id == "dragoon_shoulder_stock":
        ang = -24.0
        pts = [(44, 134), (56, 174), (176, 144), (212, 130), (206, 114), (168, 122), (48, 118)]
        poly(d, rot_pts(pts, ang), WOOD, INK, 6)
        poly(d, rot_pts([(192, 112), (216, 114), (216, 134), (192, 134)], ang), BRASS, INK, 5)

    # --- Accoutrements & Fieldcraft ---
    elif item_id == "powder_horn":
        pts = [(56, 168), (82, 108), (134, 68), (196, 56), (206, 72), (156, 108), (126, 152), (104, 198)]
        poly(d, pts, HORN, INK, 7)
        poly(d, [(54, 162), (106, 196), (92, 210), (42, 178)], WOOD_DARK, INK, 6)
        rrect(d, (190, 48, 216, 72), 5, WOOD, INK, 5)

    elif item_id == "powder_flask":
        rrect(d, (112, 38, 144, 80), 6, BRASS, INK, 6)
        ell(d, (66, 76, 190, 214), COPPER, INK, 7)
        for rx in (98, 128, 158):
            d.line([(rx, 104), (rx, 192)], fill=COPPER_LIGHT, width=6)

    elif item_id == "cap_pouch":
        rrect(d, (62, 66, 194, 202), 20, LEATHER, INK, 7)
        poly(d, [(60, 74), (196, 74), (188, 146), (128, 168), (68, 146)], LEATHER_LIGHT, INK, 6)
        ell(d, (118, 156, 138, 176), BRASS_LIGHT, INK, 4)

    elif item_id == "bullet_mold":
        ang = -32.0
        poly(d, rot_pts([(150, 98), (196, 98), (196, 158), (150, 158)], ang), IRON, INK, 6)
        d.line(rot_pts([(152, 114), (56, 96)], ang), fill=WOOD, width=16)
        d.line(rot_pts([(152, 142), (56, 160)], ang), fill=WOOD, width=16)
        d.line(rot_pts([(152, 114), (56, 96)], ang), fill=INK, width=4)
        d.line(rot_pts([(152, 142), (56, 160)], ang), fill=INK, width=4)

    elif item_id == "cartridge_box":
        rrect(d, (50, 62, 206, 200), 14, LEATHER_DARK, INK, 7)
        rrect(d, (46, 60, 210, 154), 14, IRON, INK, 6)
        ell(d, (96, 94, 160, 132), BRASS, INK, 5)

    elif item_id == "tin_canteen":
        rrect(d, (112, 38, 144, 68), 6, WOOD, INK, 6)
        ell(d, (54, 66, 202, 214), OLIVE, INK, 7)
        ell(d, (72, 84, 184, 196), OLIVE_DARK, PEWTER, 4)

    elif item_id == "tinderbox":
        ell(d, (44, 84, 212, 190), BRASS, INK, 7)
        ell(d, (60, 96, 196, 174), BRASS_DARK, INK, 5)
        d.arc((82, 108, 154, 160), 20, 260, fill=STEEL_LIGHT, width=8)
        poly(d, [(144, 116), (176, 126), (168, 154), (140, 144)], IRON_LIGHT, INK, 4)

    elif item_id == "pocket_watch":
        ell(d, (112, 30, 144, 62), None, BRASS_LIGHT, 6)
        ell(d, (56, 58, 200, 202), BRASS, INK, 7)
        ell(d, (74, 76, 182, 184), PARCHMENT, INK, 5)
        d.line([(128, 130), (128, 94)], fill=IRON, width=6)
        d.line([(128, 130), (156, 140)], fill=IRON, width=5)
        ell(d, (122, 124, 134, 136), BRASS_DARK, None, 0)

    elif item_id == "map_case":
        ang = -36.0
        poly(d, rot_pts([(46, 102), (210, 102), (210, 154), (46, 154)], ang), LEATHER, INK, 6)
        for bx in (86, 168):
            poly(d, rot_pts([(bx, 100), (bx + 14, 100), (bx + 14, 156), (bx, 156)], ang), BRASS, INK, 4)

    elif item_id == "fishing_creel":
        rrect(d, (46, 76, 210, 202), 28, WICKER, INK, 7)
        rrect(d, (44, 68, 212, 106), 14, LEATHER_DARK, INK, 6)
        for y in (122, 146, 170):
            d.line([(54, y), (202, y)], fill=WICKER_DARK, width=5)
        rrect(d, (114, 92, 142, 122), 5, BRASS, INK, 4)

    elif item_id == "apothecary_bottle":
        rrect(d, (106, 40, 150, 70), 6, RED, INK, 6)
        rrect(d, (108, 68, 148, 92), 4, AMBER, INK, 6)
        poly(d, [(86, 92), (170, 92), (186, 118), (186, 206), (170, 216), (86, 216), (70, 206), (70, 118)], AMBER, INK, 7)
        rrect(d, (84, 126, 172, 184), 6, PARCHMENT, INK, 5)
        d.line([(98, 146), (158, 146)], fill=INK_SOFT, width=4)
        d.line([(98, 164), (146, 164)], fill=INK_SOFT, width=4)

    elif item_id == "medical_roll":
        rrect(d, (46, 66, 210, 198), 18, LEATHER, INK, 7)
        rrect(d, (64, 86, 104, 178), 10, LINEN, INK, 5)
        rrect(d, (114, 96, 142, 176), 8, AMBER_LIGHT, INK, 5)
        rrect(d, (152, 92, 184, 176), 8, STEEL, INK, 5)
        rrect(d, (44, 130, 212, 150), 4, LEATHER_DARK, INK, 4)

    elif item_id == "tin_coffee_pot":
        poly(d, [(86, 78), (168, 78), (188, 204), (66, 204)], PEWTER, INK, 7)
        ell(d, (84, 62, 170, 96), PEWTER, INK, 6)
        ell(d, (118, 48, 138, 68), BRASS, INK, 4)
        # Gooseneck spout & loop handle
        d.line([(174, 166), (206, 134), (212, 92)], fill=INK, width=14)
        d.line([(174, 166), (206, 134), (212, 92)], fill=PEWTER, width=7)
        d.arc((36, 98, 90, 174), 90, 270, fill=IRON, width=9)

    elif item_id == "ration_pack":
        rrect(d, (48, 66, 208, 196), 20, OILSKIN, INK, 7)
        d.line([(48, 130), (208, 130)], fill=LINEN, width=8)
        d.line([(128, 66), (128, 196)], fill=LINEN, width=8)
        rrect(d, (104, 118, 152, 142), 8, WOOD_LIGHT, INK, 5)

    elif item_id == "straight_razor":
        ang = -24.0
        scales = rot_pts([(56, 134), (184, 146), (180, 170), (54, 158)], ang)
        poly(d, scales, AMBER, INK, 6)
        blade = rot_pts([(76, 114), (208, 86), (212, 114), (82, 134)], ang)
        poly(d, blade, STEEL_LIGHT, INK, 6)
        ell(d, (64, 136, 80, 152), BRASS_LIGHT, INK, 3)

    else:
        raise ValueError(f"Missing icon recipe for item '{item_id}'")

    return img.resize((OUT_SIZE, OUT_SIZE), Image.Resampling.LANCZOS)


ALL_ITEM_IDS = [
    "meat", "hide", "claw", "cloth", "oil", "ration", "bandage", "torch",
    "hat", "coat", "gloves", "boots", "blade", "hatchet", "spear", "lantern", "buckler", "pickaxe",
    "cutlass", "spadroon", "bowie", "dirk", "felling_axe", "billhook", "rock_pick",
    "blacksmith_hammer", "handsaw", "alpenstock", "pitch_torch",
    "crowbar", "mattock", "spyglass", "compass",
    "spade", "wood_maul", "harbour_gaff", "oil_flask",
    "flintlock_pistol", "percussion_rifle",
    "percussion_pistol", "flintlock_musket", "double_barrel_fowler", "percussion_revolver",
    "socket_bayonet", "sword_bayonet", "rifled_musket", "military_rifle", "brass_blunderbuss", "cavalry_carbine",
    "kentucky_rifle", "dragoon_revolver", "dragoon_shoulder_stock", "pepperbox_revolver", "pocket_derringer",
    "coach_gun", "breech_carbine", "dueling_pistol", "revolving_rifle",
    "powder_horn", "powder_flask", "cap_pouch", "bullet_mold", "cartridge_box",
    "tin_canteen", "tinderbox", "pocket_watch", "map_case", "fishing_creel",
    "apothecary_bottle", "medical_roll", "tin_coffee_pot", "ration_pack", "straight_razor",
]


def main() -> None:
    repo = Path(__file__).resolve().parents[3]
    out_dir = repo / "content" / "game" / "pictures"
    out_dir.mkdir(parents=True, exist_ok=True)
    for item_id in ALL_ITEM_IDS:
        img = draw_item(item_id)
        img.save(out_dir / f"{item_id}.png", format="PNG", optimize=True)
    print(f"Generated {len(ALL_ITEM_IDS)} item pictures ({OUT_SIZE}x{OUT_SIZE} RGBA PNG) in {out_dir}")


if __name__ == "__main__":
    main()
