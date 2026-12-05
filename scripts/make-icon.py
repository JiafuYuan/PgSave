#!/usr/bin/env python3
"""生成 PgSave 图标（无第三方依赖）：蓝色圆角方块 + 白色下载箭头。

产物：src/PgSave.Desktop/Assets/pgsave.ico（16/32/48/64/128）
以及 docs/screenshots/icon-preview.png 便于肉眼检查。
"""

from __future__ import annotations

import struct
import zlib
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
ICO_PATH = ROOT / "src/PgSave.Desktop/Assets/pgsave.ico"
PREVIEW_PATH = ROOT / "docs/screenshots/icon-preview.png"

BG = (37, 99, 235)      # #2563EB
FG = (255, 255, 255)
SIZES = (16, 32, 48, 64, 128)
SS = 4                  # 每像素 4x4 超采样，边缘更平滑


def inside_rounded_rect(x: float, y: float, r: float = 0.20) -> bool:
    """单位方块向内缩进 r 之后，到它的距离不超过 r 即为圆角矩形内部。"""
    if not (0.0 <= x <= 1.0 and 0.0 <= y <= 1.0):
        return False
    cx = min(max(x, r), 1.0 - r)
    cy = min(max(y, r), 1.0 - r)
    return (x - cx) ** 2 + (y - cy) ** 2 <= r * r


def inside_arrow(x: float, y: float) -> bool:
    if 0.42 <= x <= 0.58 and 0.16 <= y <= 0.52:
        return True
    # 向下箭头头部
    if 0.50 <= y <= 0.74:
        half = 0.22 * (0.74 - y) / (0.74 - 0.50)
        if abs(x - 0.5) <= half:
            return True
    # 底座横条
    if 0.28 <= x <= 0.72 and 0.80 <= y <= 0.88:
        return True
    return False


def render(size: int) -> bytes:
    """返回 RGBA 像素（自上而下，供 PNG 使用）。"""
    pixels = bytearray()
    step = 1.0 / (size * SS)
    for py in range(size):
        for px in range(size):
            bg_hits = 0
            fg_hits = 0
            for sy in range(SS):
                for sx in range(SS):
                    x = (px * SS + sx + 0.5) * step
                    y = (py * SS + sy + 0.5) * step
                    if not inside_rounded_rect(x, y):
                        continue
                    bg_hits += 1
                    if inside_arrow(x, y):
                        fg_hits += 1
            total = SS * SS
            if bg_hits == 0:
                pixels += b"\x00\x00\x00\x00"
                continue
            alpha = int(255 * bg_hits / total)
            fg_ratio = fg_hits / bg_hits
            r = int(BG[0] + (FG[0] - BG[0]) * fg_ratio)
            g = int(BG[1] + (FG[1] - BG[1]) * fg_ratio)
            b = int(BG[2] + (FG[2] - BG[2]) * fg_ratio)
            pixels += bytes((r, g, b, alpha))
    return bytes(pixels)


def to_ico_image(size: int, rgba: bytes) -> bytes:
    header = struct.pack(
        "<IiiHHIIiiII", 40, size, size * 2, 1, 32, 0, len(rgba), 0, 0, 0, 0
    )
    rows = []
    for y in range(size - 1, -1, -1):          # BMP 自底向上
        row = rgba[y * size * 4:(y + 1) * size * 4]
        rows.append(row)
    mask_row = ((size + 31) // 32) * 4
    mask = b"\x00" * (mask_row * size)
    return header + b"".join(rows) + mask


def build_ico(images: list[tuple[int, bytes]]) -> bytes:
    count = len(images)
    offset = 6 + 16 * count
    entries = b""
    blobs = b""
    for size, blob in images:
        entries += struct.pack("<BBBBHHII", size % 256, size % 256, 0, 0, 1, 32, len(blob), offset)
        offset += len(blob)
        blobs += blob
    return struct.pack("<HHH", 0, 1, count) + entries + blobs


def to_png(size: int, rgba: bytes) -> bytes:
    raw = b"".join(b"\x00" + rgba[y * size * 4:(y + 1) * size * 4] for y in range(size))

    def chunk(tag: bytes, data: bytes) -> bytes:
        return struct.pack(">I", len(data)) + tag + data + struct.pack(">I", zlib.crc32(tag + data) & 0xFFFFFFFF)

    header = struct.pack(">IIBBBBB", size, size, 8, 6, 0, 0, 0)
    return (b"\x89PNG\r\n\x1a\n" + chunk(b"IHDR", header)
            + chunk(b"IDAT", zlib.compress(raw, 9)) + chunk(b"IEND", b""))


def main() -> None:
    ICO_PATH.parent.mkdir(parents=True, exist_ok=True)
    PREVIEW_PATH.parent.mkdir(parents=True, exist_ok=True)

    images = []
    for size in SIZES:
        rgba = render(size)
        images.append((size, to_ico_image(size, rgba)))
        if size == 128:
            PREVIEW_PATH.write_bytes(to_png(size, rgba))

    ICO_PATH.write_bytes(build_ico(images))
    print(f"written {ICO_PATH} ({ICO_PATH.stat().st_size} bytes)")
    print(f"preview {PREVIEW_PATH}")


if __name__ == "__main__":
    main()
