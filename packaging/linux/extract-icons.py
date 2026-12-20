#!/usr/bin/env python3
"""Writes the PNG images inside src/UberDisk.Avalonia/Assets/UberDisk.ico to packaging/linux/icons/<size>.png.

Run again after the icon changes. Every image in the .ico must already be a PNG (they are).
"""
import struct
from pathlib import Path

root = Path(__file__).resolve().parents[2]
ico = (root / "src/UberDisk.Avalonia/Assets/UberDisk.ico").read_bytes()
out = root / "packaging/linux/icons"
out.mkdir(parents=True, exist_ok=True)

reserved, kind, count = struct.unpack("<HHH", ico[:6])
if reserved != 0 or kind != 1:
    raise SystemExit("not an .ico file")
for i in range(count):
    entry = ico[6 + i * 16 : 22 + i * 16]
    width = entry[0] or 256
    height = entry[1] or 256
    size, offset = struct.unpack("<II", entry[8:16])
    data = ico[offset : offset + size]
    if width != height or not data.startswith(b"\x89PNG"):
        raise SystemExit(f"image {i} ({width}x{height}) is not a square PNG")
    (out / f"{width}.png").write_bytes(data)
    print(f"{width}x{height} -> {out / f'{width}.png'}")
