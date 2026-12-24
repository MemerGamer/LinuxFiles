#!/usr/bin/env python3
# Finds the checked selection checkbox of a row in a screenshot of the file list (PNG from the private display).
# Usage: selected-row.py shot.png [top bottom [left right]]  Prints "row y=<y>" when a selected row is visible in the list, else "no selected row".
# A selected row shows a filled accent-blue checkbox at x 283..301; the header's select-all checkbox (y < 188) and the status bar are outside the range.
# Pass left and right to look in another part of the window, e.g. the second pane or the corner of a Grid item.
import struct
import sys
import zlib


def read_png(path):
    data = open(path, "rb").read()
    assert data[:8] == b"\x89PNG\r\n\x1a\n", "not a PNG"
    pos, chunks = 8, []
    while pos < len(data):
        length, kind = struct.unpack(">I4s", data[pos:pos + 8])
        chunks.append((kind, data[pos + 8:pos + 8 + length]))
        pos += 12 + length
    width, height, depth, color, _, _, interlace = struct.unpack(">IIBBBBB", chunks[0][1])
    assert depth == 8 and color in (2, 6) and interlace == 0, "unsupported PNG"
    channels = 3 if color == 2 else 4
    raw = zlib.decompress(b"".join(c for k, c in chunks if k == b"IDAT"))
    stride = width * channels
    rows, prev = [], bytearray(stride)
    for y in range(height):
        base = y * (stride + 1)
        kind, line = raw[base], bytearray(raw[base + 1:base + 1 + stride])
        for i in range(stride):
            left = line[i - channels] if i >= channels else 0
            up = prev[i]
            upleft = prev[i - channels] if i >= channels else 0
            if kind == 1:
                line[i] = (line[i] + left) & 255
            elif kind == 2:
                line[i] = (line[i] + up) & 255
            elif kind == 3:
                line[i] = (line[i] + (left + up) // 2) & 255
            elif kind == 4:
                p = left + up - upleft
                pa, pb, pc = abs(p - left), abs(p - up), abs(p - upleft)
                pred = left if pa <= pb and pa <= pc else up if pb <= pc else upleft
                line[i] = (line[i] + pred) & 255
        rows.append(line)
        prev = line
    return width, height, channels, rows


def main():
    top = int(sys.argv[2]) if len(sys.argv) > 2 else 188
    bottom = int(sys.argv[3]) if len(sys.argv) > 3 else 757
    _, height, channels, rows = read_png(sys.argv[1])
    left, right = (int(sys.argv[4]), int(sys.argv[5])) if len(sys.argv) > 5 else (283, 302)
    hits = []
    for y in range(top, min(bottom, height)):
        count = 0
        for x in range(left, right):
            r, g, b = rows[y][x * channels:x * channels + 3]
            if r < 40 and 60 < g < 120 and 130 < b < 190:
                count += 1
        if count >= 6:
            hits.append(y)
    if hits:
        print(f"row y={(hits[0] + hits[-1]) // 2}")
    else:
        print("no selected row")


main()
