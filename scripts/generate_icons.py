"""Generate crisp, flat-matte geometric icons for EkranStudio (zero gradients/neon halo)."""
from __future__ import annotations

import math
import os
import struct
import zlib
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
OUT_DIR = ROOT / "assets" / "icons"
OUT_DIR.mkdir(parents=True, exist_ok=True)


def clamp(v: float, lo: float = 0.0, hi: float = 1.0) -> float:
    return lo if v < lo else hi if v > hi else v


def smoothstep(e0: float, e1: float, x: float) -> float:
    t = clamp((x - e0) / (e1 - e0))
    return t * t * (3.0 - 2.0 * t)


def sdf_round_rect(px: float, py: float, hw: float, hh: float, r: float) -> float:
    qx = abs(px) - hw + r
    qy = abs(py) - hh + r
    outside = math.hypot(max(qx, 0.0), max(qy, 0.0))
    inside = min(max(qx, qy), 0.0)
    return outside + inside - r


def composite(dst: list[float], r: float, g: float, b: float, a: float) -> None:
    sa = clamp(a)
    if sa <= 0.0:
        return
    da = dst[3]
    oa = sa + da * (1.0 - sa)
    if oa <= 0.0:
        return
    dst[0] = (r * sa + dst[0] * da * (1.0 - sa)) / oa
    dst[1] = (g * sa + dst[1] * da * (1.0 - sa)) / oa
    dst[2] = (b * sa + dst[2] * da * (1.0 - sa)) / oa
    dst[3] = oa


def render_pixel(nx: float, ny: float, variant: str, small: bool) -> list[float]:
    """Coordinates nx, ny in [-0.5, 0.5]. Returns linear-ish RGBA [0..255, 0..255, 0..255, 0..1]."""
    px = [0.0, 0.0, 0.0, 0.0]
    aa = 0.004 if not small else 0.015

    # Matte rounded-square tile (modern Windows 11 proportions, sharp & calm)
    tile_hw = 0.45 if not small else 0.47
    tile_r = 0.16 if not small else 0.18
    d_tile = sdf_round_rect(nx, ny, tile_hw, tile_hw, tile_r)
    tile_a = 1.0 - smoothstep(-aa, aa, d_tile)

    if variant == "recording":
        # Solid matte vermilion red background for unmistakable tray recording state
        bg = (210.0, 62.0, 56.0)
        border = (232.0, 108.0, 102.0)
    else:
        # Flat matte graphite (zero purple, zero neon)
        bg = (30.0, 34.0, 40.0)
        border = (62.0, 69.0, 81.0)

    if tile_a > 0.0:
        composite(px, bg[0], bg[1], bg[2], tile_a)
        # Subtle crisp hairline border along the tile edge
        bw = 0.007 if not small else 0.02
        d_border = abs(d_tile + bw) - bw
        border_a = (1.0 - smoothstep(-aa, aa, d_border)) * tile_a
        composite(px, border[0], border[1], border[2], border_a * (0.9 if variant != "recording" else 0.5))

    if variant == "recording":
        # Crisp white rounded inner ring + solid white stop/rec center dot
        dist = math.hypot(nx, ny)
        ring_r = 0.25 if not small else 0.27
        ring_w = 0.036 if not small else 0.055
        d_ring = abs(dist - ring_r) - ring_w
        composite(px, 248.0, 248.0, 248.0, 1.0 - smoothstep(-aa, aa, d_ring))
        dot_r = 0.125 if not small else 0.14
        composite(px, 255.0, 255.0, 255.0, 1.0 - smoothstep(-aa, aa, dist - dot_r))
        return px

    # Normal icon: minimalist clean monitor/frame silhouette + matte vermilion record dot
    if small:
        # At 16-24px keep shapes bold and instantly readable
        frame_hw, frame_hh, frame_r, stroke = 0.30, 0.24, 0.055, 0.048
        d_frame = abs(sdf_round_rect(nx, ny, frame_hw, frame_hh, frame_r)) - stroke * 0.5
        composite(px, 232.0, 236.0, 242.0, 1.0 - smoothstep(-aa, aa, d_frame))
        # Red center recording dot
        dot_r = 0.135
        d_dot = math.hypot(nx, ny) - dot_r
        composite(px, 217.0, 70.0, 62.0, 1.0 - smoothstep(-aa, aa, d_dot))
    else:
        # Subtle recessed screen interior panel (#262B33)
        scr_hw, scr_hh, scr_r = 0.305, 0.225, 0.055
        d_scr = sdf_round_rect(nx, ny + 0.025, scr_hw, scr_hh, scr_r)
        composite(px, 38.0, 43.0, 51.0, 1.0 - smoothstep(-aa, aa, d_scr))

        # Crisp monitor bezel outline (#E4E7EC)
        stroke = 0.036
        d_bezel = abs(d_scr) - stroke * 0.5
        composite(px, 228.0, 231.0, 236.0, 1.0 - smoothstep(-aa, aa, d_bezel))

        # Minimal monitor stand stem + base bar (subtle, architectural)
        stem = sdf_round_rect(nx, ny - 0.258, 0.048, 0.032, 0.006)
        composite(px, 168.0, 175.0, 186.0, 1.0 - smoothstep(-aa, aa, stem))
        base = sdf_round_rect(nx, ny - 0.298, 0.135, 0.018, 0.009)
        composite(px, 228.0, 231.0, 236.0, 1.0 - smoothstep(-aa, aa, base))

        # Clean matte vermilion recording dot (centered in the screen panel)
        dist_dot = math.hypot(nx, ny + 0.025)
        dot_r = 0.095
        composite(px, 217.0, 70.0, 62.0, 1.0 - smoothstep(-aa, aa, dist_dot - dot_r))

        # Tiny sharp top-right viewfinder tick marks inside the bezel for subtle studio feel
        # Top-left L corner inside screen
        l_stroke = 0.016
        corner_ox, corner_oy = -0.195, -0.135
        l_h = sdf_round_rect(nx - (corner_ox + 0.035), ny - corner_oy, 0.042, l_stroke * 0.5, 0.004)
        l_v = sdf_round_rect(nx - corner_ox, ny - (corner_oy + 0.035), l_stroke * 0.5, 0.042, 0.004)
        composite(px, 140.0, 149.0, 162.0, (1.0 - smoothstep(-aa, aa, min(l_h, l_v))) * 0.9)

        # Bottom-right L corner inside screen
        br_ox, br_oy = 0.195, 0.085
        r_h = sdf_round_rect(nx - (br_ox - 0.035), ny - br_oy, 0.042, l_stroke * 0.5, 0.004)
        r_v = sdf_round_rect(nx - br_ox, ny - (br_oy - 0.035), l_stroke * 0.5, 0.042, 0.004)
        composite(px, 140.0, 149.0, 162.0, (1.0 - smoothstep(-aa, aa, min(r_h, r_v))) * 0.9)

    return px


def render_icon_rgba(size: int, variant: str = "normal", samples: int = 4) -> bytes:
    """Supersampled RGBA bitmap."""
    small = size <= 24
    buf = bytearray(size * size * 4)
    inv_n2 = 1.0 / (samples * samples)
    for y in range(size):
        for x in range(size):
            ar = ag = ab = aa = 0.0
            for sy in range(samples):
                ny = (y + (sy + 0.5) / samples) / size - 0.5
                for sx in range(samples):
                    nx = (x + (sx + 0.5) / samples) / size - 0.5
                    c = render_pixel(nx, ny, variant, small)
                    a = c[3]
                    ar += c[0] * a
                    ag += c[1] * a
                    ab += c[2] * a
                    aa += a
            out_a = aa * inv_n2
            idx = (y * size + x) * 4
            if out_a > 1e-6:
                buf[idx] = int(round(clamp(ar / aa, 0.0, 255.0)))
                buf[idx + 1] = int(round(clamp(ag / aa, 0.0, 255.0)))
                buf[idx + 2] = int(round(clamp(ab / aa, 0.0, 255.0)))
                buf[idx + 3] = int(round(clamp(out_a * 255.0, 0.0, 255.0)))
    return bytes(buf)


def png_chunk(chunk_type: bytes, data: bytes) -> bytes:
    crc = zlib.crc32(chunk_type + data) & 0xFFFFFFFF
    return struct.pack(">I", len(data)) + chunk_type + data + struct.pack(">I", crc)


def encode_png(size: int, rgba: bytes) -> bytes:
    sig = b"\x89PNG\r\n\x1a\n"
    ihdr = struct.pack(">IIBBBBB", size, size, 8, 6, 0, 0, 0)
    stride = size * 4
    raw = bytearray()
    for y in range(size):
        raw.append(0)
        raw.extend(rgba[y * stride : (y + 1) * stride])
    idat = zlib.compress(bytes(raw), level=9)
    return sig + png_chunk(b"IHDR", ihdr) + png_chunk(b"IDAT", idat) + png_chunk(b"IEND", b"")


def encode_ico(images: list[tuple[int, bytes]]) -> bytes:
    header = struct.pack("<HHH", 0, 1, len(images))
    offset = 6 + 16 * len(images)
    entries = bytearray()
    bodies = bytearray()
    for size, png_data in images:
        dim = 0 if size >= 256 else size
        entries.extend(struct.pack("<BBBBHHII", dim, dim, 0, 0, 1, 32, len(png_data), offset))
        bodies.extend(png_data)
        offset += len(png_data)
    return header + bytes(entries) + bytes(bodies)


def main() -> None:
    app_sizes = [16, 24, 32, 48, 64, 128, 256]
    app_imgs: list[tuple[int, bytes]] = []
    for s in app_sizes:
        ss = 2 if s >= 128 else 4
        rgba = render_icon_rgba(s, "normal", samples=ss)
        png = encode_png(s, rgba)
        app_imgs.append((s, png))
        if s == 256:
            (OUT_DIR / "app.png").write_bytes(png)

    (OUT_DIR / "app.ico").write_bytes(encode_ico(app_imgs))

    tray_normal = [(s, encode_png(s, render_icon_rgba(s, "normal", samples=4))) for s in (16, 24, 32)]
    tray_rec = [(s, encode_png(s, render_icon_rgba(s, "recording", samples=4))) for s in (16, 24, 32)]
    (OUT_DIR / "tray.ico").write_bytes(encode_ico(tray_normal))
    (OUT_DIR / "tray-recording.ico").write_bytes(encode_ico(tray_rec))

    print(f"Generated icons in {OUT_DIR}: app.ico, app.png, tray.ico, tray-recording.ico")


if __name__ == "__main__":
    main()
