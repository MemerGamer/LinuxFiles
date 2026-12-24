#!/usr/bin/env python3
# Compares the file list area of two screenshots, or another part of them, which must then be the same in (almost) every pixel.
# Usage: same-picture.py a.png b.png [left top width height]  Prints "same" or "different: <n> of <total> pixels".
import subprocess
import sys

LEFT, TOP, WIDTH, HEIGHT = [int(value) for value in sys.argv[3:7]] or (280, 130, 960, 620)
TOLERANCE = 0.0005 if len(sys.argv) > 3 else 0.005


def pixels(path):
    return subprocess.run(["ffmpeg", "-nostdin", "-loglevel", "error", "-i", path, "-vf", f"crop={WIDTH}:{HEIGHT}:{LEFT}:{TOP}",
                           "-f", "rawvideo", "-pix_fmt", "gray", "-"], check=True, capture_output=True).stdout


first, second = pixels(sys.argv[1]), pixels(sys.argv[2])
total = WIDTH * HEIGHT
assert len(first) == len(second) == total, "unexpected picture size"
different = sum(abs(a - b) > 16 for a, b in zip(first, second))
# A scroll bar that fades in or out may differ
print("same" if different < total * TOLERANCE else f"different: {different} of {total} pixels")
