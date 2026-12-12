#!/usr/bin/env python3
"""Convert a Nano Banana Pro 5x4 character sprite sheet into a GoldenAxe Path-B Custom Hero mod folder.

Usage:
    python3 tools/nano_to_goldenaxe.py input_sheet.png \
        --slug cyber-knight \
        --name "CYBER KNIGHT" \
        --magic ax \
        --out GoldenAxe/Assets/GoldenAxe/Heroes/cyber-knight

Requirements:
    Python 3.9+ and Pillow (pip install pillow). No other dependencies.
"""

from __future__ import annotations

import argparse
import json
import math
from collections import deque
from pathlib import Path
from typing import Dict, List, Optional, Sequence, Tuple

from PIL import Image, ImageDraw

# 5 columns x 4 rows canonical Nano Banana Pro One-Shot Grid:
# Row 0: Idle, Walk1, Walk2, Walk3, Walk4
# Row 1: Run1, Run2, Run3, Jump, JumpAttack
# Row 2: AtkWindup, AtkSlash, AtkHeavy, KneeThrow, MagicCast
# Row 3: Hurt, Knockdown, SleepDown, Rider, Portrait
CELL_NAMES: List[str] = [
    "idle", "walk1", "walk2", "walk3", "walk4",
    "run1", "run2", "run3", "jump", "jump_attack",
    "atk_windup", "atk_slash", "atk_heavy", "knee_throw", "magic_cast",
    "hurt", "knockdown", "sleep_down", "rider", "portrait",
]

DEFAULT_THRESHOLDS = {
    "ax": [1, 3, 5, 6],
    "tyris": [1, 5, 6, 7, 8, 9],
    "gilius": [1, 2, 4],
}

SHEET_WIDTH = 2048  # Must match ArcadeData.SpriteStride (sprites-0.png width)
OUTLINE_PEN = 14    # Pen 14 = #000000 -> activates ArcadeRenderer soft silhouette edges


def color_dist_sq(c1: Tuple[int, int, int], c2: Tuple[int, int, int]) -> int:
    dr = c1[0] - c2[0]
    dg = c1[1] - c2[1]
    db = c1[2] - c2[2]
    return dr * dr * 2 + dg * dg * 3 + db * db


def detect_bg_color(img: Image.Image, mode: str) -> Optional[Tuple[int, int, int]]:
    if mode == "alpha":
        return None
    if mode == "magenta":
        return (255, 0, 255)
    if mode == "green":
        return (0, 255, 0)
    # Auto: inspect corners; if corners are already transparent, use alpha
    rgba = img.convert("RGBA")
    w, h = rgba.size
    corners = [
        rgba.getpixel((0, 0)),
        rgba.getpixel((w - 1, 0)),
        rgba.getpixel((0, h - 1)),
        rgba.getpixel((w - 1, h - 1)),
    ]
    if sum(1 for c in corners if c[3] < 16) >= 3:
        return None
    # Pick median-like corner RGB
    rgbs = [(c[0], c[1], c[2]) for c in corners]
    best = min(rgbs, key=lambda c: sum(color_dist_sq(c, o) for o in rgbs))
    return best


def strip_background_flood(img: Image.Image, bg_rgb: Optional[Tuple[int, int, int]], tolerance: int = 58) -> Image.Image:
    """Remove background using edge flood-fill so interior sprite colors matching BG are preserved."""
    rgba = img.convert("RGBA")
    w, h = rgba.size
    if bg_rgb is None:
        return rgba

    px = rgba.load()
    tol_sq = tolerance * tolerance * 6  # weighted dist scale (2+3+1=6)
    visited = bytearray(w * h)
    q: deque[Tuple[int, int]] = deque()

    def is_bg(r: int, g: int, b: int, a: int) -> bool:
        if a < 16:
            return True
        return color_dist_sq((r, g, b), bg_rgb) <= tol_sq

    # Seed all border pixels
    for x in range(w):
        for y in (0, h - 1):
            r, g, b, a = px[x, y]
            if is_bg(r, g, b, a):
                idx = y * w + x
                if not visited[idx]:
                    visited[idx] = 1
                    q.append((x, y))
    for y in range(h):
        for x in (0, w - 1):
            r, g, b, a = px[x, y]
            if is_bg(r, g, b, a):
                idx = y * w + x
                if not visited[idx]:
                    visited[idx] = 1
                    q.append((x, y))

    # Also seed interior pure-BG regions between sprite cells (grid valleys)
    step_x = max(1, w // 25)
    step_y = max(1, h // 20)
    tight_tol_sq = (tolerance // 2) ** 2 * 6
    for y in range(0, h, step_y):
        for x in range(0, w, step_x):
            idx = y * w + x
            if visited[idx]:
                continue
            r, g, b, a = px[x, y]
            if a < 16 or color_dist_sq((r, g, b), bg_rgb) <= tight_tol_sq:
                visited[idx] = 1
                q.append((x, y))

    while q:
        x, y = q.popleft()
        px[x, y] = (0, 0, 0, 0)
        for nx, ny in ((x - 1, y), (x + 1, y), (x, y - 1), (x, y + 1)):
            if 0 <= nx < w and 0 <= ny < h:
                nidx = ny * w + nx
                if not visited[nidx]:
                    r, g, b, a = px[nx, ny]
                    if is_bg(r, g, b, a):
                        visited[nidx] = 1
                        q.append((nx, ny))

    # Also clear enclosed background pockets (e.g. between arm and torso or between legs)
    # whenever the detected background is a high-chroma key color (magenta/green/cyan).
    bg_chroma = max(bg_rgb) - min(bg_rgb)
    if bg_chroma >= 140:
        pocket_tol_sq = int((tolerance * 0.95) ** 2 * 6)
        for y in range(h):
            for x in range(w):
                r, g, b, a = px[x, y]
                if a == 0:
                    continue
                if color_dist_sq((r, g, b), bg_rgb) <= pocket_tol_sq:
                    px[x, y] = (0, 0, 0, 0)

    # Defringe 1px magenta/green halo on silhouette edges (two passes for JPEG compression edges)
    halo_tol_sq = (tolerance + 50) ** 2 * 6
    for _ in range(2):
        to_clear: List[Tuple[int, int]] = []
        for y in range(h):
            for x in range(w):
                r, g, b, a = px[x, y]
                if a == 0:
                    continue
                if color_dist_sq((r, g, b), bg_rgb) <= halo_tol_sq:
                    touches_bg = False
                    for nx, ny in ((x - 1, y), (x + 1, y), (x, y - 1), (x, y + 1)):
                        if 0 <= nx < w and 0 <= ny < h and px[nx, ny][3] == 0:
                            touches_bg = True
                            break
                    if touches_bg:
                        to_clear.append((x, y))
        for x, y in to_clear:
            px[x, y] = (0, 0, 0, 0)

    return rgba


def find_grid_cuts(alpha_img: Image.Image, cols: int, rows: int) -> Tuple[List[int], List[int]]:
    """Find smart column/row cut lines near nominal grid boundaries using minimum-ink valleys."""
    w, h = alpha_img.size
    a_bytes = alpha_img.tobytes()

    col_ink = [0] * w
    row_ink = [0] * h
    for y in range(h):
        row_off = y * w
        r_sum = 0
        for x in range(w):
            if a_bytes[row_off + x] > 16:
                col_ink[x] += 1
                r_sum += 1
        row_ink[y] = r_sum

    def best_cuts(ink: List[int], total: int, divisions: int) -> List[int]:
        cuts = [0]
        cell = total / divisions
        margin = int(cell * 0.18)
        for i in range(1, divisions):
            nominal = int(round(i * cell))
            lo = max(cuts[-1] + 4, nominal - margin)
            hi = min(total - 4, nominal + margin)
            # Prefer minimum ink, breaking ties by closeness to nominal
            best_pos = min(range(lo, hi + 1), key=lambda p: (ink[p], abs(p - nominal)))
            cuts.append(best_pos)
        cuts.append(total)
        return cuts

    return best_cuts(col_ink, w, cols), best_cuts(row_ink, h, rows)


def crop_to_content(cell: Image.Image) -> Image.Image:
    bbox = cell.getbbox()
    if bbox is None:
        return Image.new("RGBA", (1, 1), (0, 0, 0, 0))
    return cell.crop(bbox)


def downscale_pixel_art(sprite: Image.Image, target_w: int, target_h: int, mode: str = "box") -> Image.Image:
    target_w = max(1, target_w)
    target_h = max(1, target_h)
    resample = Image.Resampling.NEAREST if mode == "nearest" else Image.Resampling.BOX
    scaled = sprite.resize((target_w, target_h), resample=resample)
    px = scaled.load()
    # Crisp binary alpha
    for y in range(target_h):
        for x in range(target_w):
            r, g, b, a = px[x, y]
            if a < 128:
                px[x, y] = (0, 0, 0, 0)
            else:
                px[x, y] = (r, g, b, 255)
    return crop_to_content(scaled)


def add_black_outline(sprite: Image.Image) -> Image.Image:
    """Ensure a clean 1px #000000 silhouette outline (triggers GoldenAxe soft outline blending)."""
    w, h = sprite.size
    out = Image.new("RGBA", (w + 2, h + 2), (0, 0, 0, 0))
    out.paste(sprite, (1, 1))
    src = sprite.load()
    dst = out.load()
    for y in range(h):
        for x in range(w):
            if src[x, y][3] == 0:
                continue
            for dx, dy in ((-1, 0), (1, 0), (0, -1), (0, 1)):
                nx, ny = x + dx, y + dy
                if nx < 0 or nx >= w or ny < 0 or ny >= h or src[nx, ny][3] == 0:
                    if dst[nx + 1, ny + 1][3] == 0:
                        dst[nx + 1, ny + 1] = (0, 0, 0, 255)
    return out


def iter_pixels(img: Image.Image):
    return img.get_flattened_data() if hasattr(img, "get_flattened_data") else img.getdata()


def build_shared_palette(sprites: Sequence[Image.Image], max_colors: int = 13) -> List[Tuple[int, int, int]]:
    """Quantize all non-black opaque pixels across all poses into 13 vibrant colors + reserved #000000."""
    samples: List[Tuple[int, int, int]] = []
    for sp in sprites:
        for r, g, b, a in iter_pixels(sp):
            if a < 128:
                continue
            # Keep very dark ink/outlines mapped to OUTLINE_PEN (#000000)
            if r + g + b < 42:
                continue
            samples.append((r, g, b))

    if not samples:
        palette = [(0, 0, 0)] * 16
        palette[1] = (255, 255, 255)
        return palette

    strip_w = min(len(samples), 4096)
    strip_h = math.ceil(len(samples) / strip_w)
    strip = Image.new("RGB", (strip_w, strip_h), samples[0])
    flat = samples + [samples[0]] * (strip_w * strip_h - len(samples))
    strip.putdata(flat)
    quantized = strip.quantize(colors=max_colors, method=Image.Quantize.MEDIANCUT)
    raw_pal = quantized.getpalette()[: max_colors * 3]
    colors: List[Tuple[int, int, int]] = []
    for i in range(0, len(raw_pal), 3):
        rgb = (raw_pal[i], raw_pal[i + 1], raw_pal[i + 2])
        if rgb not in colors:
            colors.append(rgb)

    # Build 16-color GoldenAxe palette:
    # 0 = transparent, 1..13 = character colors, 14 = #000000 (outline/ink), 15 = unused
    palette: List[Tuple[int, int, int]] = [(0, 0, 0)] * 16
    for idx, rgb in enumerate(colors[:max_colors], start=1):
        palette[idx] = rgb
    palette[OUTLINE_PEN] = (0, 0, 0)
    palette[15] = (0, 0, 0)
    return palette


def map_sprite_to_pens(sprite: Image.Image, palette: Sequence[Tuple[int, int, int]]) -> Image.Image:
    """Convert RGBA sprite into GoldenAxe 4-bit pen PNG (R=G=B=pen*17, A=255; transparent=A=0)."""
    w, h = sprite.size
    pen_img = Image.new("RGBA", (w, h), (0, 0, 0, 0))
    src = sprite.load()
    dst = pen_img.load()
    valid_pens = list(range(1, 15))
    cache: Dict[Tuple[int, int, int], int] = {}

    for y in range(h):
        for x in range(w):
            r, g, b, a = src[x, y]
            if a < 128:
                continue
            if r + g + b < 42:
                pen = OUTLINE_PEN
            else:
                rgb = (r, g, b)
                pen = cache.get(rgb)
                if pen is None:
                    pen = min(valid_pens, key=lambda p: color_dist_sq(rgb, palette[p]))
                    cache[rgb] = pen
            val = pen * 17
            dst[x, y] = (val, val, val, 255)
    return pen_img


def render_pen_to_rgb(pen_img: Image.Image, palette: Sequence[Tuple[int, int, int]]) -> Image.Image:
    w, h = pen_img.size
    rgb_img = Image.new("RGBA", (w, h), (0, 0, 0, 0))
    src = pen_img.load()
    dst = rgb_img.load()
    for y in range(h):
        for x in range(w):
            r, _, _, a = src[x, y]
            if a == 0:
                continue
            pen = round(r / 17.0)
            if 0 < pen < 15:
                cr, cg, cb = palette[pen]
                dst[x, y] = (cr, cg, cb, 255)
    return rgb_img


def build_portrait(cell: Image.Image) -> Tuple[Image.Image, List[str]]:
    """Create 16x16 7-color GoldenAxe HUD portrait (R=pen*32, pens 1..7) + 8-color hex palette."""
    cropped = crop_to_content(cell)
    w, h = cropped.size
    side = max(w, h)
    sq = Image.new("RGBA", (side, side), (0, 0, 0, 0))
    sq.paste(cropped, ((side - w) // 2, (side - h) // 2))
    small = sq.resize((16, 16), resample=Image.Resampling.BOX)

    opaque = [(r, g, b) for r, g, b, a in iter_pixels(small) if a >= 128]
    if not opaque:
        return Image.new("RGBA", (16, 16), (0, 0, 0, 0)), ["000000"] * 8

    strip = Image.new("RGB", (len(opaque), 1))
    strip.putdata(opaque)
    q = strip.quantize(colors=7, method=Image.Quantize.MEDIANCUT)
    raw = q.getpalette()[:21]
    colors: List[Tuple[int, int, int]] = [(0, 0, 0)]
    for i in range(0, len(raw), 3):
        colors.append((raw[i], raw[i + 1], raw[i + 2]))
    while len(colors) < 8:
        colors.append((0, 0, 0))

    out = Image.new("RGBA", (16, 16), (0, 0, 0, 0))
    src = small.load()
    dst = out.load()
    for y in range(16):
        for x in range(16):
            r, g, b, a = src[x, y]
            if a < 128:
                continue
            pen = min(range(1, 8), key=lambda p: color_dist_sq((r, g, b), colors[p]))
            v = min(255, pen * 32)
            dst[x, y] = (v, v, v, 255)

    hex_colors = [f"{r:02x}{g:02x}{b:02x}" for r, g, b in colors]
    return out, hex_colors


def build_select_portrait(cell: Image.Image, size: int = 52) -> Image.Image:
    """Create a crisp 52x52 quantized RGB portrait for the Hero Selection screen golden frame."""
    cropped = crop_to_content(cell)
    w, h = cropped.size
    side = max(w, h)
    # Dark obsidian backdrop matching the ornate selection frame interior
    sq = Image.new("RGBA", (side, side), (10, 12, 18, 255))
    sq.paste(cropped, ((side - w) // 2, (side - h) // 2), cropped)
    small = sq.resize((size, size), resample=Image.Resampling.LANCZOS).convert("RGB")
    quant = small.quantize(colors=24, method=Image.Quantize.MEDIANCUT)
    return quant.convert("RGBA")


def pack_atlas(pen_frames: List[Tuple[str, Image.Image, int, int]]) -> Tuple[Image.Image, Dict[str, List[int]]]:
    """Pack pen frames into a 2048px-wide GoldenAxe sprite sheet."""
    padding = 2
    x, y, row_h = 0, 0, 0
    placements: List[Tuple[str, Image.Image, int, int, int, int]] = []
    for name, img, ox, oy in pen_frames:
        fw, fh = img.size
        if x + fw + padding > SHEET_WIDTH:
            x = 0
            y += row_h + padding
            row_h = 0
        placements.append((name, img, x, y, ox, oy))
        x += fw + padding
        row_h = max(row_h, fh)

    total_h = max(16, y + row_h + padding)
    atlas = Image.new("RGBA", (SHEET_WIDTH, total_h), (0, 0, 0, 0))
    frame_meta: Dict[str, List[int]] = {}
    for name, img, px_x, px_y, ox, oy in placements:
        atlas.paste(img, (px_x, px_y))
        fw, fh = img.size
        frame_meta[name] = [px_x, px_y, fw, fh, ox, oy]
    return atlas, frame_meta


def save_preview(rgb_frames: List[Tuple[str, Image.Image]], portrait_pen: Image.Image, portrait_hex: List[str], out_path: Path) -> None:
    """Save an easy-to-inspect 3x zoomed contact sheet with labels and anchor lines."""
    scale = 3
    cols = 5
    cell_w, cell_h = 110 * scale, 96 * scale
    rows = math.ceil((len(rgb_frames) + 1) / cols)
    canvas = Image.new("RGBA", (cols * cell_w, rows * cell_h), (28, 30, 42, 255))
    draw = ImageDraw.Draw(canvas)

    for idx, (name, img) in enumerate(rgb_frames):
        c, r = idx % cols, idx // cols
        x0, y0 = c * cell_w, r * cell_h
        draw.rectangle([x0 + 2, y0 + 2, x0 + cell_w - 3, y0 + cell_h - 3], outline=(70, 76, 100, 255))
        zoomed = img.resize((img.width * scale, img.height * scale), resample=Image.Resampling.NEAREST)
        gx = x0 + (cell_w - zoomed.width) // 2
        gy = y0 + cell_h - 24 - zoomed.height
        # Ground baseline
        draw.line([(x0 + 10, y0 + cell_h - 24), (x0 + cell_w - 10, y0 + cell_h - 24)], fill=(90, 200, 120, 255))
        canvas.paste(zoomed, (gx, gy), zoomed)
        draw.text((x0 + 8, y0 + 6), f"{idx}: {name} ({img.width}x{img.height})", fill=(230, 235, 255, 255))

    # Draw portrait in last slot
    p_idx = len(rgb_frames)
    c, r = p_idx % cols, p_idx // cols
    x0, y0 = c * cell_w, r * cell_h
    p_rgb = Image.new("RGBA", (16, 16), (0, 0, 0, 0))
    pal = [(int(h[0:2], 16), int(h[2:4], 16), int(h[4:6], 16)) for h in portrait_hex]
    psrc, pdst = portrait_pen.load(), p_rgb.load()
    for py in range(16):
        for px in range(16):
            rv, _, _, av = psrc[px, py]
            if av > 0:
                pen = min(7, round(rv / 32.0))
                if pen > 0:
                    pdst[px, py] = (*pal[pen], 255)
    p_zoom = p_rgb.resize((16 * 8, 16 * 8), resample=Image.Resampling.NEAREST)
    canvas.paste(p_zoom, (x0 + (cell_w - p_zoom.width) // 2, y0 + 40), p_zoom)
    draw.text((x0 + 8, y0 + 6), "HUD portrait (16x16)", fill=(255, 220, 110, 255))

    canvas.save(out_path)


def build_hero_json(
    slug: str,
    name: str,
    magic_key: str,
    template: str,
    thresholds: List[int],
    palette: List[Tuple[int, int, int]],
    portrait_colors: List[str],
    frames: Dict[str, List[int]],
    weapon_swipes: bool,
    combat_style: str = "balanced",
) -> dict:
    # Build ordered frame list & lookup index
    frame_names = list(frames.keys())
    idx = {k: i for i, k in enumerate(frame_names)}

    def step(fname: str, dur: int, dx: int = 0, dy: int = 0, flip: bool = False) -> list:
        # [localFrameIndex, durationTicks60Hz, flags, dx, dy, [bodyL, bodyR, bodyT, bodyB]]
        return [idx[fname], dur, 1 if flip else 0, dx, dy, [-8, 10, -50, 0]]

    animations = {
        "idle": [step("idle", 1)],
        "walk": [step("walk1", 6), step("walk2", 6), step("walk3", 6), step("walk4", 6)],
        "walkUp": [step("walk1", 6), step("walk2", 6), step("walk3", 6), step("walk4", 6)],
        "run": [step("run1", 5), step("run2", 5), step("run3", 5), step("run2", 5)],
        # Attacks: hitStepIndex aligns with peak strike frame
        "atk1": [
            step("atk_windup", 4),
            step("atk_windup", 4),
            step("atk_slash", 4, dx=4),
            step("atk_slash", 4, dx=6),
            step("atk_windup", 3),
        ],
        "atk2": [
            step("atk_windup", 4),
            step("atk_slash", 4, dx=5),
            step("atk_heavy", 5, dx=8),
            step("atk_windup", 4),
        ],
        "atk3": [
            step("atk_windup", 4),
            step("atk_slash", 4, dx=5),
            step("atk_heavy", 6, dx=10),
            step("atk_heavy", 4, dx=8),
            step("atk_windup", 4),
        ],
        "atk4": [
            step("atk_windup", 5),
            step("atk_slash", 4, dx=6),
            step("atk_heavy", 6, dx=12),
            step("atk_heavy", 5, dx=10),
            step("atk_windup", 4),
        ],
        "hurt": [step("hurt", 10), step("hurt", 8)],
        "fly": [step("hurt", 6), step("knockdown", 8), step("knockdown", 8), step("sleep_down", 8), step("sleep_down", 12)],
        # Game.cs:2316 seeks step index 1 for grounded-down pose!
        "getUp": [step("sleep_down", 10), step("sleep_down", 18), step("jump", 6), step("idle", 6)],
        "jump": [step("jump", 8), step("jump", 10), step("jump", 10)],
        "jumpAttack": [step("jump", 3), step("jump_attack", 10, dx=4), step("jump_attack", 8, dx=4)],
        "magic": [step("magic_cast", 12), step("magic_cast", 12)],
        "knee": [step("knee_throw", 5, dx=4), step("knee_throw", 5, dx=6), step("idle", 4)],
        "throw": [step("knee_throw", 6, dx=4), step("atk_heavy", 6, dx=8), step("atk_heavy", 6, dx=8), step("idle", 6)],
        "back": [step("atk_windup", 4, flip=True), step("atk_heavy", 6, dx=8, flip=True), step("atk_heavy", 5, dx=6, flip=True), step("idle", 4)],
        "dash": [step("atk_slash", 10, dx=8)],
        "plunge": [step("jump_attack", 12, dx=4)],
    }

    # [knockFlag, damage, hitStepIndex, hitLeft, hitRight, hitTop, hitBottom]
    if combat_style == "brawler":
        # Heavy unarmed Iron-Fist Brawler: tighter punch reach, higher impact damage & knockback
        attacks = {
            "atk1": [1, 3, 2, 0, 30, -54, -12],
            "atk2": [1, 3, 2, 0, 32, -56, -12],
            "atk3": [5, 5, 2, 0, 36, -58, -10],
            "atk4": [6, 6, 2, 0, 38, -60, -10],
            "jumpAttack": [5, 5, 1, 0, 30, -48, 4],
            "knee": [1, 3, 1, 0, 26, -48, -8],
            "throw": [5, 5, 1, 0, 30, -52, -8],
            "back": [5, 5, 1, 0, 34, -56, -10],
            "dash": [5, 5, 0, 0, 34, -54, -10],
            "plunge": [5, 6, 0, 0, 32, -46, 8],
        }
    else:
        attacks = {
            "atk1": [1, 2, 2, 0, 34, -56, -12],
            "atk2": [1, 2, 2, 0, 38, -58, -12],
            "atk3": [5, 3, 2, 0, 42, -60, -10],
            "atk4": [5, 4, 2, 0, 44, -62, -10],
            "jumpAttack": [5, 3, 1, 0, 34, -48, 4],
            "knee": [1, 2, 1, 0, 26, -48, -8],
            "throw": [5, 4, 1, 0, 30, -52, -8],
            "back": [5, 3, 1, 0, 38, -56, -10],
            "dash": [5, 3, 0, 0, 36, -54, -10],
            "plunge": [5, 4, 0, 0, 34, -46, 8],
        }

    return {
        "schemaVersion": 1,
        "slug": slug,
        "name": name.upper(),
        "magicKey": magic_key,
        "template": template,
        "magicThresholds": thresholds,
        "weaponSwipes": weapon_swipes,
        "palette": "".join(f"{r:02x}{g:02x}{b:02x}" for r, g, b in palette),
        "portraitColors": portrait_colors,
        "selectFrame": idx["select"],
        "sleepFrame": idx["sleep_down"],
        "riderFrame": idx["rider"],
        "riderOffset": [4, -12],
        "frames": [frames[k] for k in frame_names],
        "frameNames": frame_names,
        "animations": animations,
        "attacks": attacks,
    }


def main() -> None:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("input", type=Path, help="Path to Nano Banana Pro 5x4 sprite sheet PNG")
    parser.add_argument("--slug", required=True, help="ASCII slug (e.g. cyber-knight)")
    parser.add_argument("--name", required=True, help="Display name (e.g. 'CYBER KNIGHT')")
    parser.add_argument("--out", type=Path, required=True, help="Output hero mod directory")
    parser.add_argument("--magic", choices=["ax", "tyris", "gilius"], default="ax", help="Magic school to inherit")
    parser.add_argument("--template", choices=["ax", "tyris", "gilius"], default="ax", help="Base hero template")
    parser.add_argument("--thresholds", default="", help="Comma-separated magic potion thresholds, e.g. 1,3,5,6")
    parser.add_argument("--target-height", type=int, default=56, help="Standing idle sprite height in px (default: 56)")
    parser.add_argument("--select-height", type=int, default=78, help="Hero-select carousel sprite height in px (default: 78)")
    parser.add_argument("--bg", choices=["auto", "magenta", "green", "alpha"], default="auto")
    parser.add_argument("--bg-tolerance", type=int, default=58, help="Background color removal tolerance (default: 58)")
    parser.add_argument("--resample", choices=["box", "nearest"], default="box")
    parser.add_argument("--no-outline", action="store_true", help="Do not enforce a 1px #000000 outer silhouette outline")
    parser.add_argument("--weapon-swipes", action="store_true", help="Keep classic Golden Axe weapon swipe overlays")
    parser.add_argument("--style", choices=["balanced", "brawler"], default="balanced", help="Combat hitbox/damage profile")
    args = parser.parse_args()

    src = Image.open(args.input).convert("RGBA")
    bg_rgb = detect_bg_color(src, args.bg)
    print(f"Loaded {args.input} ({src.width}x{src.height}), detected bg={bg_rgb}")

    clean = strip_background_flood(src, bg_rgb, tolerance=args.bg_tolerance)
    col_cuts, row_cuts = find_grid_cuts(clean.getchannel("A"), cols=5, rows=4)
    print(f"Detected 5x4 cuts: X={col_cuts}, Y={row_cuts}")

    raw_cells: Dict[str, Image.Image] = {}
    for r in range(4):
        for c in range(5):
            name = CELL_NAMES[r * 5 + c]
            cell = clean.crop((col_cuts[c], row_cuts[r], col_cuts[c + 1], row_cuts[r + 1]))
            raw_cells[name] = crop_to_content(cell)

    idle_h = max(1, raw_cells["idle"].height)
    base_scale = args.target_height / float(idle_h)
    select_scale = args.select_height / float(idle_h)
    print(f"Idle raw size={raw_cells['idle'].size}, base_scale={base_scale:.4f}, select_scale={select_scale:.4f}")

    scaled_sprites: List[Tuple[str, Image.Image]] = []
    # 1. Select pose (taller version of idle for the skull carousel)
    sel_w = max(1, round(raw_cells["idle"].width * select_scale))
    sel_h = max(1, round(raw_cells["idle"].height * select_scale))
    sel_sp = downscale_pixel_art(raw_cells["idle"], sel_w, sel_h, args.resample)
    if not args.no_outline:
        sel_sp = add_black_outline(sel_sp)
    scaled_sprites.append(("select", sel_sp))

    # 2. All 19 gameplay poses at uniform scale (preserving relative proportions!)
    for name in CELL_NAMES:
        if name == "portrait":
            continue
        raw = raw_cells[name]
        tw = max(1, round(raw.width * base_scale))
        th = max(1, round(raw.height * base_scale))
        # Clamp extreme outliers while keeping proportions
        if th > 88:
            ratio = 88.0 / th
            tw, th = max(1, round(tw * ratio)), 88
        if tw > 104:
            ratio = 104.0 / tw
            tw, th = 104, max(1, round(th * ratio))
        sp = downscale_pixel_art(raw, tw, th, args.resample)
        if not args.no_outline:
            sp = add_black_outline(sp)
        scaled_sprites.append((name, sp))

    # 3. Shared 14-color palette (+ reserved #000000 at pen 14)
    palette = build_shared_palette([sp for _, sp in scaled_sprites], max_colors=13)

    # 4. Map to GoldenAxe 4-bit pens & compute foot-center anchors (Ox, Oy)
    pen_frames: List[Tuple[str, Image.Image, int, int]] = []
    rgb_preview_frames: List[Tuple[str, Image.Image]] = []
    for name, sp in scaled_sprites:
        pen_img = map_sprite_to_pens(sp, palette)
        ox = -(pen_img.width // 2)
        oy = -pen_img.height
        pen_frames.append((name, pen_img, ox, oy))
        rgb_preview_frames.append((name, render_pen_to_rgb(pen_img, palette)))

    # 5. Pack 2048px-wide pen atlas + build 16x16 HUD portrait + 52x52 select portrait
    atlas, frame_meta = pack_atlas(pen_frames)
    portrait_pen, portrait_colors = build_portrait(raw_cells["portrait"])
    select_portrait = build_select_portrait(raw_cells["portrait"], size=52)

    thresholds = (
        [int(x.strip()) for x in args.thresholds.split(",") if x.strip()]
        if args.thresholds.strip()
        else DEFAULT_THRESHOLDS[args.magic]
    )

    hero_json = build_hero_json(
        slug=args.slug,
        name=args.name,
        magic_key=args.magic,
        template=args.template,
        thresholds=thresholds,
        palette=palette,
        portrait_colors=portrait_colors,
        frames=frame_meta,
        weapon_swipes=args.weapon_swipes,
        combat_style=args.style,
    )

    args.out.mkdir(parents=True, exist_ok=True)
    atlas.save(args.out / "sheet.png")
    portrait_pen.save(args.out / "portrait.png")
    select_portrait.save(args.out / "select-portrait.png")
    (args.out / "hero.json").write_text(json.dumps(hero_json, indent=2), encoding="utf-8")
    save_preview(rgb_preview_frames, portrait_pen, portrait_colors, args.out / "preview.png")

    print(f"\nExported custom hero '{args.name}' to: {args.out}")
    print(f"  sheet.png           : {atlas.width}x{atlas.height} (4-bit pen atlas, {len(pen_frames)} frames)")
    print(f"  portrait.png        : 16x16 (3-bit pen HUD portrait)")
    print(f"  select-portrait.png : 52x52 (selection screen portrait)")
    print(f"  hero.json           : schema v1, magic={args.magic}, thresholds={thresholds}")
    print(f"  preview.png         : 3x zoomed RGB contact sheet for visual verification")


if __name__ == "__main__":
    main()
