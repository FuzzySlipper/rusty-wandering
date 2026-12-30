"""Derive the sprouting burn-scar ground texture from the lush meadow one (#10400): weathered char with emerging green shoots.

The terrain blends its ground layers by weight, so sprouting ground must tile and read at the same scale as
sage-ground and burnt-ground; deriving it from sage-ground keeps the brushwork, scale and seamless edges so
burnt-ground -> sprouting-ground -> sage-ground blends smoothly under dual contouring.

The dark bed softens from fresh soot into weathered scorched loam, while sage-ground's own painted tuft shapes
emerge in scattered, brush-broken colonies alongside stippled painted dabs of cool moss and fresh young spring
shoots (hue-shifted per visual-direction.md: cool moss shade, rich olive midtones, sunlit golden-chartreuse shoot
tips, zero smooth contour rings). Deterministic: run again to reproduce the checked-in image.

    python3 authoring/tools/generators/make-sprouting-ground.py
"""
import colorsys
import hashlib
import json
import math
import random
from pathlib import Path

from PIL import Image

ROOT = Path(__file__).resolve().parents[3]
FOLDER = ROOT / "content/game/textures/terrain-studies"
SOURCE, TARGET, NAME = FOLDER / "sage-ground.png", FOLDER / "sprouting-ground.png", "sprouting-ground"

# Weathered scorched loam bed: rich dark brown-black char softened slightly toward damp earth after rain.
CHAR_HUE, CHAR_SATURATION = 0.075, 0.30
CHAR_FLOOR, CHAR_KEPT = 0.095, 0.37
ASH = (0.43, 0.41, 0.39)
ASH_FROM = 0.77
ASH_WASH = 0.07
ASH_LATTICE = 9
ASH_SEED = 10296

# Growth colonies and painted shoot dabs (all wrapping seamlessly on the 512x512 tile).
COLONY_LATTICE = 6
WARP_LATTICE = 14
GRAIN_LATTICE = 36
SEED = 10400


def wrapping_noise(size, lattice, seed):
    """Smooth value noise on a lattice that wraps seamlessly at the tile's edges."""
    rng = random.Random(seed)
    grid = [[rng.random() for _ in range(lattice)] for _ in range(lattice)]
    cell = size / lattice
    values = []
    for y in range(size):
        gy, fy = divmod(y / cell, 1)
        gy = int(gy)
        fy = fy * fy * (3 - 2 * fy)
        row = []
        for x in range(size):
            gx, fx = divmod(x / cell, 1)
            gx = int(gx)
            fx = fx * fx * (3 - 2 * fx)
            a = grid[gy % lattice][gx % lattice] * (1 - fx) + grid[gy % lattice][(gx + 1) % lattice] * fx
            b = grid[(gy + 1) % lattice][gx % lattice] * (1 - fx) + grid[(gy + 1) % lattice][(gx + 1) % lattice] * fx
            row.append(a * (1 - fy) + b * fy)
        values.append(row)
    return values


def blend(a, b, t):
    return (a[0] + (b[0] - a[0]) * t, a[1] + (b[1] - a[1]) * t, a[2] + (b[2] - a[2]) * t)


def paint_dab(canvas, size, cx, cy, rx, ry, angle, color, alpha, rng):
    """Paints one crisp, slightly ragged organic brushstroke dab onto the wrapping float RGB canvas."""
    cos_a, sin_a = math.cos(angle), math.sin(angle)
    bound = int(max(rx, ry)) + 2
    for dy in range(-bound, bound + 1):
        for dx in range(-bound, bound + 1):
            lx = dx * cos_a + dy * sin_a
            ly = -dx * sin_a + dy * cos_a
            d = (lx * lx) / (rx * rx) + (ly * ly) / (ry * ry)
            # Crisp painterly edge with 1-2 px organic tooth rather than airbrushed blur.
            jitter = (rng.random() - 0.5) * 0.32
            if d + jitter <= 1.0:
                px = (cx + dx) % size
                py = (cy + dy) % size
                idx = (py * size + px) * 3
                edge = 1.0 if d < 0.65 else 0.72
                w = alpha * edge
                canvas[idx] = canvas[idx] + (color[0] - canvas[idx]) * w
                canvas[idx + 1] = canvas[idx + 1] + (color[1] - canvas[idx + 1]) * w
                canvas[idx + 2] = canvas[idx + 2] + (color[2] - canvas[idx + 2]) * w


def main():
    image = Image.open(SOURCE).convert("RGBA")
    if image.width != image.height:
        raise SystemExit("sage-ground must be square to wrap the noise")
    size = image.width
    colony = wrapping_noise(size, COLONY_LATTICE, SEED)
    warp_x = wrapping_noise(size, WARP_LATTICE, SEED + 1)
    warp_y = wrapping_noise(size, WARP_LATTICE, SEED + 2)
    grain = wrapping_noise(size, GRAIN_LATTICE, SEED + 3)
    ash_noise = wrapping_noise(size, ASH_LATTICE, ASH_SEED)

    data = image.tobytes()
    canvas = [0.0] * (size * size * 3)

    # Pass 1: weathered dark char bed, with sage-ground's own painted green tufts emerging softly
    # in warped organic patches (no contour rings).
    for y in range(size):
        for x in range(size):
            i4 = (y * size + x) * 4
            r, g, b = data[i4] / 255.0, data[i4 + 1] / 255.0, data[i4 + 2] / 255.0
            h, s, v = colorsys.rgb_to_hsv(r, g, b)

            # Domain-warped colony lookup so patch boundaries are ragged and organic.
            wx = int(x + (warp_x[y][x] - 0.5) * 44) % size
            wy = int(y + (warp_y[y][x] - 0.5) * 44) % size
            c = colony[wy][wx]
            gr = grain[y][x]

            # Rich dark scorched-earth bed (keeps sage-ground's tonal brushwork).
            char_rgb = colorsys.hsv_to_rgb(CHAR_HUE, CHAR_SATURATION, CHAR_FLOOR + CHAR_KEPT * v)
            if ash_noise[y][x] > ASH_FROM:
                char_rgb = blend(char_rgb, ASH, ASH_WASH)

            # Where a colony is strong and sage-ground has painted turf/tufts, let moss-green understory emerge.
            is_green = 0.14 <= h <= 0.45
            tuft_strength = (v - 0.36) * 1.4 if is_green else 0.0
            sprout_signal = (0.58 * c) + (0.24 * gr) + (0.18 * max(0.0, min(1.0, tuft_strength)))

            if sprout_signal > 0.62 and is_green:
                # Emergent moss/turf following sage-ground's own hue-shifted strokes, darkened slightly at root.
                t = min(1.0, (sprout_signal - 0.62) / 0.16)
                # Subtle hue shift: deeper cool moss in dimmer pixels, fresh olive-green in bright strokes.
                turf_rgb = (r * 0.88, min(1.0, g * 0.96), b * 0.86)
                rgb = blend(char_rgb, turf_rgb, 0.35 + 0.58 * t)
            elif sprout_signal > 0.54 and is_green:
                # Damp moss-loam transition (dark cool olive-umber, breaking up the dark char organically).
                t = (sprout_signal - 0.54) / 0.08
                moss_loam = (0.19, 0.24, 0.13)
                rgb = blend(char_rgb, moss_loam, 0.45 * t)
            else:
                rgb = char_rgb

            i3 = (y * size + x) * 3
            canvas[i3], canvas[i3 + 1], canvas[i3 + 2] = rgb

    # Pass 2: crisp hand-painted brushwork colonies of young moss pads and tiny green shoot tufts,
    # clustered where colonies thrive and scattered sparsely across the weathered char.
    rng = random.Random(SEED + 99)

    # Hue-shifted painterly palette matching visual-direction.md & sage-ground.png:
    # cool moss shade, rich warm olive midtones, sunlit golden-chartreuse shoot tips, warm humus flecks.
    moss_shadows = [(0.17, 0.26, 0.14), (0.20, 0.29, 0.15), (0.15, 0.23, 0.13)]
    shoot_mids = [(0.29, 0.43, 0.17), (0.34, 0.47, 0.18), (0.38, 0.50, 0.20)]
    shoot_tips = [(0.50, 0.61, 0.25), (0.56, 0.65, 0.28), (0.45, 0.57, 0.22)]
    warm_loam = [(0.25, 0.20, 0.15), (0.29, 0.22, 0.16)]

    # Soft weathered loam patches breaking up uniformity of char.
    for _ in range(95):
        cx, cy = rng.randrange(size), rng.randrange(size)
        col = rng.choice(warm_loam)
        paint_dab(canvas, size, cx, cy, rng.uniform(5.0, 14.0), rng.uniform(3.5, 9.0),
                  rng.uniform(0, math.pi), col, rng.uniform(0.35, 0.60), rng)

    # Clustered young moss & clover mats (preferring colony pockets, never evenly spaced).
    for _ in range(210):
        cx, cy = rng.randrange(size), rng.randrange(size)
        wx = int(cx + (warp_x[cy][cx] - 0.5) * 44) % size
        wy = int(cy + (warp_y[cy][cx] - 0.5) * 44) % size
        c = colony[wy][wx]
        if rng.random() > (0.15 + 1.15 * max(0.0, c - 0.30)):
            continue
        # Cool moss base pad under each cluster.
        rx, ry = rng.uniform(4.5, 11.5), rng.uniform(3.0, 8.0)
        ang = rng.uniform(0, math.pi)
        paint_dab(canvas, size, cx, cy, rx, ry, ang, rng.choice(moss_shadows), rng.uniform(0.55, 0.85), rng)
        # 2-4 crisp olive-green shoot dabs layered inside the moss pad.
        for _ in range(rng.randint(2, 4)):
            ox = cx + int(rng.gauss(0, rx * 0.45))
            oy = cy + int(rng.gauss(0, ry * 0.45))
            paint_dab(canvas, size, ox, oy, rng.uniform(2.2, 5.5), rng.uniform(1.6, 4.0),
                      rng.uniform(0, math.pi), rng.choice(shoot_mids), rng.uniform(0.65, 0.92), rng)
        # 1-2 sunlit warm-chartreuse shoot tips catching the light on top.
        for _ in range(rng.randint(1, 2)):
            ox = cx + int(rng.gauss(0, rx * 0.35))
            oy = cy + int(rng.gauss(0, ry * 0.35))
            paint_dab(canvas, size, ox, oy, rng.uniform(1.4, 3.0), rng.uniform(1.2, 2.4),
                      rng.uniform(0, math.pi), rng.choice(shoot_tips), rng.uniform(0.70, 0.95), rng)

    # Sparse tiny pioneer shoots poking through the dark scorched soil everywhere.
    for _ in range(280):
        cx, cy = rng.randrange(size), rng.randrange(size)
        paint_dab(canvas, size, cx, cy, rng.uniform(1.5, 3.2), rng.uniform(1.2, 2.5),
                  rng.uniform(0, math.pi), rng.choice(shoot_mids), rng.uniform(0.65, 0.90), rng)
        if rng.random() < 0.45:
            paint_dab(canvas, size, cx + rng.randint(-1, 1), cy + rng.randint(-1, 1),
                      rng.uniform(1.0, 2.0), rng.uniform(1.0, 1.8),
                      rng.uniform(0, math.pi), rng.choice(shoot_tips), rng.uniform(0.70, 0.95), rng)

    pixels = bytearray(len(data))
    for i in range(size * size):
        i3 = i * 3
        i4 = i * 4
        pixels[i4] = max(0, min(255, round(canvas[i3] * 255)))
        pixels[i4 + 1] = max(0, min(255, round(canvas[i3 + 1] * 255)))
        pixels[i4 + 2] = max(0, min(255, round(canvas[i3 + 2] * 255)))
        pixels[i4 + 3] = data[i4 + 3]

    out = Image.frombytes("RGBA", image.size, bytes(pixels))
    out.save(TARGET)
    digest = hashlib.sha256(TARGET.read_bytes()).hexdigest()
    manifest_path = FOLDER / "materials.json"
    manifest = json.loads(manifest_path.read_text())
    sage = next(entry for entry in manifest if entry["id"] == "sage-ground")
    entry = {
        "id": NAME,
        "width": image.width,
        "height": image.height,
        "sha256": digest,
        "metresPerTile": sage["metresPerTile"],
        "triplanarSharpness": sage["triplanarSharpness"],
    }
    manifest = [e for e in manifest if e["id"] != NAME] + [entry]
    manifest.sort(key=lambda e: e["id"])
    manifest_path.write_text(json.dumps(manifest, indent=2) + "\n")
    print(f"make-sprouting-ground {TARGET.name}: {image.width}x{image.height} sha256 {digest}")


if __name__ == "__main__":
    main()
